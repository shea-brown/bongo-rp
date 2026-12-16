using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Sandbox;

/// <summary>
/// Bus stop glass you can shoot out and drive through (2026-12-09: "it feels as though maybe you should be
/// able to kind of shatter through the bus stops"). docs/world-react.md, "Bus stops".
///
/// Rockford's 9 shelters are <c>models/rp_koski/busstop.vmdl</c> map props: a ModelRenderer and one ModelCollider
/// (a single static physics mesh, glass included), no Rigidbody. On every peer, when <see cref="BreakableWindows"/>
/// builds the map's glass, each shelter gets:
/// <list type="bullet">
/// <item>its ModelCollider switched off, and our own boxes in its place (<see cref="FrameName"/>): the roof slab and
/// the five posts, measured in the editor (2026-12-10). The bench never had collision.</item>
/// <item>three ordinary <see cref="GlassPane"/>s where its glass is: the back wall in two halves either side of the
/// centre post, and the -x end (the +x end and the front are open). They are the same panes as a building's
/// windows: shot, smashed, driven through, shards, the same regrow after <see cref="WindowRegistry.RepairSeconds"/>.</item>
/// <item>on clients, the model's own glass (material <c>lasi_3</c>, one slot shared by every glass face) hidden
/// from the start with a see-through copy of it, so the panes draw the glass instead, each on its own, with the
/// model's own glass material and texture mapping (read from the render mesh; stretched once per pane if that
/// can't be read).</item>
/// </list>
/// No bay is wide enough for a car: the Saba's body is 84 across and the gaps between the posts are about 84 (back)
/// and 56 (the -x end). So the posts give way to a car going faster than <see cref="BusStopFrame.CarPassSpeed"/>
/// (on the peer simulating it, the host), and the car ploughs through the glass; a slower car stops at them.
/// </summary>
public static class BusStopGlass
{
	/// <summary>The child object of a shelter holding our roof collider (and, under it, the posts).</summary>
	public const string FrameName = "bongo bus stop frame";
	public const string PostsName = "bongo bus stop posts";

	/// <summary>The glass material's name in the model (Finnish "lasi", glass).</summary>
	const string GlassMaterialName = "lasi_3";

	/// <summary>A sheet of glass in the shelter's own frame (x along it, +y the back, z up, the ground at -64).</summary>
	readonly record struct PaneSpec( string Name, Vector3 Center, Vector3 Normal, float Width, float Height, float Half );

	// Measured at stop E (docs/world-react.md, "Measured in the editor"): back glass in the plane y 30..31, x -86..86;
	// side glass in the plane x -87..-86, y -30..30; both from z -48 up to the roof's underside at about 44.
	// The back is split at the centre post (x 0), which hides the seam.
	static readonly PaneSpec[] Panes =
	{
		new( "back-a", new Vector3( -43f, 30.5f, -2f ), Vector3.Left, 86f, 92f, 0.5f ),
		new( "back-b", new Vector3( 43f, 30.5f, -2f ), Vector3.Left, 86f, 92f, 0.5f ),
		new( "side", new Vector3( -86.5f, 0f, -2f ), Vector3.Forward, 60f, 92f, 0.5f ),
	};

	/// <summary>Roof slab, z about 46..52 over the whole footprint, overhanging to x ±96.</summary>
	static readonly (Vector3 Center, Vector3 Size) Roof = (new Vector3( 0f, 0f, 49f ), new Vector3( 192f, 80f, 6f ));

	/// <summary>Posts at the corners and the centre back, from the ground (-64) to the roof (46).</summary>
	static readonly Vector3[] PostCenters =
	{
		new( -88f, -30f, -9f ), new( 88f, -30f, -9f ), new( -88f, 30f, -9f ), new( 88f, 30f, -9f ), new( 0f, 28f, -9f ),
	};

	static readonly Vector3 PostSize = new( 4f, 4f, 110f );

	/// <summary>The see-through copy of the model's glass, per glass material (one on Rockford).</summary>
	static readonly Dictionary<Material, Material> _hidden = new();

	/// <summary>The glass triangles of the render mesh (model space, with their UVs), per model.</summary>
	static readonly Dictionary<Model, List<Triangle>> _triangles = new();

	readonly record struct Triangle( Vector3 A, Vector3 B, Vector3 C, Vector2 Ua, Vector2 Ub, Vector2 Uc );

