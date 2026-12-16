/// <summary>
/// A thrown poop in flight, on one machine (<see cref="HoboFx"/> spawns one on every peer from the same start and
/// velocity; none is networked). It falls along a plain ballistic arc and tumbles. The host's copy decides what it
/// hits: a player within <see cref="HoboExtras.PoopHitRadius"/> of the path (checked against the player's standing
/// column, so it doesn't depend on hitboxes being animated on a dedicated server) or anything solid; it then tells
/// everyone (<see cref="HoboFx.HostSplat"/>). Other machines' copies just vanish where they land, or when the host's
/// splat names them.
///
/// The same flight carries the Hobo's spit (<see cref="HoboProjectile.Spit"/>, the cigarette's middle-mouse loogie):
/// smaller, faster, a pale glob, its own hit radius and splat.
/// </summary>
public sealed class PoopLump : Component
{
	static readonly Dictionary<int, PoopLump> Live = new();

	/// <summary>The world trace's radius for each kind.</summary>
	const float PoopRadius = 2.5f;
	const float SpitRadius = 1f;

	/// <summary>Degrees a second a thrown poop tumbles at most, on each axis.</summary>
	const float PoopTumble = 400f;

	int _id;
	HoboProjectile _kind;
	Vector3 _velocity;
	float _gravity;
	float _lifetime;
	GameObject _thrower;
	TimeSince _age;
	bool _done;
	GameObject _visual;
	Angles _spin;

	internal void Launch( int id, HoboProjectile kind, Vector3 velocity, float gravity, float lifetime, GameObject thrower )
	{
		_id = id;
		_kind = kind;
		_velocity = velocity;
		_gravity = gravity;
		_lifetime = MathF.Max( 0.5f, lifetime );
		_thrower = thrower;
		_age = 0;
		_spin = new Angles( Game.Random.Float( -PoopTumble, PoopTumble ), Game.Random.Float( -PoopTumble, PoopTumble ), Game.Random.Float( -PoopTumble, PoopTumble ) );
		Live[id] = this;
	}

	/// <summary>Every peer: the host says this one has landed.</summary>
	internal static void Remove( int id )
	{
		if ( Live.Remove( id, out var lump ) && lump.IsValid() )
			lump.GameObject.Destroy();
	}

	protected override void OnStart()
	{
		if ( Application.IsDedicatedServer ) return;

		_visual = _kind == HoboProjectile.Spit ? BuildSpitVisual( GameObject, "spit visual" ) : BuildVisual( GameObject, "poop visual" );
		if ( _visual.IsValid() )
			_visual.LocalTransform = global::Transform.Zero;
	}

	// ---- the poop's look ----
	//
	// 2026-12-14: "This poop looks like a croissant" (three squashed spheres in a row) and "The color is ... a very
	// unhealthy poop." Now the cartoon pile: one soft tube coiled round and up in shrinking turns, ending in a little
	// tip, built once in code (no asset to compile), in a healthy mid-dark brown.

	/// <summary>The pile's brown (before <see cref="HoboExtras.PoopShade"/>). The white material lights up under bright
	/// lamps, so this is darker than it reads: 0.17, 0.10, 0.04 read near-black and 0.29, 0.18, 0.07 pale tan.</summary>
	static readonly Color PoopColor = new( 0.20f, 0.11f, 0.045f );

	/// <summary>Overall size of the pile (1: about 4.2 wide and 4.5 tall, near the old lump's 5 x 4.2 x 3.6, which
	/// the hand and the throw were tuned for).</summary>
	const float PileScale = 1f;

	/// <summary>The coil's radius at the bottom (the centre line of the tube), and the tube's own radius there.</summary>
	const float PileBaseCoilRadius = 1.35f;
	const float PileTubeRadius = 1.1f;

	/// <summary>Turns the tube makes on its way up.</summary>
	const float PileTurns = 2.1f;

	/// <summary>The coil's radius at the top, as a share of the bottom's (the turns shrink towards the middle).</summary>
	const float PileTopCoil = 0.12f;

	/// <summary>The tube's radius at the top of the coil, as a share of the bottom's.</summary>
	const float PileTopTube = 0.5f;

	/// <summary>Each turn sits this many tube radii above the one under it (under 2, so the turns squash together).</summary>
	const float PileRise = 1.6f;

	/// <summary>The tip: how far it rises above the top of the coil, and how far it leans on round the way the coil turns.</summary>
	const float PileTipHeight = 0.8f;
	const float PileTipLean = 0.4f;

