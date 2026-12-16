using Bongo.RP.UI;
using Sandbox.UI;

/// <summary>
/// bongo.game: a printer rack (docs/jobs-crime-and-trade.md, "Built: printer upgrades and racks"; law research
/// section 6: "a rack per player holding 4"). Bought in the M shop's Printers section (<see cref="PrinterRules.RackPrice"/>,
/// <see cref="PrinterRules.MaxRacks"/> each), placed in front of the buyer and frozen; only the owner moves it.
///
/// Up to <see cref="Slots"/> printers go in: let one of yours go against it (within <see cref="PrinterRules.RackSnap"/>),
/// or "Put in rack" from the printer's panel, or "Rack nearby printers" from the rack's. Racked printers share the
/// rack's fans (<see cref="PrinterRules.RackCooling"/>, a free Cooling level by default) and print a little faster
/// (<see cref="PrinterRules.RackPrintBonus"/>), but a burning printer heats its rack-mates, and a full rack is the
/// juiciest raid target: police seize the lot for a bigger reward (CrimeSystem.TrySeizeRack), any criminal can hold E
/// to empty every printer's cash (<see cref="PrinterRules.RackStealSeconds"/>), and shots on a racked printer hurt
/// that printer (the frame has <see cref="PrinterRules.RackHealth"/> and drops its printers when it breaks).
///
/// The owner's E opens <see cref="PrinterPanel"/> on the slot they look at. Looks: a steel frame built on every
/// peer from the engine's dev box (MoneyPrinter-sized slots), or the stock kitchen shelving when a printer fits on
/// its boards (PrinterRack.Layout.cs). One box collider (or the shelving's) takes every press and shot.
/// </summary>
public sealed partial class PrinterRack : Component, Component.IPressable, IPhysgunEvent, Component.IDamageable
{
	public const string ShopId = "bongo/printers/rack";

	/// <summary>Printers it holds (fixed when placed).</summary>
	[Sync( SyncFlags.FromHost )] public int Slots { get; set; } = 4;

	[Sync( SyncFlags.FromHost )] public float Health { get; set; } = 400f;

	[Sync( SyncFlags.FromHost )] public string OwnerName { get; set; }

	public Connection Owner => GameObject.GetComponent<Ownable>()?.Owner;

	public bool IsMineLocal => Owner is { } owner && owner == Connection.Local;

	bool _broken;

	// ---- the printers in it (every peer, from the printers' synced RackId) ----

	public IEnumerable<MoneyPrinter> Printers => Scene is null
		? Enumerable.Empty<MoneyPrinter>()
		: Scene.GetAll<MoneyPrinter>().Where( x => x.IsValid() && x.RackId == GameObject.Id && x.RackSlot >= 0 && x.RackSlot < Slots );

	public MoneyPrinter PrinterAt( int slot ) => Printers.FirstOrDefault( x => x.RackSlot == slot );

	public int Count => Printers.Count();

	public bool IsFull => Count >= Slots;

	public int TotalStored => Printers.Sum( x => x.StoredMoney );

	public int FreeSlot()
	{
		var used = Printers.Select( x => x.RackSlot ).ToHashSet();
		for ( var i = 0; i < Slots; i++ )
			if ( !used.Contains( i ) ) return i;
		return -1;
	}

	// ---- pressing (the presser's machine) ----

	enum Hold { None, Seize, Steal }

	Hold _hold;
	bool _holdSent;
	RealTimeSince _holdSince;

	static Player GetPlayer( IPressable.Event e ) => e.Source.IsValid() ? e.Source.GameObject.Root.GetComponent<Player>() : null;

	static bool IsSeizer( Player player ) => player.IsValid() && !player.IsDowned && CrimeSystem.CanSeizePrinters( player.PlayerData );

	bool IsThief( Player player ) => player.IsValid() && !player.IsDowned && !IsMineLocal && CrimeSystem.IsCriminal( player.PlayerData ) && !CitySystem.IsOfficer( player.PlayerData );

	float HoldSeconds( Hold hold ) => hold == Hold.Seize ? MathF.Max( 0f, PrinterRules.RackSeizeSeconds ) : MathF.Max( 0f, PrinterRules.RackStealSeconds );

