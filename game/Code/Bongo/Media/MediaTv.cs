using Bimp;
using Bimp.Resolver;
using Sandbox.UI;

/// <summary>What a TV shows. Only <see cref="Video"/> is built; the rest is room for later.</summary>
public enum TvContent
{
	/// <summary>A YouTube link or a video file, played by each watcher through the vendored BIMP backend (VideoPlayer).</summary>
	Video,

	/// <summary>
	/// Not built (2026-12-10: "i wonder if tv could possibly just have a shared web browser sort of thing").
	/// Would be a WorldPanel with a WebPanel on the screen, the controller's URL synced, background mode out of range.
	/// <see cref="MediaTvSystem"/> plays nothing for it yet. docs/media-radios-tvs.md, "Built: TVs", "Later: a web page mode".
	/// </summary>
	WebPage,
}

/// <summary>What a <see cref="MediaTv"/> shows its picture on (docs/media-radios-tvs.md, "Built: flat screens and projectors").</summary>
public enum TvDisplay
{
	/// <summary>Sandbox's small CRT, the first TV (now sold as "Retro TV"): the picture through the CRT shader.</summary>
	Retro,

	/// <summary>The default TV: a 65" flat panel on its stand or on a wall (<see cref="MediaTvModels"/>), a plain unlit picture.</summary>
	FlatScreen,

	/// <summary>A projector: throws the picture onto the wall it points at (MediaTv.Display.cs).</summary>
	Projector,
}

/// <summary>
/// bongo.game media: TVs and projectors (docs/media-radios-tvs.md, "Built: TVs", "Built: flat screens and projectors").
/// Bought in the M menu shop (Media), placed where the buyer looks (MediaTv.Placing.cs), owned, physgunned by its owner,
/// shot apart by anyone. E on it opens the TV panel (<see cref="Bongo.Media.UI.TvPanel"/>). The hardware is
/// <see cref="Display"/>: a flat screen (the default), a projector, or the first slice's CRT ("Retro TV", Sandbox's
/// <c>models/sbox/home/tv/tv.vmdl</c>); what plays and who sees it is the same for all three.
///
/// The host owns what plays (<see cref="IBimpSyncedMedia"/>: the play url or token, title, start time, paused, length)
/// and resolves links with BIMP's resolver (vendored, game/Code/ThirdParty/Bimp). Viewing is opt-in ("Viewing and
/// control (2026-12-10)": we kept it for fear of abuse): a client fetches and plays the video only after E on it,
/// through <see cref="MediaTvSystem"/>, which also caps how many play at once and at what height; a player can stop
/// watching or mute it for themselves. Everyone else in view sees a blurred preview card (the video's thumbnail where
/// the site has one, "Press E to watch" and the title) and hears nothing: on flat screens and projectors, which draw
/// the picture on an unlit quad, and through the CRT's shader on the Retro TV (its screen material is swapped for
/// Sandbox's CRT shader with the frame in its <c>Color</c> attribute, as <c>TVEntity</c> does with a camera feed).
/// MediaTv.Display.cs and MediaTv.Preview.cs.
///
/// Who may change it, on the host: as the owner's <see cref="Access"/> allows (only them; them and the players they
/// share props with, the default; anyone nearby), and staff always (as radios).
/// </summary>
[Title( "Media TV" ), Category( "Bongo" ), Icon( "tv" )]
public sealed partial class MediaTv : Component, IBimpSyncedMedia, Component.IPressable, IPhysgunEvent, Component.IDamageable
{
	/// <summary>The CRT, "Retro TV" (the first slice's id, kept).</summary>
	public const string ShopId = "bongo/media/tv";

	public const string FlatShopId = "bongo/media/tv_flat";

	public const string ProjectorShopId = "bongo/media/projector";

	/// <summary>The CRT's price since the first slice (open question 7, unanswered: our "for a cost").</summary>
	public const int Price = 900;

	public const int FlatPrice = 1200;

	public const int ProjectorPrice = 1500;

	public const string ModelPath = "models/sbox/home/tv/tv.vmdl";

	/// <summary>Sandbox's CRT screen material (TVEntity's), loadable by path on every client.</summary>
	const string ScreenMaterialPath = "entities/sents/tv/materials/tv_crt_screen.vmat";

