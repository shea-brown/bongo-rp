using System;
using System.Globalization;
using System.Linq;
using Sandbox;

/// <summary>
/// bongo.game's day and night cycle (2026-12-03). The host owns the time of day and syncs it through a
/// networked <see cref="DayNightClock"/>; every peer with a screen then moves the map's sun, tints its sky,
/// ambient light and fog, and turns its street lamps on at dusk (DayNight.Visuals.cs). The design and what
/// Rockford brings for it: docs/day-night.md.
///
/// For other systems: <see cref="Hour"/>, <see cref="IsNight"/>, <see cref="Darkness"/> (0 by day to 1 at full
/// night, smooth through dusk and dawn) and <see cref="LightsOn"/> (street lamp time). They read the same on the
/// host and on clients.
///
/// The clock runs between <see cref="Sunrise"/> and <see cref="Sunset"/> at one rate and through the night at
/// another, so a whole cycle takes <see cref="DayLengthMinutes"/> real minutes with the night lasting
/// <see cref="NightRatio"/> of the day. Admins set it with <c>bongo_time &lt;hour&gt;</c> or Superuser's
/// <c>admin time.set</c>.
/// </summary>
public sealed partial class DayNight : GameObjectSystem<DayNight>
{
	/// <summary>The hour the sun comes up.</summary>
	public const float Sunrise = 6f;

	/// <summary>The hour the sun goes down.</summary>
	public const float Sunset = 20f;

	/// <summary>The sun's height at noon, degrees above the horizon. Rockford's own sun stands at 48.</summary>
	public const float NoonElevation = 55f;

	/// <summary>Street lamps come on once the sun is below this many degrees, give or take <see cref="LampJitter"/> per lamp.</summary>
	public const float LampsOnElevation = 4f;

	[Permission, Title( "Time of day" ), Description( "Set the time of day and pause the day and night cycle." )]
	public const string TimePermission = "bongo.daynight.time";

