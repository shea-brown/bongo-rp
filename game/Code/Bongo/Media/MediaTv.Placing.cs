using Sandbox.UI;

/// <summary>
/// bongo.game media: buying and placing TVs and projectors (docs/media-radios-tvs.md, "Built: flat screens and
/// projectors"). Everything is built from code on the host and network-spawned, like the radio: no prefab, no new asset.
///
/// Where it goes is decided by what the buyer aims at (our ask: "optional small stand (placed on floors) or
/// wall-mounted (placed on walls: aim decides)"):
/// - flat screen: a wall (the map's own, within reach) hangs it there, frozen, screen out; anything else stands it on the
///   floor in front of them, screen toward them;
/// - projector: a ceiling hangs it there on a short pole, frozen; anything else sits it where they look (floor, table),
///   lens pointing the way they look, so it throws onto the wall they faced;
/// - the CRT ("Retro TV"): on the floor in front of them, as before.
///
/// One display of any kind per player by default (<c>bongo.media.max_tvs</c>).
/// </summary>
public sealed partial class MediaTv
{
	/// <summary>How far the buyer's aim counts for a wall or ceiling to mount on.</summary>
	const float MountReach = 150f;

	/// <summary>The gap a ceiling projector hangs below the ceiling.</summary>
	const float CeilingDrop = 10f;

	public static int CountOwned( long steamId )
	{
		if ( steamId == 0 || Game.ActiveScene is null ) return 0;
		return Game.ActiveScene.GetAll<MediaTv>().Count( x => x.IsValid() && x.OwnerSteamId == steamId );
	}

	public static ShopItem FindShopItem( string id ) => ShopItems.FirstOrDefault( x => string.Equals( x.Path, id, StringComparison.OrdinalIgnoreCase ) );

	/// <summary>Buyers whose TV is waiting for its cloud model, so a second click can't buy a second one.</summary>
	static readonly HashSet<long> _placing = new();

	/// <summary>Host: sells a TV or projector and places it where the player looks (as <see cref="MediaRadio.TryBuy"/>).</summary>
	public static void TryBuy( Player player, string id )
	{
		if ( !Networking.IsHost || !player.IsValid() || player.Network.Owner is null ) return;

		var owner = player.Network.Owner;
		var steamId = (long)owner.SteamId;
		var item = FindShopItem( id );
		if ( !ShopCatalog.CanBuy( player.PlayerData, item, out var reason ) )
		{
			Notices.SendNotice( owner, "block", Color.Red, reason, 3 );
			return;
		}

		if ( _placing.Contains( steamId ) )
			return;

		if ( CountOwned( steamId ) >= MediaPolicy.MaxTvs )
		{
			Notices.SendNotice( owner, "block", Color.Red, MediaPolicy.MaxTvs == 1 ? "You already own a TV or projector." : $"You already own {MediaPolicy.MaxTvs} TVs and projectors.", 3 );
			return;
		}

		if ( !player.PlayerData.TryTakeMoney( item.Price ) )
			return;

		_ = PlaceBoughtAsync( player, owner, item );
	}

	static async Task PlaceBoughtAsync( Player player, Connection owner, ShopItem item )
	{
		var steamId = (long)owner.SteamId;
		_placing.Add( steamId );
		MediaTv tv = null;
		try
		{
			tv = await SpawnAsync( player, DisplayFor( item.Path ) );
		}
		catch ( Exception ex )
		{
			Log.Warning( $"[Media] Placing a {item.Title} failed: {ex.Message}" );
		}
		finally
		{
			_placing.Remove( steamId );
		}

		if ( tv is not null )
		{
			Notices.SendNotice( owner, "$", Color.Green, $"{item.Title} purchased for {MoneyFormatter.Format( item.Price )}. E on it opens its panel.", 4 );
			return;
		}

		var data = PlayerData.For( owner );
		if ( data.IsValid() ) data.GiveMoney( item.Price );
		Notices.SendNotice( owner, "block", Color.Red, $"Unable to place the {item.Title} right now.", 3 );
	}

