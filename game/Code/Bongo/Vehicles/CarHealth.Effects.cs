using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// bongo: what a damaged car looks like, on every machine, worked out from the synced health and wreck state. Nothing
/// here is networked: smoke, fire, the burnt paint and the disabled seat are local copies made from
/// <see cref="CarHealth.Stage"/>; bullet holes and the scorch mark come from host broadcasts. All from engine assets:
/// the smoke template (as CarTyreSmoke uses), <c>prefabs/engine/ignite.prefab</c> (Prop.Ignite's fire),
/// <c>prefabs/engine/scorch.prefab</c> and the metal impact decals.
/// </summary>
public sealed partial class CarHealth
{
	private const string SmokePrefab = "templates/gameobject/particles - smoke.prefab";
	private const string FirePrefab = "/prefabs/engine/ignite.prefab";
	private const string ScorchPrefab = "/prefabs/engine/scorch.prefab";

	private static readonly string[] BulletHoleDecals =
	[
		"decals/impact/metal/decal_impact_metal_01.decal",
		"decals/impact/metal/decal_impact_metal_02.decal",
	];

	/// <summary>Bullet holes kept per car; the oldest goes when another lands.</summary>
	[Property, Group( "Effects" )] public int MaxBulletHoles { get; set; } = 24;

	[Property, Group( "Effects" )] public float BulletHoleScale { get; set; } = 1.4f;

	/// <summary>Multiplies the paint once it's a wreck: charred, not black.</summary>
	[Property, Group( "Effects" )] public Color WreckTint { get; set; } = new( 0.2f, 0.19f, 0.18f );

	/// <summary>How long the whole wreck burns after the explosion, seconds; the smoke goes on for <see cref="WreckSmokeSeconds"/>.</summary>
	[Property, Group( "Effects" )] public float WreckFireSeconds { get; set; } = 40f;

	[Property, Group( "Effects" )] public float WreckSmokeSeconds { get; set; } = 120f;

	/// <summary>Particle caps per car (the GTX 970).</summary>
	[Property, Group( "Effects" )] public int SmokeMaxParticles { get; set; } = 48;

	[Property, Group( "Effects" )] public int FireMaxParticles { get; set; } = 60;

	/// <summary>The engine-bay fire's spread (length, width, height) around the engine point, car space.</summary>
	[Property, Group( "Effects" )] public Vector3 EngineFireSize { get; set; } = new( 34f, 52f, 6f );

	private GameObject _smoke;
	private ParticleEffect _smokeEffect;
	private GameObject _engineFire;
	private GameObject _wreckFire;
	private DamageStage _shownStage = DamageStage.Healthy;
	private bool _smokeStopped;
	private bool _wreckFireOut;
	private int _shownRepairCount;

	private readonly List<GameObject> _bulletHoles = new();
	private readonly Dictionary<ModelRenderer, Color> _paint = new();
	private readonly List<BaseChair> _disabledSeats = new();

	protected override void OnUpdate()
	{
		if ( Application.IsDedicatedServer || Scene.IsEditor ) return;

		if ( _shownRepairCount != RepairCount )
		{
			_shownRepairCount = RepairCount;
			ClearBulletHoles();
		}

		var stage = Stage;
		if ( stage != _shownStage )
		{
			ShowStage( stage );
			_shownStage = stage;
		}

		if ( stage != DamageStage.Wrecked ) return;

		// the wreck burns out, then stops smoking
		if ( !_wreckFireOut && SinceWrecked > WreckFireSeconds )
		{
			_wreckFireOut = true;
			_wreckFire?.Destroy();
			_wreckFire = null;
			SetSmoke( new Color( 0.12f, 0.12f, 0.12f ), 4f );
		}

		if ( !_smokeStopped && SinceWrecked > WreckSmokeSeconds )
		{
			_smokeStopped = true;
			SetSmoke( Color.White, 0f );
		}
	}

