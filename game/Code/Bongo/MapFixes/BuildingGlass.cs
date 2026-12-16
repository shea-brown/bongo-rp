using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using Sandbox;

/// <summary>
/// Turns the map's glass into <see cref="GlassPane"/>s, on every peer, once per map load (2026-12-03).
///
/// Rockford's glass is faces of the building meshes (MeshComponents converted from the old GMod map), with
/// glass materials (<c>ocrp/glass2</c>, <c>glass/glasswindow011a</c>, the bank's GTA IV glass, ...). A real
/// pane is a thin slab: a face on each side, parallel, 1 to 8 units apart (the window_square_8/wide_8 props
/// are only frames; their glass is such a slab in the building mesh behind them). Single-sided glass faces
/// are left alone on purpose: they are facade textures (<c>agency/glass/extwindow2</c>, skyscraper windows
/// painted on walls), illuminated blinds, a sign, or the edge strips of func_illusionary panels whose glass
/// was never converted; cutting those would open holes into nothing.
///
/// Faces are grouped into slabs (parallel within 10 units and overlapping, or coplanar and sharing an edge),
/// each slab's faces are removed from their building meshes (the mesh is rebuilt and toggled so its
/// collision follows, see DEVELOPING.md), and a pane object is put in their place with the same material.
/// Keys come from the pane's rounded centre and are sorted, so every peer builds the same keys.
/// From the 2026-12-03 map files (an offline replay of this grouping): 661 glass faces, 586 of them in 281
/// slabs (171 behind window props, 110 built into buildings: ocrp/glass2, glasswindow011a, the bank's
/// glass), 75 single-sided faces left in place.
///
/// A slab that the building's posts, transoms or walls pass through is split into the sections you can see
/// (<see cref="GlassSections"/>, 2026-12-09): the 281 slabs make 440 panes.
///
/// Glass types (2026-12-09): each pane gets the type of the first building box in the map's
/// <see cref="DoorRules.GlassAreas"/> containing its centre (ordinary when none). A box can also name materials
/// that are glass there although their path doesn't say so (<see cref="GlassArea.AlsoGlass"/>): Rockford's fire
/// and EMS station windows are <c>ocrp/urban/window3</c>, 18 slabs that were left in the building and felt like a
/// wall. Those panes keep the face's own texture mapping (the window drawing is fitted to the face).
/// </summary>
public static class BuildingGlass
{
	/// <summary>Faces further apart than this aren't one sheet of glass.</summary>
	const float MaxThickness = 10f;

	sealed class Face
	{
		public MeshComponent Component;
		public HalfEdgeMesh.FaceHandle Handle;
		public Vector3[] Points;
		public Vector3 Normal;
		public Vector3 Canonical;
		public float Plane;
		public Vector3 U, V;
		public float MinU, MaxU, MinV, MaxV;
		public Material Material;

		/// <summary>The face's own texture coordinates, per point; only for a box's extra glass materials (<see cref="GlassArea.AlsoGlass"/>).</summary>
		public Vector2[] TexCoords;
	}

	public sealed class Result
	{
		public List<GlassPane> Panes = new();
		public int GlassFaces;
		public int CutFaces;
		public int MeshesEdited;
		public int LeftAlone;
		public int AtWindowProps;
		public int Remembered;

		/// <summary>Slabs split into sections by the building around them, and the panes they made.</summary>
		public int SplitSlabs;
		public int SplitPanes;

		/// <summary>Panes by glass type (the rest are ordinary), and panes made from a box's extra glass materials.</summary>
		public int Laminated;
		public int Bulletproof;
		public int ExtraGlass;
	}

	/// <summary>A slab found in the map: everything needed to put its pane back without the mesh faces.</summary>
	sealed class Slab
	{
		public string Key;
		public Vector3 Origin;
		public Rotation Rotation;
		public float Half;
		public List<Vector2[]> Pieces;
		public Material Material;
		public Guid[] Meshes;

		/// <summary>The whole slab's centre, before it was split into sections: where its window-frame prop is.</summary>
		public Vector3 FrameOrigin;

		/// <summary>The face's own texture mapping, for a box's extra glass materials; unset for plain glass (tiled).</summary>
		public GlassUv Uv;
	}

