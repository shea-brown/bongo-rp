using System.IO;
using Sandbox.UI;

/// <summary>
/// bongo.game food and shops (docs/jobs-cook-and-shops.md, "Built: first slice").
///
/// Every peer: finds the map's drinks coolers, vending machines and snack machines and, on Rockford, the taco
/// place's stove and registers, by model file name like <see cref="BankSystem"/>, and adds a local
/// <see cref="FoodFixture"/> to each; on Rockford it also builds the shopkeepers (<see cref="ShopNpc"/>) at fixed
/// points. Same map, same scan, so every peer agrees where the sellers are, and the host checks purchases against
/// its own list.
///
/// Host: spawns the restaurant's <see cref="CookStation"/> on the taco place's stove, ticks eating and healing
/// for every player, and sells from the shops.
/// </summary>
public sealed class FoodSystem : GameObjectSystem<FoodSystem>
{
	public const string StoveModel = "kitchen_stove001a";
	public const string RegisterModel = "cashregister01";

	/// <summary>Self-serve machines: model file name to the shop they sell from.</summary>
	static readonly Dictionary<string, string> VendorModels = new( StringComparer.OrdinalIgnoreCase )
	{
		["cooler"] = "cooler",
		["vending_machine"] = "vending",
		["snack_machine"] = "snack_machine",
	};

	/// <summary>
	/// The taco place on Rockford, from its props (docs/jobs-cook-and-shops.md, section 2; checked against the
	/// map's scene file 2026-12-10: stove at (724,1876,544), registers at (704,2112,582) and (861,1775,578)).
	/// </summary>
	internal static readonly BBox RockfordTacoPlace = new( new Vector3( 200f, 1450f, 450f ), new Vector3( 1000f, 2300f, 800f ) );

	public sealed record NpcSpot( string ShopId, string Name, Vector3 Position, float Yaw, string[] Clothing );

	static readonly string[] ClerkClothes =
	[
		"models/citizen_clothes/body/human02.clothing",
		"models/citizen_clothes/hat/baseball_cap/baseball_cap_blue_white.clothing",
		"models/citizen_clothes/shirt/polo_shirt/polo_shirt.clothing",
		"models/citizen_clothes/trousers/loosetrousers/loose_trousers.clothing",
		"models/citizen_clothes/shoes/boots/black_boots.clothing",
	];

	static readonly string[] CashierClothes =
	[
		"models/citizen_clothes/body/human05.clothing",
		"models/citizen_clothes/shirt/polo_shirt/polo_shirt_white.clothing",
		"models/citizen_clothes/trousers/loosetrousers/loose_trousers.clothing",
		"models/citizen_clothes/shoes/boots/black_boots.clothing",
	];

	static readonly string[] ChefClothes =
	[
		"models/citizen_clothes/body/human08.clothing",
		"models/citizen_clothes/hat/chefs_hat/chefs_hat.clothing",
		"models/citizen_clothes/shirt/chef_shirt/chef_shirt.clothing",
		"models/citizen_clothes/trousers/loosetrousers/loose_trousers.clothing",
		"models/citizen_clothes/shoes/boots/black_boots.clothing",
	];

	/// <summary>
	/// Where Rockford's shopkeepers stand: behind the tills, facing the customers. The register models face the
	/// clerk's side (east station +x, west station -x, mirrored), so each clerk stands about 42 units along the
	/// register's forward and turns back to face the shop. Read from the scene file, not walked in game: check
	/// each spot in play mode (`/foodtest npcs` lists them) and move them here.
	/// </summary>
	public static readonly NpcSpot[] RockfordSpots =
	[
		new( "gas_station", "Gas station clerk", new Vector3( 1010f, 3968f, 544f ), 180f, ClerkClothes ),
		new( "gas_station", "Gas station clerk", new Vector3( -14642f, 2624f, 392f ), 0f, ClerkClothes ),
		new( "supermarket", "Supermarket cashier", new Vector3( 1592f, 6082f, 574f ), -90f, CashierClothes ), // behind the first checkout, facing the belt (was on the customer side at 1602,5976; 2026-12-14)
		// no cashier at the taco place since 2026-12-10 (restaurants are the players'; its register is a point
		// of sale for the cook). It stood at (746, 2112, 544), yaw 180, in ChefClothes.
	];

	/// <summary>How close to a seller (a clerk, a machine, a register) the host accepts a purchase.</summary>
	public const float SellerReach = 220f;

	/// <summary>Scan every few seconds until the map's fixtures are found, then now and then (a map reload, streamed props).</summary>
	const float ScanInterval = 5f;
	const float SlowScanInterval = 30f;
	const float TickInterval = 0.25f;

	readonly List<FoodFixture> _fixtures = new();
	readonly List<ShopNpc> _npcs = new();
	bool _npcsBuilt;
	RealTimeSince _sinceScan = ScanInterval;
	RealTimeSince _sinceTick;

