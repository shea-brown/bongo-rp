using Sandbox.UI;
using System.Text.Json.Serialization;

/// <summary>
/// Ownership for a SwingDoor. An unowned door is bought by holding use; the owner locks and unlocks it
/// with their keys (attack1 / attack2) and sells it with reload; a job that can lockpick holds attack
/// with the lockpick to get through. Government doors belong to government jobs, job doors to the jobs
/// in AllowedJobs (DoorRules sets both per map area); public doors to everyone. Placed in a scene from bongo/rp/entities/roleplay_door.prefab, since the city maps ship
/// with no doors. Ported from sousou63/DarkRP (MIT).
/// </summary>
public sealed class RoleplayDoor : Component
{
	const float PurchaseHoldSeconds = 1.0f;
	const float LockpickCooldownSeconds = 3.0f;
	const float ReachDistance = 200.0f;
	public const int MaxOwnedPerPlayer = 6;

	[RequireComponent] public SwingDoor Door { get; set; }

	[Property, Sync( SyncFlags.FromHost )] public int PurchasePrice { get; set; } = 500;

	/// <summary>
	/// What a whole double door costs when bought through this leaf (2026-12-03: "you buy a whole
	/// double door at a time, for like 300"). Zero means both leaves' <see cref="PurchasePrice"/> added up,
	/// which is $300 with the prefab's $150 doors.
	/// </summary>
	[Property, Sync( SyncFlags.FromHost )] public int PairPurchasePrice { get; set; }

	/// <summary>What the owner paid for this leaf (half a pair's price for a double door), refunded on sale.</summary>
	[Sync( SyncFlags.FromHost )] int _paidPrice { get; set; }

	/// <summary>Locked at start, only government jobs can use and lock it, nobody can buy it.</summary>
	[Property, Sync( SyncFlags.FromHost )] public bool IsGovernment { get; set; }

	/// <summary>Never locked, never owned.</summary>
	[Property, Sync( SyncFlags.FromHost )] public bool IsPublic { get; set; }

	/// <summary>A public door of a shop with NPC clerks (<see cref="DoorAccess.Shop"/>): the same rules, but it says "Shop".</summary>
	[Property, Sync( SyncFlags.FromHost )] public bool IsShop { get; set; }

	/// <summary>"Shop doors" or "Public doors", for the refusals.</summary>
	string PublicNoun => IsShop ? "Shop doors" : "Public doors";

	/// <summary>
	/// Comma-separated job resource names (the .jobdef file name, like "civil_protection") or job
	/// categories (like "Government"). A door with a list is locked at start, only those jobs use and
	/// lock it, nobody can buy it, and it is lockpickable like a government door. Set by DoorRules.
	/// </summary>
	[Property, Sync( SyncFlags.FromHost )] public string AllowedJobs { get; set; }

	/// <summary>The building or area the door belongs to, for the tooltip. Set by DoorRules.</summary>
	[Property, Sync( SyncFlags.FromHost )] public string AreaName { get; set; }

	[Property, Sync( SyncFlags.FromHost ), Group( "Lockpick" )] public bool AllowGovernmentLockpick { get; set; } = true;

	[Property, Group( "Sound" )] public SoundEvent LockSound { get; set; }
	[Property, Group( "Sound" )] public SoundEvent UnlockSound { get; set; }

	[Sync( SyncFlags.FromHost )] Guid _ownerId { get; set; }
	[Sync( SyncFlags.FromHost )] string _ownerName { get; set; }

	TimeUntil _lockpickCooldown;

	// the local player's hold on this door, for hold-to-buy
	TimeSince _holdTime;
	bool _holding;
	bool _holdTriggered;

	/// <summary>Set by the lockpick weapon on the local client while it works the lock, for the tooltip.</summary>
	public float LockpickProgress { get; set; }

	[Property, ReadOnly, JsonIgnore]
	public Connection Owner
	{
		get => _ownerId == Guid.Empty ? null : Connection.Find( _ownerId );
		private set
		{
			_ownerId = value?.Id ?? Guid.Empty;
			_ownerName = value?.DisplayName;
		}
	}

	public bool IsOwned => _ownerId != Guid.Empty;
	public bool HasJobList => !string.IsNullOrWhiteSpace( AllowedJobs );

