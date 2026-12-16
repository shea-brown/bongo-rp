using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// Breakable windows (2026-12-03: "we got to have good glass breaking ... an essential thing").
///
/// Once the map has loaded, every peer turns the map's glass into <see cref="GlassPane"/>s
/// (<see cref="BuildingGlass"/>): the glass behind Rockford's 217 window-frame props and the glass built into
/// the buildings (shops, offices, the bank), 281 panes, plus three panes in each bus stop (<see cref="BusStopGlass"/>).
/// Each pane breaks locally, like Source's
/// func_breakable_surf: holes where it is hit, the rest stays; see <see cref="GlassPane"/> and <see cref="GlassFracture"/>.
///
/// Networking is light: the host owns a <see cref="WindowRegistry"/> holding, per damaged pane, its hit list
/// (a few bytes per hit). Damage on the host (bullets arrive there as hit claims, explosions and melee run
/// there) adds hits directly; a client that sees its own car, prop or player about to go through a pane
/// asks the host with an RPC (a hole the shape of its footprint; a car takes ordinary panes whole, <see cref="PaneMass"/>)
/// and lets it through locally meanwhile. Every peer replays each pane's hits with
/// the same seed, so all see the same holes and pieces; falling shards are local cosmetics. Late joiners
/// replay quietly (no sounds or shards for old damage).
///
/// After <see cref="WindowRegistry.RepairSeconds"/> from the first hit the host clears a pane's entry and it
/// grows back, once nobody is standing in the frame.
///
/// Panes have a type (<see cref="GlassType"/>, from the map's <see cref="DoorRules.GlassAreas"/>): ordinary,
/// laminated or bulletproof. The host turns each hit into what its type does (<see cref="GlassPane.Resolve"/>)
/// before storing it; bodies never push through laminated or bulletproof glass, and cars stop at bulletproof
/// glass like at a wall.
/// </summary>
public sealed class BreakableWindows : GameObjectSystem<BreakableWindows>
{
	const float ScanInterval = 2f;

	/// <summary>
	/// A player's body never breaks whole glass, however fast (2026-12-06: running into it shouldn't
	/// break it). A pane that's already been hit (shot, cracked, holed) gives way to a player pushing into it
	/// faster than this (towards it), walking included, and clears a player-sized hole, the way you walk out
	/// through a shot-up pane in Half-Life 2. Noclip never touches glass.
	/// </summary>
	public const float PlayerBreakSpeed = 150f;

	/// <summary>
	/// How shattered a pane must be before a player can push through it (2026-12-10, after running through the
	/// dealership glass: "if it's already shattered, you should be able to kind of push your way through. But I was
	/// running into it and just shattering it ... it just doesn't feel like it's tuned quite right"). One hit used to
	/// be enough, so a stray shard or a car's scrape next door let a runner through. Now: some of its glass has
	/// fallen out (less than this much is left), or ...
	/// </summary>
	public const float PlayerPushAttached = 0.9f;

	/// <summary>... it has taken at least this many hits (shot up).</summary>
	public const int PlayerPushHits = 3;

	/// <summary>Players may push through shattered glass at all (0: bodies never break glass).</summary>
	[ConVar( "bongo.glass_players_break", ConVarFlags.Replicated | ConVarFlags.Server, Help = "1 (default): a player can push through glass that's already shattered (some fallen out, or shot 3+ times). 0: bodies never break glass." )]
	public static bool PlayersBreakHitGlass { get; set; } = true;

	/// <summary>The hole a player makes: half width and half height.</summary>
	static readonly Vector2 PlayerHole = new( 18f, 38f );

	/// <summary>A physics object hitting the glass faster than this breaks it if heavy enough...</summary>
	public const float PropBreakSpeed = 140f;

	/// <summary>
	/// ...mass times speed (towards the glass) to tear a hole the shape of its footprint (a car through a
	/// storefront leaves a car-shaped hole); below it a fast prop only cracks the glass.
	/// </summary>
	public const float PropHoleMomentum = 2200f;