	/// <summary>Mesh detail: points round the tube, steps along the coil and the tip, steps that round off the start.</summary>
	const int PileSides = 12;
	const int PileCoilSteps = 110;
	const int PileTipSteps = 12;
	const int PileCapSteps = 6;

	static Model _pile;

	/// <summary>The pile's mesh, centred on its bounds, Z up.</summary>
	internal static Model Pile => _pile ??= BuildPile();

	/// <summary>The brown pile, never networked: the thrown one and the one in the hand.</summary>
	internal static GameObject BuildVisual( GameObject parent, string name )
	{
		var visual = parent.Scene.CreateObject( false );
		visual.Name = name;
		visual.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		visual.NetworkMode = NetworkMode.Never;
		visual.SetParent( parent, false );

		var pile = Pile;
		var shade = Math.Clamp( HoboExtras.PoopShade, 0.1f, 3f );
		var tint = new Color( PoopColor.r * shade, PoopColor.g * shade, PoopColor.b * shade );
		if ( pile is not null )
		{
			var renderer = HoboExtras.AddShape( visual, "pile", pile, Vector3.Zero, pile.Bounds.Size, tint );
			// AddShape puts the plain white material on every shape; the pile wears the mud instead
			if ( renderer.IsValid() && MudMaterial() is { } mud )
				renderer.MaterialOverride = mud;
		}

		visual.Enabled = true;
		return visual;
	}

	/// <summary>
	/// A tube swept along a coil that shrinks as it climbs, then up into the tip; rounded at the start, pointed at the
	/// tip. Both windings are written, so it draws whichever way the engine culls (it's a few thousand triangles).
	/// </summary>
	static Model BuildPile()
	{
		var path = new List<Vector3>();
		var radii = new List<float>();

		var totalAngle = PileTurns * MathF.PI * 2f;
		var step = totalAngle / PileCoilSteps;
		var z = 0f;
		for ( var i = 0; i <= PileCoilSteps; i++ )
		{
			var t = i / (float)PileCoilSteps;
			var angle = t * totalAngle;
			var coil = PileBaseCoilRadius * MathX.Lerp( 1f, PileTopCoil, t );
			var tube = PileTubeRadius * MathX.Lerp( 1f, PileTopTube, t );

			// the start rounds off like the end of a sausage
			if ( i < PileCapSteps )
			{
				var c = i / (float)PileCapSteps;
				tube *= MathF.Sqrt( MathF.Max( 0f, 1f - (1f - c) * (1f - c) ) );
			}

			if ( i > 0 )
				z += PileTubeRadius * MathX.Lerp( 1f, PileTopTube, t ) * PileRise * step / (MathF.PI * 2f);

			path.Add( new Vector3( MathF.Cos( angle ) * coil, MathF.Sin( angle ) * coil, z ) );
			radii.Add( tube );
		}

		// the tip: up from the end of the coil, leaning on round the way it was going, narrowing to a soft point
		var end = path[^1];
		var along = (path[^1] - path[^2]).WithZ( 0f ).Normal;
		var endTube = radii[^1];
		for ( var k = 1; k <= PileTipSteps; k++ )
		{
			var s = k / (float)PileTipSteps;
			path.Add( end + along * (PileTipLean * MathF.Sin( s * MathF.PI * 0.5f )) + Vector3.Up * (PileTipHeight * s) );
			radii.Add( endTube * MathF.Pow( MathF.Max( 0f, MathF.Cos( s * MathF.PI * 0.5f ) ), 0.8f ) );
		}

		var count = path.Count;
		var ring = PileSides + 1;
		var verts = new List<Vertex>( count * ring );
		var indices = new List<int>( (count - 1) * PileSides * 12 );

		var normal = Vector3.Zero;
		var mins = new Vector3( float.MaxValue );
		var maxs = new Vector3( float.MinValue );

		for ( var i = 0; i < count; i++ )
		{
			var prev = path[Math.Max( 0, i - 1 )];
			var next = path[Math.Min( count - 1, i + 1 )];
			var tangent = (next - prev).Normal;

			// a frame carried along the path without twisting (parallel transport)
			if ( i == 0 )
				normal = Vector3.Cross( tangent, Vector3.Up ).Normal;
			else
				normal = (normal - tangent * Vector3.Dot( normal, tangent )).Normal;
			var binormal = Vector3.Cross( tangent, normal ).Normal;

			// the surface tilts where the tube narrows or swells, so the rounded ends shade as round
			var span = MathF.Max( 0.001f, (next - prev).Length );
			var slope = Math.Clamp( (radii[Math.Min( count - 1, i + 1 )] - radii[Math.Max( 0, i - 1 )]) / span, -4f, 4f );

			for ( var j = 0; j <= PileSides; j++ )
			{
				var a = j / (float)PileSides * MathF.PI * 2f;
				var dir = normal * MathF.Cos( a ) + binormal * MathF.Sin( a );
				var position = (path[i] + dir * radii[i]) * PileScale;
				var surface = (dir - tangent * slope).Normal;
				verts.Add( new Vertex( position, surface, new Vector4( tangent.x, tangent.y, tangent.z, 1f ), new Vector2( i / (float)(count - 1) * MudRepeat, j / (float)PileSides ) ) );
				mins = mins.ComponentMin( position );
				maxs = maxs.ComponentMax( position );
			}
		}

		for ( var i = 0; i < count - 1; i++ )
		{
			for ( var j = 0; j < PileSides; j++ )
			{
				var a = i * ring + j;
				var b = a + 1;
				var c = a + ring;
				var d = c + 1;
				indices.AddRange( new[] { a, c, b, b, c, d } );
				indices.AddRange( new[] { a, b, c, b, d, c } );
			}
		}

		// centred on its bounds, so it sits in the hand and flies about its middle
		var centre = (mins + maxs) * 0.5f;
		for ( var i = 0; i < verts.Count; i++ )
		{
			var v = verts[i];
			v.Position -= centre;
			verts[i] = v;
		}

		var material = MudMaterial() ?? Material.Load( "materials/dev/primary_white.vmat" );
		var mesh = new Mesh( material );
		mesh.CreateVertexBuffer( verts.Count, Vertex.Layout, verts );
		mesh.CreateIndexBuffer( indices.Count, indices );
		mesh.Bounds = new BBox( mins - centre, maxs - centre );
		return Model.Builder.AddMesh( mesh ).Create();
	}

