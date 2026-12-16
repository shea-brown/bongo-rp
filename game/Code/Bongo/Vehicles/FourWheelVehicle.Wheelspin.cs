using static VehicleMath;

/// <summary>
/// bongo: throttle wheelspin, for burnouts and donuts. Facepunch's grip model only lets a tyre go on the handbrake
/// power slide; here a driven wheel that's asked for more drive than its tyre can hold breaks loose: its grip blends
/// from <see cref="VehicleAxleParams.Friction"/> toward <see cref="VehicleAxleParams.SkidFriction"/> (by the axle's
/// <see cref="VehicleAxleParams.WheelspinGripLoss"/>), so it pushes the car along weakly and barely holds sideways -
/// the tail of a rear-drive car steps out. Its tyre surface turns faster than the ground (the wheels' roll, the skid
/// sound, the engine note), and the spin fades out as the car picks up speed, so it hooks up and launches.
///
/// Host simulates, like the rest of the drivetrain: <see cref="UpdateWheelspin"/> runs from UpdateDrivetrain, the
/// grip and slide hooks from SimulateGrip, and <see cref="WheelspinSlip"/> is synced for everyone's wheel visuals.
/// Opt-in per axle: <see cref="VehicleAxleParams.WheelspinGripLoss"/> zero (the default) never spins.
///
/// On purpose (<see cref="UpdateBurnoutControls"/>, rear-spinning cars only): a brake-stand burnout (W+S, or
/// Space+W, at a crawl) holds the car on locked fronts while the rear spins; a donut (W at full lock, slow) keeps the
/// rear spinning and caps the yaw rate. Otherwise two opt-in assists keep a big rear-drive engine drivable:
/// traction control and a stability assist (<see cref="VehicleEngineParams.TractionControl"/>,
/// <see cref="VehicleEngineParams.StabilityAssist"/>). Tyre smoke is <c>CarTyreSmoke</c>, from the synced slip.
/// </summary>
public sealed partial class FourWheelVehicle
{
	/// <summary>
	/// How fast a tyre breaks loose and hooks back up again: wheelspin, 0 to 1, per second.
	/// </summary>
	private const float WheelspinRiseRate = 6f;
	private const float WheelspinFallRate = 2.5f;

	/// <summary>
	/// Wheelspin past this counts as spinning, for the pedals (<see cref="IsWheelspinning"/>).
	/// </summary>
	private const float WheelspinSpinningAmount = 0.25f;

	/// <summary>
	/// How far each wheel has broken loose, 0 (gripping) to 1 (spinning flat out). Host only.
	/// </summary>
	private readonly float[] _wheelspin = new float[WheelCount];
	private readonly float[] _wheelspinSlip = new float[WheelCount];

	/// <summary>
	/// How much faster than the ground each wheel's tyre surface is turning, in/s, positive spinning forwards. Synced
	/// from the host so every machine rolls the wheels the same.
	/// </summary>
	[Sync( SyncFlags.FromHost )] public Vector4 WheelspinSlip { get; private set; }

	/// <summary>
	/// How far a wheel has broken loose, 0 to 1. Host only (zero elsewhere): for tyre smoke and the like, read
	/// <see cref="WheelspinSlip"/> or <see cref="SkidSpeed"/> on clients.
	/// </summary>
	public float Wheelspin( int wheel ) => _wheelspin[wheel];