	/// <summary>Extra margin around a body's footprint, so it clears the hole it tears.</summary>
	const float FootprintMargin = 5f;

	/// <summary>
	/// A body's hole reaches down to the bottom of the glass when its footprint ends less than this above it.
	/// The Saba's collider starts 14 units up and its tyres are 26 to 29 across, so its hole stopped 9 units up.
	/// </summary>
	const float SillReach = 24f;

	/// <summary>One mover hit per pane per this long (a car keeps "approaching" while it goes through).</summary>
	const float MoverCooldown = 0.4f;

	/// <summary>A small prop needs this much mass times speed to crack the glass at all.</summary>
	public const float PropCrackMomentum = 250f;

	/// <summary>Props lighter than this (kg) crack whole glass first, however fast they're thrown.</summary>
	public const float PropLightMass = 15f;

	/// <summary>
	/// A body this heavy (kg: any car, the Saba is 1400) going faster than <see cref="PropBreakSpeed"/> takes every
	/// ordinary pane its path reaches whole, before it touches it (2026-12-10: "it's a freaking car ... You
	/// should be able to drive through seamlessly"). A car-shaped hole cut where the car was when the check saw it
	/// didn't cover where it went: a car at an angle slid along the glass while crossing it and its rear corner caught
	/// the edge of the hole, a static collider, and stopped dead.
	/// </summary>
	public const float PaneMass = 200f;

	const float MoverInterval = 0.05f;
	const float MoverLookahead = 0.12f;
	const float GridCell = 512f;

	readonly Dictionary<string, GlassPane> _panes = new();
	readonly Dictionary<(int, int, int), List<GlassPane>> _grid = new();
	readonly List<GlassPane> _rimWatch = new();
	readonly List<Player> _players = new();
	readonly List<Rigidbody> _bodies = new();
	readonly Dictionary<string, float> _requested = new();
	readonly Dictionary<GlassPane, float> _moverHits = new();
	readonly Dictionary<Collider, List<GlassPane>> _frameOwners = new();

	RealTimeSince _sinceScan;
	RealTimeSince _sinceRepairCheck;
	RealTimeSince _sinceFullSync;
	RealTimeSince _sinceMovers;
	float _lookahead = MoverLookahead;
	RealTimeSince _sinceMoverRefresh;
	RealTimeSince _sinceRegistryLookup;
	int _lastMeshCount = -1;
	int _builtMeshCount = -1;
	bool _built;
	WindowRegistry _registry;
	WindowRegistry _syncedRegistry;
	RealTimeSince _sinceRegistrySeen;
	int _seenVersion = -1;

	/// <summary>State that arrives this soon after we first see the registry is history (a join's snapshot).</summary>
	const float HistorySeconds = 3f;

	public BreakableWindows( Scene scene ) : base( scene )
	{
		if ( scene.IsEditor )
			return;

		_sinceScan = ScanInterval;
		Listen( Stage.StartUpdate, 0, Tick, "BreakableWindows" );
	}

	public IReadOnlyDictionary<string, GlassPane> Panes => _panes;

	void Tick()
	{
		if ( !_built || _sinceScan >= ScanInterval * 5f )
		{
			if ( _sinceScan >= ScanInterval )
			{
				_sinceScan = 0;
				Scan();
			}
		}

		if ( _panes.Count == 0 )
			return;

		var registry = Registry();
		if ( registry is not null && (registry.Version != _seenVersion || registry != _syncedRegistry || _sinceFullSync > 1f) )
			SyncAll( registry );

		for ( var i = _rimWatch.Count - 1; i >= 0; i-- )
		{
			var pane = _rimWatch[i];
			if ( !pane.IsValid() || !pane.HasPendingRim )
			{
				_rimWatch.RemoveAt( i );
				continue;
			}

			pane.TickRim();
		}

		if ( _sinceMovers >= MoverInterval )
		{
			// look at least two checks ahead, so a long frame can't let something reach the glass between two checks
			_lookahead = MathF.Max( MoverLookahead, MathF.Min( (float)_sinceMovers * 2.5f, 0.4f ) );
			_sinceMovers = 0;
			CheckMovers();
		}

		if ( Networking.IsHost && registry is not null && _sinceRepairCheck > 1f )
		{
			_sinceRepairCheck = 0;
			registry.RepairDue( this );
		}
	}

