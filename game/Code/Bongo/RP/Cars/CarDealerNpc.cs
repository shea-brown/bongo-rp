using Bongo.RP.UI;

/// <summary>
/// bongo.game: a car dealer behind the showroom counter (<see cref="CarDealers"/>). A dressed citizen body built in code
/// on each peer (no prefab, no AI: it stands, turns its head to whoever is nearest, and opens the dealer menu when
/// pressed). The purchase itself is a host RPC on the player (<see cref="Player.RequestBuyCar"/>) that checks the
/// buyer stands at a dealer.
/// </summary>
public sealed class CarDealerNpc : Component, Component.IPressable
{
	/// <summary>A salesman's clothes, all from the engine's citizen wardrobe (used by Sandbox's own NPCs and jobs).</summary>
	static readonly string[] Outfit =
	[
		"models/citizen_clothes/body/human01.clothing",
		"models/citizen_clothes/shirt/waistcoat_and_shirt/waistcoat_and_shirt.clothing",
		"models/citizen_clothes/trousers/loosetrousers/loose_trousers.clothing",
		"models/citizen_clothes/shoes/boots/black_boots.clothing",
		"models/citizen_clothes/hair/hair_slickedback/hair_slickedback.clothing",
	];

	const float LookRange = 450f;

	/// <summary>
	/// Rockford: how far in front of a dealer the counter's front edge and its player clip are (dealers at y -650, the
	/// clip at y -752; read from the map's mesh, 2026-12-10).
	/// </summary>
	const float CounterFront = 102f;

	SkinnedModelRenderer _body;
	float _headYaw;
	float _headPitch;
	RealTimeSince _sinceGraphTry;

	/// <summary>Builds one dealer at <paramref name="where"/>, local to this peer.</summary>
	public static GameObject Build( Scene scene, Transform where )
	{
		var root = scene.CreateObject();
		root.Name = "Car dealer";
		root.NetworkMode = NetworkMode.Never;
		root.WorldTransform = where;

		// something for the use trace to hit: his body, reaching forward over the counter (a player reaches 130 units
		// from the eye, and the customer stands on the other side of it)
		var collider = root.Components.Create<BoxCollider>();
		collider.Center = new Vector3( 22f, 0f, 45f );
		collider.Scale = new Vector3( 75f, 34f, 90f );

		// ...but the counter carries a player clip (a toolsplayerclip face at y -752, from the counter top at z 40 up
		// to the ceiling, x -4848..-4048), the "invisible wall" in front of the dealers (2026-12-10). It stops the
		// use trace too, so nothing behind it could be pressed. This thin box stands just on the customer's side of it,
		// over the counter's front edge, from the counter top to above head height: looking at the dealer from the
		// counter, the trace meets it first.
		var counter = root.Components.Create<BoxCollider>();
		counter.Center = new Vector3( CounterFront + 3f, 0f, 80f );
		counter.Scale = new Vector3( 6f, 80f, 80f );

		var body = scene.CreateObject();
		body.Name = "body";
		body.NetworkMode = NetworkMode.Never;
		body.SetParent( root, false );
		body.LocalTransform = global::Transform.Zero;

		// the player's human model and graph (NpcBody), like the shopkeepers: the old citizen model had no .ag graph,
		// so none of the parameters below reached anything
		var renderer = NpcBody.Create( body );

		var dresser = body.Components.Create<Dresser>();
		dresser.BodyTarget = renderer;
		dresser.Source = Dresser.ClothingSource.Manual;
		dresser.Clothing = Outfit
			.Select( ResourceLibrary.Get<Clothing> )
			.Where( x => x is not null )
			.Select( x => new ClothingContainer.ClothingEntry( x ) )
			.ToList();
		_ = dresser.Apply();

		var npc = root.Components.Create<CarDealerNpc>();
		npc._body = renderer;
		return root;
	}

	static Player GetPlayer( IPressable.Event e ) => e.Source.IsValid() ? e.Source.GameObject.Root.GetComponent<Player>() : null;

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e ) =>
		new IPressable.Tooltip( "Car dealer", "directions_car", "Buy a car, or take out, repair or claim yours" );

	bool IPressable.CanPress( IPressable.Event e ) => GetPlayer( e ) is { } player && !player.IsDowned;

	bool IPressable.Press( IPressable.Event e )
	{
		var player = GetPlayer( e );
		if ( player.IsValid() && !player.IsProxy )
			DealerMenu.Current?.Open( WorldPosition );

		return true;
	}

	protected override void OnUpdate()
	{
		if ( !_body.IsValid() ) return;

		if ( _body.Animation.Graph is null && _sinceGraphTry >= 1f )
		{
			_sinceGraphTry = 0;
			NpcBody.EnsureGraph( _body );
		}

		var parameters = _body.Animation.Parameters;
		NpcBody.Idle( parameters );

		// turn the head (and a little of the body) to the nearest player, like he's waiting to serve them
		var eye = WorldPosition + Vector3.Up * 64f;
		var target = Scene.GetAllComponents<Player>()
			.Where( x => x.IsValid() && x.Health > 0 )
			.Select( x => x.WorldPosition + Vector3.Up * 64f )
			.Where( x => x.Distance( eye ) < LookRange )
			.OrderBy( x => x.Distance( eye ) )
			.FirstOrDefault();

		float yaw = 0f, pitch = 0f;
		if ( target != default )
		{
			var local = WorldRotation.Inverse * (target - eye);
			yaw = MathF.Atan2( local.y, local.x ).RadianToDegree().Clamp( -70f, 70f );
			pitch = -MathF.Atan2( local.z, local.WithZ( 0 ).Length ).RadianToDegree().Clamp( -30f, 30f );
		}

		var blend = 1f - MathF.Exp( -4f * Time.Delta );
		_headYaw = _headYaw.LerpTo( yaw, blend );
		_headPitch = _headPitch.LerpTo( pitch, blend );

		parameters.TrySet( "aim_head_yaw", _headYaw );
		parameters.TrySet( "aim_head_pitch", _headPitch );
		parameters.TrySet( "aim_head_weight", 1f );
		parameters.TrySet( "aim_body_yaw", _headYaw * 0.3f );
		parameters.TrySet( "aim_body_weight", 0.5f );
	}
}
