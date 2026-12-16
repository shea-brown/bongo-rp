using Bongo.RP.UI;
using Sandbox.UI;

/// <summary>One slot of a merchant shelf: an item, how many, the owner's price each.</summary>
public sealed class ShelfSlot
{
	/// <summary>The item id (a weapon prefab path or a registered item). Kept after it sells out, with its price, so a restock keeps the price.</summary>
	public string Id { get; set; }
	public int Count { get; set; }
	public int Price { get; set; }
	public bool Contraband { get; set; }

	public bool IsEmpty => Count <= 0 || string.IsNullOrWhiteSpace( Id );
}

/// <summary>
/// bongo.game trade (docs/crime-launch-plan.md, "Built: E"): a merchant shelf. 2026-12-13: "A merchant shelf a
/// player places and stocks, with a price per item (limited but reasonable quantity), so a cook can run a food stand
/// (e.g. in front of spawn) and a gun dealer can sell. Low-stock indicator would be nice." Bought in the M shop's Trade
/// section (anyone, <c>bongo.shelf.anyone</c>), placed in front of the buyer and frozen (his physgun moves it).
///
/// Rungs times columns of slots (<c>bongo.shelf.rungs</c>, <c>bongo.shelf.columns</c>), each holding up to
/// <c>bongo.shelf.slot_max</c> of one item at the owner's price. The owner stocks a slot from a shipment crate (drop it
/// on the shelf, or the panel) or from his pockets (food, guns), and sets prices in the panel (E). Anyone else presses E
/// on a stocked slot to buy one, or E on the frame to browse: the money goes to the owner, even while he's away from
/// the shelf, and the item into the buyer's pockets. Closed while the owner is offline. Stock lives on the shelf only
/// (not saved; a restart or removing the shelf loses it). Each stocked slot shows one of the item, slowly turning in
/// the middle of the slot (<c>bongo.shelf.spin_speed</c>), and a label, with LOW STOCK at <c>bongo.shelf.low_stock</c>
/// or fewer.
///
/// Host truth is <see cref="_slots"/>; clients read <see cref="StockText"/>. Layout and drawing are in the
/// .Layout and .Display partials.
/// </summary>
public sealed partial class MerchantShelf : Component, Component.IPressable
{
	[Sync( SyncFlags.FromHost )] public long OwnerSteamId { get; set; }
	[Sync( SyncFlags.FromHost )] public string OwnerName { get; set; }

	/// <summary>Fixed when the shelf is placed, so changing the convars doesn't reshuffle stock on shelves already out.</summary>
	[Sync( SyncFlags.FromHost )] public int Rungs { get; set; } = 4;
	[Sync( SyncFlags.FromHost )] public int Columns { get; set; } = 2;

	/// <summary>Which way (degrees, in the model's own space) the shelf's front faces.</summary>
	[Sync( SyncFlags.FromHost )] public float FrontYaw { get; set; }

	/// <summary>Assembled from the kitchen shelving's pieces (<see cref="BuildAssembled"/>), not one stock model.</summary>
	[Sync( SyncFlags.FromHost )] public bool Assembled { get; set; }

	/// <summary>Every slot, "id|count|price|contraband" one per line (host truth: <see cref="_slots"/>).</summary>
	[Sync( SyncFlags.FromHost )] public string StockText { get; set; } = "";

	public int SlotCount => Math.Max( 1, Rungs ) * Math.Max( 1, Columns );

	readonly List<ShelfSlot> _slots = new();
	readonly Dictionary<Guid, RealTimeSince> _lastBuy = new();

	string _parsedText;
	List<ShelfSlot> _parsed = new();

	/// <summary>The slots as last synced (every peer; on the host it's the truth's copy).</summary>
	public IReadOnlyList<ShelfSlot> Slots
	{
		get
		{
			if ( _parsedText != StockText || _parsed.Count != SlotCount )
			{
				_parsedText = StockText;
				_parsed = Parse( StockText, SlotCount );
			}

			return _parsed;
		}
	}

	public ShelfSlot SlotAt( int index ) => index >= 0 && index < Slots.Count ? Slots[index] : null;