	WindowRegistry Registry()
	{
		if ( _registry.IsValid() )
			return _registry;

		if ( _sinceRegistryLookup < 1f )
			return null;

		_sinceRegistryLookup = 0;
		_registry = Scene.GetAllComponents<WindowRegistry>().FirstOrDefault();

		if ( !_registry.IsValid() && Networking.IsHost )
			_registry = WindowRegistry.Create( Scene );

		return _registry.IsValid() ? _registry : null;
	}

	void SyncAll( WindowRegistry registry )
	{
		// the first state we see from a registry is history (we just joined, or it was just made): no effects
		if ( registry != _syncedRegistry )
			_sinceRegistrySeen = 0;

		var effects = registry == _syncedRegistry && _sinceRegistrySeen > HistorySeconds;
		_syncedRegistry = registry;
		_seenVersion = registry.Version;
		_sinceFullSync = 0;

		foreach ( var pane in _panes.Values )
		{
			if ( !pane.IsValid() )
				continue;

			registry.Damage.TryGetValue( pane.Key, out var state );
			pane.SyncTo( state ?? "", effects );
		}
	}

	/// <summary>Host: bring one pane up to date right away (so the next pellet of a volley sees the hole).</summary>
	internal void SyncNow( WindowRegistry registry, string key )
	{
		if ( !_panes.TryGetValue( key, out var pane ) || !pane.IsValid() )
			return;

		registry.Damage.TryGetValue( key, out var state );
		pane.SyncTo( state ?? "", registry == _syncedRegistry && _sinceRegistrySeen > HistorySeconds );
	}

	void Scan()
	{
		if ( _built )
		{
			if ( _panes.Count > 0 )
			{
				// the map went away (map change, play restart): start over
				if ( _panes.Values.Any( p => p.IsValid() && p.SourceIsValid ) )
					return;

				foreach ( var pane in _panes.Values )
				{
					if ( pane.IsValid() )
						pane.GameObject.Destroy();
				}
			}
			else if ( Scene.GetAllComponents<MeshComponent>().Count() == _builtMeshCount )
			{
				// a map without glass: look again only if its meshes change
				return;
			}

			Reset();
		}

		// a code hotload makes a new system while the panes we built are still in the scene
		var existing = Scene.GetAllComponents<GlassPane>().Where( p => p.IsValid() && p.Key is not null && p.SourceIsValid ).ToList();
		if ( existing.Count > 0 )
		{
			foreach ( var pane in existing )
				Add( pane );

			_built = true;
			Log.Info( $"BreakableWindows: picked up {_panes.Count} glass panes already in the scene" );
			return;
		}

		var maps = Scene.GetAllComponents<MapInstance>().ToList();
		if ( maps.Count > 0 && !maps.Any( m => m.IsValid() && m.IsLoaded ) )
			return;

		// wait until the map's meshes have stopped arriving
		var meshCount = Scene.GetAllComponents<MeshComponent>().Count();
		var settled = meshCount > 0 && meshCount == _lastMeshCount;
		_lastMeshCount = meshCount;
		if ( !settled )
			return;

		var result = BuildingGlass.Build( Scene );
		foreach ( var pane in result.Panes )
			Add( pane );

		// the bus stops' glass: ordinary panes like the buildings' (docs/world-react.md, "Bus stops")
		foreach ( var pane in BusStopGlass.Build( Scene ).Panes )
			Add( pane );

		_built = true;
		_builtMeshCount = meshCount;
		Log.Info( $"BreakableWindows: {result.Panes.Count} glass panes ({result.AtWindowProps} in window frames, {result.Panes.Count - result.AtWindowProps} built into buildings); cut {result.CutFaces} of {result.GlassFaces} glass faces from {result.MeshesEdited} meshes, {result.Remembered} panes remembered from meshes already cut, left {result.LeftAlone} single-sided ones; {result.SplitSlabs} slabs split into {result.SplitPanes} sections; {result.Bulletproof} bulletproof, {result.Laminated} laminated, {result.ExtraGlass} from buildings' extra glass materials" );
	}