	[Title( "Day Length (minutes)" ), Group( "Gameplay" ), ServerSettings.Section( "Day and Night" ), Order( 0 ), Range( 2, 480 ), Step( 1 )]
	[ConVar( "bongo.daynight.length", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Real minutes for a whole day and night." )]
	public static float DayLengthMinutes { get; set; } = 48f;

	[Title( "Night Length (of the day)" ), Group( "Gameplay" ), ServerSettings.Section( "Day and Night" ), Order( 1 ), Range( 0.1f, 3f ), Step( 0.05f )]
	[ConVar( "bongo.daynight.night_ratio", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "How long the night lasts in real time, as a fraction of the day (0.667: night is two thirds of the day)." )]
	public static float NightRatio { get; set; } = 0.667f;

	[Title( "Start Hour" ), Group( "Gameplay" ), ServerSettings.Section( "Day and Night" ), Order( 2 ), Range( 0, 23.99f ), Step( 0.5f )]
	[ConVar( "bongo.daynight.start", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "The hour a new server starts at." )]
	public static float StartHour { get; set; } = 9f;

	[Title( "Pause Time" ), Group( "Gameplay" ), ServerSettings.Section( "Day and Night" ), Order( 3 )]
	[ConVar( "bongo.daynight.paused", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Stop the clock where it is." )]
	public static bool Paused { get; set; } = false;

	/// <summary>Seconds between the host's pushes of its hour to clients.</summary>
	const float PushInterval = 1f;

	DayNightClock _clock;
	RealTimeSince _sinceClockSearch = 10f;

	float _hour = 12f;
	bool _hasClock;
	float _theta = MathF.PI * 0.5f;
	float _sunElevation = NoonElevation;
	float _darkness;

	// host
	bool _hostReady;
	float _hostHour;
	RealTimeSince _sincePush;

	// client
	int _sampleStamp = -1;
	float _sample;
	TimeSince _sinceSample;

	public DayNight( Scene scene ) : base( scene )
	{
		if ( scene.IsEditor )
			return;

		Listen( Stage.StartUpdate, 5, Tick, "DayNight" );
		InitVisuals();
	}

	/// <summary>The hour of the day, 0 to 24, the same on every peer. Noon until the host's clock is known.</summary>
	public static float Hour => Current is { } s ? s._hour : 12f;

	/// <summary>Whether the host's clock has reached this peer yet.</summary>
	public static bool HasClock => Current is { } s && s._hasClock;

	/// <summary>The sun is down (from <see cref="Sunset"/> to <see cref="Sunrise"/>).</summary>
	public static bool IsNight => HasClock && IsNightAt( Hour );

	/// <summary>The sun's height in degrees: negative once it has set.</summary>
	public static float SunElevation => Current is { } s ? s._sunElevation : NoonElevation;

	/// <summary>0 in daylight, 1 at full night, easing through dusk and dawn. For things that fade in, like lamps.</summary>
	public static float Darkness => Current is { } s ? s._darkness : 0f;

	/// <summary>Dusk or darker: street lamp time, when headlights belong on.</summary>
	public static bool LightsOn => HasClock && SunElevation < LampsOnElevation;

	public static bool IsNightAt( float hour ) => hour >= Sunset || hour < Sunrise;

	/// <summary>"21:30" for 21.5.</summary>
	public static string FormatHour( float hour )
	{
		var minutes = (int)MathF.Floor( WrapHour( hour ) * 60f + 0.5f ) % (24 * 60);
		return $"{minutes / 60:00}:{minutes % 60:00}";
	}

	/// <summary>Host: jump the clock to <paramref name="hour"/> (wrapped into 0 to 24). Clients follow within a second.</summary>
	public static void SetHour( float hour )
	{
		if ( !Networking.IsHost || Current is not { } s || !float.IsFinite( hour ) )
			return;

		s._hostHour = WrapHour( hour );
		s._hostReady = true;

		if ( s._clock.IsValid() )
		{
			ComputeRates( out var dayRate, out var nightRate );
			s.Push( dayRate, nightRate );
		}
	}

	/// <summary>"21", "21.5" or "21:30" as an hour; false if it isn't one.</summary>
	public static bool TryParseHour( string text, out float hour )
	{
		hour = 0f;
		if ( string.IsNullOrWhiteSpace( text ) )
			return false;

		text = text.Trim();
		var colon = text.IndexOf( ':' );
		if ( colon > 0 )
		{
			if ( !int.TryParse( text[..colon], NumberStyles.Integer, CultureInfo.InvariantCulture, out var h )
				|| !int.TryParse( text[(colon + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var m )
				|| h < 0 || h > 24 || m < 0 || m > 59 )
				return false;

			hour = h + m / 60f;
			return true;
		}

		if ( !float.TryParse( text, NumberStyles.Float, CultureInfo.InvariantCulture, out hour ) || !float.IsFinite( hour ) )
			return false;

		return hour >= 0f && hour <= 24f;
	}

	/// <summary>
	/// <c>bongo_time</c> shows the time; <c>bongo_time 21</c> (or 21.5, 21:30) sets it. Runs on the host; setting
	/// needs <see cref="TimePermission"/> or admin (the host always may).
	/// </summary>
	[ConCmd( "bongo_time", ConVarFlags.Server, Help = "Show the time of day, or set it: bongo_time 21, bongo_time 6:30" )]
	public static void TimeCommand( Connection source, string hour = null )
	{
		if ( string.IsNullOrWhiteSpace( hour ) )
		{
			Reply( source, $"It's {FormatHour( Hour )}{(Paused ? " (paused)" : "")}. Day length {DayLengthMinutes:0.#} min, night {NightRatio:0.##} of the day." );
			return;
		}

		if ( !Permissions.Has( source, TimePermission ) )
		{
			Reply( source, "You're not allowed to change the time of day." );
			return;
		}

		if ( !TryParseHour( hour, out var value ) )
		{
			Reply( source, $"'{hour}' isn't an hour. Use 0 to 24, like 21, 21.5 or 21:30." );
			return;
		}

		SetHour( value );
		Log.Info( $"DayNight: {source?.DisplayName ?? "console"} set the time to {FormatHour( value )}" );
		Reply( source, $"Time set to {FormatHour( value )}." );
	}

	static void Reply( Connection source, string message )
	{
		if ( source is null || source == Connection.Local )
			Log.Info( message );
		else
			source.SendLog( LogLevel.Info, message );
	}

	void Tick()
	{
		if ( Networking.IsHost )
			HostTick();
		else
			ClientTick();

		_theta = ThetaAt( _hour );
		_sunElevation = ElevationAt( _theta );
		_darkness = 1f - Smooth( -8f, 6f, _sunElevation );

		TickVisuals();
	}

	void HostTick()
	{
		if ( !FindClock( out var searched ) )
		{
			if ( !searched )
				return;

			_clock = DayNightClock.Create( Scene );
			if ( !_hostReady )
				_hostHour = WrapHour( StartHour );
			_hostReady = true;
		}
		else if ( !_hostReady )
		{
			// we became host and the old host's clock is here: carry on from it
			_hostHour = WrapHour( _clock.SyncedHour );
			_hostReady = true;
		}

		ComputeRates( out var dayRate, out var nightRate );

		if ( !Paused )
			_hostHour = Advance( _hostHour, Time.Delta, dayRate, nightRate );

		if ( _sincePush >= PushInterval || _clock.Paused != Paused || _clock.DayRate != dayRate || _clock.NightRate != nightRate )
		{
			// made before the lobby was up (single player, then a server started): network it now
			if ( Networking.IsActive && !_clock.GameObject.Network.Active )
				_clock.GameObject.NetworkSpawn();

			Push( dayRate, nightRate );
		}

		_hour = _hostHour;
		_hasClock = true;
	}

	void Push( float dayRate, float nightRate )
	{
		_sincePush = 0;
		_clock.SyncedHour = _hostHour;
		_clock.DayRate = dayRate;
		_clock.NightRate = nightRate;
		_clock.Paused = Paused;
		_clock.Stamp++;
	}

	void ClientTick()
	{
		if ( !FindClock( out _ ) )
		{
			_hasClock = false;
			return;
		}

		if ( _clock.Stamp != _sampleStamp )
		{
			_sampleStamp = _clock.Stamp;
			_sample = WrapHour( _clock.SyncedHour );
			_sinceSample = 0;
		}

		_hour = _clock.Paused ? _sample : Advance( _sample, _sinceSample, _clock.DayRate, _clock.NightRate );
		_hasClock = true;

		// if the host leaves and this peer takes over, the clock carries on from here
		_hostHour = _hour;
		_hostReady = true;
	}

	/// <summary>The cached clock, or one found in the scene; <paramref name="searched"/> says a search ran and found none.</summary>
	bool FindClock( out bool searched )
	{
		searched = false;
		if ( _clock.IsValid() )
			return true;

		if ( _sinceClockSearch < 1f )
			return false;

		_sinceClockSearch = 0;
		_clock = Scene.GetAllComponents<DayNightClock>().FirstOrDefault();
		searched = !_clock.IsValid();
		return !searched;
	}

	/// <summary>Game hours per second by day and by night, from the cycle length and the night's share of it.</summary>
	static void ComputeRates( out float dayRate, out float nightRate )
	{
		var total = MathF.Max( 0.5f, float.IsFinite( DayLengthMinutes ) ? DayLengthMinutes : 48f ) * 60f;
		var ratio = Math.Clamp( float.IsFinite( NightRatio ) ? NightRatio : 0.667f, 0.05f, 20f );
		var daySeconds = total / (1f + ratio);
		var nightSeconds = total - daySeconds;

		dayRate = (Sunset - Sunrise) / daySeconds;
		nightRate = (24f - (Sunset - Sunrise)) / nightSeconds;
	}

	/// <summary><paramref name="hour"/> moved on by <paramref name="seconds"/>, at the day rate while the sun is up and the night rate while it's down.</summary>
	static float Advance( float hour, float seconds, float dayRate, float nightRate )
	{
		hour = WrapHour( hour );

		for ( var i = 0; i < 16 && seconds > 0f; i++ )
		{
			var day = hour >= Sunrise && hour < Sunset;
			var rate = day ? dayRate : nightRate;
			if ( !(rate > 0f) )
				break;

			var boundary = day ? Sunset : (hour >= Sunset ? 24f + Sunrise : Sunrise);
			var toBoundary = (boundary - hour) / rate;

			if ( seconds < toBoundary )
			{
				hour += seconds * rate;
				seconds = 0f;
			}
			else
			{
				hour = boundary;
				seconds -= toBoundary;
			}

			hour = WrapHour( hour );
		}

		return hour;
	}

	public static float WrapHour( float hour )
	{
		if ( !float.IsFinite( hour ) )
			return 12f;

		hour %= 24f;
		return hour < 0f ? hour + 24f : hour;
	}

	/// <summary>
	/// The sun's angle along its path: 0 at sunrise, pi/2 at midday, pi at sunset, and on round below the horizon
	/// through the night (3pi/2 halfway through it).
	/// </summary>
	static float ThetaAt( float hour )
	{
		if ( !IsNightAt( hour ) )
			return MathF.PI * (hour - Sunrise) / (Sunset - Sunrise);

		var intoNight = WrapHour( hour - Sunset ) / (24f - (Sunset - Sunrise));
		return MathF.PI * (1f + intoNight);
	}

	/// <summary>Degrees above the horizon for a path angle: the path is a great circle peaking at <see cref="NoonElevation"/>.</summary>
	static float ElevationAt( float theta )
	{
		var peak = MathF.Sin( NoonElevation * (MathF.PI / 180f) );
		return MathF.Asin( Math.Clamp( MathF.Sin( theta ) * peak, -1f, 1f ) ) * (180f / MathF.PI);
	}

	/// <summary>0 at or before <paramref name="from"/>, 1 at or after <paramref name="to"/> (either way round), eased between.</summary>
	static float Smooth( float from, float to, float x )
	{
		var t = Math.Clamp( (x - from) / (to - from), 0f, 1f );
		return t * t * (3f - 2f * t);
	}
}
