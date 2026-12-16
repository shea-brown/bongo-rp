using System;
using System.Collections.Generic;
using Sandbox;

/// <summary>
/// Splits a glass slab into the sections the building draws around it (2026-12-09: the car dealership's
/// front "is drawn as many sections but the map has it as one massive glass slab, so it breaks as one").
///
/// Rockford's storefronts are one sheet of glass behind a grid of brushes: posts, transoms, a header wall,
/// pillars. Those brushes pass through the glass, so the sheet runs on inside them where nobody sees it
/// (the dealership's east front is 706 x 480 of glass, of which the visible bays are 44%). Here the slab is
/// cut where solid map geometry crosses its middle plane:
/// <list type="number">
/// <item>every non-glass face that crosses the plane leaves a line in it; the lines that run along the
/// slab's axes, and the glass faces' own edges, make a grid over the slab;</item>
/// <item>a grid cell is hidden when, from its centre on the plane, a ray along the glass normal leaves a
/// solid (the first face it meets, within <see cref="Depth"/>, faces away from it) and the other ray doesn't
/// enter one (see <see cref="Hidden"/>). In-plane rays can't
/// decide it: the map's brushes overlap (a transom runs through the posts) and some lack their hidden faces
/// (the transoms have no end faces, a pillar no top);</item>
/// <item>the visible cells that touch make a section; each section becomes its own pane, made of the slab's
/// faces clipped to the section's rectangles.</item>
/// </list>
/// A slab with no hidden cell and one section is left exactly as it was. From the 2026-12-03 map files (an
/// offline replay): 281 slabs make 440 panes, 47 slabs change; the dealership's east front makes 10 panes
/// (three rows of three bays and the strip over the garage door), its south front 12, each of the power
/// station's two fronts 15 (three bays of five rows).
/// </summary>
public static class GlassSections
{
	/// <summary>How far along the normal a ray looks for the inside of a wall (walls and posts are 8 to 64 thick).</summary>
	const float Depth = 64f;

	/// <summary>Grids bigger than this aren't split (a safety limit; the biggest storefront makes about 2,000 cells).</summary>
	const int MaxCells = 40000;

	/// <summary>A non-glass face of the map, in world space.</summary>
	public sealed class Solid
	{
		public Vector3[] Points;
		public Vector3 Normal;
		public Vector3 Min, Max;
		int _a = -1, _b;

		/// <summary>Null for a degenerate face.</summary>
		public static Solid Make( Vector3[] points )
		{
			var newell = Vector3.Zero;
			var min = points[0];
			var max = points[0];
			for ( var i = 0; i < points.Length; i++ )
			{
				var a = points[i];
				var b = points[(i + 1) % points.Length];
				newell += new Vector3( (a.y - b.y) * (a.z + b.z), (a.z - b.z) * (a.x + b.x), (a.x - b.x) * (a.y + b.y) );
				min = Lower( min, a );
				max = Upper( max, a );
			}

			if ( newell.Length < 0.01f )
				return null;

			return new Solid { Points = points, Normal = newell.Normal, Min = min, Max = max };
		}

		/// <summary>Whether <paramref name="x"/>, on this face's plane, is inside the (convex) face.</summary>
		public bool Contains( Vector3 x )
		{
			if ( _a < 0 )
			{
				// drop the normal's biggest axis and test in the other two
				var n = new Vector3( MathF.Abs( Normal.x ), MathF.Abs( Normal.y ), MathF.Abs( Normal.z ) );
				var axis = n.x >= n.y && n.x >= n.z ? 0 : n.y >= n.z ? 1 : 2;
				_a = axis == 0 ? 1 : 0;
				_b = axis == 2 ? 1 : 2;
			}

			var sign = 0;
			for ( var i = 0; i < Points.Length; i++ )
			{
				var p = Points[i];
				var q = Points[(i + 1) % Points.Length];
				var c = (Axis( q, _a ) - Axis( p, _a )) * (Axis( x, _b ) - Axis( p, _b )) - (Axis( q, _b ) - Axis( p, _b )) * (Axis( x, _a ) - Axis( p, _a ));
				if ( MathF.Abs( c ) < 1e-6f )
					continue;

				var s = c > 0f ? 1 : -1;
				if ( sign == 0 )
					sign = s;
				else if ( sign != s )
					return false;
			}

			return true;
		}
	}

