using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// The water from a knocked hydrant (<see cref="WorldReact"/>), drawn by each client on its own. Round three (
/// 2026-12-13: "not super convincing ... something a little bit more like volumetric in nature"; round two's column
/// was the engine's splash sprite sheet emitted over and over, which read as a stack of flat cards):
///
/// - <b>The jet</b> (<see cref="HydrantFountain"/>.Jet.cs): a geyser out of the broken stem drawn as geometry, not
///   sprites: <see cref="LineRenderer"/> ribbons along the column, turned to the camera, tapering from the stem's
///   width to a wide broken-up top, with a water texture made in code (HydrantFountain.Assets.cs) whose opacity
///   and normals follow a round column's thickness, so it reads as a solid lit body from every side. The streaks
///   run up it. Full quality wraps a wider, fainter, slower spray sheath round it.
/// - <b>Falling sheets:</b> ribbons arcing out of the top and down to the ground round the jet on ballistic paths,
///   cut into strands, swaying: the water coming back down.
/// - <b>Sprites only for the break-up:</b> the engine's splash sheet bursting at the crown, churning at the stem and
///   splashing where the sheets land; drop streaks thrown off the crown; mist at the top and on the ground (full);
///   ripples spreading on the puddle (full).
/// - <b>Wet ground</b> (HydrantFountain.Wet.cs): multiply decals, dark and shiny, laid larger as the water runs
///   (a spreading puddle), drying off after it stops.
///
/// Every particle effect has its emitters off and is emitted by hand like <see cref="CarTyreSmoke"/>, so the sprites
/// per second and alive are ours to cap (the GTX 970 player spec; see the constants). <see cref="WorldReact"/> draws
/// only the nearest few (<c>bongo.water_fx</c>); the look is tunable live through the <c>bongo.water_*</c> convars
/// (WorldReact.Water.cs).
///
/// The sound is the engine's water-movement loop played as a 3D sound at the hydrant with a physical falloff
/// (full volume within <see cref="SoundMinDistance"/>, half for every doubling past it, gone by
/// <see cref="HearDistance"/>).
/// </summary>
public sealed partial class HydrantFountain
{
	const string SplashPrefab = "prefabs/effects/water/splash_large.prefab";
	const string JetPrefab = "templates/gameobject/particle - sprayer.prefab";
	const string MistPrefab = "templates/gameobject/particles - smoke.prefab";
	const string DropTexture = "textures/particles/fluid/water_drop.vtex";
	const string LoopFile = "sounds/water/water-movement-loop.vsnd";

	public const float DrawDistance = 5000f;

	/// <summary>The loop's reach, and the radius round the hydrant where it's at full volume.</summary>
	public const float HearDistance = 1800f;
	const float SoundMinDistance = 90f;

	/// <summary>The geyser's height at normal pressure (in; about 9 m), before <c>bongo.water_height</c>.</summary>
	const float GeyserHeight = 360f;

	/// <summary>Gravity for the falling sheets and drops (in/s^2; a little over real, so it reads at this scale).</summary>
	const float Gravity = 420f;

	/// <summary>Splashes (crown, stem, landing): a second and alive (full, low). The engine sheet is about 160-224 across.</summary>
	const float SplashRate = 7f;
	const int SplashMax = 9;
	const float SplashRateLow = 3.5f;
	const int SplashMaxLow = 4;

	/// <summary>Drops thrown off the crown: a second and alive (full, low).</summary>
	const float DropRate = 45f;
	const int DropMax = 80;
	const float DropRateLow = 16f;
	const int DropMaxLow = 28;

	/// <summary>Full quality only: mist puffs and puddle ripples.</summary>
	const float MistRate = 7f;
	const int MistMax = 14;
	const float RingRate = 1.5f;
	const int RingMax = 5;

	public Vector3 Position { get; }
	public bool Stopping { get; private set; }

	/// <summary>Done: stopped, the last water has landed and the ground has dried.</summary>
	public bool Finished => Stopping && _pressure <= 0f && Alive( _splash ) == 0 && Alive( _drops ) == 0 && Alive( _mist ) == 0 && WetGone;