	public sealed class Result
	{
		public List<GlassPane> Panes = new();
		public int Shelters;
		public int Skipped;

		/// <summary>Panes whose texture mapping came from the model's own glass (the rest are stretched).</summary>
		public int Fitted;
		public bool Hidden;
	}

	/// <summary>Turns every bus stop in the scene into a frame of boxes plus breakable panes. Same on every peer.</summary>
	public static Result Build( Scene scene )
	{
		var result = new Result();
		var draw = !Application.IsDedicatedServer && !Application.IsHeadless;

		var shelters = new List<ModelRenderer>();
		foreach ( var renderer in scene.GetAllComponents<ModelRenderer>() )
		{
			if ( renderer.IsValid() && IsBusStop( renderer.Model ) && renderer.GameObject.Components.Get<Rigidbody>( FindMode.EverythingInSelf ) is null )
				shelters.Add( renderer );
		}

		if ( shelters.Count == 0 )
			return result;

		foreach ( var renderer in shelters )
		{
			var go = renderer.GameObject;

			// the panes and boxes are measured at scale 1; a scaled one would get glass where it has none
			var scale = go.WorldScale;
			if ( MathF.Abs( scale.x - 1f ) > 0.01f || MathF.Abs( scale.y - 1f ) > 0.01f || MathF.Abs( scale.z - 1f ) > 0.01f )
			{
				result.Skipped++;
				continue;
			}

			result.Shelters++;

			// collision: ours instead of the model's single mesh (decided by the model alone, so every peer agrees)
			foreach ( var collider in go.Components.GetAll<ModelCollider>( FindMode.EverythingInSelfAndDescendants ) )
				collider.Enabled = false;

			EnsureFrame( scene, go );

			// the model's glass: hidden here, drawn by the panes
			var glass = GlassMaterial( renderer.Model, out var slots );
			if ( draw && glass is not null )
				result.Hidden |= HideGlass( renderer, glass, slots );

			var triangles = draw ? GlassTriangles( renderer.Model ) : null;

			foreach ( var spec in Panes )
			{
				var pane = MakePane( scene, go, spec, glass, triangles, out var fitted );
				result.Panes.Add( pane );
				if ( fitted )
					result.Fitted++;
			}
		}

		Log.Info( $"BusStopGlass: {result.Shelters} bus stops, {result.Panes.Count} glass panes ({result.Fitted} mapped like the model's glass"
			+ $"{(draw ? result.Hidden ? ", the model's glass hidden" : ", the model's glass NOT hidden" : "")}); posts give way to cars over "
			+ $"{BusStopFrame.CarPassSpeed / 17.6f:0} mph{(result.Skipped > 0 ? $"; {result.Skipped} scaled ones left alone" : "")}" );

		return result;
	}

	/// <summary>rp_koski's bus stop by file name (paths differ between machines; MapDoors' rule) and its folder.</summary>
	static bool IsBusStop( Model model )
	{
		var path = model?.ResourcePath;
		if ( string.IsNullOrEmpty( path ) )
			path = model?.Name;
		if ( string.IsNullOrEmpty( path ) )
			return false;

		path = path.Replace( '\\', '/' );
		var name = Path.GetFileNameWithoutExtension( path );
		if ( name.EndsWith( "_c", StringComparison.OrdinalIgnoreCase ) )
			name = name[..^2];

		return name.Equals( "busstop", StringComparison.OrdinalIgnoreCase )
			&& path.IndexOf( "rp_koski/", StringComparison.OrdinalIgnoreCase ) >= 0;
	}

	/// <summary>The roof and posts, once per shelter (a hotload or a second build finds them already there).</summary>
	static void EnsureFrame( Scene scene, GameObject shelter )
	{
		if ( shelter.Children.Any( c => c.IsValid() && c.Name == FrameName ) )
			return;

		var frame = scene.CreateObject();
		frame.Name = FrameName;
		frame.NetworkMode = NetworkMode.Never;
		frame.SetParent( shelter, false );
		frame.LocalPosition = Vector3.Zero;
		frame.LocalRotation = Rotation.Identity;
		frame.LocalScale = Vector3.One;

		var metal = Surface.FindByName( "metal" );
		AddBox( frame, Roof.Center, Roof.Size, metal );
		frame.Components.Create<BusStopFrame>();

		var posts = scene.CreateObject();
		posts.Name = PostsName;
		posts.NetworkMode = NetworkMode.Never;
		posts.SetParent( frame, false );
		posts.LocalPosition = Vector3.Zero;
		posts.LocalRotation = Rotation.Identity;
		posts.LocalScale = Vector3.One;

		foreach ( var center in PostCenters )
			AddBox( posts, center, PostSize, metal );
	}

