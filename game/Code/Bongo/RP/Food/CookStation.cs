using Bongo.RP.UI;
using Sandbox.UI;

/// <summary>
/// bongo.game: where a cook works (docs/jobs-cook-and-shops.md, "The cook loop"; "Built: first slice").
///
/// Two kinds, one class:
/// - **The restaurant** (Rockford's taco place): the host spawns one, invisible, on the map's kitchen stove
///   (<see cref="FoodSystem"/>); the stove and the two registers get a local <see cref="FoodFixture"/> that opens
///   its panels. Any cook can use it, two at a time. Takings go into the till, per cook, so a robbery can take
///   them (answer 5); a cook empties his share at the stove or a register. The building's doors are
///   buyable like any other (answer 6; 2026-12-10: "you should be able to role play and like make this your
///   own place"). No NPC cashier: the registers sell the warmer's dishes while a cook is on shift
///   (<see cref="OnShift"/>), and say Closed otherwise.
/// - **The cooking station** (the code still says cart; it began as the food cart): bought at the supermarket or
///   the M menu's shop (cooks only, one each), placed like a printer, so any owned place can be a restaurant. Only
///   its owner cooks on it; anyone can buy from it, and the money goes straight to the cook. It can be shot apart.
///
/// Cooking: pick a dish (or a city order's dishes) whose supplies are in crates within <see cref="SupplyReach"/>,
/// work its stations in <see cref="CookPanel"/>'s kitchen (scored on the cook's machine, checked loosely here), and
/// each dish goes into the warmer as Perfect, Good or Burnt. Supplies are used when the dish is done. From the warmer a dish is sold to
/// players, served to a city order (the solo cook's income), or taken into the cook's pockets.
///
/// Host truth is in plain lists; what the panels need goes out as short [Sync] strings.
/// </summary>
public sealed class CookStation : Component, Component.IPressable, IPhysgunEvent, Component.IDamageable
{
	public const string CartModel = "models/sbox/kitchen/kitchen_work_counter_03/kitchen_work_counter_03.vmdl"; // a steel work counter (2026-12-14): the old oven rendered as "a weird blue stove"

	/// <summary>Crates this close to the stove are used.</summary>
	[ConVar( "bongo.cook.supply_reach", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.Saved, Help = "How far from a stove its supply crates count, in units. Default 300." )]
	public static float SupplyReach { get; set; } = 300f;

	/// <summary>A register, cashier or cook this close to the restaurant's stove belongs to it.</summary>
	public const float RestaurantReach = 600f;

	/// <summary>A cook must stand this close to cook.</summary>
	public const float CookReach = 180f;

	/// <summary>A customer must stand this close to the cart (or a register) to buy.</summary>
	public const float CounterReach = 220f;

	public const int WarmerSize = 10;
	public const int MaxCooksAtRestaurant = 2;
	public const int MaxOrders = 3;
	public const float OrderSeconds = 120f;

	/// <summary>A cook is on shift for this long after using the station, while within <see cref="ShiftReach"/>.</summary>
	public const float ShiftSeconds = 300f;
	public const float ShiftReach = 800f;

	public const float CartMaxHealth = 150f;

	[Sync( SyncFlags.FromHost )] public bool IsCart { get; set; }

	/// <summary>The warmer, "itemId,cookSteamId;..." (host truth: <see cref="_warmer"/>).</summary>
	[Sync( SyncFlags.FromHost )] public string WarmerText { get; private set; } = "";

	/// <summary>The till, "cookSteamId=amount;..." (restaurant only).</summary>
	[Sync( SyncFlags.FromHost )] public string TillText { get; private set; } = "";

	[Sync( SyncFlags.FromHost )] public int TillTotal { get; private set; }

	/// <summary>Open city orders, "number|expiresAt|dish+dish;...".</summary>
	[Sync( SyncFlags.FromHost )] public string OrdersText { get; private set; } = "";

	/// <summary>How many cooks are cooking right now (for the HUD; sizzle and smoke later).</summary>
	[Sync( SyncFlags.FromHost )] public int Cooking { get; private set; }

	[Sync( SyncFlags.FromHost )] public float Health { get; set; } = CartMaxHealth;

	/// <summary>A cook is on shift here (used it in the last <see cref="ShiftSeconds"/>, still near): the restaurant's registers are open.</summary>
	[Sync( SyncFlags.FromHost )] public bool OnShift { get; private set; }

	/// <summary>Host: cooks who've had a city order explained to them, once a session (the first order a cook sees says what it is).</summary>
	static readonly HashSet<long> _ordersExplained = new();

