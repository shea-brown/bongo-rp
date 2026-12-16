using System.Linq;
using Sandbox;

/// <summary>
/// bongo: a car's health bar, the GMod simfphys way (docs/research-2026-12-03-car-damage.md, section 5). Crashes,
/// bullets, melee and explosions wear it down; below <see cref="SmokeFraction"/> the engine smokes, below
/// <see cref="FireFraction"/> it burns (black smoke, fire, less power, and the fire keeps eating health), and at
/// zero it explodes after <see cref="ExplodeDelay"/> and stays as a burnt-out wreck until it's removed or
/// <see cref="Repair"/>ed.
///
/// The host decides everything and syncs <see cref="Health"/> and <see cref="IsWrecked"/>; every client draws the
/// smoke, fire, darkened paint and bullet holes from that (CarHealth.Effects.cs). Works on any car with a
/// <see cref="FourWheelVehicle"/>: crash speed comes from its <see cref="FourWheelVehicle.Impacted"/> event, the
/// same measurement that hurts the driver.
/// </summary>
[Title( "Car Health" ), Category( "Vehicles" ), Icon( "car_crash" )]
public sealed partial class CarHealth : Component, Component.IDamageable
{
	public enum DamageStage
	{
		Healthy,
		Smoking,
		Burning,
		/// <summary>No health left, about to explode.</summary>
		Dying,
		Wrecked,
	}

	[Property, Group( "Health" )] public float MaxHealth { get; set; } = 1000f;

	/// <summary>Health fraction below which the engine smokes (white-grey).</summary>
	[Property, Group( "Health" ), Range( 0, 1 )] public float SmokeFraction { get; set; } = 0.6f;

	/// <summary>Health fraction below which the engine burns: black smoke, fire, less power, and slowly dying.</summary>
	[Property, Group( "Health" ), Range( 0, 1 )] public float FireFraction { get; set; } = 0.3f;

	/// <summary>Health a burning engine loses each second, so an untended fire ends in an explosion. 0 keeps it burning forever.</summary>
	[Property, Group( "Health" )] public float BurnDamagePerSecond { get; set; } = 5f;

	/// <summary>Engine power while burning, as a fraction of the car's tuned power.</summary>
	[Property, Group( "Health" ), Range( 0, 1 )] public float BurningPowerScale { get; set; } = 0.6f;

	/// <summary>Crash speed (closing speed, inches a second) below which the car takes no damage. 350 is about 20 mph.</summary>
	[Property, Group( "Damage" )] public float ImpactMinSpeed { get; set; } = 350f;

	/// <summary>Damage per inch a second of crash speed above <see cref="ImpactMinSpeed"/>: 0.3 makes a 60 mph crash about 210.</summary>
	[Property, Group( "Damage" )] public float ImpactDamagePerSpeed { get; set; } = 0.3f;

	[Property, Group( "Damage" )] public float BulletDamageScale { get; set; } = 1f;
	[Property, Group( "Damage" )] public float MeleeDamageScale { get; set; } = 0.5f;
	[Property, Group( "Damage" )] public float ExplosionDamageScale { get; set; } = 3f;

	/// <summary>Fire, the context menu's break, anything else.</summary>
	[Property, Group( "Damage" )] public float OtherDamageScale { get; set; } = 1f;

	/// <summary>Seconds between reaching zero health and exploding.</summary>
	[Property, Group( "Explosion" )] public float ExplodeDelay { get; set; } = 4f;

	[Property, Group( "Explosion" )] public float ExplosionRadius { get; set; } = 320f;
	[Property, Group( "Explosion" )] public float ExplosionDamage { get; set; } = 140f;
	[Property, Group( "Explosion" )] public float ExplosionForce { get; set; } = 2f;

	/// <summary>Dealt to whoever is still in a seat when it blows. Enough to kill.</summary>
	[Property, Group( "Explosion" )] public float OccupantBlastDamage { get; set; } = 1000f;

	/// <summary>Upward kick the wreck gets from its own explosion, inches a second.</summary>
	[Property, Group( "Explosion" )] public float WreckLaunchSpeed { get; set; } = 220f;

	/// <summary>
	/// Where smoke, fire and the explosion come from: the engine. Empty puts it over the front of the model.
	/// </summary>
	[Property, Group( "Effects" )] public GameObject EnginePoint { get; set; }

	/// <summary>Current health, synced from the host. Set through <see cref="Repair"/> or damage, not directly.</summary>
	[Sync( SyncFlags.FromHost )] public float Health { get; set; } = 1000f;

	/// <summary>Exploded: a burnt-out shell nobody can drive.</summary>
	[Sync( SyncFlags.FromHost )] public bool IsWrecked { get; private set; }

	[Sync( SyncFlags.FromHost )] public TimeSince SinceWrecked { get; private set; }