	static void AddBox( GameObject go, Vector3 center, Vector3 size, Surface surface )
	{
		var box = go.Components.Create<BoxCollider>();
		box.Center = center;
		box.Scale = size;
		box.Static = true;
		if ( surface is not null )
			box.Surface = surface;
	}

	/// <summary>The model's glass material and every slot it fills (null when the model has none: not our shelter).</summary>
	static Material GlassMaterial( Model model, out List<int> slots )
	{
		slots = new List<int>();
		var materials = model?.Materials;
		if ( materials is not { } list || list.IsDefaultOrEmpty )
			return null;

		Material glass = null;
		for ( var i = 0; i < list.Length; i++ )
		{
			var material = list[i];
			var name = material?.ResourcePath ?? material?.Name;
			if ( name is null || name.IndexOf( GlassMaterialName, StringComparison.OrdinalIgnoreCase ) < 0 )
				continue;

			glass ??= material;
			slots.Add( i );
		}

		return glass;
	}

	/// <summary>
	/// Puts a see-through copy of the glass on its slots: the same material with a colour texture whose alpha is 0
	/// (the glass is translucent, <c>complex.shader</c> with F_TRANSLUCENT, alpha from its colour texture). Made
	/// once per material; the override is local, the map's props aren't networked.
	/// </summary>
	static bool HideGlass( ModelRenderer renderer, Material glass, List<int> slots )
	{
		if ( !_hidden.TryGetValue( glass, out var hidden ) || hidden is null )
		{
			try
			{
				hidden = glass.CreateCopy();
				if ( hidden is not null )
				{
					var bitmap = new Bitmap( 4, 4 );
					bitmap.Clear( Color.Transparent );
					hidden.Set( "g_tColor", bitmap.ToTexture( false ) );
					hidden.Set( "g_flOpacityScale", 0f );
				}
			}
			catch ( Exception e )
			{
				Log.Warning( $"BusStopGlass: couldn't make a see-through copy of {glass.ResourcePath}: {e.Message}" );
				hidden = null;
			}

			_hidden[glass] = hidden;
		}

		if ( hidden is null )
			return false;

		foreach ( var slot in slots )
			renderer.Materials.SetOverride( slot, hidden );

		return true;
	}

	/// <summary>The sheets each shelter has, by the name in their key.</summary>
	public static IEnumerable<string> PaneNames => Panes.Select( p => p.Name );

	/// <summary>The key of a shelter's pane (the same on every peer).</summary>
	public static string PaneKey( GameObject shelter, string name ) => Key( shelter.WorldPosition ) + ":" + name;

	static GlassPane MakePane( Scene scene, GameObject shelter, PaneSpec spec, Material glass, List<Triangle> triangles, out bool fitted )
	{
		var key = PaneKey( shelter, spec.Name );
		var localRotation = Rotation.LookAt( spec.Normal, Vector3.Up );
		var origin = shelter.WorldTransform.PointToWorld( spec.Center );

		var go = scene.CreateObject();

		// the same id on every peer, so a client's shot on it reaches the host (BuildingGlass.PaneId)
		go.Deserialize( new JsonObject { ["__guid"] = JsonValue.Create( BuildingGlass.PaneId( key ) ), ["Name"] = $"glass pane {key}", ["Enabled"] = true } );
		go.NetworkMode = NetworkMode.Never;
		go.Tags.Add( "glass" );

		// not under the map (explosions trace to the root of what they damage); the pane follows its shelter instead
		go.WorldPosition = origin;
		go.WorldRotation = shelter.WorldRotation * localRotation;
		go.WorldScale = Vector3.One;

		var hw = spec.Width * 0.5f;
		var hh = spec.Height * 0.5f;
		var piece = new[] { new Vector2( -hw, -hh ), new Vector2( hw, -hh ), new Vector2( hw, hh ), new Vector2( -hw, hh ) };

		var uv = FitUv( triangles, spec, localRotation );
		fitted = uv.IsSet;
		if ( !fitted )
		{
			// the texture once across the pane, top at v 0
			uv = GlassUv.Fit( piece, new[] { new Vector2( 0f, 1f ), new Vector2( 1f, 1f ), new Vector2( 1f, 0f ), new Vector2( 0f, 0f ) } );
		}

		var material = glass ?? Material.Load( "materials/default/white.vmat" );
		var pane = go.Components.Create<GlassPane>();
		pane.Setup( key, new List<Vector2[]> { piece }, spec.Half, material, origin, shelter, GlassType.Normal, uv );
		return pane;
	}

