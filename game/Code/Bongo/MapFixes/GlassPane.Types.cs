using System;
using System.Collections.Generic;
using Sandbox;

/// <summary>
/// Glass types (2026-12-09; docs/glass.md, "Glass types"): what laminated and bulletproof glass do with a hit.
///
/// The host decides (<see cref="Resolve"/>, called for every hit before it's stored), so the hit list stays the
/// whole state and every peer replays the same thing whatever it thinks the pane is:
/// <list type="bullet">
/// <item><b>Bulletproof</b>: every hit becomes a mark (<see cref="FlagMark"/>): a pale chip with a small star of
/// cracks, bigger and with a second ring for heavy hits, plus a glass knock and a few crumbs. Nothing is cut, the
/// collider never opens: bodies and cars stop at it like a wall. Marks go when the pane regrows.</item>
/// <item><b>Laminated</b>: every hit becomes a web (<see cref="FlagMark"/> | <see cref="FlagWeb"/>) and nothing
/// falls, until the hits close to one spot add up to <see cref="LaminatedGiveWay"/>; that hit knocks a hole there
/// like ordinary glass (a car-shaped one for a car). Bodies don't push through it.</item>
/// </list>
/// Marks are drawn like the crack lines (GlassPane.Cracks.cs: soft translucent lines that taper and fade, plus a
/// crushed chip), a few dozen to a couple of hundred per hit, so a shot-up bank window costs about what a shot-up
/// ordinary one does.
/// </summary>
public sealed partial class GlassPane
{
	/// <summary>A mark only (laminated or bulletproof glass): nothing breaks. The hit's radius is (size, weight).</summary>
	public const int FlagMark = 64;

	/// <summary>The mark is a laminated web (wider, more rings) rather than a bulletproof chip.</summary>
	public const int FlagWeb = 128;

	/// <summary>A heavy hit: a bigger star on bulletproof glass; on laminated glass, the hit that gave way.</summary>
	public const int FlagHeavy = 256;

	/// <summary>An explosion (the host's own hits; ordinary glass never sees it).</summary>
	public const int FlagBlast = 512;

	/// <summary>
	/// Laminated glass gives way where the weight of the marks within <see cref="LaminatedReach"/> of a hit
	/// (plus the region it covers) reaches this, the new hit included. A bullet weighs 1 (a 90+ damage one 3),
	/// a swing 1 or 2, a light prop 1, a car or heavy prop 3, an explosion 2 to 5: eight pistol shots on one spot,
	/// three rams with a car. It's what laminated glass does: it holds against a hit or two anywhere, and a
	/// determined attack on one spot gets through (that's how smash-and-grab works), so a robbery at a gas station
	/// takes a while and makes noise instead of one shot.
	/// </summary>
	public const float LaminatedGiveWay = 8f;

	/// <summary>Marks this far from a hit (beyond its own region) count towards it giving way.</summary>
	public const float LaminatedReach = 14f;

	/// <summary>The hole laminated glass gives way with, for a bullet or a swing (radius).</summary>
	public const float LaminatedHole = 10f;

	/// <summary>
	/// An explosion at least this strong where it reaches the pane shatters laminated and bulletproof glass whole
	/// (a direct RPG hit is 150, falling off with distance); weaker blasts web or mark it as before.
	/// </summary>
	public const float BlastBreaksAnyGlass = 100f;

	/// <summary>Bulletproof: a bullet or a swing at least this strong stars bigger.</summary>
	const float HeavyMarkDamage = 60f;
	const float HeavyMarkMelee = 40f;

	public GlassType Type { get; private set; } = GlassType.Normal;

	/// <summary>One chip or web: where, how big, how much it counts towards laminated glass giving way, its lines.</summary>
	sealed class Mark
	{
		public Vector2 Point;
		public float Size;
		public float Weight;
		public bool Web;
		public bool Heavy;
		/// <summary>The crushed chip at the point: its radius, and a turn so no two look alike.</summary>
		public float CoreRadius;
		public float Spin;
		public readonly List<CrackLine> Lines = new();
	}