	/// <summary>A building mesh we cut: how many glass faces it had left, and the slabs that came out of it.</summary>
	sealed class CutMesh
	{
		public int GlassLeft;
		public readonly List<Slab> Slabs = new();
	}

	/// <summary>
	/// Meshes already cut, by MeshComponent id (the map file's, so the same on every load). The editor keeps
	/// a map's edited meshes across Play restarts, so the second Play finds the glass faces gone (0 panes,
	/// 2026-12-03); then the slabs remembered here put the panes back. A mesh that has its glass again
	/// (a fresh load) is cut afresh. Statics reset on a code hotload: after one, an editor restart is still
	/// needed to see glass in a new Play.
	/// </summary>
	static readonly Dictionary<Guid, CutMesh> _cut = new();

	public static Result Build( Scene scene )
	{
		var result = new Result();

		// the map's glass types per building, and materials that count as glass in some building
		var areas = DoorRules.ForScene( scene )?.GlassAreas;

		// meshes still cut from an earlier load reuse their slabs; the rest are read afresh
		var meshes = new Dictionary<Guid, MeshComponent>();
		var remembered = new List<Slab>();
		var rememberedSet = new HashSet<Slab>();
		var faces = new List<Face>();
		foreach ( var component in scene.GetAllComponents<MeshComponent>() )
		{
			if ( component?.Mesh is null )
				continue;

			meshes[component.Id] = component;
			var meshFaces = CollectFaces( component, areas );
			if ( _cut.TryGetValue( component.Id, out var cut ) )
			{
				if ( meshFaces.Count == cut.GlassLeft )
				{
					foreach ( var slab in cut.Slabs )
					{
						if ( rememberedSet.Add( slab ) )
							remembered.Add( slab );
					}

					continue;
				}

				_cut.Remove( component.Id );
			}

			faces.AddRange( meshFaces );
		}

		result.GlassFaces = faces.Count;

		var fresh = new List<Slab>();
		List<GlassSections.Solid> solids = null;
		var cutFaces = new List<Face>();
		foreach ( var group in Group( faces ) )
		{
			if ( !TryMakeSlab( group, out var origin, out var rotation, out var half, out var pieces, out var uv ) )
			{
				result.LeftAlone += group.Count;
				continue;
			}

			cutFaces.AddRange( group );
			var material = group.FirstOrDefault( f => Vector3.Dot( f.Normal, rotation.Forward ) > 0f )?.Material ?? group[0].Material;
			var ids = group.Select( f => f.Component.Id ).Distinct().ToArray();

			// one pane per section the building draws around this glass (posts, transoms, walls in front of it)
			solids ??= CollectSolids( scene, areas );
			var sections = GlassSections.Split( origin, rotation, pieces, solids );
			if ( sections is not null )
			{
				result.SplitSlabs++;
				result.SplitPanes += sections.Count;
			}

			foreach ( var (center, sectionPieces) in sections ?? new List<GlassSections.Section> { new( Vector2.Zero, pieces ) } )
			{
				var at = origin + rotation.Left * center.x + rotation.Up * center.y;
				fresh.Add( new Slab
				{
					Key = Key( at ),
					Origin = at,
					FrameOrigin = origin,
					Rotation = rotation,
					Half = half,
					Pieces = sectionPieces,
					Material = material,
					Meshes = ids,
					Uv = uv.Shift( center ),
				} );
			}
		}

		// cut the fresh slabs' faces out of the building meshes, and remember what we did
		var byMesh = new Dictionary<MeshComponent, List<HalfEdgeMesh.FaceHandle>>();
		foreach ( var face in cutFaces )
		{
			if ( !byMesh.TryGetValue( face.Component, out var list ) )
				byMesh[face.Component] = list = new List<HalfEdgeMesh.FaceHandle>();

			list.Add( face.Handle );
		}

		foreach ( var (component, handles) in byMesh )
		{
			if ( !component.IsValid() || component.Mesh is null )
				continue;

			component.Mesh.RemoveFaces( handles );
			component.RebuildMesh();
			component.Enabled = false;
			component.Enabled = true;
			result.MeshesEdited++;
			result.CutFaces += handles.Count;

			_cut[component.Id] = new CutMesh { GlassLeft = CollectFaces( component, areas ).Count };
		}

		foreach ( var slab in fresh )
		{
			foreach ( var id in slab.Meshes )
			{
				if ( _cut.TryGetValue( id, out var cut ) )
					cut.Slabs.Add( slab );
			}
		}

		// remembered slabs only where all their meshes are in this scene
		var slabs = new List<Slab>( fresh );
		foreach ( var slab in remembered )
		{
			if ( slab.Meshes.All( meshes.ContainsKey ) )
			{
				slabs.Add( slab );
				result.Remembered++;
			}
		}

		// same keys on every peer, whatever order the scene handed us the meshes in
		slabs.Sort( ( a, b ) => string.CompareOrdinal( a.Key, b.Key ) );
		var keys = new List<string>( slabs.Count );
		var seen = new Dictionary<string, int>();
		foreach ( var slab in slabs )
		{
			if ( seen.TryGetValue( slab.Key, out var n ) )
			{
				seen[slab.Key] = n + 1;
				keys.Add( slab.Key + "#" + (n + 1).ToString( CultureInfo.InvariantCulture ) );
			}
			else
			{
				seen[slab.Key] = 1;
				keys.Add( slab.Key );
			}
		}

		var props = WindowProps( scene );

		for ( var i = 0; i < slabs.Count; i++ )
		{
			var slab = slabs[i];
			var key = keys[i];
			var source = meshes.TryGetValue( slab.Meshes[0], out var mesh ) ? mesh.GameObject : null;
			var go = scene.CreateObject();

			// The same id on every peer: a client's shot reaches the host as a hit claim naming the object
			// it hit, and the host finds it by id. A random id would make every client shot on glass miss.
			go.Deserialize( new JsonObject { ["__guid"] = JsonValue.Create( PaneId( key ) ), ["Name"] = $"glass pane {key}", ["Enabled"] = true } );
			go.NetworkMode = NetworkMode.Never;
			go.Tags.Add( "glass" );

			// Not under the map's mesh: explosions trace line of sight to the root of what they damage, and
			// under the map that root is the whole map. The pane follows its source mesh instead
			// (BreakableWindows drops panes whose source is gone).
			go.WorldPosition = slab.Origin;
			go.WorldRotation = slab.Rotation;
			go.WorldScale = Vector3.One;

			// what kind of glass: the first building box its centre is in (DoorRules.GlassAreas), else ordinary
			var type = GlassArea.Find( areas, slab.Origin )?.Type ?? GlassType.Normal;
			if ( type == GlassType.Laminated )
				result.Laminated++;
			else if ( type == GlassType.Bulletproof )
				result.Bulletproof++;

			if ( slab.Uv.IsSet )
				result.ExtraGlass++;

			var pane = go.Components.Create<GlassPane>();
			pane.Setup( key, slab.Pieces, slab.Half, slab.Material, slab.Origin, source, type, slab.Uv );
			result.Panes.Add( pane );

			// the frame prop around this glass: its collision opens up while the pane is broken, as before
			// (measured from the whole slab's centre: a prop's slab may have been split by a bar of the building)
			var frames = props.Where( p => p.IsValid() && p.WorldPosition.Distance( slab.FrameOrigin ) < 12f ).ToList();
			if ( frames.Count > 0 )
			{
				result.AtWindowProps++;
				pane.SetFrames( frames.SelectMany( f => f.Components.GetAll<Collider>( FindMode.EverythingInSelf ) ).ToList() );
			}
		}

		return result;
	}