	void Reset()
	{
		_panes.Clear();
		_grid.Clear();
		_rimWatch.Clear();
		_moverHits.Clear();
		_frameOwners.Clear();
		_built = false;
		_lastMeshCount = -1;
		_syncedRegistry = null;
		_seenVersion = -1;
	}

	void Add( GlassPane pane )
	{
		if ( !_panes.TryAdd( pane.Key, pane ) )
			return;

		if ( pane.Frames is { } frames )
		{
			foreach ( var frame in frames )
			{
				if ( !frame.IsValid() )
					continue;

				if ( !_frameOwners.TryGetValue( frame, out var owners ) )
					_frameOwners[frame] = owners = new List<GlassPane>( 2 );

				owners.Add( pane );
			}
		}

		// a pane can straddle grid cells: register it in each cell its box touches
		var center = pane.WorldCenter;
		var reach = pane.Size * 0.5f + 8f;
		var min = Cell( center - reach );
		var max = Cell( center + reach );
		for ( var x = min.Item1; x <= max.Item1; x++ )
		for ( var y = min.Item2; y <= max.Item2; y++ )
		for ( var z = min.Item3; z <= max.Item3; z++ )
		{
			if ( !_grid.TryGetValue( (x, y, z), out var list ) )
				_grid[(x, y, z)] = list = new List<GlassPane>( 4 );

			list.Add( pane );
		}
	}

	static (int, int, int) Cell( Vector3 p ) => ((int)MathF.Floor( p.x / GridCell ), (int)MathF.Floor( p.y / GridCell ), (int)MathF.Floor( p.z / GridCell ));

	/// <summary>
	/// Whether any pane holding this window-frame collider has it open (<see cref="GlassPane.OpensFrames"/>): a slab
	/// split by a bar is several panes sharing one frame prop.
	/// </summary>
	internal bool FrameOpen( Collider frame )
	{
		if ( !_frameOwners.TryGetValue( frame, out var owners ) )
			return false;

		foreach ( var pane in owners )
		{
			if ( pane.IsValid() && pane.OpensFrames )
				return true;
		}

		return false;
	}

	public bool IsPane( string key ) => _panes.ContainsKey( key );

	public GlassPane Pane( string key ) => _panes.TryGetValue( key, out var pane ) ? pane : null;

	internal void WatchRim( GlassPane pane )
	{
		if ( !_rimWatch.Contains( pane ) )
			_rimWatch.Add( pane );
	}

	/// <summary>
	/// Report a hit on <paramref name="pane"/> at pane-local <paramref name="point"/>; for an area hit
	/// (<see cref="GlassPane.FlagArea"/>), <paramref name="radius"/> is the region's half size. What made it and how
	/// hard (damage, or a body's momentum) are for laminated and bulletproof glass (<see cref="GlassPane.Resolve"/>).
	/// </summary>
	public void RequestHit( GlassPane pane, Vector2 point, int flags, Vector2 radius, GlassHitKind kind, float strength )
	{
		if ( !pane.IsValid() || pane.IsBroken )
			return;

		var registry = Registry();
		if ( registry is null )
			return;

		if ( Networking.IsHost )
		{
			registry.HostAddHit( pane.Key, point, flags, radius, kind, strength );
			return;
		}

		// clients: one request per pane per short while (a held trigger, or every frame of contact)
		var now = Time.Now;
		if ( _requested.TryGetValue( pane.Key, out var last ) && now - last < 0.06f )
			return;

		_requested[pane.Key] = now;
		registry.RequestHit( pane.Key, point, flags, radius, (int)kind, strength );
	}