	/// <summary>Government or job-list door: locked at start, never bought, used by its jobs only.</summary>
	public bool IsRestricted => IsGovernment || HasJobList;

	public bool CanBePurchased => !IsRestricted && !IsPublic && !IsOwned;
	public bool IsOwnedBy( Connection connection ) => connection is not null && _ownerId == connection.Id;

	// Double doors: SwingDoor pairs the two leaves (SwingDoor.Partner, host-found and synced). A pair
	// whose leaves are both for sale is bought as one, and once one owner has both, keys, selling and
	// the lockpick work on both. Each leaf still keeps its own owner and lock.

	/// <summary>The other leaf of this double door, or null for a single door.</summary>
	public RoleplayDoor Partner => Door.IsValid() && Door.ActivePartner is { } leaf ? leaf.GameObject.GetComponent<RoleplayDoor>() : null;

	/// <summary>The other leaf when both are for sale, so buying this one buys both; else null.</summary>
	public RoleplayDoor PartnerForSale => CanBePurchased && Partner is { } partner && partner.CanBePurchased ? partner : null;

	/// <summary>The other leaf when the same player owns both, so they act as one door; else null.</summary>
	public RoleplayDoor OwnedPartner => IsOwned && Partner is { } partner && partner._ownerId == _ownerId ? partner : null;

	/// <summary>What buying through this leaf costs now: the pair price when both leaves are for sale.</summary>
	public int BuyPrice => PartnerForSale is { } partner
		? Math.Max( 0, PairPurchasePrice > 0 ? PairPurchasePrice : PurchasePrice + partner.PurchasePrice )
		: Math.Max( 0, PurchasePrice );

	/// <summary>What selling this door gives back: what was paid for it, and for its other leaf when owned together.</summary>
	public int SaleValue => LeafValue + (OwnedPartner?.LeafValue ?? 0);

	int LeafValue => IsOwned ? _paidPrice : Math.Max( 0, PurchasePrice );

	/// <summary>
	/// One leaf of each owned pair answers for the pair (the one with the smaller id), so lists and
	/// counts show a double door once.
	/// </summary>
	public bool CountsAsOwnedDoor => OwnedPartner is not { } partner || GameObject.Id.CompareTo( partner.GameObject.Id ) < 0;

	/// <summary>"double door" or "door", for notices and tooltips.</summary>
	static string DoorNoun( bool pair ) => pair ? "double door" : "door";

	float PurchaseProgress => _holding ? Math.Clamp( _holdTime.Relative / PurchaseHoldSeconds, 0f, 1f ) : 0f;

	protected override void OnStart()
	{
		if ( !Networking.IsHost || !Door.IsValid() )
			return;

		if ( IsPublic )
			Door.IsLocked = false;
		else if ( IsRestricted )
			Door.IsLocked = true;
	}

	static string[] JobTokens( string allowedJobs ) => (allowedJobs ?? "")
		.Split( ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries );

	/// <summary>Whether the player's job may use and lock this restricted door.</summary>
	public bool IsMember( Player player ) => IsJobMember( player, AllowedJobs );

	/// <summary>
	/// Whether the player's job is in a comma-separated list of job resource names or categories; an
	/// empty list means government jobs. Shared with the elevators (ElevatorController).
	/// </summary>
	public static bool IsJobMember( Player player, string allowedJobs ) => player.IsValid() && IsJobMember( player.CurrentJob, allowedJobs );

	/// <summary>
	/// The same check for a job itself, so it works while the player is dead (no Player) from their PlayerData's job:
	/// the motor pools (<see cref="MotorPoolSystem"/>) and their job cars.
	/// </summary>
	public static bool IsJobMember( JobDefinition job, string allowedJobs )
	{
		if ( job is null )
			return false;

		if ( string.IsNullOrWhiteSpace( allowedJobs ) )
			return job.IsGovernment;

		return JobTokens( allowedJobs ).Any( token =>
			string.Equals( token, job.ResourceName, StringComparison.OrdinalIgnoreCase )
			|| string.Equals( token, job.Category?.Trim(), StringComparison.OrdinalIgnoreCase ) );
	}

	/// <summary>Who may use a restricted door, for the tooltip: job titles, or the category as written.</summary>
	public string MembersLabel => MembersLabelFor( AllowedJobs );

