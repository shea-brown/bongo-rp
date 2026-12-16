using Sandbox.Movement;
using Sandbox.UI;

/// <summary>
/// bongo.game: getting into a car, as driver or passenger (docs/cars-dealer-and-ownership.md, "Built: locks and
/// passengers"; 2026-12-10: "we need a way to lock cars. and a passenger system").
///
/// It sits on the car's root and is what pressing use on the car hits: it picks the free seat whose door is nearest
/// where you stand and look (the driver's when you're at the driver's door), and the host seats you the way the
/// engine's chair seats its user. A locked car (<see cref="RpVehicle"/>) takes only people with access, in any seat.
/// While seated, the number keys move you to another seat (1 is the driver's), and use gets you out as before.
///
/// <see cref="Prepare"/> builds the seats at runtime from the car's own chair: the driver's chair moves off the root
/// onto its own object (<see cref="CarSeat"/> explains why), and the passenger seats are added beside it, from the
/// table below for models we've measured and mirrored from the driver's otherwise. Passengers never drive:
/// <see cref="CarSeatsSystem"/> takes them out of Sandbox's ControlSystem, which would otherwise hand the car to
/// whoever sat down first. Their camera is Sandbox's seated orbit around the car, with free look.
/// </summary>
[Title( "Car Seats" ), Category( "Vehicles" ), Icon( "airline_seat_recline_normal" )]
public sealed class CarSeats : Component, Component.IPressable
{
	/// <summary>How far from the car someone may be for the host to seat them (the use trace itself is shorter).</summary>
	const float HostReach = 400f;

	/// <summary>How far out from the centre line a seat's door is, for picking the seat nearest the player.</summary>
	const float DoorOut = 60f;

	/// <summary>A passenger seat to add: where they sit and look from, and where they get out, in the car's space.</summary>
	readonly record struct SeatSpot( Vector3 Sit, Vector3 Eye, Vector3[] Exits );

	/// <summary>
	/// Passenger seats for models we've measured, by model path; any other car gets a front passenger mirrored from
	/// its driver (<see cref="LayoutFor"/>). Positions are where the seat's "sit" point goes, like the driver's in the
	/// prefab (the citizen's pelvis ends up about (-11.7, 0, 20.5) from it).
	///
	/// The Saba ('95, a two-seat coupe), read from saba95_rigged.fbx in Blender (2026-12-10): driver's sit at
	/// (18, 14.7, -0.4), eye (0, 14.7, 47.6); front cushions at x 0 to 16, z 19; the front seat backs end at x -12;
	/// the cabin floor behind them at z 11; the roof inside at z 49 over the front, falling to 45 at x -52. Front
	/// passenger: the driver's mirrored. No back seats: the model has none to sit on (2026-12-13, in the car:
	/// "it does not have back seats. It only has front passenger seats"), so the two rear spots measured on
	/// 2026-12-10 (x -22, y +-14) were dropped. Tune live (`sit` and `eye` under `bongo_seat_N`), then copy the
	/// numbers here. Front seats sunk 5 in (2026-12-13, tuned live with us): a police hat poked through the roof; the
	/// driver's sit and eye in saba95.prefab moved the same 5 in.
	/// </summary>
	static readonly Dictionary<string, SeatSpot[]> Layouts = new( StringComparer.OrdinalIgnoreCase )
	{
		["vehicles/saba95/saba95.vmdl"] =
		[
			new( new Vector3( 18f, -14.7f, -5.36f ), new Vector3( 0f, -14.7f, 42.64f ),
				[new Vector3( 5f, -72.7f, 3.64f ), new Vector3( 5f, 73.3f, 3.64f ), new Vector3( -113f, 0f, 3.64f )] ),
		],
	};

	FourWheelVehicle _vehicle;
	CarSeat _driver;
	RealTimeSince _sinceRefusal = 10f;

	public FourWheelVehicle Vehicle => _vehicle.IsValid() ? _vehicle : _vehicle = GetComponent<FourWheelVehicle>();

	/// <summary>The lock and owner, when the car has one (every car does once <see cref="CarSeatsSystem"/> has seen it).</summary>
	public RpVehicle Lock => GetComponent<RpVehicle>();

