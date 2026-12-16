using System;
using System.Collections.Generic;
using Sandbox;

#pragma warning disable CS0618 // GradientFog is legacy, but it's what emrald.rockford ships

/// <summary>
/// What the time of day looks like, on every peer with a screen. It drives the map's own lighting rather than
/// adding any: on emrald.rockford that is all real-time (no lightmaps), so a moving sun lights it correctly.
///
/// - The sun (the scene's DirectionalLight) follows a great circle whose midday side is where the map's author
///   put the sun, warm and dim near the horizon, white at midday. Below the horizon the same light becomes the
///   moon, opposite the sun, dim and blue.
/// - The ambient light, the sun's legacy sky colour and the gradient fog are scaled from the map's values:
///   warmer at dusk and dawn, dark blue at night (fog a little thicker).
/// - The 2D sky is tinted the same way (its tint also dims the sky's reflections), and past deep dusk it swaps
///   to <see cref="NightSkyMaterial"/>, when both skies are near black so the swap doesn't show.
/// - Lights tagged "nightlight" (Rockford's 71 street lamps, which ship switched off) fade on one by one at
///   dusk and off at dawn, each with a glow sprite at the lamp head.
/// - Real-time envmap probes near the camera are re-captured as the light changes, so shiny things don't
///   reflect daylight at night (<see cref="RefreshProbes"/>).
///
/// The map's values are read when it loads and put back when <see cref="VisualsEnabled"/> is turned off.
/// Nothing here allocates per frame; the scene is searched only after a map loads.
/// </summary>
public sealed partial class DayNight
{
	[ConVar( "bongo.daynight.visuals", ConVarFlags.Saved, Help = "Show the time of day on this machine (sun, sky, fog, street lamps). 0 puts the map's own lighting back." )]
	public static bool VisualsEnabled { get; set; } = true;

	[ConVar( "bongo.daynight.probes", ConVarFlags.Saved, Help = "Re-capture nearby reflection probes as the light changes, so reflections darken at night." )]
	public static bool RefreshProbes { get; set; } = true;

	/// <summary>
	/// How far (degrees) the sun moves before the light is turned. Every turn re-fits the shadow maps, so a
	/// step of a few hundredths of a degree every half second made every shadow twitch (2026-12-06);
	/// 0 turns it every frame, a slow creep. Bigger steps are rarer but each one jumps further.
	/// </summary>
	[ConVar( "bongo.daynight.sunstep", ConVarFlags.Saved, Help = "Degrees the sun moves before its light turns; 0 = every frame (smooth)." )]
	public static float SunStepDegrees { get; set; } = 0f;

	[ConVar( "bongo.daynight.nightsky", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.Saved, Help = "Sky material for the night; empty keeps the day sky, darkened." )]
	public static string NightSkyMaterial { get; set; } = "materials/skybox/skybox_dark_01.vmat";

	// Colours are multipliers on the map's own values, so the map at midday looks as its author made it.
	static readonly Color SunsetSunTint = new( 1f, 0.5f, 0.22f );
	static readonly Color MoonTint = new( 0.55f, 0.68f, 1f );
	const float MoonBrightness = 0.07f;

	static readonly Color NightAmbient = new( 0.12f, 0.14f, 0.24f );
	static readonly Color DuskAmbient = new( 1f, 0.72f, 0.6f );

	static readonly Color NightFog = new( 0.07f, 0.09f, 0.15f );
	static readonly Color DuskFog = new( 1.15f, 0.75f, 0.55f );
	const float NightFogDistance = 0.6f;

	/// <summary>Sky tint at the moment the day sky gives way to the night one: both nearly black.</summary>
	static readonly Color DimSky = new( 0.04f, 0.045f, 0.07f );
	static readonly Color DuskSky = new( 1f, 0.58f, 0.4f );
	static readonly Color NightSkyTint = new( 0.55f, 0.6f, 0.78f );

	/// <summary>Below this sun height (degrees) the night sky is used.</summary>
	const float NightSkyBelow = -9f;

	const float LampJitter = 3f;
	const float LampFadeSeconds = 1.5f;
	static readonly Color LampGlowColor = new( 1f, 0.78f, 0.5f );
	const float LampGlowSize = 40f;
	const float LampGlowRaise = 18f;
	const float LampGlowOut = 3f; // along the arm, away from the pole
	const float LampGlowLevel = 0.7f;
	const float LampGlowDistance = 9000f;