	/// <summary>
	/// Each wheel's wheelspin for this tick, from the drive torque the engine just set against what its tyre holds on
	/// normal grip. Runs after the engine and handbrake (it needs their torque and locks), before the wheels.
	/// </summary>
	private void UpdateWheelspin( float dt )
	{
		var burnout = _brakeStand && _hasDriver;
		var donut = _donut && _hasDriver && !burnout;
		var speed = MathF.Abs( InsToMph( _state.Speed ) ) / HandlingSpeedScale;

		HoldFrontWheels( burnout );
		UpdateDrift( dt, speed, burnout || donut );

		// sliding on purpose: the assists stay out of it
		// (a Space stop isn't a slide: the assists help it stay straight)
		var handbrakeSlide = (_handbrakeOn || _controls.Handbrake || _tireType != TireType.Normal) && _speedHandbrake != SpeedHandbrake.Stop;
		var deliberate = burnout || donut || _drifting || handbrakeSlide;

		// the spin fades out from half the speed to all of it: the car hooks up and launches - except in a donut, which
		// keeps the tail spinning round for as long as it's held
		ApplyTractionControl( deliberate, speed );

		var maxSpeed = MathF.Max( 0, Engine.WheelspinMaxSpeed );
		var speedFade = donut ? 1.0f : RemapValClamped( speed, maxSpeed * 0.5f, maxSpeed, 1, 0 );

		var threshold = MathF.Max( 0.01f, Engine.WheelspinThreshold );
		var slipSpeed = MphToIns( MathF.Max( 0, Engine.WheelspinSlipSpeed ) ) * HandlingSpeedScale;

		for ( int i = 0; i < WheelCount; i++ )
		{
			var wheel = _wheels[i];

			// held by the handbrake, or an axle that never spins
			if ( wheel.Locked || wheel.Axle.WheelspinGripLoss <= 0 )
			{
				_wheelspin[i] = 0;
				_wheelspinSlip[i] = 0;
				continue;
			}

			var target = 0.0f;
			if ( !_braking && wheel.Torque != 0 )
			{
				// what the drive asks of the tyre, against what it holds on its normal tyre on this ground (nothing in
				// the air: the wheel spins up freely)
				var drive = MathF.Abs( wheel.Torque / (wheel.Radius * MetersPerInch) );
				var ground = wheel.TyreFriction > 0 ? wheel.Friction / wheel.TyreFriction : 0;
				var grip = wheel.Load * ground * wheel.Axle.Friction;
				var ratio = grip > 0 ? drive / grip : float.MaxValue;

				target = RemapValClamped( ratio, threshold, threshold * 1.5f, 0, 1 ) * speedFade;

				// A brake stand spins flat out, but the spinning tyres only scrabble at the ground: their push is held
				// to a sliver of their grip, so the locked fronts keep the car where it is however big the engine.
				if ( burnout && ratio > 0 )
				{
					target = 1.0f;
					var most = grip * BrakeStandPush;
					if ( drive > most )
						wheel.Torque *= most / drive;
				}
			}

			var rate = target > _wheelspin[i] ? WheelspinRiseRate : WheelspinFallRate;
			_wheelspin[i] = Approach( target, _wheelspin[i], rate * dt );

			// which way it spins: the drive's, or the way it was going while it winds down
			var direction = wheel.Torque != 0 && !_braking ? Sign( wheel.Torque ) : Sign( _wheelspinSlip[i] );
			_wheelspinSlip[i] = _wheelspin[i] * slipSpeed * direction;
		}

		WheelspinSlip = new Vector4( _wheelspinSlip[0], _wheelspinSlip[1], _wheelspinSlip[2], _wheelspinSlip[3] );

		if ( donut )
			LimitDonutYaw();
		else if ( !deliberate )
			ApplyStabilityAssist( dt );
	}

	/// <summary>
	/// Steering under this (0 to 1) counts as straight, for a launch: traction control lets the tyres spin a little.
	/// </summary>
	private const float LaunchSteering = 0.25f;

	/// <summary>
	/// Nose up more than this (the sine of the slope, about 4 degrees), traction control stays on for a launch.
	/// </summary>
	private const float LaunchMaxSlope = 0.07f;

	/// <summary>
	/// Traction control (<see cref="VehicleEngineParams.TractionControl"/>): each driven wheel's drive is held to a
	/// fraction of what its tyre holds, so there's grip left over sideways. Without it, a big engine driving one axle
	/// uses all of that axle's grip pushing forwards (the tyre's grip is a circle: forwards and sideways share it),
	/// and the slightest turn under throttle swings the tail round - more so on boost, which triples the drive.
	/// Not when sliding on purpose, and not launching straight from slow, where a little wheelspin is the fun part.
	/// </summary>
	private void ApplyTractionControl( bool deliberate, float speedMph )
	{
		var limit = Engine.TractionControl;
		if ( limit <= 0 || deliberate || _braking ) return;

		// the launch wheelspin is for the flat: pointing uphill a spinning tyre can't push the car up to the speed where
		// it hooks up, so it just sits there spinning (2026-12-09)
		var travel = _controls.Throttle < 0 ? -1f : 1f;
		var uphill = WorldRotation.Forward.Dot( Vector3.Up ) * travel > LaunchMaxSlope;
		if ( !uphill && MathF.Abs( _controls.Steering ) < LaunchSteering && speedMph < Engine.WheelspinMaxSpeed ) return;

		foreach ( var wheel in _wheels )
		{
			if ( wheel.Locked || wheel.Torque == 0 ) continue;

			var radius = wheel.Radius * MetersPerInch;
			var drive = MathF.Abs( wheel.Torque / radius );
			var ground = wheel.TyreFriction > 0 ? wheel.Friction / wheel.TyreFriction : 0;
			var most = wheel.Load * ground * wheel.Axle.Friction * limit;

			if ( drive > most )
				wheel.Torque *= most / drive;
		}
	}

