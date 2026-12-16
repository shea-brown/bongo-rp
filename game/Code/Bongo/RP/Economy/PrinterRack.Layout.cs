/// <summary>
/// Where a printer rack's slots are, what it looks like, and placing one. Two looks: the engine's stock kitchen
/// shelving when its boards are deep enough for a printer and spaced far enough apart (checked in code at placing;
/// the shelf's boards are read from its collision, as MerchantShelf does), else a steel frame built from the engine's
/// dev box, sized to the printer (35 by 35 by 10) and drawn on every peer (not networked; the box collider on the
/// root is). Worked out on every peer from the synced <see cref="ModelPath"/>, <see cref="Slots"/> and
/// <see cref="FrontYaw"/>. A printer's display face (money label and fan) is its local +Y; in a rack it faces the
/// rack's front.
/// </summary>
public sealed partial class PrinterRack
{
	/// <summary>Stock shelving to try first (both the engine's kitchen shelving units).</summary>
	static readonly string[] ShelfModels =
	[
		"models/sbox/kitchen/kitchen_shelving/kitchen_shelving_01.vmdl",
		"models/sbox/kitchen/kitchen_shelving/kitchen_shelving_02.vmdl",
	];

	const string BoxModel = "models/dev/box.vmdl";

	// the printer (money_printer.prefab's box collider) and the built frame
	const float PrinterSize = 35f;
	const float PrinterHeight = 10f;
	const float Inner = 38f;
	const float Wall = 1.5f;
	const float Pitch = 14f;
	const float BasePlate = 3f;
	const float TopPlate = 2f;

	/// <summary>The stock model it's drawn with, or empty for the built frame.</summary>
	[Sync( SyncFlags.FromHost )] public string ModelPath { get; set; } = "";

	/// <summary>Which way (degrees, in the rack's own space) its front faces: 0 is +X.</summary>
	[Sync( SyncFlags.FromHost )] public float FrontYaw { get; set; }

	List<Transform> _slots = new();
	BBox _bounds;
	(string, int, float) _layoutKey = ("\u0001", -1, 0f);

	static float FrameHeight( int slots ) => BasePlate + Math.Clamp( slots, 1, 6 ) * Pitch + TopPlate;

	void EnsureLayout()
	{
		var key = (ModelPath ?? "", Slots, FrontYaw);
		if ( key == _layoutKey ) return;
		_layoutKey = key;

		_slots = new();
		var model = string.IsNullOrEmpty( ModelPath ) ? null : Model.Load( ModelPath );
		if ( model is { IsError: false } && FitShelf( model, Slots, out var shelfSlots, out _ ) )
		{
			_slots = shelfSlots;
			_bounds = model.Bounds;
			return;
		}

		// the built frame: front +X, slots bottom first
		var slots = Math.Clamp( Slots, 1, 6 );
		var facing = Rotation.FromYaw( -90f );
		for ( var i = 0; i < slots; i++ )
			_slots.Add( new Transform( new Vector3( 0f, 0f, BasePlate + i * Pitch + PrinterHeight / 2f + 0.25f ), facing ) );

		var half = Inner / 2f + Wall;
		_bounds = new BBox( new Vector3( -half, -half, 0f ), new Vector3( Inner / 2f, half, FrameHeight( slots ) ) );
	}

	/// <summary>The rack's box in its own space.</summary>
	public BBox LocalBounds
	{
		get
		{
			EnsureLayout();
			return _bounds;
		}
	}

	/// <summary>Where a printer in <paramref name="slot"/> sits, in world space.</summary>
	public Transform SlotWorldTransform( int slot )
	{
		EnsureLayout();
		if ( slot < 0 || slot >= _slots.Count ) return WorldTransform;
		var local = _slots[slot];
		return new Transform( WorldTransform.PointToWorld( local.Position ), WorldRotation * local.Rotation );
	}