	const float ProbeRadius = 3000f;
	const int ProbesPerScan = 3;
	const float ProbeScanInterval = 0.5f;

	static readonly float[] DiscoverAfter = { 0.5f, 3f, 10f };

	sealed class Lamp
	{
		public Light Light;
		public bool Enabled0;
		public float Intensity0;
		public float Threshold;
		public float Level;
		public LampFlare Glow;
		public bool GlowShown;
	}

	bool _visuals;
	bool _applied;

	MapInstance _map;
	string _mapName;
	RealTimeSince _sinceMapCheck = 10f;
	RealTimeSince _sinceLoaded;
	RealTimeSince _sinceRediscover;
	int _discoveries;

	DirectionalLight _sun;
	Rotation _sunRotation0;
	Color _sunColor0;
	Color _sunSky0;
	bool _sunBaked;
	Vector3 _noonSide = Vector3.Forward;
	Vector3 _east = Vector3.Left;
	Vector3 _lastSunForward;

	AmbientLight _ambient;
	Color _ambient0;

	GradientFog _fog;
	Color _fog0;
	float _fogEnd0;

	SkyBox2D _sky;
	Color _skyTint0;
	Material _skyMaterial0;

	Material _nightSky;
	string _nightSkyPath;

	readonly List<Lamp> _lamps = new();
	readonly HashSet<Component> _known = new();

	readonly List<EnvmapProbe> _probes = new();
	readonly List<int> _probeKeys = new();
	RealTimeSince _sinceProbeScan;

	void InitVisuals()
	{
		_visuals = !Application.IsHeadless && !Application.IsDedicatedServer;
	}

	void TickVisuals()
	{
		if ( !_visuals )
			return;

		CheckMap();

		if ( !VisualsEnabled || !_hasClock || _map is null )
		{
			if ( _applied )
				Restore();
			return;
		}

		if ( _discoveries < DiscoverAfter.Length && _sinceLoaded >= DiscoverAfter[_discoveries] )
		{
			_discoveries++;
			Discover();
		}
		else if ( _sinceRediscover > 2f && ((_sun is not null && !IsLive( _sun )) || (_sky is not null && !IsLive( _sky ))) )
		{
			// the sky or sun went away (MapObjectFixes swaps Rockford's broken sky for its own): look again
			Discover();
		}

		if ( _discoveries == 0 )
			return;

		ApplySun();
		ApplyAmbientAndFog();
		ApplySky();
		UpdateLamps();
		UpdateProbes();
		_applied = true;
	}

	void CheckMap()
	{
		if ( _sinceMapCheck < 1f )
			return;

		_sinceMapCheck = 0;

		MapInstance loaded = null;
		foreach ( var map in Scene.GetAllComponents<MapInstance>() )
		{
			if ( map.IsValid() && map.IsLoaded )
			{
				loaded = map;
				break;
			}
		}

		var name = loaded?.MapName;
		if ( loaded == _map && name == _mapName )
			return;

		Restore();
		Forget();

		_map = loaded;
		_mapName = name;
		_sinceLoaded = 0;
		_discoveries = 0;
	}