	public FoodSystem( Scene scene ) : base( scene )
	{
		FoodCatalog.EnsureRegistered();

		if ( scene.IsEditor )
			return;

		Listen( Stage.StartUpdate, 0, Tick, "FoodSystem" );
	}

	public IReadOnlyList<FoodFixture> Fixtures => _fixtures;
	public IReadOnlyList<ShopNpc> Npcs => _npcs;

	void Tick()
	{
		if ( _sinceScan >= (_fixtures.Count > 0 ? SlowScanInterval : ScanInterval) )
		{
			_sinceScan = 0;
			Scan();
		}

		if ( Networking.IsHost && _sinceTick >= TickInterval )
		{
			var delta = (float)_sinceTick;
			_sinceTick = 0;

			foreach ( var data in Scene.GetAll<PlayerData>() )
				if ( data.IsValid() && data.Network.Owner is not null )
					data.TickFood( delta );
		}
	}

	// ---- the map ----

	static string ModelKey( Model model )
	{
		var path = model?.ResourcePath;
		if ( string.IsNullOrEmpty( path ) ) path = model?.Name;
		if ( string.IsNullOrEmpty( path ) ) return null;

		var name = Path.GetFileNameWithoutExtension( path );
		if ( name.EndsWith( "_c", StringComparison.OrdinalIgnoreCase ) ) name = name[..^2];
		return name;
	}

	bool IsRockford()
	{
		var map = Scene.GetAllComponents<MapInstance>().FirstOrDefault( x => !string.IsNullOrWhiteSpace( x.MapName ) );
		var name = map?.MapName ?? LaunchArguments.Map;
		return MapIdents.IsRockford( name );
	}

	void Scan()
	{
		_fixtures.RemoveAll( x => !x.IsValid() );
		_npcs.RemoveAll( x => !x.IsValid() );

		var rockford = IsRockford();
		int vendors = 0, stoves = 0, registers = 0;

		foreach ( var renderer in Scene.GetAllComponents<ModelRenderer>() )
		{
			var go = renderer.GameObject;
			if ( !go.IsValid() || !go.Enabled ) continue;

			var key = ModelKey( renderer.Model );
			if ( key is null ) continue;

			FoodFixture.Kinds kind;
			string shop = null;
			if ( VendorModels.TryGetValue( key, out var vendorShop ) )
			{
				kind = FoodFixture.Kinds.Vendor;
				shop = vendorShop;
			}
			else if ( rockford && string.Equals( key, StoveModel, StringComparison.OrdinalIgnoreCase ) && RockfordTacoPlace.Contains( go.WorldPosition ) )
				kind = FoodFixture.Kinds.Stove;
			else if ( rockford && string.Equals( key, RegisterModel, StringComparison.OrdinalIgnoreCase ) && RockfordTacoPlace.Contains( go.WorldPosition ) )
				kind = FoodFixture.Kinds.Register;
			else
				continue;

			// map props only: the same model spawned from the spawn menu isn't a shop
			if ( go.Components.Get<FoodFixture>() is not null || !MapProps.IsMapObject( go ) )
				continue;

			var fixture = go.Components.Create<FoodFixture>();
			fixture.Kind = kind;
			fixture.ShopId = kind == FoodFixture.Kinds.Register ? "taco" : shop;
			_fixtures.Add( fixture );

			if ( kind == FoodFixture.Kinds.Vendor ) vendors++;
			else if ( kind == FoodFixture.Kinds.Stove ) stoves++;
			else registers++;
		}

		if ( vendors + stoves + registers > 0 )
			Log.Info( $"Food: {vendors} drink and snack machines, {stoves} kitchen stove, {registers} taco place registers found; {_fixtures.Count} fixtures in all" );

		if ( Networking.IsHost )
			EnsureRestaurantStations();

		// the shopkeepers go in once the map's taco place has been seen, so they stand on a loaded floor
		if ( rockford && !_npcsBuilt && _fixtures.Any( x => x.IsValid() && x.Kind == FoodFixture.Kinds.Stove ) )
		{
			_npcsBuilt = true;
			foreach ( var spot in RockfordSpots )
				BuildNpc( spot );

			Log.Info( $"Food: {_npcs.Count} shopkeepers placed" );
		}
	}

	/// <summary>Host: one restaurant station on each map stove that has none.</summary>
	void EnsureRestaurantStations()
	{
		foreach ( var stove in _fixtures.Where( x => x.IsValid() && x.Kind == FoodFixture.Kinds.Stove ) )
		{
			var existing = Scene.GetAll<CookStation>().Any( x => x.IsValid() && !x.IsCart && x.WorldPosition.Distance( stove.WorldPosition ) < 64f );
			if ( existing ) continue;

			CookStation.SpawnRestaurant( Scene, stove.WorldPosition, stove.WorldRotation );
			Log.Info( $"Food: restaurant cook station at {stove.WorldPosition}" );
		}
	}