	/// <summary>The model's screen material: Sandbox's tv.prefab names "tv_surface", TVEntity's default is "screen".</summary>
	static readonly string[] ScreenMaterialNames = ["tv_surface", "screen"];

	/// <summary>
	/// Yaw added when placing. The model's screen faces +X (checked 2026-12-10 from its vertices: the +X end is the full
	/// 25 x 27 face, the -X end the narrower back), so 0 turns the screen to the buyer.
	/// </summary>
	public const float FrontYaw = 0f;

	/// <summary>Heard to about 25 m (the design's CRT TV range).</summary>
	public const float Range = 1000f;

	/// <summary>The screen fades out between 75% and 100% of this from the camera (TVEntity's numbers).</summary>
	const float MaxRenderDistance = 1024f;

	const float PixelGridScale = 512f;

	public static readonly ShopItem[] ShopItems =
	[
		new( ShopItemKind.Media, FlatShopId, "Flat screen TV", FlatPrice, "A 65-inch flat screen: aim at a wall to hang it there, anywhere else it stands where you look. Plays YouTube, Twitch and Kick links and video files. People nearby see a blurred preview and press E on it to watch (about 25 m). You choose who can change it." ),
		new( ShopItemKind.Media, ProjectorShopId, "Projector", ProjectorPrice, "Throws the picture onto the wall it points at, about 4 m wide (1.5 to 6 m, set in its panel). Aim at the ceiling to hang it there, at a wall to throw onto it, anywhere else it sits where you look. Same links and viewing as a TV; best in a dark room." ),
		new( ShopItemKind.Media, ShopId, "Retro TV", Price, "A small CRT with scanlines. Same links and viewing as the flat screen. E on it opens its panel." ),
	];

	/// <summary>The display a shop item places.</summary>
	public static TvDisplay DisplayFor( string id ) =>
		string.Equals( id, FlatShopId, StringComparison.OrdinalIgnoreCase ) ? TvDisplay.FlatScreen
		: string.Equals( id, ProjectorShopId, StringComparison.OrdinalIgnoreCase ) ? TvDisplay.Projector
		: TvDisplay.Retro;

	// ---- synced state (host) ----

	/// <summary>What it is; set once when it's placed. TVs placed before flat screens existed are CRTs (the default).</summary>
	[Sync( SyncFlags.FromHost )] public TvDisplay Display { get; set; }

	/// <summary>
	/// Flat screens: the middle of the glass, in this object's space (its scale applies). Projectors: the lens. Set when
	/// placed (MediaTv.Placing.cs).
	/// </summary>
	[Sync( SyncFlags.FromHost )] public Vector3 ScreenCenter { get; set; }

	/// <summary>The picture's facing in this object's space: its +X out of the glass (a projector: along the beam), +Z up.</summary>
	[Sync( SyncFlags.FromHost )] public Rotation ScreenRotation { get; set; } = Rotation.Identity;

	/// <summary>Flat screens: the glass, width by height, in this object's space.</summary>
	[Sync( SyncFlags.FromHost )] public Vector2 ScreenSize { get; set; }

	/// <summary>Projectors: hung from the ceiling, so the picture sits below the beam instead of above it.</summary>
	[Sync( SyncFlags.FromHost )] public bool CeilingMounted { get; set; }

	/// <summary>Projectors: the widest the picture may get (units); nearer walls give a smaller one. Set in the panel.</summary>
	[Sync( SyncFlags.FromHost )] public float ProjectionWidth { get; set; } = DefaultProjectionWidth;

	[Sync( SyncFlags.FromHost )] public TvContent Content { get; set; }
	[Sync( SyncFlags.FromHost )] public string SourceUrl { get; set; }
	[Sync( SyncFlags.FromHost )] public string PlayUrl { get; set; }
	[Sync( SyncFlags.FromHost )] public string Title { get; set; }
	[Sync( SyncFlags.FromHost )] public float MediaDuration { get; set; }
	[Sync( SyncFlags.FromHost )] public bool IsLive { get; set; }
	[Sync( SyncFlags.FromHost )] public bool SeekByReload { get; set; }
	[Sync( SyncFlags.FromHost )] public string Qualities { get; set; }
	[Sync( SyncFlags.FromHost )] public double StartTime { get; set; }
	[Sync( SyncFlags.FromHost )] public bool Paused { get; set; }
	[Sync( SyncFlags.FromHost )] public float PausedAt { get; set; }
	[Sync( SyncFlags.FromHost )] public int PlayId { get; set; }
	[Sync( SyncFlags.FromHost )] public int SeekId { get; set; }

