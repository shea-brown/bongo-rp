/// <summary>How well a cooked dish came out (docs/jobs-cook-and-shops.md, "The mini-game"). Snacks are always Good.</summary>
public enum FoodQuality
{
	Good,
	Perfect,
	Burnt
}

/// <summary>One thing you can eat. Registered with <see cref="ItemCatalog"/> so it can sit in the pockets.</summary>
public sealed class FoodItem
{
	public string Id { get; init; }
	public string Title { get; init; }
	public string Description { get; init; }
	public string Model { get; init; }

	/// <summary>Health given in all.</summary>
	public int Heal { get; init; }

	/// <summary>0: the heal lands at once; else spread over this many seconds (and keeps going if you're shot).</summary>
	public float HealSeconds { get; init; }

	/// <summary>
	/// Cooked food only: health given slowly after the meal, over <see cref="RegenSeconds"/> ("Nourished" on the HUD;
	/// 2026-12-10: "more kind of like long-term like health regenerative properties"). One at a time: a new dish
	/// replaces what's left only when it gives more, so they don't stack.
	/// </summary>
	public int RegenHeal { get; init; }

	public float RegenSeconds { get; init; }

	/// <summary>How long eating takes: gun down, walking slowly; attack or a weapon switch cancels it.</summary>
	public float EatSeconds { get; init; }

	/// <summary>A drink: the HUD says "Drinking" rather than "Eating", the I screen's menu "Drink", and it sounds like a sip.</summary>
	public bool Drink { get; init; }

	/// <summary>Sounds like a crunch while eaten (<see cref="FoodSounds"/>); other food sounds like a soft chew.</summary>
	public bool Crunchy { get; init; }

	/// <summary>Price at the counter or a shop.</summary>
	public int Price { get; init; }

	public int StackSize { get; init; } = 10;

	/// <summary>The dish this is a quality of (<c>bongo/food/burger</c>), or null for a snack.</summary>
	public string Dish { get; init; }

	public FoodQuality Quality { get; init; }
}

/// <summary>What a cook needs from the supply crates in reach.</summary>
public enum SupplyKind
{
	Meat,
	Bread,
	Produce,
	Syrup
}

public sealed record SupplyDefinition( SupplyKind Kind, string Title, string Model, Color Tint, int Portions, int Price );

/// <summary>
/// A station in the cook panel's kitchen (docs/jobs-cook-and-shops.md, "Built: kitchen mini-game"; 2026-12-10:
/// "a little bit of a UI kind of mini game for you to play, rather than just like a couple of like skill things").
/// </summary>
public enum CookStepKind
{
	/// <summary>Something on the grill: each of <see cref="CookStep.Count"/> sides cooks for about <see cref="CookStep.Seconds"/>; click to flip, then to plate.</summary>
	Grill,

	/// <summary>A fryer basket: drop it, lift it when golden (about <see cref="CookStep.Seconds"/>).</summary>
	Fryer,

	/// <summary>The drinks fountain: the ticket's cup size, hold to pour to the line.</summary>
	Drink,

	/// <summary>The build board: the grilled or fried item and <see cref="CookStep.Count"/> toppings, stacked in the ticket's order.</summary>
	Board,

	/// <summary>
	/// The counter (hot dog, fries; 2026-12-13: they "shouldn't stack layers like a burger"): the grilled sausage
	/// goes into its bun (the fries tip into their box), then <see cref="CookStep.Count"/> condiments the ticket asks for,
	/// put on by hand: grab the bottle, shaker or spoon and drag it across the food ("grab a mustard bottle and squeeze
	/// it over"). Graded on how much of the food each one covers.
	/// </summary>
	Counter
}

/// <summary>
/// One graded thing a dish needs. A grill item gives one grade per side, everything else one. <c>Base</c>: the item
/// is what the build goes on (the toasted bun, the taco shell) rather than a layer of it.
/// </summary>
public sealed record CookStep( CookStepKind Kind, string Label, int Count = 0, float Seconds = 0f, bool Base = false )
{
	public int Grades => Kind == CookStepKind.Grill ? Math.Max( 1, Count ) : 1;
}

