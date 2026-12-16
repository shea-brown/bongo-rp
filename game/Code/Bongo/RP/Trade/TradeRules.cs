using Sandbox.UI;

/// <summary>
/// bongo.game trade (docs/crime-launch-plan.md, slice E, "Built: E"): the numbers for gun shipments and merchant
/// shelves, every one a server convar. 2026-12-13: "a shelf a player places and stocks with a price per item,
/// limited but reasonable quantity"; "gun dealer buys a whole crate of a weapon".
/// </summary>
public static class TradeRules
{
	// ---- shipments ----

	[Title( "Shipment Size" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 300 ), Range( 1, 50 ), Step( 1 )]
	[ConVar( "bongo.shipment.size", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Weapons in one gun dealer shipment crate." )]
	public static int ShipmentSize { get; set; } = 10;

	[Title( "Shipment Unit Price" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 301 ), Range( 0.05f, 2f ), Step( 0.05f )]
	[ConVar( "bongo.shipment.unit_price", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Each weapon in a shipment costs this fraction of its M shop price (0.6: 40% off, the earlier design's number)." )]
	public static float ShipmentUnitPrice { get; set; } = 0.6f;

	[Title( "Shipments Out" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 302 ), Range( 1, 20 ), Step( 1 )]
	[ConVar( "bongo.shipment.max_per_player", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Shipment crates one player may have out at once." )]
	public static int MaxShipmentsPerPlayer { get; set; } = 3;

	[Title( "Shipments: Sharing Takes" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 303 )]
	[ConVar( "bongo.shipment.shared_take", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "1: players the owner shares props with (M menu, Property) may take from the owner's crates. 0: only the owner (and anyone, once the owner opens the crate with Shift+E)." )]
	public static bool ShipmentSharedTake { get; set; } = true;

	// ---- shelves ----

	[Title( "Shelf Price" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 310 ), Range( 0, 10000 ), Step( 50 )]
	[ConVar( "bongo.shelf.price", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "What a merchant shelf costs in the M shop." )]
	public static int ShelfPrice { get; set; } = 400;

	[Title( "Shelves Per Player" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 311 ), Range( 0, 10 ), Step( 1 )]
	[ConVar( "bongo.shelf.max_per_player", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Merchant shelves one player may own." )]
	public static int MaxShelvesPerPlayer { get; set; } = 2;

	[Title( "Shelves: Anyone" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 312 )]
	[ConVar( "bongo.shelf.anyone", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "1: any job may buy a merchant shelf. 0: gun dealers and cooks only." )]
	public static bool ShelfAnyone { get; set; } = true;

	[Title( "Shelf Rungs" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 313 ), Range( 1, 6 ), Step( 1 )]
	[ConVar( "bongo.shelf.rungs", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Rungs used on a new shelf (at most what the model has). Existing shelves keep theirs." )]
	public static int ShelfRungs { get; set; } = 4;

	[Title( "Shelf Columns" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 314 ), Range( 1, 4 ), Step( 1 )]
	[ConVar( "bongo.shelf.columns", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Slots side by side on each rung of a new shelf. Existing shelves keep theirs." )]
	public static int ShelfColumns { get; set; } = 2;

	[Title( "Shelf Slot Size" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 315 ), Range( 1, 100 ), Step( 1 )]
	[ConVar( "bongo.shelf.slot_max", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Most of one item a shelf slot holds." )]
	public static int SlotMax { get; set; } = 10;

	[Title( "Shelf Low Stock" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 316 ), Range( 0, 20 ), Step( 1 )]
	[ConVar( "bongo.shelf.low_stock", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "A slot with this many or fewer left shows LOW STOCK." )]
	public static int LowStock { get; set; } = 2;

	[Title( "Shelf Max Price" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 317 ), Range( 1, 1000000 ), Step( 100 )]
	[ConVar( "bongo.shelf.max_price", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Highest price an owner may set on one item." )]
	public static int MaxPrice { get; set; } = 50000;

	[Title( "Shelf Reach" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 318 ), Range( 50, 500 ), Step( 10 )]
	[ConVar( "bongo.shelf.reach", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "How close (units) a buyer or the owner must stand to use a shelf; the panel closes a little further out." )]
	public static float ShelfReach { get; set; } = 180f;

	[Title( "Shelf Stock Reach" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 319 ), Range( 50, 1000 ), Step( 10 )]
	[ConVar( "bongo.shelf.stock_reach", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Shipment crates this close (units) to a shelf can stock it from the shelf's panel." )]
	public static float StockReach { get; set; } = 250f;

	[Title( "Shelf Model Turn" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 320 ), Range( 0, 270 ), Step( 90 )]
	[ConVar( "bongo.shelf.model_yaw", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Degrees to turn which side of a bongo.shelf.model shelf counts as its front (180 if new shelves face away from the buyer). Applies to shelves placed from now on; the assembled shelf is open on every side." )]
	public static float ShelfModelYaw { get; set; } = 0f;

	[Title( "Shelf Spin Speed" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 321 ), Range( 0, 180 ), Step( 5 )]
	[ConVar( "bongo.shelf.spin_speed", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Degrees a second the item on a stocked shelf slot turns, so people can see what it is. 0 = still, side on." )]
	public static float SpinSpeed { get; set; } = 30f;

	[Title( "Shelf Model" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 322 )]
	[ConVar( "bongo.shelf.model", ConVarFlags.Server | ConVarFlags.Saved, Help = "Empty (default): new shelves are assembled from the kitchen shelving's board and posts, chest high with even rungs. A stock model path (e.g. models/sbox/kitchen/kitchen_shelving/kitchen_shelving_01.vmdl): new shelves use that model whole, rungs read from its collision." )]
	public static string ShelfModel { get; set; } = "";

	/// <summary>The price per weapon in a shipment of this M shop weapon.</summary>
	public static int ShipmentUnitPriceOf( ShopItem weapon ) =>
		weapon is null ? 0 : Math.Max( 1, (int)MathF.Round( weapon.Price * Math.Clamp( ShipmentUnitPrice, 0.01f, 10f ) ) );

	/// <summary>A whole shipment of this weapon.</summary>
	public static int ShipmentPriceOf( ShopItem weapon ) => ShipmentUnitPriceOf( weapon ) * Math.Max( 1, ShipmentSize );

	/// <summary>Whether this player's job may buy a shelf.</summary>
	public static bool MayOwnShelf( PlayerData data ) =>
		data.IsValid() && (ShelfAnyone || ShopCatalog.IsGunDealer( data ) || FoodCatalog.IsCook( data ));

	/// <summary>A price to start a newly stocked slot at: the M shop's, else the counter's, else 100.</summary>
	public static int DefaultPriceFor( string itemId )
	{
		if ( ShopCatalog.FindWeapon( itemId ) is { } weapon ) return weapon.Price;
		if ( FoodCatalog.Get( itemId ) is { } food ) return Math.Max( 1, food.Price );
		return 100;
	}

	/// <summary>Every non-weapon item id the shop code knows comes from <see cref="FoodCatalog"/> for now; registers them.</summary>
	public static ItemDefinition Item( string itemId )
	{
		FoodCatalog.EnsureRegistered();
		return ItemCatalog.Get( itemId );
	}

	static readonly Dictionary<string, Model> _displayModels = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>
	/// The model to show an item by on a shelf: food's own model, a weapon prefab's first model (its dropped world
	/// model), or null (the slot shows its label alone).
	/// </summary>
	public static Model DisplayModelFor( string itemId )
	{
		if ( string.IsNullOrWhiteSpace( itemId ) ) return null;
		if ( _displayModels.TryGetValue( itemId, out var cached ) ) return cached;

		Model model = null;
		try
		{
			if ( FoodCatalog.Get( itemId ) is { } food && !string.IsNullOrWhiteSpace( FoodModels.PathFor( food ) ) )
			{
				model = Model.Load( FoodModels.PathFor( food ) );
			}
			else if ( itemId.EndsWith( ".prefab", StringComparison.OrdinalIgnoreCase ) )
			{
				var prefab = GameObject.GetPrefab( itemId );
				model = prefab?.GetComponentsInChildren<ModelRenderer>( true )
					.Select( x => x.Model )
					.FirstOrDefault( x => x is not null && !x.IsError );
			}
		}
		catch ( Exception ex )
		{
			Log.Warning( $"[Trade] No display model for {itemId}: {ex.Message}" );
		}

		if ( model is not null && model.IsError ) model = null;
		_displayModels[itemId] = model;
		return model;
	}

	/// <summary>Host: the live PlayerData of a Steam ID, or null while they're offline.</summary>
	public static PlayerData Online( long steamId ) =>
		steamId == 0 || Game.ActiveScene is null ? null : PlayerData.All.FirstOrDefault( x => x.IsValid() && x.Network.Owner is not null && x.SteamId == steamId );

	/// <summary>Host: the caller's live, standing player within <paramref name="reach"/> of a point, or null with a notice.</summary>
	public static Player CallerNear( Connection caller, Vector3 point, float reach )
	{
		var data = PlayerData.For( caller );
		var player = data?.Player;
		if ( !player.IsValid() || player.Health <= 0 || player.IsDowned ) return null;

		if ( player.WorldPosition.Distance( point ) > reach + 48f )
		{
			Notices.SendNotice( caller, "block", Color.Red, "You're too far away.", 3 );
			return null;
		}

		return player;
	}
}