	// ---- mud ----
	//
	// 2026-12-14: "give it a little bit more of a realistic texture ... a dirt or like mud texture". A tileable
	// mottled texture (tools/make_poop_mud.py) on the lit complex shader, as an asset: a texture made at runtime came out
	// as the engine's missing-texture checkerboard. The brown still comes from the renderer's tint, so
	// bongo.hobo.poop_shade keeps working. The coils shading each other is part of the look.

	public const string MudMaterialPath = "bongo/rp/materials/hobo/poop_mud.vmat";

	/// <summary>How many times the mud texture repeats along the whole coil (it's long and thin, so it would stretch).</summary>
	const float MudRepeat = 3f;

	static Material _mud;

	static Material MudMaterial()
	{
		if ( _mud is not null ) return _mud;
		if ( Application.IsDedicatedServer ) return null;

		var material = Material.Load( MudMaterialPath );
		if ( material is null || material.IsError ) return null;
		return _mud = material;
	}

	// ---- the spit's look ----

	/// <summary>The loogie: pale yellow-green, a wet white glint, a smaller drop trailing it.</summary>
	static readonly Color SpitColor = new( 0.80f, 0.84f, 0.56f );
	static readonly Color SpitGlintColor = new( 0.96f, 0.97f, 0.92f );

	/// <summary>The glob's size (long along its flight, then across), the glint's, and the trailing drop's.</summary>
	static readonly Vector3 SpitGlobSize = new( 1.5f, 1.0f, 0.95f );
	static readonly Vector3 SpitGlintSize = new( 0.45f, 0.35f, 0.3f );
	static readonly Vector3 SpitDropSize = new( 0.55f, 0.5f, 0.5f );

	/// <summary>A small pale glob, never networked. Its X points along its flight (<see cref="OnUpdate"/>).</summary>
	internal static GameObject BuildSpitVisual( GameObject parent, string name )
	{
		var visual = parent.Scene.CreateObject( false );
		visual.Name = name;
		visual.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		visual.NetworkMode = NetworkMode.Never;
		visual.SetParent( parent, false );

		var sphere = HoboExtras.Sphere;
		HoboExtras.AddShape( visual, "glob", sphere, Vector3.Zero, SpitGlobSize, SpitColor );
		HoboExtras.AddShape( visual, "glint", sphere, new Vector3( 0.35f, 0.2f, 0.3f ), SpitGlintSize, SpitGlintColor );
		HoboExtras.AddShape( visual, "drop", sphere, new Vector3( -1.3f, 0f, 0f ), SpitDropSize, SpitColor );
		visual.Enabled = true;
		return visual;
	}