	// ---------------------------------------------------------------------------------------------
	// Players running through the glass, cars and thrown props: checked by whoever simulates them

	void CheckMovers()
	{
		if ( _sinceMoverRefresh > 1f )
		{
			_sinceMoverRefresh = 0;
			_players.Clear();
			_bodies.Clear();
			foreach ( var player in Scene.GetAllComponents<Player>() )
				_players.Add( player );
			foreach ( var body in Scene.GetAllComponents<Rigidbody>() )
			{
				// not shards, and not players: a player's controller has a Rigidbody too, and counting it as a
				// heavy prop is how noclipping through a window shattered it (2026-12-03)
				if ( body.GameObject.Tags.Has( "debris" ) || body.GameObject.Tags.Has( "player" ) )
					continue;

				if ( body.GameObject.Components.Get<PlayerController>( FindMode.EverythingInSelfAndAncestors ) is not null
					|| body.GameObject.Components.Get<Player>( FindMode.EverythingInSelfAndAncestors ) is not null )
					continue;

				// cars are checked every time, below
				if ( body.GameObject.Components.Get<FourWheelVehicle>( FindMode.EnabledInSelf ) is not null )
					continue;

				_bodies.Add( body );
			}
		}

		foreach ( var player in _players )
		{
			if ( !PlayersBreakHitGlass )
				break;

			if ( !player.IsValid() || player.IsProxy || !player.Controller.IsValid() )
				continue;

			// noclip goes through glass without touching it
			if ( player.IsNoclipping || player.Controller.Mode is NoclipMoveMode || player.GameObject.Tags.Has( "noclip" ) )
				continue;

			var velocity = player.Controller.Velocity;
			if ( velocity.LengthSquared < PlayerBreakSpeed * PlayerBreakSpeed )
				continue;

			CheckMover( player.WorldPosition + Vector3.Up * 36f, 20f, velocity, 0f, default );
		}

		foreach ( var body in _bodies )
			CheckBody( body );

		// Cars every check, not from the list refreshed once a second: one spawned or unfrozen less than a second
		// before it reached a window wasn't checked at all, and stopped dead on the glass (2026-12-10). The engine
		// keeps a list of each component type, so this costs a few cars, not a scene walk.
		foreach ( var vehicle in Scene.GetAll<FourWheelVehicle>() )
		{
			if ( vehicle.IsValid() && vehicle.Active )
				CheckBody( vehicle.GetComponent<Rigidbody>() );
		}
	}

	void CheckBody( Rigidbody body )
	{
		if ( !body.IsValid() || body.IsProxy || !body.MotionEnabled || body.Sleeping || body.GameObject.Tags.Has( "noclip" ) )
			return;

		var velocity = body.Velocity;
		if ( velocity.LengthSquared < PropBreakSpeed * PropBreakSpeed )
			return;

		var physics = body.PhysicsBody;
		if ( physics is null )
			return;

		var bounds = physics.GetBounds();
		var mass = physics.Mass;
		CheckMover( bounds.Center, MathF.Max( bounds.Size.Length * 0.5f, 4f ), velocity, mass, bounds );
	}

