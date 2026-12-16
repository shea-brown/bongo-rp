using System;
using System.Collections.Generic;
using Sandbox;

/// <summary>
/// How cracks look (2026-12-10: "make the ... cobweb effects maybe look a little bit more realistic ... they look
/// pretty like cartoonish right now"; docs/glass.md, "Realistic cracks"). Where the glass breaks is unchanged: the lines
/// still follow the seams between pieces (and the marks' own lines). What changed is how they're drawn:
/// <list type="bullet">
/// <item>Translucent, not solid white: a copy of the engine's <c>primary_white_trans.vmat</c> (standard shader, lit,
/// alpha blended) with a texture made here once (<see cref="CrackAtlas"/>), shared by every pane.</item>
/// <item>Each line is a soft core that fades out across its width, and tapers and fades along its length with the
/// distance from the hit, so radial cracks run out to nothing instead of ending in a cut-off bar. How strong a line
/// is at each end rides in the texture coordinate (the atlas's line strip ramps from clear to full along u), because
/// the shader has no vertex colour.</item>
/// <item>Lines are a little jagged (longer seams get a few bends) and vary in strength, outer rings more than
/// spokes, and some far ring segments aren't drawn, so rings read as broken arcs rather than polygons.</item>
/// <item>A bullet hole gets a ring of crushed, frosted glass round it; a light hit (crack-only) and a mark get a
/// crushed chip at the point of impact.</item>
/// </list>
/// Cost: still one extra mesh per damaged pane, built only when its state changes; one 256 x 128 texture and one
/// material for the whole game.
/// </summary>
public sealed partial class GlassPane
{
	/// <summary>Line width (the quad; the visible core is about half of it) next to the hit and at a crack's far end.</summary>
	const float CrackWidthNear = 0.3f;
	const float CrackWidthFar = 0.1f;

	/// <summary>A bullet hole's frosted ring reaches this many hole radii out.</summary>
	const float FrostReach = 2.4f;

	// The atlas: lines in x 0-127, y 0-63 (u: strength, v: across the line); the frosted ring round a hole in
	// x 128-255, y 0-127; a crushed chip (no hole) in x 0-63, y 64-127.
	const int AtlasWidth = 256;
	const int AtlasHeight = 128;
	const float LineV0 = 0.5f / AtlasHeight;
	const float LineV1 = 63.5f / AtlasHeight;

	static Texture _crackAtlas;
	static Material _crackMaterial;

	/// <summary>Where a hit landed, for the crushed glass at the point: a bullet hole's radius, or a chip's size.</summary>
	readonly List<(Vector2 P, float Size, bool Hole)> _impacts = new();

	static Material CrackMaterial()
	{
		if ( _crackMaterial is not null )
			return _crackMaterial;

		var material = Material.Load( "materials/dev/primary_white_trans.vmat" )?.CreateCopy();
		if ( material is null )
		{
			Log.Warning( "GlassPane: no translucent crack material, falling back to white" );
			return _crackMaterial = Material.Load( "materials/default/white.vmat" );
		}

		material.Set( "g_tColor", CrackAtlas() );
		return _crackMaterial = material;
	}

	// ---------------------------------------------------------------------------------------------
	// Drawing (rebuilt with the pane's model, never per frame)

