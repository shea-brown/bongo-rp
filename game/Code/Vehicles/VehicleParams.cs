/// <summary>
/// How the body handles. Values are in the units they're tuned in (mph, inches, kg, multiples of body mass) and
/// converted where the physics uses them.
/// </summary>
public sealed class VehicleBodyParams
{
	/// <summary>
	/// Local centre of mass. Zero uses the model's.
	/// </summary>
	[Property] public Vector3 MassCenterOverride { get; set; }

	/// <summary>
	/// Body mass in kg, without the wheels. Zero uses the model's.
	/// </summary>
	[Property] public float MassOverride { get; set; } = 1000f;

	/// <summary>
	/// Extra gravity pushed on the body, as a fraction of normal gravity.
	/// </summary>
	[Property] public float AddGravity { get; set; } = 0.5f;

	/// <summary>
	/// Degrees per second. The body's angular velocity is clamped to this.
	/// </summary>
	[Property] public float MaxAngularVelocity { get; set; } = 720f;
}

public sealed class VehicleEngineParams
{
	[Property] public float Horsepower { get; set; } = 350f;
	[Property] public float MaxRpm { get; set; } = 4200f;

	/// <summary>
	/// Miles per hour.
	/// </summary>
	[Property] public float MaxSpeed { get; set; } = 35f;

	/// <summary>
	/// Miles per hour.
	/// </summary>
	[Property] public float MaxReverseSpeed { get; set; } = 14f;

	/// <summary>
	/// Speed gain allowed over <see cref="MaxSpeed"/> while coasting before the brakes go on.
	/// </summary>
	[Property] public float AutobrakeSpeedGain { get; set; } = 1.1f;

	/// <summary>
	/// The auto brake is this times the speed gain.
	/// </summary>
	[Property] public float AutobrakeSpeedFactor { get; set; } = 3f;

	[Property] public float AxleRatio { get; set; } = 4.56f;
	[Property] public List<float> GearRatios { get; set; } = [3.2f, 2.4f, 1.5f, 1.0f, 0.84f];
	[Property] public float ShiftUpRpm { get; set; } = 3800f;
	[Property] public float ShiftDownRpm { get; set; } = 1600f;

	/// <summary>
	/// How much boost multiplies the engine's torque.
	/// </summary>
	[Property, Group( "Boost" )] public float BoostForce { get; set; } = 1.5f;

	[Property, Group( "Boost" )] public float BoostDuration { get; set; } = 3f;

	/// <summary>
	/// Seconds after the boost ends before it can be used again.
	/// </summary>
	[Property, Group( "Boost" )] public float BoostDelay { get; set; } = 3f;

	/// <summary>
	/// Miles per hour.
	/// </summary>
	[Property, Group( "Boost" )] public float BoostMaxSpeed { get; set; } = 50f;

	/// <summary>
	/// How much of the boost you get from a standstill, rising to all of it at <see cref="MaxSpeed"/>.
	/// </summary>
	[Property, Group( "Boost" ), Range( 0, 1 )] public float BoostLowSpeedFactor { get; set; } = 1f;

	// bongo: a boost tank (game/Code/Bongo/Vehicles/FourWheelVehicle.Boost.cs). Off: Facepunch's boost, 3 s flat out
	// that the brakes can't stop, then a recharge.

	/// <summary>
	/// bongo: boost from a tank. It burns only while Shift and W are held (the brakes and Space stop it), eases in and
	/// out over <see cref="BoostRampTime"/>, lasts <see cref="BoostDuration"/> seconds from full, and refills
	/// <see cref="BoostDelay"/> seconds after you let go. Past <see cref="MaxSpeed"/> after a boost the car coasts back
	/// down instead of braking.
	/// </summary>
	[Property, Group( "Boost" )] public bool BoostTank { get; set; } = false;

	/// <summary>
	/// bongo: seconds for an empty boost tank to fill.
	/// </summary>
	[Property, Group( "Boost" )] public float BoostRefillTime { get; set; } = 8f;