	/// <summary>Find the scene's lighting, keeping what was read from anything already known.</summary>
	void Discover()
	{
		_sinceRediscover = 0;

		var sun = FirstActive( Scene.GetAllComponents<DirectionalLight>() );
		if ( sun != _sun )
		{
			RestoreSun();
			_sun = sun;

			if ( _sun.IsValid() )
			{
				_sunRotation0 = _sun.WorldRotation;
				_sunColor0 = _sun.LightColor;
				_sunSky0 = _sun.SkyColor;
				_sunBaked = _sun.BakeLightIndex >= 0;
				_lastSunForward = default;

				// midday is on the side the map's author lit it from
				var toward = -_sunRotation0.Forward;
				var flat = toward.WithZ( 0f );
				_noonSide = flat.Length > 0.1f ? flat.Normal : Vector3.Forward;
				_east = Vector3.Cross( Vector3.Up, _noonSide ).Normal;

				if ( _sunBaked )
					Log.Info( $"DayNight: {_mapName}'s sun is baked into lightmaps; leaving it where it is" );
			}
		}

		var ambient = FirstActive( Scene.GetAllComponents<AmbientLight>() );
		if ( ambient != _ambient )
		{
			if ( _ambient.IsValid() )
				_ambient.Color = _ambient0;

			_ambient = ambient;
			if ( _ambient.IsValid() )
				_ambient0 = _ambient.Color;
		}

		var fog = FirstActive( Scene.GetAllComponents<GradientFog>() );
		if ( fog != _fog )
		{
			RestoreFog();
			_fog = fog;
			if ( _fog.IsValid() )
			{
				_fog0 = _fog.Color;
				_fogEnd0 = _fog.EndDistance;
			}
		}

		var sky = FirstActive( Scene.GetAllComponents<SkyBox2D>() );
		if ( sky != _sky )
		{
			RestoreSky();
			_sky = sky;
			if ( _sky.IsValid() )
			{
				_skyTint0 = _sky.Tint;
				_skyMaterial0 = _sky.SkyMaterial;
			}
		}

		// disabled objects too: a street lamp a car has knocked down (WorldReact) is hidden with its light, and must
		// still be known here when it stands up again, even if it was down when we looked (a late join)
		var lampsBefore = _lamps.Count;
		foreach ( var go in Scene.GetAllObjects( false ) )
		{
			if ( !go.Tags.Has( "nightlight" ) )
				continue;

			foreach ( var light in go.Components.GetAll<Light>( FindMode.EverythingInSelf ) )
			{
				if ( !_known.Add( light ) )
					continue;

				var position = light.WorldPosition;
				_lamps.Add( new Lamp
				{
					Light = light,
					Enabled0 = light.Enabled,
					Intensity0 = light.Intensity,
					Threshold = LampsOnElevation + LampJitter * Jitter( position ),
					Level = -1f,
				} );
			}
		}

		var probesBefore = _probes.Count;
		foreach ( var probe in Scene.GetAllComponents<EnvmapProbe>() )
		{
			if ( probe.Mode != EnvmapProbe.EnvmapProbeMode.Realtime || !_known.Add( probe ) )
				continue;

			_probes.Add( probe );
			_probeKeys.Add( -1 );
		}

		if ( _lamps.Count != lampsBefore || _probes.Count != probesBefore || _discoveries == 1 )
		{
			Log.Info( $"DayNight: {_mapName}: sun {(_sun.IsValid() ? _sun.GameObject.Name : "none")}, sky {(_sky.IsValid() ? _sky.SkyMaterial?.ResourcePath : "none")}, "
				+ $"ambient {(_ambient.IsValid() ? "yes" : "no")}, fog {(_fog.IsValid() ? "yes" : "no")}, {_lamps.Count} night lamps, {_probes.Count} real-time probes" );
		}
	}

	static bool IsLive( Component c ) => c.IsValid() && c.Active;

	static T FirstActive<T>( IEnumerable<T> components ) where T : Component
	{
		foreach ( var c in components )
		{
			if ( c.IsValid() && c.Active )
				return c;
		}

		return null;
	}

	/// <summary>-1 to 1, fixed for a position, so each lamp keeps its own switch-on moment.</summary>
	static float Jitter( Vector3 p )
	{
		var h = MathF.Sin( p.x * 12.9898f + p.y * 78.233f + p.z * 37.719f ) * 43758.5453f;
		return (h - MathF.Floor( h )) * 2f - 1f;
	}

	/// <summary>Unit vector toward the sun for a path angle (see <see cref="ThetaAt"/>).</summary>
	Vector3 SunDirectionAt( float theta )
	{
		var rad = NoonElevation * (MathF.PI / 180f);
		var high = Vector3.Up * MathF.Sin( rad ) + _noonSide * MathF.Cos( rad );
		return (_east * MathF.Cos( theta ) + high * MathF.Sin( theta )).Normal;
	}

	/// <summary>0 at night to 1 in daylight, through twilight.</summary>
	float Daylight => Smooth( -10f, 10f, _sunElevation );

	/// <summary>1 with the sun near the horizon (dusk and dawn colours), 0 well above or below it.</summary>
	float Warmth
	{
		get
		{
			var d = (_sunElevation - 2f) / 14f;
			return MathF.Max( 0f, 1f - d * d );
		}
	}

