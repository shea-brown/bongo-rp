/// <summary>
/// Where a merchant shelf's slots are, and placing a new shelf. Since 2026-12-14 a shelf is assembled from the
/// engine's kitchen shelving's own pieces (its board and corner-post gibs) at our proportions: chest height, every
/// rung the same clear height (2026-12-14: "it's just like it's really tall. It has like this big gap in the
/// middle"; the whole model is 97 tall with boards at 13, 35, 72 and 96). <c>bongo.shelf.model</c> set to a stock
/// model path uses that model whole instead, its rung heights read from its collision (flat hulls, or upward
/// triangles of a mesh; one solid hull falls back to evenly spaced rungs). Worked out on every peer from the synced
/// model, rungs, columns and front, so nothing about the layout goes over the network. Slot index = rung * Columns +
/// column, rung 0 at the bottom.
/// </summary>
public sealed partial class MerchantShelf
{
	// ---- the assembled shelf: the look and the layout numbers (local X is front to back, Y side to side) ----

	/// <summary>One board of the kitchen shelving (28.9 deep, 55.1 wide, 2 thick, centred).</summary>
	const string BoardModel = "models/sbox/kitchen/kitchen_shelving/gibs/kitchen_shelving_01_gib_01.vmdl";

	/// <summary>Its corner posts (2 by 2, 97 tall, centred), gibs 05 to 08: corners -X-Y, -X+Y, +X-Y, +X+Y.</summary>
	const string PostModelPrefix = "models/sbox/kitchen/kitchen_shelving/gibs/kitchen_shelving_01_gib_0";

	const float FrameDepth = 31f;     // post to post, outside, front to back
	const float FrameWidth = 57.2f;   // post to post, outside, side to side
	const float PostInset = 0.9f;     // a post's centre in from the frame's corner
	const float BoardDepth = 28.9f;
	const float BoardWidth = 55.1f;
	const float BoxBoard = 2f;        // board thickness
	const float BottomBoard = 6f;     // top of the lowest board above the floor
	const float RungPitch = 20f;      // board top to board top: 18 clear above every board
	const float PostCap = 1f;         // posts stand this far above the top board

	/// <summary>The assembled shelf's height for this many rungs (67 for the default 4).</summary>
	static float AssembledHeight( int rungs ) => BottomBoard + (Math.Max( 1, rungs ) - 1) * RungPitch + PostCap;

	static float RungTop( int rung ) => BottomBoard + rung * RungPitch;

	/// <summary>One slot's place, in the shelf's local space: <see cref="Base"/> is the middle of its patch of board.</summary>
	public readonly record struct SlotGeom( Vector3 Base, float Width, float Depth, float Height );

	List<SlotGeom> _geoms;
	(Model, int, int, float, bool) _geomKey;

	/// <summary>The shelf's front, in its local space (horizontal, unit).</summary>
	public Vector3 LocalFront => Rotation.FromYaw( FrontYaw ).Forward;

	/// <summary>Along the rungs, in local space (the front's left).</summary>
	public Vector3 LocalSide => Rotation.FromYaw( FrontYaw ).Left;

	/// <summary>Every slot's place (empty while the model isn't known yet).</summary>
	public IReadOnlyList<SlotGeom> Geometry
	{
		get
		{
			var model = GameObject.GetComponent<ModelRenderer>()?.Model;
			var key = (model, Rungs, Columns, FrontYaw, Assembled);
			if ( _geoms is null || key != _geomKey )
			{
				_geomKey = key;
				_geoms = BuildGeometry( model );
			}

			return _geoms;
		}
	}

	List<SlotGeom> BuildGeometry( Model model )
	{
		var list = new List<SlotGeom>();
		var rungs = Math.Max( 1, Rungs );
		var columns = Math.Max( 1, Columns );

		List<(float Z, BBox Rect)> chosen;

		if ( Assembled )
		{
			var board = new BBox( new Vector3( -BoardDepth / 2f, -BoardWidth / 2f, 0f ), new Vector3( BoardDepth / 2f, BoardWidth / 2f, 0f ) );
			chosen = Enumerable.Range( 0, rungs ).Select( r => (RungTop( r ), board) ).ToList();
		}
		else
		{
			if ( model is null || model.IsError ) return list;
			var bounds = model.Bounds;
			chosen = ChooseRungs( FindBoards( model, bounds ), bounds, rungs );
		}

		var front = LocalFront;
		var side = LocalSide;

		for ( var r = 0; r < chosen.Count; r++ )
		{
			var (z, rect) = chosen[r];

			// the top rung is open above: give it the same clear height as the one below
			var pitch = r + 1 < chosen.Count ? chosen[r + 1].Z - z : r > 0 ? z - chosen[r - 1].Z : RungPitch;
			var height = Math.Clamp( pitch - BoxBoard, 4f, 24f );

			// the board's extent along the side and front axes
			Extent( rect, side, out var sMin, out var sMax );
			Extent( rect, front, out var fMin, out var fMax );
			var inset = (sMax - sMin) * 0.06f;
			sMin += inset;
			sMax -= inset;

			var width = (sMax - sMin) / columns;
			var depth = Math.Max( 4f, fMax - fMin );
			var f = (fMin + fMax) / 2f;

			for ( var c = 0; c < columns; c++ )
			{
				var s = sMin + width * (c + 0.5f);
				var origin = side * s + front * f;
				list.Add( new SlotGeom( new Vector3( origin.x, origin.y, z ), width, depth, height ) );
			}
		}

		return list;
	}