	/// <summary>The owner's volume, 0 to 1, for everyone watching.</summary>
	[Sync( SyncFlags.FromHost )] public float Volume { get; set; } = MediaSpeaker.DefaultVolume;

	/// <summary>"Loading...", or why the last link didn't play; null otherwise.</summary>
	[Sync( SyncFlags.FromHost )] public string Status { get; set; }

	[Sync( SyncFlags.FromHost )] public long OwnerSteamId { get; set; }
	[Sync( SyncFlags.FromHost )] public string OwnerName { get; set; }
	[Sync( SyncFlags.FromHost )] public string ChangedBy { get; set; }

	/// <summary>Who put the current video on (RP name); pause, skip and volume don't move it.</summary>
	[Sync( SyncFlags.FromHost )] public string PutOnBy { get; set; }

	/// <summary>The owner's setting: who may change it (staff always can).</summary>
	[Sync( SyncFlags.FromHost )] public MediaAccess Access { get; set; } = MediaAccess.Shared;

	[Sync( SyncFlags.FromHost )] public float Health { get; set; } = 60f;

	public bool HasMedia => !string.IsNullOrEmpty( PlayUrl );

	public string NowShowing => HasMedia ? (string.IsNullOrWhiteSpace( Title ) ? MediaPolicy.LabelFor( SourceUrl ) : Title) : "Off";

	/// <summary>Where the synced timeline is now (seconds).</summary>
	public float CurrentTime => BimpPlayback.CurrentTime( this );

	/// <summary>
	/// Where it's heard from (and how far away it counts as): a projector's picture once this machine has placed it (the
	/// speakers go by the screen), else the set itself.
	/// </summary>
	public Vector3 SoundPosition => Display == TvDisplay.Projector && _hasImage ? _imagePosition : WorldPosition + WorldRotation.Up * 12f;

	/// <summary>"TV" or "projector", for tooltips, the panel, notices and the log.</summary>
	public string KindName => Display == TvDisplay.Projector ? "projector" : "TV";

	public bool IsMine => OwnerSteamId != 0 && OwnerSteamId == (long)(Connection.Local?.SteamId ?? default);

	public string Describe() => $"{OwnerName ?? "someone"}'s {KindName}";

	int _resolveToken;
	RealTimeSince _sinceTick;

	// ---- control (host) ----

	/// <summary>Host: whether this player may change what it shows (as <see cref="Access"/> allows; staff always).</summary>
	public bool CanControl( Connection caller ) => MediaAccessRules.Allows( Access, OwnerSteamId, caller );

	/// <summary>Host: the owner's (or staff's) "Who can change it". Not on the change cooldown; logged.</summary>
	public bool TrySetAccess( Connection by, MediaAccess access, out string reason )
	{
		reason = null;
		if ( !Networking.IsHost ) { reason = "Not the host."; return false; }
		if ( !MediaAccessRules.Choices.Contains( access ) ) { reason = "Unknown setting."; return false; }
		if ( !MediaAccessRules.CanSet( OwnerSteamId, by ) ) { reason = $"Only {OwnerName ?? "its owner"} can choose who changes this {KindName}."; return false; }

		Access = access;
		MediaPolicy.LogChange( by, Where(), $"who can change it: {access}" );
		return true;
	}

	bool CheckTurn( Connection by, out string reason )
	{
		reason = null;
		if ( !Networking.IsHost ) { reason = "Not the host."; return false; }

		if ( by is not null && !CanControl( by ) )
		{
			reason = MediaAccessRules.Refusal( Access, OwnerName, KindName );
			return false;
		}

		return MediaPolicy.TryTakeTurn( Staff.IsStaff( by ) ? null : by, out reason );
	}

