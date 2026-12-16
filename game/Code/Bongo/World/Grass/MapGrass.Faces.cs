using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// Where grass grows: the map's grass-painted faces, and every other surface that could lie over them.
/// </summary>
public sealed partial class MapGrass
{
	/// <summary>What kind of ground a grass material is, for how dense and tall its grass grows.</summary>
	enum GroundKind { Lawn, Verge, Field, Beach }

	/// <summary>Which blend layer of a material is the grass.</summary>
	enum GrassChannel
	{
		/// <summary>A plain grass material: grass everywhere on it.</summary>
		All,

		/// <summary>Layer A is grass: the vertex blend's red (layer B's amount) takes it away.</summary>
		A,

		/// <summary>Layer B is grass: the vertex blend's red is the grass.</summary>
		B,
	}

	readonly record struct GrassMaterial( GrassChannel Channel, GroundKind Kind );

	/// <summary>
	/// Rockford's grass materials (all from its own package, emrald.rockford), read from the map's files 2026-12-10.
	/// The blendable ones have two layers; <c>blendable.shader</c> blends layer B over A by the vertex blend's red.
	/// <c>rockfordgrass1_noprop</c> is grass (A) over dirt (B), <c>rockfordgrass1</c> dirt (A) under grass (B),
	/// <c>blendgrasssand01</c> grass (A) over sand (B). 3D-skybox copies are left out by <see cref="IsSkybox"/>.
	/// </summary>
	static readonly Dictionary<string, GrassMaterial> Materials = new( StringComparer.OrdinalIgnoreCase )
	{
		["materials/statua/nature/rockfordgrass1_noprop.vmat"] = new( GrassChannel.A, GroundKind.Verge ),
		["materials/statua/nature/rockfordgrass1.vmat"] = new( GrassChannel.B, GroundKind.Field ),
		["materials/statua/nature/blendgrasssand01.vmat"] = new( GrassChannel.A, GroundKind.Beach ),
		["materials/ajacks/ajacks_grass01.vmat"] = new( GrassChannel.All, GroundKind.Lawn ),
		["materials/nature/ground_grass03.vmat"] = new( GrassChannel.All, GroundKind.Lawn ),
	};

	/// <summary>
	/// The material slot holding the grass image of one of <see cref="Materials"/>, for <see cref="GrassGroundColour"/>:
	/// <c>g_tColor</c> on a plain (complex) one, and on a blendable one the layer that is grass, <c>g_tColorA</c> (A, taken
	/// away by the blend's red) or <c>g_tColorB</c> (B, blended over A by the red; core/shaders/blendable.shader). Null if
	/// it isn't one of ours. Checked against the compiled materials in the map's package (2026-12-09): their texture
	/// lists put <c>ground_grass03</c> first (A) in <c>rockfordgrass1_noprop</c> and <c>blendgrasssand01</c> and second (B,
	/// after <c>r_dirt1</c>) in <c>rockfordgrass1</c>.
	/// </summary>
	internal static string ColourSlotFor( string materialPath )
	{
		if ( materialPath is null || !Materials.TryGetValue( materialPath, out var material ) )
			return null;

		return material.Channel switch
		{
			GrassChannel.A => "g_tColorA",
			GrassChannel.B => "g_tColorB",
			_ => "g_tColor",
		};
	}

	/// <summary>A face of the map, in world space, with its bounds for quick rejection.</summary>
	sealed class GroundFace
	{
		public Vector3[] Points;

		/// <summary>
		/// The face's triangles as the engine draws them (and collides and traces against them): corner indices into
		/// <see cref="Points"/>, three per triangle, from <see cref="Triangulate"/>.
		/// </summary>
		public int[] Triangles;

		/// <summary>Each triangle's normal (world space, on the face's side), one per triangle.</summary>
		public Vector3[] TriangleNormals;

		/// <summary>How much grass each corner has, 0 to 1, before <see cref="GrassAmount"/>. Null on cover faces.</summary>
		public float[] Grass;
		public GroundKind Kind;
		public Vector3 Normal;
		public float MinX, MaxX, MinY, MaxY, MinZ, MaxZ;
	}