	void ApplySun()
	{
		if ( !_sun.IsValid() || _sunBaked )
			return;

		var elevation = _sunElevation;
		var toward = SunDirectionAt( _theta );

		Color tint;
		float scale;
		Vector3 lightToward;

		if ( elevation > -2.5f )
		{
			var up = Smooth( -2f, 8f, elevation );
			tint = Lerp( SunsetSunTint, Color.White, Smooth( 2f, 30f, elevation ) );
			scale = up * (0.6f + 0.4f * Smooth( 8f, 35f, elevation ));
			lightToward = toward;
		}
		else
		{
			// the moon: opposite the sun, so it rises as the sun sets
			tint = MoonTint;
			scale = Smooth( 2f, 14f, -elevation ) * MoonBrightness;
			lightToward = -toward;
		}

		_sun.LightColor = (Mul( _sunColor0, tint ) * scale).WithAlpha( _sunColor0.a );
		_sun.SkyColor = Mul( _sunSky0, AmbientScale() ).WithAlpha( _sunSky0.a );

		var forward = -lightToward;
		var step = MathF.Max( 0f, float.IsFinite( SunStepDegrees ) ? SunStepDegrees : 0f );
		if ( forward != _lastSunForward && (step <= 0f || forward.Dot( _lastSunForward ) < MathF.Cos( step * (MathF.PI / 180f) )) )
		{
			_lastSunForward = forward;
			_sun.WorldRotation = Rotation.LookAt( forward, Vector3.Up );
		}
	}

	Color AmbientScale()
	{
		var scale = Lerp( NightAmbient, Color.White, Daylight );
		return Lerp( scale, Mul( scale, DuskAmbient ), Warmth );
	}

	void ApplyAmbientAndFog()
	{
		if ( _ambient.IsValid() )
			_ambient.Color = Mul( _ambient0, AmbientScale() ).WithAlpha( _ambient0.a );

		if ( _fog.IsValid() )
		{
			var daylight = Daylight;
			var scale = Lerp( NightFog, Color.White, daylight );
			scale = Lerp( scale, Mul( scale, DuskFog ), Warmth );

			_fog.Color = Mul( _fog0, scale ).WithAlpha( _fog0.a );
			_fog.EndDistance = _fogEnd0 * (NightFogDistance + (1f - NightFogDistance) * daylight);
		}
	}

	void ApplySky()
	{
		if ( !_sky.IsValid() )
			return;

		if ( _nightSkyPath != NightSkyMaterial )
		{
			_nightSkyPath = NightSkyMaterial;
			_nightSky = string.IsNullOrWhiteSpace( _nightSkyPath ) ? null : Material.Load( _nightSkyPath );
			if ( !string.IsNullOrWhiteSpace( _nightSkyPath ) && _nightSky is null )
				Log.Warning( $"DayNight: night sky {_nightSkyPath} not found; the day sky stays up at night" );
		}

		var night = _nightSky is not null && _sunElevation < NightSkyBelow;
		var material = night ? _nightSky : _skyMaterial0;
		if ( material is not null && _sky.SkyMaterial != material )
			_sky.SkyMaterial = material;

		Color tint;
		if ( night )
		{
			tint = Lerp( DimSky, NightSkyTint, Smooth( NightSkyBelow, NightSkyBelow - 9f, _sunElevation ) );
		}
		else
		{
			tint = Lerp( DimSky, Color.White, Daylight );
			tint = Lerp( tint, Mul( tint, DuskSky ), Warmth );
		}

		_sky.Tint = Mul( _skyTint0, tint ).WithAlpha( _skyTint0.a );
	}

	void UpdateLamps()
	{
		if ( _lamps.Count == 0 )
			return;

		var camera = Scene.Camera;
		var cameraPosition = camera.IsValid() ? camera.WorldPosition : Vector3.Zero;
		var glowRange = LampGlowDistance * LampGlowDistance;
		var step = Time.Delta / LampFadeSeconds;

		foreach ( var lamp in _lamps )
		{
			if ( !lamp.Light.IsValid() )
				continue;

			var target = _sunElevation < lamp.Threshold ? 1f : 0f;

			if ( lamp.Level != target )
			{
				// first sight of a lamp: straight to where it should be, no fade
				lamp.Level = lamp.Level < 0f ? target : MathX.Approach( lamp.Level, target, step );

				lamp.Light.Intensity = lamp.Intensity0 * lamp.Level;
				lamp.Light.Enabled = lamp.Level > 0f;
			}

			if ( lamp.Level <= 0f && !lamp.GlowShown )
				continue;

			// the glow: only needs updating while it shows, or to turn it off
			if ( lamp.Glow is null )
			{
				// the light sits under the lamp head; the glow goes up into the globe ("a foot or two too low")
				var post = lamp.Light.GameObject.Parent;
				var outward = post.IsValid() ? (lamp.Light.WorldPosition - post.WorldPosition).WithZ( 0 ) : Vector3.Zero;
				var offset = Vector3.Up * LampGlowRaise + (outward.Length > 1f ? outward.Normal * LampGlowOut : Vector3.Zero);
				lamp.Glow = LampFlare.Create( lamp.Light.GameObject, "Lamp Glow", lamp.Light.WorldRotation.Inverse * offset, Vector3.Forward, LampGlowSize );
				if ( lamp.Glow is null )
					continue;

				lamp.Glow.SideVisibility = 0.5f;
			}

			var near = (lamp.Light.WorldPosition - cameraPosition).LengthSquared < glowRange;
			var level = near ? lamp.Level * LampGlowLevel : 0f;
			lamp.Glow.Update( LampGlowColor, level );
			lamp.GlowShown = level > 0f;
		}
	}

