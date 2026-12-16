using Bongo.RP.UI;

/// <summary>
/// bongo.game: a map prop that does something with food (docs/jobs-cook-and-shops.md, "Self-serve fixtures" and
/// "Stations"). <see cref="FoodSystem"/> adds one to each matching prop on every peer, like
/// <see cref="BankTerminal"/>, so it's never networked: pressing it opens a panel on the presser's own machine,
/// and anything that costs money goes through a host RPC that checks the player is standing at one.
///
/// - Vendor: a drinks cooler, vending machine or snack machine; buys one item from its short list.
/// - Stove: the taco place's kitchen stove; opens the cook panel for the restaurant's <see cref="CookStation"/>.
/// - Register: the taco place's registers, a point of sale with no clerk: buy from the cook's warmer while a cook is
///   on shift (Closed otherwise), and cooks empty the till. A criminal job taps to order and holds to rob the till
///   (<see cref="RobberyHold"/>, Crime/CrimeSystem.cs); an empty till can't be robbed.
/// </summary>
public sealed class FoodFixture : Component, Component.IPressable
{
	public enum Kinds { Vendor, Stove, Register }

	public Kinds Kind { get; set; }

	/// <summary>For a vendor: the <see cref="FoodCatalog.Shops"/> id it sells from.</summary>
	public string ShopId { get; set; }

	static Player GetPlayer( IPressable.Event e ) => e.Source.IsValid() ? e.Source.GameObject.Root.GetComponent<Player>() : null;

	// bongo crime: a criminal holds use on a register to rob the till, a tap still orders (Crime/CrimeSystem.cs)
	RobberyHold _robbery;
	RobberyHold Robbery => Kind != Kinds.Register ? null : _robbery ??= new RobberyHold( CrimeSystem.RegisterKey( WorldPosition ), hasTapAction: true );

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e ) => Kind switch
	{
		Kinds.Stove => new IPressable.Tooltip( "Cook", "outdoor_grill", FoodCatalog.IsCook( GetPlayer( e )?.PlayerData ) ? "Cook, serve orders, take your takings" : "Cooks only" ),
		Kinds.Register => RegisterTooltip( GetPlayer( e ) ),
		_ => FoodSystem.StoreClosedLeft( WorldPosition ) is var closed && closed > 0f
			? new IPressable.Tooltip( "Closed", "do_not_disturb_on", $"The store was robbed. Opens again in {JobManager.FormatCooldown( closed )}" )
			: new IPressable.Tooltip( FoodCatalog.Shop( ShopId )?.Title ?? "Buy", "local_drink", "Buy a drink or a snack" ),
	};

	CookStation Station => CookStation.FindRestaurant( WorldPosition, CookStation.RestaurantReach );

	/// <summary>
	/// The point of sale: open while a cook is on shift, Closed otherwise (2026-12-10). A criminal sees the
	/// robbery prompt, unless the till is empty: with no clerk, the till (the cooks' takings) is all there is to take.
	/// </summary>
	IPressable.Tooltip RegisterTooltip( Player player )
	{
		var station = Station;
		var open = station.IsValid() && station.OnShift;

		if ( RobberyHold.CanTryRob( player ) && station.IsValid() && station.TillTotal <= 0 && CrimeState.Current?.GetRobbery( Robbery.Key ) is null )
			return new IPressable.Tooltip( open ? "Order food" : "Closed", "money_off", "The till is empty: nothing to rob" );

		if ( Robbery.GetTooltip( player, open ? "Order food" : "Closed", open ? "Tap to order" : "Tap to look" ) is { } robbery )
			return robbery;

		if ( FoodCatalog.IsCook( player?.PlayerData ) )
			return new IPressable.Tooltip( "Register", "point_of_sale", open ? "Sell from the warmer, take your takings" : "Closed. Use the stove to go on shift; take your takings here" );

		return open
			? new IPressable.Tooltip( "Order food", "lunch_dining", "The taco place" )
			: new IPressable.Tooltip( "Closed", "do_not_disturb_on", "No cook is on shift" );
	}

	bool IPressable.CanPress( IPressable.Event e ) => GetPlayer( e ) is { } player && !player.IsDowned;

	bool IPressable.Pressing( IPressable.Event e ) => Robbery?.Pressing( GetPlayer( e ) ) ?? false;

	void IPressable.Release( IPressable.Event e )
	{
		var player = GetPlayer( e );
		if ( Robbery is { } robbery && robbery.Release( player ) && player.IsValid() && !player.IsProxy )
			OpenRegister();
	}

	void OpenRegister() => ShopPanel.Current?.Open( "taco", GameObject, Station );

	bool IPressable.Press( IPressable.Event e )
	{
		var player = GetPlayer( e );
		if ( !player.IsValid() || player.IsProxy )
			return true;

		// a criminal's press waits: a tap orders on release, a hold robs
		if ( Kind == Kinds.Register && Robbery.Press( player ) )
			return true;

		switch ( Kind )
		{
			case Kinds.Stove:
				if ( Station is { } station )
					CookPanel.Current?.Open( station );
				break;

			case Kinds.Register:
				OpenRegister();
				break;

			default:
				if ( FoodSystem.StoreClosedLeft( WorldPosition ) <= 0f ) // bongo crime: a robbed store's machines are shut too
					ShopPanel.Current?.Open( ShopId, GameObject, null );
				break;
		}

		return true;
	}
}