	/// <summary>Host: a display of this kind owned by this player where they look. No price or limit (the shop checks those).</summary>
	public static async Task<MediaTv> SpawnAsync( Player owner, TvDisplay display )
	{
		if ( !Networking.IsHost || !owner.IsValid() || owner.Network.Owner is null ) return null;

		switch ( display )
		{
			case TvDisplay.FlatScreen:
			{
				var aim = Aim( owner, MountReach );
				var onWall = IsWall( aim );
				var model = await (onWall ? MediaTvModels.Wall : MediaTvModels.Stand).GetAsync();
				if ( !owner.IsValid() || owner.Network.Owner is null ) return null;

				// the player may have turned while the model loaded: aim again, keep the choice if it still holds
				aim = Aim( owner, MountReach );
				return onWall && IsWall( aim ) ? SpawnFlatOnWall( owner, aim, model ) : SpawnFlatOnStand( owner, model );
			}

			case TvDisplay.Projector:
				return SpawnProjector( owner );

			default:
				return TrySpawn( owner );
		}
	}

	// ---- where they look ----

	static SceneTraceResult Aim( Player owner, float reach )
	{
		var eyes = owner.EyeTransform;
		return Game.SceneTrace.Ray( eyes.Position, eyes.Position + eyes.Forward * reach )
			.IgnoreGameObjectHierarchy( owner.GameObject )
			.WithoutTags( "player" )
			.Run();
	}

	/// <summary>The map's own wall (static, upright): props, doors and players don't count.</summary>
	static bool IsWall( SceneTraceResult aim ) =>
		aim.Hit && MathF.Abs( aim.Normal.z ) < 0.3f && aim.Body is { } body && body.BodyType == PhysicsBodyType.Static;

	static bool IsCeiling( SceneTraceResult aim ) =>
		aim.Hit && aim.Normal.z < -0.7f && aim.Body is { } body && body.BodyType == PhysicsBodyType.Static;

	/// <summary>The buyer's facing on the ground plane.</summary>
	static Vector3 FlatForward( Player owner )
	{
		var forward = owner.EyeTransform.Forward.WithZ( 0 ).Normal;
		return forward.Length.AlmostEqual( 0f ) ? owner.WorldRotation.Forward : forward;
	}

	/// <summary>A spot on the ground (or table) where they look, pulled back <paramref name="back"/> from anything in the way.</summary>
	static Vector3 GroundSpot( Player owner, float back )
	{
		var forward = FlatForward( owner );
		var trace = Aim( owner, 120f );

		// a table top or floor they aim at is the spot itself; anything upright pushes it back toward them
		var point = !trace.Hit ? trace.EndPosition
			: trace.Normal.z > 0.7f ? trace.EndPosition + Vector3.Up * 2f
			: trace.EndPosition - forward * back;
		return FloorBelow( owner, point );
	}

	/// <summary>The first thing below a point (floor, table), or the point itself.</summary>
	static Vector3 FloorBelow( Player owner, Vector3 point )
	{
		var down = Game.SceneTrace.Ray( point + Vector3.Up * 32f, point - Vector3.Up * 256f )
			.IgnoreGameObjectHierarchy( owner.GameObject )
			.WithoutTags( "player" )
			.Run();
		return down.Hit ? down.EndPosition : point;
	}

	// ---- flat screens ----

	/// <summary>On its stand, on the floor in front of the player, screen toward them.</summary>
	static MediaTv SpawnFlatOnStand( Player owner, Model model )
	{
		var forward = FlatForward( owner );
		var point = GroundSpot( owner, 24f );
		var scale = MediaTvModels.FlatScale;

		var go = NewObject( owner, "TV" );
		go.WorldRotation = Rotation.LookAt( -forward, Vector3.Up );
		go.WorldScale = Vector3.One * scale;

		MediaTv tv;
		if ( model is not null )
		{
			go.WorldPosition = point + Vector3.Up * (0.5f - model.Bounds.Mins.z * scale);
			AddModel( go, model );
			tv = Finish( go, owner, TvDisplay.FlatScreen, 25f );
			tv.ScreenCenter = MediaTvModels.StandScreenCenter;
			tv.ScreenRotation = Rotation.Identity;
		}
		else
		{
			go.WorldPosition = point + Vector3.Up * 0.5f;
			BuildFlatStandIn( go, true );
			tv = Finish( go, owner, TvDisplay.FlatScreen, 25f );
			tv.ScreenCenter = new Vector3( 1.3f, 0f, StandInLift + MediaTvModels.ScreenSize.y / 2f + 1.5f );
			tv.ScreenRotation = Rotation.Identity;
		}

		tv.ScreenSize = MediaTvModels.ScreenSize;
		return Spawned( tv, owner, "on its stand" );
	}