	/// <summary>One line of a mark, with its width and strength (0..1, how much it shows) at each end.</summary>
	readonly record struct CrackLine( Vector2 A, Vector2 B, float WidthA, float WidthB, float StrengthA, float StrengthB );

	readonly List<Mark> _marks = new();

	public int MarkCount => _marks.Count;

	// ---------------------------------------------------------------------------------------------
	// Host: what this glass does with a hit

	/// <summary>
	/// Host, before a hit is stored: turn it into what this kind of glass does with it. Ordinary glass keeps it
	/// (hint flags stripped, so its hit lists are as before); false drops it (a body against glass that holds).
	/// <paramref name="strength"/> is the damage (a body's momentum for <see cref="GlassHitKind.Body"/>).
	/// </summary>
	public bool Resolve( ref Vector2 point, ref int flags, ref Vector2 radius, GlassHitKind kind, float strength )
	{
		if ( (flags & FlagShatter) != 0 )
			return true;

		if ( Type == GlassType.Normal )
		{
			flags &= ~(FlagMark | FlagWeb | FlagHeavy | FlagBlast);
			return true;
		}

		// bodies never push through glass that holds; cars and props are judged below
		if ( kind == GlassHitKind.Player )
			return false;

		// a rocket-strength blast takes laminated and bulletproof glass out whole (2026-12-15: "a rocket didn't
		// blow up a glass pane instantly, registered as a bullet mark")
		if ( kind == GlassHitKind.Explosion && strength >= BlastBreaksAnyGlass )
		{
			flags = FlagShatter | (flags & FlagReverse);
			return true;
		}

		var keep = flags & (FlagReverse | FlagBullet);
		var light = (flags & FlagLight) != 0;

		if ( Type == GlassType.Bulletproof )
		{
			var heavy = kind switch
			{
				GlassHitKind.Bullet => strength >= HeavyMarkDamage,
				GlassHitKind.Melee => strength >= HeavyMarkMelee,
				GlassHitKind.Blunt => strength >= HeavyMarkDamage,
				GlassHitKind.Explosion => true,
				GlassHitKind.Body => !light,
				_ => false,
			};

			var size = kind switch
			{
				GlassHitKind.Bullet => Math.Clamp( 2.5f + strength * 0.06f, 3f, 9f ) * (heavy ? 1.4f : 1f),
				GlassHitKind.Melee => Math.Clamp( 3f + strength * 0.25f, 4f, 12f ),
				GlassHitKind.Blunt => Math.Clamp( 3f + strength * 0.15f, 3f, 12f ),
				GlassHitKind.Explosion => Math.Clamp( strength * 0.12f, 6f, 18f ),
				GlassHitKind.Body => heavy ? Math.Clamp( MathF.Min( radius.x, radius.y ) * 0.35f, 8f, 16f ) : 4f,
				_ => 4f,
			};

			flags = FlagMark | keep | (heavy ? FlagHeavy : 0);
			radius = new Vector2( size, 1f );
			return true;
		}

		// laminated
		var weight = kind switch
		{
			GlassHitKind.Bullet => strength >= HeavyBulletDamage ? 3f : 1f,
			GlassHitKind.Melee => strength >= LightMeleeDamage ? 2f : 1f,
			GlassHitKind.Blunt => strength >= LightBluntDamage ? 2f : 1f,
			GlassHitKind.Explosion => Math.Clamp( 2f + strength / 40f, 2f, 5f ),
			GlassHitKind.Body => light ? 1f : 3f,
			_ => 1f,
		};

		var area = (flags & FlagArea) != 0 ? MathF.Max( radius.x, radius.y ) : 0f;
		if ( WeightNear( point, area + LaminatedReach ) + weight >= LaminatedGiveWay )
		{
			// it gives way here: a hole like ordinary glass's
			if ( kind == GlassHitKind.Body )
			{
				flags = FlagArea | FlagBox | FlagHeavy | (flags & FlagReverse);
			}
			else if ( kind == GlassHitKind.Explosion && area > 0f )
			{
				flags = FlagArea | FlagHeavy | FlagBlast | (flags & FlagReverse);
			}
			else
			{
				var r = MathF.Max( area, LaminatedHole );
				flags = FlagArea | FlagHeavy | (flags & FlagReverse);
				radius = new Vector2( r, r );
			}

			return true;
		}

		var web = kind switch
		{
			GlassHitKind.Bullet => Math.Clamp( 6f + strength * 0.1f, 6f, 14f ),
			GlassHitKind.Melee => Math.Clamp( 7f + strength * 0.3f, 8f, 18f ),
			GlassHitKind.Blunt => Math.Clamp( 6f + strength * 0.2f, 6f, 18f ),
			GlassHitKind.Explosion => Math.Clamp( strength * 0.2f, 12f, 30f ),
			GlassHitKind.Body => light ? 8f : Math.Clamp( MathF.Min( radius.x, radius.y ) * 0.6f, 14f, 30f ),
			_ => 8f,
		};

		flags = FlagMark | FlagWeb | keep | (weight >= 3f ? FlagHeavy : 0);
		radius = new Vector2( web, weight );
		return true;
	}