	/// <summary>Lines along the seams near each hit: strongest by the hole, fading out with distance.</summary>
	void AddCracks( List<Vertex> vertices, List<int> indices )
	{
		if ( _hits.Count == 0 )
			return;

		foreach ( var (a, b) in _seams )
		{
			var d = b - a;
			var length = d.Length;
			if ( length < 0.01f )
				continue;

			var dir = d / length;
			var mid = (a + b) * 0.5f;

			// the hit that reaches the middle most decides whether this is a radial crack or a ring (as before); a
			// long seam shows where it passes within a hit's reach, fading out beyond
			var radial = false;
			var best = float.MinValue;
			var reached = false;
			foreach ( var (p, reach) in _hits )
			{
				var offset = mid - p;
				var distance = offset.Length;
				var isRadial = distance > 0.01f && MathF.Abs( Vector2.Dot( dir, offset / distance ) ) > 0.85f;
				var limit = isRadial ? reach * RadialReach : reach;
				var near = 1f - distance / limit;
				if ( near > best )
				{
					best = near;
					radial = isRadial;
				}

				var along = Math.Clamp( Vector2.Dot( p - a, dir ), 0f, length );
				if ( (a + dir * along - p).Length < limit )
					reached = true;
			}

			if ( !reached )
				continue;

			// each crack its own strength (light catches some more than others); far ring segments now and then
			// not at all, so the rings are broken arcs
			var hash = Hash01( mid * 1.37f );
			if ( !radial && best < 0.3f && hash < 0.35f )
				continue;

			var gain = radial ? 0.7f + 0.3f * hash : 0.45f + 0.4f * hash;
			var maxWidth = radial ? CrackWidthNear : CrackWidthNear * 0.7f;

			// a few bends on longer seams; the ends stay put so the lines still meet
			var parts = Math.Clamp( (int)(length / 2.5f), 1, 12 );
			var normal = new Vector2( -dir.y, dir.x );
			var wobble = MathF.Min( 0.18f, length * 0.04f );
			var prev = a;
			var prevStrength = CrackStrength( a, mid, dir ) * gain;
			for ( var i = 1; i <= parts; i++ )
			{
				var t = (float)i / parts;
				var q = a + d * t;
				if ( i < parts )
					q += normal * ((Hash01( q * 2.11f + new Vector2( 3.7f, 1.3f ) ) - 0.5f) * 2f * wobble);

				var strength = CrackStrength( q, mid, dir ) * gain;
				if ( prevStrength > 0.02f || strength > 0.02f )
				{
					AddStroke( vertices, indices, prev, q,
						CrackWidthFar + (maxWidth - CrackWidthFar) * prevStrength,
						CrackWidthFar + (maxWidth - CrackWidthFar) * strength,
						prevStrength, strength );
				}

				prev = q;
				prevStrength = strength;
			}
		}
	}

	/// <summary>
	/// 0..1: how strongly a seam through <paramref name="mid"/> (along <paramref name="dir"/>) shows at
	/// <paramref name="point"/>, from the nearest hit's reach. Radial seams reach <see cref="RadialReach"/> times further.
	/// </summary>
	float CrackStrength( Vector2 point, Vector2 mid, Vector2 dir )
	{
		var strength = 0f;
		foreach ( var (p, reach) in _hits )
		{
			var offset = mid - p;
			var distance = offset.Length;
			var radial = distance > 0.01f && MathF.Abs( Vector2.Dot( dir, offset / distance ) ) > 0.85f;
			var limit = radial ? reach * RadialReach : reach;
			var near = 1f - (point - p).Length / limit;
			if ( near > strength )
				strength = near;
		}

		// eases off towards the far end, so a crack runs out rather than stopping
		return strength <= 0f ? 0f : MathF.Min( 1f, MathF.Pow( strength, 0.85f ) * 1.1f );
	}

	/// <summary>Frosted glass round each bullet hole and a crushed chip where a light hit cracked the glass.</summary>
	void AddImpacts( List<Vertex> vertices, List<int> indices )
	{
		if ( _broken || _impacts.Count == 0 )
			return;

		foreach ( var (p, size, hole) in _impacts )
		{
			var spin = Hash01( p * 3.1f ) * MathF.PI * 2f;
			if ( !hole )
			{
				if ( OnGlass( p ) )
					AddChip( vertices, indices, p, size * 2.2f, spin );
				continue;
			}

			// a ring of quads, each left out where its glass has gone (a later hit knocked it out)
			const int segments = 10;
			var inner = size * 0.75f;
			var outer = size * FrostReach;
			for ( var i = 0; i < segments; i++ )
			{
				var a0 = MathF.PI * 2f * i / segments;
				var a1 = MathF.PI * 2f * (i + 1) / segments;
				var am = (a0 + a1) * 0.5f;
				if ( !OnGlass( p + new Vector2( MathF.Cos( am ), MathF.Sin( am ) ) * (size * 1.6f) ) )
					continue;

				var d0 = new Vector2( MathF.Cos( a0 ), MathF.Sin( a0 ) );
				var d1 = new Vector2( MathF.Cos( a1 ), MathF.Sin( a1 ) );
				AddQuad( vertices, indices,
					p + d0 * inner, FrostUv( d0 * inner, outer, spin ),
					p + d0 * outer, FrostUv( d0 * outer, outer, spin ),
					p + d1 * outer, FrostUv( d1 * outer, outer, spin ),
					p + d1 * inner, FrostUv( d1 * inner, outer, spin ) );
			}
		}
	}