	/// <summary>Hung on the wall they aim at, centred on the aim, screen out, frozen (the physgun takes it down).</summary>
	static MediaTv SpawnFlatOnWall( Player owner, SceneTraceResult aim, Model model )
	{
		var normal = aim.Normal.WithZ( 0 ).Normal;
		var scale = MediaTvModels.FlatScale;

		// keep it off the floor and below the ceiling of an ordinary room: the middle between 45 and 70 units up when
		// the aim is lower or higher (eye height is 64)
		var floor = Game.SceneTrace.Ray( aim.EndPosition + normal * 8f, aim.EndPosition + normal * 8f - Vector3.Up * 200f ).WithoutTags( "player" ).Run();
		var center = aim.EndPosition;
		if ( floor.Hit ) center.z = Math.Clamp( center.z, floor.EndPosition.z + 45f, floor.EndPosition.z + 70f );

		var go = NewObject( owner, "TV" );
		go.WorldScale = Vector3.One * scale;

		MediaTv tv;
		if ( model is not null )
		{
			// the wall model lies flat: its +Z is the screen's facing and its +X the screen's up
			go.WorldRotation = Rotation.LookAt( Vector3.Up, normal );
			go.WorldPosition = center + normal * 0.25f;
			AddModel( go, model );
			tv = Finish( go, owner, TvDisplay.FlatScreen, 25f );
			tv.ScreenCenter = MediaTvModels.WallScreenCenter;
			tv.ScreenRotation = MediaTvModels.WallScreenRotation;
		}
		else
		{
			// the stand-in's panel is centred on its origin, 2.5 deep
			go.WorldRotation = Rotation.LookAt( normal, Vector3.Up );
			go.WorldPosition = center + normal * (1.25f * scale + 0.25f) - Vector3.Up * (MediaTvModels.ScreenSize.y / 2f + 1.5f) * scale;
			BuildFlatStandIn( go, false );
			tv = Finish( go, owner, TvDisplay.FlatScreen, 25f );
			tv.ScreenCenter = new Vector3( 1.3f, 0f, MediaTvModels.ScreenSize.y / 2f + 1.5f );
			tv.ScreenRotation = Rotation.Identity;
		}

		tv.ScreenSize = MediaTvModels.ScreenSize;
		Freeze( go );
		return Spawned( tv, owner, "on the wall" );
	}

	/// <summary>The stand's height under the stand-in's panel.</summary>
	const float StandInLift = 4f;

	/// <summary>
	/// The flat screen without its cloud model: a black panel from Sandbox's dev box (screen facing +X, 1.5 units of
	/// bezel round the glass), with a neck and foot when it stands. The collider is one box on the panel.
	/// </summary>
	static void BuildFlatStandIn( GameObject go, bool onStand )
	{
		var lift = onStand ? StandInLift : 0f;
		var panel = new Vector3( 2.5f, MediaTvModels.ScreenSize.x + 3f, MediaTvModels.ScreenSize.y + 3f );
		var dark = new Color( 0.03f, 0.03f, 0.035f );

		AddBox( go, "Panel", new Vector3( 0f, 0f, lift + panel.z / 2f ), panel, dark );
		if ( onStand )
		{
			AddBox( go, "Neck", new Vector3( -1.5f, 0f, lift / 2f + 0.5f ), new Vector3( 1.5f, 5f, lift + 1f ), dark );
			AddBox( go, "Foot", new Vector3( -1.5f, 0f, 0.4f ), new Vector3( 9f, 22f, 0.8f ), dark );
		}

		var collider = go.Components.Create<BoxCollider>();
		collider.Center = new Vector3( 0f, 0f, (lift + panel.z) / 2f );
		collider.Scale = new Vector3( onStand ? 9f : panel.x, panel.y, lift + panel.z );
	}

	// ---- projectors ----

	/// <summary>The projector's body (code-built, no cloud model fits): a dark box with a lens on its front.</summary>
	static readonly Vector3 ProjectorBody = new( 13f, 11f, 4.5f );