/// <summary>
/// A dish a cook can make at a station. <c>Plate</c> is what the build starts on when no station makes it (the hot
/// dog bun, the fry box). <c>Finish</c> is the last thing you put on or do that finishes the build, instead of a Done
/// button (2026-12-13: "finish by putting the top bun on"): the burger's top bun, a taco or hot dog's wrap.
/// </summary>
public sealed record DishRecipe( string Dish, string Title, SupplyKind[] Supplies, CookStep[] Steps, string[] Toppings, int OrderPay, string Plate = null, string Finish = "Serve" )
{
	/// <summary>How many grades the dish gets: all Perfect makes a Perfect dish, two Misses a Burnt one.</summary>
	public int Grades => Steps.Sum( x => x.Grades );

	public bool Has( CookStepKind kind ) => Steps.Any( x => x.Kind == kind );

	/// <summary>"grill, fryer, board": the stations, for the menu.</summary>
	public string StationsText => string.Join( ", ", Steps.Select( x => x.Kind ).Distinct().Select( x => x.ToString().ToLowerInvariant() ) );
}

/// <summary>A thing an NPC shop or a machine sells.</summary>
public enum OfferKind
{
	Food,
	Supply,
	Cart
}

public sealed record ShopOffer( OfferKind Kind, string Id, int Price, bool CookOnly = false );

public sealed record FoodShop( string Id, string Title, string Icon, string Subtitle, ShopOffer[] Offers );

/// <summary>
/// bongo.game food (docs/jobs-cook-and-shops.md, "Built: first slice"): every food item, the cook's recipes and
/// supplies, and what each shop sells. A C# table, not a GameResource (a new resource type needs an editor
/// restart and buys nothing until we want to edit food in the editor). Static: after merging a change to these
/// tables, restart the editor before testing (DEVELOPING.md, "Static data survives code reloads").
/// </summary>
public static class FoodCatalog
{
	public const string CookJobPath = "bongo/rp/jobs/cook.jobdef";

	const string Box = "models/citizen_props/cardboardbox01.vmdl";

	// ---- snacks (shops and machines) ----

	public const string Soda = "bongo/food/soda";
	public const string Coffee = "bongo/food/coffee";
	public const string Chips = "bongo/food/chips";
	public const string IceCream = "bongo/food/icecream";

	// ---- dishes (cooks); each also has _perfect and _burnt ----

	public const string Fries = "bongo/food/fries";
	public const string FountainSoda = "bongo/food/fountain_soda";
	public const string HotDog = "bongo/food/hotdog";
	public const string Taco = "bongo/food/taco";
	public const string Burger = "bongo/food/burger";

	/// <summary>
	/// The cook's own stove, put down anywhere (the id and the code still say "cart": it began as the food cart).
	/// 2026-12-10, couldn't find "any way to spawn a cooking station", so that's its name now.
	/// </summary>
	public const string CartId = "bongo/food/cart";
	public const int CartPrice = 400;
	public const string StationTitle = "Cooking station";

	/// <summary>A Perfect dish heals this much more (its regeneration too); a Burnt one this much.</summary>
	public const float PerfectScale = 1.2f;
	public const float BurntScale = 0.5f;

	static readonly FoodItem[] Snacks =
	[
		new() { Id = Soda, Title = "Soda", Model = "models/citizen_props/sodacan01.vmdl", Heal = 5, EatSeconds = 1f, Drink = true, Price = 10, Description = "A can of soda. Heals a little at once." },
		new() { Id = Coffee, Title = "Coffee", Model = "models/citizen_props/coffeemug01.vmdl", Heal = 5, EatSeconds = 1.5f, Drink = true, Price = 12, Description = "Gas station coffee. Heals a little at once." },
		new() { Id = Chips, Title = "Chips", Model = "models/citizen_props/chippacket01.vmdl", Heal = 10, EatSeconds = 2f, Crunchy = true, Price = 20, Description = "A bag of chips. About one pistol hit back, at once." },
		new() { Id = IceCream, Title = "Ice Cream", Model = "models/citizen_props/icecreamcone01.vmdl", Heal = 12, EatSeconds = 2.5f, Price = 25, Description = "An ice cream cone. Heals at once." },
	];