	/// <summary>
	/// A face's triangles, split exactly as the engine splits it (2026-12-13, floating grass,
	/// <c>docs/investigations/2026-12-13-floating-grass.md</c>): <see cref="PolygonMesh"/> triangulates each face of a mesh
	/// without a Hammer triangulation transform (all of Rockford's) with <see cref="Mesh.TriangulatePolygon"/> on its
	/// local corner positions in this same order, and draws, collides and traces with the result. A fan from the first
	/// corner, as before, picked the other diagonal on many of the map's twisted displacement quads, and the grass
	/// stood up to 23 in above the drawn lawn. Falls back to that fan if the engine's answer isn't a full triangulation.
	/// </summary>
	static int[] Triangulate( Vector3[] local )
	{
		var n = local.Length;
		var expected = (n - 2) * 3;
		int[] indices = null;
		if ( n > 3 )
		{
			indices = Mesh.TriangulatePolygon( local ).ToArray();
			if ( indices.Length != expected || indices.Any( i => i < 0 || i >= n ) )
				indices = null;
		}

		if ( indices is not null )
			return indices;

		indices = new int[expected];
		for ( var t = 0; t < n - 2; t++ )
		{
			indices[t * 3] = 0;
			indices[t * 3 + 1] = t + 1;
			indices[t * 3 + 2] = t + 2;
		}

		return indices;
	}

	/// <summary>Faces painted with a grass material, facing up.</summary>
	readonly List<GroundFace> _grassFaces = new();

	/// <summary>
	/// Every other face that isn't a wall (floors, roads, pavements, kerb tops, roofs and their undersides, benches made
	/// of brushes): anything of these over a grass point means no grass there.
	/// </summary>
	readonly List<GroundFace> _coverFaces = new();

	/// <summary>Grass and cover faces touching each 512-unit bucket, by <see cref="Key"/>.</summary>
	readonly Dictionary<long, List<int>> _grassBuckets = new();
	readonly Dictionary<long, List<int>> _coverBuckets = new();

	/// <summary>Square metres of grass (weighted by its amount) with their centre in each bucket.</summary>
	readonly Dictionary<long, float> _bucketGrass = new();

	float _faceArea;
	float _grassArea;

	void ClearFaces()
	{
		_grassFaces.Clear();
		_coverFaces.Clear();
		_grassBuckets.Clear();
		_coverBuckets.Clear();
		_bucketGrass.Clear();
		_faceArea = 0;
		_grassArea = 0;
		ClearBlocks();
	}

	void BeginCollect( List<MeshComponent> meshes )
	{
		ClearFaces();
		_pendingMeshes = meshes;
		_pendingIndex = 0;
	}

	/// <summary>The 3D skybox's copies of the ground: far away and scaled, no grass.</summary>
	static bool IsSkybox( GameObject go )
	{
		for ( ; go.IsValid(); go = go.Parent )
		{
			var name = go.Name;
			if ( name is null )
				continue;

			if ( name.Equals( "3D Skybox", StringComparison.OrdinalIgnoreCase ) || name.StartsWith( "SkyMesh", StringComparison.OrdinalIgnoreCase ) )
				return true;
		}

		return false;
	}

	/// <summary>Grass amount as it grows: none below 30 % in the blend, full above 70 %.</summary>
	static float GrassAmount( float blend ) => Math.Clamp( (blend - 0.3f) / 0.4f, 0f, 1f );

	/// <summary>
	/// Least |normal z| of a face that can lie over grass: walls and kerb sides (steeper) can't, they only stand beside it.
	/// </summary>
	const float CoverMinNormalZ = 0.3f;