	/// <summary>
	/// bongo: seconds the boost takes to come in fully, and to fade out.
	/// </summary>
	[Property, Group( "Boost" )] public float BoostRampTime { get; set; } = 0.35f;

	/// <summary>
	/// bongo: how fast the foot brake comes on, per second (0 to full). Zero: Facepunch's 1.5.
	/// </summary>
	[Property, Group( "Brakes" )] public float BrakeRate { get; set; } = 0f;

	/// <summary>
	/// bongo: Space at speed with the wheel straight is a hard stop: all four wheels brake at this much of the foot
	/// brake and keep rolling (like ABS), so the car stays straight. Steering while holding Space still kicks the tail
	/// out for a drift. Needs <see cref="DriftAssist"/>. Zero: Space only locks the rear wheels.
	/// </summary>
	[Property, Group( "Brakes" ), Range( 0, 1 )] public float HandbrakeBrake { get; set; } = 0f;

	/// <summary>
	/// bongo: while Space holds the rear wheels in a slide, the front wheels brake at this much of the foot brake, so a
	/// handbrake drift still sheds speed. Needs <see cref="DriftAssist"/>.
	/// </summary>
	[Property, Group( "Brakes" ), Range( 0, 1 )] public float HandbrakeDriftBrake { get; set; } = 0f;

	/// <summary>
	/// bongo: kick-down. On the throttle the gearbox drops a gear whenever the lower gear would run under this rpm, so
	/// the car pulls up a hill instead of bogging in a tall gear. Kept under <see cref="ShiftUpRpm"/>. Zero: off.
	/// </summary>
	[Property] public float KickdownRpm { get; set; } = 0f;

	// bongo: throttle wheelspin (game/Code/Bongo/Vehicles/FourWheelVehicle.Wheelspin.cs). Only axles with a
	// WheelspinGripLoss above zero spin.

	/// <summary>
	/// A driven wheel starts to spin when the drive asks this many times what its tyre holds, and spins flat out at
	/// half as much again.
	/// </summary>
	[Property, Group( "Wheelspin" )] public float WheelspinThreshold { get; set; } = 1f;

	/// <summary>
	/// Miles per hour. The wheels hook up as the car speeds up: wheelspin fades out from half this speed to this.
	/// </summary>
	[Property, Group( "Wheelspin" )] public float WheelspinMaxSpeed { get; set; } = 20f;

	/// <summary>
	/// Miles per hour. How much faster than the ground a tyre spinning flat out turns - the wheels' roll, the skid
	/// sound and the engine's revs.
	/// </summary>
	[Property, Group( "Wheelspin" )] public float WheelspinSlipSpeed { get; set; } = 40f;

	/// <summary>
	/// Miles per hour. Slower than this, throttle with the brake or handbrake is a brake-stand burnout: the front
	/// brakes hold the car while the rear wheels spin. Only on a car whose rear axle spins.
	/// </summary>
	[Property, Group( "Wheelspin" )] public float BrakeStandMaxSpeed { get; set; } = 6f;

	/// <summary>
	/// Miles per hour. Slower than this, throttle at full steering lock is a donut: full throttle, and the rear keeps
	/// spinning whatever the speed. Only on a car whose rear axle spins.
	/// </summary>
	[Property, Group( "Wheelspin" )] public float DonutMaxSpeed { get; set; } = 25f;

	/// <summary>
	/// Degrees per second. A donut turns no faster than this, so it stays steerable. Zero: no limit.
	/// </summary>
	[Property, Group( "Wheelspin" )] public float DonutMaxYawRate { get; set; } = 200f;

	/// <summary>
	/// bongo: traction control. Each driven wheel's drive is held to this fraction of what its tyre holds, leaving
	/// grip for cornering (not in a burnout, a donut, on the handbrake, or launching straight from slow). Zero: off.
	/// </summary>
	[Property, Group( "Assist" ), Range( 0, 1 )] public float TractionControl { get; set; } = 0f;