	/// <summary>Job titles for a job list, or "Government" for an empty one.</summary>
	public static string MembersLabelFor( string allowedJobs )
	{
		if ( string.IsNullOrWhiteSpace( allowedJobs ) )
			return "Government";

		var jobs = JobDefinition.GetAll();
		return string.Join( ", ", JobTokens( allowedJobs ).Select( token =>
			jobs.FirstOrDefault( x => string.Equals( x.ResourceName, token, StringComparison.OrdinalIgnoreCase ) )?.Title ?? token ) );
	}

	public static int CountOwnedBy( Connection owner )
	{
		if ( owner is null || Game.ActiveScene is null )
			return 0;

		// a double door owned whole counts once
		return Game.ActiveScene.GetAllComponents<RoleplayDoor>().Count( x => x.IsValid() && x.IsOwnedBy( owner ) && x.CountsAsOwnedDoor );
	}

	/// <summary>Host: a leaving player's doors go back on the market, unlocked.</summary>
	public static void ReleaseOwnedBy( Connection owner )
	{
		if ( !Networking.IsHost || owner is null || Game.ActiveScene is null )
			return;

		foreach ( var door in Game.ActiveScene.GetAllComponents<RoleplayDoor>().Where( x => x.IsValid() && x.IsOwnedBy( owner ) ).ToList() )
		{
			door.Owner = null;
			door._paidPrice = 0;
			if ( door.Door.IsValid() )
				door.Door.IsLocked = false;
		}
	}

	static Player GetPlayer( IPressable.Event e ) => e.Source.IsValid() ? e.Source.GameObject.Root.GetComponent<Player>() : null;

	public bool CanUseDoor( Player player )
	{
		if ( !player.IsValid() || !Door.IsValid() )
			return false;

		// bongo crime: a robbed store's shop doors keep people out for a while, but never in (Crime/CrimeSystem.Closures.cs)
		if ( IsPublic )
			return !IsShop || !CrimeSystem.ShopDoorClosedFor( this, player, out _ );

		if ( Door.IsLocked )
			return false;

		if ( IsRestricted )
			return IsMember( player );

		return true;
	}

	public bool CanControlLock( Player player )
	{
		if ( !player.IsValid() || IsPublic )
			return false;

		return IsRestricted ? IsMember( player ) : IsOwnedBy( player.Network.Owner );
	}

	public bool CanAttemptLockpick( Player player ) => CanAttemptLockpick( player, out _ );

	public bool CanAttemptLockpick( Player player, out string error )
	{
		error = null;

		if ( !player.IsValid() )
		{
			error = "Invalid lockpick request.";
			return false;
		}

		if ( !player.CanLockpick )
		{
			error = "Your job can't use a lockpick.";
			return false;
		}

		if ( IsPublic )
		{
			error = $"{PublicNoun} can't be lockpicked.";
			return false;
		}

		if ( IsRestricted )
		{
			if ( !AllowGovernmentLockpick )
				error = HasJobList ? "This door can't be lockpicked." : "Government doors can't be lockpicked.";
			return AllowGovernmentLockpick;
		}

		if ( !IsOwned )
		{
			error = "Only owned doors can be lockpicked.";
			return false;
		}

		if ( IsOwnedBy( player.Network.Owner ) )
		{
			error = "This is your own door.";
			return false;
		}

		return true;
	}

	// Pressing, on the player's own machine

	public bool CanPress( IPressable.Event e )
	{
		if ( !Door.IsValid() || Door.State is not (SwingDoor.DoorState.Open or SwingDoor.DoorState.Closed) )
			return false;

		var player = GetPlayer( e );
		return player.IsValid() && (CanBePurchased || CanUseDoor( player ));
	}

	public bool Press( IPressable.Event e )
	{
		var player = GetPlayer( e );
		if ( !player.IsValid() )
			return false;

		if ( CanBePurchased )
		{
			_holding = true;
			_holdTriggered = false;
			_holdTime = 0;
			return true;
		}

		if ( !CanUseDoor( player ) )
			return false;

		RequestToggle();
		return true;
	}

	public bool Pressing( IPressable.Event e )
	{
		if ( !_holding || _holdTriggered )
			return true;

		if ( PurchaseProgress < 1f )
			return true;

		_holdTriggered = true;
		RequestBuy();
		return true;
	}

