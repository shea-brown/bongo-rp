using System;
using System.Collections.Generic;
using Sandbox;

/// <summary>
/// Deterministic random numbers for glass fracture: every peer replays the same hits with the same seed and
/// gets the same pieces, so only the hit points travel over the network. Never use Game.Random or
/// string.GetHashCode (randomised per process) for anything that shapes the glass.
/// </summary>
public struct GlassRng
{
	uint _state;

	public GlassRng( uint seed )
	{
		_state = seed == 0 ? 0x9E3779B9u : seed;
		Next();
		Next();
	}

	public uint Next()
	{
		_state ^= _state << 13;
		_state ^= _state >> 17;
		_state ^= _state << 5;
		return _state;
	}

	public float Float() => (Next() >> 8) * (1f / 16777216f);

	public float Range( float min, float max ) => min + (max - min) * Float();

	public int Int( int min, int maxInclusive ) => min + (int)(Next() % (uint)(maxInclusive - min + 1));

	/// <summary>FNV-1a, stable across processes and platforms.</summary>
	public static uint Hash( string text )
	{
		var hash = 2166136261u;
		foreach ( var c in text )
		{
			hash ^= c;
			hash *= 16777619u;
		}

		return hash;
	}

	public static uint Mix( uint a, uint b )
	{
		var h = a ^ (b + 0x9E3779B9u + (a << 6) + (a >> 2));
		h ^= h >> 16;
		h *= 0x7FEB352Du;
		h ^= h >> 15;
		return h;
	}
}

/// <summary>
/// The 2D geometry of breaking glass, in a pane's own plane (u, v). Pieces are convex polygons wound
/// counter-clockwise. A hit splits the piece it lands in with a spider web (spokes out from the impact,
/// jagged rings around it, the innermost cells punched out as the hole), the way Source's breakable glass
/// looks; a heavy hit webs the whole pane and leaves only a jagged rim in the frame. Runs only when a hit
/// arrives (or a pane is replayed), never per frame.
/// </summary>
public static class GlassFracture
{
	/// <summary>Shape of one spider web.</summary>
	public struct Web
	{
		public Vector2 Center;
		public float[] Angles;
		/// <summary>[ring * spokes + spoke]: distance from the centre of each ring's corner on each spoke.</summary>
		public float[] Radii;
		public int Rings;
		public int Spokes;
		public float Far;
	}

	public static Web MakeWeb( Vector2 center, ref GlassRng rng, int spokes, float holeRadius, float webRadius, float far, float ringGrowthMin = 1.7f, float ringGrowthMax = 2.4f, int maxRings = 7 )
	{
		var web = new Web { Center = center, Spokes = spokes, Far = far };

		var step = MathF.PI * 2f / spokes;
		var start = rng.Float() * MathF.PI * 2f;
		web.Angles = new float[spokes];
		for ( var i = 0; i < spokes; i++ )
			web.Angles[i] = start + i * step + rng.Range( -0.36f, 0.36f ) * step;

		var rings = new List<float>();
		var r = holeRadius;
		while ( r < webRadius && rings.Count < maxRings )
		{
			rings.Add( r );
			r *= rng.Range( ringGrowthMin, ringGrowthMax );
		}

		if ( rings.Count == 0 )
			rings.Add( holeRadius );

		web.Rings = rings.Count;
		web.Radii = new float[web.Rings * spokes];
		for ( var ring = 0; ring < web.Rings; ring++ )
		{
			for ( var s = 0; s < spokes; s++ )
			{
				var jittered = rings[ring] * rng.Range( 0.78f, 1.22f );
				if ( ring > 0 )
					jittered = MathF.Max( jittered, web.Radii[(ring - 1) * spokes + s] * 1.25f + 0.25f );

				web.Radii[ring * spokes + s] = jittered;
			}
		}

		return web;
	}

	static Vector2 Dir( float angle ) => new( MathF.Cos( angle ), MathF.Sin( angle ) );

	static Vector2 Corner( in Web web, int ring, int spoke )
	{
		spoke %= web.Spokes;
		return web.Center + Dir( web.Angles[spoke] ) * web.Radii[ring * web.Spokes + spoke];
	}

