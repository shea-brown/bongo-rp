using static VehicleMath;

/// <summary>
/// bongo: GTA-style drifting (<see cref="VehicleEngineParams.DriftAssist"/>, off by default). Host simulates, from
/// <see cref="UpdateWheelspin"/>.
/// <list type="bullet">
/// <item>The kick: at speed the handbrake locks only the rear wheels, and the fronts keep their grip and steering, so
/// tapping Space mid-corner swings the tail out (the power slide push still helps it round).</item>
/// <item>The drift: let go of the handbrake with the car sliding, or slide past
/// <see cref="VehicleEngineParams.DriftEnterAngle"/> on the throttle, and it's drifting: the rear tyres hold only
/// <see cref="VehicleEngineParams.DriftRearGrip"/> of their grip, traction control and the stability assist stand
/// aside, and the throttle and steering hold the angle.</item>
/// <item>Space at speed with the wheel straight (<see cref="VehicleEngineParams.HandbrakeBrake"/> above zero): a hard
/// stop on all four wheels, rolling, so the car stays straight - like ABS. Steer while holding it and the rear locks
/// for the kick instead, the fronts braking at <see cref="VehicleEngineParams.HandbrakeDriftBrake"/> and the catch
/// holding the slide at the drift's widest angle rather than letting it spin; straighten the wheel and the car is
/// turned back straight, then stops on all four. We (2026-12-09): "hold W ... then hold space and either drift around
/// a corner or slow down enough to make the corner".</item>
/// <item>The catch: past <see cref="VehicleEngineParams.DriftMaxAngle"/> the car is turned back toward where it's
/// going, so it holds a long arc rather than spinning. Let go of the steering and it straightens up; under
/// <see cref="VehicleEngineParams.DriftExitAngle"/> (or slow, braking, airborne) the drift ends and the grip eases
/// back rather than snapping.</item>
/// </list>
/// </summary>
public sealed partial class FourWheelVehicle
{
	/// <summary>
	/// Seconds the slide has to stay under the exit angle before the drift ends.
	/// </summary>
	private const float DriftExitTime = 0.3f;

	/// <summary>
	/// How fast the rear grip comes back after a drift, per second (0 to 1).
	/// </summary>
	private const float DriftGripReturnRate = 2.5f;

	/// <summary>
	/// Steering under this (0 to 1) counts as let go: the catch straightens the car up.
	/// </summary>
	private const float DriftSteeringCentred = 0.15f;

	private bool _drifting;
	private float _driftExitTimer;

	/// <summary>
	/// How much of the drift's grip cut the rear tyres have, 0 (none) to 1 (all of it): 1 in a drift, easing to 0 after.
	/// </summary>
	private float _driftGripCut;

	/// <summary>
	/// What Space does at speed: nothing special (slow, or let go), hold the rear wheels for a slide, or stop on all
	/// four rolling wheels.
	/// </summary>
	private enum SpeedHandbrake
	{
		Off,
		RearLock,
		Stop,
	}

	/// <summary>
	/// Chosen for this tick by <see cref="HandbrakeBraking"/>, put on the wheels by <see cref="ApplySpeedHandbrake"/>.
	/// </summary>
	private SpeedHandbrake _speedHandbrake;
	private SpeedHandbrake _speedHandbrakeApplied;

	/// <summary>
	/// The driver is holding Space, for the brake lights. (The handbrake that holds a parked or stopped car doesn't
	/// count: a stopped car at night sat in a big red pool.)
	/// </summary>
	[Sync( SyncFlags.FromHost )] public bool HandbrakeHeld { get; private set; }

	/// <summary>
	/// How fast the foot brake comes on, per second (<see cref="VehicleEngineParams.BrakeRate"/>, else Facepunch's).
	/// </summary>
	private float FootBrakeRate => Engine.BrakeRate > 0 ? Engine.BrakeRate : BrakeRate;