	/// <summary>
	/// Host: resolves a link (already checked by <see cref="MediaPolicy.CheckTvLink"/>) with BIMP's resolver and shows it.
	/// The answer is (true, "Now showing ...") or (false, why); null message when a newer request replaced this one.
	/// </summary>
	public async Task<(bool Ok, string Message)> TryPlayAsync( Connection by, string url )
	{
		if ( !CheckTurn( by, out var reason ) ) return (false, reason);

		var token = ++_resolveToken;
		Status = "Loading...";
		ChangedBy = NameOf( by );

		try
		{
			var item = await BimpResolver.Instance.ResolveAsync( url, false );
			if ( token != _resolveToken || !this.IsValid() ) return (false, null);

			if ( item.AudioOnly )
			{
				Status = null;
				return (false, "That link has no picture. Play audio on a radio.");
			}

			StartItem( item, by );
			return (true, $"Now showing: {NowShowing}");
		}
		catch ( Exception ex )
		{
			if ( token != _resolveToken || !this.IsValid() ) return (false, null);

			var why = ex is ResolveException ? ex.Message : $"Couldn't load that link: {ex.Message}";
			Status = why;
			MediaPolicy.LogChange( by, Where(), $"refused <{url}>: {why}" );
			return (false, why);
		}
	}

	void StartItem( MediaQueueItem item, Connection by )
	{
		Content = TvContent.Video;
		SourceUrl = item.Url;
		PlayUrl = item.PlayUrl;
		Title = MediaPolicy.CleanTitle( item.Title ) ?? MediaPolicy.LabelFor( item.Url );
		MediaDuration = item.Duration;
		IsLive = item.IsLive;
		SeekByReload = item.SeekByReload;
		Qualities = item.Qualities;
		Paused = false;
		PausedAt = 0;
		// a link with a start time (?t=90) plays from there, the way a late joiner starts mid-way
		StartTime = Time.NowDouble - (item.IsLive ? 0 : Math.Max( 0, item.StartAt ));
		Status = null;
		PlayId++;
		ChangedBy = NameOf( by );
		PutOnBy = ChangedBy;
		MediaPolicy.LogChange( by, Where(), $"{Title} <{item.Url}>" );
	}

	/// <summary>Host: turns it off (stops the video for everyone watching).</summary>
	public bool TryStop( Connection by, out string reason )
	{
		if ( !CheckTurn( by, out reason ) ) return false;
		if ( !HasMedia && Status is null ) { reason = "It's already off."; return false; }

		Clear();
		ChangedBy = NameOf( by );
		MediaPolicy.LogChange( by, Where(), "off" );
		return true;
	}

	/// <summary>Host: off, whoever owns it (the owner leaving, the end of the video, staff).</summary>
	public void ForceOff( string why )
	{
		if ( !Networking.IsHost || (!HasMedia && Status is null) ) return;

		Clear();
		MediaPolicy.LogChange( null, Where(), $"off ({why})" );
	}

	void Clear()
	{
		_resolveToken++;
		SourceUrl = null;
		PlayUrl = null;
		Title = null;
		MediaDuration = 0;
		IsLive = false;
		SeekByReload = false;
		Qualities = null;
		Paused = false;
		PausedAt = 0;
		Status = null;
		PlayId++;
	}

	/// <summary>Host: pause or resume the shared timeline.</summary>
	public bool TrySetPaused( Connection by, bool paused, out string reason )
	{
		if ( !CheckTurn( by, out reason ) ) return false;
		if ( !HasMedia ) { reason = "Nothing is on."; return false; }
		if ( IsLive ) { reason = "A live stream can't be paused."; return false; }
		if ( Paused == paused ) return true;

		if ( paused )
		{
			// freeze where the host's own picture is, if it watches, so its video doesn't jump (BIMP's SetPaused)
			PausedAt = MediaTvSystem.Current?.For( this )?.LocalPlaybackPosition( this ) ?? CurrentTime;
			Paused = true;
		}
		else
		{
			StartTime = Time.NowDouble - PausedAt;
			Paused = false;
		}

		MediaPolicy.LogChange( by, Where(), paused ? $"paused at {PausedAt:0}s" : "resumed" );
		return true;
	}