	/// <summary>Whether this slot shows LOW STOCK.</summary>
	public static bool IsLow( ShelfSlot slot ) => slot is { IsEmpty: false } && slot.Count <= TradeRules.LowStock;

	/// <summary>The slot's place in words, top rung first: "Top shelf, left".</summary>
	public string SlotName( int index )
	{
		var columns = Math.Max( 1, Columns );
		var rungs = Math.Max( 1, Rungs );
		var rungFromTop = rungs - 1 - index / columns;
		var column = index % columns;

		var rung = rungFromTop == 0 ? "Top shelf" : rungFromTop == rungs - 1 ? "Bottom shelf" : $"Shelf {rungFromTop + 1}";
		var side = columns switch
		{
			1 => "",
			2 => column == 0 ? ", left" : ", right",
			3 => column switch { 0 => ", left", 1 => ", middle", _ => ", right" },
			_ => $", spot {column + 1}",
		};

		return rung + side;
	}

	static List<ShelfSlot> Parse( string text, int count )
	{
		var list = new List<ShelfSlot>();
		var lines = (text ?? "").Split( '\n' );
		for ( var i = 0; i < count; i++ )
		{
			var slot = new ShelfSlot();
			if ( i < lines.Length )
			{
				var parts = lines[i].Split( '|' );
				if ( parts.Length >= 4 )
				{
					slot.Id = string.IsNullOrWhiteSpace( parts[0] ) ? null : parts[0];
					slot.Count = int.TryParse( parts[1], out var c ) ? c : 0;
					slot.Price = int.TryParse( parts[2], out var p ) ? p : 0;
					slot.Contraband = parts[3] == "1";
				}
			}

			list.Add( slot );
		}

		return list;
	}

	void PushStock()
	{
		StockText = string.Join( "\n", _slots.Select( x => $"{x.Id}|{x.Count}|{x.Price}|{(x.Contraband ? 1 : 0)}" ) );
	}

	protected override void OnStart()
	{
		if ( Networking.IsHost && _slots.Count == 0 )
		{
			_slots.AddRange( Parse( StockText, SlotCount ) );
			PushStock();
		}
	}

	// ---- pressing (the presser's own machine) ----

	static long LocalSteamId => (long)(Connection.Local?.SteamId ?? 0);

	public bool IsMine => OwnerSteamId != 0 && LocalSteamId == OwnerSteamId;

