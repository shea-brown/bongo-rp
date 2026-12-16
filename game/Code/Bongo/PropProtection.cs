using Sandbox.UI;
using SboxSuperuser;

/// <summary>
/// bongo.game prop protection (docs/prop-protection.md): on the host, a player may move, tool, freeze,
/// weld or remove an object only if they spawned it, its owner shared with them (Superuser's
/// props.share), or they are staff with Superuser's admin.props.touchall. Objects nobody spawned
/// belong to the map and are staff-only; the static map (world geometry) and gibs stay open, since
/// tools attach to the world and Sandbox already refuses to change it.
///
/// Sandbox spawns every prop host-owned and records the spawner in <see cref="Ownable"/>, while
/// Superuser only learns an owner from <c>GameObject.Network.Owner</c>. So the owner comes from here:
/// the root's Ownable, spawn events and tool events, keyed by the root's id and kept after the owner
/// leaves. Sharing and staff are Superuser's: each owner gets one empty networked marker object that
/// they network-own, Superuser records it under their Steam ID, and asking
/// <see cref="Superuser.CanTouch"/> about the marker answers "is the caller this owner, a friend they
/// shared with, or staff?". Asking about an object with no recorded owner answers "is the caller staff?".
///
/// Hooked from <see cref="OwnableExtensions.HasAccess"/> (every toolgun mode, the context menu and
/// inspector, wiring), Physgun.AllowsGrab (grab, pull, freeze, unfreeze, launch) and
/// DuplicatorTool.Copy, each marked "bongo:", and from use-carry through <see cref="Global.IPlayerEvents"/>.
/// </summary>
public sealed class PropProtection : GameObjectSystem<PropProtection>, Global.ISpawnEvents, IToolActionEvents, Global.IPlayerEvents
{
	[Title( "Prop Protection" )]
	[ConVar( "bongo.props.protect", ConVarFlags.Replicated | ConVarFlags.Server, Help = "Players can only touch their own props, props shared with them, or anything with admin.props.touchall." )]
	public static bool Enabled { get; set; } = true;

	/// <summary>An object with this tag on its root is open to anyone (loose contraband such as a meth tray off its rack).</summary>
	public const string OpenTag = "open_contraband";

	const float SweepInterval = 1f;
	const float DecisionLifetime = 0.5f;
	const float NoticeInterval = 2f;

	/// <summary>Root object id to the Steam ID of whoever spawned it. Kept after they leave.</summary>
	readonly Dictionary<Guid, long> _owners = new();

	/// <summary>Last display name seen for each owner, for the refusal notice after they leave.</summary>
	readonly Dictionary<long, string> _names = new();

	/// <summary>Each owner's marker object, which Superuser has recorded as theirs.</summary>
	readonly Dictionary<long, GameObject> _markers = new();

	/// <summary>Recent answers, so a held physgun beam doesn't ask Superuser every physics tick.</summary>
	readonly Dictionary<(Guid Caller, Guid Root), Decision> _decisions = new();

	readonly Dictionary<Guid, RealTimeSince> _lastNotice = new();
	RealTimeSince _sinceSweep;

	readonly record struct Decision( bool Allowed, RealTimeSince Age );