	/// <summary>Host: jump to a time (seconds), for everyone watching.</summary>
	public bool TrySeek( Connection by, float time, out string reason )
	{
		if ( !CheckTurn( by, out reason ) ) return false;
		if ( !HasMedia ) { reason = "Nothing is on."; return false; }
		if ( IsLive ) { reason = "A live stream can't skip."; return false; }

		time = MathF.Max( 0, time );
		if ( MediaDuration > 0 ) time = MathF.Min( time, MediaDuration - 0.5f );

		if ( Paused ) PausedAt = time;
		else StartTime = Time.NowDouble - time;

		SeekId++;
		MediaPolicy.LogChange( by, Where(), $"seek {time:0}s" );
		return true;
	}

	/// <summary>Host: the owner's volume knob, 0 to 1.</summary>
	public bool TrySetVolume( Connection by, float volume, out string reason )
	{
		if ( !CheckTurn( by, out reason ) ) return false;

		Volume = Math.Clamp( volume, 0f, 1f );
		ChangedBy = NameOf( by );
		MediaPolicy.LogChange( by, Where(), $"volume {Volume:0.00}" );
		return true;
	}

	/// <summary>
	/// A watcher's player learned a direct file's length (the host can't know it until something loads it). Taken
	/// once per item, from anyone, only while the length is unknown (BIMP's ReportDuration).
	/// </summary>
	[Rpc.Host( NetFlags.Unreliable )]
	public void ReportDuration( int playId, float duration )
	{
		if ( playId != PlayId || MediaDuration > 0 || IsLive || SeekByReload ) return;
		if ( float.IsNaN( duration ) || duration <= 1f || duration > 60f * 60f * 12f ) return;
		MediaDuration = duration;
	}

	string Where() => $"{KindName} of {OwnerSteamId} {OwnerName} ({GameObject.Id})";

	static string NameOf( Connection by ) => by is null ? "staff" : PlayerData.For( by )?.DisplayName ?? by.DisplayName;