	/// <summary>Every peer: the owner is connected (else the shelf is closed).</summary>
	public bool OwnerOnline => Game.ActiveScene is not null
		&& PlayerData.All.Any( x => x.IsValid() && x.Network.Owner is { } owner && (long)owner.SteamId == OwnerSteamId );

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e )
	{
		if ( IsMine )
		{
			var aimedOwn = SlotAt( AimedSlot() );
			var what = aimedOwn is { IsEmpty: false } ? $"{ItemCatalog.TitleOf( aimedOwn.Id )}: {aimedOwn.Count} at {MoneyFormatter.Format( aimedOwn.Price )}. " : "";
			return new IPressable.Tooltip( "Your shelf", "storefront", $"{what}E: stock it and set prices. Drop a shipment on it to stock guns." );
		}

		if ( !OwnerOnline )
			return new IPressable.Tooltip( $"{OwnerName}'s shelf", "storefront", "Closed: the owner is away." );

		var aimed = SlotAt( AimedSlot() );
		if ( aimed is { IsEmpty: false } )
		{
			var low = IsLow( aimed ) ? " LOW STOCK." : "";
			return new IPressable.Tooltip( $"Buy {ItemCatalog.TitleOf( aimed.Id )}", "shopping_cart", $"{MoneyFormatter.Format( aimed.Price )}, {aimed.Count} left.{low} {OwnerName}'s shelf." );
		}

		var stocked = Slots.Count( x => !x.IsEmpty );
		return new IPressable.Tooltip( $"{OwnerName}'s shelf", "storefront", stocked > 0 ? $"{stocked} thing{(stocked == 1 ? "" : "s")} for sale. E to browse." : "Nothing for sale yet." );
	}

	bool IPressable.CanPress( IPressable.Event e ) => true;

	bool IPressable.Press( IPressable.Event e )
	{
		var player = e.Source.IsValid() ? e.Source.GameObject.Root.GetComponent<Player>() : null;
		if ( !player.IsValid() || player.IsProxy || player.IsDowned ) return true;

		var aimed = AimedSlot();
		if ( IsMine )
		{
			ShelfPanel.Current?.Open( this, aimed );
			return true;
		}

		if ( SlotAt( aimed ) is { IsEmpty: false } && OwnerOnline )
		{
			RequestBuy( aimed );
			return true;
		}

		ShelfPanel.Current?.Open( this, aimed );
		return true;
	}

	// ---- host requests ----

	bool IsOwner( Connection caller ) => caller is not null && (long)caller.SteamId == OwnerSteamId;

	[Rpc.Host]
	public void RequestBuy( int index )
	{
		var caller = Rpc.Caller;
		if ( caller is null || GameObject.IsDestroyed || index < 0 || index >= _slots.Count ) return;

		if ( _lastBuy.TryGetValue( caller.Id, out var since ) && since < 0.3f ) return;
		_lastBuy[caller.Id] = 0;

		var player = TradeRules.CallerNear( caller, WorldPosition, TradeRules.ShelfReach );
		if ( !player.IsValid() ) return;

		var data = player.PlayerData;
		var slot = _slots[index];

		if ( IsOwner( caller ) )
		{
			Notices.SendNotice( caller, "block", Color.Red, "That's your own shelf. Take stock back from its panel.", 3 );
			return;
		}

		if ( slot.IsEmpty )
		{
			Notices.SendNotice( caller, "block", Color.Red, "Sold out.", 2 );
			return;
		}

		var seller = TradeRules.Online( OwnerSteamId );
		if ( !seller.IsValid() )
		{
			Notices.SendNotice( caller, "block", Color.Red, "This shelf is closed while its owner is away.", 3 );
			return;
		}

		if ( data.PocketRoomFor( slot.Id, slot.Contraband ) <= 0 )
		{
			Notices.SendNotice( caller, "block", Color.Red, "Your pockets are full.", 3 );
			return;
		}

		if ( !data.TryTakeMoney( slot.Price ) )
		{
			Notices.SendNotice( caller, "block", Color.Red, "You don't have enough money.", 3 );
			return;
		}

		var title = ItemCatalog.TitleOf( slot.Id );
		if ( data.AddToPockets( slot.Id, 1, slot.Contraband ) > 0 )
		{
			data.GiveMoney( slot.Price );
			Notices.SendNotice( caller, "block", Color.Red, "Your pockets are full.", 3 );
			return;
		}

		seller.GiveMoney( slot.Price );
		slot.Count--;
		PushStock();

		Notices.SendNotice( caller, "shopping_cart", Color.Green, $"Bought a {title} for {MoneyFormatter.Format( slot.Price )}. It's in your pockets (I).", 3 );

		var left = slot.Count <= 0 ? "sold out" : IsLow( slot ) ? $"{slot.Count} left, running low" : $"{slot.Count} left";
		Notices.SendNotice( seller.Network.Owner, "$", Color.Green, $"{data.DisplayName} bought a {title} from your shelf for {MoneyFormatter.Format( slot.Price )} ({left}).", 4 );

		PlaySaleSound();
	}

	[Rpc.Host]
	public void RequestSetPrice( int index, int price )
	{
		var caller = Rpc.Caller;
		if ( !IsOwner( caller ) || index < 0 || index >= _slots.Count ) return;
		if ( !TradeRules.CallerNear( caller, WorldPosition, TradeRules.StockReach ).IsValid() ) return;

		var clamped = Math.Clamp( price, 0, Math.Max( 1, TradeRules.MaxPrice ) );
		_slots[index].Price = clamped;
		PushStock();

		if ( clamped != price )
			Notices.SendNotice( caller, "block", Color.Orange, $"Prices go from $0 to {MoneyFormatter.Format( TradeRules.MaxPrice )}.", 3 );
	}

	/// <summary>Owner: put a pocket stack onto a slot (-1: the first that fits).</summary>
	[Rpc.Host]
	public void RequestStockFromPocket( int pocketSlot, int index )
	{
		var caller = Rpc.Caller;
		if ( !IsOwner( caller ) ) return;

		var player = TradeRules.CallerNear( caller, WorldPosition, TradeRules.StockReach );
		if ( !player.IsValid() ) return;

		var data = player.PlayerData;
		var pocket = data.GetPocket( pocketSlot );
		if ( pocket is null || TradeRules.Item( pocket.Id ) is null ) return;

		var target = FindSlotFor( pocket.Id, pocket.Contraband, index );
		if ( target < 0 )
		{
			Notices.SendNotice( caller, "block", Color.Red, index >= 0 ? "That slot holds something else, or it's full." : "No room on the shelf for that.", 3 );
			return;
		}

		var room = Math.Max( 0, TradeRules.SlotMax - _slots[target].Count );
		var taken = data.TakeFromPocket( pocketSlot, room );
		if ( taken is null || taken.Count <= 0 ) return;

		Place( target, taken.Id, taken.Count, taken.Contraband );
		Notices.SendNotice( caller, "storefront", Color.Green, $"{taken.Count} × {ItemCatalog.TitleOf( taken.Id )} on the shelf ({SlotName( target )}).", 3 );
	}

	/// <summary>Owner: put a nearby shipment of his onto a slot (-1: the first that fits).</summary>
	[Rpc.Host]
	public void RequestStockFromCrate( GunShipment crate, int index )
	{
		var caller = Rpc.Caller;
		if ( !IsOwner( caller ) || !crate.IsValid() ) return;
		if ( !TradeRules.CallerNear( caller, WorldPosition, TradeRules.StockReach ).IsValid() ) return;

		if ( crate.OwnerSteamId != OwnerSteamId )
		{
			Notices.SendNotice( caller, "block", Color.Red, "That shipment isn't yours.", 3 );
			return;
		}

		if ( crate.WorldPosition.Distance( WorldPosition ) > TradeRules.StockReach )
		{
			Notices.SendNotice( caller, "block", Color.Red, "Bring the shipment closer to the shelf.", 3 );
			return;
		}

		StockFromCrate( crate, index );
	}

	/// <summary>Owner: take a slot's stock back into his pockets (whatever fits).</summary>
	[Rpc.Host]
	public void RequestTakeBack( int index )
	{
		var caller = Rpc.Caller;
		if ( !IsOwner( caller ) || index < 0 || index >= _slots.Count ) return;

		var player = TradeRules.CallerNear( caller, WorldPosition, TradeRules.StockReach );
		if ( !player.IsValid() ) return;

		var slot = _slots[index];
		if ( slot.IsEmpty ) return;

		var data = player.PlayerData;
		var fits = Math.Min( slot.Count, data.PocketRoomFor( slot.Id, slot.Contraband ) );
		if ( fits <= 0 )
		{
			Notices.SendNotice( caller, "block", Color.Red, "Your pockets are full.", 3 );
			return;
		}

		var left = data.AddToPockets( slot.Id, fits, slot.Contraband );
		var moved = fits - left;
		slot.Count -= moved;
		PushStock();

		Notices.SendNotice( caller, "inventory_2", Color.Green, $"Took {moved} × {ItemCatalog.TitleOf( slot.Id )} back{(slot.Count > 0 ? $" ({slot.Count} still on the shelf; pockets full)" : "")}.", 3 );
	}

	// ---- host stocking ----

	/// <summary>Host: the slot this item can go in: <paramref name="wanted"/> if it fits, else (wanted -1) the same item with room, else an empty slot. -1 for none.</summary>
	int FindSlotFor( string id, bool contraband, int wanted )
	{
		bool Fits( ShelfSlot s ) => s.IsEmpty
			|| (string.Equals( s.Id, id, StringComparison.OrdinalIgnoreCase ) && s.Contraband == contraband && s.Count < TradeRules.SlotMax);

		if ( wanted >= 0 )
			return wanted < _slots.Count && Fits( _slots[wanted] ) ? wanted : -1;

		for ( var i = 0; i < _slots.Count; i++ )
		{
			var s = _slots[i];
			if ( !s.IsEmpty && string.Equals( s.Id, id, StringComparison.OrdinalIgnoreCase ) && s.Contraband == contraband && s.Count < TradeRules.SlotMax )
				return i;
		}

		for ( var i = 0; i < _slots.Count; i++ )
			if ( _slots[i].IsEmpty ) return i;

		return -1;
	}

	void Place( int index, string id, int count, bool contraband )
	{
		var slot = _slots[index];
		if ( slot.IsEmpty )
		{
			// a new item starts at the shop's price; restocking the same one keeps the owner's
			if ( !string.Equals( slot.Id, id, StringComparison.OrdinalIgnoreCase ) || slot.Price <= 0 )
				slot.Price = TradeRules.DefaultPriceFor( id );

			slot.Id = id;
			slot.Count = 0;
			slot.Contraband = contraband;
		}

		slot.Count += count;
		PushStock();
	}

	/// <summary>Host: as much of a shipment as fits goes onto a slot (-1: the first that fits). Returns how many moved.</summary>
	public int StockFromCrate( GunShipment crate, int index )
	{
		if ( !Networking.IsHost || !crate.IsValid() || crate.Count <= 0 ) return 0;

		var owner = TradeRules.Online( OwnerSteamId )?.Network.Owner;
		var moved = 0;
		var title = crate.WeaponTitle;
		var firstSlot = -1;

		// a 10-crate may spill over into a second slot of the same gun
		while ( crate.IsValid() && crate.Count > 0 )
		{
			var target = FindSlotFor( crate.WeaponId, false, index );
			if ( target < 0 ) break;

			var room = Math.Max( 0, TradeRules.SlotMax - _slots[target].Count );
			if ( room <= 0 ) break;

			var id = crate.WeaponId;
			var taken = crate.TakeOut( room );
			if ( taken <= 0 ) break;

			Place( target, id, taken, false );
			moved += taken;
			if ( firstSlot < 0 ) firstSlot = target;
			if ( index >= 0 ) break;
		}

		if ( owner is not null )
		{
			if ( moved > 0 )
				Notices.SendNotice( owner, "storefront", Color.Green, $"{moved} × {title} on your shelf ({SlotName( firstSlot )}){(crate.IsValid() && crate.Count > 0 ? $"; {crate.Count} left in the crate" : "")}.", 3 );
			else
				Notices.SendNotice( owner, "block", Color.Red, "No room on the shelf for that shipment.", 3 );
		}

		return moved;
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void PlaySaleSound()
	{
		if ( Application.IsDedicatedServer ) return;
		Sound.Play( "sounds/ui/ui.spawn.sound", WorldPosition );
	}

	// ---- buying a shelf ----

	public static int CountOwned( long steamId )
	{
		if ( steamId == 0 || Game.ActiveScene is null ) return 0;
		return Game.ActiveScene.GetAll<MerchantShelf>().Count( x => x.IsValid() && x.OwnerSteamId == steamId );
	}

	/// <summary>Host: sells a shelf and places it in front of the buyer.</summary>
	public static void TryBuy( Player player )
	{
		if ( !Networking.IsHost || !player.IsValid() || player.Network.Owner is null ) return;

		var owner = player.Network.Owner;
		var item = ShopCatalog.ShelfItem;
		if ( !ShopCatalog.CanBuy( player.PlayerData, item, out var reason ) )
		{
			Notices.SendNotice( owner, "block", Color.Red, reason, 3 );
			return;
		}

		if ( CountOwned( (long)owner.SteamId ) >= TradeRules.MaxShelvesPerPlayer )
		{
			Notices.SendNotice( owner, "block", Color.Red, TradeRules.MaxShelvesPerPlayer == 1 ? "You already own a shelf." : $"You already own {TradeRules.MaxShelvesPerPlayer} shelves.", 3 );
			return;
		}

		if ( !player.PlayerData.TryTakeMoney( item.Price ) )
			return;

		if ( Spawn( player ) is not null )
		{
			Notices.SendNotice( owner, "$", Color.Green, $"Shelf bought for {MoneyFormatter.Format( item.Price )}. E on it to stock it and set prices.", 4 );
			return;
		}

		player.PlayerData.GiveMoney( item.Price );
		Notices.SendNotice( owner, "block", Color.Red, "Unable to place the shelf right now.", 3 );
	}
}