	public bool IsWrecked => GetComponent<CarHealth>() is { } health && health.IsValid() && health.IsWrecked;

	/// <summary>Every seat, driver's first.</summary>
	public IEnumerable<CarSeat> Seats => GetComponentsInChildren<CarSeat>( true ).OrderBy( x => x.SeatIndex );

	/// <summary>The driver's seat: the car's <see cref="FourWheelVehicle.Seat"/>.</summary>
	public CarSeat DriverSeat
	{
		get
		{
			if ( _driver.IsValid() && _driver.GetComponentInParent<CarSeats>( true ) == this ) return _driver;

			_driver = Vehicle?.Seat as CarSeat;
			if ( _driver.IsValid() && _driver.GetComponentInParent<CarSeats>( true ) == this ) return _driver;

			// a peer that hasn't got the car's new Seat reference: the seat numbered 0, not a passenger object
			var seats = Seats.ToList();
			_driver = seats.FirstOrDefault( x => x.SeatIndex == 0 && NameIndex( x ) is null or 0 ) ?? seats.FirstOrDefault( x => NameIndex( x ) is null );
			return _driver;
		}
	}

	static int? NameIndex( CarSeat seat ) =>
		seat.GameObject.Name.StartsWith( CarSeat.ObjectPrefix ) && int.TryParse( seat.GameObject.Name[CarSeat.ObjectPrefix.Length..], out var n ) ? n : null;

	public CarSeat SeatAt( int index ) => Seats.FirstOrDefault( x => x.SeatIndex == index );

	/// <summary>Host: may <paramref name="connection"/> get in? Yes when it's unlocked, else the owner, who they share with, and staff.</summary>
	public bool MayUse( Connection connection )
	{
		var lockState = Lock;
		if ( !lockState.IsValid() || !lockState.Locked ) return true;
		return lockState.CanUnlock( connection );
	}

	/// <summary>Host: may <paramref name="connection"/> take the driver's seat? Not a job car's, outside its jobs (<see cref="RpVehicle.MayDrive"/>).</summary>
	public bool MayDrive( Connection connection )
	{
		var lockState = Lock;
		return !lockState.IsValid() || lockState.MayDrive( connection );
	}

	protected override void OnUpdate()
	{
		// Every peer: the car drives from the driver's seat. The host set this in Prepare; a peer whose snapshot
		// didn't carry the reference, or still has the chair the car came with, puts it right here.
		var vehicle = Vehicle;
		var driver = DriverSeat;
		if ( !vehicle.IsValid() || !driver.IsValid() ) return;

		if ( vehicle.Seat != driver )
			vehicle.Seat = driver;

		if ( GameObject.Components.Get<BaseChair>( FindMode.Enabled | FindMode.Disabled | FindMode.InSelf ) is { } stale && stale is not CarSeat )
			stale.Destroy();
	}

	// ---- pressing use on the car ----

	static Player PresserOf( IPressable.Event e ) => e.Source.IsValid() ? e.Source.GetComponentInParent<Player>( true ) : null;

	static bool IsSeated( Player player ) => player.GetComponentInParent<ISitTarget>( false ) is not null;

	/// <summary>
	/// Seated players can't press the car: use while seated must fail so the engine's seat gets them out
	/// (SitMoveMode.FailPressing), even when the trace hits their own car.
	/// </summary>
	bool IPressable.CanPress( IPressable.Event e )
	{
		var player = PresserOf( e );
		if ( !player.IsValid() || player.Health <= 0 || player.IsDowned || IsSeated( player ) ) return false;

		return !IsWrecked && Seats.Any( x => x.Active );
	}

