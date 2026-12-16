using Bongo.RP.UI;

/// <summary>
/// bongo.game: the licensing clerk behind the town hall's reception counter (<see cref="GunLicenseOffice"/>). Built like
/// the motor pool's desk officer (<see cref="MotorPoolNpc"/>): a dressed citizen body made in code on each peer, never
/// networked, no AI. A government official in a waistcoat, smart trousers and glasses; he looks at whoever is nearest
/// and opens the gun license menu (<see cref="GunLicenseMenu"/>) when pressed. The purchase is a host RPC on the player
/// (<see cref="Player.RequestBuyGunLicense"/>) that checks the buyer stands at the counter.
/// </summary>
public sealed class GunLicenseNpc : Component, Component.IPressable
{
	/// <summary>On the NPC's objects, so the office's floor trace never lands on him.</summary>
	public const string Tag = "license_npc";

	/// <summary>A government official's clothes, all from the engine's citizen wardrobe (the mayor wears the same shirt and trousers).</summary>
	static readonly string[] Outfit =
	[
		"models/citizen_clothes/body/human01.clothing",
		"models/citizen_clothes/shirt/waistcoat_and_shirt/waistcoat_and_shirt.clothing",
		"models/citizen_clothes/trousers/smarttrousers/trousers.smart.clothing",
		"models/citizen_clothes/shoes/boots/black_boots.clothing",
		"models/citizen_clothes/hair/hair_slicked_back_balding/hair_slicked_back_balding.clothing",
		"models/citizen_clothes/glasses/nerdy_glasses/nerdy_glasses.clothing",
	];

	const float LookRange = 450f;

	SkinnedModelRenderer _body;
	float _headYaw;
	float _headPitch;
	RealTimeSince _sinceGraphTry;

	/// <summary>
	/// Builds the clerk at <paramref name="where"/> (feet on the floor, facing the customers), local to this peer.
	/// <paramref name="counterFront"/>: how far in front of him the counter's customer edge is, for the use box.
	/// </summary>
	public static GameObject Build( Scene scene, Transform where, float counterFront )
	{
		var root = scene.CreateObject();
		root.Name = "Gun license clerk";
		root.NetworkMode = NetworkMode.Never;
		root.WorldTransform = where;
		root.Tags.Add( Tag );

		// something for the use trace to hit: his body, reaching forward over the counter, as the car dealers do
		var collider = root.Components.Create<BoxCollider>();
		collider.Center = new Vector3( 15f, 0f, 45f );
		collider.Scale = new Vector3( 50f, 34f, 90f );

		// and a thin box over the counter's front edge, from the counter top to above head height, so a use trace from the
		// customer's side meets him first even if the counter carries a player clip (the dealers' counter does)
		if ( counterFront > 0f )
		{
			var counter = root.Components.Create<BoxCollider>();
			counter.Center = new Vector3( counterFront + 3f, 0f, 85f );
			counter.Scale = new Vector3( 6f, 80f, 70f );
		}

		var body = scene.CreateObject();
		body.Name = "body";
		body.NetworkMode = NetworkMode.Never;
		body.SetParent( root, false );
		body.LocalTransform = global::Transform.Zero;
		body.Tags.Add( Tag );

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

		var npc = root.Components.Create<GunLicenseNpc>();
		npc._body = renderer;
		return root;
	}

	static Player GetPlayer( IPressable.Event e ) => e.Source.IsValid() ? e.Source.GameObject.Root.GetComponent<Player>() : null;

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e )
	{
		var data = GetPlayer( e )?.PlayerData;
		var status = data.IsValid() && data.HasGunLicense
			? $"Licensed, {GunLicenseOffice.Clock( data.GunLicenseSecondsLeft )} left"
			: $"Gun license: {MoneyFormatter.Format( GunLicenseOffice.Fee )} for {GunLicenseOffice.Minutes:0} minutes";
		return new IPressable.Tooltip( "City licensing", "badge", status );
	}

	bool IPressable.CanPress( IPressable.Event e ) => GetPlayer( e ) is { } player && player.Health > 0 && !player.IsDowned;

	bool IPressable.Press( IPressable.Event e )
	{
		var player = GetPlayer( e );
		if ( player.IsValid() && !player.IsProxy )
			GunLicenseMenu.Current?.Open( WorldPosition );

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
