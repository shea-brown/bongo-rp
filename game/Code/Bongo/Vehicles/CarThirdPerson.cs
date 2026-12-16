using System.Linq;
using Sandbox;

/// <summary>
/// Cars are third person only (2026-12-03): our car models' interiors aren't good enough to look at from
/// the driver's eyes, and the first person seat view never lines up. While the local player sits in a
/// <see cref="FourWheelVehicle"/> we hold the controller in third person (so <see cref="VehicleCamera"/>'s chase
/// camera runs), and when they get out we put back whatever view they had before.
/// </summary>
public sealed class CarThirdPerson : GameObjectSystem<CarThirdPerson>
{
	private Player _player;
	private bool? _thirdPersonBefore;

	public CarThirdPerson( Scene scene ) : base( scene )
	{
		Listen( Stage.StartUpdate, 0, Tick, "CarThirdPerson" );
	}

	private void Tick()
	{
		var player = Scene.GetAll<Player>().FirstOrDefault( p => p.IsLocalPlayer );
		if ( player != _player )
		{
			_player = player;
			_thirdPersonBefore = null;
		}

		if ( !player.IsValid() || !player.Controller.IsValid() ) return;

		var inCar = player.IsSeated && player.GetComponentInParent<FourWheelVehicle>( true ).IsValid();

		if ( inCar )
		{
			_thirdPersonBefore ??= player.Controller.ThirdPerson;
			player.Controller.ThirdPerson = true;
		}
		else if ( _thirdPersonBefore is { } before )
		{
			player.Controller.ThirdPerson = before;
			_thirdPersonBefore = null;
		}
	}
}
