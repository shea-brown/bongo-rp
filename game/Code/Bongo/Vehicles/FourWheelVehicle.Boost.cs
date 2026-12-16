using static VehicleMath;

/// <summary>
/// bongo: a boost tank (<see cref="VehicleEngineParams.BoostTank"/>, off by default), in place of Facepunch's boost.
/// Theirs fires a fixed 3 s burst at triple the drive that holds the throttle flat out - letting go of W, the brakes
/// and Space all do nothing until it ends - then locks out for a recharge. We (2026-12-09): it "puts you way out of
/// control in a bad way".
///
/// Here the boost burns only while Shift and W are held and the driver isn't braking; it eases in and out over
/// <see cref="VehicleEngineParams.BoostRampTime"/> instead of a step; the tank holds
/// <see cref="VehicleEngineParams.BoostDuration"/> seconds and refills over
/// <see cref="VehicleEngineParams.BoostRefillTime"/>, starting <see cref="VehicleEngineParams.BoostDelay"/> seconds
/// after the last use. Run dry, it waits for a quarter of a tank so holding Shift doesn't stutter. Host simulates,
/// from UpdateEngine.
/// </summary>
public sealed partial class FourWheelVehicle
{
	/// <summary>
	/// Run dry, the tank has to fill this far (0 to 1) before it boosts again.
	/// </summary>
	private const float BoostTankRestart = 0.25f;

	/// <summary>
	/// The boost's drive, 0 (none) to 1 (all of it), eased toward whether it's burning.
	/// </summary>
	private float _boostBlend;

	/// <summary>
	/// What's left in the tank, 0 to 1.
	/// </summary>
	private float _boostTank = 1f;

	private float _boostSinceUsed;
	private bool _boostTankDry;

	/// <summary>
	/// The boost is doing something you'd notice (the sounds, the camera and the debug light read this).
	/// </summary>
	private bool BoostTankBurning => _boostBlend > 0.3f;

	/// <summary>
	/// Whether the driver's keys may start or keep a boost from the tank (always, without one).
	/// </summary>
	private bool BoostTankReady( DriverInput input )
	{
		if ( !Engine.BoostTank ) return true;
		return !input.Handbrake && !_boostTankDry && _boostTank > 0;
	}

	private void UpdateBoostTank( VehicleControlParams controls, float dt, float throttle, float brake )
	{
		var duration = MathF.Max( 0.1f, Engine.BoostDuration );
		var burning = controls.Boost > 0 && throttle > 0 && brake <= 0 && !controls.Handbrake && _boostTank > 0 && !_boostTankDry;

		if ( burning )
		{
			_boostTank = MathF.Max( 0, _boostTank - dt / duration );
			_boostSinceUsed = 0;
			if ( _boostTank <= 0 ) _boostTankDry = true;
		}
		else
		{
			_boostSinceUsed += dt;
			if ( _boostSinceUsed >= Engine.BoostDelay )
				_boostTank = MathF.Min( 1, _boostTank + dt / MathF.Max( 0.1f, Engine.BoostRefillTime ) );
		}

		if ( _boostTankDry && _boostTank >= BoostTankRestart )
			_boostTankDry = false;

		var ramp = MathF.Max( 0.01f, Engine.BoostRampTime );
		_boostBlend = Approach( burning ? 1 : 0, _boostBlend, dt / ramp );

		// the boost meter is what's in the tank
		_state.BoostTimeLeft = (int)MathF.Round( _boostTank * 100 );
		_state.BoostDelay = 0;
		_state.IsTorqueBoosting = burning;

		CalcEngine( throttle, brake, controls.Steering, _boostBlend > 0 );
	}
}