	/// <summary>Bumped on every repair, so clients clear bullet holes (they aren't synced, just broadcast).</summary>
	[Sync( SyncFlags.FromHost )] public int RepairCount { get; private set; }

	public float Fraction => MaxHealth > 0 ? Math.Clamp( Health / MaxHealth, 0f, 1f ) : 0f;

	/// <summary>Host: whoever last damaged it (bullets, melee, explosions), or null. The insurance bills them for a wreck.</summary>
	public GameObject LastAttacker => _lastAttacker;

	public DamageStage Stage => IsWrecked ? DamageStage.Wrecked
		: Health <= 0 ? DamageStage.Dying
		: Fraction < FireFraction ? DamageStage.Burning
		: Fraction < SmokeFraction ? DamageStage.Smoking
		: DamageStage.Healthy;

	private FourWheelVehicle _vehicle;
	private GameObject _lastAttacker;
	private TimeSince _sinceDead;
	private TimeSince _sinceImpact = 1f;
	private float _burnPending;

	private float _appliedPowerScale = 1f;
	private float _basePower;

	protected override void OnStart()
	{
		_vehicle = GetComponent<FourWheelVehicle>();

		// Bullets and crashes only reach the first IDamageable on the object (GetComponentInParent), and a Prop with
		// no health swallows them. Put ourselves first; the prefab should already list us first.
		for ( var i = 0; i < 64; i++ )
		{
			var first = Components.GetAll<Component.IDamageable>( FindMode.InSelf ).FirstOrDefault();
			if ( first is null || ReferenceEquals( first, this ) ) break;
			Components.Move( this, -1 );
		}

		if ( _vehicle.IsValid() )
			_vehicle.Impacted += OnImpacted;

		if ( Networking.IsHost && !IsWrecked )
			Health = MaxHealth;
	}