	/// <summary>
	/// Space at speed: pick what it does this tick and return the brake to use. The handbrake itself has just zeroed
	/// the throttle; the wheels are set up later, in <see cref="UpdateDrift"/>. Speed in mph.
	/// </summary>
	private float HandbrakeBraking( bool handbrake, float speedMph, float brake )
	{
		HandbrakeHeld = _hasDriver && handbrake;

		var previous = _speedHandbrake;
		_speedHandbrake = SpeedHandbrake.Off;
		if ( !Engine.DriftAssist || !_hasDriver || !handbrake || speedMph <= Engine.DriftMinSpeed )
			return brake;

		// steering kicks the tail out, and it stays held while the car's still sliding; straight, it's a stop
		var steering = MathF.Abs( _controls.Steering ) >= DriftSteeringCentred;
		var sliding = MathF.Abs( SlipAngle() ).RadianToDegree() > Engine.DriftExitAngle;
		var stops = Engine.HandbrakeBrake > 0;

		_speedHandbrake = !stops || steering || (previous == SpeedHandbrake.RearLock && sliding)
			? SpeedHandbrake.RearLock
			: SpeedHandbrake.Stop;

		var amount = _speedHandbrake == SpeedHandbrake.Stop ? Engine.HandbrakeBrake : Engine.HandbrakeDriftBrake;
		return MathF.Max( brake, amount );
	}

	/// <summary>
	/// The car is drifting, for anything that wants to know (host only).
	/// </summary>
	public bool IsDrifting => _drifting;

	/// <summary>
	/// The angle between where the car points and where it's going, radians, positive with the travel to the left of
	/// the nose. Zero when slow or going backwards.
	/// </summary>
	private float SlipAngle()
	{
		var velocity = _body.Velocity;
		var forward = velocity.Dot( WorldRotation.Forward );
		var left = velocity.Dot( WorldRotation.Left );
		if ( forward <= 1f ) return 0f;

		return MathF.Atan2( left, forward );
	}

	/// <summary>
	/// The drift state for this tick. Runs after the handbrake and power slide have set the wheels up.
	/// </summary>
	private void UpdateDrift( float dt, float speedMph, bool burnoutOrDonut )
	{
		if ( !Engine.DriftAssist || !_hasDriver )
		{
			EndDrift();
			_speedHandbrake = SpeedHandbrake.Off;
			ApplySpeedHandbrake( SpeedHandbrake.Off );
			_driftGripCut = 0;
			_wasHandbrake = false;
			return;
		}

		// a donut or a brake stand is its own thing (they're slower than a drift, but keep them apart anyway)
		if ( burnoutOrDonut )
		{
			EndDrift();
			_speedHandbrake = SpeedHandbrake.Off;
			ApplySpeedHandbrake( SpeedHandbrake.Off );
			_driftGripCut = Approach( 0, _driftGripCut, DriftGripReturnRate * dt );
			_wasHandbrake = _controls.Handbrake;
			return;
		}

		var fastEnough = speedMph > Engine.DriftMinSpeed;
		var handbrake = _controls.Handbrake;
		ApplySpeedHandbrake( _speedHandbrake );

		var slip = MathF.Abs( SlipAngle() ).RadianToDegree();
		var grounded = _state.WheelsInContact >= 3;

		if ( !_drifting )
		{
			// let go of the handbrake mid-slide, or slid out on the throttle
			var kicked = _wasHandbrake && !handbrake && slip > Engine.DriftExitAngle;
			var powerSlide = !handbrake && _controls.Throttle > 0 && slip > Engine.DriftEnterAngle;
			if ( grounded && fastEnough && (kicked || powerSlide) )
			{
				_drifting = true;
				_driftExitTimer = 0;
			}
		}
		else
		{
			// it ends once it's straight for a moment, or slow, or braking, or off the ground
			_driftExitTimer = slip < Engine.DriftExitAngle ? _driftExitTimer + dt : 0;
			if ( _driftExitTimer > DriftExitTime || speedMph < Engine.DriftMinSpeed * 0.6f || _controls.Brake > 0 || !grounded )
				EndDrift();
		}

		_wasHandbrake = handbrake;

		_driftGripCut = _drifting ? 1f : Approach( 0, _driftGripCut, DriftGripReturnRate * dt );

		// and while Space holds the rear in a slide, when Space can also stop the car (otherwise it spins, as it always did)
		var handbrakeSlide = _speedHandbrake == SpeedHandbrake.RearLock && Engine.HandbrakeBrake > 0;
		if ( (_drifting && !handbrake) || handbrakeSlide )
			CatchDrift( dt );
	}