	/// <param name="bounds">A body's world bounds; default for a player.</param>
	void CheckMover( Vector3 center, float radius, Vector3 velocity, float mass, BBox bounds )
	{
		var isPlayer = bounds.Size.LengthSquared < 0.01f;
		var lookahead = _lookahead;
		var reach = radius + velocity.Length * lookahead;
		var min = Cell( center - reach );
		var max = Cell( center + reach );

		// where a body will be over the next checks: its box now and its box a lookahead on, and everything between
		var ahead = velocity * lookahead;
		var swept = isPlayer ? default : BBox.FromPoints( new[] { bounds.Mins, bounds.Maxs, bounds.Mins + ahead, bounds.Maxs + ahead } );

		// a car (or anything that heavy) at speed takes ordinary glass whole (PaneMass)
		var carScale = !isPlayer && mass >= PaneMass && velocity.LengthSquared >= PropBreakSpeed * PropBreakSpeed;

		for ( var x = min.Item1; x <= max.Item1; x++ )
		for ( var y = min.Item2; y <= max.Item2; y++ )
		for ( var z = min.Item3; z <= max.Item3; z++ )
		{
			if ( !_grid.TryGetValue( (x, y, z), out var list ) )
				continue;

			foreach ( var pane in list )
			{
				if ( !pane.IsValid() || pane.IsBroken || pane.IsPredicted )
					continue;

				if ( _moverHits.TryGetValue( pane, out var lastHit ) && Time.Now - lastHit < MoverCooldown )
					continue;

				// Ordinary glass and a body: anything its swept box reaches this check or the next, whether it's moving
				// into the pane or already halfway through and sliding along it (a car crossing at an angle met the
				// next part of the pane, or the next section, with its rear corner, which the old test missed: its
				// centre was already past the glass, so it was "moving away"). Players, laminated and bulletproof
				// glass: as before.
				var footprint = default( (Vector2 Center, Vector2 Half) );
				bool coming;
				Vector2 at;
				float speedIn;
				bool reverse;
				if ( isPlayer )
					coming = pane.WillHit( center, radius, velocity, lookahead, out at, out speedIn, out reverse );
				else if ( pane.Type == GlassType.Normal )
				{
					coming = pane.Reaches( swept, velocity, out footprint, out speedIn, out reverse );
					at = pane.ClampToOutline( footprint.Center );
				}
				else
					coming = pane.WillHit( bounds, velocity, MoverLookahead, out at, out speedIn, out reverse );

				if ( !coming )
					continue;

				var flags = reverse ? GlassPane.FlagReverse : 0;
				var hole = Vector2.Zero;
				var momentum = 0f;
				var predict = false;
				if ( isPlayer )
				{
					// laminated and bulletproof glass hold against a body, shot up or not
					if ( pane.Type != GlassType.Normal )
						continue;

					// whole glass holds; only a pane that's already been hit gives way to a body
					if ( speedIn < PlayerBreakSpeed || (pane.HitCount < PlayerPushHits && pane.AttachedFraction >= PlayerPushAttached) )
						continue;

					flags |= GlassPane.FlagArea;
					hole = PlayerHole;
					predict = true;
				}
				else if ( carScale && pane.Type == GlassType.Normal )
				{
					// the whole pane, before the car touches it, pushed the way the car is going; the host brings the
					// rest down in the same call (nothing is left in the frame), no rim stays in the car's way, and
					// the shards don't touch the car (GlassShards). A pane it only scrapes along goes too.
					momentum = mass * velocity.Length;
					var outline = pane.Outline;
					at = outline.Center;
					hole = outline.Size * 0.5f + new Vector2( 2f, 2f );
					flags |= GlassPane.FlagArea | GlassPane.FlagBox;
					predict = true;
				}
				else
				{
					if ( speedIn < PropBreakSpeed )
						continue;

					momentum = mass * speedIn;
					if ( momentum < PropCrackMomentum )
						continue;

					// a hole the shape of what's coming through (on ordinary glass, of where it goes over the next
					// checks, so something crossing at an angle doesn't meet the hole's edge)...
					var (footCenter, half) = pane.Type == GlassType.Normal ? footprint : pane.Footprint( bounds );
					var margin = new Vector2( FootprintMargin, FootprintMargin );
					var lo = footCenter - half - margin;
					var hi = footCenter + half + margin;

					// ...down to the sill when it's close to it: a car's wheels hang below its collider, and the
					// strip of glass left under the body stopped the car like a kerb (2026-12-09)
					var sill = pane.Outline.Min.y;
					if ( lo.y - sill < SillReach )
						lo.y = sill - 1f;

					at = pane.ClampToOutline( (lo + hi) * 0.5f );
					hole = (hi - lo) * 0.5f;
					flags |= GlassPane.FlagArea | GlassPane.FlagBox;

					// ...but something light or slow only cracks whole glass; it goes through on a second hit
					// (2026-12-03: a thrown balloon poked a hole)
					var light = momentum < PropHoleMomentum || mass < PropLightMass;
					if ( light )
						flags |= GlassPane.FlagLight;

					// Ordinary glass lets a heavy body through now; bulletproof glass never does (the car stops as at a
					// wall, the host only marks the glass); laminated glass only where this hit makes it give way
					// (the host decides again, with the same marks)
					predict = pane.Type switch
					{
						GlassType.Normal => !light,
						GlassType.Laminated => pane.WouldGiveWay( at, hole, light ? 1f : 3f ),
						_ => false,
					};
				}

				_moverHits[pane] = Time.Now;
				if ( predict )
				{
					// a heavy body at a window-frame prop brings the pane down (GlassPane.BodyBringsDown): open the
					// frame's collision now too, or the car meets it before the host's answer arrives
					pane.PredictBreak( openFrames: !isPlayer && (flags & GlassPane.FlagLight) == 0 && pane.HasFrames );
				}

				RequestHit( pane, at, flags, hole, isPlayer ? GlassHitKind.Player : GlassHitKind.Body, momentum );
			}
		}
	}
}

