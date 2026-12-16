/// <summary>
/// The rider's side of a car ride: while the host moves an elevator car, the local player is pinned to it
/// (same offset from the car as at departure, no velocity), on this client only, since each client
/// simulates its own player. Pinned before physics each fixed step and again before rendering, so gravity
/// never gets a frame to pull them through the floor. Ends when the car's controller stops travelling.
/// </summary>
public sealed class ElevatorCarrySystem : GameObjectSystem<ElevatorCarrySystem>
{
	/// <summary>Grace for the controller's "travelling" flag to arrive after the carry RPC.</summary>
	const float StartGrace = 0.5f;

	Player _player;
	GameObject _car;
	Vector3 _offset;
	RealTimeSince _sinceStart;

	public ElevatorCarrySystem( Scene scene ) : base( scene )
	{
		if ( scene.IsEditor )
			return;

		// every rendered frame, before any component updates (and so before the camera): move cars, then pin
		Listen( Stage.StartUpdate, -10, StepCars, "ElevatorCarry.Cars" );
		Listen( Stage.StartUpdate, -5, Pin, "ElevatorCarry.Frame" );
		// and before each physics step, so gravity never pulls a rider through the floor
		Listen( Stage.StartFixedUpdate, 0, Pin, "ElevatorCarry.Fixed" );
	}

	public void Begin( Player player, GameObject car )
	{
		if ( !player.IsValid() || !car.IsValid() )
			return;

		_player = player;
		_car = car;
		_offset = player.WorldPosition - car.WorldPosition;
		_sinceStart = 0;
	}

	void StepCars()
	{
		if ( !Networking.IsHost )
			return;

		foreach ( var controller in Scene.GetAllComponents<ElevatorController>() )
			controller.HostStepCar();
	}

	void Pin()
	{
		if ( !_player.IsValid() || !_car.IsValid() )
		{
			_player = null;
			return;
		}

		_player.WorldPosition = _car.WorldPosition + _offset;
		if ( _player.Controller.IsValid() && _player.Controller.Body.IsValid() )
			_player.Controller.Body.Velocity = Vector3.Zero;

		if ( _sinceStart < StartGrace )
			return;

		var travelling = Scene.GetAllComponents<ElevatorController>().Any( x => x.Car == _car && x.CarTravelling );
		if ( !travelling )
			_player = null;
	}
}