	/// <summary>Where a printer taken out of <paramref name="slot"/> is set down: in front of the rack, a little higher.</summary>
	public Transform OutTransform( int slot )
	{
		EnsureLayout();
		var front = Rotation.FromYaw( FrontYaw ).Forward;
		var depth = MathF.Abs( Vector3.Dot( _bounds.Size, new Vector3( MathF.Abs( front.x ), MathF.Abs( front.y ), 0f ) ) );
		var z = slot >= 0 && slot < _slots.Count ? _slots[slot].Position.z : PrinterHeight;
		var local = new Vector3( _bounds.Center.x, _bounds.Center.y, 0f ) + front * (depth / 2f + PrinterSize / 2f + 10f) + Vector3.Up * (z + 4f);
		return new Transform( WorldTransform.PointToWorld( local ), SlotWorldTransform( Math.Max( 0, slot ) ).Rotation );
	}

	/// <summary>Host: the slot a world point lands in (a shot), by height and close to the front; -1 for the frame.</summary>
	int SlotAtPoint( Vector3 world )
	{
		EnsureLayout();
		var local = WorldTransform.PointToLocal( world );
		var front = Rotation.FromYaw( FrontYaw ).Forward;

		for ( var i = 0; i < _slots.Count; i++ )
		{
			var centre = _slots[i].Position;
			var rel = local - centre;
			if ( MathF.Abs( rel.z ) > PrinterHeight / 2f + 2.5f ) continue;

			// on the printer's face or inside its box (not the side or back panels)
			var along = Vector3.Dot( rel, front );
			var side = (rel - front * along).WithZ( 0f ).Length;
			if ( along > -PrinterSize / 2f && side < PrinterSize / 2f + 1f ) return i;
		}

		return -1;
	}

	/// <summary>Every client: the slot the local player looks at, or -1.</summary>
	public int AimedSlot()
	{
		var player = Player.FindLocalPlayer();
		if ( !player.IsValid() ) return -1;
		EnsureLayout();

		var eyes = player.EyeTransform;
		var origin = WorldTransform.PointToLocal( eyes.Position );
		var dir = WorldRotation.Inverse * eyes.Forward;

		var best = -1;
		var bestT = float.MaxValue;
		for ( var i = 0; i < _slots.Count; i++ )
		{
			var slot = _slots[i];

			// into the slot's own frame
			var o = slot.Rotation.Inverse * (origin - slot.Position);
			var d = slot.Rotation.Inverse * dir;
			var half = new Vector3( PrinterSize / 2f + 1f, PrinterSize / 2f + 1f, Pitch / 2f );

			if ( RayBox( o, d, half, out var t ) && t < bestT && t < 250f )
			{
				bestT = t;
				best = i;
			}
		}

		return best;
	}

	static bool RayBox( Vector3 o, Vector3 d, Vector3 half, out float t )
	{
		var tMin = float.MinValue;
		var tMax = float.MaxValue;
		t = 0f;

		for ( var axis = 0; axis < 3; axis++ )
		{
			var oa = axis == 0 ? o.x : axis == 1 ? o.y : o.z;
			var da = axis == 0 ? d.x : axis == 1 ? d.y : d.z;
			var ha = axis == 0 ? half.x : axis == 1 ? half.y : half.z;

			if ( MathF.Abs( da ) < 1e-6f )
			{
				if ( oa < -ha || oa > ha ) return false;
				continue;
			}

			var t1 = (-ha - oa) / da;
			var t2 = (ha - oa) / da;
			if ( t1 > t2 ) (t1, t2) = (t2, t1);
			tMin = MathF.Max( tMin, t1 );
			tMax = MathF.Min( tMax, t2 );
			if ( tMin > tMax ) return false;
		}

		if ( tMax < 0f ) return false;
		t = tMin >= 0f ? tMin : 0f;
		return true;
	}