	protected override void OnDestroy()
	{
		if ( _vehicle.IsValid() )
			_vehicle.Impacted -= OnImpacted;

		DestroyEffects();
	}

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost ) return;

		if ( IsWrecked )
		{
			// something healed it through IDamageable.Health; only Repair brings a wreck back
			if ( Health != 0 ) Health = 0;
		}
		else if ( Health <= 0 )
		{
			if ( _sinceDead >= ExplodeDelay )
				Explode();
		}
		else if ( Fraction < FireFraction && BurnDamagePerSecond > 0 )
		{
			// in whole points, so the synced value doesn't change every tick
			_burnPending += BurnDamagePerSecond * Time.Delta;
			if ( _burnPending >= 1f )
			{
				var amount = MathF.Floor( _burnPending );
				_burnPending -= amount;
				TakeDamage( amount, null );
			}
		}

		UpdateEnginePower();
	}

	/// <summary>
	/// Crashes into the world, props and other cars, on the host. Speed is the closing speed in inches a second,
	/// the same figure that hurts the driver (FourWheelVehicle.ImpactDamage.cs).
	/// </summary>
	private void OnImpacted( float speed, Vector3 position )
	{
		if ( !Networking.IsHost || ImpactDamagePerSpeed <= 0 || speed <= ImpactMinSpeed ) return;

		// one crash can report several contacts
		if ( _sinceImpact < 0.2f ) return;
		_sinceImpact = 0;

		TakeDamage( (speed - ImpactMinSpeed) * ImpactDamagePerSpeed, null );
	}

	void Component.IDamageable.OnDamage( in DamageInfo damage )
	{
		if ( !Networking.IsHost || IsWrecked || Health <= 0 || damage.Damage <= 0 ) return;

		var tags = damage.Tags;

		// The engine's Rigidbody impact damage: we already measure crashes from FourWheelVehicle.Impacted
		if ( tags.Has( DamageTags.Impact ) ) return;

		var explosion = tags.Has( DamageTags.Explosion );
		var melee = tags.Has( DamageTags.Melee );
		var bullet = tags.Has( DamageTags.Bullet ) || tags.Has( "buckshot" )
			|| (!explosion && !melee && damage.Weapon.IsValid() && damage.Origin != Vector3.Zero);

		var scale = explosion ? ExplosionDamageScale : melee ? MeleeDamageScale : bullet ? BulletDamageScale : OtherDamageScale;

		if ( bullet && damage.Position != Vector3.Zero )
		{
			var direction = damage.Origin != Vector3.Zero ? (damage.Position - damage.Origin).Normal : (WorldPosition - damage.Position).Normal;
			AddBulletHole( WorldTransform.PointToLocal( damage.Position ), WorldTransform.NormalToLocal( direction ) );
		}

		TakeDamage( damage.Damage * scale, damage.Attacker );
	}

	/// <summary>
	/// Take health off, on the host. Damage comes in through <see cref="Component.IDamageable.OnDamage"/> and crashes;
	/// call this for anything else (a game rule, a tow truck that drops it).
	/// </summary>
	public void TakeDamage( float amount, GameObject attacker )
	{
		if ( !Networking.IsHost || IsWrecked || Health <= 0 || amount <= 0 ) return;

		if ( attacker.IsValid() )
			_lastAttacker = attacker;

		Health = MathF.Max( 0, Health - amount );

		if ( Health <= 0 )
			_sinceDead = 0;
	}

	/// <summary>
	/// Host only: give back <paramref name="amount"/> health, everything by default. Brings a wreck back too: the
	/// paint, seat, smoke, fire and bullet holes all reset from the synced state. For the mechanic and tow jobs and
	/// admins; there's deliberately no client RPC, so a game rule decides who may repair.
	/// </summary>
	public void Repair( float amount = float.PositiveInfinity )
	{
		if ( !Networking.IsHost || amount <= 0 ) return;

		var from = IsWrecked ? 0f : MathF.Max( 0, Health );
		var to = MathF.Min( MaxHealth, from + amount );
		if ( to <= 0 ) return;

		Health = to;
		IsWrecked = false;
		_burnPending = 0;
		RepairCount++;
		UpdateEnginePower();
	}

	private void Explode()
	{
		IsWrecked = true;
		SinceWrecked = 0;
		Health = 0;

		var position = EngineWorldPosition;
		var attacker = _lastAttacker.IsValid() ? _lastAttacker : GameObject;

		// whoever's still inside goes with it
		foreach ( var seat in GetComponentsInChildren<BaseChair>( true ) )
		{
			var occupant = seat.GetOccupant();
			if ( !occupant.IsValid() ) continue;

			var blast = new DamageInfo( OccupantBlastDamage, attacker, GameObject ) { Position = position, Origin = position };
			blast.Tags.Add( DamageTags.Explosion );
			occupant.GetComponent<Component.IDamageable>()?.OnDamage( blast );

			// survived it (god mode, a no-PvP rule): out you get, the seat's about to be disabled
			if ( occupant.IsValid() && seat.GetOccupant() == occupant && occupant.GetComponent<Player>() is { Health: > 0 } )
				seat.Eject( occupant );
		}

		Explosion.Spawn( new ExplosionEvent
		{
			Source = GameObject,
			Attacker = attacker,
			Position = position,
			Rotation = WorldRotation,
			Radius = ExplosionRadius,
			Damage = ExplosionDamage,
			ForceScale = ExplosionForce,
		} );

		if ( GetComponent<Rigidbody>() is { } body && body.IsValid() )
		{
			body.Velocity += Vector3.Up * WreckLaunchSpeed;
			body.AngularVelocity += Vector3.Random * 1.5f;
		}

		// lights out (their state is synced from the host, so this reaches everyone)
		if ( GetComponent<VehicleLights>() is { } lights && lights.IsValid() )
			lights.Mode = VehicleLights.HeadlightMode.Off;

		if ( GetComponent<EmergencyLights>() is { } emergency && emergency.IsValid() )
		{
			emergency.LightsOn = false;
			emergency.SirenOn = false;
		}

		SpawnScorch();
		UpdateEnginePower();
	}

	/// <summary>
	/// Less power while burning, none once dead. Writes the car's live tuning (read every tick by the drivetrain)
	/// and puts the tuned figure back afterwards, unless someone retuned it in between.
	/// </summary>
	private void UpdateEnginePower()
	{
		if ( !_vehicle.IsValid() ) return;

		var stage = Stage;
		var scale = stage is DamageStage.Wrecked or DamageStage.Dying ? 0f
			: stage == DamageStage.Burning ? BurningPowerScale
			: 1f;

		if ( scale == _appliedPowerScale ) return;

		var engine = _vehicle.Engine;
		if ( _appliedPowerScale == 1f )
			_basePower = engine.Horsepower;
		else if ( MathF.Abs( engine.Horsepower - _basePower * _appliedPowerScale ) > 0.01f )
			_basePower = engine.Horsepower / MathF.Max( _appliedPowerScale, 0.01f ); // retuned while damaged

		engine.Horsepower = _basePower * scale;
		_appliedPowerScale = scale;
	}

	/// <summary>The engine, in world space: <see cref="EnginePoint"/>, or over the front of the model.</summary>
	public Vector3 EngineWorldPosition => EnginePoint.IsValid() ? EnginePoint.WorldPosition : WorldTransform.PointToWorld( EngineLocalPosition );

	private Vector3 EngineLocalPosition
	{
		get
		{
			if ( EnginePoint.IsValid() )
				return WorldTransform.PointToLocal( EnginePoint.WorldPosition );

			var renderer = GetComponent<ModelRenderer>();
			if ( renderer?.Model is not { } model ) return Vector3.Up * 40f;

			// front-engined: two thirds of the way to the front bumper, near the top of the bonnet
			var bounds = model.Bounds;
			return new Vector3( bounds.Maxs.x * 0.62f, bounds.Center.y, bounds.Mins.z + bounds.Size.z * 0.75f );
		}
	}
}