	/// <summary>A pane's key: the shelter's rounded position and which sheet it is.</summary>
	static string Key( Vector3 p ) =>
		// invariant culture: a Swedish client would otherwise write its minus sign differently from the server
		"busstop:" + string.Join( ",", ((int)MathF.Round( p.x )).ToString( CultureInfo.InvariantCulture ),
			((int)MathF.Round( p.y )).ToString( CultureInfo.InvariantCulture ),
			((int)MathF.Round( p.z )).ToString( CultureInfo.InvariantCulture ) );

	// ---------------------------------------------------------------------------------------------
	// The model's own texture mapping for its glass

	/// <summary>Smallest render triangle taken for glass, in square units (see <see cref="GlassTriangles"/>).</summary>
	const float MinGlassTriangle = 1000f;

	/// <summary>Whether a model-space point lies on one of the shelter's glass sheets.</summary>
	static bool OnGlass( Vector3 p )
	{
		if ( p.z < -66f || p.z > 50f )
			return false;

		var back = MathF.Abs( p.y - 30.5f ) <= 1.5f && MathF.Abs( p.x ) <= 90f;
		var side = MathF.Abs( p.x + 86.5f ) <= 1.5f && MathF.Abs( p.y ) <= 33f;
		return back || side;
	}

	/// <summary>
	/// The render mesh's big triangles lying on a glass sheet (model space, with their UVs). The engine's per-draw
	/// call readers aren't open to game code, so this reads the whole mesh (<c>Model.GetVertices</c>, marked
	/// experimental) and picks the glass by shape: every corner on a sheet, and big (a glass half is about 4,000
	/// square units a triangle, a post's face a few hundred). Empty if it can't be read.
	/// </summary>
	static List<Triangle> GlassTriangles( Model model )
	{
		if ( model is null )
			return null;

		if ( _triangles.TryGetValue( model, out var cached ) )
			return cached;

		var triangles = new List<Triangle>();
		try
		{
			var vertices = model.GetVertices();
			var indices = model.GetIndices();
			if ( vertices is not null && indices is not null )
			{
				for ( var i = 0; i + 2 < indices.Length; i += 3 )
				{
					var ia = (int)indices[i];
					var ib = (int)indices[i + 1];
					var ic = (int)indices[i + 2];
					if ( ia < 0 || ib < 0 || ic < 0 || ia >= vertices.Length || ib >= vertices.Length || ic >= vertices.Length )
						continue;

					var a = vertices[ia];
					var b = vertices[ib];
					var c = vertices[ic];
					if ( !OnGlass( a.Position ) || !OnGlass( b.Position ) || !OnGlass( c.Position ) )
						continue;

					if ( Vector3.Cross( b.Position - a.Position, c.Position - a.Position ).Length * 0.5f < MinGlassTriangle )
						continue;

					triangles.Add( new Triangle( a.Position, b.Position, c.Position,
						new Vector2( a.TexCoord0.x, a.TexCoord0.y ), new Vector2( b.TexCoord0.x, b.TexCoord0.y ), new Vector2( c.TexCoord0.x, c.TexCoord0.y ) ) );
				}
			}
		}
		catch ( Exception e )
		{
			Log.Warning( $"BusStopGlass: couldn't read the glass of {model.ResourcePath} ({e.Message}); its texture is stretched across each pane" );
			triangles.Clear();
		}

		_triangles[model] = triangles;
		return triangles;
	}