	public void Release( IPressable.Event e )
	{
		if ( _holding && !_holdTriggered && CanBePurchased )
			RequestToggle();

		_holding = false;
		_holdTriggered = false;
	}

	public IPressable.Tooltip? GetTooltip( IPressable.Event e )
	{
		var player = GetPlayer( e );
		var locked = Door.IsValid() && Door.IsLocked;
		var open = Door.IsValid() && Door.State == SwingDoor.DoorState.Open;
		var title = locked ? "Locked" : open ? "Close" : "Open";
		var icon = locked ? "lock" : "door_front";

		if ( IsPublic )
		{
			if ( IsShop && CrimeSystem.ShopDoorClosedFor( this, player, out var closedFor ) )
				return new IPressable.Tooltip( "Closed", "lock", $"{(string.IsNullOrWhiteSpace( AreaName ) ? "The shop" : AreaName)} was robbed. Opens again in {JobManager.FormatCooldown( closedFor )}" );

			return new IPressable.Tooltip( open ? "Close" : "Open", IsShop ? "storefront" : "door_front",
				IsShop ? (string.IsNullOrWhiteSpace( AreaName ) ? "Shop" : $"Shop: {AreaName}") : "Public door" );
		}

		if ( IsRestricted )
		{
			var label = string.IsNullOrWhiteSpace( AreaName ) ? (HasJobList ? "Restricted Door" : "Government Door") : AreaName;

			if ( locked && player.IsValid() && player.CanLockpick && AllowGovernmentLockpick && !IsMember( player ) )
				return new IPressable.Tooltip( "Lockpick", "key", LockpickProgress > 0f ? ProgressBar( LockpickProgress ) : "Hold left click with the lockpick" );

			if ( IsMember( player ) )
			{
				return locked
					? new IPressable.Tooltip( "Locked", "lock", $"{label}. Unlock it with your keys (right click)" )
					: new IPressable.Tooltip( title, icon, $"{label}. Keys: left click locks, right click unlocks" );
			}

			return new IPressable.Tooltip( label, "lock", locked ? $"Locked. {MembersLabel} only" : $"{MembersLabel} only" );
		}

		if ( !IsOwned )
		{
			var pairForSale = PartnerForSale is not null;
			var progress = PurchaseProgress;
			var description = progress > 0f
				? $"{ProgressBar( progress )} {(int)MathF.Round( progress * 100f )}%"
				: pairForSale
					? $"Press to open, hold to buy both doors for {MoneyFormatter.Format( BuyPrice )}"
					: $"Press to open, hold to buy for {MoneyFormatter.Format( BuyPrice )}";

			return new IPressable.Tooltip( pairForSale ? $"Buy Double Door: {MoneyFormatter.Format( BuyPrice )}" : "Buy Door", "$", description );
		}

		var ownedPair = OwnedPartner is not null;
		var isOwner = player.IsValid() && IsOwnedBy( player.Network.Owner );
		if ( isOwner )
			return new IPressable.Tooltip( title, icon, $"Your {DoorNoun( ownedPair )}. Keys: left click locks, right click unlocks, R sells for {MoneyFormatter.Format( SaleValue )}" );

		if ( player.IsValid() && player.CanLockpick && (locked || LockpickProgress > 0f) )
			return new IPressable.Tooltip( "Lockpick", "key", LockpickProgress > 0f ? ProgressBar( LockpickProgress ) : "Hold left click with the lockpick" );

		return new IPressable.Tooltip( title, icon, $"{_ownerName ?? "Someone"}'s {DoorNoun( ownedPair )}, {(locked ? "locked" : "unlocked")}" );
	}

	static string ProgressBar( float progress )
	{
		const int segments = 10;
		var filled = (int)MathF.Round( Math.Clamp( progress, 0f, 1f ) * segments );
		return $"[{new string( '#', filled )}{new string( '-', segments - filled )}]";
	}

	// Host side

	bool TryGetCaller( out Player player )
	{
		player = Player.FindForConnection( Rpc.Caller );
		if ( !player.IsValid() || !Door.IsValid() )
			return false;

		return player.EyeTransform.Position.Distance( WorldPosition ) <= ReachDistance
			|| player.WorldPosition.Distance( WorldPosition ) <= ReachDistance;
	}

	[Rpc.Host]
	public void RequestToggle()
	{
		if ( !TryGetCaller( out var player ) || !CanUseDoor( player ) )
			return;

		Door.ToggleFromServer( player.GameObject );
	}