	/// <summary>
	/// Whether a hit here (region half size <paramref name="radius"/>, worth <paramref name="weight"/>) would make
	/// laminated glass give way: a client's car uses it to let itself through before the host's answer arrives.
	/// </summary>
	public bool WouldGiveWay( Vector2 point, Vector2 radius, float weight ) =>
		Type == GlassType.Laminated && WeightNear( point, MathF.Max( radius.x, radius.y ) + LaminatedReach ) + weight >= LaminatedGiveWay;

	/// <summary>The weight of the marks still on the glass within <paramref name="reach"/> of <paramref name="point"/>.</summary>
	float WeightNear( Vector2 point, float reach )
	{
		var total = 0f;
		var holed = IsHoled;
		foreach ( var mark in _marks )
		{
			if ( (mark.Point - point).Length > reach )
				continue;

			if ( holed && !OnGlass( mark.Point ) )
				continue;

			total += mark.Weight;
		}

		return total;
	}

	/// <summary>Some of the glass is gone (laminated glass that gave way): marks over the holes aren't drawn.</summary>
	bool IsHoled => _broken || (_initial is not null && _pieces.Count != _initial.Length);

	bool OnGlass( Vector2 p )
	{
		foreach ( var piece in _pieces )
		{
			var b = GlassFracture.Bounds( piece );
			if ( p.x < b.Min.x - 0.1f || p.x > b.Max.x + 0.1f || p.y < b.Min.y - 0.1f || p.y > b.Max.y + 0.1f )
				continue;

			if ( GlassFracture.Contains( piece, p, 0.05f ) )
				return true;
		}

		return false;
	}

	// ---------------------------------------------------------------------------------------------
	// Marks: the lines are made once, when the hit is applied, from the hit's own seed

