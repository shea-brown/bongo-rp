using Bongo.RP.UI;
using Sandbox.UI;

/// <summary>
/// bongo.game: gang turf, first slice (docs/jobs-crime-and-trade.md, "Built: gang turf"; 2026-12-14: "almost
/// like a capture the flag sort of thing ... little flag stations ... you have to claim them ... sit there and claim
/// them for like a few minutes and it ... notifies whoever currently has it that it's being contested so they can come
/// try and defend it ... whoever wins gets to keep the territory").
///
/// Two gangs (<see cref="Gangs"/>: Red Gangster, Blue Gangster, and the Mob Boss with either). Each map has a few
/// capture points (<see cref="TurfPoints"/>). A gang with someone alive in a point's zone and no living rival there
/// fills its capture bar (<see cref="CaptureSeconds"/> from neutral, <see cref="TakeoverSeconds"/> from the rival);
/// both gangs inside pause it; the owners standing on it push it back; an empty point's bar drains slowly. When a bar
/// starts on a point a gang holds, every member of that gang gets a notice and a marker. A full bar gives the point to
/// the gang, tells the city and pays the members there. Owned points pay every member online a little every few
/// minutes, and the area around a point counts as that gang's turf (<see cref="SaleMultiplier"/>, for a drug-sale
/// bonus). Points aren't crimes: shooting each other is under the usual rules.
///
/// Host: the rules, on a 0.25 s tick, from its own list (<see cref="_points"/>); each point is mirrored to a networked
/// <see cref="TurfPointState"/>. Every client: the flags, rings, alert markers (GangSystem.Client.cs) and the HUD
/// (<see cref="TurfHud"/>). Ownership isn't saved: every server start (or map change) begins neutral.
/// </summary>
public sealed partial class GangSystem : GameObjectSystem<GangSystem>, ISceneStartup
{
	// ---- settings (server settings, Crime section) ----