	static void Extent( BBox rect, Vector3 axis, out float min, out float max )
	{
		min = float.MaxValue;
		max = float.MinValue;
		foreach ( var corner in new[] { new Vector3( rect.Mins.x, rect.Mins.y, 0 ), new Vector3( rect.Maxs.x, rect.Mins.y, 0 ), new Vector3( rect.Mins.x, rect.Maxs.y, 0 ), new Vector3( rect.Maxs.x, rect.Maxs.y, 0 ) } )
		{
			var d = Vector3.Dot( corner, axis );
			min = MathF.Min( min, d );
			max = MathF.Max( max, d );
		}
	}

	/// <summary>
	/// The rungs to use: the found boards nearest waist height when there are enough (at least two), else evenly
	/// spaced over the model's height. Sorted bottom first.
	/// </summary>
	static List<(float Z, BBox Rect)> ChooseRungs( List<(float Z, BBox Rect)> boards, BBox bounds, int rungs )
	{
		if ( boards.Count >= 2 )
		{
			var waist = bounds.Mins.z + 40f;
			return boards.OrderBy( x => MathF.Abs( x.Z - waist ) ).Take( rungs ).OrderBy( x => x.Z ).ToList();
		}

		var rect = new BBox( bounds.Mins + new Vector3( bounds.Size.x * 0.08f, bounds.Size.y * 0.08f, 0 ), bounds.Maxs - new Vector3( bounds.Size.x * 0.08f, bounds.Size.y * 0.08f, 0 ) );
		var list = new List<(float, BBox)>();
		var h = bounds.Size.z;
		for ( var i = 0; i < rungs; i++ )
		{
			var t = rungs == 1 ? 1f : 0.06f + 0.92f * i / (rungs - 1);
			list.Add( (bounds.Mins.z + h * t, rect) );
		}

		return list;
	}

	/// <summary>
	/// Flat, upward boards in the model's collision: hulls much thinner than they're wide, and level triangles of a
	/// collision mesh grouped by height. Each must cover a good part of the model's footprint (not a post's top).
	/// Merged when within a few units of each other. Also read by PrinterRack.Layout.cs (does a printer fit on the shelving?).
	/// </summary>
	internal static List<(float Z, BBox Rect)> FindBoards( Model model, BBox bounds )
	{
		var found = new List<(float Z, BBox Rect)>();
		var footprint = MathF.Max( 1f, bounds.Size.x * bounds.Size.y );

		try
		{
			foreach ( var part in model.Physics?.Parts ?? [] )
			{
				var t = part.Transform;

				foreach ( var hull in part.Hulls )
				{
					var box = default( BBox );
					var any = false;
					foreach ( var line in hull.GetLines() )
					{
						foreach ( var p in new[] { t.PointToWorld( line.Start ), t.PointToWorld( line.End ) } )
						{
							box = any ? box.AddPoint( p ) : new BBox( p, p );
							any = true;
						}
					}

					if ( !any ) continue;

					var size = box.Size;
					var thin = size.z <= MathF.Max( 4f, 0.25f * MathF.Min( size.x, size.y ) );
					if ( thin && size.x * size.y >= footprint * 0.15f )
						found.Add( (box.Maxs.z, box) );
				}

				foreach ( var mesh in part.Meshes )
				{
					var vertices = mesh.GetVertices();
					var indices = mesh.GetIndices();
					var buckets = new Dictionary<int, (float Area, BBox Box, float Z)>();

					for ( var i = 0; i + 2 < indices.Length; i += 3 )
					{
						var a = t.PointToWorld( vertices[indices[i]] );
						var b = t.PointToWorld( vertices[indices[i + 1]] );
						var c = t.PointToWorld( vertices[indices[i + 2]] );
						var cross = Vector3.Cross( b - a, c - a );
						var area = cross.Length * 0.5f;
						if ( area <= 0.01f || cross.Normal.z < 0.95f ) continue;

						var z = (a.z + b.z + c.z) / 3f;
						var key = (int)MathF.Round( z / 2f );
						var tri = new BBox( a, a ).AddPoint( b ).AddPoint( c );
						buckets[key] = buckets.TryGetValue( key, out var have )
							? (have.Area + area, have.Box.AddBBox( tri ), MathF.Max( have.Z, z ))
							: (area, tri, z);
					}

					foreach ( var bucket in buckets.Values )
						if ( bucket.Area >= footprint * 0.15f ) found.Add( (bucket.Z, bucket.Box) );
				}
			}
		}
		catch ( Exception ex )
		{
			Log.Warning( $"[Trade] Couldn't read the shelf model's collision ({ex.Message}); using even rungs." );
			return new();
		}

		// merge boards a few units apart (a board's top and its rim)
		var merged = new List<(float Z, BBox Rect)>();
		foreach ( var board in found.OrderBy( x => x.Z ) )
		{
			if ( merged.Count > 0 && board.Z - merged[^1].Z < 5f )
			{
				var last = merged[^1];
				merged[^1] = (MathF.Max( last.Z, board.Z ), last.Rect.AddBBox( board.Rect ));
				continue;
			}

			merged.Add( board );
		}

		return merged;
	}