	/// <summary>
	/// The Good version of each dish; Perfect and Burnt are made from these. Cooked food is worth the trip (
	/// 2026-12-10: "maybe the food that you can get from a cook is a lot more nutritious, like heals you more"): two
	/// to five times a snack at once, then a slow regeneration. <see cref="Copy"/> adds the numbers to the description.
	/// Every food number lives in this file.
	/// </summary>
	static readonly FoodItem[] Dishes =
	[
		new() { Id = Fries, Title = "Fries", Model = Box, Heal = 25, HealSeconds = 3f, RegenHeal = 15, RegenSeconds = 60f, EatSeconds = 1.5f, Price = 20, StackSize = 5, Description = "Fresh fries from a cook." },
		new() { Id = FountainSoda, Title = "Fountain Soda", Model = "models/citizen_props/sodacan01.vmdl", Heal = 10, RegenHeal = 10, RegenSeconds = 60f, EatSeconds = 1f, Drink = true, Price = 10, StackSize = 5, Description = "Poured by a cook." },
		new() { Id = HotDog, Title = "Hot Dog", Model = "models/citizen_props/hotdog01.vmdl", Heal = 40, HealSeconds = 5f, RegenHeal = 25, RegenSeconds = 90f, EatSeconds = 2f, Price = 35, StackSize = 5, Description = "Grilled by a cook." },
		new() { Id = Taco, Title = "Taco", Model = Box, Crunchy = true, Heal = 50, HealSeconds = 6f, RegenHeal = 30, RegenSeconds = 120f, EatSeconds = 2.5f, Price = 40, StackSize = 5, Description = "Made by a cook." },
		new() { Id = Burger, Title = "Burger", Model = Box, Heal = 65, HealSeconds = 8f, RegenHeal = 40, RegenSeconds = 120f, EatSeconds = 3f, Price = 55, StackSize = 5, Description = "Made by a cook." },
	];

	/// <summary>
	/// The dishes and their kitchen stations (docs/jobs-cook-and-shops.md, "Built: kitchen mini-game"). A grill side
	/// or a basket is done at its Seconds; the grill and the fryer run while you build, so a dish is 10 to 25 s of
	/// play and a city order of three on one ticket about 40 s. The ticket picks the board's toppings from the list.
	/// </summary>
	public static readonly DishRecipe[] Recipes =
	[
		new( Fries, "Fries", [SupplyKind.Produce],
			[new( CookStepKind.Fryer, "Fries", Seconds: 7f ), new( CookStepKind.Counter, "Fry box", 1 )],
			["Salt", "Ketchup", "Cheese sauce"], 15, Plate: "Fry box", Finish: "Serve" ),
		new( FountainSoda, "Fountain Soda", [SupplyKind.Syrup], [new( CookStepKind.Drink, "Pour" )], [], 8 ),
		new( HotDog, "Hot Dog", [SupplyKind.Meat, SupplyKind.Bread],
			[new( CookStepKind.Grill, "Sausage", 2, 4.5f ), new( CookStepKind.Counter, "Bun", 2 )],
			["Ketchup", "Mustard", "Relish", "Onion"], 30, Plate: "Hot dog bun", Finish: "Wrap" ),
		new( Taco, "Taco", [SupplyKind.Meat, SupplyKind.Bread, SupplyKind.Produce],
			[new( CookStepKind.Fryer, "Shell", Seconds: 3.5f, Base: true ), new( CookStepKind.Grill, "Beef", 2, 4f ), new( CookStepKind.Board, "Build", 3 )],
			["Lettuce", "Cheese", "Salsa", "Sour cream", "Onion"], 40, Finish: "Wrap" ),
		new( Burger, "Burger", [SupplyKind.Meat, SupplyKind.Bread, SupplyKind.Produce],
			[new( CookStepKind.Grill, "Patty", 2, 6f ), new( CookStepKind.Grill, "Bun", 1, 3f, Base: true ), new( CookStepKind.Board, "Build", 4 )],
			["Cheese", "Lettuce", "Tomato", "Onion", "Pickles", "Ketchup", "Mustard"], 50, Finish: "Top bun" ),
	];

	public static readonly SupplyDefinition[] Supplies =
	[
		new( SupplyKind.Meat, "Meat", "models/citizen_props/crate01.vmdl", Color.White, 10, 80 ),
		new( SupplyKind.Bread, "Bread", Box, new Color( 1f, 0.85f, 0.6f ), 10, 40 ),
		new( SupplyKind.Produce, "Produce", Box, new Color( 0.55f, 1f, 0.55f ), 10, 40 ),
		new( SupplyKind.Syrup, "Soda Syrup", Box, new Color( 1f, 0.5f, 0.5f ), 20, 40 ),
	];

