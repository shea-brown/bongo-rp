/// <summary>
/// bongo.game: host side of seats and locks for every car (docs/cars-dealer-and-ownership.md, "Built: locks and
/// passengers").
/// <list type="bullet">
/// <item>Every car gets its seats (<see cref="CarSeats.Prepare"/>) the first time it stands empty, and a lock
/// (<see cref="RpVehicle"/>). Dealer cars come with both; a car from the spawn menu gets a lock owned by whoever
/// spawned it (its <see cref="Ownable"/>), unlocked, that follows the Ownable (a dupe belongs to whoever pasted it).
/// A network refresh sends the change to everyone, the way PersonalVehicleSystem.GiveTanks adds fuel tanks.</item>
/// <item>Passengers never drive. Sandbox's ControlSystem gives a car to the first player seated anywhere in it,
/// so before its tick (order 10) we take everyone in a passenger seat off its list (it's ours to call: same assembly).
/// Without this a passenger who sat down first would steer, and the driver's turn would be skipped.</item>
/// </list>
/// </summary>
public sealed class CarSeatsSystem : GameObjectSystem<CarSeatsSystem>
{
	RealTimeSince _sinceScan;

	public CarSeatsSystem( Scene scene ) : base( scene )
	{
		Listen( Stage.StartFixedUpdate, 5, StripPassengers, "CarSeats.StripPassengers" );
		Listen( Stage.StartFixedUpdate, 30, Scan, "CarSeats.Scan" );
	}

	void StripPassengers()
	{
		if ( !Networking.IsHost || Scene != Game.ActiveScene ) return;

		var control = Scene.GetSystem<ControlSystem>();
		if ( control is null ) return;

		foreach ( var seat in Scene.GetAllComponents<CarSeat>() )
		{
			if ( !seat.IsValid() || seat.IsDriverSeat ) continue;

			var player = seat.GetOccupant()?.GetComponent<Player>();
			if ( player.IsValid() )
				control.SetSeat( player, null );
		}
	}

	void Scan()
	{
		if ( !Networking.IsHost || Scene != Game.ActiveScene ) return;
		if ( _sinceScan < 0.5f ) return;
		_sinceScan = 0;

		foreach ( var vehicle in Scene.GetAllComponents<FourWheelVehicle>().ToList() )
		{
			if ( !vehicle.IsValid() || vehicle.IsProxy ) continue;

			var car = vehicle.GameObject;
			var changed = false;

			// new parts only while nobody's in it: the refresh re-sends the whole car, chairs moved and all
			var empty = !IsOccupied( car );

			if ( empty && car.GetComponent<CarSeats>() is null && !IsWrecked( car ) )
				changed |= CarSeats.Prepare( car );

			changed |= FollowOwnable( car, empty );

			if ( changed && car.Network.Active )
				car.Network.Refresh();
		}
	}

	static bool IsOccupied( GameObject car ) => car.GetComponentsInChildren<PlayerController>( true ).Any();

	static bool IsWrecked( GameObject car ) => car.GetComponent<CarHealth>() is { } health && health.IsValid() && health.IsWrecked;

	/// <summary>
	/// A car the dealer didn't sell gets a lock belonging to whoever spawned it. True when the component was added
	/// (that needs a refresh; changing its synced owner doesn't).
	/// </summary>
	static bool FollowOwnable( GameObject car, bool mayAdd )
	{
		var lockState = car.GetComponent<RpVehicle>();
		// dealer cars and motor pool cars come with their lock and owner, and keep them
		if ( lockState.IsValid() && (lockState.IsDealerCar || lockState.IsJobCar) ) return false;

		var owner = car.GetComponent<Ownable>()?.Owner;
		var added = false;

		if ( !lockState.IsValid() )
		{
			if ( !mayAdd ) return false;

			lockState = car.Components.Create<RpVehicle>();
			lockState.Locked = false;
			added = true;
		}

		if ( owner is not null && (long)owner.SteamId != lockState.OwnerSteamId )
		{
			lockState.OwnerSteamId = (long)owner.SteamId;
			lockState.OwnerName = PlayerData.For( owner )?.DisplayName ?? owner.DisplayName;
		}

		return added;
	}
}