	/// <summary>One section: its pieces, relative to its own centre, and that centre in the slab's (u, v).</summary>
	public readonly record struct Section( Vector2 Center, List<Vector2[]> Pieces );

	/// <summary>
	/// The sections of a slab whose pieces are in (u, v) = (<paramref name="rotation"/>.Left,
	/// <paramref name="rotation"/>.Up) around <paramref name="origin"/> on its middle plane. Null when the
	/// slab stays as it is.
	/// </summary>
	public static List<Section> Split( Vector3 origin, Rotation rotation, List<Vector2[]> pieces, List<Solid> solids )
	{
		if ( solids is null || solids.Count == 0 || pieces.Count == 0 )
			return null;

		var normal = rotation.Forward;
		var u = rotation.Left;
		var v = rotation.Up;
		var plane = Vector3.Dot( normal, origin );

		var outline = GlassFracture.Bounds( pieces[0] );
		foreach ( var piece in pieces )
			outline = Union( outline, GlassFracture.Bounds( piece ) );

		// the faces near the slab, within Depth of its plane
		var min = new Vector3( float.MaxValue, float.MaxValue, float.MaxValue );
		var max = new Vector3( float.MinValue, float.MinValue, float.MinValue );
		for ( var i = 0; i < 8; i++ )
		{
			var corner = origin
				+ u * ((i & 1) == 0 ? outline.Min.x : outline.Max.x)
				+ v * ((i & 2) == 0 ? outline.Min.y : outline.Max.y)
				+ normal * ((i & 4) == 0 ? -Depth : Depth);
			min = Lower( min, corner );
			max = Upper( max, corner );
		}

		min -= Vector3.One;
		max += Vector3.One;

		var near = new List<Solid>();
		foreach ( var solid in solids )
		{
			if ( solid.Max.x >= min.x && solid.Min.x <= max.x && solid.Max.y >= min.y && solid.Min.y <= max.y && solid.Max.z >= min.z && solid.Min.z <= max.z )
				near.Add( solid );
		}

		if ( near.Count == 0 )
			return null;

		// grid lines: the outline, the glass faces' corners, and where faces crossing the plane run along an axis
		var us = new List<float> { outline.Min.x, outline.Max.x };
		var vs = new List<float> { outline.Min.y, outline.Max.y };
		foreach ( var piece in pieces )
		{
			foreach ( var p in piece )
			{
				us.Add( p.x );
				vs.Add( p.y );
			}
		}

		foreach ( var solid in near )
		{
			if ( MathF.Abs( Vector3.Dot( solid.Normal, normal ) ) > 0.98f )
				continue;

			if ( !Crossing( solid, normal, plane, origin, u, v, out var a, out var b ) )
				continue;

			if ( MathF.Abs( a.x - b.x ) < 0.05f && a.x > outline.Min.x + 0.5f && a.x < outline.Max.x - 0.5f && MathF.Max( a.y, b.y ) > outline.Min.y && MathF.Min( a.y, b.y ) < outline.Max.y )
				us.Add( a.x );

			if ( MathF.Abs( a.y - b.y ) < 0.05f && a.y > outline.Min.y + 0.5f && a.y < outline.Max.y - 0.5f && MathF.Max( a.x, b.x ) > outline.Min.x && MathF.Min( a.x, b.x ) < outline.Max.x )
				vs.Add( a.y );
		}

		var gu = Lines( us, outline.Min.x, outline.Max.x );
		var gv = Lines( vs, outline.Min.y, outline.Max.y );
		var nu = gu.Count - 1;
		var nv = gv.Count - 1;
		if ( nu < 1 || nv < 1 || nu * nv > MaxCells )
			return null;

		// which cells are glass you can see
		var open = new bool[nu, nv];
		var hidden = 0;
		for ( var i = 0; i < nu; i++ )
		for ( var j = 0; j < nv; j++ )
		{
			var p = new Vector2( (gu[i] + gu[i + 1]) * 0.5f, (gv[j] + gv[j + 1]) * 0.5f );
			var glass = false;
			foreach ( var piece in pieces )
			{
				if ( GlassFracture.Contains( piece, p, -0.01f ) )
				{
					glass = true;
					break;
				}
			}

			if ( !glass )
				continue;

			var world = origin + u * p.x + v * p.y;
			if ( Hidden( Probe( world, normal, near ), Probe( world, -normal, near ) ) )
			{
				hidden++;
				continue;
			}

			open[i, j] = true;
		}

		// sections: open cells that touch
		var label = new int[nu, nv];
		var sections = new List<List<(int, int)>>();
		var stack = new Stack<(int, int)>();
		for ( var i = 0; i < nu; i++ )
		for ( var j = 0; j < nv; j++ )
		{
			if ( !open[i, j] || label[i, j] != 0 )
				continue;

			var cells = new List<(int, int)>();
			sections.Add( cells );
			label[i, j] = sections.Count;
			stack.Push( (i, j) );
			while ( stack.Count > 0 )
			{
				var (x, y) = stack.Pop();
				cells.Add( (x, y) );
				Visit( x + 1, y );
				Visit( x - 1, y );
				Visit( x, y + 1 );
				Visit( x, y - 1 );
			}

			void Visit( int x, int y )
			{
				if ( x < 0 || y < 0 || x >= nu || y >= nv || !open[x, y] || label[x, y] != 0 )
					return;

				label[x, y] = sections.Count;
				stack.Push( (x, y) );
			}
		}

		if ( hidden == 0 && sections.Count <= 1 )
			return null;

		var result = new List<Section>();
		var used = new bool[nu, nv];
		foreach ( var cells in sections )
		{
			var id = label[cells[0].Item1, cells[0].Item2];

			// cover the section with rectangles: run along u, then grow along v while the whole run is free
			var section = new List<Vector2[]>();
			cells.Sort( ( a, b ) => a.Item2 != b.Item2 ? a.Item2.CompareTo( b.Item2 ) : a.Item1.CompareTo( b.Item1 ) );
			foreach ( var (i, j) in cells )
			{
				if ( used[i, j] )
					continue;

				var w = 1;
				while ( i + w < nu && label[i + w, j] == id && !used[i + w, j] )
					w++;

				var h = 1;
				while ( j + h < nv && RowFree( i, w, j + h ) )
					h++;

				for ( var x = i; x < i + w; x++ )
				for ( var y = j; y < j + h; y++ )
					used[x, y] = true;

				var rect = new[]
				{
					new Vector2( gu[i], gv[j] ), new Vector2( gu[i + w], gv[j] ),
					new Vector2( gu[i + w], gv[j + h] ), new Vector2( gu[i], gv[j + h] ),
				};

				foreach ( var piece in pieces )
				{
					var clipped = GlassFracture.Clip( new List<Vector2>( piece ), rect );
					if ( clipped is not null && GlassFracture.Area( clipped ) >= 1f )
						section.Add( clipped );
				}

				bool RowFree( int x0, int width, int y )
				{
					for ( var x = x0; x < x0 + width; x++ )
					{
						if ( label[x, y] != id || used[x, y] )
							return false;
					}

					return true;
				}
			}

			if ( section.Count == 0 )
				continue;

			var bounds = GlassFracture.Bounds( section[0] );
			foreach ( var piece in section )
				bounds = Union( bounds, GlassFracture.Bounds( piece ) );

			// a sliver between a wall and a post isn't a window
			if ( bounds.Size.x < 4f || bounds.Size.y < 4f )
				continue;

			var center = bounds.Center;
			for ( var k = 0; k < section.Count; k++ )
			{
				var moved = new Vector2[section[k].Length];
				for ( var m = 0; m < moved.Length; m++ )
					moved[m] = section[k][m] - center;
				section[k] = moved;
			}

			result.Add( new Section( center, section ) );
		}

		// never lose a slab to a misjudged wall: if nothing is left, keep it whole
		return result.Count > 0 ? result : null;
	}