	/// <summary>
	/// bongo: stability assist. Per second, how fast the car turning faster than its steering asks (the tail stepping
	/// out) is eased back (not on the handbrake, in a burnout or a donut). Zero: off.
	/// </summary>
	[Property, Group( "Assist" )] public float StabilityAssist { get; set; } = 0f;

	/// <summary>
	/// bongo: GTA-style drifting (game/Code/Bongo/Vehicles/FourWheelVehicle.Drift.cs). At speed the handbrake locks
	/// only the rear, letting go mid-slide (or sliding out on the throttle) starts a drift the throttle and steering
	/// hold, and the car is caught before it spins. Off: the handbrake and grip work as they always have.
	/// </summary>
	[Property, Group( "Drift" )] public bool DriftAssist { get; set; } = false;

	/// <summary>
	/// Miles per hour. Drifts start above this (and end well below it); slower, the handbrake locks every wheel.
	/// </summary>
	[Property, Group( "Drift" )] public float DriftMinSpeed { get; set; } = 20f;

	/// <summary>
	/// The rear tyres' grip while drifting, as a fraction of their normal grip. Lower slides wider.
	/// </summary>
	[Property, Group( "Drift" ), Range( 0.05f, 1 )] public float DriftRearGrip { get; set; } = 0.55f;

	/// <summary>
	/// Degrees. Sliding further than this on the throttle starts a drift.
	/// </summary>
	[Property, Group( "Drift" )] public float DriftEnterAngle { get; set; } = 15f;

	/// <summary>
	/// Degrees. Straighter than this for a moment and the drift ends.
	/// </summary>
	[Property, Group( "Drift" )] public float DriftExitAngle { get; set; } = 6f;

	/// <summary>
	/// Degrees. The widest a drift goes while steering: past it the car is turned back (the catch).
	/// </summary>
	[Property, Group( "Drift" )] public float DriftMaxAngle { get; set; } = 40f;

	/// <summary>
	/// Per second, how hard the catch turns the car back. Zero: no catch.
	/// </summary>
	[Property, Group( "Drift" )] public float DriftCatch { get; set; } = 5f;
}

public sealed class VehicleSteeringParams
{
	/// <summary>
	/// Steering cone at zero to slow speed.
	/// </summary>
	[Property] public float DegreesSlow { get; set; } = 50f;

	/// <summary>
	/// Steering cone at fast speed to max speed.
	/// </summary>
	[Property] public float DegreesFast { get; set; } = 18f;

	/// <summary>
	/// Steering cone at max boost speed (blends toward this after max speed).
	/// </summary>
	[Property] public float DegreesBoost { get; set; } = 11f;

	/// <summary>
	/// Steering is linear, then raised to this power to be slower at the beginning of the curve.
	/// </summary>
	[Property] public float SteeringExponent { get; set; } = 1.4f;

	/// <summary>
	/// Miles per hour.
	/// </summary>
	[Property] public float SpeedSlow { get; set; } = 14f;

	/// <summary>
	/// Miles per hour.
	/// </summary>
	[Property] public float SpeedFast { get; set; } = 20f;

	[Property] public float SteeringRateSlow { get; set; } = 4f;
	[Property] public float SteeringRateFast { get; set; } = 2f;
	[Property] public float SteeringRestRateSlow { get; set; } = 4f;
	[Property] public float SteeringRestRateFast { get; set; } = 2f;
	[Property] public float TurnThrottleReduceSlow { get; set; } = 0.01f;
	[Property] public float TurnThrottleReduceFast { get; set; } = 2f;
	[Property] public float BrakeSteeringRateFactor { get; set; } = 6f;
	[Property] public float ThrottleSteeringRestRateFactor { get; set; } = 2f;
	[Property] public float BoostSteeringRestRateFactor { get; set; } = 1.7f;
	[Property] public float BoostSteeringRateFactor { get; set; } = 1.7f;

	/// <summary>
	/// Inches per second squared, pushing the nose and tail apart while power sliding.
	/// </summary>
	[Property] public float PowerSlideAccel { get; set; } = 250f;
}