	/// <summary>Which band of light the scene is in; a probe captured in another band is stale.</summary>
	int LightingKey()
	{
		var key = (int)MathF.Round( Daylight * 6f ) * 4 + (int)MathF.Round( Warmth * 3f );
		return _nightSky is not null && _sunElevation < NightSkyBelow ? key + 100 : key;
	}

	void UpdateProbes()
	{
		if ( !RefreshProbes || _probes.Count == 0 || _sinceProbeScan < ProbeScanInterval )
			return;

		_sinceProbeScan = 0;

		var camera = Scene.Camera;
		if ( !camera.IsValid() )
			return;

		var key = LightingKey();
		var position = camera.WorldPosition;
		var range = ProbeRadius * ProbeRadius;
		var budget = ProbesPerScan;

		for ( var i = 0; i < _probes.Count && budget > 0; i++ )
		{
			if ( _probeKeys[i] == key )
				continue;

			var probe = _probes[i];
			if ( !probe.IsValid() || !probe.Active )
				continue;

			if ( (probe.WorldPosition - position).LengthSquared > range )
				continue;

			probe.Dirty = true;
			_probeKeys[i] = key;
			budget--;
		}
	}

	/// <summary>Put the map's own lighting back.</summary>
	void Restore()
	{
		RestoreSun();

		if ( _ambient.IsValid() )
			_ambient.Color = _ambient0;

		RestoreFog();
		RestoreSky();

		foreach ( var lamp in _lamps )
		{
			lamp.Glow?.Destroy();
			lamp.Glow = null;
			lamp.GlowShown = false;

			if ( lamp.Light.IsValid() )
			{
				lamp.Light.Intensity = lamp.Intensity0;
				lamp.Light.Enabled = lamp.Enabled0;
			}

			lamp.Level = -1f;
		}

		// reflections captured in our light are stale under the map's own
		for ( var i = 0; i < _probeKeys.Count; i++ )
			_probeKeys[i] = -1;

		_applied = false;
	}

	void RestoreSun()
	{
		if ( !_sun.IsValid() || _sunBaked )
			return;

		_sun.WorldRotation = _sunRotation0;
		_sun.LightColor = _sunColor0;
		_sun.SkyColor = _sunSky0;
		_lastSunForward = default;
	}

	void RestoreFog()
	{
		if ( !_fog.IsValid() )
			return;

		_fog.Color = _fog0;
		_fog.EndDistance = _fogEnd0;
	}

	void RestoreSky()
	{
		if ( !_sky.IsValid() )
			return;

		if ( _skyMaterial0 is not null && _sky.SkyMaterial != _skyMaterial0 )
			_sky.SkyMaterial = _skyMaterial0;

		_sky.Tint = _skyTint0;
	}

	/// <summary>Drop everything found on the last map.</summary>
	void Forget()
	{
		_sun = null;
		_ambient = null;
		_fog = null;
		_sky = null;
		_lamps.Clear();
		_probes.Clear();
		_probeKeys.Clear();
		_known.Clear();
	}

	static Color Mul( Color a, Color b ) => new( a.r * b.r, a.g * b.g, a.b * b.b, a.a * b.a );

	static Color Lerp( Color a, Color b, float t ) => new(
		a.r + (b.r - a.r) * t,
		a.g + (b.g - a.g) * t,
		a.b + (b.b - a.b) * t,
		a.a + (b.a - a.a) * t );
}