	/// <summary>Builds a shopkeeper on this peer, standing on whatever floor is under the spot.</summary>
	public ShopNpc BuildNpc( NpcSpot spot )
	{
		var position = spot.Position;
		var trace = Scene.Trace.Ray( position + Vector3.Up * 24f, position - Vector3.Up * 96f )
			.WithoutTags( "player" )
			.Run();
		if ( trace.Hit ) position = trace.EndPosition;

		var npc = ShopNpc.Create( Scene, spot.ShopId, spot.Name, position, spot.Yaw, spot.Clothing );
		_npcs.Add( npc );
		return npc;
	}

	/// <summary>Host, from /foodtest npc: a shopkeeper where an admin stands, on every peer now in the game.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	public static void BuildTestNpc( string shopId, Vector3 position, float yaw )
	{
		var clothes = string.Equals( shopId, "taco", StringComparison.OrdinalIgnoreCase ) ? ChefClothes : ClerkClothes;
		Current?.BuildNpc( new NpcSpot( shopId, FoodCatalog.Shop( shopId )?.Title ?? "Shopkeeper", position, yaw, clothes ) );
	}

	/// <summary>Host, from /foodtest npcs clear: removes every shopkeeper on every peer.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	public static void ClearNpcs()
	{
		if ( Current is not { } system ) return;
		foreach ( var npc in system._npcs.Where( x => x.IsValid() ) )
			npc.GameObject.Destroy();
		system._npcs.Clear();
	}

	/// <summary>Whether a position is within reach of something that sells from this shop: a clerk, a machine or a register.</summary>
	public bool IsNearSeller( Vector3 position, string shopId )
	{
		foreach ( var npc in _npcs )
			if ( npc.IsValid() && !npc.IsDead && string.Equals( npc.ShopId, shopId, StringComparison.OrdinalIgnoreCase ) && npc.WorldPosition.Distance( position ) <= SellerReach )
				return true;

		foreach ( var fixture in _fixtures )
			if ( fixture.IsValid() && fixture.Kind != FoodFixture.Kinds.Stove && string.Equals( fixture.ShopId, shopId, StringComparison.OrdinalIgnoreCase )
				&& fixture.WorldPosition.Distance( position ) <= SellerReach )
				return true;

		return false;
	}

	// ---- buying ----

	/// <summary>bongo crime: seconds until a robbed store around this position opens again, 0 when none is closed here (Crime/CrimeSystem.Closures.cs).</summary>
	public static float StoreClosedLeft( Vector3 position ) => CrimeSystem.Current?.ClosedLeftAt( position ) ?? 0f;

	/// <summary>Whether a shop line is for sale to this player right now (cooks-only lines).</summary>
	public static bool IsOffered( FoodShop shop, ShopOffer offer, PlayerData data, out string why )
	{
		why = null;
		if ( offer.CookOnly && !FoodCatalog.IsCook( data ) )
		{
			why = "Cooks only";
			return false;
		}

		return true;
	}

	/// <summary>Host: sells one line of a shop to a player standing at one of its sellers.</summary>
	public static void TryBuy( PlayerData data, string shopId, int index )
	{
		if ( !Networking.IsHost || !data.IsValid() || data.Network.Owner is not { } to ) return;

		var shop = FoodCatalog.Shop( shopId );
		var offer = shop is not null && index >= 0 && index < shop.Offers.Length ? shop.Offers[index] : null;
		var player = data.Player;

		string reason = null;
		if ( offer is null ) reason = "That isn't sold here.";
		else if ( !player.IsValid() || player.Health <= 0 || player.IsDowned ) reason = "You need to be up for that.";
		else if ( StoreClosedLeft( player.WorldPosition ) is var closed && closed > 0f ) reason = $"Closed after a robbery. Opens again in {JobManager.FormatCooldown( closed )}.";
		else if ( Current?.IsNearSeller( player.WorldPosition, shop.Id ) != true ) reason = "Walk up to the counter to buy.";
		else if ( !IsOffered( shop, offer, data, out var why ) ) reason = why + ".";
		else if ( !data.CanAfford( offer.Price ) ) reason = "You don't have enough cash.";
		else if ( offer.Kind == OfferKind.Food && !data.CanFitInPockets( offer.Id, 1 ) ) reason = "Your pockets are full.";
		else reason = WhyNoMoreGear( offer, to );

		if ( reason is not null )
		{
			Notices.SendNotice( to, "block", Color.Orange, reason, 3 );
			return;
		}

		if ( !data.TryTakeMoney( offer.Price ) ) return;

		var done = offer.Kind switch
		{
			OfferKind.Food => data.AddToPockets( offer.Id, 1 ) == 0,
			OfferKind.Supply => SupplyCrate.TrySpawn( player, FoodCatalog.Supply( offer.Id ) ),
			OfferKind.Cart => CookStation.TrySpawnCart( player ),
			_ => false,
		};

		if ( !done )
		{
			data.GiveMoney( offer.Price );
			Notices.SendNotice( to, "block", Color.Orange, "Couldn't do that right now; you weren't charged.", 3 );
			return;
		}

		var where = offer.Kind == OfferKind.Food ? ", in your pockets (I)" : ", in front of you";
		Notices.SendNotice( to, "$", Color.Green, $"{FoodCatalog.OfferTitle( offer )}: {MoneyFormatter.Format( offer.Price )}{where}.", 3 );
	}