	public static readonly FoodShop[] Shops =
	[
		new( "gas_station", "Gas station", "local_gas_station", "Snacks and drinks",
			[new( OfferKind.Food, Soda, 10 ), new( OfferKind.Food, Coffee, 12 ), new( OfferKind.Food, Chips, 20 )] ),
		new( "supermarket", "Supermarket", "shopping_cart", "Groceries, and supplies for cooks",
			[
				new( OfferKind.Food, Soda, 10 ), new( OfferKind.Food, Chips, 20 ), new( OfferKind.Food, IceCream, 25 ),
				new( OfferKind.Supply, nameof( SupplyKind.Meat ), 80, true ), new( OfferKind.Supply, nameof( SupplyKind.Bread ), 40, true ),
				new( OfferKind.Supply, nameof( SupplyKind.Produce ), 40, true ), new( OfferKind.Supply, nameof( SupplyKind.Syrup ), 40, true ),
				new( OfferKind.Cart, CartId, CartPrice, true ),
			] ),
		new( "cooler", "Drinks cooler", "kitchen", "Help yourself", [new( OfferKind.Food, Soda, 10 )] ),
		new( "vending", "Vending machine", "local_drink", "Drinks", [new( OfferKind.Food, Soda, 10 )] ),
		new( "snack_machine", "Snack machine", "cookie", "Snacks", [new( OfferKind.Food, Chips, 20 )] ),
		// the taco place's registers: a point of sale for the cook's warmer (CookStation) and nothing else. No NPC
		// cashier, no NPC food (2026-12-10: "the cash register should basically just be like a point of sale").
		new( "taco", "Taco place", "lunch_dining", "Hot food from the cook", [] ),
	];

	/// <summary>
	/// What a cook buys for work: the four supply crates and the cooking station, at the supermarket's prices. Sold at
	/// the supermarket, in the M menu's shop and (crates) from the stove panel (2026-12-10: "I had kind of just
	/// been envisioning you purchasing this stuff from the menu").
	/// </summary>
	public static IEnumerable<ShopOffer> CookGear => Shop( "supermarket" ).Offers.Where( x => x.Kind is OfferKind.Supply or OfferKind.Cart );

	/// <summary>The cook gear line with this id: a supply kind's name ("Meat") or <see cref="CartId"/>.</summary>
	public static ShopOffer FindCookGear( string id ) => CookGear.FirstOrDefault( x => string.Equals( x.Id, id, StringComparison.OrdinalIgnoreCase ) );

	/// <summary>The crate line for a supply kind.</summary>
	public static ShopOffer CrateOffer( SupplyKind kind ) => FindCookGear( kind.ToString() );

	static readonly Dictionary<string, FoodItem> Items = new( StringComparer.OrdinalIgnoreCase );
	static bool _registered;

	/// <summary>Every food item, Perfect and Burnt included.</summary>
	public static IEnumerable<FoodItem> All
	{
		get
		{
			EnsureRegistered();
			return Items.Values;
		}
	}

	/// <summary>Builds the table and registers every item with <see cref="ItemCatalog"/>. Cheap after the first call.</summary>
	public static void EnsureRegistered()
	{
		if ( _registered ) return;
		_registered = true;

		foreach ( var snack in Snacks )
			Add( snack );

		foreach ( var dish in Dishes )
		{
			Add( Copy( dish, FoodQuality.Good ) );
			Add( Copy( dish, FoodQuality.Perfect ) );
			Add( Copy( dish, FoodQuality.Burnt ) );
		}
	}

	static void Add( FoodItem item )
	{
		Items[item.Id] = item;
		ItemCatalog.Register( new ItemDefinition
		{
			Id = item.Id,
			Title = item.Title,
			Description = item.Description,
			Kind = ItemKind.Item,
			StackSize = item.StackSize,
			Thumb = $"thumb:{item.Model}",
		} );
	}

