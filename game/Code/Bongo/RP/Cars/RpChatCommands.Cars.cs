/// <summary>
/// bongo.game: the car commands, until the phone has a Cars app (docs/cars-dealer-and-ownership.md, section 13):
/// /cars, /car, /storecar, /claim, /lockcar, /unlockcar, and the admin test command /cartest. Buying, taking out at
/// the lot, repairs and selling are at the dealer's counter.
/// </summary>
public static partial class RpChatCommands
{
	/// <summary>Kept apart from the main list so other branches adding commands merge cleanly.</summary>
	static readonly Command[] CarCommands =
	[
		new( "cars", "/cars", "List your cars and where they are.", ListCars, "mycars" ),
		new( "car", "/car [number]", "Call your car in: it's parked near you shortly.", CallCar, "callcar" ),
		new( "storecar", "/storecar", "Send your car that's out back to storage.", StoreCar ),
		new( "claim", "/claim [number]", "Claim a destroyed car on the insurance.", ClaimCar ),
		new( "lockcar", "/lockcar", "Lock your car (the one you look at, or the nearest).", LockCar ),
		new( "unlockcar", "/unlockcar", "Unlock your car (the one you look at, or the nearest).", UnlockCar ),
		new( "cartest", "/cartest <give [car]|fuel <percent>|wreck|clear|info>", "Admin: test owned cars and fuel on yourself.", CarTest ),
	];

	static bool TryPickCar( Context context, Func<OwnedCarRecord, bool> fits, string none, out OwnedCarRecord record )
	{
		record = null;
		var cars = context.Data.CarRecords;

		if ( cars.Count == 0 )
		{
			context.Reply( "You don't own a car. The dealership sells them." );
			return false;
		}

		if ( context.Arguments.Length > 0 )
		{
			if ( !int.TryParse( context.Arguments[0], out var number ) || number < 1 || number > cars.Count )
			{
				context.Reply( $"Pick a car from 1 to {cars.Count} (see /cars)." );
				return false;
			}

			record = cars[number - 1];
			return true;
		}

		record = cars.FirstOrDefault( fits );
		if ( record is null && none is not null ) context.Reply( none );
		return record is not null;
	}

	static void ListCars( Context context )
	{
		var cars = context.Data.CarRecords;
		if ( cars.Count == 0 )
		{
			context.Reply( "You don't own a car. The dealership sells them." );
			return;
		}

		var snapshot = PersonalVehicleSystem.BuildSnapshot( context.Data );
		for ( var i = 0; i < snapshot.Cars.Count; i++ )
		{
			var car = snapshot.Cars[i];
			var extra = car.ClaimCost > 0 ? $", claim {MoneyFormatter.Format( car.ClaimCost )}" : "";
			context.Reply( $"{i + 1}. {car.Title} ({car.Plate}): {car.StateText}, health {MathF.Round( car.Health * 100 )}%, fuel {MathF.Round( car.Fuel * 100 )}%{extra}" );
		}
	}

	static void CallCar( Context context )
	{
		// no number: the car that's out, else the first one in storage
		if ( !TryPickCar( context, x => x.State == OwnedCarState.Out, null, out var record ) )
		{
			if ( context.Arguments.Length > 0 || context.Data.CarRecords.Count == 0 ) return;
			record = context.Data.CarRecords.FirstOrDefault( x => x.State == OwnedCarState.Stored )
				?? context.Data.CarRecords.FirstOrDefault();
		}

		PersonalVehicleSystem.Current?.CallIn( context.Data, record );
	}

	static void StoreCar( Context context )
	{
		if ( !TryPickCar( context, x => x.State == OwnedCarState.Out, "None of your cars is out.", out var record ) ) return;
		PersonalVehicleSystem.Current?.Store( context.Data, record );
	}

	static void ClaimCar( Context context )
	{
		if ( !TryPickCar( context, x => x.State == OwnedCarState.Destroyed && x.ClaimReadyAtUtc is null, "None of your cars needs a claim.", out var record ) ) return;
		PersonalVehicleSystem.Current?.Claim( context.Data, record );
	}

	static void LockCar( Context context ) => SetCarLock( context, true );
	static void UnlockCar( Context context ) => SetCarLock( context, false );