	readonly Scene _scene;
	GameObject _object;
	ParticleEffect _splash;
	ParticleEffect _rings;
	ParticleEffect _drops;
	ParticleEffect _mist;
	SoundHandle _sound;
	bool _failed;
	float _pressure;
	float _owedSplash;
	float _owedDrops;
	float _owedMist;
	float _owedRings;

	/// <summary>The pavement under the hydrant (traced once), and the way this one leans as it rises.</summary>
	Vector3? _ground;
	readonly Vector3 _leanDirection;
	readonly float _phase;

	public HydrantFountain( Scene scene, Vector3 position, bool burst )
	{
		_scene = scene;
		Position = position;

		// a fresh break comes out hard and settles; one we joined into is already flowing
		_pressure = burst ? 1.35f : 1f;

		// each hydrant leans and sways its own way, the same on every machine
		var seed = (int)(position.x * 0.37f) * 73856093 ^ (int)(position.y * 0.37f) * 19349663;
		var angle = (seed & 0xffff) / 65535f * MathF.PI * 2f;
		_leanDirection = new Vector3( MathF.Cos( angle ), MathF.Sin( angle ), 0f );
		_phase = ((seed >> 16) & 0xff) / 255f * 10f;
	}

	public void Stop() => Stopping = true;

	static int Alive( ParticleEffect effect ) => effect.IsValid() ? effect.ParticleCount : 0;

	/// <summary>The look's convars, read once a frame.</summary>
	readonly record struct Look( float Height, float Width, float Opacity, float Flow, int Sheets, bool Lit, bool Tube, float Lean, float Wet, float Sprites )
	{
		public static Look Read( bool low ) => new(
			Math.Clamp( WorldReact.WaterHeight, 0.1f, 4f ),
			Math.Clamp( WorldReact.WaterWidth, 0.1f, 5f ),
			Math.Clamp( WorldReact.WaterOpacity, 0f, 3f ),
			Math.Clamp( WorldReact.WaterFlow, -10f, 10f ),
			WorldReact.WaterSheets >= 0 ? Math.Min( WorldReact.WaterSheets, MaxSheets ) : low ? 3 : 6,
			WorldReact.WaterLit != 0,
			WorldReact.WaterTube != 0,
			Math.Clamp( WorldReact.WaterLean, -30f, 30f ),
			Math.Clamp( WorldReact.WaterWet, 0f, 4f ),
			Math.Clamp( WorldReact.WaterSprites, 0f, 4f ) );
	}

	public void Update( float dt, bool draw, bool hear, int quality )
	{
		if ( dt <= 0f )
			return;

		_pressure = Stopping
			? MathF.Max( _pressure - dt * 0.5f, 0f )
			: _pressure > 1f ? MathF.Max( _pressure - dt * 0.2f, 1f ) : 1f;

		UpdateSound( hear && _pressure > 0.05f );

		var low = quality < 2;
		var look = Look.Read( low );
		UpdateWet( dt, draw && quality > 0, low, look );

		if ( !draw || quality <= 0 || _pressure <= 0.02f )
		{
			_owedSplash = _owedDrops = _owedMist = _owedRings = 0f;
			HideJet();
			return;
		}

		if ( !Ensure() )
			return;

		var flow = MathF.Min( _pressure, 1f );
		var top = UpdateJet( dt, low, look );

		var rate = flow * look.Sprites * dt;
		EmitSplashes( top, low, rate, look );
		EmitDrops( top, low, rate, look );

		if ( low )
			return;

		EmitMist( top, rate );
		EmitRings( rate );
	}

	/// <summary>The pavement under the hydrant: traced the first time it's needed.</summary>
	Vector3 Ground
	{
		get
		{
			if ( _ground.HasValue )
				return _ground.Value;

			var tr = _scene.Trace.Ray( Position + Vector3.Up * 40f, Position + Vector3.Down * 80f )
				.WithoutTags( "player", "debris", "trigger" )
				.Run();

			_ground = tr.Hit ? tr.HitPosition : Position;
			return _ground.Value;
		}
	}

	static Vector3 Radial( float angle ) => new( MathF.Cos( angle ), MathF.Sin( angle ), 0f );

	static float Angle() => Random.Shared.Float( 0f, MathF.PI * 2f );