	static float Axis( Vector3 p, int axis ) => axis == 0 ? p.x : axis == 1 ? p.y : p.z;

	static Vector3 Lower( Vector3 a, Vector3 b ) => new( MathF.Min( a.x, b.x ), MathF.Min( a.y, b.y ), MathF.Min( a.z, b.z ) );

	static Vector3 Upper( Vector3 a, Vector3 b ) => new( MathF.Max( a.x, b.x ), MathF.Max( a.y, b.y ), MathF.Max( a.z, b.z ) );

	static GlassFracture.BBox2 Union( GlassFracture.BBox2 a, GlassFracture.BBox2 b ) => new(
		new Vector2( MathF.Min( a.Min.x, b.Min.x ), MathF.Min( a.Min.y, b.Min.y ) ),
		new Vector2( MathF.Max( a.Max.x, b.Max.x ), MathF.Max( a.Max.y, b.Max.y ) ) );

	/// <summary>Sorted, without near-duplicates, within [lo, hi].</summary>
	static List<float> Lines( List<float> values, float lo, float hi )
	{
		values.Sort();
		var lines = new List<float>( values.Count );
		foreach ( var x in values )
		{
			if ( x < lo - 1e-3f || x > hi + 1e-3f )
				continue;

			if ( lines.Count == 0 || x - lines[^1] > 0.05f )
				lines.Add( x );
		}

		return lines;
	}

