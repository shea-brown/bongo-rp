using Sandbox;

/// <summary>
/// Reads the car radio picker's keys (<see cref="Bongo.Vehicles.CarRadioPicker"/>: middle mouse, the wheel, Escape) at the start of
/// the frame, before <see cref="CarCameraZoom"/> (order 0) and the player's own update (the weapon selector) see the
/// wheel, so scrolling the picker neither zooms the camera nor changes weapon. Middle mouse is Sandbox's existing
/// <c>ToolMenu</c> action; seated, the tool gun is holstered (PlayerInventory.Seat.cs), so nothing else reads it.
/// </summary>
public sealed class CarRadioPickerInput : GameObjectSystem<CarRadioPickerInput>
{
	public CarRadioPickerInput( Scene scene ) : base( scene )
	{
		Listen( Stage.StartUpdate, -1, Tick, "CarRadioPickerInput" );
	}

	private void Tick()
	{
		if ( Application.IsHeadless || Application.IsDedicatedServer ) return;
		Bongo.Vehicles.CarRadioPicker.Current?.Tick();
	}
}