	static readonly Vector3 ProjectorLens = new( 6.9f, 2.6f, 2.8f );

	const float ProjectorLensSize = 3.4f;

	static MediaTv SpawnProjector( Player owner )
	{
		var forward = FlatForward( owner );
		var aim = Aim( owner, MountReach + 60f );
		var ceiling = IsCeiling( aim );

		// looking at a wall means "throw it there": the projector goes on the floor a step ahead of them, lens to the wall
		var spot = ceiling ? aim.EndPosition - Vector3.Up * (CeilingDrop + ProjectorBody.z)
			: IsWall( aim ) ? FloorBelow( owner, owner.WorldPosition + forward * 32f )
			: GroundSpot( owner, 12f );

		var go = NewObject( owner, "Projector" );
		go.WorldRotation = Rotation.LookAt( forward, Vector3.Up );
		go.WorldPosition = ceiling ? spot : spot + Vector3.Up * 0.5f;

		var body = new Color( 0.15f, 0.155f, 0.17f );
		AddBox( go, "Body", new Vector3( 0f, 0f, ProjectorBody.z / 2f ), ProjectorBody, body );
		AddBox( go, "Top", new Vector3( -0.5f, 0f, ProjectorBody.z + 0.15f ), new Vector3( ProjectorBody.x - 2f, ProjectorBody.y - 2f, 0.3f ), new Color( 0.1f, 0.1f, 0.11f ) );
		AddSphere( go, "Lens ring", ProjectorLens - Vector3.Forward * 0.5f, new Vector3( 1.2f, ProjectorLensSize + 1f, ProjectorLensSize + 1f ), new Color( 0.4f, 0.41f, 0.43f ) );
		AddSphere( go, "Lens", ProjectorLens, new Vector3( 2.4f, ProjectorLensSize, ProjectorLensSize ), new Color( 0.02f, 0.02f, 0.025f ) );
		AddBox( go, "Vent", new Vector3( ProjectorBody.x / 2f + 0.05f, -2.5f, ProjectorBody.z / 2f ), new Vector3( 0.1f, 4.5f, 2.2f ), new Color( 0.06f, 0.06f, 0.065f ) );
		if ( ceiling )
		{
			AddBox( go, "Pole", new Vector3( 0f, 0f, ProjectorBody.z + CeilingDrop / 2f ), new Vector3( 1.5f, 1.5f, CeilingDrop ), body );
			AddBox( go, "Plate", new Vector3( 0f, 0f, ProjectorBody.z + CeilingDrop - 0.2f ), new Vector3( 5f, 5f, 0.4f ), body );
		}
		else
		{
			foreach ( var (x, y) in new[] { (4.5f, 4f), (4.5f, -4f), (-4.5f, 4f), (-4.5f, -4f) } )
				AddBox( go, "Foot", new Vector3( x, y, -0.25f ), new Vector3( 1.5f, 1.5f, 0.5f ), new Color( 0.05f, 0.05f, 0.05f ) );
		}

		var collider = go.Components.Create<BoxCollider>();
		collider.Center = new Vector3( 0f, 0f, ProjectorBody.z / 2f );
		collider.Scale = ProjectorBody;

		var tv = Finish( go, owner, TvDisplay.Projector, 6f );
		tv.Health = 40f;
		tv.ScreenCenter = ProjectorLens + Vector3.Forward * 1.4f;
		tv.ScreenRotation = Rotation.Identity;
		tv.CeilingMounted = ceiling;
		tv.ProjectionWidth = DefaultProjectionWidth;
		if ( ceiling ) Freeze( go );

		return Spawned( tv, owner, ceiling ? "on the ceiling" : "on the floor" );
	}

	// ---- the first slice's CRT ----

	/// <summary>Host: a CRT ("Retro TV") owned by this player on whatever they look at. No price or limit.</summary>
	public static MediaTv TrySpawn( Player owner )
	{
		if ( !Networking.IsHost || !owner.IsValid() || owner.Network.Owner is null ) return null;

		var model = Model.Load( ModelPath );
		if ( model is null || model.IsError ) return null;

		var forward = FlatForward( owner );
		var point = GroundSpot( owner, 20f );

		var go = NewObject( owner, "TV" );
		go.WorldRotation = Rotation.LookAt( -forward, Vector3.Up ) * Rotation.FromYaw( FrontYaw );
		go.WorldPosition = point + Vector3.Up * (0.5f - model.Bounds.Mins.z);
		AddModel( go, model );

		var tv = Finish( go, owner, TvDisplay.Retro, 20f ); // Sandbox's tv.prefab mass
		return Spawned( tv, owner, "retro" );
	}