/// <summary>
/// Host-owned, networked: the hit list of every damaged pane, for every peer and late joiners. A value is
/// "x,y,flags;x,y,flags..." with x, y in quarter units of the pane's plane (see <see cref="GlassPane.Encode"/>).
/// </summary>
public sealed class WindowRegistry : Component
{
	/// <summary>Damaged panes grow back this long after their first hit ("should definitely repair themselves").</summary>
	public const float RepairSeconds = 180f;

	/// <summary>Hits kept per pane; past this the rest of it comes down.</summary>
	const int MaxHitsStored = 40;

	[Sync( SyncFlags.FromHost )] public NetDictionary<string, string> Damage { get; set; } = new();

	/// <summary>Bumped by the host on every change, so peers re-sync only when something happened.</summary>
	[Sync( SyncFlags.FromHost )] public int Version { get; set; }

	/// <summary>Host only: when each pane was first hit.</summary>
	readonly Dictionary<string, float> _damagedAt = new();

	public static WindowRegistry Create( Scene scene )
	{
		var go = scene.CreateObject();
		go.Name = "Window state";
		var registry = go.Components.Create<WindowRegistry>();
		go.NetworkSpawn();
		return registry;
	}

	[Rpc.Host]
	public void RequestHit( string key, Vector2 point, int flags, Vector2 radius, int kind, float strength )
	{
		if ( !Networking.IsHost )
			return;

		// a client reports raw hits (its own bodies moving into glass); the host decides what they do
		var hitKind = kind >= (int)GlassHitKind.Bullet && kind <= (int)GlassHitKind.Body ? (GlassHitKind)kind : GlassHitKind.Body;
		HostAddHit( key, point, flags & ~(GlassPane.FlagMark | GlassPane.FlagWeb | GlassPane.FlagShatter), radius, hitKind, strength );
	}

