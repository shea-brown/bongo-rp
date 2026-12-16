using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// Tyre smoke for every <see cref="FourWheelVehicle"/>: from a spinning tyre (burnouts, donuts, a hard launch) and
/// from sliding ones (handbrake turns, power slides). Purely cosmetic and per machine: it reads what the host already
/// syncs - <see cref="FourWheelVehicle.WheelspinSlip"/> per wheel and <see cref="FourWheelVehicle.SkidSpeed"/> - and
/// emits from one world-space particle effect per car, a copy of the engine's own smoke template with its emitter
/// switched off, capped at <see cref="MaxParticles"/> (the GTX 970).
/// </summary>
public sealed class CarTyreSmoke : GameObjectSystem<CarTyreSmoke>
{
	/// <summary>
	/// The engine's smoke particle template (core/templates/gameobject).
	/// </summary>
	private const string SmokePrefab = "templates/gameobject/particles - smoke.prefab";

	/// <summary>
	/// Puffs per second from one tyre at full smoke.
	/// </summary>
	private const float PuffsPerSecond = 28f;

	/// <summary>
	/// At most this many puffs alive per car, and each lasts this long (seconds).
	/// </summary>
	private const int MaxParticles = 140;
	private const float PuffLifetime = 2.2f;

	/// <summary>
	/// Tyre slip (in/s) where the smoke starts, and where it's full.
	/// </summary>
	private const float SpinSmokeStart = 120f;
	private const float SpinSmokeFull = 450f;

	/// <summary>
	/// Sideways slide (in/s, <see cref="FourWheelVehicle.SkidSpeed"/>) where slide smoke starts, and where it's full.
	/// </summary>
	private const float SlideSmokeStart = 250f;
	private const float SlideSmokeFull = 700f;

	/// <summary>
	/// No smoke for cars further from the camera than this, inches.
	/// </summary>
	private const float MaxDistance = 4000f;

	private sealed class CarSmoke
	{
		public GameObject Object;
		public ParticleEffect Effect;
		public readonly float[] Owed = new float[FourWheelVehicle.WheelCount];
	}

	private readonly Dictionary<FourWheelVehicle, CarSmoke> _cars = new();
	private bool _failed;

	public CarTyreSmoke( Scene scene ) : base( scene )
	{
		if ( Application.IsHeadless || Application.IsDedicatedServer )
			return;

		Listen( Stage.FinishUpdate, 0, Tick, "CarTyreSmoke" );
	}

	private void Tick()
	{
		if ( Scene.IsEditor ) return;

		// forget cars that are gone (their smoke went with them, it's a child)
		foreach ( var gone in _cars.Keys.Where( v => !v.IsValid() ).ToList() )
			_cars.Remove( gone );

		var camera = Scene.Camera;
		var dt = Time.Delta;
		if ( dt <= 0 ) return;

		foreach ( var vehicle in Scene.GetAll<FourWheelVehicle>() )
		{
			if ( !vehicle.IsValid() || !vehicle.Active ) continue;
			if ( camera.IsValid() && camera.WorldPosition.Distance( vehicle.WorldPosition ) > MaxDistance ) continue;

			UpdateCar( vehicle, dt );
		}
	}

	private void UpdateCar( FourWheelVehicle vehicle, float dt )
	{
		// the slide that isn't just the spin (SkidSpeed is the fastest of both)
		var slip = vehicle.WheelspinSlip;
		var maxSlip = MathF.Max( MathF.Max( MathF.Abs( slip.x ), MathF.Abs( slip.y ) ), MathF.Max( MathF.Abs( slip.z ), MathF.Abs( slip.w ) ) );
		var slide = vehicle.SkidSpeed > maxSlip + 1f ? vehicle.SkidSpeed : 0f;
		var slideAmount = VehicleMath.RemapValClamped( slide, SlideSmokeStart, SlideSmokeFull, 0, 1 );

		var scale = MathF.Max( MathF.Abs( vehicle.WorldScale.z ), 0.001f );
		_cars.TryGetValue( vehicle, out var smoke );

		for ( int i = 0; i < FourWheelVehicle.WheelCount; i++ )
		{
			var axle = i < 2 ? vehicle.FrontAxle : vehicle.RearAxle;

			// on the ground: the synced suspension isn't hanging at full stretch
			var onGround = vehicle.HasSuspensionState && vehicle.SuspensionTravel[i] < (axle.SpringAdditionalLength - 0.5f) * scale;
			var spinAmount = VehicleMath.RemapValClamped( MathF.Abs( slip[i] ), SpinSmokeStart, SpinSmokeFull, 0, 1 );
			var amount = onGround && vehicle.IsEngineOn ? MathF.Max( spinAmount, slideAmount ) : 0f;

			if ( amount <= 0 )
			{
				if ( smoke is not null ) smoke.Owed[i] = 0;
				continue;
			}

			if ( smoke is null || !smoke.Effect.IsValid() )
				smoke = GetSmoke( vehicle );

			if ( smoke is null ) return;

			smoke.Owed[i] += amount * PuffsPerSecond * dt;
			var radius = axle.WheelRadius * scale;
			var contact = vehicle.WheelPosition( i ) + vehicle.WorldRotation.Down * (radius * 0.8f);

			// thrown back off a spinning tyre, the way it spins
			var thrown = -vehicle.WorldRotation.Forward * (MathF.Sign( slip[i] ) * 60f * spinAmount);

			while ( smoke.Owed[i] >= 1f )
			{
				smoke.Owed[i] -= 1f;
				if ( smoke.Effect.ParticleCount >= MaxParticles ) continue;

				var p = smoke.Effect.Emit( contact + Vector3.Random * (radius * 0.3f), Random.Shared.Float() );
				p.Velocity = thrown + Vector3.Random * 25f + Vector3.Up * 20f;

				if ( scale != 1f )
				{
					p.StartScale *= scale;
					p.Size *= scale;
				}
			}
		}
	}

	/// <summary>
	/// The car's smoke effect, made the first time it smokes. Null if the engine's template can't be had.
	/// </summary>
	private CarSmoke GetSmoke( FourWheelVehicle vehicle )
	{
		if ( _cars.TryGetValue( vehicle, out var smoke ) )
		{
			if ( smoke.Effect.IsValid() ) return smoke;
			_cars.Remove( vehicle );
		}

		if ( _failed ) return null;

		var fx = GameObject.Clone( SmokePrefab, new CloneConfig { Transform = global::Transform.Zero, Parent = vehicle.GameObject, StartEnabled = false } );
		var effect = fx.IsValid() ? fx.GetComponentInChildren<ParticleEffect>( true ) : null;
		if ( !effect.IsValid() )
		{
			_failed = true;
			fx?.Destroy();
			Log.Warning( $"CarTyreSmoke: couldn't load {SmokePrefab}, no tyre smoke" );
			return null;
		}

		fx.Name = "Tyre Smoke";
		fx.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;

		// we emit by hand, at the tyres
		foreach ( var emitter in fx.GetComponentsInChildren<ParticleEmitter>( true ) )
			emitter.Enabled = false;

		// shadows from a cloud of sprites cost more than the 970 can spare
		foreach ( var renderer in fx.GetComponentsInChildren<ParticleSpriteRenderer>( true ) )
			renderer.Shadows = false;

		effect.MaxParticles = MaxParticles;
		effect.Lifetime = PuffLifetime;

		fx.Enabled = true;

		smoke = new CarSmoke { Object = fx, Effect = effect };
		_cars[vehicle] = smoke;
		return smoke;
	}
}