	/// <summary>
	/// Whether <paramref name="slots"/> printers fit on a stock shelf's boards: each board deep and wide enough for a
	/// printer, and room above it for one. Slots from the lowest board that fits. The front faces across the short side.
	/// </summary>
	static bool FitShelf( Model model, int slots, out List<Transform> slotTransforms, out float frontYaw )
	{
		slotTransforms = new();
		var bounds = model.Bounds;
		frontYaw = bounds.Size.x <= bounds.Size.y ? 0f : 90f;

		if ( MathF.Min( bounds.Size.x, bounds.Size.y ) < PrinterSize + 1.5f ) return false;

		List<(float Z, BBox Rect)> boards;
		try
		{
			boards = MerchantShelf.FindBoards( model, bounds )
				.Where( x => MathF.Min( x.Rect.Size.x, x.Rect.Size.y ) >= PrinterSize - 1f )
				.OrderBy( x => x.Z )
				.ToList();
		}
		catch ( Exception )
		{
			return false;
		}

		var facing = Rotation.FromYaw( frontYaw - 90f );
		for ( var i = 0; i < boards.Count && slotTransforms.Count < slots; i++ )
		{
			var (z, rect) = boards[i];
			var above = i + 1 < boards.Count ? boards[i + 1].Z : float.MaxValue;
			if ( above - z < PrinterHeight + 1.5f ) continue;

			slotTransforms.Add( new Transform( new Vector3( rect.Center.x, rect.Center.y, z + PrinterHeight / 2f + 0.25f ), facing ) );
		}

		return slotTransforms.Count >= slots;
	}

	// ---- the built frame, drawn on every peer ----

	bool _built;

	protected override void OnStart()
	{
		EnsureLayout();
		if ( Application.IsDedicatedServer || _built || !string.IsNullOrEmpty( ModelPath ) ) return;
		_built = true;
		BuildFrame();
	}

	void BuildFrame()
	{
		var box = Model.Load( BoxModel );
		if ( box is null || box.IsError ) return;

		var slots = Math.Clamp( Slots, 1, 6 );
		var height = FrameHeight( slots );
		var frame = new Color( 0.09f, 0.1f, 0.12f );
		var steel = new Color( 0.45f, 0.47f, 0.5f );
		var led = new Color( 0.2f, 1f, 0.45f );
		var half = Inner / 2f;

		void Add( string name, Vector3 centre, Vector3 size, Color tint )
		{
			var child = Scene.CreateObject( false );
			child.Name = name;
			child.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
			child.NetworkMode = NetworkMode.Never;
			child.SetParent( GameObject, false );

			var bounds = box.Bounds;
			child.LocalRotation = Rotation.Identity;
			child.LocalScale = new Vector3( size.x / bounds.Size.x, size.y / bounds.Size.y, size.z / bounds.Size.z );
			child.LocalPosition = centre - bounds.Center * child.LocalScale;

			var renderer = child.Components.Create<ModelRenderer>();
			renderer.Model = box;
			renderer.Tint = tint;
			child.Enabled = true;
		}

		// the cabinet: back, sides, base, top
		Add( "Rack back", new Vector3( -half - Wall / 2f, 0f, height / 2f ), new Vector3( Wall, Inner + Wall * 2f, height ), frame );
		Add( "Rack side", new Vector3( 0f, half + Wall / 2f, height / 2f ), new Vector3( Inner, Wall, height ), frame );
		Add( "Rack side", new Vector3( 0f, -half - Wall / 2f, height / 2f ), new Vector3( Inner, Wall, height ), frame );
		Add( "Rack base", new Vector3( -Wall / 2f, 0f, BasePlate / 2f ), new Vector3( Inner + Wall, Inner + Wall * 2f, BasePlate ), frame );
		Add( "Rack top", new Vector3( -Wall / 2f, 0f, height - TopPlate / 2f ), new Vector3( Inner + Wall, Inner + Wall * 2f, TopPlate ), frame );

		// front posts, and a pair of rails under each slot above the base
		foreach ( var y in new[] { half - 1f, -half + 1f } )
			Add( "Rack post", new Vector3( half - 1f, y, height / 2f ), new Vector3( 2f, 2f, height ), steel );

		for ( var i = 1; i < slots; i++ )
		{
			var z = BasePlate + i * Pitch - 0.5f;
			foreach ( var y in new[] { half - 1.5f, -half + 1.5f } )
				Add( "Rack rail", new Vector3( 0f, y, z ), new Vector3( Inner - 2f, 3f, 1f ), steel );
		}

		// a status light strip on the top front edge
		Add( "Rack light", new Vector3( half - 0.4f, 0f, height - TopPlate - 0.6f ), new Vector3( 0.6f, Inner - 8f, 0.8f ), led );
	}

	// ---- placing a new rack (host) ----

