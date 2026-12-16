using System.Linq;
using Sandbox;

/// <summary>
/// The mouse wheel zooms the car's chase camera (<see cref="VehicleCamera"/>) in and out a little, within limits
/// (2026-12-03). While the local player drives, the wheel is ours: we take it before the player's own update
/// reads it, so it doesn't also cycle weapons. The zoom is remembered for the session, across cars. While the car
/// radio picker is open (middle mouse) the wheel scrolls the picker instead and the zoom stays put.
/// </summary>
public sealed class CarCameraZoom : GameObjectSystem<CarCameraZoom>
{
	/// <summary>
	/// Closest and furthest, as a multiple of the camera's distance and height.
	/// </summary>
	public const float MinZoom = 0.7f;
	public const float MaxZoom = 1.5f;

	/// <summary>
	/// How much one notch of the wheel zooms.
	/// </summary>
	private const float ZoomPerNotch = 0.08f;

	/// <summary>
	/// How quickly the camera eases to a new zoom.
	/// </summary>
	private const float EaseRate = 10f;

	private static float _target = 1f;

	/// <summary>
	/// The eased zoom the camera uses this frame: its distance and height are multiplied by it.
	/// </summary>
	public static float Zoom { get; private set; } = 1f;

	public CarCameraZoom( Scene scene ) : base( scene )
	{
		// before the player's update, which hands the wheel to the weapon selector
		Listen( Stage.StartUpdate, 0, Tick, "CarCameraZoom" );
	}

	private void Tick()
	{
		if ( Application.IsHeadless || Application.IsDedicatedServer ) return;

		// the car radio picker has the wheel while it's open (Bongo.Vehicles.CarRadioPicker, read before us)
		if ( IsLocalDriver() && !Bongo.Vehicles.CarRadioPicker.IsPickerOpen )
		{
			var wheel = Input.MouseWheel.y;
			if ( !Input.MouseWheel.IsNearZeroLength )
			{
				// wheel up zooms in
				_target = (_target * (1f - wheel * ZoomPerNotch)).Clamp( MinZoom, MaxZoom );
				Sandbox.Inventory.ConsumeMouseWheel();
			}
		}

		Zoom = Zoom.LerpTo( _target, 1f - MathF.Exp( -EaseRate * Time.Delta ) );
	}

	/// <summary>
	/// The local player is in a car's driver's seat.
	/// </summary>
	private bool IsLocalDriver()
	{
		var player = Scene.GetAll<Player>().FirstOrDefault( p => p.IsLocalPlayer );
		if ( !player.IsValid() || !player.IsSeated ) return false;

		var vehicle = player.GetComponentInParent<FourWheelVehicle>( true );
		return vehicle.IsValid() && vehicle.Seat?.GetOccupant()?.GetComponent<Player>() == player;
	}
}
