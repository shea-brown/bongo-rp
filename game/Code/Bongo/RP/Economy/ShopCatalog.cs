using Sandbox.UI;

/// <summary>One thing the roleplay menu shop sells.</summary>
public sealed record ShopItem( ShopItemKind Kind, string Path, string Title, int Price, string Description, bool GunDealerOnly = false, bool CookOnly = false );

public enum ShopItemKind
{
	/// <summary>A weapon prefab, put straight into the inventory.</summary>
	Weapon,

	/// <summary>An ammo pickup prefab, its ammo added to the reserve.</summary>
	Ammo,

	/// <summary>A money printer definition (.pdef), placed in front of the player.</summary>
	Printer,

	/// <summary>A carried supply kept as a count on PlayerData until the inventory exists (first-aid kits, Medical/).</summary>
	Supply,

	/// <summary>A radio or a TV, placed in front of the player (Media/MediaRadio.cs, Media/MediaTv.cs).</summary>
	Media,

	/// <summary>A cook's supply crate or cooking station, placed in front of the player (Food/FoodSystem.cs). Paid cash, then bank.</summary>
	Cooking,

	/// <summary>A drug job's gear: seeds, plant pots, grow lights (Drugs/DrugCatalog.cs). Paid cash, then bank.</summary>
	Drugs,

	/// <summary>A gun dealer's crate of one weapon, placed in front of him (Trade/GunShipment.cs). Path is the weapon's prefab.</summary>
	Shipment,

	/// <summary>A merchant shelf, placed in front of the buyer (Trade/MerchantShelf.cs).</summary>
	Shelf
}

/// <summary>
/// What's for sale and who may buy it. Weapons and ammo are Sandbox's own prefabs priced like DarkRP's
/// list (its glock is our USP); heavier guns need the Gun Dealer job. Ported from sousou63/DarkRP (MIT),
/// minus its weapon shipments, tip jar and lawboard (see docs/darkrp-port.md).
/// </summary>
public static class ShopCatalog
{
	public const string GunDealerJobPath = "bongo/rp/jobs/gun_dealer.jobdef";

	public static readonly ShopItem[] Weapons =
	[
		new( ShopItemKind.Weapon, "weapons/crowbar/crowbar.prefab", "Crowbar", 250, "A cheap melee option that hits hard at point-blank range." ),
		new( ShopItemKind.Weapon, "weapons/usp/usp.prefab", "USP", 600, "A dependable sidearm for cheap, accurate close-range fights.", true ), // dealer-only since 2026-12-14 ("Everybody else has to go through the gun dealer")
		new( ShopItemKind.Weapon, "weapons/colt1911/colt1911.prefab", "1911", 750, "A heavier pistol with stronger shots and a smaller magazine.", true ), // dealer-only since 2026-12-14 ("Everybody else has to go through the gun dealer")
		new( ShopItemKind.Weapon, "weapons/revolver/revolver.prefab", "Revolver", 900, "Six heavy rounds, slow to reload.", true ), // dealer-only since 2026-12-14 ("Everybody else has to go through the gun dealer")
		new( ShopItemKind.Weapon, "weapons/grenade/grenade.prefab", "Grenade", 900, "A thrown explosive for flushing players out of tight positions.", true ),
		new( ShopItemKind.Weapon, "weapons/mp5/mp5.prefab", "SMG", 1600, "A fast-firing SMG built for aggressive short-range pressure.", true ),
		new( ShopItemKind.Weapon, "weapons/shotgun/shotgun.prefab", "Shotgun", 2100, "A close-quarters weapon that deals massive damage up close.", true ),
		new( ShopItemKind.Weapon, "weapons/m4a1/m4a1.prefab", "M4A1", 2600, "A balanced assault rifle that stays effective in most fights.", true ),
		new( ShopItemKind.Weapon, "weapons/sniper/sniper.prefab", "Sniper", 3200, "A high-damage rifle made for long-range picks.", true ),
		new( ShopItemKind.Weapon, "weapons/rpg/rpg.prefab", "Rocket Launcher", 10000, "A heavy launcher for expensive, high-impact explosive pressure.", true ),
	];

	public static readonly ShopItem[] Ammo =
	[
		new( ShopItemKind.Ammo, "entities/pickup/ammo_9mm.prefab", "Pistol Ammo", 250, "A 30-round pistol ammo pack." ),
		new( ShopItemKind.Ammo, "entities/pickup/ammo_rifle.prefab", "Rifle Ammo", 450, "A 60-round rifle ammo pack." ),
		new( ShopItemKind.Ammo, "entities/pickup/ammo_shotgun.prefab", "Shotgun Ammo", 400, "An 18-shell shotgun ammo pack." ),
		new( ShopItemKind.Ammo, "entities/pickup/ammo_rocket.prefab", "Rockets", 1800, "Two rockets for the rocket launcher.", true ),
	];

