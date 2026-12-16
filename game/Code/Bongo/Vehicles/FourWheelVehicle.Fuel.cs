/// <summary>
/// bongo: fuel's say in the drivetrain (game/Code/Bongo/Vehicles/VehicleFuel.cs). One hook in CalcEngine
/// (FourWheelVehicle.Drivetrain.cs, marked "bongo: fuel") passes the throttle through here: unchanged with fuel in
/// the tank, weaker and capped on the reserve, nothing once the tank is dry. The brakes are never touched.
/// </summary>
public sealed partial class FourWheelVehicle
{
	private VehicleFuel _fuelTank;
	private TimeSince _sinceFuelLookup = 10f;

	private float FuelThrottle( float throttle, float driveSpeed )
	{
		if ( throttle == 0f ) return throttle;

		if ( !_fuelTank.IsValid() )
		{
			// cars get their tank a moment after they spawn; don't look every tick until then
			if ( _sinceFuelLookup < 1f ) return throttle;
			_sinceFuelLookup = 0;
			_fuelTank = GetComponent<VehicleFuel>();
			if ( !_fuelTank.IsValid() ) return throttle;
		}

		return _fuelTank.LimitThrottle( throttle, InsToMph( MathF.Abs( driveSpeed ) ) / HandlingSpeedScale );
	}
}