	/// <summary>Every client: which slot the local player's eyes point at, or -1.</summary>
	public int AimedSlot()
	{
		var player = Player.FindLocalPlayer();
		if ( !player.IsValid() ) return -1;

		var eyes = player.EyeTransform;
		var origin = WorldTransform.PointToLocal( eyes.Position );
		var dir = WorldRotation.Inverse * eyes.Forward;
		var front = LocalFront;
		var side = LocalSide;

		var best = -1;
		var bestT = float.MaxValue;
		var geoms = Geometry;
		for ( var i = 0; i < geoms.Count; i++ )
		{
			var g = geoms[i];
			var center = g.Base + Vector3.Up * (g.Height / 2f);
			var rel = origin - center;

			// into the slot's own frame: x along the front, y along the side, z up
			var o = new Vector3( Vector3.Dot( rel, front ), Vector3.Dot( rel, side ), rel.z );
			var d = new Vector3( Vector3.Dot( dir, front ), Vector3.Dot( dir, side ), dir.z );
			var half = new Vector3( g.Depth / 2f + 2f, g.Width / 2f, g.Height / 2f );

			if ( RayBox( o, d, half, out var t ) && t < bestT && t < TradeRules.ShelfReach + 64f )
			{
				bestT = t;
				best = i;
			}
		}

		return best;
	}

	/// <summary>Ray against a box centred on the origin (slab test). Distance along the ray in <paramref name="t"/>.</summary>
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

	// ---- placing a new shelf (host) ----

