using Bimp;
using Sandbox.Audio;

/// <summary>Why a screen is or isn't playing on this machine, for the TV panel and /mediatest info.</summary>
public enum TvViewState
{
	/// <summary>Nothing is on.</summary>
	Off,

	/// <summary>Playing here (or loading).</summary>
	Playing,

	/// <summary>The player chose Stop watching; remembered until they walk well away from it.</summary>
	OptedOut,

	/// <summary>In range, but the per-machine cap is used by nearer screens (or ones the player picked).</summary>
	OtherNearer,

	/// <summary>Further than its sound range.</summary>
	OutOfRange,

	/// <summary><c>bongo.media.block</c> is on and it isn't the player's own.</summary>
	Blocked,

	/// <summary>The player hasn't pressed E on it (and <c>bongo.media.tv_autowatch</c> is off, the default).</summary>
	NotPicked,

	/// <summary><c>bongo.media.tv_max_videos</c> is 0.</summary>
	VideosOff,

	/// <summary>The local player is dead (or has no body yet).</summary>
	Dead,

	/// <summary>The current video threw here; it isn't retried until something new is put on, or Watch is pressed.</summary>
	Failed,
}

/// <summary>
/// bongo.game media: this machine's TV viewing (docs/media-radios-tvs.md, "Built: TVs"; "Viewing and control
/// (2026-12-10)"). Viewing stays opt-in (2026-12-10, weighing everyone-in-range against abuse: "there's a lot of
/// potential for abuse, like for people to put harmful material on the screen, so it's probably for the best. Maybe we
/// could just kind of have it do like a blurred sort of preview."): a screen plays here, picture and sound, only once
/// the player presses E on it (or Watch in the C-menu panel, or puts a link on it), and only while the camera is
/// within its sound range (<see cref="MediaTv.Range"/>, plus 15% once playing so the edge doesn't flap). Everyone else
/// sees the blurred preview card (MediaTv.Display.cs) and hears nothing. <c>bongo.media.tv_autowatch</c> (off by
/// default) makes screens in range play without pressing anything, nearest first. A player can stop watching one,
/// mute it for themselves (the radios' local mute list), or block other people's media (<c>bongo.media.block</c>).
/// Nothing plays while the local player is dead, and every watch ends when they die or respawn ("if you die and
/// respawn it stops for you", 2026-12-09).
///
/// For 970-class machines (DEVELOPING.md: players' machines are the target):
/// - at most <c>bongo.media.tv_max_videos</c> screens (1 by default; the panel offers 2 for good machines) play at
///   once: the screens the player picked (the latest first; watching one more than the cap drops the oldest), then,
///   with auto-watch, the nearest; a screen already playing keeps its slot unless another is clearly nearer (15%);
/// - each asks for at most <c>bongo.media.tv_quality</c> lines: 1080 by default (2026-12-10: "I want to make 1080p
///   the default. If you're having like trouble with the quality ... choose a lesser option."), 720, 480 and 360 in the panel;
/// - out of range, over the cap, opted out or blocked, the player is disposed (nothing downloads or decodes) and the
///   screen shows its card; it picks up at the shared time when it plays again.
///
/// Playback is BIMP's (<see cref="BimpPlayback"/>, <see cref="MediaBackend"/>): the engine's VideoPlayer for files, its
/// own WebM segments for YouTube. Sound is 3D at the TV through the Game mixer, like radios, at the owner's volume times
/// <c>bongo.media.volume</c>; "mute for me" shares the radios' local mute list.
/// </summary>
public sealed class MediaTvSystem : GameObjectSystem<MediaTvSystem>
{
	[ConVar( "bongo.media.tv_max_videos", ConVarFlags.Saved, Help = "At most this many TVs play video at once on this machine, nearest first (0 = none, default 1, 2 for good machines, at most 3)." )]
	public static int MaxVideos { get; set; } = 1;