	void CollectFaces( MeshComponent component )
	{
		if ( !component.IsValid() || component.Mesh is null || IsSkybox( component.GameObject ) )
			return;

		// tool brushes (clips, triggers) and shadow-only meshes aren't seen, so they don't hide grass
		var invisible = component.HideInGame || component.RenderType == ModelRenderer.ShadowRenderType.ShadowsOnly;

		var mesh = component.Mesh;
		var transform = component.WorldTransform;

		foreach ( var handle in mesh.FaceHandles )
		{
			var path = mesh.GetFaceMaterial( handle )?.ResourcePath;
			var isGrass = path is not null && Materials.ContainsKey( path );
			if ( !isGrass && (invisible || path is null || path.StartsWith( "materials/tools", StringComparison.OrdinalIgnoreCase )) )
				continue;

			if ( !mesh.GetFaceVerticesConnectedToFace( handle, out var corners ) || corners is null || corners.Length < 3 )
				continue;

			var local = new Vector3[corners.Length];
			var points = new Vector3[corners.Length];
			for ( var i = 0; i < corners.Length; i++ )
			{
				var vertex = mesh.GetVertexConnectedToFaceVertex( corners[i] );
				local[i] = mesh.GetVertexPosition( vertex );
				points[i] = transform.PointToWorld( local[i] );
			}

			var newell = Vector3.Zero;
			for ( var i = 0; i < points.Length; i++ )
			{
				var a = points[i];
				var b = points[(i + 1) % points.Length];
				newell += new Vector3( (a.y - b.y) * (a.z + b.z), (a.z - b.z) * (a.x + b.x), (a.x - b.x) * (a.y + b.y) );
			}

			var doubleArea = newell.Length;
			if ( doubleArea < 1f )
				continue;

			var normal = newell / doubleArea;

			if ( !isGrass )
			{
				if ( MathF.Abs( normal.z ) < CoverMinNormalZ )
					continue;

				AddFace( _coverFaces, _coverBuckets, points, local, null, normal, default );
				continue;
			}

			// facing up: no grass on walls, cliffs or the undersides of things
			if ( normal.z < 0.7f )
				continue;

			var material = Materials[path];
			var grass = new float[corners.Length];
			for ( var i = 0; i < corners.Length; i++ )
			{
				var red = mesh.GetVertexBlend( corners[i] ).r / 255f;
				grass[i] = material.Channel switch
				{
					GrassChannel.A => 1f - red,
					GrassChannel.B => red,
					_ => 1f,
				};
			}

			var amount = grass.Sum( GrassAmount ) / grass.Length;
			if ( amount <= 0f )
				continue;

			var area = doubleArea * 0.5f * InchSqToMetreSq;
			_faceArea += area;
			_grassArea += area * amount;

			var center = Vector3.Zero;
			foreach ( var p in points )
				center += p;
			center /= points.Length;

			var centerKey = Key( BucketOf( center.x ), BucketOf( center.y ) );
			_bucketGrass.TryGetValue( centerKey, out var bucketGrass );
			_bucketGrass[centerKey] = bucketGrass + area * amount;

			AddFace( _grassFaces, _grassBuckets, points, local, grass, normal, material.Kind );
		}
	}

	static void AddFace( List<GroundFace> list, Dictionary<long, List<int>> buckets, Vector3[] points, Vector3[] local, float[] grass, Vector3 normal, GroundKind kind )
	{
		var triangles = Triangulate( local );
		var normals = new Vector3[triangles.Length / 3];
		for ( var t = 0; t < normals.Length; t++ )
		{
			var a = points[triangles[t * 3]];
			var b = points[triangles[t * 3 + 1]];
			var c = points[triangles[t * 3 + 2]];
			var n = Vector3.Cross( b - a, c - a );
			if ( Vector3.Dot( n, normal ) < 0f )
				n = -n;

			normals[t] = n.Length > 1e-6f ? n.Normal : normal;
		}

		var face = new GroundFace
		{
			Points = points,
			Triangles = triangles,
			TriangleNormals = normals,
			Grass = grass,
			Normal = normal,
			Kind = kind,
			MinX = points.Min( p => p.x ),
			MaxX = points.Max( p => p.x ),
			MinY = points.Min( p => p.y ),
			MaxY = points.Max( p => p.y ),
			MinZ = points.Min( p => p.z ),
			MaxZ = points.Max( p => p.z ),
		};

		var index = list.Count;
		list.Add( face );

		for ( var bx = BucketOf( face.MinX ); bx <= BucketOf( face.MaxX ); bx++ )
		for ( var by = BucketOf( face.MinY ); by <= BucketOf( face.MaxY ); by++ )
		{
			var key = Key( bx, by );
			if ( !buckets.TryGetValue( key, out var bucket ) )
				buckets[key] = bucket = new List<int>();

			bucket.Add( index );
		}
	}

	/// <summary>
	/// Where (x, y) lies on the face, seen from above: its height, its grass amount (corner blends interpolated) and the
	/// normal of the triangle it's on. Uses the face's own triangles (<see cref="GroundFace.Triangles"/>), the ones the
	/// engine draws, so a twisted quad is sampled as it looks.
	/// </summary>
	static bool PointOnFace( GroundFace face, float x, float y, out float z, out float grass, out Vector3 normal )
	{
		z = 0;
		grass = 0;
		normal = face.Normal;
		if ( x < face.MinX - 0.01f || x > face.MaxX + 0.01f || y < face.MinY - 0.01f || y > face.MaxY + 0.01f )
			return false;

		var p = face.Points;
		var tris = face.Triangles;
		for ( var t = 0; t + 2 < tris.Length; t += 3 )
		{
			var ia = tris[t];
			var ib = tris[t + 1];
			var ic = tris[t + 2];
			var a = p[ia];
			var b = p[ib];
			var c = p[ic];
			var d = (b.y - c.y) * (a.x - c.x) + (c.x - b.x) * (a.y - c.y);
			if ( MathF.Abs( d ) < 1e-6f )
				continue;

			var l1 = ((b.y - c.y) * (x - c.x) + (c.x - b.x) * (y - c.y)) / d;
			var l2 = ((c.y - a.y) * (x - c.x) + (a.x - c.x) * (y - c.y)) / d;
			var l3 = 1f - l1 - l2;
			const float eps = -1e-4f;
			if ( l1 < eps || l2 < eps || l3 < eps )
				continue;

			z = l1 * a.z + l2 * b.z + l3 * c.z;
			normal = face.TriangleNormals[t / 3];
			if ( face.Grass is not null )
			{
				var g = face.Grass;
				grass = GrassAmount( l1 * g[ia] + l2 * g[ib] + l3 * g[ic] );
			}

			return true;
		}

		return false;
	}