	/// <summary>
	/// Host: turn a hit into what the pane's glass type does with it (<see cref="GlassPane.Resolve"/>), append it,
	/// apply it here right away, and bring the rest down if too little is left (never bulletproof glass).
	/// </summary>
	public void HostAddHit( string key, Vector2 point, int flags, Vector2 radius, GlassHitKind kind, float strength )
	{
		if ( string.IsNullOrEmpty( key ) || BreakableWindows.Current is not { } windows )
			return;

		var pane = windows.Pane( key );
		if ( !pane.IsValid() || pane.IsBroken )
			return;

		point = pane.ClampToOutline( point );

		// a heavy body (a car) coming through, as it was asked for: whether its hole takes the whole pane is decided below
		var heavyBody = kind == GlassHitKind.Body && (flags & GlassPane.FlagLight) == 0;

		if ( !pane.Resolve( ref point, ref flags, ref radius, kind, strength ) )
			return;

		point = pane.ClampToOutline( point );
		if ( (flags & GlassPane.FlagArea) != 0 )
		{
			// a client says how big; keep it sane (no bigger than the pane, at least a panel)
			var limit = pane.Size;
			radius = new Vector2( Math.Clamp( radius.x, 2f, limit ), Math.Clamp( radius.y, 2f, limit ) );
		}
		else if ( (flags & GlassPane.FlagMark) != 0 )
		{
			// a mark's size and weight
			radius = new Vector2( Math.Clamp( radius.x, 1f, 40f ), Math.Clamp( radius.y, 0f, 10f ) );
		}

		// bulletproof glass full of marks: the rest just bounce off (the engine's glass impact still plays) until it regrows
		if ( pane.Type == GlassType.Bulletproof && pane.HitCount >= MaxHitsStored && (flags & GlassPane.FlagShatter) == 0 )
			return;

		Damage.TryGetValue( key, out var state );
		var entry = GlassPane.Encode( point, flags, radius );
		state = string.IsNullOrEmpty( state ) ? entry : $"{state};{entry}";
		Damage[key] = state;
		Version++;

		if ( !_damagedAt.ContainsKey( key ) )
			_damagedAt[key] = Time.Now;

		windows.SyncNow( this, key );

		// a car's hole that leaves little of the pane, or one at a window-frame prop, takes the rest with it
		// (GlassPane.BodyBringsDown): only a hole actually cut (laminated glass that gave way too), never a mark
		var bodyThrough = heavyBody && (flags & (GlassPane.FlagBox | GlassPane.FlagMark)) == GlassPane.FlagBox;

		// too little left in the frame, too many pieces, or too many hits to keep: the rest comes down (laminated glass
		// too, after 40 hits: very heavy damage; bulletproof glass never). A car's box that took every piece still marks
		// the pane broken (2026-12-10): an emptied pane that wasn't broken kept its window-frame prop's collision on,
		// and the mover check kept sending it hits while the car was in it.
		if ( pane.Type != GlassType.Bulletproof && !pane.IsBroken && (pane.HasGlass || bodyThrough)
			&& (pane.HitCount >= MaxHitsStored || pane.AttachedFraction < GlassPane.BreakFraction || pane.PieceCount > GlassPane.MaxPieces
				|| (bodyThrough && pane.BodyBringsDown)) )
		{
			Damage[key] = $"{state};{GlassPane.Encode( point, GlassPane.FlagShatter | (flags & GlassPane.FlagReverse) )}";
			Version++;
			windows.SyncNow( this, key );
		}
	}

	/// <summary>Host: let panes grow back once their time is up, unless someone is standing in the frame.</summary>
	public void RepairDue( BreakableWindows windows )
	{
		if ( Damage.Count == 0 )
			return;

		var now = Time.Now;
		List<string> due = null;
		foreach ( var key in Damage.Keys )
		{
			if ( !_damagedAt.TryGetValue( key, out var at ) )
			{
				// state from a previous host: start its clock now
				_damagedAt[key] = now;
				continue;
			}

			if ( now - at < RepairSeconds )
				continue;

			var pane = windows.Pane( key );
			if ( pane.IsValid() && pane.SomeoneInFrame() )
				continue;

			(due ??= new List<string>()).Add( key );
		}

		if ( due is null )
			return;

		foreach ( var key in due )
		{
			Damage.Remove( key );
			_damagedAt.Remove( key );
			windows.SyncNow( this, key );
		}

		Version++;
	}
}
