using Bongo.RP.UI;

/// <summary>
/// bongo.game: the desk NPC of a motor pool (<see cref="MotorPoolSystem"/>), built like the car dealers
/// (<see cref="CarDealerNpc"/>): a dressed citizen body made in code on each peer, never networked, no AI. It stands
/// where the map's rules put it, turns its head to whoever is nearest and opens the motor pool menu when pressed. The
/// requests themselves are host RPCs on the player (<see cref="Player.RequestMotorPoolTake"/>) that check the player
/// stands by the NPC.
/// </summary>
public sealed class MotorPoolNpc : Component, Component.IPressable
{
	/// <summary>On the NPC's objects, so the system's floor trace never lands on an NPC.</summary>
	public const string Tag = "motorpool_npc";

	/// <summary>Clothes when the pool lists none: a plain shirt and trousers, from the engine's citizen wardrobe.</summary>
	static readonly string[] DefaultOutfit =
	[
		"models/citizen_clothes/shirt/longsleeve_shirt/longsleeve_shirt.clothing",
		"models/citizen_clothes/trousers/loosetrousers/loose_trousers.clothing",
		"models/citizen_clothes/shoes/boots/black_boots.clothing",
	];

	const string BodyClothing = "models/citizen_clothes/body/human01.clothing";

	const float LookRange = 450f;

	public string PoolName { get; private set; }
	string _icon;

	SkinnedModelRenderer _body;
	float _headYaw;
	float _headPitch;
	RealTimeSince _sinceGraphTry;

	/// <summary>Builds the NPC of <paramref name="pool"/>, local to this peer.</summary>
	public static GameObject Build( Scene scene, MotorPoolSystem.Pool pool )
	{
		var root = scene.CreateObject();
		root.Name = $"Motor pool NPC ({pool.Name})";
		root.NetworkMode = NetworkMode.Never;
		root.WorldTransform = pool.Npc;
		root.Tags.Add( Tag );

		// something for the use trace to hit (and to stand in the way like a person)
		var collider = root.Components.Create<BoxCollider>();
		collider.Center = new Vector3( 0f, 0f, 36f );
		collider.Scale = new Vector3( 30f, 30f, 72f );

		var body = scene.CreateObject();
		body.Name = "body";
		body.NetworkMode = NetworkMode.Never;
		body.SetParent( root, false );
		body.LocalTransform = global::Transform.Zero;
		body.Tags.Add( Tag );

		var renderer = NpcBody.Create( body );

		var clothing = pool.Def.NpcClothing is { Count: > 0 } listed ? listed : DefaultOutfit.ToList();
		if ( !clothing.Any( x => x?.Contains( "/body/", StringComparison.OrdinalIgnoreCase ) == true ) )
			clothing = clothing.Prepend( BodyClothing ).ToList();

		var dresser = body.Components.Create<Dresser>();
		dresser.BodyTarget = renderer;
		dresser.Source = Dresser.ClothingSource.Manual;
		dresser.Clothing = clothing
			.Where( x => !string.IsNullOrWhiteSpace( x ) )
			.Select( x => ResourceLibrary.Get<Clothing>( x.Trim() ) )
			.Where( x => x is not null )
			.Select( x => new ClothingContainer.ClothingEntry( x ) )
			.ToList();
		_ = dresser.Apply();

		var npc = root.Components.Create<MotorPoolNpc>();
		npc.PoolName = pool.Name;
		npc._icon = string.IsNullOrWhiteSpace( pool.Def.Icon ) ? "local_police" : pool.Def.Icon.Trim();
		npc._body = renderer;
		return root;
	}

	static Player GetPlayer( IPressable.Event e ) => e.Source.IsValid() ? e.Source.GameObject.Root.GetComponent<Player>() : null;

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e ) =>
		new IPressable.Tooltip( PoolName ?? "Motor pool", _icon ?? "local_police", "Take out a vehicle, or return yours" );

	bool IPressable.CanPress( IPressable.Event e ) => GetPlayer( e ) is { } player && !player.IsDowned;

	bool IPressable.Press( IPressable.Event e )
	{
		var player = GetPlayer( e );
		if ( player.IsValid() && !player.IsProxy )
			MotorPoolMenu.Current?.Open( PoolName, WorldPosition );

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

		// look at the nearest player, like the dealers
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