	/// <summary>The marks' lines and chips (laminated and bulletproof glass), drawn like the cracks.</summary>
	void AddMarks( List<Vertex> vertices, List<int> indices )
	{
		if ( _marks.Count == 0 )
			return;

		var holed = IsHoled;
		foreach ( var mark in _marks )
		{
			if ( holed && !OnGlass( mark.Point ) )
				continue;

			foreach ( var line in mark.Lines )
			{
				if ( holed && !OnGlass( (line.A + line.B) * 0.5f ) )
					continue;

				AddStroke( vertices, indices, line.A, line.B, line.WidthA, line.WidthB, line.StrengthA, line.StrengthB );
			}

			// the chip, kept inside the pane near the frame
			var half = mark.CoreRadius * (mark.Web ? 2.4f : 2.2f);
			var p = mark.Point;
			half = MathF.Min( half, MathF.Min( MathF.Min( p.x - _outline.Min.x, _outline.Max.x - p.x ), MathF.Min( p.y - _outline.Min.y, _outline.Max.y - p.y ) ) );
			if ( half > 0.1f )
				AddChip( vertices, indices, p, half, mark.Spin );
		}
	}

	void AddChip( List<Vertex> vertices, List<int> indices, Vector2 p, float half, float spin )
	{
		var x = new Vector2( half, 0f );
		var y = new Vector2( 0f, half );
		AddQuad( vertices, indices,
			p - x - y, ChipUv( new Vector2( -1f, -1f ), spin ),
			p + x - y, ChipUv( new Vector2( 1f, -1f ), spin ),
			p + x + y, ChipUv( new Vector2( 1f, 1f ), spin ),
			p - x + y, ChipUv( new Vector2( -1f, 1f ), spin ) );
	}

	static Vector2 Rotate( Vector2 v, float angle )
	{
		var c = MathF.Cos( angle );
		var s = MathF.Sin( angle );
		return new Vector2( v.x * c - v.y * s, v.x * s + v.y * c );
	}

	/// <summary>Atlas uv of a point <paramref name="offset"/> from a hole, its frost reaching <paramref name="outer"/>.</summary>
	static Vector2 FrostUv( Vector2 offset, float outer, float spin )
	{
		var o = Rotate( offset / outer, spin );
		return new Vector2( (192f + o.x * 63.5f) / AtlasWidth, (64f - o.y * 63.5f) / AtlasHeight );
	}

	/// <summary>Atlas uv of a chip's corner, <paramref name="corner"/> in -1..1.</summary>
	static Vector2 ChipUv( Vector2 corner, float spin )
	{
		// the rotated square's corners reach 1.41 out: shrink so they stay inside the chip's tile
		var o = Rotate( corner, spin ) * 0.7071f;
		return new Vector2( (32f + o.x * 31.5f) / AtlasWidth, (96f - o.y * 31.5f) / AtlasHeight );
	}

	/// <summary>One line: a quad from a to b, its width and strength (0..1) given at each end.</summary>
	static void AddStroke( List<Vertex> vertices, List<int> indices, Vector2 a, Vector2 b, float widthA, float widthB, float strengthA, float strengthB )
	{
		var d = b - a;
		var length = d.Length;
		if ( length < 0.01f )
			return;

		var side = new Vector2( -d.y, d.x ) / length * 0.5f;
		var ua = LineU( strengthA );
		var ub = LineU( strengthB );
		AddQuad( vertices, indices,
			a - side * widthA, new Vector2( ua, LineV0 ),
			b - side * widthB, new Vector2( ub, LineV0 ),
			b + side * widthB, new Vector2( ub, LineV1 ),
			a + side * widthA, new Vector2( ua, LineV1 ) );
	}

	/// <summary>The line strip's u for a strength: its alpha ramps from clear (0) to full (1) along u.</summary>
	static float LineU( float strength ) => (0.5f + Math.Clamp( strength, 0f, 1f ) * 126f) / AtlasWidth;