	/// <summary>
	/// Cuts <paramref name="piece"/> with <paramref name="web"/>. The hole cells (inside the first ring) go to
	/// <paramref name="hole"/>, every other non-empty cell to <paramref name="cells"/>.
	/// </summary>
	public static void Cut( Vector2[] piece, in Web web, List<Vector2[]> hole, List<Vector2[]> cells )
	{
		var cell = new List<Vector2>( 8 );
		for ( var s = 0; s < web.Spokes; s++ )
		{
			var next = (s + 1) % web.Spokes;

			// the punched-out centre: one triangle per spoke gap
			cell.Clear();
			cell.Add( web.Center );
			cell.Add( Corner( web, 0, s ) );
			cell.Add( Corner( web, 0, next ) );
			AddClipped( cell, piece, hole );

			for ( var ring = 0; ring < web.Rings - 1; ring++ )
			{
				cell.Clear();
				cell.Add( Corner( web, ring, s ) );
				cell.Add( Corner( web, ring + 1, s ) );
				cell.Add( Corner( web, ring + 1, next ) );
				cell.Add( Corner( web, ring, next ) );
				AddClipped( cell, piece, cells );
			}

			cell.Clear();
			cell.Add( Corner( web, web.Rings - 1, s ) );
			cell.Add( web.Center + Dir( web.Angles[s] ) * web.Far );
			cell.Add( web.Center + Dir( web.Angles[next] ) * web.Far );
			cell.Add( Corner( web, web.Rings - 1, next ) );
			AddClipped( cell, piece, cells );
		}
	}

	/// <summary>
	/// Cuts <paramref name="piece"/> into a few spokes from <paramref name="center"/> (no rings): used to break a
	/// big falling piece into shards.
	/// </summary>
	public static void Spokes( Vector2[] piece, Vector2 center, ref GlassRng rng, int spokes, List<Vector2[]> cells )
	{
		var far = 0f;
		foreach ( var p in piece )
			far = MathF.Max( far, (p - center).Length );

		var web = MakeWeb( center, ref rng, spokes, far * rng.Range( 0.25f, 0.45f ), 0f, far * 3f + 10f );
		var cell = new List<Vector2>( 8 );
		for ( var s = 0; s < web.Spokes; s++ )
		{
			var next = (s + 1) % web.Spokes;
			cell.Clear();
			cell.Add( web.Center );
			cell.Add( web.Center + Dir( web.Angles[s] ) * web.Far );
			cell.Add( web.Center + Dir( web.Angles[next] ) * web.Far );
			AddClipped( cell, piece, cells );
		}
	}

	static void AddClipped( List<Vector2> subject, Vector2[] clip, List<Vector2[]> output )
	{
		if ( SignedArea( subject ) < 0f )
			subject.Reverse();

		var clipped = Clip( subject, clip );
		if ( clipped is null || clipped.Length < 3 || Area( clipped ) < 0.04f )
			return;

		output.Add( clipped );
	}

	/// <summary>Sutherland-Hodgman: <paramref name="subject"/> clipped by the convex CCW <paramref name="clip"/>.</summary>
	public static Vector2[] Clip( List<Vector2> subject, Vector2[] clip )
	{
		var input = new List<Vector2>( subject );
		var output = new List<Vector2>( subject.Count + 4 );

		for ( var e = 0; e < clip.Length && input.Count > 0; e++ )
		{
			var a = clip[e];
			var b = clip[(e + 1) % clip.Length];
			output.Clear();

			for ( var i = 0; i < input.Count; i++ )
			{
				var p = input[i];
				var q = input[(i + 1) % input.Count];
				var pIn = Side( a, b, p ) >= -1e-5f;
				var qIn = Side( a, b, q ) >= -1e-5f;

				if ( pIn )
					output.Add( p );

				if ( pIn != qIn )
					output.Add( Intersect( a, b, p, q ) );
			}

			(input, output) = (output, input);
		}

		return input.Count >= 3 ? Dedupe( input ) : null;
	}

	/// <summary>Splits a convex polygon by the line through <paramref name="point"/> with <paramref name="normal"/>.</summary>
	public static void Split( Vector2[] polygon, Vector2 point, Vector2 normal, List<Vector2[]> front, List<Vector2[]> back )
	{
		var f = new List<Vector2>( polygon.Length + 2 );
		var b = new List<Vector2>( polygon.Length + 2 );

		for ( var i = 0; i < polygon.Length; i++ )
		{
			var p = polygon[i];
			var q = polygon[(i + 1) % polygon.Length];
			var dp = Vector2.Dot( p - point, normal );
			var dq = Vector2.Dot( q - point, normal );

			if ( dp >= 0f ) f.Add( p );
			if ( dp <= 0f ) b.Add( p );

			if ( (dp > 0f && dq < 0f) || (dp < 0f && dq > 0f) )
			{
				var x = p + (q - p) * (dp / (dp - dq));
				f.Add( x );
				b.Add( x );
			}
		}

		if ( f.Count >= 3 )
		{
			var poly = Dedupe( f );
			if ( poly.Length >= 3 && Area( poly ) >= 0.04f ) front.Add( poly );
		}

		if ( b.Count >= 3 )
		{
			var poly = Dedupe( b );
			if ( poly.Length >= 3 && Area( poly ) >= 0.04f ) back.Add( poly );
		}
	}

