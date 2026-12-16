/// <summary>
/// bongo.game: one seat in a car (docs/cars-dealer-and-ownership.md, "Built: locks and passengers"). The engine's chair
/// does the sitting (SitMoveMode: pose, collider off, holstering, the seated camera, use to get out at the exit point
/// the occupant faces); this only knows which seat it is and refuses a wrecked car.
///
/// Every seat sits on its own object under the car, never on the car's root: <see cref="BaseChair.GetOccupant"/> is
/// the first PlayerController anywhere under the chair's object (read from the engine's IL, 2026-12-10), so a chair
/// on the root (where Facepunch's Saba and buggy keep theirs) would count a passenger as its occupant.
/// <see cref="CarSeats.Prepare"/> moves the driver's chair off the root and adds the passenger seats at runtime; no
/// prefab is edited.
/// </summary>
[Title( "Car Seat" ), Category( "Vehicles" ), Icon( "event_seat" )]
public sealed class CarSeat : BaseChair
{
	/// <summary>0 is the driver's seat (the car's <see cref="FourWheelVehicle.Seat"/>), then front passenger, then the back.</summary>
	[Property, Sync( SyncFlags.FromHost )] public int SeatIndex { get; set; }

	/// <summary>Name prefix of the seat objects <see cref="CarSeats.Prepare"/> makes; the number is the seat index.</summary>
	public const string ObjectPrefix = "bongo_seat_";

	public bool IsDriverSeat => SeatIndex == 0;

	public CarSeats Car => GetComponentInParent<CarSeats>( true );

	/// <summary>Where the occupant sits, in the car's space.</summary>
	public Vector3 LocalSitPosition
	{
		get
		{
			var root = GameObject.Root;
			var point = (SeatPosition ?? GameObject).WorldPosition;
			return root.WorldTransform.PointToLocal( point );
		}
	}

	/// <summary>"Driver's seat", "Front passenger seat" or "Back seat", from where it sits next to the driver's.</summary>
	public string Label
	{
		get
		{
			if ( IsDriverSeat ) return "Driver's seat";

			var driver = Car?.DriverSeat;
			if ( !driver.IsValid() ) return "Passenger seat";

			return MathF.Abs( LocalSitPosition.x - driver.LocalSitPosition.x ) < 16f ? "Front passenger seat" : "Back seat";
		}
	}

	protected override void OnStart()
	{
		base.OnStart();
		ResolveParts();
	}

	/// <summary>
	/// The seat's points come with the car's network snapshot; if a peer is ever missing them, its own children
	/// ("sit", "eye", the exits) are where <see cref="CarSeats.Prepare"/> put them.
	/// </summary>
	internal void ResolveParts()
	{
		if ( !SeatPosition.IsValid() )
			SeatPosition = GameObject.Children.FirstOrDefault( x => x.Name == "sit" );

		if ( !EyePosition.IsValid() )
			EyePosition = GameObject.Children.FirstOrDefault( x => x.Name == "eye" );

		if ( ExitPoints is null || ExitPoints.Length == 0 || ExitPoints.Any( x => !x.IsValid() ) )
		{
			var exits = GameObject.Children.FirstOrDefault( x => x.Name is "exits" or "exit" );
			if ( exits.IsValid() && exits.Children.Count > 0 )
				ExitPoints = exits.Children.ToArray();
		}
	}

	/// <summary>
	/// Nobody gets into a burnt-out car; on the host a locked car only takes people with access, and a job car's
	/// driver's seat only its jobs.
	/// </summary>
	public override bool CanEnter( PlayerController player )
	{
		if ( !base.CanEnter( player ) ) return false;

		var car = Car;
		if ( car.IsValid() && car.IsWrecked ) return false;

		if ( Networking.IsHost && car.IsValid() && !car.MayUse( player.Network.Owner ) )
			return false;

		// a job car's wheel is for its jobs only (MotorPoolSystem)
		if ( Networking.IsHost && IsDriverSeat && car.IsValid() && !car.MayDrive( player.Network.Owner ) )
			return false;

		return true;
	}

	/// <summary>The car itself shows what pressing use does (<see cref="CarSeats"/>); a seat has no prompt of its own.</summary>
	public override IPressable.Tooltip? GetTooltip( IPressable.Event e ) => null;
}