	/// <summary>
	/// A quad in the middle of the sheet, drawn from both sides, each with its own normal so it's lit right from
	/// either. Corners in order round the quad, either way round.
	/// </summary>
	static void AddQuad( List<Vertex> vertices, List<int> indices, Vector2 p0, Vector2 t0, Vector2 p1, Vector2 t1, Vector2 p2, Vector2 t2, Vector2 p3, Vector2 t3 )
	{
		// counter-clockwise seen from +X
		var ccw = (p1.x - p0.x) * (p2.y - p0.y) - (p1.y - p0.y) * (p2.x - p0.x) >= 0f;

		for ( var face = 0; face < 2; face++ )
		{
			var normal = face == 0 ? Vector3.Forward : Vector3.Backward;
			var tangent = face == 0 ? Vector3.Left : Vector3.Right;
			var start = vertices.Count;
			vertices.Add( CrackVertex( p0, t0, normal, tangent ) );
			vertices.Add( CrackVertex( p1, t1, normal, tangent ) );
			vertices.Add( CrackVertex( p2, t2, normal, tangent ) );
			vertices.Add( CrackVertex( p3, t3, normal, tangent ) );

			if ( (face == 0) == ccw )
			{
				indices.Add( start ); indices.Add( start + 1 ); indices.Add( start + 2 );
				indices.Add( start ); indices.Add( start + 2 ); indices.Add( start + 3 );
			}
			else
			{
				indices.Add( start ); indices.Add( start + 2 ); indices.Add( start + 1 );
				indices.Add( start ); indices.Add( start + 3 ); indices.Add( start + 2 );
			}
		}
	}

	static Vertex CrackVertex( Vector2 p, Vector2 uv, Vector3 normal, Vector3 tangent ) =>
		new( new Vector3( 0f, p.x, p.y ), normal, tangent, new Vector4( uv.x, uv.y, 0f, 0f ) ) { Tangent = new Vector4( tangent, 1f ) };

	// ---------------------------------------------------------------------------------------------
	// The texture, made once

	static Texture CrackAtlas()
	{
		if ( _crackAtlas is not null && _crackAtlas.IsValid() )
			return _crackAtlas;

		var pixels = new byte[AtlasWidth * AtlasHeight * 4];

		// white everywhere, so filtering never pulls a dark fringe in from a clear texel
		for ( var i = 0; i < pixels.Length; i += 4 )
		{
			pixels[i] = 255;
			pixels[i + 1] = 255;
			pixels[i + 2] = 255;
		}

		// lines: a thin bright core with a soft edge across v, times the strength along u
		for ( var y = 0; y < 64; y++ )
		{
			var across = MathF.Abs( (y + 0.5f) / 64f - 0.5f ) * 2f;
			var profile = 0.85f * MathF.Exp( -(across / 0.28f) * (across / 0.28f) ) + 0.15f * MathF.Pow( MathF.Max( 0f, 1f - across ), 2f );
			for ( var x = 0; x < 128; x++ )
				pixels[(y * AtlasWidth + x) * 4 + 3] = ToByte( profile * x / 127f );
		}

		// the frosted ring round a hole, and the crushed chip
		for ( var y = 0; y < 128; y++ )
		{
			for ( var x = 128; x < 256; x++ )
			{
				var (alpha, shade) = Radial( (x + 0.5f - 192f) / 63.5f, (y + 0.5f - 64f) / 63.5f, true, x, y, 63.5f );
				SetTexel( pixels, x, y, alpha, shade );
			}
		}

		for ( var y = 64; y < 128; y++ )
		{
			for ( var x = 0; x < 64; x++ )
			{
				var (alpha, shade) = Radial( (x + 0.5f - 32f) / 31.5f, (y + 0.5f - 96f) / 31.5f, false, x, y, 31.5f );
				SetTexel( pixels, x, y, alpha, shade );
			}
		}

		_crackAtlas = Texture.Create( AtlasWidth, AtlasHeight ).WithMips().WithData( pixels ).Finish();
		return _crackAtlas;
	}

	static void SetTexel( byte[] pixels, int x, int y, float alpha, float shade )
	{
		var i = (y * AtlasWidth + x) * 4;
		var c = ToByte( shade );
		pixels[i] = c;
		pixels[i + 1] = c;
		pixels[i + 2] = c;
		pixels[i + 3] = ToByte( alpha );
	}