	public const string FirstAidKitId = "bongo/supplies/first_aid_kit";

	/// <summary>Supplies: not prefabs, counts on PlayerData (PlayerData.Medical.cs).</summary>
	public static readonly ShopItem[] Supplies =
	[
		new( ShopItemKind.Supply, FirstAidKitId, "First-Aid Kit", 150, "Revives a downed player: hold E on them for 8 s and they get up at 20 HP. Used up. Carry up to 3; lost when you die." ),
	];

	/// <summary>
	/// The printers, from their .pdef files, cheapest first, then the printer rack. Since 2026-12-14 the description is
	/// written from the live numbers (PrinterRules overrides the .pdef's 25 a print and 8,000 cap; docs/jobs-crime-and-trade.md,
	/// "Built: printer upgrades and racks").
	/// </summary>
	public static IEnumerable<ShopItem> Printers => MoneyPrinterDefinition.GetAll()
		.Select( x => new ShopItem( ShopItemKind.Printer, x.ResourcePath, x.Title, x.Price, PrinterDescription( x ) ) )
		.Concat( PrinterRules.MaxRacks > 0 ? new[] { PrinterRack.ShopItem } : Array.Empty<ShopItem>() );

	/// <summary>"Prints $10 every 15 s (about $40 a minute) and holds $1,500. Upgrade it with E: ..."</summary>
	public static string PrinterDescription( MoneyPrinterDefinition definition )
	{
		var amount = PrinterRules.PrintAmount > 0 ? PrinterRules.PrintAmount : definition.MoneyPerTick;
		var cap = PrinterRules.Capacity > 0 ? PrinterRules.Capacity : definition.MaxStoredMoney;
		var interval = MathF.Max( 0.5f, definition.Interval );
		return $"Prints {MoneyFormatter.Format( amount )} every {interval:0.#} s (about {MoneyFormatter.Format( (int)MathF.Round( amount * 60f / interval ) )} a minute) and holds {MoneyFormatter.Format( cap )}. E on it: collect, switch off, upgrades (cooling, overclock, capacity, silencer). Gets hot while it prints. Illegal unless the mayor allows it.";
	}

	/// <summary>Radios (Media/MediaRadio.cs) and TVs (Media/MediaTv.cs).</summary>
	public static IEnumerable<ShopItem> Media => MediaRadio.ShopItems.Concat( MediaTv.ShopItems );

	/// <summary>
	/// The cook's gear: the cooking station and the four supply crates, from <see cref="FoodCatalog.CookGear"/> (the
	/// supermarket's lines and prices). 2026-12-10: "I had kind of just been envisioning you purchasing this stuff
	/// from the menu." Built from the food table each time, so it's never a stale static copy.
	/// </summary>
	public static IEnumerable<ShopItem> Cooking => FoodCatalog.CookGear
		.OrderBy( x => x.Kind == OfferKind.Cart ? 0 : 1 )
		.Select( x => new ShopItem( ShopItemKind.Cooking, x.Id, FoodCatalog.OfferTitle( x ), x.Price, FoodCatalog.OfferDescription( x ), CookOnly: true ) );

	/// <summary>The drug jobs' gear (Weed Grower now, Meth Cook later), from <see cref="DrugCatalog.Gear"/>.</summary>
	public static IEnumerable<ShopItem> Drugs => DrugCatalog.ShopItems;

	public const string ShelfId = "bongo/trade/merchant_shelf";

	/// <summary>The merchant shelf, priced from its convar each time (docs/crime-launch-plan.md, "Built: E").</summary>
	public static ShopItem ShelfItem => new( ShopItemKind.Shelf, ShelfId, "Merchant Shelf",
		TradeRules.ShelfPrice, $"A shelf you stock and price: {Math.Max( 1, TradeRules.ShelfRungs ) * Math.Max( 1, TradeRules.ShelfColumns )} slots of up to {TradeRules.SlotMax} each. Others press E on a slot to buy; the money comes to you." );

	/// <summary>
	/// Gun dealer shipments: a crate of <c>bongo.shipment.size</c> of one M shop weapon at <c>bongo.shipment.unit_price</c>
	/// of its price each (Trade/GunShipment.cs). Built from the weapon list each time, so the convars apply at once.
	/// </summary>
	public static IEnumerable<ShopItem> Shipments => Weapons.Select( x => new ShopItem( ShopItemKind.Shipment, x.Path,
		$"{x.Title} Shipment", TradeRules.ShipmentPriceOf( x ),
		$"A crate of {Math.Max( 1, TradeRules.ShipmentSize )} at {MoneyFormatter.Format( TradeRules.ShipmentUnitPriceOf( x ) )} each (shop price {MoneyFormatter.Format( x.Price )}). Placed in front of you; stock a shelf from it or sell from the crate.", GunDealerOnly: true ) );