	/// <summary>
	/// Stability assist (<see cref="VehicleEngineParams.StabilityAssist"/>): the car turning faster than its steering
	/// asks for - the tail stepping out - is eased back toward what the steering asks, at this rate a second. Gripping
	/// or running wide (understeer) it does nothing. Not when sliding on purpose, nor slower than a walk, nor in the air.
	/// </summary>
	private void ApplyStabilityAssist( float dt )
	{
		var rate = Engine.StabilityAssist;
		if ( rate <= 0 || !_hasDriver || _state.WheelsInContact < 3 ) return;

		var speed = _state.Speed;
		if ( MathF.Abs( speed ) < MphToIns( 5 ) * HandlingSpeedScale ) return;

		var wheelbase = MathF.Abs( _wheels[0].HardPoint.x - _wheels[2].HardPoint.x ) * VehicleScale;
		if ( wheelbase < 1 ) return;

		// how fast the steering turns the car (about up, positive to the left; steering is positive to the right)
		var expected = -speed * MathF.Tan( _steeringAngle ) / wheelbase;

		var up = WorldRotation.Up;
		var angular = _body.AngularVelocity;
		var yaw = angular.Dot( up );

		// on the line, or running wide: leave it be
		if ( MathF.Sign( yaw ) == MathF.Sign( expected ) && MathF.Abs( yaw ) <= MathF.Abs( expected ) ) return;

		var excess = yaw - expected;
		_body.AngularVelocity = angular - up * (excess * MathF.Min( 1, rate * dt ));
	}

	/// <summary>
	/// Throttle and brake together (W+S), or throttle on the handbrake (Space+W), at a crawl: a brake-stand burnout.
	/// </summary>
	private bool _brakeStand;

	/// <summary>
	/// Throttle at full steering lock, slow enough: a donut.
	/// </summary>
	private bool _donut;

	/// <summary>
	/// The front wheels are locked for a brake stand.
	/// </summary>
	private bool _frontHeld;

	/// <summary>
	/// Steering past this (0 to 1) counts as full lock for a donut. Keys get there in a quarter second.
	/// </summary>
	private const float DonutSteering = 0.85f;

	/// <summary>
	/// In a brake stand, the spinning tyres push with at most this fraction of their normal grip - well under what the
	/// locked front tyres hold, so the car stays put on the flat and on a gentle slope.
	/// </summary>
	private const float BrakeStandPush = 0.08f;

	/// <summary>
	/// The rear axle can spin: what brake stands and donuts need.
	/// </summary>
	private bool RearCanSpin => RearAxle.WheelspinGripLoss > 0 && RearAxle.TorqueFactor > 0;

	/// <summary>
	/// Burnouts and donuts from the driver's keys, after the normal controls (UpdateDriverControls) are worked out.
	/// Only for a car whose rear wheels spin; everything else drives as it always has.
	/// <list type="bullet">
	/// <item>Brake stand: throttle with the brake or the handbrake, slow enough. The front brakes hold the car while
	/// the rear wheels spin in place; let go of the brake and it launches.</item>
	/// <item>Donut: throttle at full lock, slow enough. The full throttle stays on (it normally eases off at lock) and
	/// the rear keeps spinning whatever the speed.</item>
	/// </list>
	/// </summary>
	private void UpdateBurnoutControls( DriverInput input, float carSpeed )
	{
		_brakeStand = false;
		_donut = false;

		if ( !RearCanSpin || input.Forward <= 0.0f )
			return;

		if ( (input.Back > 0.0f || input.Handbrake) && carSpeed < Engine.BrakeStandMaxSpeed )
		{
			_brakeStand = true;
			_controls.Throttle = input.Forward;

			// only for the brake lights and pedals: with the throttle down the engine ignores it (we hold the fronts)
			_controls.Brake = input.Back;
			_controls.Boost = 0.0f;
			_controls.Handbrake = false;
			_controls.HandbrakeLeft = false;
			_controls.HandbrakeRight = false;
			_throttleDown = true;
			_freeRevving = false;
			return;
		}

		// only while it's driving (not when forward is the brake, rolling back); the throttle may have eased off at lock
		if ( input.Back <= 0.0f && !input.Handbrake && _controls.Brake <= 0.0f &&
			MathF.Abs( _controls.Steering ) >= DonutSteering && carSpeed < Engine.DonutMaxSpeed )
		{
			_donut = true;
			_controls.Throttle = input.Forward;
		}
	}