	Mark AddMark( Hit hit, ref GlassRng rng )
	{
		var mark = new Mark
		{
			Point = hit.Point,
			Size = Math.Clamp( hit.Radius.x, 1f, 40f ),
			Weight = MathF.Max( hit.Radius.y, 0f ),
			Web = (hit.Flags & FlagWeb) != 0,
			Heavy = (hit.Flags & FlagHeavy) != 0,
		};

		var center = mark.Point;
		var size = mark.Size;

		// spokes out from the chip, each a jagged line that thins and fades towards its end (2026-12-10: more bends,
		// a branch now and then, rings as broken arcs; "Realistic cracks" in docs/glass.md)
		var spokes = mark.Web ? rng.Int( 8, 12 ) + (mark.Heavy ? 2 : 0) : mark.Heavy ? rng.Int( 7, 10 ) : rng.Int( 4, 7 );
		var segments = mark.Web ? 5 : 3;
		var core = Math.Clamp( size * (mark.Web ? 0.07f : 0.1f), 0.3f, 1f );
		var start = rng.Range( 0f, MathF.PI * 2f );
		var step = MathF.PI * 2f / spokes;
		var wide = CrackWidthNear;
		mark.CoreRadius = core;
		mark.Spin = start;

		var paths = new Vector2[spokes][];
		var radii = new float[spokes][];
		for ( var i = 0; i < spokes; i++ )
		{
			var angle = start + i * step + rng.Range( -0.3f, 0.3f ) * step;
			var reach = MathF.Max( size * (mark.Web ? rng.Range( 0.75f, 1.05f ) : rng.Range( 0.45f, 1f )), core + 0.5f );
			var gain = rng.Range( 0.8f, 1f );
			var path = new Vector2[segments + 1];
			var radius = new float[segments + 1];
			var angles = new float[segments + 1];
			for ( var k = 0; k <= segments; k++ )
			{
				var r = core + (reach - core) * k / segments;
				angle += k == 0 ? 0f : rng.Range( -0.09f, 0.09f );
				path[k] = center + new Vector2( MathF.Cos( angle ), MathF.Sin( angle ) ) * r;
				radius[k] = r;
				angles[k] = angle;
			}

			paths[i] = path;
			radii[i] = radius;

			float Along( float r ) => Math.Clamp( (r - core) / (reach - core), 0f, 1f );
			float Width( float r ) => wide + (CrackWidthFar - wide) * Along( r );
			float Strength( float r ) => gain * MathF.Pow( 1f - 0.85f * Along( r ), 0.9f );

			for ( var k = 0; k < segments; k++ )
				AddMarkLine( mark, path[k], path[k + 1], Width( radius[k] ), Width( radius[k + 1] ), Strength( radius[k] ), Strength( radius[k + 1] ) );

			// a short branch off the spoke now and then
			if ( segments >= 3 && rng.Float() < (mark.Web ? 0.4f : 0.2f) )
			{
				var k0 = rng.Int( 1, segments - 2 );
				var from = path[k0];
				var turn = angles[k0] + (rng.Float() < 0.5f ? -1f : 1f) * rng.Range( 0.35f, 0.7f );
				var length = size * rng.Range( 0.15f, 0.3f );
				var bend = turn + rng.Range( -0.2f, 0.2f );
				var middle = from + new Vector2( MathF.Cos( turn ), MathF.Sin( turn ) ) * (length * 0.5f);
				var end = middle + new Vector2( MathF.Cos( bend ), MathF.Sin( bend ) ) * (length * 0.5f);
				var s0 = Strength( radius[k0] ) * 0.8f;
				var w0 = Width( radius[k0] ) * 0.75f;
				AddMarkLine( mark, from, middle, w0, (w0 + CrackWidthFar) * 0.5f, s0, s0 * 0.5f );
				AddMarkLine( mark, middle, end, (w0 + CrackWidthFar) * 0.5f, CrackWidthFar, s0 * 0.5f, 0.05f );
			}
		}

		// rings between neighbouring spokes: one partial ring on a chip (two on a heavy one), three or four on a web.
		// Each piece is an arc round the centre, not a straight chord, and sometimes stops short of a spoke.
		var rings = mark.Web ? (mark.Heavy ? new[] { 0.22f, 0.45f, 0.7f, 0.92f } : new[] { 0.25f, 0.5f, 0.78f })
			: mark.Heavy ? new[] { 0.3f, 0.6f } : new[] { 0.35f };
		var chance = mark.Web ? 0.85f : 0.55f;
		var parts = mark.Web ? 3 : 2;
		foreach ( var ring in rings )
		{
			for ( var i = 0; i < spokes; i++ )
			{
				var j = (i + 1) % spokes;
				var r = size * ring * rng.Range( 0.92f, 1.08f );
				if ( rng.Float() > chance )
					continue;

				if ( !PointAt( paths[i], radii[i], r, out var a ) || !PointAt( paths[j], radii[j], r * rng.Range( 0.94f, 1.06f ), out var b ) )
					continue;

				var a0 = MathF.Atan2( a.y - center.y, a.x - center.x );
				var turn = MathF.Atan2( b.y - center.y, b.x - center.x ) - a0;
				if ( turn > MathF.PI ) turn -= MathF.PI * 2f;
				if ( turn < -MathF.PI ) turn += MathF.PI * 2f;
				var ra = (a - center).Length;
				var rb = (b - center).Length;

				var t0 = rng.Float() < 0.3f ? rng.Range( 0.1f, 0.35f ) : 0f;
				var t1 = rng.Float() < 0.3f ? rng.Range( 0.65f, 0.9f ) : 1f;
				var strength = (mark.Web ? 0.85f : 0.65f) * (1f - 0.4f * ring) * rng.Range( 0.6f, 1f );
				var width = CrackWidthFar + (wide * 0.6f - CrackWidthFar) * (1f - ring);

				Vector2 ArcPoint( float t, float wobble ) =>
					center + new Vector2( MathF.Cos( a0 + turn * t ), MathF.Sin( a0 + turn * t ) ) * ((ra + (rb - ra) * t) * (1f + wobble));

				var prev = ArcPoint( t0, 0f );
				for ( var p = 1; p <= parts; p++ )
				{
					var next = ArcPoint( t0 + (t1 - t0) * p / parts, p < parts ? rng.Range( -0.04f, 0.04f ) : 0f );
					var fadeIn = p == 1 && t0 > 0f ? 0.3f : 1f;
					var fadeOut = p == parts && t1 < 1f ? 0.3f : 1f;
					AddMarkLine( mark, prev, next, width, width, strength * fadeIn, strength * fadeOut );
					prev = next;
				}
			}
		}

		_marks.Add( mark );
		return mark;
	}