	sealed record WarmerDish( string Id, long Cook );
	sealed class Order { public int Number; public float ExpiresAt; public List<string> Dishes = new(); }
	sealed record Session( string Dish, float StartedAt );

	readonly List<WarmerDish> _warmer = new();
	readonly Dictionary<long, int> _till = new();
	readonly List<Order> _orders = new();
	/// <summary>Host: each cook's dishes on his ticket (one to <see cref="MaxTicketDishes"/>, a city order's at once).</summary>
	readonly Dictionary<Guid, List<Session>> _sessions = new();

	/// <summary>Dishes on one cook's ticket at once: a city order's three.</summary>
	public const int MaxTicketDishes = 3;
	readonly Dictionary<long, float> _lastUse = new();
	float _nextOrderAt;
	int _orderNumber;
	RealTimeSince _sinceTick;
	bool _destroyed;

	public Connection Owner => GameObject.GetComponent<Ownable>()?.Owner;

	// ---- pressing (the cart; the restaurant's stove is pressed through FoodFixture) ----

	static Player GetPlayer( IPressable.Event e ) => e.Source.IsValid() ? e.Source.GameObject.Root.GetComponent<Player>() : null;

	bool IsOwnersCart( Player player ) => IsCart && player.IsValid() && player.Network.Owner == Owner;

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e )
	{
		var player = GetPlayer( e );
		if ( IsOwnersCart( player ) )
			return new IPressable.Tooltip( "Cook", "outdoor_grill", $"Your {FoodCatalog.StationTitle.ToLowerInvariant()}, {(int)MathF.Ceiling( Health )} health" );

		var count = WarmerCount();
		return new IPressable.Tooltip( FoodCatalog.StationTitle, "lunch_dining", count > 0 ? $"{count} dish{(count == 1 ? "" : "es")} ready" : "Nothing ready yet" );
	}

	bool IPressable.CanPress( IPressable.Event e ) => GetPlayer( e ) is { } player && !player.IsDowned;

	bool IPressable.Press( IPressable.Event e )
	{
		var player = GetPlayer( e );
		if ( !player.IsValid() || player.IsProxy ) return true;

		if ( IsOwnersCart( player ) && FoodCatalog.IsCook( player.PlayerData ) )
			CookPanel.Current?.Open( this );
		else
			ShopPanel.Current?.Open( null, GameObject, this );

		return true;
	}

	void IPhysgunEvent.OnPhysgunGrab( IPhysgunEvent.GrabEvent e )
	{
		var owner = Owner;
		if ( !IsCart || (owner is not null && e.Grabber != owner) )
			e.Cancelled = true;
	}

	void IDamageable.OnDamage( in DamageInfo damage )
	{
		if ( !Networking.IsHost || !IsCart || _destroyed || GameObject.IsDestroyed || damage.Damage <= 0f ) return;

		Health = MathF.Max( 0f, Health - damage.Damage );
		if ( Health > 0f ) return;

		_destroyed = true;
		if ( Owner is { } owner )
		{
			var attacker = damage.Attacker?.Root.GetComponent<Player>();
			Notices.SendNotice( owner, "warning", Color.Orange, $"{(attacker.IsValid() ? attacker.RpName : "Someone")} wrecked your {FoodCatalog.StationTitle.ToLowerInvariant()}.", 4 );
		}

		PlayBreakEffects( WorldPosition );
		GameObject.Destroy();
	}

	// ---- reading the synced state (every peer) ----

	/// <summary>Dishes in the warmer by item id.</summary>
	public Dictionary<string, int> WarmerCounts()
	{
		var counts = new Dictionary<string, int>( StringComparer.OrdinalIgnoreCase );
		foreach ( var (id, _) in ParseWarmer() )
			counts[id] = counts.TryGetValue( id, out var n ) ? n + 1 : 1;

		return counts;
	}

	/// <summary>Dishes in the warmer that this cook made, by item id.</summary>
	public Dictionary<string, int> WarmerCountsBy( long cook )
	{
		var counts = new Dictionary<string, int>( StringComparer.OrdinalIgnoreCase );
		foreach ( var (id, by) in ParseWarmer() )
			if ( by == cook ) counts[id] = counts.TryGetValue( id, out var n ) ? n + 1 : 1;

		return counts;
	}

	public int WarmerCount() => string.IsNullOrEmpty( WarmerText ) ? 0 : WarmerText.Count( c => c == ';' ) + 1;

	IEnumerable<(string Id, long Cook)> ParseWarmer()
	{
		if ( string.IsNullOrEmpty( WarmerText ) ) yield break;

		foreach ( var entry in WarmerText.Split( ';', StringSplitOptions.RemoveEmptyEntries ) )
		{
			var parts = entry.Split( ',' );
			yield return (parts[0], parts.Length > 1 && long.TryParse( parts[1], out var cook ) ? cook : 0);
		}
	}

	/// <summary>This cook's share of the till.</summary>
	public int TillFor( long cook )
	{
		foreach ( var entry in (TillText ?? "").Split( ';', StringSplitOptions.RemoveEmptyEntries ) )
		{
			var parts = entry.Split( '=' );
			if ( parts.Length == 2 && long.TryParse( parts[0], out var id ) && id == cook && int.TryParse( parts[1], out var amount ) )
				return amount;
		}

		return 0;
	}

	public sealed record OrderView( int Number, float ExpiresAt, string[] Dishes );

	public List<OrderView> OpenOrders()
	{
		var list = new List<OrderView>();
		foreach ( var entry in (OrdersText ?? "").Split( ';', StringSplitOptions.RemoveEmptyEntries ) )
		{
			var parts = entry.Split( '|' );
			if ( parts.Length != 3 || !int.TryParse( parts[0], out var number ) || !float.TryParse( parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var expires ) )
				continue;

			list.Add( new OrderView( number, expires, parts[2].Split( '+', StringSplitOptions.RemoveEmptyEntries ) ) );
		}

		return list;
	}

	/// <summary>Why this dish can't be cooked here now (supplies, warmer), or null.</summary>
	public string WhyCantCook( DishRecipe recipe )
	{
		if ( recipe is null ) return "Unknown dish.";
		if ( WarmerCount() >= WarmerSize ) return "The warmer is full.";

		var missing = MissingSupplies( recipe );
		return missing.Count > 0 ? $"Out of {JoinAnd( missing.Select( x => FoodCatalog.Supply( x ).Title ) )}: order a crate (Supplies, above)." : null;
	}

	/// <summary>The supplies this dish needs that no crate within <see cref="SupplyReach"/> has.</summary>
	public List<SupplyKind> MissingSupplies( DishRecipe recipe )
	{
		var counts = SupplyCrate.CountInReach( WorldPosition, SupplyReach );
		return recipe.Supplies.Where( x => counts[x] <= 0 ).Distinct().ToList();
	}

	/// <summary>"Meat", "Meat and Bread", "Meat, Bread and Produce".</summary>
	public static string JoinAnd( IEnumerable<string> words )
	{
		var list = words.ToList();
		return list.Count <= 1 ? string.Join( "", list ) : $"{string.Join( ", ", list.Take( list.Count - 1 ) )} and {list[^1]}";
	}

	/// <summary>The nearest map restaurant's station (never a player's cooking station), for its stove and registers.</summary>
	public static CookStation FindRestaurant( Vector3 position, float reach ) => FindNear( position, reach, restaurantsOnly: true );

	public static CookStation FindNear( Vector3 position, float reach, bool restaurantsOnly = false )
	{
		if ( Game.ActiveScene is null ) return null;

		CookStation best = null;
		var bestDistance = reach;
		foreach ( var station in Game.ActiveScene.GetAll<CookStation>() )
		{
			if ( !station.IsValid() || (restaurantsOnly && station.IsCart) ) continue;

			var distance = station.WorldPosition.Distance( position );
			if ( distance > bestDistance ) continue;

			best = station;
			bestDistance = distance;
		}

		return best;
	}

	// ---- host: requests ----

	bool TryGetCaller( out PlayerData data, out Player player )
	{
		data = PlayerData.For( Rpc.Caller );
		player = data?.Player;
		return data.IsValid() && player.IsValid() && player.Health > 0 && !player.IsDowned;
	}

	void Tell( Connection to, string text, bool good = false )
	{
		if ( to is null || string.IsNullOrEmpty( text ) ) return;
		Notices.SendNotice( to, good ? "restaurant" : "block", good ? Color.Green : Color.Orange, text, 3 );
	}

	/// <summary>Why this player can't cook here, or null.</summary>
	string WhyCantWork( PlayerData data, Player player )
	{
		if ( !FoodCatalog.IsCook( data ) ) return "Only cooks can cook. Take the Cook job (/cook).";
		if ( player.WorldPosition.Distance( WorldPosition ) > CookReach ) return "Stand at the stove to cook.";
		if ( IsCart && player.Network.Owner != Owner ) return "Only the cart's owner cooks on it.";
		return null;
	}

	/// <summary>The cook opened the panel: on shift (orders start coming).</summary>
	[Rpc.Host]
	public void RequestClockIn()
	{
		if ( !TryGetCaller( out var data, out var player ) || WhyCantWork( data, player ) is not null ) return;

		if ( !HasShiftCook() )
			_nextOrderAt = Time.Now + 15f;

		_lastUse[data.SteamId] = Time.Now;
		OnShift = true;
	}

	/// <summary>
	/// The cook orders a supply crate from the stove panel: delivered beside this stove, cash then bank, the
	/// supermarket's price (2026-12-10: "I don't really see a way to get the produce").
	/// </summary>
	[Rpc.Host]
	public void RequestOrderSupply( string kind )
	{
		if ( !TryGetCaller( out var data, out var player ) ) return;

		var reason = WhyCantWork( data, player );
		if ( reason is not null )
		{
			Tell( Rpc.Caller, reason );
			return;
		}

		FoodSystem.TryBuyCookGear( data, kind, this );
		_lastUse[data.SteamId] = Time.Now;
	}

	/// <summary>
	/// A dish goes on the caller's ticket (the kitchen sends one call per dish, a city order's together). The ticket
	/// is refused whole if any dish is: the panel goes back to the menu and cancels the rest.
	/// </summary>
	[Rpc.Host]
	public void RequestStartCook( string dish )
	{
		if ( !TryGetCaller( out var data, out var player ) ) return;

		_sessions.TryGetValue( Rpc.Caller.Id, out var ticket );
		var pending = ticket?.Count ?? 0;

		var reason = WhyCantWork( data, player ) ?? WhyCantCook( FoodCatalog.Recipe( dish ) );
		if ( reason is null && pending >= MaxTicketDishes )
			reason = $"A ticket holds {MaxTicketDishes} dishes at most.";
		if ( reason is null && WarmerCount() + pending >= WarmerSize )
			reason = "The warmer is full.";
		if ( reason is null && !IsCart && pending == 0 && _sessions.Count( x => x.Key != Rpc.Caller.Id ) >= MaxCooksAtRestaurant )
			reason = "Two cooks are at this stove already.";

		if ( reason is not null )
		{
			Tell( Rpc.Caller, reason );
			CookRefused();
			return;
		}

		if ( ticket is null )
			_sessions[Rpc.Caller.Id] = ticket = new List<Session>();

		ticket.Add( new Session( FoodCatalog.Recipe( dish ).Dish, Time.Now ) );
		_lastUse[data.SteamId] = Time.Now;
		Cooking = _sessions.Count;
	}

	/// <summary>Host: the caller's cook panel goes back to the menu.</summary>
	void CookRefused()
	{
		using ( Rpc.FilterInclude( Rpc.Caller ) )
			CookRefusedBroadcast();
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void CookRefusedBroadcast() => CookPanel.Current?.OnCookRefused( this );

	[Rpc.Host]
	public void RequestCancelCook()
	{
		if ( Rpc.Caller is null ) return;
		_sessions.Remove( Rpc.Caller.Id );
		Cooking = _sessions.Count;
	}

	/// <summary>
	/// One dish of the ticket is done. The cook's machine scored its stations; the host checks the time taken is
	/// plausible (a hacked client can only make perfect food it paid the supplies for) and uses the supplies.
	/// </summary>
	[Rpc.Host]
	public void RequestFinishCook( string dish, int perfects, int misses )
	{
		if ( Rpc.Caller is null || !_sessions.TryGetValue( Rpc.Caller.Id, out var ticket ) ) return;

		var session = ticket.FirstOrDefault( x => string.Equals( x.Dish, dish, StringComparison.OrdinalIgnoreCase ) );
		if ( session is null ) return;

		ticket.Remove( session );
		if ( ticket.Count == 0 ) _sessions.Remove( Rpc.Caller.Id );
		Cooking = _sessions.Count;

		if ( !TryGetCaller( out var data, out var player ) ) return;

		var recipe = FoodCatalog.Recipe( session.Dish );
		if ( recipe is null ) return;

		var reason = WhyCantWork( data, player ) ?? WhyCantCook( recipe );
		if ( reason is not null )
		{
			Tell( Rpc.Caller, reason );
			return;
		}

		if ( Time.Now - session.StartedAt < MinimumSeconds( recipe ) )
		{
			Tell( Rpc.Caller, "Too quick: that dish didn't cook." );
			return;
		}

		if ( !UseSupplies( recipe ) )
		{
			Tell( Rpc.Caller, "The supplies ran out." );
			return;
		}

		var quality = QualityFor( recipe, perfects, misses );
		var id = FoodCatalog.IdFor( recipe.Dish, quality );
		_warmer.Add( new WarmerDish( id, data.SteamId ) );
		_lastUse[data.SteamId] = Time.Now;
		SyncWarmer();

		Tell( Rpc.Caller, $"{FoodCatalog.Get( id )?.Title} is in the warmer.", quality != FoodQuality.Burnt );
	}

	/// <summary>Every grade Perfect: a Perfect dish; two Misses or more: Burnt; else Good. The kitchen shows the same.</summary>
	public static FoodQuality QualityFor( DishRecipe recipe, int perfects, int misses )
		=> misses >= 2 ? FoodQuality.Burnt : misses == 0 && perfects >= recipe.Grades ? FoodQuality.Perfect : FoodQuality.Good;

	/// <summary>
	/// The least time a dish can take, loosely: the grill and the fryer run side by side, so the longest of them, plus
	/// a third of a second per topping (half a second per condiment at the counter) and a second for a drink, and only 60% of that.
	/// </summary>
	static float MinimumSeconds( DishRecipe recipe )
	{
		var heat = recipe.Steps.Where( x => x.Kind is CookStepKind.Grill or CookStepKind.Fryer ).Select( x => x.Seconds * Math.Max( 1, x.Count ) ).DefaultIfEmpty( 0f ).Max();
		var hands = recipe.Steps.Sum( x => x.Kind == CookStepKind.Board ? x.Count * 0.3f : x.Kind == CookStepKind.Counter ? x.Count * 0.5f : x.Kind == CookStepKind.Drink ? 1.5f : 0f );
		return (heat + hands) * 0.6f;
	}

	bool UseSupplies( DishRecipe recipe )
	{
		var crates = SupplyCrate.InReach( WorldPosition, SupplyReach );
		var picks = new List<SupplyCrate>();
		foreach ( var kind in recipe.Supplies )
		{
			var crate = crates.Where( x => x.Kind == kind && x.Portions - picks.Count( p => p == x ) > 0 ).OrderBy( x => x.Portions ).FirstOrDefault();
			if ( crate is null ) return false;
			picks.Add( crate );
		}

		foreach ( var crate in picks )
			crate.TryUse( 1 );

		return true;
	}

	/// <summary>The cook takes a dish he made into his pockets.</summary>
	[Rpc.Host]
	public void RequestTakeDish( string id )
	{
		if ( !TryGetCaller( out var data, out var player ) ) return;

		var reason = WhyCantWork( data, player );
		var dish = _warmer.FirstOrDefault( x => x.Cook == data.SteamId && string.Equals( x.Id, id, StringComparison.OrdinalIgnoreCase ) );
		if ( reason is null && dish is null ) reason = "You didn't make one of those.";
		if ( reason is null && !data.CanFitInPockets( dish.Id, 1 ) ) reason = "Your pockets are full.";

		if ( reason is not null )
		{
			Tell( Rpc.Caller, reason );
			return;
		}

		_warmer.Remove( dish );
		data.AddToPockets( dish.Id, 1 );
		SyncWarmer();
	}

	/// <summary>A customer buys a dish from the warmer, at the cart or at a register of the restaurant.</summary>
	[Rpc.Host]
	public void RequestBuyDish( string id )
	{
		if ( !TryGetCaller( out var data, out var player ) ) return;

		var food = FoodCatalog.Get( id );
		var dish = _warmer.LastOrDefault( x => string.Equals( x.Id, id, StringComparison.OrdinalIgnoreCase ) );

		string reason = null;
		if ( !IsCart && !OnShift ) reason = "Closed: no cook is on shift.";
		else if ( food is null || dish is null ) reason = "That's sold out.";
		else if ( !IsAtCounter( player ) ) reason = "Walk up to the counter to buy.";
		else if ( !data.CanAfford( food.Price ) ) reason = "You don't have enough cash.";
		else if ( !data.CanFitInPockets( id, 1 ) ) reason = "Your pockets are full.";

		if ( reason is not null )
		{
			Tell( Rpc.Caller, reason );
			return;
		}

		if ( !data.TryTakeMoney( food.Price ) ) return;

		_warmer.Remove( dish );
		data.AddToPockets( id, 1 );
		Pay( dish.Cook, food.Price, $"{data.DisplayName} bought a {food.Title}" );
		SyncWarmer();

		// a sale keeps the cook who made it on shift while he's about (he may be serving at the register, not cooking)
		if ( _lastUse.ContainsKey( dish.Cook ) && PlayerData.All.FirstOrDefault( x => x.IsValid() && x.SteamId == dish.Cook )?.Player is { } cook
			&& cook.IsValid() && cook.WorldPosition.Distance( WorldPosition ) <= ShiftReach )
			_lastUse[dish.Cook] = Time.Now;

		Tell( Rpc.Caller, $"{food.Title} bought for {MoneyFormatter.Format( food.Price )}.", true );
	}

	/// <summary>Whether a customer stands at this station's counter: the cart itself, or a register (or the cashier) of the restaurant.</summary>
	bool IsAtCounter( Player player )
	{
		if ( player.WorldPosition.Distance( WorldPosition ) <= CounterReach ) return true;
		if ( IsCart ) return false;

		return FoodSystem.Current?.IsNearSeller( player.WorldPosition, "taco" ) == true
			&& player.WorldPosition.Distance( WorldPosition ) <= RestaurantReach;
	}

	/// <summary>A cook takes his share of the till.</summary>
	[Rpc.Host]
	public void RequestEmptyTill()
	{
		if ( !TryGetCaller( out var data, out var player ) ) return;

		if ( !FoodCatalog.IsCook( data ) || player.WorldPosition.Distance( WorldPosition ) > RestaurantReach )
		{
			Tell( Rpc.Caller, "Cooks empty the till from the kitchen or a register." );
			return;
		}

		if ( !_till.Remove( data.SteamId, out var amount ) || amount <= 0 )
		{
			Tell( Rpc.Caller, "Your share of the till is empty." );
			return;
		}

		data.GiveMoney( amount );
		SyncTill();
		Tell( Rpc.Caller, $"Took {MoneyFormatter.Format( amount )} from the till.", true );
	}

	/// <summary>A cook serves a city order from the warmer; the city pays for each dish to the cook who made it.</summary>
	[Rpc.Host]
	public void RequestServeOrder( int number )
	{
		if ( !TryGetCaller( out var data, out var player ) ) return;

		var reason = WhyCantWork( data, player );
		var order = _orders.FirstOrDefault( x => x.Number == number );
		if ( reason is null && order is null ) reason = "That order is gone.";

		var picks = new List<WarmerDish>();
		if ( reason is null )
		{
			foreach ( var dish in order.Dishes )
			{
				// best first; burnt food is refused
				var pick = _warmer
					.Where( x => !picks.Contains( x ) && string.Equals( FoodCatalog.Get( x.Id )?.Dish, dish, StringComparison.OrdinalIgnoreCase ) && FoodCatalog.Get( x.Id )?.Quality != FoodQuality.Burnt )
					.OrderBy( x => FoodCatalog.Get( x.Id )?.Quality == FoodQuality.Perfect ? 0 : 1 )
					.FirstOrDefault();

				if ( pick is null )
				{
					reason = $"The order needs a {FoodCatalog.Recipe( dish )?.Title} from the warmer (not burnt).";
					break;
				}

				picks.Add( pick );
			}
		}

		if ( reason is not null )
		{
			Tell( Rpc.Caller, reason );
			return;
		}

		var total = 0;
		foreach ( var pick in picks )
		{
			_warmer.Remove( pick );
			var food = FoodCatalog.Get( pick.Id );
			var pay = (int)MathF.Round( (FoodCatalog.Recipe( food?.Dish )?.OrderPay ?? 0) * (food?.Quality == FoodQuality.Perfect ? 1.2f : 1f) );
			total += pay;
			Pay( pick.Cook, pay, null );
		}

		_orders.Remove( order );
		_lastUse[data.SteamId] = Time.Now;
		SyncWarmer();
		SyncOrders();

		Tell( Rpc.Caller, IsCart ? $"Order #{number} served: +{MoneyFormatter.Format( total )}." : $"Order #{number} served: +{MoneyFormatter.Format( total )} into the till.", true );
	}

	/// <summary>Host: money for a dish goes to the cook who made it: the till at the restaurant, the wallet at a cart.</summary>
	void Pay( long cook, int amount, string note )
	{
		if ( amount <= 0 ) return;

		var cookData = PlayerData.All.FirstOrDefault( x => x.IsValid() && x.SteamId == cook );

		if ( IsCart )
		{
			if ( !cookData.IsValid() ) return;
			cookData.GiveMoney( amount );
			if ( note is not null && cookData.Network.Owner is { } owner )
				Notices.SendNotice( owner, "payments", Color.Green, $"{note}: +{MoneyFormatter.Format( amount )}", 3 );
			return;
		}

		_till[cook] = (_till.TryGetValue( cook, out var had ) ? had : 0) + amount;
		SyncTill();

		if ( note is not null && cookData?.Network.Owner is { } to )
			Notices.SendNotice( to, "payments", Color.Green, $"{note}: +{MoneyFormatter.Format( amount )} in the till", 3 );
	}

	/// <summary>Host, for the register robbery (Crime/CrimeSystem.cs): empties the whole till and returns what was in it.</summary>
	public int RobTill()
	{
		if ( !Networking.IsHost ) return 0;

		var total = _till.Values.Sum();
		_till.Clear();
		SyncTill();
		return total;
	}

	// ---- host: orders ----

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost || _sinceTick < 1f ) return;
		_sinceTick = 0;

		// a cook who walked off or disconnected mid-dish
		foreach ( var id in _sessions.Keys.ToList() )
		{
			var player = PlayerData.For( Connection.Find( id ) )?.Player;
			if ( !player.IsValid() || player.WorldPosition.Distance( WorldPosition ) > CookReach * 2f )
				_sessions.Remove( id );
		}

		Cooking = _sessions.Count;

		var onShift = HasShiftCook();
		if ( OnShift != onShift ) OnShift = onShift;

		var changed = _orders.RemoveAll( x => x.ExpiresAt <= Time.Now ) > 0;

		if ( onShift && _orders.Count < MaxOrders && Time.Now >= _nextOrderAt )
		{
			PostOrder();
			changed = true;
		}

		if ( changed ) SyncOrders();
	}

	bool HasShiftCook()
	{
		foreach ( var (steamId, at) in _lastUse )
		{
			if ( Time.Now - at > ShiftSeconds ) continue;

			var data = PlayerData.All.FirstOrDefault( x => x.IsValid() && x.SteamId == steamId );
			var player = data?.Player;
			if ( FoodCatalog.IsCook( data ) && player.IsValid() && player.WorldPosition.Distance( WorldPosition ) <= ShiftReach )
				return true;
		}

		return false;
	}

	/// <summary>Host: posts a new order of one to three dishes now (also /foodtest order).</summary>
	public void PostOrder()
	{
		if ( !Networking.IsHost ) return;

		var count = Game.Random.Int( 1, 3 );
		var order = new Order { Number = ++_orderNumber, ExpiresAt = Time.Now + OrderSeconds };
		for ( var i = 0; i < count; i++ )
			order.Dishes.Add( FoodCatalog.Recipes[Game.Random.Int( 0, FoodCatalog.Recipes.Length - 1 )].Dish );

		_orders.Add( order );
		_nextOrderAt = Time.Now + (IsCart ? Game.Random.Float( 120f, 180f ) : Game.Random.Float( 60f, 90f ));
		SyncOrders();

		// tell the cooks on shift; the first order a cook sees says what it is (2026-12-10: "I just randomly got
		// an order? How does that work?")
		var dishes = string.Join( ", ", order.Dishes.Select( x => FoodCatalog.Recipe( x )?.Title ) );
		foreach ( var (steamId, at) in _lastUse )
		{
			if ( Time.Now - at > ShiftSeconds ) continue;
			var to = PlayerData.All.FirstOrDefault( x => x.IsValid() && x.SteamId == steamId )?.Network.Owner;
			if ( to is null ) continue;

			if ( _ordersExplained.Add( steamId ) )
				Notices.SendNotice( to, "receipt_long", Color.Cyan, $"City order #{order.Number}: {dishes}. {OrderExplainer}", 8 );
			else
				Notices.SendNotice( to, "receipt_long", Color.Cyan, $"New order #{order.Number}: {dishes}", 4 );
		}
	}

	/// <summary>One line on what a city order is and who pays (the first order notice and the cook panel).</summary>
	public const string OrderExplainer = "The city phones in orders while you're on shift: serve them from the warmer and the city pays you per dish.";

	/// <summary>Host, for tests: puts a dish in the warmer as if this cook made it.</summary>
	public void AddToWarmer( string id, long cook )
	{
		if ( !Networking.IsHost || FoodCatalog.Get( id ) is null || _warmer.Count >= WarmerSize ) return;
		_warmer.Add( new WarmerDish( id, cook ) );
		SyncWarmer();
	}

	void SyncWarmer() => WarmerText = string.Join( ";", _warmer.Select( x => $"{x.Id},{x.Cook}" ) );

	void SyncTill()
	{
		TillText = string.Join( ";", _till.Where( x => x.Value > 0 ).Select( x => $"{x.Key}={x.Value}" ) );
		TillTotal = _till.Values.Sum();
	}

	void SyncOrders() => OrdersText = string.Join( ";", _orders.Select( x =>
		$"{x.Number}|{x.ExpiresAt.ToString( System.Globalization.CultureInfo.InvariantCulture )}|{string.Join( "+", x.Dishes )}" ) );

	// ---- spawning ----

	/// <summary>Host: the restaurant's invisible station on a map stove.</summary>
	public static CookStation SpawnRestaurant( Scene scene, Vector3 position, Rotation rotation )
	{
		if ( !Networking.IsHost ) return null;

		var go = scene.CreateObject( false );
		go.Name = "Cook station (restaurant)";
		go.WorldPosition = position;
		go.WorldRotation = rotation;

		var station = go.Components.Create<CookStation>();
		station.IsCart = false;

		go.Enabled = true;
		go.NetworkSpawn();
		return station;
	}

	/// <summary>Host: a cook's food cart in front of him.</summary>
	public static bool TrySpawnCart( Player owner )
	{
		if ( !Networking.IsHost || !owner.IsValid() ) return false;

		var go = SpawnProp( owner, CartModel, Color.White, "Food cart" );
		if ( go is null ) return false;

		var station = go.Components.Create<CookStation>();
		station.IsCart = true;
		station.Health = CartMaxHealth;

		go.Enabled = true;
		go.NetworkSpawn();
		return true;
	}

	public static int CountCarts( Connection owner )
	{
		if ( owner is null || Game.ActiveScene is null ) return 0;
		return Game.ActiveScene.GetAll<CookStation>().Count( x => x.IsValid() && x.IsCart && x.Owner == owner );
	}

	/// <summary>
	/// Host: a physics prop of a model on whatever the player looks at (as <see cref="MoneyPrinter.TrySpawn"/>),
	/// owned by them and disabled; the caller adds its component, enables it and spawns it on the network.
	/// </summary>
	internal static GameObject SpawnProp( Player owner, string modelPath, Color tint, string name, Vector3? at = null )
	{
		var model = Model.Load( modelPath );
		if ( model is null || model.IsError ) return null;

		var up = Vector3.Up;
		Vector3 point;
		Vector3 forward;

		if ( at is { } given )
		{
			// a delivery: on the floor at a given point, facing the buyer
			point = given;
			forward = (given - owner.WorldPosition).WithZ( 0 ).Normal;
			if ( forward.Length.AlmostEqual( 0f ) ) forward = owner.WorldRotation.Forward;
		}
		else
		{
			var eyes = owner.EyeTransform;
			var trace = Game.SceneTrace.Ray( eyes.Position, eyes.Position + eyes.Forward * 150f )
				.IgnoreGameObjectHierarchy( owner.GameObject )
				.WithoutTags( "player" )
				.Run();

			forward = eyes.Forward.WithZ( 0 ).Normal;
			if ( forward.Length.AlmostEqual( 0f ) ) forward = owner.WorldRotation.Forward;

			// back off a little from a wall
			point = trace.Hit ? trace.EndPosition - forward * 16f : trace.EndPosition;
		}

		// then sit on the floor below
		var down = Game.SceneTrace.Ray( point + up * 32f, point - up * 256f )
			.IgnoreGameObjectHierarchy( owner.GameObject )
			.WithoutTags( "player" )
			.Run();
		if ( down.Hit ) point = down.EndPosition;

		point += up * (MathF.Max( 0f, -model.Bounds.Mins.z ) + 1f);

		var go = Game.ActiveScene.CreateObject( false );
		go.Name = name;
		go.WorldPosition = point;
		go.WorldRotation = Rotation.LookAt( -forward, up );
		go.Tags.Add( "removable" );

		var renderer = go.Components.Create<ModelRenderer>();
		renderer.Model = model;
		renderer.Tint = tint;

		var collider = go.Components.Create<ModelCollider>();
		collider.Model = model;

		go.Components.Create<Rigidbody>();
		Ownable.Set( go, owner.Network.Owner );
		return go;
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	public static void PlayBreakEffects( Vector3 position )
	{
		if ( Application.IsDedicatedServer ) return;
		Sound.Play( "sounds/ui/ui.undo.sound", position );
	}
}