	[ConVar( "bongo.media.tv_quality", ConVarFlags.Saved, Help = "Highest video height TVs fetch on this machine: 1080 (default), 720, 480 or 360. Lower is easier on slower computers." )]
	public static int Quality { get; set; } = 1080;

	/// <summary>Off by default: viewing is opt-in (abuse, 2026-12-10). For players (or servers' guides) who want it.</summary>
	[ConVar( "bongo.media.tv_autowatch", ConVarFlags.Saved, Help = "1 = TVs that are on play by themselves while you're within their sound range, nearest first; 0 (default) = only ones you press E on." )]
	public static bool AutoWatch { get; set; } = false;

	/// <summary>The quality buttons in the TV panel.</summary>
	public static readonly int[] QualityChoices = [1080, 720, 480, 360];

	/// <summary>The "screens at once" buttons in the TV panel.</summary>
	public static readonly int[] MaxVideoChoices = [1, 2];

	/// <summary>The height asked for: the setting, kept between 144 and 1080.</summary>
	public static int EffectiveQuality => Math.Clamp( Quality <= 0 ? 1080 : Quality, 144, 1080 );

	/// <summary>How many screens may play here: the setting, 0 to 3.</summary>
	public static int EffectiveMaxVideos => Math.Clamp( MaxVideos, 0, 3 );

	/// <summary>A playing screen keeps playing until this much past its range.</summary>
	const float RangeHysteresis = 1.15f;

	/// <summary>A playing screen counts as this much nearer when ranking, so another must be clearly nearer to take its slot.</summary>
	const float PlayingStickiness = 0.85f;

	/// <summary>Stop watching is forgotten past this many times the range (it only matters with auto-watch on).</summary>
	const float ForgetDistance = 1.5f;

	const float RankInterval = 0.25f;

	sealed class Entry
	{
		public BimpPlayback Playback;

		/// <summary>A direct file's link, checked with Http.IsAllowed off the main thread before the engine sees it.</summary>
		public string CheckedUrl;
		public bool? Allowed;
		public bool Checking;
	}

	/// <summary>Screens the player picked by hand, by object id, oldest first; they come before nearer ones.</summary>
	readonly List<Guid> _picked = new();

	/// <summary>Screens the player stopped watching, until they walk away from them.</summary>
	readonly HashSet<Guid> _declined = new();

	/// <summary>Screens whose video threw here, by object id: the play id that failed and why.</summary>
	readonly Dictionary<Guid, (int PlayId, string Why)> _failed = new();

	readonly Dictionary<MediaTv, Entry> _playing = new();
	readonly HashSet<MediaTv> _wanted = new();
	readonly List<(MediaTv Tv, float Score)> _candidates = new();
	Guid _localPlayerId;
	bool _alive;
	RealTimeSince _sinceRank;
	bool _rankNow = true;

	/// <summary>Why a screen last stopped here by itself (died, an error), for the panel; cleared on the next Watch.</summary>
	public string LastStopReason { get; private set; }