	[Rpc.Host]
	public void RequestBuy()
	{
		if ( !TryGetCaller( out var player ) )
			return;

		var owner = player.Network.Owner;
		var pair = PartnerForSale is not null;
		var price = BuyPrice;
		if ( TryBuy( player, out var error ) )
		{
			Notices.SendNotice( owner, "$", Color.Green, $"{(pair ? "Double door" : "Door")} purchased for {MoneyFormatter.Format( price )}.", 3 );
			return;
		}

		Notices.SendNotice( owner, "block", Color.Red, error, 3 );
	}

	[Rpc.Host]
	public void RequestSell()
	{
		if ( !TryGetCaller( out var player ) )
			return;

		var owner = player.Network.Owner;
		var pair = OwnedPartner is not null;
		if ( TrySell( player, out var refund, out var error ) )
		{
			Notices.SendNotice( owner, "$", Color.Green, $"{(pair ? "Double door" : "Door")} sold for {MoneyFormatter.Format( refund )}.", 3 );
			return;
		}

		Notices.SendNotice( owner, "block", Color.Red, error, 3 );
	}

	[Rpc.Host]
	public void RequestSetLocked( bool locked )
	{
		if ( !TryGetCaller( out var player ) )
			return;

		var owner = player.Network.Owner;
		if ( TrySetLocked( player, locked, out var error ) )
		{
			Notices.SendNotice( owner, locked ? "lock" : "lock_open", Color.Green, locked ? "Door locked." : "Door unlocked.", 2 );
			return;
		}

		Notices.SendNotice( owner, "block", Color.Red, error, 3 );
	}

	[Rpc.Host]
	public void RequestLockpick()
	{
		if ( !TryGetCaller( out var player ) )
			return;

		var owner = player.Network.Owner;
		if ( TryLockpick( player, out var error ) )
		{
			Notices.SendNotice( owner, "key", Color.Green, "Lockpick succeeded.", 3 );
			return;
		}

		Notices.SendNotice( owner, "block", Color.Red, error, 3 );
	}

	/// <summary>Seconds between knocks on one door (and the knocker's own refire).</summary>
	public const float KnockCooldown = 1.2f;

	RealTimeSince _sinceKnock = 10f;