	/// <summary>The mapping of the first model triangle lying on this pane's sheet, in the pane's (u, v).</summary>
	static GlassUv FitUv( List<Triangle> triangles, PaneSpec spec, Rotation localRotation )
	{
		if ( triangles is null || triangles.Count == 0 )
			return default;

		var u = localRotation.Left;
		var v = localRotation.Up;
		var hw = spec.Width * 0.5f + 1f;
		var hh = spec.Height * 0.5f + 1f;
		var points = new Vector2[3];
		var uvs = new Vector2[3];

		foreach ( var t in triangles )
		{
			var a = t.A - spec.Center;
			var b = t.B - spec.Center;
			var c = t.C - spec.Center;
			var limit = spec.Half + 0.75f;
			if ( MathF.Abs( Vector3.Dot( a, spec.Normal ) ) > limit || MathF.Abs( Vector3.Dot( b, spec.Normal ) ) > limit || MathF.Abs( Vector3.Dot( c, spec.Normal ) ) > limit )
				continue;

			points[0] = new Vector2( Vector3.Dot( a, u ), Vector3.Dot( a, v ) );
			points[1] = new Vector2( Vector3.Dot( b, u ), Vector3.Dot( b, v ) );
			points[2] = new Vector2( Vector3.Dot( c, u ), Vector3.Dot( c, v ) );

			// overlapping the pane (a full-width sheet's triangle maps both halves of the back)
			var minU = MathF.Min( points[0].x, MathF.Min( points[1].x, points[2].x ) );
			var maxU = MathF.Max( points[0].x, MathF.Max( points[1].x, points[2].x ) );
			var minV = MathF.Min( points[0].y, MathF.Min( points[1].y, points[2].y ) );
			var maxV = MathF.Max( points[0].y, MathF.Max( points[1].y, points[2].y ) );
			if ( maxU < -hw || minU > hw || maxV < -hh || minV > hh )
				continue;

			uvs[0] = t.Ua;
			uvs[1] = t.Ub;
			uvs[2] = t.Uc;
			var fit = GlassUv.Fit( points, uvs );
			if ( fit.IsSet )
				return fit;
		}

		return default;
	}
}

/// <summary>
/// On a bus stop's frame (<see cref="BusStopGlass"/>): lets a fast car through the posts. No gap between them is
/// as wide as a car, so without this a car would smash the glass and stop dead on a post. Wherever a car is
/// simulated (the host), the posts' colliders go off while a car faster than <see cref="CarPassSpeed"/> is about
/// to reach the shelter, and come back once no car has been in it for <see cref="ReopenSeconds"/> (not while one
/// is still inside, so a post never appears in a car). Players and bullets always meet the posts.
/// </summary>
public sealed class BusStopFrame : Component
{
	/// <summary>15 mph, the street lamps' knock speed (WorldReact): slower than this, a post stops the car.</summary>
	public const float CarPassSpeed = 15f * 17.6f;

	const float Lookahead = 0.15f;
	const float ReopenSeconds = 0.5f;

	/// <summary>The shelter's footprint in its own frame, posts included, up to the roof.</summary>
	static readonly BBox Footprint = new( new Vector3( -92f, -34f, -64f ), new Vector3( 92f, 34f, 46f ) );

	GameObject _posts;
	RealTimeSince _sinceCar;

	GameObject Posts()
	{
		if ( _posts.IsValid() )
			return _posts;

		_posts = GameObject.Children.FirstOrDefault( c => c.IsValid() && c.Name == BusStopGlass.PostsName );
		return _posts;
	}

	protected override void OnFixedUpdate()
	{
		var posts = Posts();
		if ( posts is null )
			return;

		var fast = false;
		var inside = false;
		var transform = WorldTransform;

		foreach ( var vehicle in Scene.GetAll<FourWheelVehicle>() )
		{
			if ( !vehicle.IsValid() || !vehicle.Active )
				continue;

			var body = vehicle.GetComponent<Rigidbody>();
			if ( !body.IsValid() || body.IsProxy || body.PhysicsBody is null )
				continue;

			var velocity = body.Velocity;
			var bounds = body.PhysicsBody.GetBounds();
			if ( (bounds.Center - transform.Position).WithZ( 0f ).Length > 400f + velocity.Length * Lookahead )
				continue;

			// the car's box and where it will be shortly, in the shelter's frame
			var ahead = velocity * Lookahead;
			var mins = new Vector3( float.MaxValue );
			var maxs = new Vector3( float.MinValue );
			for ( var i = 0; i < 16; i++ )
			{
				var corner = new Vector3( (i & 1) == 0 ? bounds.Mins.x : bounds.Maxs.x, (i & 2) == 0 ? bounds.Mins.y : bounds.Maxs.y, (i & 4) == 0 ? bounds.Mins.z : bounds.Maxs.z );
				if ( (i & 8) != 0 )
					corner += ahead;

				var local = transform.PointToLocal( corner );
				mins = Vector3.Min( mins, local );
				maxs = Vector3.Max( maxs, local );
			}

			if ( maxs.x < Footprint.Mins.x || mins.x > Footprint.Maxs.x || maxs.y < Footprint.Mins.y || mins.y > Footprint.Maxs.y
				|| maxs.z < Footprint.Mins.z || mins.z > Footprint.Maxs.z )
				continue;

			inside = true;
			if ( velocity.Length < CarPassSpeed )
				continue;

			fast = true;

			var world = BBox.FromPoints( new[] { bounds.Mins, bounds.Maxs, bounds.Mins + ahead, bounds.Maxs + ahead } );
			BreakAhead( world, velocity, body.PhysicsBody.Mass );
		}

		if ( fast || (inside && !posts.Enabled) )
			_sinceCar = 0;

		if ( fast && posts.Enabled )
			posts.Enabled = false;
		else if ( !posts.Enabled && !inside && _sinceCar > ReopenSeconds )
			posts.Enabled = true;
	}