	// ---- cook gear from anywhere: the M menu's shop and the stove panel ----

	/// <summary>Why this player can't have one more crate or station out, or null.</summary>
	static string WhyNoMoreGear( ShopOffer offer, Connection to )
	{
		if ( offer.Kind == OfferKind.Supply && SupplyCrate.CountOwned( to ) >= SupplyCrate.MaxOwnedPerPlayer )
			return $"You have {SupplyCrate.MaxOwnedPerPlayer} crates out already. Use them up first.";

		if ( offer.Kind == OfferKind.Cart && CookStation.CountCarts( to ) >= 1 )
			return $"You have a {FoodCatalog.StationTitle.ToLowerInvariant()} already. Pick it up with the physgun to move it.";

		return null;
	}

	/// <summary>
	/// Cash, then the bank, for cook gear ordered from the M menu or the stove (a phone order, paid by card when the
	/// cash runs short). On the owner's machine the bank is <see cref="PlayerData.LocalBankBalance"/>.
	/// </summary>
	public static int FundsFor( PlayerData data )
	{
		if ( !data.IsValid() ) return 0;
		var bank = Networking.IsHost ? data.BankBalance : data.LocalBankBalance;
		return (int)Math.Min( int.MaxValue, (long)Math.Max( 0, data.Money ) + Math.Max( 0, bank ) );
	}

	/// <summary>
	/// Host: a cook buys a crate or the cooking station from the M menu's shop (<paramref name="nextTo"/> null:
	/// put in front of him, like the supermarket does) or orders a crate from a stove's panel (delivered next to
	/// <paramref name="nextTo"/>). Same prices as the supermarket; cash first, then the bank.
	/// </summary>
	public static void TryBuyCookGear( PlayerData data, string id, CookStation nextTo )
	{
		if ( !Networking.IsHost || !data.IsValid() || data.Network.Owner is not { } to ) return;

		var offer = FoodCatalog.FindCookGear( id );
		var player = data.Player;

		string reason = null;
		if ( offer is null ) reason = "That isn't sold here.";
		else if ( !player.IsValid() || player.Health <= 0 || player.IsDowned ) reason = "You need to be up for that.";
		else if ( !FoodCatalog.IsCook( data ) ) reason = "Cooks only. Take the Cook job (M menu, Jobs).";
		else if ( nextTo is not null && offer.Kind != OfferKind.Supply ) reason = "Only supplies are delivered to the stove.";
		else if ( nextTo is not null && (!nextTo.IsValid() || player.WorldPosition.Distance( nextTo.WorldPosition ) > CookStation.CookReach) ) reason = "Stand at the stove to order supplies.";
		else if ( FundsFor( data ) < offer.Price ) reason = $"You need {MoneyFormatter.Format( offer.Price )} in cash or the bank.";
		else reason = WhyNoMoreGear( offer, to );

		if ( reason is not null )
		{
			Notices.SendNotice( to, "block", Color.Orange, reason, 3 );
			return;
		}

		if ( !PersonalVehicleSystem.TryPay( data, offer.Price, bankFirst: false ) ) return;

		var done = offer.Kind switch
		{
			OfferKind.Supply when nextTo is not null => SupplyCrate.TrySpawnNear( player, FoodCatalog.Supply( offer.Id ), nextTo ),
			OfferKind.Supply => SupplyCrate.TrySpawn( player, FoodCatalog.Supply( offer.Id ) ),
			OfferKind.Cart => CookStation.TrySpawnCart( player ),
			_ => false,
		};

		if ( !done )
		{
			// back as cash: simpler than splitting it again, and the player loses nothing
			data.GiveMoney( offer.Price );
			Notices.SendNotice( to, "block", Color.Orange, "Couldn't place that here; you got your money back as cash.", 3 );
			return;
		}

		var where = nextTo is not null ? ", next to the stove" : ", in front of you";
		Notices.SendNotice( to, "$", Color.Green, $"{FoodCatalog.OfferTitle( offer )}: {MoneyFormatter.Format( offer.Price )}{where}.", 3 );
	}
}