	public MediaTvSystem( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 41, Tick, "MediaTvSystem.Tick" );
	}

	public override void Dispose()
	{
		foreach ( var entry in _playing.Values ) entry.Playback.Dispose();
		_playing.Clear();
		_wanted.Clear();
		_picked.Clear();
		base.Dispose();
	}

	/// <summary>Whether this machine plays the screen now (or is loading it).</summary>
	public bool IsWatching( MediaTv tv ) => tv.IsValid() && _wanted.Contains( tv );

	/// <summary>The player chose Stop watching on this screen.</summary>
	public bool IsOptedOut( MediaTv tv ) => tv.IsValid() && _declined.Contains( tv.GameObject.Id );

	/// <summary>This machine's playback of a TV, or null when it isn't playing here.</summary>
	public BimpPlayback For( MediaTv tv ) => tv is not null && _playing.TryGetValue( tv, out var entry ) ? entry.Playback : null;

	/// <summary>
	/// Watch this screen (this machine only): undoes Stop watching, and puts it first while in range. Past the cap
	/// (<c>bongo.media.tv_max_videos</c>), the oldest pick stops.
	/// </summary>
	public void Watch( MediaTv tv )
	{
		if ( !tv.IsValid() ) return;

		var id = tv.GameObject.Id;
		_declined.Remove( id );
		_failed.Remove( id );
		_picked.Remove( id );
		_picked.Add( id );
		LastStopReason = null;

		var max = Math.Max( 1, EffectiveMaxVideos );
		while ( _picked.Count > max )
		{
			_picked.RemoveAt( 0 );
			LastStopReason = max == 1 ? "You watch one screen at a time; the other one stopped." : $"You watch {max} screens at a time; the oldest one stopped.";
		}

		_rankNow = true;
	}

	/// <summary>Stop watching this screen (this machine only); E on it (or Watch in the C-menu panel) starts it again.</summary>
	public void StopWatching( MediaTv tv )
	{
		if ( !tv.IsValid() ) return;

		_picked.Remove( tv.GameObject.Id );
		_declined.Add( tv.GameObject.Id );
		_rankNow = true;
	}

	/// <summary>Why a screen is or isn't playing here.</summary>
	public TvViewState StateOf( MediaTv tv )
	{
		if ( !tv.IsValid() || !tv.HasMedia || tv.Content != TvContent.Video ) return TvViewState.Off;
		if ( _wanted.Contains( tv ) ) return TvViewState.Playing;
		if ( EffectiveMaxVideos <= 0 ) return TvViewState.VideosOff;
		if ( !_alive ) return TvViewState.Dead;

		var id = tv.GameObject.Id;
		if ( _failed.TryGetValue( id, out var failed ) && failed.PlayId == tv.PlayId ) return TvViewState.Failed;
		if ( _declined.Contains( id ) ) return TvViewState.OptedOut;
		if ( tv.SoundPosition.Distance( Listener ) > MediaTv.Range ) return TvViewState.OutOfRange;

		var picked = _picked.Contains( id );
		if ( !picked && MediaAudioSystem.BlockOthers && tv.OwnerSteamId != LocalSteamId ) return TvViewState.Blocked;
		if ( !picked && !AutoWatch ) return TvViewState.NotPicked;
		return TvViewState.OtherNearer;
	}

	/// <summary>
	/// Whether E on this screen should start watching it (rather than open its panel): it's on, in range and could play
	/// here, but doesn't (not picked, stopped watching, others nearer, blocked, or it failed and gets another try).
	/// </summary>
	public bool CanStartWatching( MediaTv tv ) => StateOf( tv ) is TvViewState.OptedOut or TvViewState.OtherNearer
		or TvViewState.NotPicked or TvViewState.Blocked or TvViewState.Failed;

	/// <summary>The error a <see cref="TvViewState.Failed"/> screen threw here.</summary>
	public string FailureOf( MediaTv tv ) =>
		tv.IsValid() && _failed.TryGetValue( tv.GameObject.Id, out var failed ) && failed.PlayId == tv.PlayId ? failed.Why : null;

	Vector3 Listener => Scene.Camera.IsValid() ? Scene.Camera.WorldPosition : Vector3.Zero;

	static long LocalSteamId => (long)(Connection.Local?.SteamId ?? default);

	void Tick()
	{
		if ( Application.IsDedicatedServer ) return;

		// dead: nothing plays; dying or a new body ends every watch ("if you die and respawn it stops for you")
		var local = Player.FindLocalPlayer();
		var alive = local.IsValid() && local.Health > 0;
		if ( !alive )
		{
			if ( _alive && _picked.Count > 0 ) LastStopReason = "You died, so the screen stopped for you. Press E on it to watch again.";
			if ( _alive ) _picked.Clear();
			_localPlayerId = default;
		}
		else if ( local.GameObject.Id != _localPlayerId )
		{
			if ( _localPlayerId != default && _picked.Count > 0 ) LastStopReason = "You respawned, so the screen stopped for you. Press E on it to watch again.";
			if ( _localPlayerId != default ) _picked.Clear();
			_localPlayerId = local.GameObject.Id;
		}

		if ( alive != _alive ) _rankNow = true;
		_alive = alive;

		if ( _rankNow || _sinceRank >= RankInterval )
		{
			_rankNow = false;
			_sinceRank = 0;
			Rank();
		}

		foreach ( var (tv, entry) in _playing.ToList() )
		{
			if ( tv.IsValid() && _wanted.Contains( tv ) ) continue;
			entry.Playback.Dispose();
			_playing.Remove( tv );
		}

		var mixer = Mixer.FindMixerByName( "Game" ) ?? Mixer.Default;
		foreach ( var tv in _wanted )
		{
			if ( !tv.IsValid() ) continue;

			if ( !_playing.TryGetValue( tv, out var entry ) )
			{
				entry = new Entry { Playback = new BimpPlayback() };
				var target = tv;
				entry.Playback.OnDuration = ( playId, duration ) => { if ( target.IsValid() ) target.ReportDuration( playId, duration ); };
				_playing[tv] = entry;
			}

			if ( !LinkAllowed( tv, entry ) ) continue;

			entry.Playback.PreferredHeight = EffectiveQuality;
			var muted = MediaSpeaker.LocallyMuted.Contains( tv.GameObject.Id );
			var volume = muted ? 0f : tv.Volume * Math.Clamp( MediaAudioSystem.MediaVolume, 0f, 1f );

			try
			{
				entry.Playback.Update( tv, tv.SoundPosition, true, volume, MediaTv.Range, mixer );
			}
			catch ( Exception ex )
			{
				// BIMP's backend reports its own failures; this is anything it didn't expect, once per item
				Log.Warning( $"[Media] TV playback: {ex.Message}" );
				entry.Playback.Dispose();
				_playing.Remove( tv );
				_failed[tv.GameObject.Id] = (tv.PlayId, ex.Message);
				LastStopReason = $"The {tv.KindName} couldn't play that here: {ex.Message}";
				_rankNow = true;
				break; // _wanted is stale now; the next tick ranks again
			}
		}
	}

	/// <summary>Which screens play here now: on, in range, not opted out or blocked; picked ones first, then the nearest.</summary>
	void Rank()
	{
		_wanted.Clear();
		_candidates.Clear();

		var listener = Listener;
		var localSteamId = LocalSteamId;
		var tvs = Scene.GetAll<MediaTv>().Where( x => x.IsValid() ).ToList();

		// forget opt-outs of screens that are gone or far behind; picks and failures of screens that are gone. A pick
		// out of range stays: it picks up at the shared time when the player comes back
		_declined.RemoveWhere( id => !tvs.Any( x => x.GameObject.Id == id && x.SoundPosition.Distance( listener ) <= MediaTv.Range * ForgetDistance ) );
		_picked.RemoveAll( id => !tvs.Any( x => x.GameObject.Id == id ) );
		foreach ( var id in _failed.Keys.Where( id => !tvs.Any( x => x.GameObject.Id == id ) ).ToList() ) _failed.Remove( id );

		var max = EffectiveMaxVideos;
		if ( !_alive || max <= 0 ) return;

		foreach ( var tv in tvs )
		{
			if ( !tv.HasMedia || tv.Content != TvContent.Video ) continue; // WebPage: not built (TvContent.WebPage)

			var id = tv.GameObject.Id;
			if ( _declined.Contains( id ) ) continue;
			if ( _failed.TryGetValue( id, out var failed ) && failed.PlayId == tv.PlayId ) continue;

			var playing = _playing.ContainsKey( tv );
			var distance = tv.SoundPosition.Distance( listener );
			if ( distance > MediaTv.Range * (playing ? RangeHysteresis : 1f) ) continue;

			var picked = _picked.IndexOf( id );
			if ( picked < 0 )
			{
				if ( !AutoWatch ) continue;
				if ( MediaAudioSystem.BlockOthers && tv.OwnerSteamId != localSteamId ) continue;
			}

			// picks first (the latest first), then by distance, a playing screen a little nearer than it is
			var score = picked >= 0 ? -1_000_000f + (_picked.Count - picked) : distance * (playing ? PlayingStickiness : 1f);
			_candidates.Add( (tv, score) );
		}

		foreach ( var (tv, _) in _candidates.OrderBy( x => x.Score ).Take( max ) )
			_wanted.Add( tv );
	}

	/// <summary>
	/// A direct file goes to the engine's VideoPlayer, which runs <see cref="Http.IsAllowed"/> (a DNS lookup) on this
	/// thread and throws when it fails. Check it on a worker first, as the radios do, so a slow lookup doesn't hitch.
	/// Play tokens (YouTube) are fetched by BIMP's own async requests.
	/// </summary>
	static bool LinkAllowed( MediaTv tv, Entry entry )
	{
		var url = tv.PlayUrl;
		if ( string.IsNullOrEmpty( url ) || Bimp.Resolver.PlayToken.IsToken( url ) ) return true;

		if ( entry.CheckedUrl != url )
		{
			entry.CheckedUrl = url;
			entry.Allowed = null;
			entry.Checking = false;
		}

		if ( entry.Allowed is { } known ) return known;
		if ( entry.Checking ) return false;

		entry.Checking = true;
		_ = CheckAsync( entry, url );
		return false;
	}

	static async Task CheckAsync( Entry entry, string url )
	{
		bool allowed;
		try
		{
			var uri = new Uri( MediaShare.CheckableUrl( url ) ); // an rtsp:// screen share is checked as the http BIMP tunnels it over
			allowed =await GameTask.RunInThreadAsync( () => Http.IsAllowed( uri ) );
		}
		catch ( Exception ex )
		{
			Log.Info( $"[Media] TV link check off the main thread failed ({ex.Message}); trying to play it anyway." );
			allowed = true;
		}

		await GameTask.MainThread();
		if ( entry.CheckedUrl != url ) return;

		entry.Allowed = allowed;
		entry.Checking = false;
		if ( !allowed ) Log.Warning( $"[Media] Not playing <{url}> on a TV: the engine doesn't allow that link (an IP address, or a private or local address)." );
	}

	/// <summary>This machine's TVs, one line each, for /mediatest info and run_csharp.</summary>
	public string Describe()
	{
		var listener = Listener;
		var lines = new List<string>();

		foreach ( var tv in Scene.GetAll<MediaTv>().Where( x => x.IsValid() ) )
		{
			var state = _playing.TryGetValue( tv, out var entry )
				? entry.Playback.Error is { } error ? $"failed here: {error}"
					: entry.Playback.HasVideo ? $"playing here: t={entry.Playback.Backend?.Time:0.0}s of {tv.MediaDuration:0}s (synced {tv.CurrentTime:0.0}s), {entry.Playback.Backend?.Width}x{entry.Playback.Backend?.Height}"
					: entry.Playback.IsLoading ? "loading here" : "starting here"
				: $"not playing here ({StateOf( tv )})";

			lines.Add( $"{tv.Describe()} {tv.NowShowing} play#{tv.PlayId} access={tv.Access} {tv.SoundPosition.Distance( listener ):0} units away: {state}" );
		}

		var settings = $"autowatch={AutoWatch} max_videos={EffectiveMaxVideos} quality={EffectiveQuality} block={MediaAudioSystem.BlockOthers}";
		return lines.Count == 0 ? $"No TVs in the scene. ({settings})" : string.Join( "\n", lines ) + $"\n({settings})";
	}
}
