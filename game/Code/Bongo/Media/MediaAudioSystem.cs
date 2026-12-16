using Sandbox.Audio;

/// <summary>
/// bongo.game media, first slice: plays every <see cref="MediaSpeaker"/> this machine can hear (docs/media-radios-tvs.md,
/// "Built: first slice"). Each client runs its own <see cref="MusicPlayer"/> per speaker, at the speaker, through the
/// Game mixer (3D, distance falloff); nothing plays on a dedicated server.
///
/// - Only the nearest <see cref="MaxStreams"/> audible speakers play, the car you sit in first; a speaker out of range
///   is stopped and disposed, not just silent, so nothing streams that nobody hears.
/// - In the car: the radio plays 2D (<see cref="MusicPlayer.ListenLocal"/>) at full volume. Outside: 3D at the car,
///   heard to <see cref="MediaSpeaker.CarOutsideRange"/> at <see cref="CarOutsideVolume"/>. (The design's muffled
///   low-pass mixer isn't in this slice.)
/// - Per-player controls (saved on this machine): <c>bongo.media.volume</c>, <c>bongo.media.block</c> (hear only your own
///   radios and the car you're in: nothing anyone else picked is fetched) and <c>bongo.media.max_streams</c>.
///   <c>/music mute</c> mutes one speaker for you; <c>/music block</c> and <c>/music myvolume</c> set the others.
/// - Ambient radios (the map's business radios, <see cref="AmbientRadioSystem"/>) come last: they only fill slots players'
///   radios leave, at most <c>bongo.media.ambient_max_streams</c> of them, go quiet while a player's radio, car radio or
///   TV plays within <c>bongo.media.ambient_yield</c> of you, and play at <c>bongo.media.ambient_music</c> (0 = not fetched).
///   A stream that fails here is reported to the host, which moves that radio to its next station.
///
/// The link is checked with <see cref="Http.IsAllowed"/> on a worker thread first: <see cref="MusicPlayer.PlayUrl"/> does
/// the same check (a DNS lookup) on the calling thread and throws when it fails.
/// </summary>
public sealed class MediaAudioSystem : GameObjectSystem<MediaAudioSystem>
{
	[ConVar( "bongo.media.volume", ConVarFlags.Saved, Help = "Volume of radios and car radios on this machine, 0 to 1 (on top of each radio's own volume)." )]
	public static float MediaVolume { get; set; } = 0.6f;

	/// <summary>
	/// This machine hears <see cref="PreviewSpeaker"/> at <see cref="PreviewVolume"/> instead of its synced volume: the car
	/// radio picker's volume knob while the driver turns it, before the host hears the final value.
	/// </summary>
	public static MediaSpeaker PreviewSpeaker { get; set; }

	/// <summary>See <see cref="PreviewSpeaker"/>, 0 to 1.</summary>
	public static float PreviewVolume { get; set; }

	[ConVar( "bongo.media.block", ConVarFlags.Saved, Help = "1 = hear only your own radios and the car you're in; nothing other players pick is fetched or played." )]
	public static bool BlockOthers { get; set; } = false;

	[ConVar( "bongo.media.max_streams", ConVarFlags.Saved, Help = "At most this many radios play at once on this machine, nearest first (low-spec: 1 or 2)." )]
	public static int MaxStreams { get; set; } = 3;

	/// <summary>A car radio heard from outside plays this much quieter than inside.</summary>
	public const float CarOutsideVolume = 0.6f;

	/// <summary>A playing speaker keeps playing until this much past its range, so walking along the edge doesn't flap.</summary>
	const float RangeHysteresis = 1.15f;

	const float RankInterval = 0.25f;

	/// <summary>A falloff that stays loud near and fades smoothly; the engine's default drops to 4% by a fifth of the range.</summary>
	static readonly Curve Falloff = new( new Curve.Frame( 0f, 1f ), new Curve.Frame( 0.15f, 0.85f ), new Curve.Frame( 0.45f, 0.4f ), new Curve.Frame( 0.75f, 0.12f ), new Curve.Frame( 1f, 0f ) );

	public sealed class Playback
	{
		public string Url;
		public int PlayId;
		public MusicPlayer Player;
		public bool Stopped;
		public string Error;
		public bool SeekPending = true;
		public RealTimeSince Since;
	}

	readonly Dictionary<MediaSpeaker, Playback> _playing = new();
	readonly HashSet<MediaSpeaker> _wanted = new();
	readonly List<(MediaSpeaker Speaker, float Distance)> _candidates = new();
	readonly List<(MediaSpeaker Speaker, float Distance)> _ambientCandidates = new();
	bool _ambientYielding;
	RealTimeSince _sinceRank;