	/// <summary>Host: a shelf owned by this player, on the floor in front of them, front toward them, frozen. No price or limit.</summary>
	public static MerchantShelf Spawn( Player owner )
	{
		if ( !Networking.IsHost || !owner.IsValid() || owner.Network.Owner is null ) return null;

		// a stock model whole only when bongo.shelf.model names one that loads; else assembled
		Model model = null;
		var path = TradeRules.ShelfModel?.Trim();
		if ( !string.IsNullOrEmpty( path ) )
		{
			var m = Model.Load( path );
			if ( m is not null && !m.IsError ) model = m;
			else Log.Warning( $"[Trade] bongo.shelf.model \"{path}\" didn't load; assembling the shelf instead." );
		}

		var rungs = Math.Clamp( TradeRules.ShelfRungs, 1, 6 );
		var connection = owner.Network.Owner;
		var go = Game.ActiveScene.CreateObject( false );
		go.Name = $"Merchant shelf ({connection.DisplayName})";
		go.Tags.Add( "removable" );

		BBox bounds;
		float frontYaw;
		if ( model is not null )
		{
			bounds = model.Bounds;

			// the front faces across the short side; the convar turns it if the model's open side is the other one
			frontYaw = (bounds.Size.x <= bounds.Size.y ? 0f : 90f) + TradeRules.ShelfModelYaw;

			// a model with fewer boards than rungs (a counter has two) gets one rung per board, so no slot is left without a place
			var boards = FindBoards( model, bounds ).Count;
			if ( boards >= 2 ) rungs = Math.Min( rungs, boards );

			var renderer = go.Components.Create<ModelRenderer>();
			renderer.Model = model;

			// a moving body can't take a collision mesh, so only hulls count (as MediaTv.AddModel decides); else a box on the bounds
			var solid = model.Physics?.Parts?.Any( p => p.Hulls.Count + p.Spheres.Count + p.Capsules.Count > 0 ) ?? false;
			if ( solid )
			{
				var collider = go.Components.Create<ModelCollider>();
				collider.Model = model;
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
			// open on every side, front +X (across the short side)
			bounds = new BBox( new Vector3( -FrameDepth / 2f, -FrameWidth / 2f, 0f ), new Vector3( FrameDepth / 2f, FrameWidth / 2f, AssembledHeight( rungs ) ) );
			frontYaw = 0f;
			BuildAssembled( go, rungs );
		}

		// where they look, backed off from a wall by half the shelf's depth
		var eyes = owner.EyeTransform;
		var flat = eyes.Forward.WithZ( 0 ).Normal;
		if ( flat.Length.AlmostEqual( 0f ) ) flat = owner.WorldRotation.Forward;

		var depth = MathF.Min( bounds.Size.x, bounds.Size.y );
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

		// local front toward the buyer
		var rotation = Rotation.LookAt( -flat, Vector3.Up ) * Rotation.FromYaw( -frontYaw );
		go.WorldRotation = rotation;
		go.WorldPosition = spot - rotation * new Vector3( bounds.Center.x, bounds.Center.y, 0f ) + Vector3.Up * (0.5f - bounds.Mins.z);

		var body = go.Components.Create<Rigidbody>();
		body.MassOverride = 40f;
		body.MotionEnabled = false;

		Ownable.Set( go, connection );

		var shelf = go.Components.Create<MerchantShelf>();
		shelf.OwnerSteamId = (long)connection.SteamId;
		shelf.OwnerName = owner.PlayerData?.DisplayName ?? connection.DisplayName;
		shelf.Rungs = rungs;
		shelf.Columns = Math.Clamp( TradeRules.ShelfColumns, 1, 4 );
		shelf.FrontYaw = frontYaw;
		shelf.Assembled = model is null;

		for ( var i = 0; i < shelf.SlotCount; i++ )
			shelf._slots.Add( new ShelfSlot() );
		shelf.PushStock();

		go.Enabled = true;
		go.NetworkSpawn();

		Log.Info( $"[Trade] {connection.DisplayName} placed a shelf at {go.WorldPosition} ({model?.ResourcePath ?? "assembled"}, {shelf.Rungs}x{shelf.Columns}, front {frontYaw})." );
		return shelf;
	}

	/// <summary>
	/// The assembled shelf: the kitchen shelving's board on every rung and its four corner posts cut to height (each
	/// piece falls back to a tinted dev box if its model doesn't load), one box collider over the lot. Children made
	/// before the shelf's network spawn, so every peer gets them with it.
	/// </summary>
	static void BuildAssembled( GameObject go, int rungs )
	{
		var box = Model.Load( "models/dev/box.vmdl" );
		var boardModel = Model.Load( BoardModel );
		var height = AssembledHeight( rungs );
		var metal = new Color( 0.55f, 0.57f, 0.6f );
		var wood = new Color( 0.42f, 0.32f, 0.22f );

		// fits the model's bounds to this box (centre and size in the shelf's local space)
		void Add( string name, Model model, Vector3 center, Vector3 size, Color tint )
		{
			if ( model is null || model.IsError ) return;

			var child = Game.ActiveScene.CreateObject( false );
			child.Name = name;
			child.SetParent( go, false );
			var bounds = model.Bounds;
			child.LocalScale = new Vector3( size.x / MathF.Max( 0.01f, bounds.Size.x ), size.y / MathF.Max( 0.01f, bounds.Size.y ), size.z / MathF.Max( 0.01f, bounds.Size.z ) );
			child.LocalPosition = center - bounds.Center * child.LocalScale;
			var renderer = child.Components.Create<ModelRenderer>();
			renderer.Model = model;
			renderer.Tint = tint;
			child.Enabled = true;
		}

		var corners = new[] { (-1f, -1f), (-1f, 1f), (1f, -1f), (1f, 1f) };
		for ( var i = 0; i < corners.Length; i++ )
		{
			var (x, y) = corners[i];
			var center = new Vector3( x * (FrameDepth / 2f - PostInset), y * (FrameWidth / 2f - PostInset), height / 2f );
			var post = Model.Load( $"{PostModelPrefix}{5 + i}.vmdl" );
			if ( post is not null && !post.IsError )
				Add( "Post", post, center, post.Bounds.Size.WithZ( height ), Color.White );
			else
				Add( "Post", box, center, new Vector3( 1.8f, 1.8f, height ), metal );
		}

		var stock = boardModel is not null && !boardModel.IsError;
		for ( var r = 0; r < rungs; r++ )
		{
			var center = new Vector3( 0f, 0f, RungTop( r ) - BoxBoard / 2f );
			var size = new Vector3( BoardDepth, BoardWidth, BoxBoard );
			Add( "Board", stock ? boardModel : box, center, size, stock ? Color.White : wood );
		}

		var collider = go.Components.Create<BoxCollider>();
		collider.Center = new Vector3( 0f, 0f, height / 2f );
		collider.Scale = new Vector3( FrameDepth, FrameWidth, height );
	}
}