	/// <summary>
	/// Host: knock on this door (keys' attack on a door you can't lock; 2026-12-14). Heard by everyone near the
	/// door, inside and out; the owner also gets a notice if they're close enough to hear it.
	/// </summary>
	[Rpc.Host]
	public void RequestKnock()
	{
		if ( !TryGetCaller( out var player ) || _sinceKnock < KnockCooldown ) return;
		if ( player.WorldPosition.Distance( WorldPosition ) > 260f ) return;

		_sinceKnock = 0;
		PlayKnock( Door.IsValid() ? Door.WorldPosition : WorldPosition );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void PlayKnock( Vector3 position )
	{
		if ( Application.IsDedicatedServer ) return;
		Sound.Play( "bongo/sounds/door_knock.sound", position );
	}

	[Rpc.Host]
	public void RequestLockpickAttemptSound()
	{
		if ( !TryGetCaller( out var player ) || !CanAttemptLockpick( player ) )
			return;

		PlayLockpickAttemptSound( player.WorldPosition );
	}

	public bool TryBuy( Player buyer, out string error )
	{
		error = null;

		if ( !Networking.IsHost || !buyer.IsValid() || !buyer.PlayerData.IsValid() )
		{
			error = "Invalid door purchase request.";
			return false;
		}

		if ( IsRestricted )
		{
			error = HasJobList ? "This door belongs to a job and can't be bought." : "Government doors can't be bought.";
			return false;
		}

		if ( IsPublic )
		{
			error = $"{PublicNoun} can't be bought.";
			return false;
		}

		if ( IsOwned )
		{
			error = "This door is already owned.";
			return false;
		}

		if ( CountOwnedBy( buyer.Network.Owner ) >= MaxOwnedPerPlayer )
		{
			error = $"You already own {MaxOwnedPerPlayer} doors.";
			return false;
		}

		// Both leaves of a double door for sale: buy the pair at its price, half paid on each leaf so a
		// sale refunds the same total. Otherwise (the other leaf owned or restricted) just this leaf.
		var partner = PartnerForSale;
		var price = BuyPrice;

		if ( !buyer.PlayerData.TryTakeMoney( price ) )
		{
			error = "You don't have enough money.";
			return false;
		}

		Owner = buyer.Network.Owner;
		Door.IsLocked = false;
		_paidPrice = price;

		if ( partner is not null )
		{
			partner.Owner = buyer.Network.Owner;
			partner.Door.IsLocked = false;
			partner._paidPrice = price / 2;
			_paidPrice = price - partner._paidPrice;
		}

		return true;
	}

	public bool TrySell( Player seller, out int refund, out string error )
	{
		refund = 0;
		error = null;

		if ( !Networking.IsHost || !seller.IsValid() || !seller.PlayerData.IsValid() )
		{
			error = "Invalid door sale request.";
			return false;
		}

		if ( IsRestricted || IsPublic )
		{
			error = "This door can't be sold.";
			return false;
		}

		if ( !IsOwnedBy( seller.Network.Owner ) )
		{
			error = IsOwned ? "Only the door owner can sell it." : "Buy this door first.";
			return false;
		}

		var partner = OwnedPartner;
		refund = SaleValue;

		if ( Door.State is SwingDoor.DoorState.Open or SwingDoor.DoorState.Opening )
			Door.CloseFromServer();

		Door.IsLocked = false;
		Owner = null;
		_paidPrice = 0;

		if ( partner is not null )
		{
			partner.Door.IsLocked = false;
			partner.Owner = null;
			partner._paidPrice = 0;
		}

		seller.PlayerData.GiveMoney( refund );
		return true;
	}

	public bool TrySetLocked( Player actor, bool locked, out string error )
	{
		error = null;

		if ( !Networking.IsHost || !actor.IsValid() )
		{
			error = "Invalid door lock request.";
			return false;
		}

		if ( IsPublic )
		{
			error = $"{PublicNoun} can't be locked.";
			return false;
		}

		if ( !CanControlLock( actor ) )
		{
			error = IsRestricted ? $"Only {MembersLabel} can do that." : IsOwned ? "Only the door owner can do that." : "Buy this door first.";
			return false;
		}

		var partner = OwnedPartner;
		if ( Door.IsLocked == locked && (partner is null || partner.Door.IsLocked == locked) )
		{
			error = locked ? "Door is already locked." : "Door is already unlocked.";
			return false;
		}

		// closing one leaf closes its partner too (SwingDoor.CloseFromServer)
		if ( locked && Door.State is SwingDoor.DoorState.Open or SwingDoor.DoorState.Opening )
			Door.CloseFromServer();

		Door.IsLocked = locked;
		if ( partner is not null )
		{
			if ( locked && partner.Door.State is SwingDoor.DoorState.Open or SwingDoor.DoorState.Opening )
				partner.Door.CloseFromServer();

			partner.Door.IsLocked = locked;
		}

		PlayLockSound( locked );
		return true;
	}

	public bool TryLockpick( Player actor, out string error )
	{
		if ( !CanAttemptLockpick( actor, out error ) )
			return false;

		if ( _lockpickCooldown > 0.0f )
		{
			error = "Lockpick is cooling down.";
			return false;
		}

		_lockpickCooldown = LockpickCooldownSeconds;

		// an owned double door is one lock: unlock its other leaf first so it swings open with this one
		if ( OwnedPartner is { } partner )
			partner.Door.IsLocked = false;

		Door.IsLocked = false;
		Door.OpenFromServer( actor.GameObject );
		PlayLockSound( false );

		if ( Owner is { } ownerConnection && ownerConnection != actor.Network.Owner )
			Notices.SendNotice( ownerConnection, "warning", Color.Orange, $"{actor.RpName} lockpicked your door.", 3 );

		return true;
	}

	[Rpc.Broadcast]
	void PlayLockSound( bool locked )
	{
		if ( Application.IsDedicatedServer )
			return;

		var sound = locked ? LockSound : UnlockSound;
		if ( sound is not null )
			Sound.Play( sound, WorldPosition );
	}

	[Rpc.Broadcast]
	static void PlayLockpickAttemptSound( Vector3 position )
	{
		if ( Application.IsDedicatedServer )
			return;

		Sound.Play( "weapons/crowbar/sounds/crowbar.hit.sound", position );
	}
}