	/// <summary>The engine splash sheet: bursting at the crown, churning at the stem, splashing where the sheets land.</summary>
	void EmitSplashes( Vector3 top, bool low, float rate, Look look )
	{
		if ( !_splash.IsValid() )
			return;

		var max = low ? SplashMaxLow : SplashMax;
		_owedSplash += (low ? SplashRateLow : SplashRate) * rate;
		while ( _owedSplash >= 1f )
		{
			_owedSplash -= 1f;
			if ( _splash.ParticleCount >= max )
				continue;

			var roll = Random.Shared.Float();
			var outward = Radial( Angle() );
			Vector3 at;
			Vector3 velocity;
			float scale;

			if ( roll < 0.3f )
			{
				// the crown: the top of the geyser bursting out
				at = top + outward * Random.Shared.Float( 0f, 14f ) + Vector3.Down * Random.Shared.Float( 15f, 45f );
				velocity = Vector3.Up * Random.Shared.Float( 20f, 60f ) + outward * 30f;
				scale = Random.Shared.Float( 0.9f, 1.3f ) * MathF.Sqrt( look.Height ) * Math.Clamp( _pressure, 0.6f, 1.35f );
			}
			else if ( roll < 0.55f )
			{
				// the stem: churning where the jet leaves the pipe
				at = Ground + Vector3.Up * 4f + outward * Random.Shared.Float( 0f, 4f );
				velocity = Vector3.Up * 20f;
				scale = Random.Shared.Float( 0.45f, 0.6f ) * look.Width;
			}
			else
			{
				// where the falling water lands
				at = LandingPoint() + Vector3.Up * 2f;
				velocity = Vector3.Up * 10f;
				scale = Random.Shared.Float( 0.3f, 0.5f );
			}

			var p = _splash.Emit( at, Random.Shared.Float() );
			p.Velocity = velocity;
			p.StartScale *= scale;
			p.Size *= scale;
		}
	}

	/// <summary>Drop streaks: most thrown off the crown, some off the column's sides, falling round it.</summary>
	void EmitDrops( Vector3 top, bool low, float rate, Look look )
	{
		if ( !_drops.IsValid() )
			return;

		var max = low ? DropMaxLow : DropMax;
		_owedDrops += (low ? DropRateLow : DropRate) * rate;
		var height = top.z - Ground.z;

		while ( _owedDrops >= 1f )
		{
			_owedDrops -= 1f;
			if ( _drops.ParticleCount >= max )
				continue;

			var outward = Radial( Angle() );
			var fromCrown = Random.Shared.Float() < 0.75f;
			var at = fromCrown
				? top + outward * Random.Shared.Float( 5f, 25f ) * look.Width + Vector3.Down * Random.Shared.Float( 0f, 40f )
				: Ground + Vector3.Up * (height * Random.Shared.Float( 0.4f, 0.9f )) + outward * Random.Shared.Float( 6f, 16f ) * look.Width;

			var p = _drops.Emit( at, Random.Shared.Float() );
			p.Velocity = fromCrown
				? outward * Random.Shared.Float( 40f, 140f ) + Vector3.Up * Random.Shared.Float( -20f, 80f )
				: outward * Random.Shared.Float( 50f, 110f ) + Vector3.Up * Random.Shared.Float( 0f, 60f );
		}
	}

	/// <summary>Mist: soft puffs at the top drifting down and out, and rolling out along the ground where it lands.</summary>
	void EmitMist( Vector3 top, float rate )
	{
		if ( !_mist.IsValid() )
			return;

		_owedMist += MistRate * rate;
		while ( _owedMist >= 1f )
		{
			_owedMist -= 1f;
			if ( _mist.ParticleCount >= MistMax )
				continue;

			var outward = Radial( Angle() );
			var crown = Random.Shared.Float() < 0.55f;
			var at = crown
				? top + outward * Random.Shared.Float( 0f, 30f ) + Vector3.Down * Random.Shared.Float( 0f, 40f )
				: LandingPoint() + Vector3.Up * 10f;

			var p = _mist.Emit( at, Random.Shared.Float() );
			p.Velocity = crown ? outward * 45f + Vector3.Down * 20f : outward * 35f + Vector3.Up * 12f;
		}
	}

