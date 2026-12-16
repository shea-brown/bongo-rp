using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// What a sheet of glass does when it's hit (2026-12-09: banks bulletproof, gas stations "shatterproof",
/// ordinary glass elsewhere; docs/glass.md, "Glass types"). Chosen per pane by the building box its centre is in
/// (<see cref="GlassArea"/>, in the map's <see cref="DoorRules.GlassAreas"/>).
/// </summary>
public enum GlassType
{
	/// <summary>Ordinary glass: holes, webs, pieces fall, cars and bodies go through (docs/glass.md).</summary>
	Normal,

	/// <summary>
	/// Laminated ("shatterproof"): every hit webs it and nothing falls. It gives way only where it has taken a
	/// lot (<see cref="GlassPane.LaminatedGiveWay"/> worth of hits close together: eight bullets, four heavy
	/// swings, three rams with a car), and then only there.
	/// </summary>
	Laminated,

	/// <summary>Never breaks. Each hit leaves a chip with a small star of cracks; heavy hits star bigger.</summary>
	Bulletproof,
}

/// <summary>What made a hit, so the glass type can decide what it does (<see cref="GlassPane.Resolve"/>).</summary>
public enum GlassHitKind
{
	Bullet,
	Melee,

	/// <summary>Crush or impact damage.</summary>
	Blunt,
	Explosion,

	/// <summary>A player walking or running into the glass.</summary>
	Player,

	/// <summary>A car or a physics prop moving into the glass.</summary>
	Body,
}

/// <summary>
/// A building box with a glass type, in a map's <see cref="DoorRules"/> (<c>GlassAreas</c>). The first box
/// containing a pane's centre decides it; panes in no box are <see cref="GlassType.Normal"/>.
/// </summary>
public sealed class GlassArea
{
	/// <summary>For logs and the doc, like "Bank".</summary>
	[Property] public string Name { get; set; }

	[Property] public Vector3 Center { get; set; }

	/// <summary>Full width, depth and height of the box, in world units.</summary>
	[Property] public Vector3 Size { get; set; } = new( 256, 256, 256 );

	[Property] public GlassType Type { get; set; }

	/// <summary>
	/// Materials that are glass in this box although their path doesn't say "glass". Their two-sided faces
	/// whose centre is in the box become panes like any other glass. Rockford's fire and EMS station windows are
	/// <c>materials/ocrp/urban/window3.vmat</c> (translucent, the frames drawn in the texture): without this
	/// they stayed part of the building, and shooting them felt like shooting a wall (2026-12-09). Matched
	/// as a case-insensitive part of the material's path.
	/// </summary>
	[Property] public List<string> AlsoGlass { get; set; } = new();

	public bool Contains( Vector3 position )
	{
		var half = Size * 0.5f;
		var d = position - Center;
		return MathF.Abs( d.x ) <= MathF.Abs( half.x )
			&& MathF.Abs( d.y ) <= MathF.Abs( half.y )
			&& MathF.Abs( d.z ) <= MathF.Abs( half.z );
	}

	/// <summary>Whether <paramref name="materialPath"/> is one of this box's <see cref="AlsoGlass"/> materials.</summary>
	public bool CountsAsGlass( string materialPath )
	{
		if ( string.IsNullOrEmpty( materialPath ) || AlsoGlass is null )
			return false;

		foreach ( var part in AlsoGlass )
		{
			if ( !string.IsNullOrWhiteSpace( part ) && materialPath.IndexOf( part.Trim(), StringComparison.OrdinalIgnoreCase ) >= 0 )
				return true;
		}

		return false;
	}

	/// <summary>The first area in <paramref name="areas"/> containing <paramref name="position"/>, or null.</summary>
	public static GlassArea Find( IReadOnlyList<GlassArea> areas, Vector3 position )
	{
		if ( areas is null )
			return null;

		for ( var i = 0; i < areas.Count; i++ )
		{
			if ( areas[i] is not null && areas[i].Contains( position ) )
				return areas[i];
		}

		return null;
	}
}

/// <summary>
/// A face's own texture mapping, carried over to the pane that replaces it: UV = (S·p, T·p) + Offset for a point
/// p in the pane's plane (u, v). Used for glass whose texture is fitted to the face (the fire station's window3:
/// one window drawing per face) rather than tiled; plain glass keeps the tiled mapping (<see cref="GlassPane"/>).
/// </summary>
public readonly struct GlassUv
{
	public readonly Vector2 S;
	public readonly Vector2 T;
	public readonly Vector2 Offset;
	public readonly bool IsSet;

	public GlassUv( Vector2 s, Vector2 t, Vector2 offset )
	{
		S = s;
		T = t;
		Offset = offset;
		IsSet = true;
	}

	public Vector2 Map( Vector2 p ) => new( S.x * p.x + S.y * p.y + Offset.x, T.x * p.x + T.y * p.y + Offset.y );

	/// <summary>The same mapping for points measured from <paramref name="origin"/> (a section of the slab).</summary>
	public GlassUv Shift( Vector2 origin ) => IsSet ? new GlassUv( S, T, Map( origin ) ) : this;

	/// <summary>
	/// The affine map taking the polygon's points to its texture coordinates, from the first three corners that
	/// aren't in a line. Unset when there's no such triple.
	/// </summary>
	public static GlassUv Fit( IReadOnlyList<Vector2> points, IReadOnlyList<Vector2> uvs )
	{
		if ( points is null || uvs is null || points.Count < 3 || uvs.Count < points.Count )
			return default;

		for ( var a = 0; a < points.Count; a++ )
		for ( var b = a + 1; b < points.Count; b++ )
		for ( var c = b + 1; c < points.Count; c++ )
		{
			var e1 = points[b] - points[a];
			var e2 = points[c] - points[a];
			var det = e1.x * e2.y - e1.y * e2.x;
			if ( MathF.Abs( det ) < 1f )
				continue;

			var d1 = uvs[b] - uvs[a];
			var d2 = uvs[c] - uvs[a];

			// [d1 d2] = M [e1 e2]  =>  M = [d1 d2] [e1 e2]^-1
			var inv00 = e2.y / det;
			var inv01 = -e2.x / det;
			var inv10 = -e1.y / det;
			var inv11 = e1.x / det;

			var s = new Vector2( d1.x * inv00 + d2.x * inv10, d1.x * inv01 + d2.x * inv11 );
			var t = new Vector2( d1.y * inv00 + d2.y * inv10, d1.y * inv01 + d2.y * inv11 );
			var offset = new Vector2(
				uvs[a].x - (s.x * points[a].x + s.y * points[a].y),
				uvs[a].y - (t.x * points[a].x + t.y * points[a].y) );
			return new GlassUv( s, t, offset );
		}

		return default;
	}
}