	static byte ToByte( float v ) => (byte)Math.Clamp( (int)(v * 255f + 0.5f), 0, 255 );

	/// <summary>
	/// One texel of a radial impact (dx, dy in -1..1): round a hole, a clear middle, a chipped lip and a band of
	/// crushed, frosted glass; for a chip, a greyer pit in a crushed spot. Fine radial hairlines run out past both.
	/// </summary>
	static (float Alpha, float Shade) Radial( float dx, float dy, bool hole, int px, int py, float radiusPixels )
	{
		var r = MathF.Sqrt( dx * dx + dy * dy );
		if ( r >= 1f )
			return (0f, 1f);

		// chipped flakes: patchy, with sharp-ish edges, out to a ragged edge (not a neat disc)
		var noise = Noise( px * 0.3f, py * 0.3f ) * 0.7f + Noise( px * 1.1f + 17f, py * 1.1f + 5f ) * 0.3f;
		var flakes = Smooth( 0.4f, 0.68f, noise );
		var angle = MathF.Atan2( dy, dx );
		var ragged = Noise( MathF.Cos( angle ) * 2.2f + (hole ? 5f : 11f), MathF.Sin( angle ) * 2.2f + 5f );
		float alpha;
		var shade = 1f;
		float hairStart;
		if ( hole )
		{
			var edge = Smooth( 0.27f, 0.32f, r );
			var lip = edge * (1f - Smooth( 0.31f, 0.38f, r )) * 0.5f;
			var outer = 0.42f + 0.2f * ragged;
			var crushed = edge * (1f - Smooth( outer - 0.1f, outer + 0.04f, r )) * (0.12f + 0.45f * flakes);
			alpha = MathF.Max( lip, crushed );
			hairStart = 0.32f;
		}
		else
		{
			var pit = 1f - Smooth( 0.07f, 0.15f, r );
			var outer = 0.3f + 0.2f * ragged;
			var crushed = (1f - Smooth( outer - 0.12f, outer + 0.04f, r )) * (0.15f + 0.45f * flakes);
			alpha = MathF.Max( pit * 0.7f, crushed );
			shade = 1f - 0.4f * pit;
			hairStart = 0.12f;
		}

		// hairlines: one in some wedges, at a hashed angle and length
		const int wedges = 28;
		var turn = (angle / (MathF.PI * 2f) + 0.5f) * wedges;
		var wedge = (int)MathF.Floor( turn );
		var key = ((wedge % wedges) + wedges) % wedges;
		if ( Hash( key, 29 ) < 0.55f )
		{
			var centre = 0.2f + 0.6f * Hash( key, 7 );
			var arc = (turn - wedge - centre) / wedges * MathF.PI * 2f * r * radiusPixels;
			var length = (hole ? 0.55f : 0.45f) + 0.4f * Hash( key, 13 );
			var along = MathF.Max( 0f, 1f - r / length );
			var hair = MathF.Exp( -(arc / 0.5f) * (arc / 0.5f) ) * MathF.Pow( along, 0.7f ) * Smooth( hairStart, hairStart + 0.06f, r );
			alpha = MathF.Max( alpha, hair * 0.4f );
		}

		return (alpha, shade);
	}

	static float Smooth( float from, float to, float x )
	{
		var t = Math.Clamp( (x - from) / (to - from), 0f, 1f );
		return t * t * (3f - 2f * t);
	}

	static float Hash( int x, int y ) => (GlassRng.Mix( (uint)x * 73856093u, (uint)y * 19349663u ) >> 8) * (1f / 16777216f);

	/// <summary>Value noise, 0..1.</summary>
	static float Noise( float x, float y )
	{
		var ix = (int)MathF.Floor( x );
		var iy = (int)MathF.Floor( y );
		var fx = x - ix;
		var fy = y - iy;
		fx = fx * fx * (3f - 2f * fx);
		fy = fy * fy * (3f - 2f * fy);
		var a = Hash( ix, iy ) + (Hash( ix + 1, iy ) - Hash( ix, iy )) * fx;
		var b = Hash( ix, iy + 1 ) + (Hash( ix + 1, iy + 1 ) - Hash( ix, iy + 1 )) * fx;
		return a + (b - a) * fy;
	}
}