	/// <summary>A pane's key: its rounded centre.</summary>
	static string Key( Vector3 origin ) =>
		// invariant culture: a Swedish client would otherwise write its minus sign differently from the server
		string.Join( ",", ((int)MathF.Round( origin.x )).ToString( CultureInfo.InvariantCulture ),
			((int)MathF.Round( origin.y )).ToString( CultureInfo.InvariantCulture ),
			((int)MathF.Round( origin.z )).ToString( CultureInfo.InvariantCulture ) );

	/// <summary>Every face of the map's meshes that isn't glass, in world space: what the glass may run behind.</summary>
	static List<GlassSections.Solid> CollectSolids( Scene scene, IReadOnlyList<GlassArea> areas )
	{
		var extra = HasExtraGlass( areas );
		var solids = new List<GlassSections.Solid>();
		foreach ( var component in scene.GetAllComponents<MeshComponent>() )
		{
			var mesh = component?.Mesh;
			if ( mesh is null )
				continue;

			var transform = component.WorldTransform;
			foreach ( var handle in mesh.FaceHandles )
			{
				var path = mesh.GetFaceMaterial( handle )?.ResourcePath;
				if ( path is not null && path.IndexOf( "glass", StringComparison.OrdinalIgnoreCase ) >= 0 )
					continue;

				var vertices = mesh.GetFaceVertices( handle );
				if ( vertices is null || vertices.Length < 3 )
					continue;

				var points = new Vector3[vertices.Length];
				for ( var i = 0; i < vertices.Length; i++ )
					points[i] = transform.PointToWorld( mesh.GetVertexPosition( vertices[i] ) );

				// a box's extra glass is glass, not something the glass runs behind
				if ( extra && ExtraGlassArea( areas, path, Center( points ) ) is not null )
					continue;

				var solid = GlassSections.Solid.Make( points );
				if ( solid is not null )
					solids.Add( solid );
			}
		}

		return solids;
	}