	/// <summary>Where <paramref name="solid"/> crosses the plane, as a segment in (u, v) around <paramref name="origin"/>.</summary>
	static bool Crossing( Solid solid, Vector3 normal, float plane, Vector3 origin, Vector3 u, Vector3 v, out Vector2 a, out Vector2 b )
	{
		a = default;
		b = default;
		var points = solid.Points;

		// only faces that pass through the plane, not ones that end on it
		var below = float.MaxValue;
		var above = float.MinValue;
		foreach ( var p in points )
		{
			var d = Vector3.Dot( p, normal ) - plane;
			below = MathF.Min( below, d );
			above = MathF.Max( above, d );
		}

		if ( below > -0.01f || above < 0.01f )
			return false;

		var found = 0;
		for ( var i = 0; i < points.Length && found < 2; i++ )
		{
			var p = points[i];
			var q = points[(i + 1) % points.Length];
			var dp = Vector3.Dot( p, normal ) - plane;
			var dq = Vector3.Dot( q, normal ) - plane;
			if ( (dp > 0f) == (dq > 0f) )
				continue;

			var x = p + (q - p) * (dp / (dp - dq)) - origin;
			var at = new Vector2( Vector3.Dot( x, u ), Vector3.Dot( x, v ) );
			if ( found == 0 )
				a = at;
			else
				b = at;

			found++;
		}

		return found == 2 && (b - a).Length >= 0.25f;
	}

	enum Hit { Nothing, Enters, Leaves }

	/// <summary>
	/// A cell is hidden when a ray along the normal starts inside a solid and the other ray doesn't start
	/// outside one: it leaves a solid too, or meets nothing within <see cref="Depth"/>. Some brushes lack the
	/// face on one side: the power station's upper posts (2026-12-09) have only their outer face.
	/// </summary>
	static bool Hidden( Hit a, Hit b ) => (a == Hit.Leaves || b == Hit.Leaves) && a != Hit.Enters && b != Hit.Enters;

	/// <summary>What a ray from <paramref name="from"/> along <paramref name="direction"/> meets first, within <see cref="Depth"/>.</summary>
	static Hit Probe( Vector3 from, Vector3 direction, List<Solid> solids )
	{
		var best = float.MaxValue;
		var inside = false;
		foreach ( var solid in solids )
		{
			var facing = Vector3.Dot( solid.Normal, direction );
			if ( MathF.Abs( facing ) < 1e-4f )
				continue;

			var t = (Vector3.Dot( solid.Normal, solid.Points[0] ) - Vector3.Dot( solid.Normal, from )) / facing;
			if ( t <= 1e-3f || t > Depth )
				continue;

			// a nearer face wins; where two faces meet (one brush ends as the next begins), leaving one counts
			var nearer = t < best - 0.01f;
			var tie = !nearer && t <= best + 0.01f;
			if ( !nearer && !(tie && facing > 0f && !inside) )
				continue;

			if ( !solid.Contains( from + direction * t ) )
				continue;

			best = nearer ? t : MathF.Min( best, t );
			inside = facing > 0f;
		}

		return best == float.MaxValue ? Hit.Nothing : inside ? Hit.Leaves : Hit.Enters;
	}
}