	bool IPressable.Press( IPressable.Event e )
	{
		var player = PresserOf( e );
		if ( !player.IsValid() ) return false;

		RequestEnter( PickSeat( player, e.Ray )?.SeatIndex ?? -1 );
		return true;
	}

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e )
	{
		var player = PresserOf( e );
		if ( !player.IsValid() || IsSeated( player ) || IsWrecked ) return null;

		var lockState = Lock;
		var locked = lockState.IsValid() && lockState.Locked;
		var jobCar = lockState.IsValid() && lockState.IsJobCar;

		// a job car is every member's to lock and drive (MotorPoolSystem); anyone else's car, the owner's
		var mine = lockState.IsValid() && (jobCar ? lockState.LocalMayDrive : lockState.IsOwnedBy( Connection.Local ));

		if ( locked && !mine && jobCar )
			return new IPressable.Tooltip( "Locked", "local_police", $"{lockState.Title}, {lockState.JobLabel} only" );

		// people they share with get in too; only the host knows who that is, so they see "Locked" and still can
		if ( locked && !mine )
			return new IPressable.Tooltip( "Locked", "lock", $"{lockState.OwnerName ?? "Someone"}'s {lockState.Title}" );

		var mayDrive = !lockState.IsValid() || lockState.LocalMayDrive;
		var seat = PickSeat( player, e.Ray, mayDrive );
		if ( seat is null )
			return mayDrive || !Seats.Any( x => x.Active && !x.IsOccupied )
				? new IPressable.Tooltip( "Full", "no_transfer", "Every seat is taken" )
				: new IPressable.Tooltip( "Job only", "local_police", $"Only {lockState.JobLabel} can drive this {lockState.Title}" );

		var description = seat.Label;
		if ( mine )
			description += locked ? $". Locked: {LockKey} unlocks" : $". {LockKey} locks";

		return new IPressable.Tooltip( "Enter", seat.IsDriverSeat ? "directions_car" : "airline_seat_recline_normal", description );
	}

	/// <summary>The lock key's label, "L" unless rebound.</summary>
	public static string LockKey => (Input.GetButtonOrigin( CarKeys.LockAction ) ?? "L").ToUpperInvariant();

	/// <summary>
	/// The free seat whose door is nearest the player, half where they stand and half where they look on the car.
	/// Null when every seat is taken.
	/// </summary>
	public CarSeat PickSeat( Player player, Ray? aim, bool mayDrive = true )
	{
		var tx = WorldTransform;
		var point = tx.PointToLocal( player.WorldPosition );

		if ( aim is { } ray )
		{
			var trace = Scene.Trace.Ray( ray, 250f ).IgnoreGameObjectHierarchy( player.GameObject ).Run();
			if ( trace.Hit && trace.GameObject.IsValid() && trace.GameObject.Root == GameObject.Root )
				point = (point + tx.PointToLocal( trace.HitPosition )) * 0.5f;
		}

		return Seats.Where( x => x.Active && !x.IsOccupied && (mayDrive || !x.IsDriverSeat) ).OrderBy( x => DoorDistance( x, point ) ).FirstOrDefault();
	}

	static float DoorDistance( CarSeat seat, Vector3 point )
	{
		var sit = seat.LocalSitPosition;
		var doorY = MathF.Abs( sit.y ) < 4f ? 0f : MathF.Sign( sit.y ) * DoorOut;
		return (new Vector2( sit.x, doorY ) - new Vector2( point.x, point.y )).Length;
	}

	// ---- host ----

	/// <summary>Someone pressed use on the car: seat them in <paramref name="seatIndex"/>, or the free seat nearest them.</summary>
	[Rpc.Host]
	public void RequestEnter( int seatIndex )
	{
		var caller = Rpc.Caller;
		var player = Player.FindForConnection( caller );
		if ( !player.IsValid() || !player.Controller.IsValid() || player.Health <= 0 || player.IsDowned ) return;
		if ( IsSeated( player ) || player.WorldPosition.Distance( WorldPosition ) > HostReach ) return;
		if ( IsWrecked ) return;

		if ( !MayUse( caller ) )
		{
			Refuse( caller, "lock", Lock.RefusalText );
			return;
		}

		// a job car's driver's seat is for its jobs; anyone else is offered a passenger seat (MotorPoolSystem)
		var mayDrive = MayDrive( caller );
		var seat = SeatAt( seatIndex );
		if ( !seat.IsValid() || !seat.Active || !seat.CanEnter( player.Controller ) || (seat.IsDriverSeat && !mayDrive) )
			seat = PickSeat( player, null, mayDrive );

		if ( !seat.IsValid() )
		{
			if ( !mayDrive && Seats.Any( x => x.Active && !x.IsOccupied ) )
				Refuse( caller, "local_police", Lock.RefusalText );
			else
				Refuse( caller, "no_transfer", "Every seat in this car is taken." );
			return;
		}

		SeatPlayer( player, seat );
	}

	/// <summary>A seated player moves to another seat of this car (the number keys, <see cref="CarKeys"/>).</summary>
	[Rpc.Host]
	public void RequestSwitchSeat( int seatIndex )
	{
		var caller = Rpc.Caller;
		var player = Player.FindForConnection( caller );
		if ( !player.IsValid() || !player.Controller.IsValid() || player.Health <= 0 || player.IsDowned ) return;

		var current = player.GetComponentInParent<CarSeat>( false );
		if ( !current.IsValid() || current.Car != this || IsWrecked ) return;

		var target = SeatAt( seatIndex );
		if ( !target.IsValid() || target == current ) return;

		if ( !target.Active || target.IsOccupied )
		{
			Refuse( caller, "event_seat", $"The {target.Label.ToLowerInvariant()} is taken." );
			return;
		}

		// someone let in before the car was locked can ride, not take the wheel
		if ( target.IsDriverSeat && !MayUse( caller ) )
		{
			Refuse( caller, "lock", Lock.IsJobCar ? Lock.RefusalText : $"Only {Lock.OwnerName ?? "the owner"} and who they share with can drive this {Lock.Title}." );
			return;
		}

		// nor can anyone outside a job car's jobs, locked or not
		if ( target.IsDriverSeat && !MayDrive( caller ) )
		{
			Refuse( caller, "local_police", Lock.RefusalText );
			return;
		}

		SeatPlayer( player, target );
	}

	/// <summary>
	/// Host: sit the player down. <see cref="BaseChair.Sit"/> is a host broadcast that runs on whoever it's sent to;
	/// the engine's own EnterChair sends it to the player's client (who owns their parent), and so do we. Moving
	/// seats is the same call: the player is parented to the new seat straight from the old one.
	/// </summary>
	static void SeatPlayer( Player player, CarSeat seat )
	{
		var owner = player.Network.Owner;
		if ( owner is null ) return;

		using ( Rpc.FilterInclude( owner ) )
		{
			seat.Sit( player.Controller );
		}
	}

	void Refuse( Connection caller, string icon, string text )
	{
		if ( caller is null || _sinceRefusal < 0.5f ) return;
		_sinceRefusal = 0;
		Notices.SendNotice( caller, icon, Color.Red, text, 3 );
	}

	// ---- building the seats ----

	/// <summary>
	/// Host: give a car its seats (once; false if it already has them or isn't a car with a seat). Before it's
	/// network-spawned (the dealer's cars) it goes out with the spawn; a live car needs a network refresh after, and
	/// nobody may be sitting in it (<see cref="CarSeatsSystem"/> waits).
	/// </summary>
	public static bool Prepare( GameObject car )
	{
		if ( !car.IsValid() || car.GetComponent<CarSeats>() is not null ) return false;

		var vehicle = car.GetComponent<FourWheelVehicle>();
		if ( !vehicle.IsValid() || !vehicle.Seat.IsValid() ) return false;

		var driver = MakeDriverSeat( car, vehicle );
		if ( !driver.IsValid() ) return false;

		var index = 1;
		foreach ( var spot in LayoutFor( car, driver ) )
			AddSeat( car, driver, spot, index++ );

		car.Components.Create<CarSeats>();
		return true;
	}

	/// <summary>The driver's chair, moved onto an object of its own under the car and made a <see cref="CarSeat"/>.</summary>
	static CarSeat MakeDriverSeat( GameObject car, FourWheelVehicle vehicle )
	{
		var old = vehicle.Seat;
		if ( old is CarSeat already )
		{
			already.SeatIndex = 0;
			return already;
		}

		var sit = old.SeatPosition;
		var holder = old.GameObject;

		if ( holder == car )
		{
			// the object straight under the car that holds the seat point (the Saba's and buggy's "driver_seat"),
			// if it holds nothing else that sits; else one of our own, with the seat point moved into it
			GameObject top = null;
			for ( var go = sit; go.IsValid() && go != car; go = go.Parent )
				top = go;

			if ( top is null || top == sit || top.GetComponentsInChildren<BaseChair>( true ).Any() )
			{
				holder = new GameObject( car, true, CarSeat.ObjectPrefix + "0" );

				if ( sit.IsValid() && sit != car )
				{
					sit.SetParent( holder, true );
				}
				else
				{
					// no seat point: the old chair sat people at the car's origin
					sit = new GameObject( holder, true, "sit" );
				}
			}
			else
			{
				holder = top;
			}
		}

		var seat = holder.Components.Create<CarSeat>();
		seat.SeatPosition = sit;
		seat.EyePosition = old.EyePosition;
		seat.ExitPoints = old.ExitPoints;
		CopyPose( old, seat );
		seat.SeatIndex = 0;

		vehicle.Seat = seat;

		// the old chair goes, and the seat signals Sandbox gave it (SeatSignalsSystem gives the new seats theirs)
		var signals = old.GetComponent<SeatSignals>( true );
		old.Destroy();
		if ( signals.IsValid() ) signals.Destroy();

		return seat;
	}

	static void CopyPose( BaseChair from, CarSeat to )
	{
		to.SitPose = from.SitPose;
		to.SitHeight = from.SitHeight;
		to.PitchRange = from.PitchRange;
		to.YawRange = from.YawRange;
		to.TooltipTitle = "";
		to.TooltipIcon = "";
		to.TooltipDescription = "";
	}

	/// <summary>The passenger seats for this car: the table's, else a front passenger mirrored from the driver.</summary>
	static SeatSpot[] LayoutFor( GameObject car, CarSeat driver )
	{
		var model = car.GetComponent<ModelRenderer>()?.Model?.ResourcePath;
		if ( !string.IsNullOrEmpty( model ) && Layouts.TryGetValue( model, out var known ) )
			return known;

		// a driver on the centre line (a one-seater) gets no passenger
		var tx = car.WorldTransform;
		var sit = driver.LocalSitPosition;
		if ( MathF.Abs( sit.y ) < 8f ) return [];

		var eye = driver.EyePosition.IsValid() ? tx.PointToLocal( driver.EyePosition.WorldPosition ) : sit + Vector3.Up * 48f;

		var exits = (driver.ExitPoints ?? Array.Empty<GameObject>()).Where( x => x.IsValid() ).Select( x => Mirror( tx.PointToLocal( x.WorldPosition ) ) ).ToArray();
		if ( exits.Length == 0 )
			exits = [new Vector3( sit.x, -MathF.Sign( sit.y ) * (MathF.Abs( sit.y ) + 58f ), sit.z + 4f )];

		return [new SeatSpot( Mirror( sit ), Mirror( eye ), exits )];
	}

	static Vector3 Mirror( Vector3 v ) => v.WithY( -v.y );

	static void AddSeat( GameObject car, CarSeat driver, SeatSpot spot, int index )
	{
		// the seat's object sits at the car's origin, so its children are in the car's space (and Sandbox's seated
		// camera orbits the car, as it did the driver's chair on the root)
		var go = new GameObject( car, true, CarSeat.ObjectPrefix + index );

		// the driver's recline, mirrored for a seat across the centre line
		var recline = driver.SeatPosition.IsValid() ? car.WorldRotation.Inverse * driver.SeatPosition.WorldRotation : Rotation.Identity;
		if ( MathF.Sign( spot.Sit.y ) != MathF.Sign( driver.LocalSitPosition.y ) )
			recline = new Rotation( -recline.x, recline.y, -recline.z, recline.w );

		var sit = new GameObject( go, true, "sit" );
		sit.LocalPosition = spot.Sit;
		sit.LocalRotation = recline;

		var eye = new GameObject( go, true, "eye" );
		eye.LocalPosition = spot.Eye;

		var exitRoot = new GameObject( go, true, "exits" );
		var exits = new List<GameObject>();
		for ( var i = 0; i < spot.Exits.Length; i++ )
		{
			var exit = new GameObject( exitRoot, true, $"exit_{i}" );
			exit.LocalPosition = spot.Exits[i];
			exits.Add( exit );
		}

		var seat = go.Components.Create<CarSeat>();
		seat.SeatPosition = sit;
		seat.EyePosition = eye;
		seat.ExitPoints = exits.ToArray();
		CopyPose( driver, seat );
		seat.SeatIndex = index;
	}
}