	/// <summary>A stable object id for a pane key (FNV/mix hashes of the key, so no crypto API is needed).</summary>
	public static Guid PaneId( string key )
	{
		var seed = GlassRng.Hash( "bongo.glass:" + key );
		var bytes = new byte[16];
		for ( var i = 0; i < 4; i++ )
		{
			var word = GlassRng.Mix( seed, (uint)i + 1u );
			bytes[i * 4] = (byte)word;
			bytes[i * 4 + 1] = (byte)(word >> 8);
			bytes[i * 4 + 2] = (byte)(word >> 16);
			bytes[i * 4 + 3] = (byte)(word >> 24);
		}

		return new Guid( bytes );
	}

	/// <summary>Whether any box lists extra glass materials (most maps: none, so faces are judged by path alone).</summary>
	static bool HasExtraGlass( IReadOnlyList<GlassArea> areas ) => areas is not null && areas.Any( a => a?.AlsoGlass is { Count: > 0 } );

	/// <summary>The box that makes a face of this material, centred here, glass although its path doesn't say so.</summary>
	static GlassArea ExtraGlassArea( IReadOnlyList<GlassArea> areas, string path, Vector3 center )
	{
		if ( areas is null || path is null )
			return null;

		foreach ( var area in areas )
		{
			if ( area is not null && area.CountsAsGlass( path ) && area.Contains( center ) )
				return area;
		}

		return null;
	}

	static Vector3 Center( Vector3[] points )
	{
		var center = Vector3.Zero;
		foreach ( var p in points )
			center += p;

		return center / points.Length;
	}