	private void ShowStage( DamageStage stage )
	{
		var wrecked = stage == DamageStage.Wrecked;
		var burning = stage is DamageStage.Burning or DamageStage.Dying;

		// smoke: white-grey when hurt, black when burning, thick while it's about to go
		switch ( stage )
		{
			case DamageStage.Healthy:
				DestroySmoke();
				break;
			case DamageStage.Smoking:
				SetSmoke( new Color( 0.85f, 0.85f, 0.85f ), 4f );
				break;
			case DamageStage.Burning:
				SetSmoke( new Color( 0.1f, 0.1f, 0.1f ), 9f );
				break;
			case DamageStage.Dying:
				SetSmoke( new Color( 0.08f, 0.08f, 0.08f ), 14f );
				break;
			case DamageStage.Wrecked:
				_smokeStopped = SinceWrecked > WreckSmokeSeconds;
				SetSmoke( new Color( 0.08f, 0.08f, 0.08f ), _smokeStopped ? 0f : 10f );
				break;
		}

		// fire: under the bonnet while burning, all over the wreck after the blast
		if ( burning && !_engineFire.IsValid() )
			_engineFire = MakeFire( wholeCar: false );
		else if ( !burning && _engineFire.IsValid() )
		{
			_engineFire.Destroy();
			_engineFire = null;
		}

		_wreckFireOut = wrecked && SinceWrecked > WreckFireSeconds;
		if ( wrecked && !_wreckFireOut && !_wreckFire.IsValid() )
			_wreckFire = MakeFire( wholeCar: true );
		else if ( !wrecked && _wreckFire.IsValid() )
		{
			_wreckFire.Destroy();
			_wreckFire = null;
		}

		ShowWreck( wrecked );
	}

	private void SetSmoke( Color tint, float rate )
	{
		if ( rate <= 0 && !_smoke.IsValid() ) return;

		if ( !_smoke.IsValid() )
		{
			_smoke = GameObject.Clone( SmokePrefab, new CloneConfig { Parent = GameObject, Transform = new Transform( EngineLocalPosition ), StartEnabled = false } );
			_smokeEffect = _smoke.IsValid() ? _smoke.GetComponentInChildren<ParticleEffect>( true ) : null;
			if ( !_smokeEffect.IsValid() )
			{
				_smoke?.Destroy();
				_smoke = null;
				Log.Warning( $"CarHealth: couldn't load {SmokePrefab}, no engine smoke" );
				return;
			}

			_smoke.Name = "Engine Smoke";
			MakeLocal( _smoke );

			// world space, so it trails behind a moving car
			_smokeEffect.MaxParticles = SmokeMaxParticles;
			_smokeEffect.Lifetime = new ParticleFloat( 3f, 5f );

			foreach ( var renderer in _smoke.GetComponentsInChildren<ParticleSpriteRenderer>( true ) )
				renderer.Shadows = false;

			foreach ( var sphere in _smoke.GetComponentsInChildren<ParticleSphereEmitter>( true ) )
				sphere.Radius = 10f;

			_smoke.Enabled = true;
		}

		_smokeEffect.Tint = tint;
		foreach ( var emitter in _smoke.GetComponentsInChildren<ParticleEmitter>( true ) )
		{
			emitter.Rate = rate;
			emitter.Enabled = rate > 0;
		}
	}

	private void DestroySmoke()
	{
		_smoke?.Destroy();
		_smoke = null;
		_smokeEffect = null;
	}

	/// <summary>
	/// The engine's ignite fire, without its FireDamage (the host's <see cref="BurnDamagePerSecond"/> does that, once,
	/// for everyone) and capped. Engine fire swaps the model emitter for a box over the engine bay.
	/// </summary>
	private GameObject MakeFire( bool wholeCar )
	{
		var transform = wholeCar ? global::Transform.Zero : new Transform( EngineLocalPosition );
		var fire = GameObject.Clone( FirePrefab, new CloneConfig { Parent = GameObject, Transform = transform, StartEnabled = false } );
		if ( !fire.IsValid() )
		{
			Log.Warning( $"CarHealth: couldn't load {FirePrefab}, no fire" );
			return null;
		}

		fire.Name = wholeCar ? "Wreck Fire" : "Engine Fire";
		MakeLocal( fire );

		foreach ( var damage in fire.GetComponentsInChildren<FireDamage>( true ).ToList() )
			damage.Destroy();

		foreach ( var model in fire.GetComponentsInChildren<ParticleModelEmitter>( true ).ToList() )
		{
			if ( wholeCar )
			{
				model.Target = GameObject;
				continue;
			}

			var box = model.GameObject.Components.Create<ParticleBoxEmitter>();
			box.Size = EngineFireSize;
			box.Rate = model.Rate;
			box.Loop = model.Loop;
			box.Duration = model.Duration;
			model.Destroy();
		}

		foreach ( var effect in fire.GetComponentsInChildren<ParticleEffect>( true ) )
			effect.MaxParticles = Math.Min( effect.MaxParticles, FireMaxParticles );

		foreach ( var lights in fire.GetComponentsInChildren<ParticleLightRenderer>( true ) )
			lights.MaximumLights = Math.Min( lights.MaximumLights, 2 );

		fire.Enabled = true;
		return fire;
	}

