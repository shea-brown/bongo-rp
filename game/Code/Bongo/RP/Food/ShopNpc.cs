using Bongo.RP.UI;

/// <summary>
/// bongo.game: a shopkeeper (docs/jobs-cook-and-shops.md, "Shop NPCs"): the gas station clerks and the supermarket
/// cashier (the taco place's cashier went 2026-12-10: restaurants are the players'). One class for every NPC
/// seller, with a shop id from
/// <see cref="FoodCatalog.Shops"/>.
///
/// Built from code on every peer, never networked (the <see cref="BankTerminal"/> pattern): they stand at fixed
/// points and have no state anyone else needs to see (a robbery's hands-up, the till, cowering, closing and death
/// come from the synced <see cref="CrimeState"/>, Crime/ShopNpc.Robbery.cs). No IDamageable (a client's bullet can't
/// name a GameObject that has a different id on every peer): since 2026-12-14 the host spots shots that hit one from
/// the guns' aim rays and kills him after a few (Crime/CrimeSystem.Clerk.cs).
/// Pressing one opens the shop panel on the presser's own machine; buying goes through a host RPC that checks the
/// player stands near a seller of that shop (<see cref="FoodSystem.IsNearSeller"/>). Not a BaseNpc: no navmesh, no
/// schedules (Rockford's navmesh hasn't been checked, and a clerk doesn't walk). The body is the citizen with
/// engine clothing; the head follows the nearest player in front of the counter.
/// </summary>
public sealed partial class ShopNpc : Component, Component.IPressable
{
	public const string BodyModel = NpcBody.ModelPath;

	public string ShopId { get; set; }
	public string DisplayName { get; set; }

	SkinnedModelRenderer _body;
	RealTimeSince _sinceLook;
	Angles _look;
	Angles _lookTarget;

	static Player GetPlayer( IPressable.Event e ) => e.Source.IsValid() ? e.Source.GameObject.Root.GetComponent<Player>() : null;

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e )
	{
		// bongo crime: closed after a robbery (Crime/ShopNpc.Robbery.cs), and the hold-up hint for criminals
		if ( ClosedTooltip() is { } closed ) return closed;

		var shop = FoodCatalog.Shop( ShopId );
		var hint = RobberyHint( GetPlayer( e ) );
		var subtitle = hint is null ? shop?.Subtitle : string.IsNullOrWhiteSpace( shop?.Subtitle ) ? hint : $"{shop.Subtitle}. {hint}";
		return new IPressable.Tooltip( DisplayName ?? "Shop", shop?.Icon ?? "storefront", subtitle );
	}

	bool IPressable.CanPress( IPressable.Event e ) => GetPlayer( e ) is { } player && !player.IsDowned;

	bool IPressable.Press( IPressable.Event e )
	{
		var player = GetPlayer( e );
		if ( player.IsValid() && !player.IsProxy && ClosedLeft <= 0f && _dead is null )
			ShopPanel.Current?.Open( ShopId, GameObject, null );

		return true;
	}

	/// <summary>Builds a shopkeeper on this peer only. <paramref name="clothing"/> are .clothing paths.</summary>
	public static ShopNpc Create( Scene scene, string shopId, string displayName, Vector3 position, float yaw, string[] clothing )
	{
		var root = scene.CreateObject();
		root.Name = $"Shop NPC ({shopId})";
		root.NetworkMode = NetworkMode.Never;
		root.Flags |= GameObjectFlags.NotSaved;
		root.WorldPosition = position;
		root.WorldRotation = Rotation.FromYaw( yaw );

		// what the use trace hits: roughly the citizen's size
		var collider = root.Components.Create<BoxCollider>();
		collider.Scale = new Vector3( 28f, 28f, 72f );
		collider.Center = new Vector3( 0f, 0f, 36f );
		collider.Static = true;

		var body = scene.CreateObject();
		body.Name = "Body";
		body.NetworkMode = NetworkMode.Never;
		body.SetParent( root, false );
		body.LocalPosition = Vector3.Zero;
		body.LocalRotation = Rotation.Identity;

		// the human model with the player's animation graph (NpcBody: without it no parameter reaches a graph)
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

		var npc = root.Components.Create<ShopNpc>();
		npc.ShopId = shopId;
		npc.DisplayName = displayName;
		npc._body = renderer;

		_ = dresser.Apply();
		return npc;
	}

	protected override void OnUpdate()
	{
		if ( Application.IsDedicatedServer || !_body.IsValid() ) return;
		if ( _body.Animation.Graph is null ) RetryGraph();

		// the head eases toward the target picked a few times a second (the human model's AnimGraph2 aim parameters)
		_look = Angles.Lerp( _look, _lookTarget, MathF.Min( 1f, Time.Delta * 4f ) );
		var parameters = _body.Animation.Parameters;
		NpcBody.Idle( parameters );
		parameters.TrySet( "aim_head_yaw", _look.yaw );
		parameters.TrySet( "aim_head_pitch", _look.pitch );
		parameters.TrySet( "aim_head_weight", 1f );

		UpdateRobbed(); // Crime/ShopNpc.Robbery.cs: hands up while a register near him is robbed

		if ( _sinceLook < 0.2f ) return;
		_sinceLook = 0;

		var eye = WorldPosition + Vector3.Up * 64f;
		Player nearest = null;
		var best = 350f;
		foreach ( var player in Scene.GetAll<Player>() )
		{
			if ( !player.IsValid() || player.Health <= 0 ) continue;

			var distance = player.WorldPosition.Distance( WorldPosition );
			if ( distance >= best ) continue;

			// only people in front of the counter, not behind him
			var to = (player.WorldPosition - WorldPosition).WithZ( 0 ).Normal;
			if ( to.Dot( WorldRotation.Forward ) < -0.2f ) continue;

			best = distance;
			nearest = player;
		}

		var target = nearest.IsValid() ? nearest.EyeTransform.Position : eye + WorldRotation.Forward * 100f;
		var local = WorldRotation.Inverse * (target - eye).Normal;
		var angles = Rotation.LookAt( local ).Angles();
		_lookTarget = new Angles( angles.pitch.Clamp( -40f, 40f ), angles.yaw.Clamp( -70f, 70f ), 0f );
	}

	RealTimeSince _sinceGraphTry;

	/// <summary>Gives the body its graph again if it has none (at most once a second), e.g. if the load failed at build.</summary>
	void RetryGraph()
	{
		if ( _sinceGraphTry < 1f ) return;
		_sinceGraphTry = 0;
		NpcBody.EnsureGraph( _body );
	}
}