public sealed class VehicleAxleParams
{
	/// <summary>
	/// Inches.
	/// </summary>
	[Property, Group( "Wheel" )] public float WheelRadius { get; set; } = 18f;

	/// <summary>
	/// Inches. The width of the cylinder swept for the ground.
	/// </summary>
	[Property, Group( "Wheel" )] public float TyreWidth { get; set; } = 10f;

	/// <summary>
	/// Kilograms. Carried by the car, but standing on the ground rather than on the springs.
	/// </summary>
	[Property, Group( "Wheel" )] public float WheelMass { get; set; } = 100f;

	/// <summary>
	/// Tyre friction, times the ground's.
	/// </summary>
	[Property, Group( "Wheel" )] public float Friction { get; set; } = 1.337f;

	/// <summary>
	/// Tyre friction while handbrake sliding.
	/// </summary>
	[Property, Group( "Wheel" )] public float BrakeFriction { get; set; } = 0.6f;

	/// <summary>
	/// Tyre friction while power sliding.
	/// </summary>
	[Property, Group( "Wheel" )] public float SkidFriction { get; set; } = 0.2f;

	/// <summary>
	/// bongo: how far a driven tyre's grip drops from <see cref="Friction"/> toward <see cref="SkidFriction"/> while
	/// it spins under throttle, 0 to 1. Zero: this axle never spins (see <see cref="VehicleEngineParams.WheelspinThreshold"/>).
	/// </summary>
	[Property, Group( "Wheel" ), Range( 0, 1 )] public float WheelspinGripLoss { get; set; } = 0f;

	/// <summary>
	/// Drag on a rolling wheel, as a fraction of the load on it.
	/// </summary>
	[Property, Group( "Wheel" )] public float RollingResistance { get; set; } = 0.02f;

	/// <summary>
	/// How far below its rest position the wheel hangs with the spring relaxed, in inches.
	/// </summary>
	[Property, Group( "Wheel" )] public float SpringAdditionalLength { get; set; } = 8f;

	/// <summary>Maximum wheel travel above rest, in inches.</summary>
	[Property, Group( "Suspension" )] public float MaximumCompression { get; set; } = 4f;

	/// <summary>
	/// Multiple of body mass, Newtons per meter.
	/// </summary>
	[Property, Group( "Suspension" )] public float SpringConstant { get; set; } = 40f;

	/// <summary>
	/// Multiple of body mass, damping while the spring relaxes.
	/// </summary>
	[Property, Group( "Suspension" )] public float SpringDamping { get; set; } = 0.7f;

	/// <summary>
	/// Multiple of body mass, anti-roll bar stiffness between this axle's wheels.
	/// </summary>
	[Property, Group( "Suspension" )] public float StabilizerConstant { get; set; } = 10f;

	/// <summary>
	/// Multiple of body mass, damping while the spring compresses.
	/// </summary>
	[Property, Group( "Suspension" )] public float SpringDampingCompression { get; set; } = 9f;

	[Property] public float TorqueFactor { get; set; } = 0.5f;
	[Property] public float BrakeFactor { get; set; } = 0.5f;
}

/// <summary>
/// What the driver's asking for.
/// </summary>
public struct VehicleControlParams
{
	public float Throttle;
	public float Steering;
	public float Brake;
	public float Boost;
	public bool Handbrake;
	public bool HandbrakeLeft;
	public bool HandbrakeRight;
}

/// <summary>
/// What the vehicle's doing.
/// </summary>
public struct VehicleOperatingParams
{
	/// <summary>
	/// Inches per second along the body's forward axis.
	/// </summary>
	public float Speed;
	public float EngineRpm;
	public int Gear;
	public float BoostDelay;
	public int BoostTimeLeft;
	public float SkidSpeed;

	/// <summary>
	/// Degrees.
	/// </summary>
	public float SteeringAngle;
	public int WheelsInContact;
	public bool IsTorqueBoosting;
}