	[Title( "Turf: Enabled" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 300 )]
	[ConVar( "bongo.turf.enabled", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Gang capture points: 1 = on. 0 = the flags stay up but nothing can be captured and turf pays nothing." )]
	public static bool Enabled { get; set; } = true;

	[Title( "Turf: Capture Seconds" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 301 ), Range( 5, 900 ), Step( 5 )]
	[ConVar( "bongo.turf.capture_seconds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds one gang member alone in the zone takes to claim a neutral capture point." )]
	public static float CaptureSeconds { get; set; } = 120f;

	[Title( "Turf: Takeover Seconds" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 302 ), Range( 5, 900 ), Step( 5 )]
	[ConVar( "bongo.turf.takeover_seconds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds one gang member alone in the zone takes to take a capture point the rival gang holds." )]
	public static float TakeoverSeconds { get; set; } = 150f;

	[Title( "Turf: Extra Member Speed" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 303 ), Range( 0, 2 ), Step( 0.05f )]
	[ConVar( "bongo.turf.extra_member_speed", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Each extra gang member in the zone speeds a capture (or a push-back) by this much (0.25 = +25% each), up to bongo.turf.max_speed." )]
	public static float ExtraMemberSpeed { get; set; } = 0.25f;

	[Title( "Turf: Most Speed" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 304 ), Range( 1, 5 ), Step( 0.25f )]
	[ConVar( "bongo.turf.max_speed", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "The fastest a crowd can capture, as a multiple of one member's speed." )]
	public static float MaxSpeed { get; set; } = 2f;

	[Title( "Turf: Defend Speed" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 305 ), Range( 0, 10 ), Step( 0.25f )]
	[ConVar( "bongo.turf.defend_speed", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Owners alone in their zone push a rival's capture bar back this many times faster than it filled." )]
	public static float DefendSpeed { get; set; } = 2f;

	[Title( "Turf: Empty Decay Seconds" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 306 ), Range( 10, 7200 ), Step( 10 )]
	[ConVar( "bongo.turf.decay_seconds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "With nobody in the zone, a capture bar drains from full to empty in this many seconds." )]
	public static float DecaySeconds { get; set; } = 600f;

	[Title( "Turf: Zone Radius" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 307 ), Range( 100, 2000 ), Step( 25 )]
	[ConVar( "bongo.turf.radius", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "A capture point's zone radius in units (350 = about 9 m), unless the point sets its own." )]
	public static float DefaultRadius { get; set; } = 350f;

	[Title( "Turf: Zone Height" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 308 ), Range( 50, 2000 ), Step( 25 )]
	[ConVar( "bongo.turf.height", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "How far above or below a capture point's ground a player still counts as in the zone (units)." )]
	public static float ZoneHeight { get; set; } = 250f;

	[Title( "Turf: Area Radius" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 309 ), Range( 0, 10000 ), Step( 100 )]
	[ConVar( "bongo.turf.area_radius", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "The area around a capture point that counts as its owner's turf (units; 2000 = about 50 m): shown on the gang HUD and used for the drug-sale bonus." )]
	public static float AreaRadius { get; set; } = 2000f;

	[Title( "Turf: Alert Cooldown" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 310 ), Range( 0, 900 ), Step( 5 )]
	[ConVar( "bongo.turf.alert_cooldown", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds before the owners are told again that the same capture point is being taken." )]
	public static float AlertCooldown { get; set; } = 60f;

	[Title( "Turf: Marker Seconds" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 311 ), Range( 0, 900 ), Step( 5 )]
	[ConVar( "bongo.turf.marker_seconds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds an alert's marker (and /turf's markers) stay on screen; an alert's goes early once the capture stops." )]
	public static float MarkerSeconds { get; set; } = 90f;

	[Title( "Turf: Capture Reward" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 312 ), Range( 0, 10000 ), Step( 25 )]
	[ConVar( "bongo.turf.capture_reward", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Paid to each member of the capturing gang alive in the zone when a capture point is taken." )]
	public static int CaptureReward { get; set; } = 250;

	[Title( "Turf: Income Per Point" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 313 ), Range( 0, 5000 ), Step( 5 )]
	[ConVar( "bongo.turf.income", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Every bongo.turf.income_minutes, each gang member online gets this much per capture point the gang holds." )]
	public static int IncomePerPoint { get; set; } = 40;

	[Title( "Turf: Income Minutes" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 314 ), Range( 1, 120 ), Step( 1 )]
	[ConVar( "bongo.turf.income_minutes", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Minutes between turf income payouts." )]
	public static float IncomeMinutes { get; set; } = 5f;

	[Title( "Turf: Drug Sale Bonus" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 315 ), Range( 0, 3 ), Step( 0.05f )]
	[ConVar( "bongo.turf.sale_bonus", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Selling drugs in your own gang's turf pays this much more (0.25 = +25%). Only where the drug code asks GangSystem.SaleMultiplier." )]
	public static float SaleBonus { get; set; } = 0.25f;

	// 2026-12-14: "we don't want them to be able to do it back and forth willy-nilly ... suddenly becoming the
	// leader of your enemies seems a little odd ... pick it whenever you take the job of mob boss, and then you can't
	// switch after that." The boss starts with the smaller gang and may switch once, within this window; then it's locked
	// until he leaves the job. Staff can still force it (/turftest).
	[Title( "Turf: Boss Choice Seconds" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 316 ), Range( 0, 600 ), Step( 10 )]
	[ConVar( "bongo.turf.boss_choice_seconds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds after taking the Mob Boss job in which he may switch gangs once with /gang; after that his gang is locked until he leaves the job." )]
	public static float BossChoiceSeconds { get; set; } = 120f;

	/// <summary>Seconds after the map has loaded before the points go up (so the map's floors are in for the flags).</summary>
	const float StartDelay = 3f;

	/// <summary>Staff's <c>/turf remove</c> and <c>/turftest</c> act on the nearest point within this many units.</summary>
	internal const float CommandReach = 1500f;

	// ---- host state ----

	/// <summary>Host: a point's rules state; <see cref="State"/> is its synced mirror.</summary>
	sealed class Point
	{
		public TurfSpot Spot;
		public int Index;
		public Vector3 Position;
		public float Radius;
		public Gang Owner;
		public Gang Capturer;
		public float Progress;
		public bool Contested;
		public int Red, Blue;
		public float AlertedAt = -1e6f;
		public bool Alerted;
		public TurfPointState State;
		public string Name => string.IsNullOrWhiteSpace( Spot.Name ) ? Spot.Id : Spot.Name.Trim();
	}

	readonly List<Point> _points = new();
	string _mapKey;
	string _mapName;
	string _pendingKey;
	RealTimeSince _sincePending;
	RealTimeSince _sinceTick;
	RealTimeSince _sinceSlowTick;
	RealTimeSince _sinceIncome;

	public GangSystem( Scene scene ) : base( scene )
	{
		if ( scene.IsEditor )
			return;

		Listen( Stage.StartUpdate, 17, Tick, "GangSystem" );
	}

	void ISceneStartup.OnClientInitialize()
	{
		if ( Application.IsDedicatedServer )
			return;

		// its own screen panel, like TerrorSystem's
		var ui = Scene.CreateObject();
		ui.Name = "Bongo Turf UI";
		ui.NetworkMode = NetworkMode.Never;
		ui.Components.Create<ScreenPanel>();
		ui.Components.Create<TurfHud>();
	}

	void Tick()
	{
		if ( Networking.IsHost && _sinceTick >= 0.25f )
		{
			var dt = MathF.Min( (float)_sinceTick, 1f );
			_sinceTick = 0;
			TickHost( dt );
		}

		if ( !Application.IsDedicatedServer )
			TickClient();
	}

	// ---- every peer: lookups ----

	/// <summary>Every point's synced state, in HUD order.</summary>
	public static IEnumerable<TurfPointState> States =>
		(Game.ActiveScene?.GetAll<TurfPointState>() ?? []).Where( x => x.IsValid() && !string.IsNullOrEmpty( x.PointId ) ).OrderBy( x => x.Index );

	/// <summary>The point whose zone <paramref name="position"/> is in, or null.</summary>
	public static TurfPointState ZoneAt( Vector3 position ) => States.FirstOrDefault( x => x.Contains( position, ZoneHeight ) );

	/// <summary>The owned point whose area (<see cref="AreaRadius"/>) covers <paramref name="position"/>, nearest first, or null.</summary>
	public static TurfPointState TurfAt( Vector3 position ) => States
		.Where( x => x.Owner != 0 && x.Position.WithZ( 0 ).Distance( position.WithZ( 0 ) ) <= MathF.Max( AreaRadius, x.Radius ) )
		.OrderBy( x => x.Position.Distance( position ) )
		.FirstOrDefault();

	/// <summary>How many points <paramref name="gang"/> holds.</summary>
	public static int PointsHeld( Gang gang ) => gang == Gang.None ? 0 : States.Count( x => x.OwnerGang == gang );

	/// <summary>
	/// Host or client: what a drug sale by <paramref name="seller"/> at <paramref name="where"/> is multiplied by: 1 plus
	/// <see cref="SaleBonus"/> in their own gang's turf, else 1. The drug buyer's one-line hook (not wired yet; Drugs/ is
	/// another branch's): <c>pay = (int)MathF.Round( pay * GangSystem.SaleMultiplier( data, state.Position ) );</c>
	/// </summary>
	public static float SaleMultiplier( PlayerData seller, Vector3 where )
	{
		if ( !Enabled ) return 1f;
		var gang = Gangs.GangOf( seller );
		if ( gang == Gang.None ) return 1f;
		return TurfAt( where )?.OwnerGang == gang ? 1f + MathF.Max( 0f, SaleBonus ) : 1f;
	}

	static bool IsAliveFree( PlayerData data )
	{
		var player = data.IsValid() ? data.Player : null;
		return player.IsValid() && player.Health > 0f && !player.IsDowned && !data.IsJailed;
	}

	static void Tell( PlayerData data, string icon, Color color, string text, float seconds = 4f )
	{
		if ( data?.Network.Owner is { } to )
			Notices.SendNotice( to, icon, color, text, seconds );
	}

	// ---- host: placing the points ----

	/// <summary>
	/// The map being played, as MapInstance loads it (the launch map when it follows the launch arguments). The
	/// dedicated server's MapInstance is named by the map's Workshop id (3840731227), which TurfPoints.MapKey maps to
	/// the ident through MapIdents; before that the server found no default points and no flags showed (
	/// 2026-12-15: "the gangster flags aren't in the dedicated server?"). With no MapInstance, the launch map.
	/// </summary>
	string LoadedMapName()
	{
		var maps = Scene.GetAllComponents<MapInstance>().ToList();
		if ( maps.Count == 0 )
			return Application.IsDedicatedServer && !string.IsNullOrWhiteSpace( LaunchArguments.Map ) ? LaunchArguments.Map : null;

		var map = maps.FirstOrDefault( m => m.IsValid() && m.IsLoaded );
		if ( map is null ) return null;
		return map.UseMapFromLaunch && !string.IsNullOrWhiteSpace( LaunchArguments.Map ) ? LaunchArguments.Map : map.MapName;
	}

	internal string MapName => _mapName;

	void UpdateMap()
	{
		var name = LoadedMapName();
		var key = TurfPoints.MapKey( name );
		if ( key == _mapKey ) return;

		if ( key != _pendingKey ) { _pendingKey = key; _sincePending = 0; }
		if ( key is not null && _sincePending < StartDelay ) return;

		_mapKey = key;
		_mapName = name;
		Rebuild( keepOwners: false );
	}

	/// <summary>
	/// Host: (re)reads this map's points and their synced states. <paramref name="keepOwners"/> keeps the owner of each
	/// point whose id survives (a <c>/turf reload</c>); after a code reload the old states' owners are adopted.
	/// </summary>
	internal int Rebuild( bool keepOwners )
	{
		var old = _points.ToDictionary( x => x.Spot.Id, StringComparer.OrdinalIgnoreCase );
		var leftovers = Scene.GetAll<TurfPointState>().Where( x => x.IsValid() ).ToList();
		_points.Clear();

		var spots = _mapKey is null ? new List<TurfSpot>() : TurfPoints.SpotsFor( _mapName );
		for ( var i = 0; i < spots.Count; i++ )
		{
			var spot = spots[i];
			var point = new Point
			{
				Spot = spot,
				Index = i,
				Position = spot.WorldPosition,
				Radius = spot.Radius > 0f ? spot.Radius : DefaultRadius,
			};

			if ( keepOwners && old.TryGetValue( spot.Id, out var before ) )
				point.Owner = before.Owner;
			else if ( old.Count == 0 && leftovers.FirstOrDefault( x => string.Equals( x.PointId, spot.Id, StringComparison.OrdinalIgnoreCase ) ) is { } adopted )
				point.Owner = adopted.OwnerGang; // a code reload: the system is new, the networked states aren't

			_points.Add( point );
		}

		foreach ( var stray in leftovers )
			stray.GameObject.Destroy();

		foreach ( var point in _points )
			Mirror( point );

		if ( _mapKey is not null )
			Log.Info( $"[Turf] {_points.Count} capture points on {_mapKey}: {string.Join( ", ", _points.Select( x => $"{x.Spot.Id} {x.Position}" ) )}" );

		return _points.Count;
	}

	/// <summary>Host: writes a point to its synced state, re-creating the state if it's gone (a map cleanup).</summary>
	void Mirror( Point point )
	{
		if ( !point.State.IsValid() )
			point.State = TurfPointState.Create( Scene, point.Spot.Id );

		var state = point.State;
		if ( state.Title != point.Name ) state.Title = point.Name;
		if ( state.Index != point.Index ) state.Index = point.Index;
		if ( state.Position != point.Position ) state.Position = point.Position;
		if ( state.Radius != point.Radius ) state.Radius = point.Radius;
		if ( state.Owner != (int)point.Owner ) state.Owner = (int)point.Owner;
		if ( state.Capturer != (int)point.Capturer ) state.Capturer = (int)point.Capturer;
		if ( state.Contested != point.Contested ) state.Contested = point.Contested;

		// a step of 0.2% is finer than any bar shows, and keeps the sync quiet while nothing moves
		var progress = MathF.Round( point.Progress * 500f ) / 500f;
		if ( MathF.Abs( state.Progress - progress ) > 0.0001f ) state.Progress = progress;
	}

	// ---- host: the rules ----

	void TickHost( float dt )
	{
		if ( _sinceSlowTick >= 1f )
		{
			_sinceSlowTick = 0;
			UpdateMap();
			UpdateBosses();
		}

		if ( _points.Count == 0 ) return;

		var members = Gangs.Online
			.Select( x => (Data: x, Gang: Gangs.GangOf( x )) )
			.Where( x => x.Gang != Gang.None && IsAliveFree( x.Data ) )
			.ToList();

		foreach ( var point in _points )
		{
			point.Red = point.Blue = 0;
			foreach ( var (data, gang) in members )
			{
				if ( !InZone( point, data.Player.WorldPosition ) ) continue;
				if ( gang == Gang.Red ) point.Red++;
				else point.Blue++;
			}

			if ( Enabled )
				Step( point, dt, members );

			Mirror( point );
		}

		if ( Enabled && IncomePerPoint > 0 && _sinceIncome >= MathF.Max( 1f, IncomeMinutes ) * 60f )
		{
			_sinceIncome = 0;
			PayIncome();
		}
		else if ( !Enabled )
		{
			_sinceIncome = 0;
		}
	}

	static bool InZone( Point point, Vector3 position ) =>
		MathF.Abs( position.z - point.Position.z ) <= ZoneHeight
		&& position.WithZ( 0 ).Distance( point.Position.WithZ( 0 ) ) <= point.Radius;

	static float Speed( int count ) =>
		count <= 0 ? 0f : MathF.Min( MathF.Max( 1f, MaxSpeed ), 1f + MathF.Max( 0f, ExtraMemberSpeed ) * (count - 1) );

	void Step( Point point, float dt, List<(PlayerData Data, Gang Gang)> members )
	{
		point.Contested = point.Red > 0 && point.Blue > 0;
		if ( point.Contested ) return; // paused

		var present = point.Red > 0 ? Gang.Red : point.Blue > 0 ? Gang.Blue : Gang.None;
		var speed = Speed( Math.Max( point.Red, point.Blue ) );
		var seconds = MathF.Max( 1f, point.Owner == Gang.None ? CaptureSeconds : TakeoverSeconds );

		if ( present == Gang.None )
		{
			// nobody there: the bar drains slowly
			if ( point.Progress > 0f )
			{
				point.Progress -= dt / MathF.Max( 1f, DecaySeconds );
				if ( point.Progress <= 0f ) ClearBar( point, held: false );
			}
			return;
		}

		if ( present == point.Owner )
		{
			// the owners on their own point push a rival's bar back
			if ( point.Progress > 0f )
			{
				point.Progress -= dt * speed * MathF.Max( 0f, DefendSpeed ) / seconds;
				if ( point.Progress <= 0f ) ClearBar( point, held: true );
			}
			return;
		}

		// a gang that doesn't hold it: first knock down the other gang's bar on a neutral point, then fill its own
		if ( point.Capturer != Gang.None && point.Capturer != present )
		{
			point.Progress -= dt * speed / seconds;
			if ( point.Progress > 0f ) return;
			point.Progress = 0f;
			point.Capturer = Gang.None;
		}

		if ( point.Capturer == Gang.None )
		{
			point.Capturer = present;
			point.Progress = 0f;
			Log.Info( $"[Turf] {Gangs.TheGang( present )} started taking {point.Spot.Id} ({point.Name}) from {Gangs.TheGang( point.Owner )}." );
			AlertOwners( point );
		}

		point.Progress += dt * speed / seconds;
		if ( point.Progress >= 1f )
			Capture( point, present, members );
	}

	/// <summary>Host: the bar is empty again. <paramref name="held"/>: the owners pushed it back themselves.</summary>
	void ClearBar( Point point, bool held )
	{
		var was = point.Capturer;
		point.Progress = 0f;
		point.Capturer = Gang.None;

		if ( point.Alerted && point.Owner != Gang.None )
		{
			foreach ( var member in Gangs.Members( point.Owner ) )
				Tell( member, "flag", Gangs.ColorOf( point.Owner ), held ? $"You held {point.Name}." : $"{Gangs.TheGang( was )} gave up on {point.Name}.", 4f );
		}

		point.Alerted = false;
		ClearAlertMarkers( point );
	}

	/// <summary>Host: a rival's bar has started on a point a gang holds: every member of that gang hears about it.</summary>
	void AlertOwners( Point point )
	{
		if ( point.Owner == Gang.None || point.Capturer == Gang.None ) return;

		// a bar that stops and starts again within the cooldown brings the markers back, without another notice
		var quiet = Time.Now - point.AlertedAt < MathF.Max( 0f, AlertCooldown );
		if ( !quiet ) point.AlertedAt = Time.Now;
		point.Alerted = true;

		var text = $"Your turf at {point.Name} is being taken by {Gangs.TheGang( point.Capturer )}!";
		foreach ( var member in Gangs.Members( point.Owner ) )
		{
			if ( !quiet )
			{
				Tell( member, "flag", Gangs.ColorOf( point.Capturer ), text, 7f );
				RpChatCommands.Reply( member.Network.Owner, $"[Turf] {text}" );
			}

			if ( MarkerSeconds > 0f && member.Network.Owner is { } to )
			{
				using ( Rpc.FilterInclude( to ) )
					RpcAlert( point.Spot.Id, MarkerSeconds );
			}
		}
	}

	void ClearAlertMarkers( Point point )
	{
		RpcClearAlert( point.Spot.Id );
	}

	/// <summary>Host: <paramref name="gang"/> has filled the bar: the point is theirs.</summary>
	void Capture( Point point, Gang gang, List<(PlayerData Data, Gang Gang)> members )
	{
		var previous = point.Owner;
		point.Owner = gang;
		point.Capturer = Gang.None;
		point.Progress = 0f;
		point.Alerted = false;
		ClearAlertMarkers( point );

		var line = previous == Gang.None
			? $"[Turf] The {Gangs.NameOf( gang )} gang claimed {point.Name}."
			: $"[Turf] The {Gangs.NameOf( gang )} gang took {point.Name} from the {Gangs.NameOf( previous )} gang.";
		RpChatCommands.Broadcast( line );

		var present = members.Where( x => x.Gang == gang && InZone( point, x.Data.Player.WorldPosition ) ).Select( x => x.Data ).ToList();
		Log.Info( $"[Turf] {Gangs.TheGang( gang )} captured {point.Spot.Id} ({point.Name}) from {Gangs.TheGang( previous )}; {present.Count} there: {string.Join( ", ", present.Select( x => $"{x.SteamId} {x.DisplayName}" ) )}" );

		foreach ( var other in Gangs.Online )
		{
			var mine = Gangs.GangOf( other );
			if ( mine == gang ) continue; // they get their own line below
			var text = mine == previous && previous != Gang.None
				? $"You lost {point.Name} to the {Gangs.NameOf( gang )} gang."
				: $"The {Gangs.NameOf( gang )} gang took {point.Name}.";
			Tell( other, "flag", Gangs.ColorOf( gang ), text, mine == previous ? 6f : 4f );
		}

		foreach ( var member in Gangs.Members( gang ) )
		{
			var paid = CaptureReward > 0 && present.Contains( member );
			if ( paid ) member.GiveMoney( CaptureReward );
			Tell( member, "flag", Gangs.ColorOf( gang ),
				paid ? $"{point.Name} is yours: +{MoneyFormatter.Format( CaptureReward )}" : $"Your gang took {point.Name}.", 5f );
		}
	}

	/// <summary>Host: turf income to every member online, per point their gang holds.</summary>
	void PayIncome()
	{
		foreach ( var gang in new[] { Gang.Red, Gang.Blue } )
		{
			var held = _points.Count( x => x.Owner == gang );
			if ( held == 0 ) continue;

			var amount = IncomePerPoint * held;
			var paid = 0;
			foreach ( var member in Gangs.Members( gang ) )
			{
				member.GiveMoney( amount );
				Tell( member, "payments", Color.Green, $"Turf income: +{MoneyFormatter.Format( amount )} ({held} point{(held == 1 ? "" : "s")})", 4f );
				paid++;
			}

			if ( paid > 0 )
				Log.Info( $"[Turf] Income: {paid} {Gangs.NameOf( gang )} members got {amount} each for {held} points." );
		}
	}

	/// <summary>Host: a Mob Boss with no gang gets the smaller one; anyone who isn't the boss any more loses his.</summary>
	void UpdateBosses()
	{
		foreach ( var data in Gangs.Online )
		{
			var boss = Gangs.IsMobBoss( data );
			if ( boss && data.BossGang is not (1 or 2) )
			{
				var gang = Gangs.Smaller( data );
				data.BossGang = (int)gang;
				data.BossGangChangedAt = Time.Now; // the choice window opens now
				data.BossGangSwitched = false;
				var other = gang == Gang.Red ? "blue" : "red";
				var window = JobManager.FormatCooldown( MathF.Max( 0f, BossChoiceSeconds ) );
				Tell( data, "flag", Gangs.ColorOf( gang ), BossChoiceSeconds > 0f
					? $"You lead the {Gangs.NameOf( gang )} gang. /gang {other} within {window} to lead the other one instead; then it's locked."
					: $"You lead the {Gangs.NameOf( gang )} gang.", 8f );
			}
			else if ( !boss && data.BossGang != 0 )
			{
				data.BossGang = 0;
			}
		}
	}

	/// <summary>Host: the Mob Boss switches gangs. Null when done, else why not.</summary>
	internal string SetBossGang( PlayerData data, Gang gang, bool force )
	{
		if ( !Gangs.IsMobBoss( data ) ) return "Only the Mob Boss picks a gang; gangsters take /red or /blue.";
		if ( gang == Gang.None ) return "Pick red or blue.";
		if ( data.BossGang == (int)gang ) return $"You already lead the {Gangs.NameOf( gang )} gang.";

		if ( !force )
		{
			var current = Gangs.NameOf( (Gang)data.BossGang );
			if ( data.BossGangSwitched ) return $"You already picked: you lead the {current} gang until you leave the job.";
			if ( Time.Now - data.BossGangChangedAt > MathF.Max( 0f, BossChoiceSeconds ) )
				return $"Too late to switch: you lead the {current} gang until you leave the job.";
		}

		data.BossGang = (int)gang;
		data.BossGangChangedAt = Time.Now;
		data.BossGangSwitched = true;
		Log.Info( $"[Turf] Mob Boss {data.SteamId} {data.DisplayName} now leads {Gangs.TheGang( gang )}." );
		RpChatCommands.Broadcast( $"[Turf] The Mob Boss now leads the {Gangs.NameOf( gang )} gang." );
		return null;
	}

	// ---- host: commands and tests ----

	Point Nearest( Vector3 position, float reach ) => _points
		.Where( x => x.Position.Distance( position ) <= reach )
		.OrderBy( x => x.Position.Distance( position ) )
		.FirstOrDefault();

	Point Find( string idOrName ) => _points.FirstOrDefault( x =>
		string.Equals( x.Spot.Id, idOrName, StringComparison.OrdinalIgnoreCase )
		|| x.Name.Contains( idOrName, StringComparison.OrdinalIgnoreCase ) );

	/// <summary>Host: the point named by <paramref name="query"/> (id or part of its name), else the nearest to <paramref name="position"/>.</summary>
	Point Resolve( string query, Vector3 position ) =>
		string.IsNullOrWhiteSpace( query ) ? Nearest( position, CommandReach ) : Find( query.Trim() );

	internal string IdNear( string query, Vector3 position ) => Resolve( query, position )?.Spot.Id;

	internal bool IsDefaultPoint( string id ) => TurfPoints.IsDefault( _mapName, id );

	/// <summary>Host: one line per point, for <c>/turf</c>.</summary>
	internal IEnumerable<string> List( Vector3 from )
	{
		foreach ( var point in _points )
		{
			var metres = (int)MathF.Round( point.Position.Distance( from ) * 0.0254f );
			var bar = point.Capturer != Gang.None && point.Progress > 0f
				? $", {Gangs.NameOf( point.Capturer )} taking it {(int)(point.Progress * 100f)}%{(point.Contested ? " (contested)" : "")}"
				: point.Contested ? ", contested" : "";
			yield return $"{point.Name}: {(point.Owner == Gang.None ? "neutral" : Gangs.NameOf( point.Owner ))}{bar}, {metres} m away";
		}
	}

	/// <summary>Host: puts a marker on every point on <paramref name="to"/>'s screen for <see cref="MarkerSeconds"/>.</summary>
	internal void MarkAll( Connection to )
	{
		if ( to is null || MarkerSeconds <= 0f ) return;
		using ( Rpc.FilterInclude( to ) )
			RpcMarkAll( MarkerSeconds );
	}

	/// <summary>Host (<c>/turftest owner</c>): sets a point's owner, clearing its bar.</summary>
	internal string SetOwner( string query, Vector3 position, Gang gang )
	{
		var point = Resolve( query, position );
		if ( point is null ) return null;

		point.Owner = gang;
		point.Capturer = Gang.None;
		point.Progress = 0f;
		point.Contested = false;
		point.Alerted = false;
		ClearAlertMarkers( point );
		Mirror( point );
		Log.Info( $"[Turf] Test: {point.Spot.Id} set to {Gangs.TheGang( gang )}." );
		return point.Name;
	}

	/// <summary>
	/// Host (<c>/turftest fill</c>): <paramref name="gang"/>'s bar on the point at <paramref name="fraction"/>, as if
	/// they'd been standing there, alerting the owners like a real start. Stand in the zone to finish it.
	/// </summary>
	internal string Fill( string query, Vector3 position, Gang gang, float fraction )
	{
		var point = Resolve( query, position );
		if ( point is null ) return null;
		if ( gang == Gang.None ) return null;
		if ( point.Owner == gang ) return $"{point.Name} is already {Gangs.NameOf( gang )}'s; /turftest owner none (or the rival) first.";

		var starting = point.Capturer != gang || point.Progress <= 0f;
		point.Capturer = gang;
		point.Progress = Math.Clamp( fraction, 0.01f, 0.999f );
		if ( starting ) AlertOwners( point );
		Mirror( point );
		Log.Info( $"[Turf] Test: {point.Spot.Id} bar set to {Gangs.NameOf( gang )} {point.Progress:P0}." );
		return $"{point.Name}: {Gangs.NameOf( gang )} bar at {(int)(point.Progress * 100f)}%. Stand in the zone to finish it.";
	}

	/// <summary>Host (<c>/turftest reset</c>): every point neutral, no bars.</summary>
	internal void ResetAll()
	{
		foreach ( var point in _points )
		{
			point.Owner = Gang.None;
			point.Capturer = Gang.None;
			point.Progress = 0f;
			point.Contested = false;
			point.Alerted = false;
			ClearAlertMarkers( point );
			Mirror( point );
		}
	}

	/// <summary>Host (<c>/turftest income</c>): pays turf income now and restarts the timer.</summary>
	internal void PayIncomeNow()
	{
		_sinceIncome = 0;
		PayIncome();
	}

	internal string Describe()
	{
		var red = _points.Count( x => x.Owner == Gang.Red );
		var blue = _points.Count( x => x.Owner == Gang.Blue );
		var redMembers = string.Join( ", ", Gangs.Members( Gang.Red ).Select( x => x.DisplayName ) );
		var blueMembers = string.Join( ", ", Gangs.Members( Gang.Blue ).Select( x => x.DisplayName ) );
		var nextIncome = MathF.Max( 0f, MathF.Max( 1f, IncomeMinutes ) * 60f - _sinceIncome );
		return $"Map {_mapKey ?? "none"}: {_points.Count} points, Red {red}, Blue {blue}. Red: {(redMembers.Length > 0 ? redMembers : "nobody")}. Blue: {(blueMembers.Length > 0 ? blueMembers : "nobody")}. "
			+ $"Capture {CaptureSeconds:0} s (takeover {TakeoverSeconds:0} s), radius {DefaultRadius:0}, reward {MoneyFormatter.Format( CaptureReward )}, income {MoneyFormatter.Format( IncomePerPoint )}/point every {IncomeMinutes:0.#} min (next in {JobManager.FormatCooldown( nextIncome )}){(Enabled ? "" : ". TURF IS OFF (bongo.turf.enabled 0)")}.";
	}
}