	protected override void OnDestroy()
	{
		if ( Live.TryGetValue( _id, out var lump ) && lump == this )
			Live.Remove( _id );
	}

	protected override void OnUpdate()
	{
		if ( !_visual.IsValid() || _done ) return;

		// the poop tumbles; the spit stretches out along its flight
		if ( _kind == HoboProjectile.Spit )
		{
			if ( _velocity.LengthSquared > 1f )
				_visual.WorldRotation = Rotation.LookAt( _velocity.Normal );
		}
		else
			_visual.LocalRotation = (_spin * _age.Relative).ToRotation();
	}

	protected override void OnFixedUpdate()
	{
		if ( _done ) return;

		if ( _age > _lifetime || WorldPosition.z < -16384f )
		{
			GameObject.Destroy();
			return;
		}

		var dt = Time.Delta;
		if ( dt <= 0f ) return;

		var start = WorldPosition;
		var gravityStep = Vector3.Down * (_gravity * dt);
		var end = start + (_velocity + gravityStep * 0.5f) * dt;
		_velocity += gravityStep;

		var throwerRoot = _thrower.IsValid() ? _thrower.Root : null;
		var trace = Scene.Trace.Ray( start, end ).Radius( _kind == HoboProjectile.Spit ? SpitRadius : PoopRadius )
			.WithoutTags( "player", "playercontroller", "trigger", "ragdoll", "projectile" );
		if ( throwerRoot.IsValid() )
			trace = trace.IgnoreGameObjectHierarchy( throwerRoot );
		trace = trace.IgnoreGameObjectHierarchy( GameObject );

		var tr = trace.Run();
		var worldFraction = tr.Hit ? tr.Fraction : 1f;

		// the host decides; everyone else only stops at the world and waits for the host's word about players
		if ( Networking.IsHost && FindPlayerHit( start, end, worldFraction, throwerRoot, out var victim, out var at ) )
		{
			Land( at, (start - end).Normal, victim );
			return;
		}

		if ( tr.Hit )
		{
			Land( tr.HitPosition, tr.Normal, null, tr.GameObject );
			return;
		}

		WorldPosition = end;
	}

	void Land( Vector3 position, Vector3 normal, Player victim, GameObject hitObject = null )
	{
		_done = true;
		WorldPosition = position;

		if ( Networking.IsHost )
		{
			// only stain what stays put: a decal doesn't follow a prop or a car
			var stain = !victim.IsValid() && (!hitObject.IsValid() || hitObject.GetComponentInParent<Rigidbody>() is null);
			var thrower = _thrower.IsValid() ? _thrower.GetComponent<Player>() : null;
			HoboFx.HostSplat( _id, _kind, position, normal, victim, thrower, stain );
		}

		GameObject.Destroy();
	}

	/// <summary>
	/// Host: the first living player (not the thrower) whose standing column the path passes within
	/// <see cref="HoboExtras.PoopHitRadius"/> (<see cref="HoboExtras.SpitHitRadius"/> for spit) of, before the world stops it.
	/// </summary>
	bool FindPlayerHit( Vector3 start, Vector3 end, float worldFraction, GameObject throwerRoot, out Player victim, out Vector3 at )
	{
		victim = null;
		at = default;

		var radius = _kind == HoboProjectile.Spit ? HoboExtras.SpitHitRadius : HoboExtras.PoopHitRadius;
		var best = worldFraction + 0.0001f;
		const int Steps = 4;

		foreach ( var player in Scene.GetAll<Player>() )
		{
			if ( !player.IsValid() || player.Health <= 0f ) continue;
			if ( throwerRoot.IsValid() && player.GameObject.Root == throwerRoot ) continue;

			var feet = player.WorldPosition;
			var top = player.Controller.IsValid() && player.Controller.IsDucking ? 50f : 74f;

			for ( var s = 0; s <= Steps; s++ )
			{
				var f = (float)s / Steps;
				if ( f >= best ) break;

				var p = Vector3.Lerp( start, end, f );
				if ( p.z < feet.z - 4f || p.z > feet.z + top ) continue;
				if ( (p - feet).WithZ( 0 ).Length > radius ) continue;

				best = f;
				victim = player;
				at = p;
				break;
			}
		}

		return victim.IsValid();
	}
}

/// <summary>What a <see cref="PoopLump"/> is carrying (sent as an int in <see cref="HoboFx"/>'s RPCs).</summary>
public enum HoboProjectile
{
	Poop = 0,
	Spit = 1,
}