	/// <summary>The point at distance <paramref name="r"/> from the centre along a spoke, if the spoke reaches it.</summary>
	static bool PointAt( Vector2[] path, float[] radii, float r, out Vector2 point )
	{
		point = default;
		for ( var k = 0; k + 1 < path.Length; k++ )
		{
			if ( r < radii[k] || r > radii[k + 1] )
				continue;

			var t = (r - radii[k]) / MathF.Max( radii[k + 1] - radii[k], 0.001f );
			point = Vector2.Lerp( path[k], path[k + 1], t );
			return true;
		}

		return false;
	}

	/// <summary>Adds a line to the mark, cut to the pane's outline (a chip near the frame doesn't draw past it).</summary>
	void AddMarkLine( Mark mark, Vector2 a, Vector2 b, float widthA, float widthB, float strengthA, float strengthB )
	{
		var min = _outline.Min + new Vector2( 0.3f, 0.3f );
		var max = _outline.Max - new Vector2( 0.3f, 0.3f );
		var d = b - a;
		float t0 = 0f, t1 = 1f;

		// Liang-Barsky against the outline box
		bool Clip( float p, float q )
		{
			if ( MathF.Abs( p ) < 1e-6f )
				return q >= 0f;

			var t = q / p;
			if ( p < 0f )
			{
				if ( t > t1 ) return false;
				if ( t > t0 ) t0 = t;
			}
			else
			{
				if ( t < t0 ) return false;
				if ( t < t1 ) t1 = t;
			}

			return true;
		}

		if ( !Clip( -d.x, a.x - min.x ) || !Clip( d.x, max.x - a.x ) || !Clip( -d.y, a.y - min.y ) || !Clip( d.y, max.y - a.y ) )
			return;

		var from = a + d * t0;
		var to = a + d * t1;
		if ( (to - from).LengthSquared < 0.0025f )
			return;

		mark.Lines.Add( new CrackLine( from, to,
			widthA + (widthB - widthA) * t0, widthA + (widthB - widthA) * t1,
			strengthA + (strengthB - strengthA) * t0, strengthA + (strengthB - strengthA) * t1 ) );
	}