	static List<Face> CollectFaces( MeshComponent component, IReadOnlyList<GlassArea> areas )
	{
		var faces = new List<Face>();
		var extra = HasExtraGlass( areas );
		{
			var mesh = component?.Mesh;
			if ( mesh is null )
				return faces;

			var transform = component.WorldTransform;
			foreach ( var handle in mesh.FaceHandles )
			{
				var material = mesh.GetFaceMaterial( handle );
				var path = material?.ResourcePath;
				if ( path is null )
					continue;

				var named = path.IndexOf( "glass", StringComparison.OrdinalIgnoreCase ) >= 0;
				if ( !named && !(extra && areas.Any( a => a is not null && a.CountsAsGlass( path ) )) )
					continue;

				var vertices = mesh.GetFaceVertices( handle );
				if ( vertices is null || vertices.Length < 3 )
					continue;

				var points = new Vector3[vertices.Length];
				for ( var i = 0; i < vertices.Length; i++ )
					points[i] = transform.PointToWorld( mesh.GetVertexPosition( vertices[i] ) );

				// not named glass: glass only inside a box that lists its material (the fire station's windows)
				Vector2[] texCoords = null;
				if ( !named )
				{
					if ( ExtraGlassArea( areas, path, Center( points ) ) is null )
						continue;

					// its texture is fitted to the face (one window drawing per face): keep the face's own mapping;
					// same order as GetFaceVertices (both walk the face's half-edge loop)
					texCoords = mesh.GetFaceTextureCoords( handle );
					if ( texCoords is not null && texCoords.Length != points.Length )
						texCoords = null;
				}

				var newell = Vector3.Zero;
				for ( var i = 0; i < points.Length; i++ )
				{
					var a = points[i];
					var b = points[(i + 1) % points.Length];
					newell += new Vector3( (a.y - b.y) * (a.z + b.z), (a.z - b.z) * (a.x + b.x), (a.x - b.x) * (a.y + b.y) );
				}

				if ( newell.Length < 0.01f )
					continue;

				var normal = newell.Normal;
				var canonical = Canonical( normal );
				var face = new Face
				{
					Component = component,
					Handle = handle,
					Points = points,
					Normal = normal,
					Canonical = canonical,
					Material = material,
					TexCoords = texCoords,
				};

				var center = Vector3.Zero;
				foreach ( var p in points )
					center += p;
				center /= points.Length;
				face.Plane = Vector3.Dot( canonical, center );

				Basis( canonical, out face.U, out face.V );
				face.MinU = face.MinV = float.MaxValue;
				face.MaxU = face.MaxV = float.MinValue;
				foreach ( var p in points )
				{
					var u = Vector3.Dot( p, face.U );
					var v = Vector3.Dot( p, face.V );
					face.MinU = MathF.Min( face.MinU, u );
					face.MaxU = MathF.Max( face.MaxU, u );
					face.MinV = MathF.Min( face.MinV, v );
					face.MaxV = MathF.Max( face.MaxV, v );
				}

				faces.Add( face );
			}
		}

		return faces;
	}

	/// <summary>The normal pointing whichever way its first significant axis is positive: both faces of a slab agree.</summary>
	static Vector3 Canonical( Vector3 n )
	{
		if ( MathF.Abs( n.x ) > 1e-3f ) return n.x > 0f ? n : -n;
		if ( MathF.Abs( n.y ) > 1e-3f ) return n.y > 0f ? n : -n;
		return n.z > 0f ? n : -n;
	}

	static void Basis( Vector3 normal, out Vector3 u, out Vector3 v )
	{
		var up = MathF.Abs( normal.z ) < 0.9f ? Vector3.Up : Vector3.Forward;
		u = Vector3.Cross( up, normal ).Normal;
		v = Vector3.Cross( normal, u );
	}

	static List<List<Face>> Group( List<Face> faces )
	{
		var parent = new int[faces.Count];
		for ( var i = 0; i < parent.Length; i++ )
			parent[i] = i;

		int Find( int x )
		{
			while ( parent[x] != x )
			{
				parent[x] = parent[parent[x]];
				x = parent[x];
			}

			return x;
		}

		for ( var i = 0; i < faces.Count; i++ )
		{
			var a = faces[i];
			for ( var j = i + 1; j < faces.Count; j++ )
			{
				var b = faces[j];
				if ( Vector3.Dot( a.Canonical, b.Canonical ) < 0.999f )
					continue;

				var gap = MathF.Abs( a.Plane - b.Plane );
				if ( gap > MaxThickness )
					continue;

				var overlapU = MathF.Min( a.MaxU, b.MaxU ) - MathF.Max( a.MinU, b.MinU );
				var overlapV = MathF.Min( a.MaxV, b.MaxV ) - MathF.Max( a.MinV, b.MinV );

				// two sides (or layers) of one sheet, or neighbours in one plane sharing an edge
				var sameSheet = overlapU > 1f && overlapV > 1f;
				var neighbours = gap < 0.5f && overlapU > -0.5f && overlapV > -0.5f && (overlapU > 1f || overlapV > 1f);
				if ( sameSheet || neighbours )
					parent[Find( i )] = Find( j );
			}
		}

		var groups = new Dictionary<int, List<Face>>();
		for ( var i = 0; i < faces.Count; i++ )
		{
			var root = Find( i );
			if ( !groups.TryGetValue( root, out var list ) )
				groups[root] = list = new List<Face>();

			list.Add( faces[i] );
		}

		return groups.Values.ToList();
	}