	static Vector2[] Dedupe( List<Vector2> points )
	{
		var result = new List<Vector2>( points.Count );
		foreach ( var p in points )
		{
			if ( result.Count == 0 || (result[^1] - p).LengthSquared > 1e-6f )
				result.Add( p );
		}

		if ( result.Count > 1 && (result[0] - result[^1]).LengthSquared <= 1e-6f )
			result.RemoveAt( result.Count - 1 );

		return result.ToArray();
	}

	static float Side( Vector2 a, Vector2 b, Vector2 p ) => (b.x - a.x) * (p.y - a.y) - (b.y - a.y) * (p.x - a.x);

	static Vector2 Intersect( Vector2 a, Vector2 b, Vector2 p, Vector2 q )
	{
		var r = q - p;
		var s = b - a;
		var denom = r.x * s.y - r.y * s.x;
		if ( MathF.Abs( denom ) < 1e-9f )
			return p;

		var t = ((a.x - p.x) * s.y - (a.y - p.y) * s.x) / denom;
		return p + r * t;
	}

	public static float SignedArea( List<Vector2> points )
	{
		var area = 0f;
		for ( var i = 0; i < points.Count; i++ )
		{
			var a = points[i];
			var b = points[(i + 1) % points.Count];
			area += a.x * b.y - b.x * a.y;
		}

		return area * 0.5f;
	}

	public static float Area( Vector2[] points )
	{
		var area = 0f;
		for ( var i = 0; i < points.Length; i++ )
		{
			var a = points[i];
			var b = points[(i + 1) % points.Length];
			area += a.x * b.y - b.x * a.y;
		}

		return MathF.Abs( area * 0.5f );
	}

	public static Vector2 Centroid( Vector2[] points )
	{
		var sum = Vector2.Zero;
		foreach ( var p in points )
			sum += p;

		return sum / points.Length;
	}

	public static bool Contains( Vector2[] polygon, Vector2 point, float slack = 0.05f )
	{
		for ( var i = 0; i < polygon.Length; i++ )
		{
			var a = polygon[i];
			var b = polygon[(i + 1) % polygon.Length];
			var edge = b - a;
			var length = edge.Length;
			if ( length < 1e-6f )
				continue;

			// distance of the point to the left of the edge (inside for CCW)
			if ( Side( a, b, point ) / length < -slack )
				return false;
		}

		return true;
	}

	/// <summary>Whether the segment a-b lies along the segment c-d (collinear within a tolerance, overlapping).</summary>
	public static bool Along( Vector2 a, Vector2 b, Vector2 c, Vector2 d, float tolerance, out Vector2 from, out Vector2 to )
	{
		from = default;
		to = default;

		var dir = d - c;
		var length = dir.Length;
		if ( length < 1e-4f )
			return false;

		dir /= length;
		var normal = new Vector2( -dir.y, dir.x );
		if ( MathF.Abs( Vector2.Dot( a - c, normal ) ) > tolerance || MathF.Abs( Vector2.Dot( b - c, normal ) ) > tolerance )
			return false;

		var ta = Vector2.Dot( a - c, dir );
		var tb = Vector2.Dot( b - c, dir );
		var lo = MathF.Max( MathF.Min( ta, tb ), 0f );
		var hi = MathF.Min( MathF.Max( ta, tb ), length );
		if ( hi - lo < 0.25f )
			return false;

		from = c + dir * lo;
		to = c + dir * hi;
		return true;
	}

	public static BBox2 Bounds( Vector2[] points )
	{
		var min = points[0];
		var max = points[0];
		foreach ( var p in points )
		{
			min = new Vector2( MathF.Min( min.x, p.x ), MathF.Min( min.y, p.y ) );
			max = new Vector2( MathF.Max( max.x, p.x ), MathF.Max( max.y, p.y ) );
		}

		return new BBox2( min, max );
	}

	/// <summary>An axis-aligned 2D box.</summary>
	public readonly record struct BBox2( Vector2 Min, Vector2 Max )
	{
		public bool Overlaps( BBox2 other, float slack ) =>
			Min.x <= other.Max.x + slack && other.Min.x <= Max.x + slack && Min.y <= other.Max.y + slack && other.Min.y <= Max.y + slack;

		public Vector2 Size => Max - Min;
		public Vector2 Center => (Min + Max) * 0.5f;
	}
}