	/// <summary>
	/// A fast car whose box (with <see cref="Lookahead"/> of its motion) reaches a pane brings the whole pane down
	/// before it touches it (bus shelter glass is toughened: it goes all at once), whichever way it comes.
	/// <list type="bullet">
	/// <item>Driving into it: <see cref="BreakableWindows"/>' own check cuts a car-shaped hole, but it keeps a thin
	/// jagged rim on the pane's sides and top (<c>GlassPane.RemoveKeepingRim</c>; only the sill is cleared for a
	/// box hit). A bus stop pane is narrower than a car (the glass end is 60 across, the Saba 84), so that rim stood
	/// in the car's path and stopped it dead; the engine's impact damage then chipped at it for a second or more
	/// (2026-12-10, coordinator's test: "hits 41"). Its body list is also refreshed only once a second, so a car
	/// spawned just before wasn't seen at all.</item>
	/// <item>Along or across its edge (the shelter is 60 deep, a car 84 wide: one going in at the glass end
	/// overlaps the back glass side-on): the windows' check only breaks glass a body moves towards, so the car
	/// would scrape along the pane and be shoved sideways.</item>
	/// </list>
	/// A box over the whole pane leaves less than <see cref="GlassPane.BreakFraction"/> in the frame, so the host
	/// brings the rest down in the same call (<see cref="WindowRegistry.HostAddHit"/>): broken, no collision.
	/// </summary>
	void BreakAhead( BBox car, Vector3 velocity, float mass )
	{
		var windows = BreakableWindows.Current;
		if ( windows is null || GameObject.Parent is not { } shelter || !shelter.IsValid() )
			return;

		foreach ( var name in BusStopGlass.PaneNames )
		{
			var pane = windows.Pane( BusStopGlass.PaneKey( shelter, name ) );
			if ( !pane.IsValid() || pane.IsBroken || pane.IsPredicted || !pane.HasGlass )
				continue;

			// does the car's box reach the pane's slab?
			var transform = pane.WorldTransform;
			var near = float.MaxValue;
			var far = float.MinValue;
			for ( var i = 0; i < 8; i++ )
			{
				var corner = new Vector3( (i & 1) == 0 ? car.Mins.x : car.Maxs.x, (i & 2) == 0 ? car.Mins.y : car.Maxs.y, (i & 4) == 0 ? car.Mins.z : car.Maxs.z );
				var x = transform.PointToLocal( corner ).x;
				near = MathF.Min( near, x );
				far = MathF.Max( far, x );
			}

			var slab = pane.HalfThickness + 1f;
			if ( far < -slab || near > slab )
				continue;

			var (footCenter, half) = pane.Footprint( car );
			var outline = pane.Outline;
			if ( footCenter.x + half.x < outline.Min.x || footCenter.x - half.x > outline.Max.x
				|| footCenter.y + half.y < outline.Min.y || footCenter.y - half.y > outline.Max.y )
				continue;

			// the whole pane, pushed away from the side the car is on
			var center = transform.PointToLocal( car.Center ).x;
			var flags = GlassPane.FlagArea | GlassPane.FlagBox | (center > 0f ? GlassPane.FlagReverse : 0);
			var radius = outline.Size * 0.5f + new Vector2( 2f, 2f );
			pane.PredictBreak();
			windows.RequestHit( pane, outline.Center, flags, radius, GlassHitKind.Body, mass * velocity.Length );
		}
	}
}