	float HoldProgress => _hold == Hold.None ? 0f : Math.Clamp( _holdSince / MathF.Max( 0.01f, HoldSeconds( _hold ) ), 0f, 1f );

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e )
	{
		var player = GetPlayer( e );
		var count = Count;
		var stored = TotalStored;
		var fill = $"{count}/{Slots} printers";

		if ( IsSeizer( player ) )
		{
			return new IPressable.Tooltip( "Seize printer rack", "local_police", _hold == Hold.Seize
				? $"{RobberyHold.ProgressBar( HoldProgress )} {fill}, {MoneyFormatter.Format( stored )}"
				: $"Hold to seize ({PrinterRules.RackSeizeSeconds:0.#} s). {fill}, {MoneyFormatter.Format( stored )} inside goes to the city" );
		}

		var aimed = PrinterAt( AimedSlot() );

		if ( IsMineLocal )
		{
			var what = aimed.IsValid() ? $"{aimed.Title}: {aimed.StatusLine()}. " : "";
			return new IPressable.Tooltip( $"Your printer rack ({count}/{Slots})", "dns", $"{what}E: open. Let your printers go against it to rack them." );
		}

		if ( IsThief( player ) && stored > 0 )
		{
			return new IPressable.Tooltip( "Steal from rack", "back_hand", _hold == Hold.Steal
				? $"{RobberyHold.ProgressBar( HoldProgress )} {MoneyFormatter.Format( stored )}"
				: $"Hold E ({PrinterRules.RackStealSeconds:0.#} s) to take {MoneyFormatter.Format( stored )} from {OwnerName ?? "someone"}'s {fill}" );
		}

		var shown = aimed.IsValid() ? $"{aimed.Title}: {aimed.StatusLine()}" : fill;
		return new IPressable.Tooltip( $"{OwnerName ?? "Someone"}'s printer rack", "dns", shown );
	}

	bool IPressable.CanPress( IPressable.Event e )
	{
		var player = GetPlayer( e );
		return IsMineLocal || IsSeizer( player ) || (IsThief( player ) && TotalStored > 0);
	}

	bool IPressable.Press( IPressable.Event e )
	{
		_hold = Hold.None;
		_holdSent = false;

		var player = GetPlayer( e );
		if ( !player.IsValid() || player.IsProxy ) return true;

		if ( IsSeizer( player ) )
		{
			_hold = Hold.Seize;
			_holdSince = 0;
			RequestHoldStart( (int)Hold.Seize );
			return true;
		}

		if ( IsMineLocal )
		{
			PrinterPanel.Current?.OpenRack( this, AimedSlot() );
			return true;
		}

		if ( IsThief( player ) && TotalStored > 0 )
		{
			_hold = Hold.Steal;
			_holdSince = 0;
			RequestHoldStart( (int)Hold.Steal );
		}

		return true;
	}

	bool IPressable.Pressing( IPressable.Event e )
	{
		if ( _hold == Hold.None ) return false;

		if ( !_holdSent && _holdSince >= HoldSeconds( _hold ) )
		{
			_holdSent = true;
			RequestHoldFinish( (int)_hold );
		}

		return true;
	}

	void IPressable.Release( IPressable.Event e )
	{
		_hold = Hold.None;
		_holdSent = false;
	}

	// ---- host requests ----

	readonly Dictionary<Guid, RealTimeSince> _holdStarts = new();

	bool InReach( Connection caller, out PlayerData data, float extra = 60f )
	{
		data = PlayerData.For( caller );
		var player = data.IsValid() ? data.Player : null;
		return player.IsValid() && player.Health > 0 && !player.IsDowned && !data.IsJailed && !_broken && !GameObject.IsDestroyed
			&& player.WorldPosition.Distance( WorldPosition ) <= PrinterRules.UseReach + extra;
	}

	bool MayWork( Connection caller, out PlayerData data )
	{
		if ( !InReach( caller, out data ) ) return false;
		if ( Owner == caller || GameObject.HasAccess( caller ) ) return true;

		Notices.SendNotice( caller, "block", Color.Orange, "That isn't your rack.", 3 );
		return false;
	}

	[Rpc.Host]
	void RequestHoldStart( int kind )
	{
		var caller = Rpc.Caller;
		if ( caller is null || !InReach( caller, out _ ) ) return;
		_holdStarts[caller.Id] = 0;
	}

	[Rpc.Host]
	void RequestHoldFinish( int kind )
	{
		var caller = Rpc.Caller;
		if ( caller is null || !InReach( caller, out var data, 100f ) ) return;

		var hold = (Hold)kind;
		var needed = HoldSeconds( hold ) - 0.5f;
		if ( !_holdStarts.TryGetValue( caller.Id, out var since ) || since < needed ) return;
		_holdStarts.Remove( caller.Id );

		if ( hold == Hold.Seize )
			CrimeSystem.TrySeizeRack( data, this );
		else if ( hold == Hold.Steal )
			Steal( data );
	}

	/// <summary>Host: a criminal empties every printer in someone else's rack (also /crimetest rack steal).</summary>
	internal int Steal( PlayerData thief, bool checks = true )
	{
		if ( !Networking.IsHost || !thief.IsValid() ) return 0;
		var to = thief.Network.Owner;

		if ( checks )
		{
			string reason = null;
			if ( Owner is { } owner && owner == to ) reason = "That's your own rack.";
			else if ( CitySystem.IsOfficer( thief ) ) reason = "Police seize racks; they don't rob them.";
			else if ( !CrimeSystem.IsCriminal( thief ) ) reason = "Only criminals rob printer racks.";

			if ( reason is not null )
			{
				Notices.SendNotice( to, "block", Color.Orange, reason, 3 );
				return 0;
			}
		}

		var taken = Printers.Sum( x => x.TakeAll( thief ) );
		if ( taken <= 0 )
		{
			Notices.SendNotice( to, "block", Color.Orange, "The printers in it are empty.", 3 );
			return 0;
		}

		// no notice to the owner (2026-12-03: no under-attack notice); admins get the line
		Log.Info( $"[Crime] {thief.SteamId} {thief.DisplayName} stole {taken} from a printer rack owned by {Owner?.DisplayName ?? OwnerName ?? "nobody"} at {WorldPosition}" );
		Notices.SendNotice( to, "$", Color.Green, $"Took {MoneyFormatter.Format( taken )} from the rack.", 4 );
		PlayRackSound( "sounds/ui/ui.spawn.sound" );
		return taken;
	}

	[Rpc.Host]
	public void RequestCollectAll()
	{
		var caller = Rpc.Caller;
		if ( !MayWork( caller, out var data ) ) return;

		var taken = Printers.Sum( x => x.TakeAll( data ) );
		Notices.SendNotice( caller, taken > 0 ? "$" : "info", taken > 0 ? Color.Green : Color.Yellow,
			taken > 0 ? $"Collected {MoneyFormatter.Format( taken )} from the rack." : "Nothing to collect yet.", 3 );
		if ( taken > 0 ) PlayRackSound( "sounds/ui/ui.spawn.sound" );
	}

	/// <summary>The owner racks every loose printer of theirs near it, while there's space.</summary>
	[Rpc.Host]
	public void RequestRackNearby()
	{
		var caller = Rpc.Caller;
		if ( !MayWork( caller, out _ ) ) return;

		var owner = Owner ?? caller;
		var added = 0;
		foreach ( var printer in LoosePrintersNear( owner, PrinterRules.RackReach ).ToList() )
		{
			if ( FreeSlot() < 0 ) break;
			if ( TryAdd( printer, quiet: true ) ) added++;
		}

		Notices.SendNotice( caller, added > 0 ? "dns" : "info", added > 0 ? Color.Green : Color.Yellow,
			added > 0 ? $"Racked {added} printer{(added == 1 ? "" : "s")} ({Count}/{Slots})."
			: IsFull ? "The rack is full." : "No loose printers of yours nearby.", 3 );
	}

	[Rpc.Host]
	public void RequestTakeOut( int slot )
	{
		if ( !MayWork( Rpc.Caller, out _ ) ) return;
		PrinterAt( slot )?.LeaveRack();
	}

	/// <summary>Loose printers of <paramref name="owner"/>'s within <paramref name="reach"/>, nearest first.</summary>
	public IEnumerable<MoneyPrinter> LoosePrintersNear( Connection owner, float reach )
	{
		if ( Scene is null || owner is null ) return Enumerable.Empty<MoneyPrinter>();
		return Scene.GetAll<MoneyPrinter>()
			.Where( x => x.IsValid() && !x.IsRacked && !x.OnFire && x.Owner == owner && x.WorldPosition.Distance( WorldPosition ) <= reach )
			.OrderBy( x => x.WorldPosition.Distance( WorldPosition ) );
	}

	/// <summary>Host: puts <paramref name="printer"/> in the first free slot. False when full or it can't go in.</summary>
	internal bool TryAdd( MoneyPrinter printer, bool quiet = false )
	{
		if ( !Networking.IsHost || !printer.IsValid() || printer.IsRacked || printer.OnFire || _broken ) return false;

		var slot = FreeSlot();
		var to = Owner;
		if ( slot < 0 )
		{
			if ( !quiet && to is not null ) Notices.SendNotice( to, "block", Color.Orange, "The rack is full.", 3 );
			return false;
		}

		printer.EnterRack( this, slot );
		if ( !quiet && to is not null )
			Notices.SendNotice( to, "dns", Color.Green, $"{printer.Title} racked ({Count}/{Slots}).", 3 );
		PlayRackSound( "sounds/ui/ui.spawn.sound" );
		return true;
	}

	/// <summary>Host: every printer comes out, set down in front.</summary>
	internal void ReleaseAll()
	{
		if ( !Networking.IsHost ) return;
		foreach ( var printer in Printers.ToList() )
			printer.LeaveRack();
	}

	// ---- host: dropping printers in ----

	RealTimeSince _sinceSnap;

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost || _broken || GameObject.IsDestroyed ) return;
		if ( _sinceSnap < 0.5f ) return;
		_sinceSnap = 0;

		if ( PrinterRules.RackSnap <= 0f || IsFull || Owner is not { } owner ) return;

		var grow = PrinterRules.RackSnap;
		var bounds = LocalBounds;
		var area = new BBox( bounds.Mins - new Vector3( grow, grow, grow ), bounds.Maxs + new Vector3( grow, grow, grow ) );
		List<Physgun> guns = null;

		foreach ( var printer in LoosePrintersNear( owner, bounds.Size.Length + grow + 40f ).ToList() )
		{
			if ( !area.Contains( WorldTransform.PointToLocal( printer.WorldPosition ) ) ) continue;

			// not while someone's still carrying it, nor while it's flying
			guns ??= Scene.GetAll<Physgun>().ToList();
			if ( guns.Any( x => x.IsValid() && x.IsGrabbing( printer.GameObject ) ) ) continue;
			if ( printer.GameObject.GetComponent<Rigidbody>() is { } body && body.IsValid() && body.Enabled && body.Velocity.Length > 60f ) continue;

			if ( !TryAdd( printer ) ) break;
		}
	}

	// ---- damage ----

	void IDamageable.OnDamage( in DamageInfo damage )
	{
		if ( !Networking.IsHost || _broken || GameObject.IsDestroyed || damage.Damage <= 0f ) return;

		// a shot on a printer's face hurts that printer; anything else hits the frame
		if ( SlotAtPoint( damage.Position ) is var slot && slot >= 0 && PrinterAt( slot ) is { } printer )
		{
			printer.TakeDamage( damage );
			return;
		}

		Health = MathF.Max( 0f, Health - damage.Damage );
		if ( Health > 0f ) return;

		Break( damage.Attacker?.Root.GetComponent<Player>() );
	}

	void Break( Player attacker )
	{
		_broken = true;
		var attackerText = attacker.IsValid() ? $"{(long)(attacker.Network.Owner?.SteamId ?? default)} {attacker.RpName}" : "something";
		Log.Info( $"[Crime] A printer rack owned by {Owner?.DisplayName ?? OwnerName ?? "nobody"} at {WorldPosition} was broken by {attackerText}; {Count} printers dropped" );

		ReleaseAll();
		PlayBreakEffects( WorldPosition );
		GameObject.Destroy();
	}

	/// <summary>Host, from CrimeSystem.TrySeizeRack: every printer and the rack go; returns what was in them.</summary>
	internal bool Seize()
	{
		if ( !Networking.IsHost || _broken || GameObject.IsDestroyed ) return false;
		_broken = true;

		foreach ( var printer in Printers.ToList() )
			printer.Seize();

		PlayBreakEffects( WorldPosition );
		GameObject.Destroy();
		return true;
	}

	[Rpc.Broadcast]
	void PlayRackSound( string sound )
	{
		if ( Application.IsDedicatedServer ) return;
		Sound.Play( sound, WorldPosition );
	}

	/// <summary>Every peer: the break sound (CookStation's broadcast) and the printers' sparks.</summary>
	static void PlayBreakEffects( Vector3 position ) => CookStation.PlayBreakEffects( position );

	void IPhysgunEvent.OnPhysgunGrab( IPhysgunEvent.GrabEvent e )
	{
		var owner = Owner;
		if ( owner is not null && e.Grabber != owner )
			e.Cancelled = true;
	}

	// ---- finding and buying ----

	public static int CountOwned( Connection owner )
	{
		if ( owner is null || Game.ActiveScene is null ) return 0;
		return Game.ActiveScene.GetAll<PrinterRack>().Count( x => x.IsValid() && x.Owner == owner );
	}

	/// <summary>The nearest rack of <paramref name="owner"/>'s within <paramref name="reach"/> (with a free slot when asked).</summary>
	public static PrinterRack FindFor( Connection owner, Vector3 position, float reach, bool needsSpace )
	{
		if ( owner is null || Game.ActiveScene is null ) return null;
		return Game.ActiveScene.GetAll<PrinterRack>()
			.Where( x => x.IsValid() && x.Owner == owner && (!needsSpace || x.FreeSlot() >= 0) && x.WorldPosition.Distance( position ) <= reach )
			.OrderBy( x => x.WorldPosition.Distance( position ) )
			.FirstOrDefault();
	}

	/// <summary>The rack as the M shop lists it (priced from its convar each time).</summary>
	public static ShopItem ShopItem => new( ShopItemKind.Printer, ShopId, "Printer Rack", Math.Max( 0, PrinterRules.RackPrice ),
		$"Holds {Math.Clamp( PrinterRules.RackSlots, 1, 6 )} printers: shared fans ({(PrinterRules.RackCooling > 0 ? $"+{PrinterRules.RackCooling:0}% cooling" : "no cooling")}) and +{PrinterRules.RackPrintBonus:0}% print speed. A full rack is a big catch for police and thieves." );

	/// <summary>Host: sells a rack and places it in front of the buyer.</summary>
	public static void TryBuy( Player player )
	{
		if ( !Networking.IsHost || !player.IsValid() || player.Network.Owner is null ) return;

		var owner = player.Network.Owner;
		var price = Math.Max( 0, PrinterRules.RackPrice );

		if ( PrinterRules.MaxRacks <= 0 )
		{
			Notices.SendNotice( owner, "block", Color.Red, "Printer racks aren't sold on this server.", 3 );
			return;
		}

		if ( CountOwned( owner ) >= PrinterRules.MaxRacks )
		{
			Notices.SendNotice( owner, "block", Color.Red, PrinterRules.MaxRacks == 1 ? "You already own a printer rack." : $"You already own {PrinterRules.MaxRacks} printer racks.", 3 );
			return;
		}

		if ( !player.PlayerData.TryTakeMoney( price ) )
		{
			Notices.SendNotice( owner, "block", Color.Red, "You don't have enough money.", 3 );
			return;
		}

		if ( Spawn( player ).IsValid() )
		{
			Notices.SendNotice( owner, "$", Color.Green, $"Printer rack bought for {MoneyFormatter.Format( price )}. Let your printers go against it to rack them.", 4 );
			return;
		}

		player.PlayerData.GiveMoney( price );
		Notices.SendNotice( owner, "block", Color.Red, "Unable to place the rack right now.", 3 );
	}
}