	static bool PointOnFace( GroundFace face, float x, float y, out float z ) => PointOnFace( face, x, y, out z, out _, out _ );

	/// <summary>
	/// The grass ground at (x, y): the highest grass face there, its height, grass amount, the normal of the triangle
	/// under the point, and the face (for its kind). False if no grass face is under the point.
	/// </summary>
	bool GrassAt( float x, float y, List<int> faces, out float z, out float grass, out Vector3 normal, out GroundFace hit )
	{
		z = float.MinValue;
		grass = 0;
		normal = Vector3.Up;
		hit = null;

		foreach ( var index in faces )
		{
			var face = _grassFaces[index];
			if ( !PointOnFace( face, x, y, out var fz, out var fg, out var fn ) || fz <= z )
				continue;

			z = fz;
			grass = fg;
			normal = fn;
			hit = face;
		}

		return hit is not null;
	}

	/// <summary>How far over a grass point another surface counts as lying on it (inches).</summary>
	const float CoverReach = 160f;

	/// <summary>
	/// A surface sitting at the grass's own height or this little below it still counts: pavement laid flush with (or
	/// a hair under) a lawn that runs on beneath it.
	/// </summary>
	const float CoverBelow = 0.75f;

	/// <summary>
	/// True if a map surface lies over the grass point (x, y, z), from flush with it to <see cref="CoverReach"/> above:
	/// pavement or road laid over grass faces that run on underneath (seen on 3.8 % of Rockford's grass, mostly under
	/// <c>pavement001a</c> 0 to 12 units up, where the old 3-unit trace gap let it through), floors, roofs, overhangs.
	/// Read from the faces themselves, so it doesn't depend on collision.
	/// </summary>
	bool Covered( float x, float y, float z, List<int> cover ) => LowestCover( x, y, z, cover, out _ );

	/// <summary>
	/// <see cref="Covered"/>, also giving the height of the lowest such surface (the one right over the grass: a kerb
	/// top, the pavement, an overhang).
	/// </summary>
	bool LowestCover( float x, float y, float z, List<int> cover, out float coverZ )
	{
		coverZ = float.MaxValue;
		if ( cover is null )
			return false;

		foreach ( var index in cover )
		{
			var face = _coverFaces[index];
			if ( face.MaxZ < z - CoverBelow || face.MinZ > z + CoverReach )
				continue;

			if ( !PointOnFace( face, x, y, out var fz ) )
				continue;

			if ( fz >= z - CoverBelow && fz <= z + CoverReach && fz < coverZ )
				coverZ = fz;
		}

		return coverZ != float.MaxValue;
	}

	/// <summary>
	/// The highest non-grass surface at (x, y) between <paramref name="low"/> and <paramref name="high"/>: the road,
	/// pavement or kerb top beside a lawn. False if there is none (a drop, or ground we don't read).
	/// </summary>
	bool SurfaceBetween( float x, float y, float low, float high, List<int> cover, out float surfaceZ )
	{
		surfaceZ = float.MinValue;
		if ( cover is null )
			return false;

		foreach ( var index in cover )
		{
			var face = _coverFaces[index];
			if ( face.MaxZ < low || face.MinZ > high )
				continue;

			if ( !PointOnFace( face, x, y, out var fz ) )
				continue;

			if ( fz >= low && fz <= high && fz > surfaceZ )
				surfaceZ = fz;
		}

		return surfaceZ != float.MinValue;
	}

	/// <summary>Share of grass in the 3 × 3 buckets around this one, 0 to 1: high in open fields, low in town.</summary>
	float OpennessOf( int bx, int by )
	{
		var sum = 0f;
		for ( var x = -1; x <= 1; x++ )
		for ( var y = -1; y <= 1; y++ )
		{
			if ( _bucketGrass.TryGetValue( Key( bx + x, by + y ), out var grass ) )
				sum += grass;
		}

		var bucketArea = BucketSize * BucketSize * InchSqToMetreSq;
		return Math.Clamp( sum / (9f * bucketArea), 0f, 1f );
	}
}