	/// <summary>Effects are this machine's own copies: never sent to anyone, never saved.</summary>
	private static void MakeLocal( GameObject go )
	{
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		go.NetworkMode = NetworkMode.Never;
	}

	/// <summary>Burnt paint and a seat nobody can get into; both undone by a repair.</summary>
	private void ShowWreck( bool wrecked )
	{
		if ( wrecked )
		{
			foreach ( var renderer in GetComponentsInChildren<ModelRenderer>( true ) )
			{
				// not the people (a dead driver's body, someone's clothes) and not our own effects
				if ( renderer.GetComponentInParent<PlayerController>( true ).IsValid() || _paint.ContainsKey( renderer ) ) continue;

				_paint[renderer] = renderer.Tint;
				var tint = renderer.Tint;
				renderer.Tint = new Color( tint.r * WreckTint.r, tint.g * WreckTint.g, tint.b * WreckTint.b, tint.a );
			}

			foreach ( var seat in GetComponentsInChildren<BaseChair>( true ) )
			{
				if ( !seat.Enabled ) continue;
				seat.Enabled = false;
				_disabledSeats.Add( seat );
			}

			return;
		}

		foreach ( var (renderer, tint) in _paint )
		{
			if ( renderer.IsValid() ) renderer.Tint = tint;
		}
		_paint.Clear();

		foreach ( var seat in _disabledSeats )
		{
			if ( seat.IsValid() ) seat.Enabled = true;
		}
		_disabledSeats.Clear();
	}

	private void DestroyEffects()
	{
		DestroySmoke();
		_engineFire?.Destroy();
		_wreckFire?.Destroy();
		ClearBulletHoles();
	}

	/// <summary>
	/// A bullet hole at a hit, in car space, projected along the shot. Cosmetic, so every client makes its own and
	/// late joiners don't get old ones.
	/// </summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	private void AddBulletHole( Vector3 localPosition, Vector3 localDirection )
	{
		if ( Application.IsDedicatedServer || MaxBulletHoles <= 0 ) return;

		var definition = ResourceLibrary.Get<DecalDefinition>( Game.Random.FromArray( BulletHoleDecals ) );
		if ( definition is null ) return;

		_bulletHoles.RemoveAll( x => !x.IsValid() );
		while ( _bulletHoles.Count >= MaxBulletHoles )
		{
			_bulletHoles[0].Destroy();
			_bulletHoles.RemoveAt( 0 );
		}

		var position = WorldTransform.PointToWorld( localPosition );
		var direction = WorldTransform.NormalToWorld( localDirection ).Normal;

		// The hit is on the collision box, which can sit a little off the paint: start just outside it and
		// reach in far enough to find the panel.
		var go = new GameObject( true, "bullet hole" );
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		go.WorldPosition = position - direction * 4f;
		go.WorldRotation = Rotation.LookAt( direction );
		go.SetParent( GameObject, true );

		var decal = go.Components.Create<Decal>();
		decal.Decals = [definition];
		decal.Scale = BulletHoleScale;
		decal.Depth = 16f;

		_bulletHoles.Add( go );
	}

	private void ClearBulletHoles()
	{
		foreach ( var hole in _bulletHoles )
			hole?.Destroy();
		_bulletHoles.Clear();
	}

	/// <summary>A scorch mark on the ground under the blast, parented to whatever's there (as dynamite does).</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	private void SpawnScorch()
	{
		if ( Application.IsDedicatedServer ) return;

		var tr = Scene.Trace.Ray( new Ray( WorldPosition + Vector3.Up * 16f, Vector3.Down ), 96f )
			.IgnoreDynamic()
			.IgnoreGameObjectHierarchy( GameObject )
			.Run();

		if ( !tr.Hit ) return;

		var prefab = GameObject.GetPrefab( ScorchPrefab );
		if ( prefab is null ) return;

		var go = prefab.Clone( tr.HitPosition + tr.Normal, Rotation.LookAt( -tr.Normal, Vector3.Up ) );
		MakeLocal( go );
		go.SetParent( tr.GameObject, true );
		go.Enabled = true;
	}
}