	public MediaAudioSystem( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 40, Tick, "MediaAudioSystem.Tick" );
	}

	public override void Dispose()
	{
		foreach ( var playback in _playing.Values ) StopPlayback( playback );
		_playing.Clear();
		_wanted.Clear();
		base.Dispose();
	}

	/// <summary>This machine's playback of a speaker, or null when it isn't playing here.</summary>
	public Playback For( MediaSpeaker speaker ) => speaker is not null && _playing.TryGetValue( speaker, out var playback ) ? playback : null;

	void Tick()
	{
		if ( Application.IsDedicatedServer ) return;

		if ( _sinceRank >= RankInterval )
		{
			_sinceRank = 0;
			Rank();
		}

		foreach ( var (speaker, playback) in _playing.ToList() )
		{
			if ( speaker.IsValid() && _wanted.Contains( speaker ) && playback.Url == speaker.Url && playback.PlayId == speaker.PlayId )
				continue;

			StopPlayback( playback );
			_playing.Remove( speaker );
		}

		foreach ( var speaker in _wanted )
		{
			if ( speaker.IsValid() && !_playing.ContainsKey( speaker ) )
				StartPlayback( speaker );
		}

		foreach ( var (speaker, playback) in _playing )
			UpdatePlayback( speaker, playback );
	}

	/// <summary>Which speakers this machine should be playing now: audible, not blocked, the nearest few.</summary>
	void Rank()
	{
		_wanted.Clear();
		_candidates.Clear();
		_ambientCandidates.Clear();
		var ambientOn = AmbientRadios.EffectiveMusicVolume > 0f && AmbientRadios.MaxStreams > 0;

		var listener = Scene.Camera.IsValid() ? Scene.Camera.WorldPosition : Vector3.Zero;
		var local = Player.FindLocalPlayer();
		var localSteamId = (long)(Connection.Local?.SteamId ?? default);

		foreach ( var speaker in Scene.GetAll<MediaSpeaker>() )
		{
			if ( !speaker.IsValid() || !speaker.IsPlaying || speaker.IsLocallyMuted ) continue;
			if ( speaker.Ambient && !ambientOn ) continue;

			var inside = IsInside( speaker, local );
			var mine = inside || (speaker.Kind == MediaSpeakerKind.Radio && speaker.OwnerSteamId == localSteamId);
			if ( BlockOthers && !mine ) continue;

			var distance = inside ? 0f : speaker.SoundPosition.Distance( listener );
			var range = speaker.Range * (_playing.ContainsKey( speaker ) ? RangeHysteresis : 1f);
			if ( distance > range ) continue;

			if ( speaker.Ambient ) _ambientCandidates.Add( (speaker, distance) );
			else _candidates.Add( (speaker, distance) );
		}

		var slots = Math.Max( 0, MaxStreams );
		var nearest = float.MaxValue;
		foreach ( var (speaker, distance) in _candidates.OrderBy( x => x.Distance ).Take( slots ) )
		{
			_wanted.Add( speaker );
			nearest = MathF.Min( nearest, distance );
		}

		// ambient radios: whatever slots are left, and none while players' media plays near you
		_ambientYielding = _ambientCandidates.Count > 0 && ShouldAmbientYield( listener, nearest );
		if ( _ambientYielding ) return;

		var ambientSlots = Math.Min( slots - _wanted.Count, Math.Max( 0, AmbientRadios.MaxStreams ) );
		foreach ( var (speaker, _) in _ambientCandidates.OrderBy( x => x.Distance ).Take( Math.Max( 0, ambientSlots ) ) )
			_wanted.Add( speaker );
	}

	/// <summary>
	/// A player's radio or car radio playing here (<paramref name="nearestPlayerRadio"/>), or a TV being watched here,
	/// within <c>bongo.media.ambient_yield</c> of the listener (15% more once yielding, so the edge doesn't flap).
	/// </summary>
	bool ShouldAmbientYield( Vector3 listener, float nearestPlayerRadio )
	{
		var yield = AmbientRadios.YieldDistance;
		if ( yield <= 0f ) return false;
		if ( _ambientYielding ) yield *= RangeHysteresis;

		if ( nearestPlayerRadio <= yield ) return true;

		if ( MediaTvSystem.Current is { } tvs )
			foreach ( var tv in Scene.GetAll<MediaTv>() )
				if ( tvs.IsWatching( tv ) && tv.WorldPosition.Distance( listener ) <= yield )
					return true;

		return false;
	}

	/// <summary>The local player sits somewhere in this speaker's car.</summary>
	static bool IsInside( MediaSpeaker speaker, Player local )
	{
		if ( speaker.Kind != MediaSpeakerKind.Car || !local.IsValid() || !local.IsSeated ) return false;
		return local.GetComponentInParent<FourWheelVehicle>( true ) is { } car && car.IsValid() && car.GameObject == speaker.GameObject;
	}

	void StartPlayback( MediaSpeaker speaker )
	{
		var playback = new Playback { Url = speaker.Url, PlayId = speaker.PlayId, Since = 0 };
		_playing[speaker] = playback;
		_ = StartAsync( speaker, playback );
	}

	async Task StartAsync( MediaSpeaker speaker, Playback playback )
	{
		// The DNS check off the main thread, so a slow lookup doesn't hitch the game. If the check itself can't run
		// there, PlayUrl below does it anyway (on this thread) and throws when the link isn't allowed.
		bool? allowed = null;
		try
		{
			var uri = new Uri( playback.Url );
			allowed = await GameTask.RunInThreadAsync( () => Http.IsAllowed( uri ) );
		}
		catch ( Exception ex )
		{
			Log.Info( $"[Media] Link check off the main thread failed ({ex.Message}); checking on play instead." );
		}

		await GameTask.MainThread();
		if ( playback.Stopped ) return;

		if ( allowed == false )
		{
			playback.Error = "the engine doesn't allow that link (an IP address, or a private or local address)";
			Log.Warning( $"[Media] Not playing <{playback.Url}>: {playback.Error}." );
			ReportIfAmbient( speaker, playback );
			return;
		}

		try
		{
			var player = MusicPlayer.PlayUrl( playback.Url );
			player.TargetMixer = Mixer.FindMixerByName( "Game" ) ?? Mixer.Default;
			player.Falloff = Falloff;
			player.Repeat = true;
			playback.Player = player;
			if ( speaker.IsValid() ) UpdatePlayback( speaker, playback );
		}
		catch ( Exception ex )
		{
			playback.Error = ex.Message;
			Log.Warning( $"[Media] Couldn't play <{playback.Url}>: {ex.Message}" );
			ReportIfAmbient( speaker, playback );
		}
	}

	/// <summary>An ambient radio's stream failed here: tell the host, which moves it to the next station (rate-limited there).</summary>
	static void ReportIfAmbient( MediaSpeaker speaker, Playback playback )
	{
		if ( speaker.IsValid() && speaker.Ambient && speaker.PlayId == playback.PlayId )
			speaker.ReportAmbientFailure( playback.PlayId );
	}

	void UpdatePlayback( MediaSpeaker speaker, Playback playback )
	{
		var player = playback.Player;
		if ( player is null ) return;

		var inside = IsInside( speaker, Player.FindLocalPlayer() );
		player.ListenLocal = inside;
		player.Position = inside ? Vector3.Forward * 32f : speaker.SoundPosition;
		player.Distance = inside ? 2000f : speaker.Range;

		var volume = (speaker == PreviewSpeaker ? PreviewVolume : speaker.Volume) * Math.Clamp( MediaVolume, 0f, 1f );
		if ( speaker.Kind == MediaSpeakerKind.Car && !inside ) volume *= CarOutsideVolume;
		if ( speaker.Ambient ) volume *= AmbientRadios.EffectiveMusicVolume;
		player.Volume = volume;

		// A file link: once its length is known, catch up with the host's clock. A live stream reports no length.
		if ( playback.SeekPending )
		{
			if ( player.Duration > 1f )
			{
				playback.SeekPending = false;
				var offset = (float)((Time.NowDouble - speaker.StartedAt) % player.Duration);
				if ( offset > 2f && offset < player.Duration - 1f ) player.Seek( offset );
			}
			else if ( playback.Since > 10f )
			{
				playback.SeekPending = false;
			}
		}
	}

	static void StopPlayback( Playback playback )
	{
		playback.Stopped = true;
		if ( playback.Player is null ) return;

		try
		{
			playback.Player.Stop();
			playback.Player.Dispose();
		}
		catch ( Exception ex )
		{
			Log.Warning( $"[Media] Stopping a stream: {ex.Message}" );
		}

		playback.Player = null;
	}

	/// <summary>This machine's playback, one line per speaker it knows, for /mediatest info and run_csharp.</summary>
	public string Describe()
	{
		var listener = Scene.Camera.IsValid() ? Scene.Camera.WorldPosition : Vector3.Zero;
		var lines = new List<string>();

		foreach ( var speaker in Scene.GetAll<MediaSpeaker>().Where( x => x.IsValid() ) )
		{
			var state = _playing.TryGetValue( speaker, out var playback )
				? playback.Player is { } p
					? $"playing here: t={p.PlaybackTime:0.0}s/{p.Duration:0.0}s vol={speaker.Volume * MediaVolume:0.00} dist={p.Distance:0} amp={p.Amplitude:0.000} title=\"{p.Title}\""
					: playback.Error is { } error ? $"failed here: {error}" : "starting here"
				: "not playing here";

			lines.Add( $"{speaker.Describe()} [{speaker.Kind}{(speaker.Ambient ? ", ambient" : "")}] {speaker.NowPlaying} on={speaker.On} {speaker.SoundPosition.Distance( listener ):0} units away, range {speaker.Range:0}: {state}" );
		}

		if ( _ambientYielding ) lines.Add( "ambient radios are quiet here: a player's radio or a TV plays nearby (bongo.media.ambient_yield)" );
		return lines.Count == 0 ? "No radios in the scene." : string.Join( "\n", lines );
	}
}