	/// <summary>Ripples spreading on the puddle.</summary>
	void EmitRings( float rate )
	{
		if ( !_rings.IsValid() )
			return;

		_owedRings += RingRate * rate;
		while ( _owedRings >= 1f )
		{
			_owedRings -= 1f;
			if ( _rings.ParticleCount >= RingMax )
				continue;

			var reach = MathF.Max( 20f, WetRadius * 0.6f );
			_rings.Emit( Ground + Vector3.Up * 2f + Radial( Angle() ) * Random.Shared.Float( 10f, reach ), Random.Shared.Float() );
		}
	}

	/// <summary>The particle effects and the jet, made the first time this fountain is drawn. False if nothing could be made.</summary>
	bool Ensure()
	{
		if ( _object.IsValid() )
			return _splash.IsValid() || _drops.IsValid() || HasJet;

		if ( _failed )
			return false;

		_object = _scene.CreateObject();
		_object.Name = "Hydrant water";
		MakeLocal( _object );
		_object.WorldPosition = Position;

		MakeSplash();
		MakeDrops();
		MakeMist();
		MakeJet();

		if ( !_splash.IsValid() && !_drops.IsValid() && !HasJet )
		{
			_failed = true;
			Log.Warning( $"HydrantFountain: couldn't make the jet or load {SplashPrefab}, {JetPrefab} or {MistPrefab}, no water" );
			_object.Destroy();
			_object = null;
			return false;
		}

		if ( !_splash.IsValid() )
			Log.Warning( $"HydrantFountain: couldn't load {SplashPrefab}, no splashes" );

		return true;
	}

	void MakeSplash()
	{
		var fx = Clone( SplashPrefab, "splash" );
		if ( !fx.IsValid() )
			return;

		// a one-shot splash as shipped: its own sound and self-destruct have to go before it's switched on
		foreach ( var sound in fx.GetComponentsInChildren<SoundPointComponent>( true ).ToList() )
			sound.Destroy();
		foreach ( var temporary in fx.GetComponentsInChildren<TemporaryEffect>( true ).ToList() )
			temporary.Destroy();

		_splash = fx.Components.Get<ParticleEffect>( FindMode.EverythingInSelf );
		_rings = fx.Children.Select( c => c.Components.Get<ParticleEffect>( FindMode.EverythingInSelf ) ).FirstOrDefault( e => e.IsValid() );

		if ( _splash.IsValid() )
		{
			_splash.MaxParticles = SplashMax;
			_splash.Lifetime = new ParticleFloat( 0.8f, 1.05f );
			_splash.Tint = new Color( 0.92f, 0.96f, 1f, 1f );
		}

		if ( _rings.IsValid() )
			_rings.MaxParticles = RingMax;

		// refraction drew the splash black (2026-12-09); off everywhere, also cheaper (a screen copy per frame)
		foreach ( var renderer in fx.GetComponentsInChildren<ParticleSpriteRenderer>( true ) )
		{
			renderer.Refraction = false;
			renderer.Shadows = false;
		}

		Enable( fx );
	}

	void MakeDrops()
	{
		var fx = Clone( JetPrefab, "drops" ) ?? Clone( MistPrefab, "drops" );
		_drops = fx.IsValid() ? fx.GetComponentInChildren<ParticleEffect>( true ) : null;
		if ( !_drops.IsValid() )
		{
			fx?.Destroy();
			return;
		}

		_drops.MaxParticles = DropMax;
		_drops.Lifetime = new ParticleFloat( 1.4f, 1.9f );
		_drops.Force = true;
		_drops.ForceDirection = new Vector3( 0, 0, -Gravity );
		_drops.Damping = 0f;
		_drops.Scale = new ParticleFloat( 5f, 9f );
		_drops.ApplyColor = false;
		_drops.Tint = new Color( 0.88f, 0.94f, 1f, 0.8f );
		_drops.Collision = false;

		var drop = Texture.Load( DropTexture, false );
		foreach ( var renderer in fx.GetComponentsInChildren<ParticleSpriteRenderer>( true ) )
		{
			if ( drop is not null && drop.IsValid() && !drop.IsError )
				renderer.Sprite = Sprite.FromTexture( drop );

			// a streak along the way it's going reads as falling water
			renderer.VelocityStretch = true;
			renderer.StretchTime = 0.05f;
			renderer.Additive = false;
			renderer.Lighting = false;
			renderer.Shadows = false;
		}

		Enable( fx );
	}