	private bool _wasHandbrake;

	private void EndDrift()
	{
		_drifting = false;
		_driftExitTimer = 0;
	}

	/// <summary>
	/// What a rear wheel's grip is multiplied by for the drift (1 for the fronts, and when not drifting).
	/// </summary>
	private float DriftGripScale( int wheel )
	{
		if ( wheel < 2 || _driftGripCut <= 0 ) return 1f;
		return 1f + (Engine.DriftRearGrip.Clamp( 0.05f, 1f ) - 1f) * _driftGripCut;
	}

	/// <summary>
	/// Put Space's choice on the wheels. Facepunch's handbrake has just locked the rear wheels (only the rears since
	/// 26.12.08a; it sets every lock each tick) and put on the slippery handbrake tyres; for a slide the fronts get
	/// their grip and steering back, for a stop all four roll on their normal tyres (the brake does the stopping).
	/// Given back to the handbrake when that stops (slow, or let go): the locks are already its own, only the tyres
	/// need putting back.
	/// </summary>
	private void ApplySpeedHandbrake( SpeedHandbrake mode )
	{
		switch ( mode )
		{
			case SpeedHandbrake.RearLock:
				for ( int i = 0; i < WheelCount; i++ )
				{
					var rear = i >= 2;
					_wheels[i].Locked = rear && _handbrakeOn;
					if ( rear ) SetWheelFriction( i, _tireType );
					else _wheels[i].TyreFriction = FrontAxle.Friction;
				}
				break;

			case SpeedHandbrake.Stop:
				for ( int i = 0; i < WheelCount; i++ )
				{
					_wheels[i].Locked = false;
					_wheels[i].TyreFriction = AxleOf( i ).Friction;
				}

				// no power slide push either
				_powerslideFrontAccel = 0;
				_powerslideRearAccel = 0;
				break;

			default:
				if ( _speedHandbrakeApplied == SpeedHandbrake.Off ) break;
				for ( int i = 0; i < WheelCount; i++ )
					SetWheelFriction( i, _tireType );
				break;
		}

		_speedHandbrakeApplied = mode;
	}

	/// <summary>
	/// Past the drift's widest angle (or any angle, with the steering let go), turn the car back toward where it's
	/// going: the turn that's opening the angle up is damped, and a turn the other way is added in proportion to how far
	/// past it is. That's what keeps a drift a drift instead of a spin.
	/// </summary>
	private void CatchDrift( float dt )
	{
		var rate = Engine.DriftCatch;
		if ( rate <= 0 ) return;

		var slip = SlipAngle();
		var steering = MathF.Abs( _controls.Steering ) >= DriftSteeringCentred;
		var widest = steering ? Engine.DriftMaxAngle.DegreeToRadian() : 0f;
		var past = MathF.Abs( slip ) - widest;
		if ( past <= 0 ) return;

		var up = WorldRotation.Up;
		var angular = _body.AngularVelocity;
		var yaw = angular.Dot( up );

		// turning the nose left (positive yaw) closes up a slip to the left (positive slip)
		var closing = MathF.Sign( slip );
		var blend = MathF.Min( 1f, rate * dt );

		// damp the part of the turn that opens the angle further
		var newYaw = yaw * closing < 0 ? yaw * (1f - blend) : yaw;

		// and turn it back, two radians a second per radian past
		newYaw += closing * past * 2f * blend;

		_body.AngularVelocity = angular + up * (newYaw - yaw);
	}
}