	public PropProtection( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 50, Sweep, nameof( PropProtection ) );
	}

	/// <summary>
	/// Host: whether <paramref name="caller"/> may move, tool, freeze, weld or remove <paramref name="target"/>.
	/// Tells them whose it is when not. Always true on clients, for the host itself (unless it plays as a visitor,
	/// docs/visitor-tier.md), with protection off,
	/// and for players (Sandbox's own rules cover them); Superuser decides nothing while it isn't running.
	/// </summary>
	public static bool CanTouch( Connection caller, GameObject target )
	{
		if ( !Enabled || !Networking.IsHost || caller is null || !target.IsValid() ) return true;
		if ( caller.IsHost && !Staff.PlaysAsVisitor( caller ) ) return true;
		if ( target.FindPlayer() is not null ) return true;

		// Loose contraband anyone may take (a meth tray left off its rack and table: RP/Drugs/MethTray.cs)
		if ( target.Root.Tags.Has( OpenTag ) ) return true;

		// The static map is an anchor for ropes, welds and thrusters; Sandbox's tools already refuse to change it.
		// Gibs are fair game, as the remover says.
		if ( ToolMode.IsWorldObject( target ) || target.Tags.Has( "debris" ) ) return true;

		return Current is not { } system || system.Check( caller, target.Root );
	}

	/// <summary>Host: the Steam ID of whoever spawned this object, or null for the map's own objects.</summary>
	public static long? OwnerOf( GameObject target ) => target.IsValid() ? Current?.FindOwner( target.Root ) : null;

	bool Check( Connection caller, GameObject root )
	{
		var key = (caller.Id, root.Id);
		var owner = FindOwner( root );

		bool allowed;
		if ( _decisions.TryGetValue( key, out var cached ) && cached.Age < DecisionLifetime )
		{
			allowed = cached.Allowed;
		}
		else if ( Staff.PlaysAsVisitor( caller ) )
		{
			// Staff testing as a visitor (docs/visitor-tier.md): Superuser would let them through as staff, so
			// answer as for a visitor: their own things, and what the owner shared with them from the M menu.
			var self = (long)caller.SteamId;
			allowed = owner is { } id && (id == self || PropSharingSystem.SharesWith( id, self ));
			if ( _decisions.Count > 1024 ) _decisions.Clear();
			_decisions[key] = new Decision( allowed, 0 );
		}
		else
		{
			// The owner's marker carries their sharing; with no owner, or an owner who left before they had
			// one, the object itself is unknown to Superuser and only staff get through.
			allowed = owner == (long)caller.SteamId
				|| AskSuperuser( caller, (owner is { } id ? MarkerFor( id ) : null) ?? root );

			if ( _decisions.Count > 1024 ) _decisions.Clear();
			_decisions[key] = new Decision( allowed, 0 );
		}

		if ( !allowed ) Refuse( caller, owner );
		return allowed;
	}

	long? FindOwner( GameObject root )
	{
		// Ownable is the newest word (a dropped weapon changes hands); the record covers owners who left
		if ( root.GetComponent<Ownable>() is { Owner: { } connection } ) Record( root, connection, true );
		return _owners.TryGetValue( root.Id, out var owner ) ? owner : null;
	}

	void Record( GameObject root, Connection owner, bool replace )
	{
		if ( !root.IsValid() || owner is null ) return;

		var steamId = (long)owner.SteamId;
		if ( replace ) _owners[root.Id] = steamId;
		else _owners.TryAdd( root.Id, steamId );

		_names[steamId] = owner.DisplayName;
		MarkerFor( steamId );
	}

	/// <summary>
	/// The owner's marker, made while they're connected. It outlives them (orphaned, not destroyed),
	/// so friends they shared with keep access until Superuser cleans up after them.
	/// </summary>
	GameObject MarkerFor( long steamId )
	{
		if ( _markers.TryGetValue( steamId, out var marker ) && marker.IsValid() ) return marker;

		var owner = Connection.All.FirstOrDefault( x => (long)x.SteamId == steamId );
		if ( owner is null ) return null;

		marker = Scene.CreateObject();
		marker.Name = $"Prop protection marker ({owner.DisplayName})";
		marker.NetworkSpawn( new NetworkSpawnOptions { Owner = owner, OrphanedMode = NetworkOrphaned.ClearOwner, StartEnabled = true } );
		marker.Flags |= GameObjectFlags.NotSaved;
		_markers[steamId] = marker;

		// Superuser records an object's owner the first time it sees it, so show it the marker while it's still theirs
		AskSuperuser( owner, marker );
		return marker;
	}

	static bool AskSuperuser( Connection caller, GameObject subject )
	{
		try
		{
			return Superuser.CanTouch( caller, subject );
		}
		catch ( Exception e )
		{
			Log.Warning( $"[PropProtection] Superuser.CanTouch failed, refusing: {e.Message}" );
			return false;
		}
	}

	void Refuse( Connection caller, long? owner )
	{
		if ( _lastNotice.TryGetValue( caller.Id, out var since ) && since < NoticeInterval ) return;
		_lastNotice[caller.Id] = 0;

		var text = owner is { } id
			? $"That belongs to {(_names.TryGetValue( id, out var name ) ? name : "another player")}."
			: "That belongs to the map.";

		Notices.SendNotice( caller, "block", Color.Red, text, 3 );
	}

	void Sweep()
	{
		if ( !Networking.IsHost || _sinceSweep < SweepInterval ) return;
		_sinceSweep = 0;

		// Catches what Sandbox and our roleplay code give an Ownable outside the spawn and tool events
		// (money printers, money stacks, dropped weapons), while the owner is still connected.
		foreach ( var ownable in Scene.GetAllComponents<Ownable>() )
		{
			var go = ownable.GameObject;
			if ( go == go.Root && ownable.Owner is { } owner ) Record( go, owner, true );
		}

		foreach ( var id in _owners.Keys.ToArray() )
		{
			if ( !Scene.Directory.FindByGuid( id ).IsValid() ) _owners.Remove( id );
		}
	}

	void Global.ISpawnEvents.OnPostSpawn( Global.ISpawnEvents.PostSpawnData e ) => RecordCreated( e.Player, e.Objects );

	// Thrusters, balloons, wheels and the like have no Ownable; the tool says who made them
	void IToolActionEvents.OnPostToolAction( IToolActionEvents.PostActionData e ) => RecordCreated( e.Player, e.CreatedObjects );

	void RecordCreated( Connection player, List<GameObject> objects )
	{
		if ( !Networking.IsHost || player is null || objects is null ) return;

		// Only top-level objects: a weld or rope end parented to a prop (or to the map) is part of that
		foreach ( var go in objects )
		{
			if ( go.IsValid() && go == go.Root ) Record( go, player, false );
		}
	}

	/// <summary>
	/// Picking a prop up with use. Others' props are protected; the map's loose props stay
	/// carryable by hand, like Garry's Mod, though only staff can physgun them.
	/// </summary>
	void Global.IPlayerEvents.OnPlayerCarry( PlayerCarryEvent e )
	{
		if ( e.Cancelled || !Networking.IsHost || !e.Player.IsValid() || !e.Target.IsValid() ) return;
		if ( FindOwner( e.Target.Root ) is null ) return;

		if ( !CanTouch( e.Player.Network.Owner, e.Target ) )
			e.Cancelled = true;
	}
}