	void MakeMist()
	{
		var fx = Clone( MistPrefab, "mist" );
		_mist = fx.IsValid() ? fx.GetComponentInChildren<ParticleEffect>( true ) : null;
		if ( !_mist.IsValid() )
		{
			fx?.Destroy();
			return;
		}

		_mist.MaxParticles = MistMax;
		_mist.Lifetime = new ParticleFloat( 1.4f, 2.2f );
		_mist.Force = false;
		_mist.Scale = new ParticleFloat( 40f, 70f );
		_mist.ApplyColor = false;
		_mist.Tint = new Color( 0.9f, 0.95f, 1f, 0.22f );

		foreach ( var renderer in fx.GetComponentsInChildren<ParticleSpriteRenderer>( true ) )
		{
			renderer.Shadows = false;
			renderer.DepthFeather = 24f; // soft where a puff meets the ground or the jet, no hard card edge
		}

		Enable( fx );
	}

	/// <summary>A disabled local copy of the prefab under our object, or null.</summary>
	GameObject Clone( string prefab, string name )
	{
		var fx = GameObject.Clone( prefab, new CloneConfig { Parent = _object, Transform = global::Transform.Zero, StartEnabled = false } );
		if ( !fx.IsValid() )
			return null;

		if ( !fx.GetComponentInChildren<ParticleEffect>( true ).IsValid() )
		{
			fx.Destroy();
			return null;
		}

		fx.Name = name;
		MakeLocal( fx );
		return fx;
	}

	static void Enable( GameObject fx )
	{
		// we emit by hand
		foreach ( var emitter in fx.GetComponentsInChildren<ParticleEmitter>( true ) )
			emitter.Enabled = false;

		fx.Enabled = true;
	}

	static SoundEvent _loop;
	static bool _loopFailed;

	/// <summary>The engine has the water loop as a sound file but no event for it: make one here, as a 3D sound.</summary>
	static SoundEvent Loop()
	{
		if ( _loop is not null || _loopFailed )
			return _loop;

		var file = SoundFile.Load( LoopFile );
		if ( file is null )
		{
			_loopFailed = true;
			Log.Warning( $"HydrantFountain: couldn't load {LoopFile}, no water sound" );
			return null;
		}

		_loop = new SoundEvent
		{
			Sounds = new List<SoundFile> { file },
			UI = false,
			DistanceAttenuation = true,
			Distance = HearDistance,
			FalloffMode = SoundFalloffMode.Physical,
			MinDistance = SoundMinDistance,
			OcclusionEnabled = true,
		};
		return _loop;
	}

	void UpdateSound( bool hear )
	{
		if ( !hear )
		{
			if ( _sound is not null )
			{
				_sound.Stop( 0.5f );
				_sound = null;
			}

			return;
		}

		// the file doesn't loop by itself (its loop start is unset): replayed when it ends
		if ( _sound is null || _sound.IsStopped )
		{
			var loop = Loop();
			if ( loop is null )
				return;

			_sound = Sound.Play( loop, Position + Vector3.Up * 30f );
			if ( _sound is null )
				return;

			// and on the handle too, in case the event's settings don't all carry over: from the hydrant, not round us
			_sound.SpacialBlend = 1f;
			_sound.ListenLocal = false;
			_sound.DistanceAttenuation = true;
			_sound.Distance = HearDistance;
			_sound.FalloffMode = SoundFalloffMode.Physical;
			_sound.MinDistance = SoundMinDistance;
		}

		_sound.Volume = MathF.Min( _pressure, 1f );
	}

	public void Destroy()
	{
		_sound?.Stop( 0.3f );
		_sound = null;

		if ( _object.IsValid() )
			_object.Destroy();

		DestroyWet();

		_object = null;
		_splash = null;
		_rings = null;
		_drops = null;
		_mist = null;
		ForgetJet();
	}

	static void MakeLocal( GameObject go )
	{
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		go.NetworkMode = NetworkMode.Never;
	}
}