	static bool TryMakeSlab( List<Face> group, out Vector3 origin, out Rotation rotation, out float half, out List<Vector2[]> pieces, out GlassUv uv )
	{
		origin = default;
		rotation = Rotation.Identity;
		half = 0f;
		pieces = null;
		uv = default;

		var normal = group[0].Canonical;
		var hasFront = group.Any( f => Vector3.Dot( f.Normal, normal ) > 0f );
		var hasBack = group.Any( f => Vector3.Dot( f.Normal, normal ) < 0f );
		if ( !hasFront || !hasBack )
			return false;

		var minPlane = group.Min( f => f.Plane );
		var maxPlane = group.Max( f => f.Plane );
		half = MathF.Max( (maxPlane - minPlane) * 0.5f, 0.25f );

		rotation = Rotation.LookAt( normal, MathF.Abs( normal.z ) < 0.9f ? Vector3.Up : Vector3.Forward );
		var u = rotation.Left;
		var v = rotation.Up;

		var front = group.Where( f => Vector3.Dot( f.Normal, normal ) > 0f ).ToList();
		float minU = float.MaxValue, maxU = float.MinValue, minV = float.MaxValue, maxV = float.MinValue;
		foreach ( var face in front )
		{
			foreach ( var p in face.Points )
			{
				minU = MathF.Min( minU, Vector3.Dot( p, u ) );
				maxU = MathF.Max( maxU, Vector3.Dot( p, u ) );
				minV = MathF.Min( minV, Vector3.Dot( p, v ) );
				maxV = MathF.Max( maxV, Vector3.Dot( p, v ) );
			}
		}

		if ( maxU - minU < 4f || maxV - minV < 4f )
			return false;

		var cu = (minU + maxU) * 0.5f;
		var cv = (minV + maxV) * 0.5f;
		var mid = (minPlane + maxPlane) * 0.5f;
		origin = normal * mid + u * cu + v * cv;

		// the 2D outline: the front faces, as convex CCW polygons around the centre
		pieces = new List<Vector2[]>();
		foreach ( var face in front.OrderBy( f => Vector3.Dot( f.Points[0], u ) ).ThenBy( f => Vector3.Dot( f.Points[0], v ) ) )
		{
			var polygon = new List<Vector2>( face.Points.Length );
			foreach ( var p in face.Points )
				polygon.Add( new Vector2( Vector3.Dot( p, u ) - cu, Vector3.Dot( p, v ) - cv ) );

			if ( GlassFracture.SignedArea( polygon ) < 0f )
				polygon.Reverse();

			var array = polygon.ToArray();
			if ( GlassFracture.Area( array ) < 1f )
				continue;

			// a second layer facing the same way: keep one
			var centroid = GlassFracture.Centroid( array );
			if ( pieces.Any( existing => GlassFracture.Contains( existing, centroid, -0.1f ) ) )
				continue;

			pieces.Add( array );
		}

		// a box's extra glass keeps its own texture mapping, carried into the pane's plane (u, v from the centre)
		var mapped = front.FirstOrDefault( f => f.TexCoords is not null );
		if ( mapped is not null )
		{
			var points = mapped.Points.Select( p => new Vector2( Vector3.Dot( p, u ) - cu, Vector3.Dot( p, v ) - cv ) ).ToList();
			uv = GlassUv.Fit( points, mapped.TexCoords );
		}

		return pieces.Count > 0;
	}

	/// <summary>The window-frame props (frames only, no glass in the model).</summary>
	static List<GameObject> WindowProps( Scene scene )
	{
		var props = new List<GameObject>();
		foreach ( var renderer in scene.GetAllComponents<ModelRenderer>() )
		{
			var path = renderer.Model?.ResourcePath;
			if ( path is not null && (path.Contains( "window_square_8", StringComparison.OrdinalIgnoreCase ) || path.Contains( "window_wide_8", StringComparison.OrdinalIgnoreCase )) )
				props.Add( renderer.GameObject );
		}

		return props;
	}
}