	// ---- host upkeep ----

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost ) return;
		if ( _sinceTick < 1f ) return;
		_sinceTick = 0;

		if ( !HasMedia ) return;

		// "channels of a player who leaves stop"
		if ( OwnerSteamId != 0 && !Connection.All.Any( x => (long)x.SteamId == OwnerSteamId ) )
		{
			ForceOff( "owner left" );
			return;
		}

		// no queue: at the end it goes off (by the synced clock, which works on a dedicated server too)
		if ( !Paused && !IsLive && MediaDuration > 0 && Time.NowDouble - StartTime >= MediaDuration + 2.0 )
			ForceOff( "ended" );
	}

	// ---- E, physgun, damage ----

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e )
	{
		var whose = IsMine ? $"Your {KindName}" : $"{OwnerName ?? "Someone"}'s {KindName}";
		var watching = MediaTvSystem.Current?.IsWatching( this ) == true;
		var what = HasMedia ? $"{NowShowing}{(watching ? "" : " (E to watch)")}" : "Off";
		return Display == TvDisplay.Projector
			? new IPressable.Tooltip( "Projector", "videocam", $"{whose}: {what}" )
			: new IPressable.Tooltip( "TV", "tv", $"{whose}: {what}" );
	}

	bool IPressable.CanPress( IPressable.Event e ) => true;

	/// <summary>
	/// Runs on the presser's machine. 2026-12-10: "pressing E on the TV to like start watching it should kind of be
	/// like the prerequisite to even getting to the rest of the menu". So E on a screen that's on but not playing here
	/// (stopped watching, another screen nearer, auto-view off, blocked) starts watching it and nothing else, as its card
	/// says ("Press E to watch"); E on one that plays here, or that's off, opens the panel (Stop watching is in there).
	/// Each change the panel makes is a host request.
	/// </summary>
	bool IPressable.Press( IPressable.Event e )
	{
		var player = e.Source.IsValid() ? e.Source.GameObject.Root.GetComponent<Player>() : null;
		if ( player.IsValid() && !player.IsProxy )
		{
			var viewing = MediaTvSystem.Current;
			var panelOnThis = Bongo.Media.UI.TvPanel.Current is { IsOpen: true } panel && panel.IsShowing( this );
			if ( !panelOnThis && viewing is not null && viewing.CanStartWatching( this ) )
			{
				viewing.Watch( this );
				Sound.Play( "sounds/ui/ui.select.sound" );
				return true;
			}

			Bongo.Media.UI.TvPanel.Toggle( this );
		}

		return true;
	}

	void IPhysgunEvent.OnPhysgunGrab( IPhysgunEvent.GrabEvent e )
	{
		var owner = GameObject.GetComponent<Ownable>()?.Owner;
		if ( owner is not null && e.Grabber != owner )
			e.Cancelled = true;
	}

	void IDamageable.OnDamage( in DamageInfo damage )
	{
		if ( !Networking.IsHost || GameObject.IsDestroyed || damage.Damage <= 0f ) return;

		Health -= damage.Damage;
		if ( Health > 0f ) return;

		MediaPolicy.LogChange( null, Where(), "destroyed" );
		PlayBreakEffects( WorldPosition );
		GameObject.Destroy();
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void PlayBreakEffects( Vector3 position )
	{
		if ( Application.IsDedicatedServer ) return;
		Sound.Play( "sounds/ui/ui.undo.sound", position );
	}

	// ---- the screen (each client) ----

	ModelRenderer _renderer;
	bool _screenReady;
	bool _hasSignal;
	RealTimeSince _sinceSignalChange;

	protected override void OnUpdate()
	{
		if ( Application.IsDedicatedServer ) return;

		// flat screens and projectors draw their own picture (MediaTv.Display.cs)
		if ( Display != TvDisplay.Retro ) return;

		if ( !EnsureScreen() ) return;

		var camera = Scene.Camera;
		var distance = camera.IsValid() ? Vector3.DistanceBetween( WorldPosition, camera.WorldPosition ) : 0f;
		var fadeStart = MaxRenderDistance * 0.75f;
		var distanceFade = 1f - MathX.Clamp( (distance - fadeStart) / (MaxRenderDistance - fadeStart), 0f, 1f );

		// on: the frame when this machine watches it, else the blurred preview card ("Viewing and control"); off: dark
		var on = HasMedia || Status == "Loading...";
		var texture = distanceFade > 0f ? MediaTvSystem.Current?.For( this )?.Texture : null;
		if ( texture is null && on && distanceFade > 0f ) texture = CardTexture();
		var signal = texture is not null;
		if ( signal != _hasSignal )
		{
			_hasSignal = signal;
			_sinceSignalChange = 0;
		}

		_renderer.Attributes.Set( "Color", texture ?? Texture.Black );
		_renderer.Attributes.Set( "HasSignal", signal ? 1f : 0f );
		_renderer.Attributes.Set( "ScreenOn", on ? 1f : 0f );
		_renderer.Attributes.Set( "TimeSinceSignalChange", (float)_sinceSignalChange );
		_renderer.Attributes.Set( "DistanceFade", distanceFade );
		_renderer.Attributes.Set( "Brightness", 1f );
		_renderer.Attributes.Set( "PixelGridScale", PixelGridScale );
	}

	/// <summary>Swaps the model's screen material for the CRT shader's, on this machine (as TVEntity does).</summary>
	bool EnsureScreen()
	{
		if ( _screenReady && _renderer.IsValid() ) return true;

		_renderer = GetComponentInChildren<ModelRenderer>( true );
		if ( !_renderer.IsValid() || _renderer.Model is null ) return false;

		var mats = _renderer.Model.Materials;
		if ( mats.IsDefaultOrEmpty ) return false;

		for ( var i = 0; i < mats.Length; i++ )
		{
			var name = mats[i]?.Name ?? "";
			if ( !ScreenMaterialNames.Any( x => name.Contains( x, StringComparison.OrdinalIgnoreCase ) ) ) continue;

			var screen = Material.Load( ScreenMaterialPath );
			if ( screen is null ) return false;

			if ( _renderer.SceneObject is { } sceneObject ) sceneObject.Batchable = false;
			_renderer.Materials.SetOverride( i, screen );
			_screenReady = true;
			return true;
		}

		return false;
	}
}