	/// <summary>The M shop's Trade section: the shelf, then the shipments.</summary>
	public static IEnumerable<ShopItem> Trade => Shipments.Prepend( ShelfItem );

	public static ShopItem FindShipment( string path ) => Shipments.FirstOrDefault( x => string.Equals( x.Path, path, StringComparison.OrdinalIgnoreCase ) );

	public static ShopItem FindWeapon( string path ) => Weapons.FirstOrDefault( x => string.Equals( x.Path, path, StringComparison.OrdinalIgnoreCase ) );
	public static ShopItem FindAmmo( string path ) => Ammo.FirstOrDefault( x => string.Equals( x.Path, path, StringComparison.OrdinalIgnoreCase ) );
	public static ShopItem FindSupply( string id ) => Supplies.FirstOrDefault( x => string.Equals( x.Path, id, StringComparison.OrdinalIgnoreCase ) );

	public static bool IsGunDealer( PlayerData data )
	{
		var job = data?.CurrentJob;
		if ( job is null ) return false;

		return string.Equals( job.ResourcePath, GunDealerJobPath, StringComparison.OrdinalIgnoreCase )
			|| string.Equals( job.Title, "Gun Dealer", StringComparison.OrdinalIgnoreCase );
	}

	/// <summary>Whether the shop lists this item for the player at all.</summary>
	public static bool IsVisible( PlayerData data, ShopItem item ) => item is not null && (!item.GunDealerOnly || IsGunDealer( data ));

	public static bool CanBuy( PlayerData data, ShopItem item, out string reason )
	{
		reason = null;

		if ( item is null )
		{
			reason = "Unknown item.";
			return false;
		}

		if ( !data.IsValid() )
		{
			reason = "Player unavailable.";
			return false;
		}

		if ( item.GunDealerOnly && !IsGunDealer( data ) )
		{
			reason = "Gun Dealer only.";
			return false;
		}

		if ( item.CookOnly && !FoodCatalog.IsCook( data ) )
		{
			reason = "Cooks only.";
			return false;
		}

		// drug gear: its job only, paid cash, then bank (DrugCatalog.TryBuyGear)
		if ( item.Kind == ShopItemKind.Drugs )
		{
			var gear = DrugCatalog.FindGear( item.Path );
			if ( !DrugCatalog.MayBuy( data, gear ) )
			{
				reason = gear is null ? "Unknown item." : $"{gear.JobTitle}s only.";
				return false;
			}

			if ( FoodSystem.FundsFor( data ) >= item.Price ) return true;

			reason = "You don't have enough money.";
			return false;
		}

		if ( item.Kind == ShopItemKind.Shelf && !TradeRules.MayOwnShelf( data ) )
		{
			reason = "Gun dealers and cooks only.";
			return false;
		}

		// cook gear is paid cash, then bank (FoodSystem.TryBuyCookGear)
		if ( item.Kind == ShopItemKind.Cooking )
		{
			if ( FoodSystem.FundsFor( data ) >= item.Price ) return true;

			reason = "You don't have enough money.";
			return false;
		}

		if ( !data.CanAfford( item.Price ) )
		{
			reason = "You don't have enough money.";
			return false;
		}

		return true;
	}

	/// <summary>Host: sells a weapon into the player's inventory.</summary>
	public static void TryBuyWeapon( Player player, string prefabPath )
	{
		if ( !Networking.IsHost || !player.IsValid() || player.Network.Owner is null ) return;

		var owner = player.Network.Owner;
		var item = FindWeapon( prefabPath );
		if ( !CanBuy( player.PlayerData, item, out var reason ) )
		{
			Notices.SendNotice( owner, "block", Color.Red, reason, 3 );
			return;
		}

		var inventory = player.GetComponent<PlayerInventory>();
		if ( !inventory.IsValid() )
			return;

		if ( !player.PlayerData.TryTakeMoney( item.Price ) )
			return;

		if ( inventory.Pickup( item.Path, false ) )
		{
			Notices.SendNotice( owner, "$", Color.Green, $"{item.Title} purchased for {MoneyFormatter.Format( item.Price )}.", 3 );
			return;
		}

		player.PlayerData.GiveMoney( item.Price );
		Notices.SendNotice( owner, "block", Color.Red, "Unable to add that weapon right now.", 3 );
	}