	static void SetCarLock( Context context, bool locked )
	{
		var player = context.Player;
		if ( !player.IsValid() ) { context.Reply( "You need to be alive for that." ); return; }

		// the car you look at, else the nearest within reach that you may lock
		var aim = player.Controller.IsValid() ? player.Controller.EyeTransform : new Transform( player.WorldPosition + Vector3.Up * 64f, player.WorldRotation );
		var trace = player.Scene.Trace.Ray( aim.Position, aim.Position + aim.Rotation.Forward * 300f )
			.IgnoreGameObjectHierarchy( player.GameObject )
			.Run();

		var car = trace.Hit && trace.GameObject.IsValid() ? trace.GameObject.Root.GetComponent<RpVehicle>() : null;
		car ??= player.Scene.GetAllComponents<RpVehicle>()
			.Where( x => x.IsValid() && x.HasAccess( context.Sender ) && x.WorldPosition.Distance( player.WorldPosition ) < 500f )
			.OrderBy( x => x.WorldPosition.Distance( player.WorldPosition ) )
			.FirstOrDefault();

		if ( !car.IsValid() ) { context.Reply( "No car of yours nearby." ); return; }

		if ( !car.HasAccess( context.Sender ) && !Staff.IsStaff( context.Sender ) )
		{
			context.Reply( $"That {car.Title} belongs to {car.OwnerName ?? "someone else"}." );
			return;
		}

		car.SetLocked( locked, context.Sender );
	}

	static void CarTest( Context context )
	{
		if ( !Permissions.Has( context.Sender, Permissions.Admin ) )
		{
			context.Reply( "Only admins can use /cartest." );
			return;
		}

		var system = PersonalVehicleSystem.Current;
		var args = context.Arguments;
		var sub = args.Length > 0 ? args[0].ToLowerInvariant() : "";
		var data = context.Data;
		var outCar = data.CarRecords.FirstOrDefault( x => x.State == OwnedCarState.Out );
		var liveCar = outCar is null ? null : context.Player?.Scene.GetAllComponents<RpVehicle>().FirstOrDefault( x => x.RecordId == outCar.Id );

		switch ( sub )
		{
			case "give":
				var entry = CarCatalog.Get( args.Length > 1 ? args[1] : CarCatalog.Cars[0].Id );
				if ( entry is null ) { context.Reply( $"No car '{args[1]}'. Cars: {string.Join( ", ", CarCatalog.Cars.Select( x => x.Id ) )}." ); return; }
				if ( data.CarRecords.Count >= PersonalVehicleSystem.MaxOwned ) { context.Reply( "You own the most cars allowed." ); return; }

				data.AddCarRecord( new OwnedCarRecord
				{
					Id = Guid.NewGuid().ToString( "N" ),
					CarId = entry.Id,
					Plate = "TEST" + Game.Random.Int( 10, 99 ),
					State = OwnedCarState.Stored,
					PurchasedUtc = DateTime.UtcNow,
					PricePaid = 0,
				} );
				data.CarsChanged();
				context.Reply( $"Gave you a {entry.Title} in storage (free, sells back for nothing). /car to call it in." );
				return;

			case "fuel" when args.Length > 1 && float.TryParse( args[1], out var percent ):
				var tank = context.Player?.GetComponentInParent<FourWheelVehicle>()?.GetComponent<VehicleFuel>() ?? liveCar?.GetComponent<VehicleFuel>();
				if ( !tank.IsValid() ) { context.Reply( "Sit in a car, or have one of yours out." ); return; }
				tank.SetFuel( tank.Capacity * Math.Clamp( percent, 0f, 100f ) / 100f );
				context.Reply( $"Fuel set to {tank.Fuel:0.#} of {tank.Capacity:0} units." );
				return;

			case "wreck":
				var health = liveCar?.GetComponent<CarHealth>();
				if ( !health.IsValid() ) { context.Reply( "Have one of your cars out first." ); return; }
				health.TakeDamage( health.MaxHealth * 2f, null );
				context.Reply( "Your car will blow in a few seconds. Stand clear." );
				return;

			case "clear":
				foreach ( var record in data.CarRecords.ToList() )
				{
					if ( record.State == OwnedCarState.Out ) system?.Store( data, record, quietly: true );
					data.RemoveCarRecord( record );
				}

				data.CarsChanged();
				context.Reply( "All your cars are gone." );
				return;

			case "info":
				context.Reply( $"Dealers: {CarDealers.Current?.Dealers.Count ?? 0}. Parking bays: {ParkingSpots.Current?.Spots.Count ?? 0}. Pumps: {FuelPumps.Current?.Pumps.Count ?? 0}. Your cars: {data.CarRecords.Count}." );
				return;

			default:
				context.Reply( "Usage: /cartest <give [car]|fuel <percent>|wreck|clear|info>" );
				return;
		}
	}
}