	/// <summary>
	/// Lock the front wheels for a brake stand, every tick. Since 26.12.08a Facepunch's UpdateHandbrake sets every
	/// wheel's lock each tick, just before this runs, so letting go needs nothing: the next tick is theirs again.
	/// </summary>
	private void HoldFrontWheels( bool hold )
	{
		_frontHeld = hold;
		if ( !hold ) return;

		for ( int i = 0; i < 2; i++ )
			_wheels[i].Locked = true;
	}

	/// <summary>
	/// A donut turns no faster than <see cref="VehicleEngineParams.DonutMaxYawRate"/>, so it stays a donut you can
	/// steer out of rather than a spin.
	/// </summary>
	private void LimitDonutYaw()
	{
		var max = Engine.DonutMaxYawRate.DegreeToRadian();
		if ( max <= 0 ) return;

		var up = WorldRotation.Up;
		var angular = _body.AngularVelocity;
		var yaw = angular.Dot( up );
		if ( MathF.Abs( yaw ) <= max ) return;

		_body.AngularVelocity = angular - up * (yaw - MathF.Sign( yaw ) * max);
	}

	/// <summary>
	/// What a wheel's grip is multiplied by while it spins: from 1 toward the skid tyre's, by the axle's grip loss.
	/// </summary>
	private float WheelspinGripScale( int wheel )
	{
		// a drift's rear grip cut (FourWheelVehicle.Drift.cs) goes on top
		var drift = DriftGripScale( wheel );

		var spin = _wheelspin[wheel];
		var w = _wheels[wheel];
		if ( spin <= 0 || w.TyreFriction <= 0 ) return drift;

		var skid = MathF.Min( w.Axle.SkidFriction / w.TyreFriction, 1 );
		return drift * (1 + (skid - 1) * spin * w.Axle.WheelspinGripLoss.Clamp( 0, 1 ));
	}

	/// <summary>
	/// How fast a spinning tyre's surface slides over the ground, in/s, for the skid sound.
	/// </summary>
	private float WheelspinSlideSpeed( int wheel ) => _wheels[wheel].InContact ? MathF.Abs( _wheelspinSlip[wheel] ) : 0;

	/// <summary>
	/// The driven wheels are spinning the way of <paramref name="direction"/> (1 forwards, -1 back): the pedal keeps
	/// driving them, even if the car's drifting the other way (the tail swinging round in a donut).
	/// </summary>
	private bool IsWheelspinning( float direction )
	{
		for ( int i = 0; i < WheelCount; i++ )
		{
			if ( _wheelspin[i] > WheelspinSpinningAmount && Sign( _wheelspinSlip[i] ) == direction )
				return true;
		}

		return false;
	}

	/// <summary>
	/// The engine speed the spinning wheels turn it at, through the gearbox, short of the limiter: a burnout from a
	/// standstill screams rather than idling.
	/// </summary>
	private float WheelspinRpm()
	{
		var fastest = 0.0f;
		for ( int i = 0; i < WheelCount; i++ )
		{
			if ( _wheelspin[i] <= 0 ) continue;

			var wheel = _wheels[i];
			var radians = MathF.Abs( wheel.AngularVelocity + _wheelspinSlip[i] / wheel.Radius );
			fastest = MathF.Max( fastest, radians );
		}

		if ( fastest <= 0 ) return 0;

		var rpm = fastest * 0.5f / MathF.PI * (VehicleScale / FunctionalScale) * Engine.AxleRatio * GearRatio( _state.Gear ) * 60;
		return MathF.Min( rpm, Engine.MaxRpm * 0.95f );
	}
}