	/// <summary>Host: sells an ammo pack straight into the reserve.</summary>
	public static void TryBuyAmmo( Player player, string prefabPath )
	{
		if ( !Networking.IsHost || !player.IsValid() || player.Network.Owner is null ) return;

		var owner = player.Network.Owner;
		var item = FindAmmo( prefabPath );
		if ( !CanBuy( player.PlayerData, item, out var reason ) )
		{
			Notices.SendNotice( owner, "block", Color.Red, reason, 3 );
			return;
		}

		var inventory = player.GetComponent<PlayerInventory>();
		var pickup = GameObject.GetPrefab( item.Path )?.GetComponent<AmmoPickup>( true );
		if ( !inventory.IsValid() || !pickup.IsValid() || pickup.AmmoType is null || pickup.AmmoAmount <= 0 )
		{
			Notices.SendNotice( owner, "block", Color.Red, "That ammo isn't available.", 3 );
			return;
		}

		if ( inventory.GetAmmo( pickup.AmmoType ) >= pickup.AmmoType.MaxReserve )
		{
			Notices.SendNotice( owner, "block", Color.Red, "You can't carry any more of that ammo.", 3 );
			return;
		}

		if ( !player.PlayerData.TryTakeMoney( item.Price ) )
			return;

		var given = inventory.GiveAmmo( pickup.AmmoType, pickup.AmmoAmount );
		if ( given > 0 )
		{
			Notices.SendNotice( owner, "$", Color.Green, $"{item.Title} purchased: +{given} ammo.", 3 );
			return;
		}

		player.PlayerData.GiveMoney( item.Price );
		Notices.SendNotice( owner, "block", Color.Red, "Unable to add that ammo right now.", 3 );
	}

	/// <summary>Host: sells a supply (a first-aid kit) onto the player's PlayerData.</summary>
	public static void TryBuySupply( Player player, string id )
	{
		if ( !Networking.IsHost || !player.IsValid() || player.Network.Owner is null ) return;

		var owner = player.Network.Owner;
		var data = player.PlayerData;
		var item = FindSupply( id );
		if ( !CanBuy( data, item, out var reason ) )
		{
			Notices.SendNotice( owner, "block", Color.Red, reason, 3 );
			return;
		}

		if ( item.Path == FirstAidKitId && data.FirstAidKits >= PlayerData.MaxFirstAidKits )
		{
			Notices.SendNotice( owner, "block", Color.Red, $"You can't carry more than {PlayerData.MaxFirstAidKits} first-aid kits.", 3 );
			return;
		}

		if ( !data.TryTakeMoney( item.Price ) )
			return;

		if ( item.Path == FirstAidKitId && data.GiveFirstAidKit() )
		{
			Notices.SendNotice( owner, "$", Color.Green, $"{item.Title} purchased for {MoneyFormatter.Format( item.Price )} ({data.FirstAidKits} carried).", 3 );
			return;
		}

		data.GiveMoney( item.Price );
		Notices.SendNotice( owner, "block", Color.Red, "Unable to buy that right now.", 3 );
	}

	/// <summary>Host: sells a printer and places it in front of the player.</summary>
	public static void TryBuyPrinter( Player player, string definitionPath )
	{
		if ( !Networking.IsHost || !player.IsValid() || player.Network.Owner is null ) return;

		// bongo: the printer rack is sold from the same section (Economy/PrinterRack.cs)
		if ( string.Equals( definitionPath, PrinterRack.ShopId, StringComparison.OrdinalIgnoreCase ) )
		{
			PrinterRack.TryBuy( player );
			return;
		}

		var owner = player.Network.Owner;
		var definition = MoneyPrinterDefinition.Get( definitionPath );
		if ( definition is null || definition.Prefab is null )
		{
			Notices.SendNotice( owner, "block", Color.Red, "Unknown printer.", 3 );
			return;
		}

		if ( MoneyPrinter.CountOwned( owner ) >= MoneyPrinterDefinition.MaxOwnedPerPlayer )
		{
			Notices.SendNotice( owner, "block", Color.Red, $"You already own {MoneyPrinterDefinition.MaxOwnedPerPlayer} printers.", 3 );
			return;
		}

		if ( !player.PlayerData.CanAfford( definition.Price ) )
		{
			Notices.SendNotice( owner, "block", Color.Red, "You don't have enough money.", 3 );
			return;
		}

		if ( !player.PlayerData.TryTakeMoney( definition.Price ) )
			return;

		if ( MoneyPrinter.TrySpawn( player, definition ) )
		{
			Notices.SendNotice( owner, "$", Color.Green, $"{definition.Title} purchased for {MoneyFormatter.Format( definition.Price )}.", 3 );
			return;
		}

		player.PlayerData.GiveMoney( definition.Price );
		Notices.SendNotice( owner, "block", Color.Red, "Unable to place the printer right now.", 3 );
	}
}