	/// <summary>Host: a rack owned by this player on the floor in front of them, front toward them, frozen.</summary>
	public static PrinterRack Spawn( Player owner )
	{
		if ( !Networking.IsHost || !owner.IsValid() || owner.Network.Owner is null ) return null;

		var slots = Math.Clamp( PrinterRules.RackSlots, 1, 6 );

		// the stock shelving when a printer fits on its boards (checked here, once)
		Model shelf = null;
		var frontYaw = 0f;
		if ( !PrinterRules.RackBuiltOnly )
		{
			foreach ( var path in ShelfModels )
			{
				var m = Model.Load( path );
				if ( m is null || m.IsError ) continue;
				if ( !FitShelf( m, slots, out _, out var yaw ) ) continue;

				shelf = m;
				frontYaw = yaw;
				break;
			}
		}

		var connection = owner.Network.Owner;
		var go = Game.ActiveScene.CreateObject( false );
		go.Name = $"Printer rack ({connection.DisplayName})";
		go.Tags.Add( "removable" );

		BBox bounds;
		if ( shelf is not null )
		{
			bounds = shelf.Bounds;
			var renderer = go.Components.Create<ModelRenderer>();
			renderer.Model = shelf;

			var solid = shelf.Physics?.Parts?.Any( p => p.Hulls.Count + p.Spheres.Count + p.Capsules.Count > 0 ) ?? false;
			if ( solid )
			{
				var collider = go.Components.Create<ModelCollider>();
				collider.Model = shelf;
			}
			else
			{
				var collider = go.Components.Create<BoxCollider>();
				collider.Center = bounds.Center;
				collider.Scale = bounds.Size;
			}
		}
		else
		{
			var half = Inner / 2f + Wall;
			bounds = new BBox( new Vector3( -half, -half, 0f ), new Vector3( Inner / 2f, half, FrameHeight( slots ) ) );
			var collider = go.Components.Create<BoxCollider>();
			collider.Center = bounds.Center;
			collider.Scale = bounds.Size;
		}

		// where they look, backed off from a wall by half the rack's depth
		var eyes = owner.EyeTransform;
		var flat = eyes.Forward.WithZ( 0 ).Normal;
		if ( flat.Length.AlmostEqual( 0f ) ) flat = owner.WorldRotation.Forward;

		var depth = MathF.Max( bounds.Size.x, bounds.Size.y );
		var trace = Game.SceneTrace.Ray( eyes.Position, eyes.Position + eyes.Forward * 130f )
			.IgnoreGameObjectHierarchy( owner.GameObject )
			.WithoutTags( "player" )
			.Run();

		var spot = trace.Hit && trace.Normal.z > 0.7f ? trace.EndPosition
			: trace.Hit ? trace.EndPosition - flat * (depth / 2f + 6f)
			: trace.EndPosition;

		var down = Game.SceneTrace.Ray( spot + Vector3.Up * 32f, spot - Vector3.Up * 256f )
			.IgnoreGameObjectHierarchy( owner.GameObject )
			.WithoutTags( "player" )
			.Run();
		if ( down.Hit ) spot = down.EndPosition;

		// front toward the buyer
		var rotation = Rotation.LookAt( -flat, Vector3.Up ) * Rotation.FromYaw( -frontYaw );
		go.WorldRotation = rotation;
		go.WorldPosition = spot - rotation * new Vector3( bounds.Center.x, bounds.Center.y, 0f ) + Vector3.Up * (0.5f - bounds.Mins.z);

		var body = go.Components.Create<Rigidbody>();
		body.MassOverride = 60f;
		body.MotionEnabled = false;

		Ownable.Set( go, connection );

		var rack = go.Components.Create<PrinterRack>();
		rack.Slots = slots;
		rack.Health = MathF.Max( 1f, PrinterRules.RackHealth );
		rack.OwnerName = owner.PlayerData?.DisplayName ?? connection.DisplayName;
		rack.ModelPath = shelf?.ResourcePath ?? "";
		rack.FrontYaw = frontYaw;

		go.Enabled = true;
		go.NetworkSpawn();

		Log.Info( $"[Crime] {connection.DisplayName} placed a printer rack at {go.WorldPosition} ({shelf?.ResourcePath ?? "built frame"}, {slots} slots)" );
		return rack;
	}
}
