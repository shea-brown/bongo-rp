/// <summary>
/// bongo.game: the drug buyer's body (<see cref="DrugBuyerSystem"/>). A dressed citizen built in code on each peer, never
/// networked (the <see cref="CarDealerNpc"/> pattern): he stands, watches whoever comes close, and pressing him sells
/// every bag of weed and meth you carry through a host RPC that checks you're at him.
/// </summary>
public sealed class DrugBuyerNpc : Component, Component.IPressable
{
	const float LookRange = 500f;

	SkinnedModelRenderer _body;
	float _headYaw;
	float _headPitch;
	RealTimeSince _sinceGraphTry;

	/// <summary>Builds him on this peer only; <see cref="DrugBuyerSystem"/> places him.</summary>
	public static GameObject Build( Scene scene, string[] clothing )
	{
		var root = scene.CreateObject();
		root.Name = "Drug buyer";
		root.NetworkMode = NetworkMode.Never;
		root.Flags |= GameObjectFlags.NotSaved;

		// what the use trace hits: roughly a person
		var collider = root.Components.Create<BoxCollider>();
		collider.Scale = new Vector3( 28f, 28f, 72f );
		collider.Center = new Vector3( 0f, 0f, 36f );
		collider.Static = true;

		var body = scene.CreateObject();
		body.Name = "body";
		body.NetworkMode = NetworkMode.Never;
		body.SetParent( root, false );
		body.LocalTransform = global::Transform.Zero;

		var renderer = NpcBody.Create( body );

		var dresser = body.Components.Create<Dresser>();
		dresser.BodyTarget = renderer;
		dresser.Source = Dresser.ClothingSource.Manual;
		dresser.Clothing = clothing
			.Where( x => !string.IsNullOrWhiteSpace( x ) )
			.Select( ResourceLibrary.Get<Clothing> )
			.Where( x => x is not null )
			.Select( x => new ClothingContainer.ClothingEntry( x ) )
			.ToList();
		_ = dresser.Apply();

		var npc = root.Components.Create<DrugBuyerNpc>();
		npc._body = renderer;
		return root;
	}

	static Player GetPlayer( IPressable.Event e ) => e.Source.IsValid() ? e.Source.GameObject.Root.GetComponent<Player>() : null;

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e )
	{
		if ( DrugBuyerSystem.PoliceNear( WorldPosition ) )
			return new IPressable.Tooltip( "Drug buyer", "visibility_off", "\"Not now. There's cops around.\"" );

		var weed = MoneyFormatter.Format( DrugCatalog.BuyerPrice( DrugCatalog.Weed ) );
		var meth = MoneyFormatter.Format( DrugCatalog.BuyerPrice( DrugCatalog.Meth ) );
		return new IPressable.Tooltip( "Drug buyer", "local_pharmacy", $"Sell all your weed ({weed}) and meth ({meth} a bag)" );
	}

	bool IPressable.CanPress( IPressable.Event e ) => GetPlayer( e ) is { } player && !player.IsDowned && player.Health > 0;

	bool IPressable.Press( IPressable.Event e )
	{
		var player = GetPlayer( e );
		if ( player.IsValid() && !player.IsProxy )
			player.PlayerData?.RequestSellDrugs();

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

		// keeps an eye on the nearest person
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
			yaw = MathF.Atan2( local.y, local.x ).RadianToDegree().Clamp( -75f, 75f );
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