	// ---------------------------------------------------------------------------------------------
	// Effects (clients only): glass that holds still sounds and sprays like glass

	void PlayMarkEffects( Hit hit, Mark mark )
	{
		var world = WorldTransform.PointToWorld( new Vector3( 0f, hit.Point.x, hit.Point.y ) );
		var bullet = (hit.Flags & FlagBullet) != 0;

		if ( bullet )
		{
			// the engine already played the glass impact for the bullet (our collider's surface is glass): a sharp tick
			var tick = Sound.Play( CrackSound, world );
			if ( tick.IsValid() )
			{
				tick.Volume = mark.Web ? 0.8f : 0.45f;
				tick.Pitch = mark.Web ? Game.Random.Float( 1.0f, 1.2f ) : Game.Random.Float( 1.4f, 1.7f );
			}
		}
		else if ( mark.Web )
		{
			// laminated: a crackle and a dull knock, as when ordinary glass only cracks
			var crackle = Sound.Play( CrackSound, world );
			if ( crackle.IsValid() ) { crackle.Volume = 1f; crackle.Pitch = Game.Random.Float( 0.85f, 1.05f ); }
			var knock = Sound.Play( CrashSound, world );
			if ( knock.IsValid() ) { knock.Volume = mark.Heavy ? 0.6f : 0.35f; knock.Pitch = Game.Random.Float( 1.15f, 1.35f ); }
		}
		else
		{
			// bulletproof: a hard glass knock, deeper for a heavy hit, and a short crackle
			var knock = Sound.Play( CrashSound, world );
			if ( knock.IsValid() )
			{
				knock.Volume = mark.Heavy ? 1f : 0.7f;
				knock.Pitch = mark.Heavy ? Game.Random.Float( 0.75f, 0.85f ) : Game.Random.Float( 1.0f, 1.15f );
			}

			var crackle = Sound.Play( CrackSound, world );
			if ( crackle.IsValid() ) { crackle.Volume = 0.5f; crackle.Pitch = Game.Random.Float( 1.2f, 1.5f ); }
		}

		// a few crumbs spall off the face that was hit, back towards whoever hit it
		var spall = (hit.Flags & FlagReverse) != 0 ? WorldRotation.Forward : -WorldRotation.Forward;
		var crumbs = (mark.Web ? 3 : 2) + (mark.Heavy ? 2 : 0);
		for ( var i = 0; i < crumbs; i++ )
		{
			var spread = MathF.Min( 1.5f, mark.Size * 0.2f );
			var at = ClampToOutline( mark.Point + new Vector2( Game.Random.Float( -spread, spread ), Game.Random.Float( -spread, spread ) ) );
			var r = Game.Random.Float( 0.8f, 1.3f );
			var a0 = Game.Random.Float( 0f, MathF.PI * 2f );
			var crumb = new Vector2[3];
			for ( var k = 0; k < 3; k++ )
			{
				var a = a0 + k * (MathF.PI * 2f / 3f) + Game.Random.Float( -0.35f, 0.35f );
				crumb[k] = at + new Vector2( MathF.Cos( a ), MathF.Sin( a ) ) * r;
			}

			var velocity = spall * Game.Random.Float( 40f, 130f ) + Vector3.Random * 25f + Vector3.Up * Game.Random.Float( 0f, 30f );
			GlassShards.Spawn( this, crumb, velocity, 0.5f );
		}
	}
}