	// ---- building blocks ----

	static GameObject NewObject( Player owner, string what )
	{
		var go = Game.ActiveScene.CreateObject( false );
		go.Name = $"{what} ({owner.Network.Owner.DisplayName})";
		go.Tags.Add( "removable" );
		return go;
	}

	/// <summary>The model, with its own physics if it has a solid shape (as Sandbox's PropSpawner decides), else a box on its bounds.</summary>
	static void AddModel( GameObject go, Model model )
	{
		var renderer = go.Components.Create<ModelRenderer>();
		renderer.Model = model;

		var solid = model.Physics?.Parts?.Any( p => p.Hulls.Count + p.Spheres.Count + p.Capsules.Count > 0 ) ?? false;
		if ( solid )
		{
			var collider = go.Components.Create<ModelCollider>();
			collider.Model = model;
		}
		else
		{
			var collider = go.Components.Create<BoxCollider>();
			collider.Center = model.Bounds.Center;
			collider.Scale = model.Bounds.Size;
		}
	}

	static Model _devBox;
	static Model _devSphere;

	/// <summary>A child renderer of Sandbox's dev box, stretched to <paramref name="size"/> (local units) and tinted.</summary>
	static void AddBox( GameObject parent, string name, Vector3 center, Vector3 size, Color tint )
	{
		_devBox ??= Model.Load( "models/dev/box.vmdl" );
		AddShape( parent, name, _devBox, center, size, tint );
	}

	static void AddSphere( GameObject parent, string name, Vector3 center, Vector3 size, Color tint )
	{
		_devSphere ??= Model.Load( "models/dev/sphere.vmdl" );
		AddShape( parent, name, _devSphere, center, size, tint );
	}

	static void AddShape( GameObject parent, string name, Model model, Vector3 center, Vector3 size, Color tint )
	{
		if ( model is null || model.IsError ) return;

		var bounds = model.Bounds;
		var child = Game.ActiveScene.CreateObject( false );
		child.Name = name;
		child.SetParent( parent, false );
		child.LocalScale = new Vector3( size.x / bounds.Size.x, size.y / bounds.Size.y, size.z / bounds.Size.z );
		child.LocalPosition = center - bounds.Center * child.LocalScale;

		var renderer = child.Components.Create<ModelRenderer>();
		renderer.Model = model;
		renderer.Tint = tint;
		child.Enabled = true;
	}

	/// <summary>The parts every display shares: body, owner, the TV component.</summary>
	static MediaTv Finish( GameObject go, Player owner, TvDisplay display, float mass )
	{
		var body = go.Components.Create<Rigidbody>();
		body.MassOverride = mass;

		Ownable.Set( go, owner.Network.Owner );

		var data = owner.PlayerData;
		var tv = go.Components.Create<MediaTv>();
		tv.Display = display;
		tv.OwnerSteamId = (long)owner.Network.Owner.SteamId;
		tv.OwnerName = data?.DisplayName ?? owner.Network.Owner.DisplayName;
		tv.Volume = MediaSpeaker.DefaultVolume;
		return tv;
	}

	/// <summary>Frozen in place, as the physgun's right click leaves a prop (the owner's physgun takes it down).</summary>
	static void Freeze( GameObject go )
	{
		var body = go.Components.Get<Rigidbody>();
		if ( body.IsValid() ) body.MotionEnabled = false;
	}

	static MediaTv Spawned( MediaTv tv, Player owner, string how )
	{
		var go = tv.GameObject;
		go.Enabled = true;
		go.NetworkSpawn();

		var model = go.Components.Get<ModelRenderer>()?.Model?.ResourcePath ?? "built from boxes";
		MediaPolicy.LogChange( owner.Network.Owner, $"{tv.KindName} ({go.Id})", $"placed {how} at {go.WorldPosition} ({model})" );
		return tv;
	}
}
