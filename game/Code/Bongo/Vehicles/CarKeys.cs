using Sandbox.UI;

/// <summary>
/// bongo.game: the car keys on the keyboard, for the local player (docs/cars-dealer-and-ownership.md, "Built: locks
/// and passengers").
/// <list type="bullet">
/// <item><see cref="LockAction"/> (L by default, ProjectSettings/Input.config) locks or unlocks the car you sit in,
/// else the car you look at within reach. The host checks access and answers with a notice and the chirp
/// (<see cref="RpVehicle.RequestSetLocked"/>, the same request as the keys weapon's clicks and /lockcar).</item>
/// <item>Seated in a car, the slot keys move you to another seat: 1 the driver's, 2 the front passenger's, 3 and 4
/// the back (<see cref="CarSeats.RequestSwitchSeat"/>). Seated, your weapons are holstered, so the keys are free.</item>
/// </list>
/// </summary>
public sealed class CarKeys : GameObjectSystem<CarKeys>
{
	/// <summary>The input action for locking (Input.config).</summary>
	public const string LockAction = "CarLock";

	/// <summary>How far you can be from a car you look at and still lock it (the host allows 400 from its middle).</summary>
	const float LockReach = 250f;

	static readonly string[] SeatActions = ["Slot1", "Slot2", "Slot3", "Slot4", "Slot5", "Slot6"];

	public CarKeys( Scene scene ) : base( scene )
	{
		Listen( Stage.StartUpdate, -2, Tick, "CarKeys" );
	}

	void Tick()
	{
		if ( Application.IsHeadless || Application.IsDedicatedServer ) return;
		if ( InputFocus.Current is TextEntry ) return;

		var player = Player.FindLocalPlayer();
		if ( !player.IsValid() || !player.Controller.IsValid() || player.Health <= 0 ) return;

		var seat = player.GetComponentInParent<CarSeat>( false );

		if ( Input.Pressed( LockAction ) )
		{
			var lockState = seat.IsValid() ? seat.GetComponentInParent<RpVehicle>( true ) : LookedAtCar( player );
			lockState?.RequestSetLocked( !lockState.Locked );
		}

		if ( seat.IsValid() && seat.Car is { } car )
		{
			for ( var i = 0; i < SeatActions.Length; i++ )
			{
				if ( !Input.Pressed( SeatActions[i] ) ) continue;

				Input.ReleaseAction( SeatActions[i] );
				if ( car.SeatAt( i ).IsValid() && i != seat.SeatIndex )
					car.RequestSwitchSeat( i );
			}
		}
	}

	static RpVehicle LookedAtCar( Player player )
	{
		var eye = player.Controller.EyeTransform;
		var trace = player.Scene.Trace.Ray( eye.Position, eye.Position + eye.Rotation.Forward * LockReach )
			.IgnoreGameObjectHierarchy( player.GameObject )
			.WithoutTags( "player" )
			.Run();

		return trace.Hit && trace.GameObject.IsValid() ? trace.GameObject.Root.GetComponent<RpVehicle>() : null;
	}
}