	static FoodItem Copy( FoodItem dish, FoodQuality quality )
	{
		var scale = quality switch { FoodQuality.Perfect => PerfectScale, FoodQuality.Burnt => BurntScale, _ => 1f };
		var prefix = quality switch { FoodQuality.Perfect => "Perfect ", FoodQuality.Burnt => "Burnt ", _ => "" };
		var note = quality switch { FoodQuality.Perfect => " Perfect: 20% more.", FoodQuality.Burnt => " Burnt: half.", _ => "" };
		var heal = (int)MathF.Round( dish.Heal * scale );
		var regen = (int)MathF.Round( dish.RegenHeal * scale );
		var then = regen > 0 ? $", then {regen} more over {DurationText( dish.RegenSeconds )}" : "";

		return new FoodItem
		{
			Id = IdFor( dish.Id, quality ),
			Title = prefix + dish.Title,
			Description = $"{dish.Description} {HealText( heal, dish.HealSeconds )}{then}.{note}",
			Model = dish.Model,
			Heal = heal,
			HealSeconds = dish.HealSeconds,
			RegenHeal = regen,
			RegenSeconds = dish.RegenSeconds,
			EatSeconds = dish.EatSeconds,
			Drink = dish.Drink,
			Crunchy = dish.Crunchy,
			Price = (int)MathF.Round( dish.Price * scale ),
			StackSize = dish.StackSize,
			Dish = dish.Id,
			Quality = quality,
		};
	}

	static string HealText( int heal, float seconds ) => seconds > 0f ? $"Heals {heal} over {seconds:0} s" : $"Heals {heal} at once";

	/// <summary>"90 s", "2 min".</summary>
	public static string DurationText( float seconds ) => seconds >= 120f && seconds % 60f == 0f ? $"{seconds / 60f:0} min" : $"{seconds:0} s";

	/// <summary>The item id of a dish at a quality: <c>bongo/food/burger</c>, <c>..._perfect</c>, <c>..._burnt</c>.</summary>
	public static string IdFor( string dish, FoodQuality quality ) => quality switch
	{
		FoodQuality.Perfect => dish + "_perfect",
		FoodQuality.Burnt => dish + "_burnt",
		_ => dish,
	};

	public static FoodItem Get( string id )
	{
		if ( string.IsNullOrWhiteSpace( id ) ) return null;
		EnsureRegistered();
		return Items.TryGetValue( id, out var item ) ? item : null;
	}

	public static bool IsFood( string id ) => Get( id ) is not null;

	public static DishRecipe Recipe( string dish ) => Recipes.FirstOrDefault( x => string.Equals( x.Dish, dish, StringComparison.OrdinalIgnoreCase ) );

	public static SupplyDefinition Supply( SupplyKind kind ) => Supplies.First( x => x.Kind == kind );

	public static SupplyDefinition Supply( string name ) => Enum.TryParse<SupplyKind>( name, true, out var kind ) ? Supply( kind ) : null;

	public static FoodShop Shop( string id ) => Shops.FirstOrDefault( x => string.Equals( x.Id, id, StringComparison.OrdinalIgnoreCase ) );

	/// <summary>A shop line's name: the food's, the crate's, or the cart.</summary>
	public static string OfferTitle( ShopOffer offer ) => offer.Kind switch
	{
		OfferKind.Food => Get( offer.Id )?.Title ?? offer.Id,
		OfferKind.Supply => $"{Supply( offer.Id )?.Title} crate ({Supply( offer.Id )?.Portions} portions)",
		OfferKind.Cart => StationTitle,
		_ => offer.Id,
	};

	public static string OfferModel( ShopOffer offer ) => offer.Kind switch
	{
		OfferKind.Food => FoodModels.PathFor( Get( offer.Id ) ),
		OfferKind.Supply => Supply( offer.Id )?.Model,
		OfferKind.Cart => CookStation.CartModel,
		_ => null,
	};

	public static string OfferDescription( ShopOffer offer ) => offer.Kind switch
	{
		OfferKind.Food => Get( offer.Id )?.Description,
		OfferKind.Supply => "For cooks. Put it within reach of a stove and the stove uses it.",
		OfferKind.Cart => "Cooks only, one each. A stove you put down anywhere: your own place becomes a restaurant. Customers buy from its warmer.",
		_ => null,
	};

	// ---- the Cook job ----

	public static bool IsCook( PlayerData data )
	{
		var job = data?.CurrentJob;
		if ( job is null ) return false;

		return string.Equals( job.ResourcePath, CookJobPath, StringComparison.OrdinalIgnoreCase )
			|| string.Equals( job.Title, "Cook", StringComparison.OrdinalIgnoreCase );
	}

	public static int CooksOnline() => Game.ActiveScene is null ? 0 : PlayerData.All.Count( x => x.IsValid() && x.Network.Owner is not null && IsCook( x ) );
}
