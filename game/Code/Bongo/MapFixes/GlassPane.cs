using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Sandbox;

/// <summary>
/// One breakable sheet of glass (2026-12-03: "Source-quality" glass), built at map load from the
/// glass faces cut out of a building mesh (<see cref="BuildingGlass"/>), on every peer, not networked.
///
/// The pane's whole state is its list of hits (<see cref="WindowRegistry"/>, host-owned): each peer replays
/// the same hits with the same seed (<see cref="GlassRng"/>) and gets the same pieces, so only the hit
/// points travel. Breaking is local, like Source's func_breakable_surf (2026-12-03: "segmented"):
/// <list type="bullet">
/// <item>A bullet punches a small hole and cracks the piece it lands in into a spider web
/// (<see cref="GlassFracture"/>).</item>
/// <item>An area hit (melee, explosion, a sprinting player, a car or heavy prop going through) webs the glass
/// around the hit densely and knocks out every cell inside its region (a circle, an ellipse, or a box for a
/// car's silhouette), so the hole's edge is jagged and the rest of the pane stays in the frame. Cells at the
/// frame keep a thin jagged rim.</item>
/// <item>Pieces that lose every connection to the frame fall out. Only when little is left (or the pane has
/// been cut into too many pieces) does the rest come down, leaving a rim.</item>
/// </list>
///
/// Local frame: X is the pane's normal (thickness), Y its in-plane U axis, Z its V axis; the 2D geometry is
/// in (Y, Z). Falling pieces become client-side <see cref="GlassShard"/>s.
///
/// That is <see cref="GlassType.Normal"/> glass. Laminated and bulletproof glass (2026-12-09) take the same hits
/// but turn most of them into marks: chips and webs drawn on the glass, nothing cut (GlassPane.Types.cs).
/// </summary>
public sealed partial class GlassPane : Component, Component.IDamageable
{
	/// <summary>A bullet at or above this damage knocks out a small area instead of a pinhole.</summary>
	public const float HeavyBulletDamage = 90f;

	/// <summary>Melee hole radius: <c>MeleeBase + damage * MeleePerDamage</c>, clamped (crowbar, 12 damage: 8 units).</summary>
	public const float MeleeBase = 5f;
	public const float MeleePerDamage = 0.25f;
	public const float MeleeMin = 6f;
	public const float MeleeMax = 14f;

	/// <summary>Explosion hole radius at the blast's own plane distance: damage times this, clamped.</summary>
	public const float BlastPerDamage = 0.9f;
	public const float BlastMin = 18f;
	public const float BlastMax = 150f;

	/// <summary>The rest of the pane comes down once less than this fraction is still in the frame.</summary>
	public const float BreakFraction = 0.18f;

	/// <summary>
	/// After a car (or a heavy prop) has cut its hole, the rest comes down too when less than this is left in the
	/// frame (2026-12-10), as a bus stop pane does: a car through a window about its own size takes the window
	/// with it instead of leaving slivers round its roof. A car through a big storefront still leaves a car-shaped hole.
	/// </summary>
	public const float BodyBreakFraction = 0.4f;

	/// <summary>
	/// Host, right after a heavy body's hole is cut (<see cref="WindowRegistry.HostAddHit"/>): whether the rest of the
	/// pane comes down with it. Always at a window-frame prop, whose collision covers part of the opening and only
	/// opens once the pane is broken; else when less than <see cref="BodyBreakFraction"/> is left.
	/// </summary>
	public bool BodyBringsDown => HasFrames || AttachedFraction < BodyBreakFraction;

	/// <summary>Too many pieces to keep track of: the rest comes down.</summary>
	public const int MaxPieces = 320;

	/// <summary>Radial cracks show this much further out than the rings around a hole.</summary>
	const float RadialReach = 2.2f;

	/// <summary>Most falling pieces one hit turns into shards (big ones may split further; see <see cref="GlassShards"/>).</summary>
	const int ShardsPerShatter = 36;
	const int ShardsPerSmash = 24;
	const int ShardsPerCrack = 10;

	/// <summary>Everything still in the frame falls but a rim (overflow, or what's left is too little).</summary>
	public const int FlagShatter = 1;
	/// <summary>Push the falling glass towards -X (the hit came from the +X side).</summary>
	public const int FlagReverse = 2;
	/// <summary>A gun's bullet: the engine already played the impact sound and decal.</summary>
	public const int FlagBullet = 4;
	/// <summary>An area hit: knock out the cells inside the region (radius in the hit).</summary>
	public const int FlagArea = 8;
	/// <summary>The area is a box (a car's silhouette), not an ellipse.</summary>
	public const int FlagBox = 16;
	/// <summary>
	/// A light area hit (light melee, a light or slow prop): on whole glass it only cracks a web into it; on glass
	/// that's already cracked there it knocks the area out (2026-12-03: "crack before break").
	/// </summary>
	public const int FlagLight = 32;

	/// <summary>Melee below this damage cracks whole glass first (the crowbar does 12: crack, then break).</summary>
	public const float LightMeleeDamage = 25f;

	/// <summary>Crush or impact damage below this cracks whole glass first.</summary>
	public const float LightBluntDamage = 30f;

	/// <summary>
	/// Bullet holes this close together count as one cluster; <see cref="ClusterHits"/> of them knock out the
	/// glass between them (concentrated shots should blow out a section, as in Source).
	/// </summary>
	const float ClusterRadius = 12f;
	const int ClusterHits = 3;
	const float ClusterMargin = 3f;

	static string ShatterSound => "sounds/impacts/bullets/impact-bullet-glass.sound";
	static string CrashSound => "sounds/impacts/melee/impact-melee-glass.sound";
	static string CrackSound => "sounds/footsteps/footstep-glass.sound";

	public string Key { get; private set; }
	public bool IsBroken => _broken;
	public int HitCount => _appliedCount;
	public float AttachedFraction => _initialArea > 0f ? AttachedArea() / _initialArea : 0f;
	public int PieceCount => _pieces.Count;
	public string AppliedState => _applied;
	public bool HasPendingRim => _rimDrops.Count > 0;

	/// <summary>Pane centre plane bounds in local (u, v).</summary>
	public GlassFracture.BBox2 Outline => _outline;

	Vector2[][] _initial;
	(Vector2 A, Vector2 B)[] _border;
	GlassFracture.BBox2 _outline;
	float _initialArea;
	float _halfThickness;
	Material _material;
	uint _seed;
	float _textureWorldSize = 128f;
	Vector2 _uvOffset;

	/// <summary>The source face's own texture mapping (a box's extra glass, fitted textures); unset: tiled.</summary>
	GlassUv _uv;

	readonly List<Vector2[]> _pieces = new();
	readonly List<Vector2[]> _rim = new();
	readonly List<(Vector2 A, Vector2 B)> _seams = new();
	readonly List<(Vector2 P, float Reach)> _hits = new();
	readonly List<(Vector2[] Piece, float At)> _rimDrops = new();
	readonly List<Vector2[]> _falling = new();

	/// <summary>Bullet holes not yet part of a knocked-out cluster.</summary>
	readonly List<Vector2> _bulletHoles = new();

	/// <summary>Per piece, a bit per edge that another piece in the frame shares: not drawn (see <see cref="Support"/>).</summary>
	readonly Dictionary<Vector2[], long> _innerEdges = new( ReferenceEqualityComparer.Instance );

	string _applied = "";
	int _appliedCount;
	bool _broken;
	bool _predicted;
	RealTimeSince _sincePredicted;

	ModelRenderer _renderer;
	ModelCollider _collider;
	List<Collider> _frames;
	GameObject _source;

	/// <summary>The building mesh this glass came from is still there (false once the map is unloaded).</summary>
	public bool SourceIsValid => _source.IsValid();

	/// <summary>Some glass is still in the frame (not counting a shattered pane's rim).</summary>
	public bool HasGlass => _pieces.Count > 0;

	/// <summary>
	/// The window-frame prop's colliders: off while the pane is broken, so the opening can be climbed and
	/// shot through (the frame's collision covers part of the opening; the earlier BreakableWindow did the same).
	/// </summary>
	public void SetFrames( List<Collider> frames )
	{
		_frames = frames;
		UpdateFrames();
	}

	/// <summary>A window-frame prop's collision stands around this glass (and covers part of its opening).</summary>
	public bool HasFrames => _frames is { Count: > 0 };

	internal IReadOnlyList<Collider> Frames => _frames;

	/// <summary>This pane holds its frame open: broken, or a car let through ahead of the host's answer.</summary>
	internal bool OpensFrames => _broken || (_predicted && _predictOpensFrames);

	bool _predictOpensFrames;

	void UpdateFrames()
	{
		if ( _frames is null )
			return;

		// a slab split by a bar is several panes sharing one frame prop: it stays open while any of them is
		// broken, or a car going through two sections met the frame again when the other one rebuilt (2026-12-10)
		var windows = BreakableWindows.Current;
		foreach ( var frame in _frames )
		{
			if ( !frame.IsValid() )
				continue;

			var open = OpensFrames || (windows is not null && windows.FrameOpen( frame ));
			if ( frame.Enabled == open )
				frame.Enabled = !open;
		}
	}

	/// <summary>
	/// Set up once, right after the object is created. Pieces are convex CCW polygons in (u, v). <paramref name="uv"/>
	/// is the source face's own texture mapping when it has to be kept (unset: tiled at Source's 0.25 units a texel).
	/// </summary>
	public void Setup( string key, List<Vector2[]> pieces, float halfThickness, Material material, Vector3 worldOrigin, GameObject source,
		GlassType type = GlassType.Normal, GlassUv uv = default )
	{
		Key = key;
		Type = type;
		_uv = uv;
		_source = source;
		_seed = GlassRng.Hash( key );
		_halfThickness = MathF.Max( halfThickness, 0.25f );
		_material = material;
		_initial = pieces.ToArray();
		_initialArea = 0f;
		foreach ( var piece in _initial )
			_initialArea += GlassFracture.Area( piece );

		_outline = GlassFracture.Bounds( _initial[0] );
		foreach ( var piece in _initial )
		{
			var b = GlassFracture.Bounds( piece );
			_outline = new GlassFracture.BBox2(
				new Vector2( MathF.Min( _outline.Min.x, b.Min.x ), MathF.Min( _outline.Min.y, b.Min.y ) ),
				new Vector2( MathF.Max( _outline.Max.x, b.Max.x ), MathF.Max( _outline.Max.y, b.Max.y ) ) );
		}

		_border = FindBorder( _initial );

		// texture: Source's usual 0.25 units per texel, anchored to the world so neighbouring panes line up
		var texture = material?.FirstTexture;
		if ( texture is not null && texture.Width > 0 )
			_textureWorldSize = MathF.Max( texture.Width * 0.25f, 16f );

		_uvOffset = new Vector2( Vector3.Dot( worldOrigin, WorldRotation.Left ), Vector3.Dot( worldOrigin, WorldRotation.Up ) );

		_renderer = GameObject.Components.Create<ModelRenderer>();
		_renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		_collider = GameObject.Components.Create<ModelCollider>();
		_collider.Static = true;
		_collider.Surface = Surface.FindByName( "glass" );

		ResetToIntact();
	}

	/// <summary>Edges of the original faces that no other face shares: what the frame holds.</summary>
	static (Vector2, Vector2)[] FindBorder( Vector2[][] faces )
	{
		var border = new List<(Vector2, Vector2)>();
		for ( var f = 0; f < faces.Length; f++ )
		{
			var face = faces[f];
			for ( var i = 0; i < face.Length; i++ )
			{
				var a = face[i];
				var b = face[(i + 1) % face.Length];

				// shared when other faces cover all of it, one or several (a section's rectangles meet in T-junctions)
				var covered = 0f;
				for ( var g = 0; g < faces.Length; g++ )
				{
					if ( g == f )
						continue;

					var other = faces[g];
					for ( var j = 0; j < other.Length; j++ )
					{
						if ( GlassFracture.Along( a, b, other[j], other[(j + 1) % other.Length], 0.1f, out var from, out var to ) )
							covered += (to - from).Length;
					}
				}

				if ( covered < (b - a).Length - 0.3f )
					border.Add( (a, b) );
			}
		}

		return border.ToArray();
	}

	void ResetToIntact()
	{
		_pieces.Clear();
		_rim.Clear();
		_hits.Clear();
		_rimDrops.Clear();
		_bulletHoles.Clear();
		_impacts.Clear();
		_pieces.AddRange( _initial );
		_marks.Clear();
		_broken = false;
		_predicted = false;
		_applied = "";
		_appliedCount = 0;
		_falling.Clear();
		Support( _falling );
		_falling.Clear();
		Rebuild();
	}

	// ---------------------------------------------------------------------------------------------
	// State replay

	/// <summary>One hit: where, what kind (<c>Flag*</c>), and for area hits the region's half size.</summary>
	public readonly record struct Hit( Vector2 Point, int Flags, Vector2 Radius );

	static string Q( float value ) => ((int)MathF.Round( value * 4f )).ToString( CultureInfo.InvariantCulture );

	/// <summary>
	/// "x,y,flags" or, for area hits, "x,y,flags,rx,ry", in quarter units. A mark (<see cref="FlagMark"/>) carries its
	/// size and weight in the last two.
	/// </summary>
	public static string Encode( Vector2 point, int flags, Vector2 radius = default ) =>
		(flags & (FlagArea | FlagMark)) != 0
			? Q( point.x ) + "," + Q( point.y ) + "," + flags.ToString( CultureInfo.InvariantCulture ) + "," + Q( radius.x ) + "," + Q( radius.y )
			: Q( point.x ) + "," + Q( point.y ) + "," + flags.ToString( CultureInfo.InvariantCulture );

	static List<Hit> Parse( string state )
	{
		var hits = new List<Hit>();
		if ( string.IsNullOrEmpty( state ) )
			return hits;

		foreach ( var entry in state.Split( ';', StringSplitOptions.RemoveEmptyEntries ) )
		{
			var parts = entry.Split( ',' );
			if ( parts.Length != 3 && parts.Length != 5 )
				continue;

			if ( !int.TryParse( parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var x )
				|| !int.TryParse( parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var y )
				|| !int.TryParse( parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var flags ) )
				continue;

			var radius = Vector2.Zero;
			if ( parts.Length == 5
				&& int.TryParse( parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var rx )
				&& int.TryParse( parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ry ) )
				radius = new Vector2( rx * 0.25f, ry * 0.25f );

			hits.Add( new Hit( new Vector2( x * 0.25f, y * 0.25f ), flags, radius ) );
		}

		return hits;
	}

	/// <summary>
	/// Bring the pane to <paramref name="state"/> (the registry's hit list). New hits on top of what's already
	/// applied are played with effects when <paramref name="effects"/> is on; anything else is rebuilt quietly.
	/// </summary>
	public void SyncTo( string state, bool effects )
	{
		state ??= "";
		if ( state == _applied )
		{
			if ( _predicted && _sincePredicted > 2f )
			{
				// the host didn't take our predicted break: close the pane again
				_predicted = false;
				Rebuild();
			}

			return;
		}

		var hits = Parse( state );
		var start = _appliedCount;
		var incremental = _applied.Length == 0 || (state.StartsWith( _applied, StringComparison.Ordinal ) && state.Length > _applied.Length && state[_applied.Length] == ';');

		if ( !incremental || hits.Count < _appliedCount )
		{
			ResetToIntact();
			start = 0;
		}

		for ( var i = start; i < hits.Count; i++ )
			ApplyHit( i, hits[i], effects && !Application.IsDedicatedServer );

		_applied = state;
		_appliedCount = hits.Count;
		_predicted = false;
		Rebuild();
	}

	void ApplyHit( int index, Hit hit, bool effects )
	{
		if ( _broken )
			return;

		var rng = new GlassRng( GlassRng.Mix( _seed, (uint)index + 1u ) );
		_falling.Clear();

		// laminated and bulletproof glass: a chip or a web drawn on the glass, nothing cut, nothing falls
		if ( (hit.Flags & FlagMark) != 0 )
		{
			var mark = AddMark( hit, ref rng );
			if ( effects )
				PlayMarkEffects( hit, mark );

			return;
		}

		var shatter = (hit.Flags & FlagShatter) != 0;
		var area = !shatter && (hit.Flags & FlagArea) != 0 && hit.Radius.x > 0.1f && hit.Radius.y > 0.1f;
		var crackOnly = false;
		var areaSize = area ? MathF.Max( hit.Radius.x, hit.Radius.y ) : 0f;

		if ( shatter )
		{
			Shatter( hit.Point, ref rng );
		}
		else if ( area && (hit.Flags & FlagLight) != 0 && !IsCracked( hit.Point, hit.Radius ) )
		{
			// whole glass: a light hit only cracks it; the next one here breaks it out
			CrackOnly( hit.Point, hit.Radius, ref rng );
			crackOnly = true;
			area = false;
		}
		else if ( area )
		{
			Smash( hit.Point, hit.Radius, (hit.Flags & FlagBox) != 0, ref rng );
		}
		else
		{
			Crack( hit.Point, ref rng );
			if ( BreakCluster( hit.Point, ref rng, out var clusterSize ) )
			{
				area = true;
				areaSize = clusterSize;
			}
		}

		if ( effects )
			PlayEffects( hit, shatter, area, crackOnly, areaSize );

		_falling.Clear();
	}

	/// <summary>Whether the glass around <paramref name="point"/> is already cracked or holed (a web reaches it).</summary>
	bool IsCracked( Vector2 point, Vector2 radius )
	{
		var r = MathF.Max( radius.x, radius.y );
		foreach ( var (p, reach) in _hits )
		{
			if ( (p - point).Length < reach * 0.6f + r * 0.5f )
				return true;
		}

		return false;
	}

	/// <summary>
	/// A light hit on whole glass: a web of cracks around the point, but nothing falls (every cell stays joined
	/// to its neighbours). The cracks count as damage: a later light hit here knocks the area out.
	/// </summary>
	void CrackOnly( Vector2 point, Vector2 radius, ref GlassRng rng )
	{
		var r = Math.Clamp( MathF.Max( radius.x, radius.y ), 4f, 40f );
		var spokes = Math.Clamp( 6 + (int)(r / 6f), 6, 11 );
		var webRadius = r * 1.5f;
		var web = GlassFracture.MakeWeb( point, ref rng, spokes, MathF.Max( r * 0.15f, 1f ), webRadius, Size * 3f + r * 4f + 50f, 1.4f, 1.8f, 8 );

		var kept = new List<Vector2[]>( _pieces.Count + 32 );
		foreach ( var piece in _pieces )
		{
			var bounds = GlassFracture.Bounds( piece );
			var nearest = new Vector2( Math.Clamp( point.x, bounds.Min.x, bounds.Max.x ), Math.Clamp( point.y, bounds.Min.y, bounds.Max.y ) );
			if ( (nearest - point).Length > webRadius + 1f )
			{
				kept.Add( piece );
				continue;
			}

			// the hole cells stay too: cracked, not punched through
			GlassFracture.Cut( piece, web, kept, kept );
		}

		_pieces.Clear();
		_pieces.AddRange( kept );
		_hits.Add( (point, webRadius * 1.15f) );
		_impacts.Add( (point, Math.Clamp( r * 0.12f, 0.8f, 2.5f ), false) );

		Support( _falling );
	}

	/// <summary>
	/// After a bullet hole at <paramref name="point"/>: if it makes <see cref="ClusterHits"/> holes within
	/// <see cref="ClusterRadius"/> of it, knock out the glass they enclose (plus a margin) and start a new cluster.
	/// </summary>
	bool BreakCluster( Vector2 point, ref GlassRng rng, out float size )
	{
		size = 0f;
		_bulletHoles.Add( point );

		var min = point;
		var max = point;
		var count = 0;
		foreach ( var p in _bulletHoles )
		{
			if ( (p - point).Length > ClusterRadius )
				continue;

			count++;
			min = new Vector2( MathF.Min( min.x, p.x ), MathF.Min( min.y, p.y ) );
			max = new Vector2( MathF.Max( max.x, p.x ), MathF.Max( max.y, p.y ) );
		}

		if ( count < ClusterHits )
			return false;

		_bulletHoles.RemoveAll( p => (p - point).Length <= ClusterRadius );

		var center = (min + max) * 0.5f;
		// an ellipse round the holes' box (1.3x, so holes in its corners are inside too), plus a margin
		var half = (max - min) * 0.5f * 1.3f + new Vector2( ClusterMargin, ClusterMargin );
		half = new Vector2( MathF.Max( half.x, 5f ), MathF.Max( half.y, 5f ) );
		Smash( center, half, false, ref rng );
		size = MathF.Max( half.x, half.y );
		return true;
	}

	void Crack( Vector2 point, ref GlassRng rng )
	{
		var index = -1;
		for ( var i = 0; i < _pieces.Count; i++ )
		{
			if ( GlassFracture.Contains( _pieces[i], point, 0.1f ) )
			{
				index = i;
				break;
			}
		}

		if ( index < 0 )
			return;

		var piece = _pieces[index];
		_pieces.RemoveAt( index );

		var bounds = GlassFracture.Bounds( piece );
		var size = MathF.Max( bounds.Size.x, bounds.Size.y );
		var spokes = size < 24f ? rng.Int( 4, 6 ) : rng.Int( 6, 9 );
		var hole = MathF.Min( rng.Range( 1.1f, 2.0f ), size * 0.2f );
		var webRadius = MathF.Min( rng.Range( 9f, 20f ), size * 0.6f );
		var web = GlassFracture.MakeWeb( point, ref rng, spokes, hole, webRadius, size * 3f + 20f );

		var holeCells = new List<Vector2[]>();
		var cells = new List<Vector2[]>();
		GlassFracture.Cut( piece, web, holeCells, cells );

		_falling.AddRange( holeCells );
		_pieces.AddRange( cells );
		_hits.Add( (point, webRadius * rng.Range( 1.3f, 2.1f )) );
		_impacts.Add( (point, hole, true) );

		Support( _falling );
	}

	/// <summary>
	/// An area hit: a dense web around <paramref name="point"/> over every piece it reaches, then every cell
	/// whose centre is inside the region (with a hashed wobble, so the edge is ragged) falls. Cells at the
	/// frame leave a thin rim, except inside a box. Pieces the web doesn't reach aren't touched.
	/// </summary>
	void Smash( Vector2 point, Vector2 radius, bool box, ref GlassRng rng )
	{
		var r = MathF.Max( radius.x, radius.y );
		var spokes = Math.Clamp( 7 + (int)(r / 5f), 7, 16 );
		var webRadius = r * 1.7f;
		var web = GlassFracture.MakeWeb( point, ref rng, spokes, MathF.Max( r * 0.12f, 1.5f ), webRadius, Size * 3f + r * 4f + 50f, 1.3f, 1.6f, 12 );

		var kept = new List<Vector2[]>( _pieces.Count + 32 );
		var cells = new List<Vector2[]>();
		var holes = new List<Vector2[]>();

		// A box is something coming through (a car, a heavy prop): all of it must clear, or a car stops on the
		// glass left in its way (2026-12-09). So cells are cut on the box's edges and only the edge
		// outside it is ragged, and no rim is left on the sill under it, where a car's wheels would hit it.
		// Nor anywhere else inside the box (2026-12-10): a car as wide as the window, or off-centre so its side
		// reaches the frame, caught on the side or top rim (up to 9.5 units deep on a big pane, and solid) and
		// stopped dead. The car takes the glass in its path with it, frame edge included; only glass the box
		// knocks out beyond its own edge keeps a rim.
		var keepSill = !box;

		foreach ( var piece in _pieces )
		{
			var bounds = GlassFracture.Bounds( piece );
			var nearest = new Vector2( Math.Clamp( point.x, bounds.Min.x, bounds.Max.x ), Math.Clamp( point.y, bounds.Min.y, bounds.Max.y ) );
			if ( (nearest - point).Length > webRadius + 1f )
			{
				kept.Add( piece );
				continue;
			}

			// wholly inside the region: no need to cut it first
			var inside = true;
			foreach ( var corner in piece )
			{
				if ( RegionDistance( corner, point, radius, box ) > 0.8f )
				{
					inside = false;
					break;
				}
			}

			if ( inside )
			{
				if ( box )
					_falling.Add( piece );
				else
					RemoveKeepingRim( piece, kept );
				continue;
			}

			// a box's centre cells go through the box split like the rest (the web's hole can poke out of a thin box)
			GlassFracture.Cut( piece, web, box ? cells : holes, cells );
		}

		foreach ( var hole in holes )
			RemoveKeepingRim( hole, kept, keepSill );

		var outside = new List<Vector2[]>();
		foreach ( var cell in cells )
		{
			if ( box )
			{
				outside.Clear();
				var within = SplitByBox( cell, point, radius, outside );
				if ( within is not null )
					_falling.Add( within );

				foreach ( var part in outside )
				{
					// ragged outwards only
					var c = GlassFracture.Centroid( part );
					if ( RegionDistance( c, point, radius, true ) < 1f + Hash01( c ) * 0.3f )
						RemoveKeepingRim( part, kept, keepSill );
					else
						kept.Add( part );
				}

				continue;
			}

			var centroid = GlassFracture.Centroid( cell );
			var wobble = 1f + (Hash01( centroid ) - 0.5f) * 0.5f;
			if ( RegionDistance( centroid, point, radius, box ) < wobble )
				RemoveKeepingRim( cell, kept );
			else
				kept.Add( cell );
		}

		_pieces.Clear();
		_pieces.AddRange( kept );
		_hits.Add( (point, r * 1.9f) );

		Support( _falling );
	}

	/// <summary>
	/// Cuts <paramref name="cell"/> on the edges of the box around <paramref name="center"/>: returns the part
	/// inside it (or null) and adds the parts outside to <paramref name="outside"/>.
	/// </summary>
	static Vector2[] SplitByBox( Vector2[] cell, Vector2 center, Vector2 half, List<Vector2[]> outside )
	{
		var rest = cell;
		var front = new List<Vector2[]>( 1 );
		var back = new List<Vector2[]>( 1 );
		for ( var side = 0; side < 4 && rest is not null; side++ )
		{
			var normal = side switch { 0 => new Vector2( 1f, 0f ), 1 => new Vector2( -1f, 0f ), 2 => new Vector2( 0f, 1f ), _ => new Vector2( 0f, -1f ) };
			var edge = center - new Vector2( normal.x * half.x, normal.y * half.y );
			front.Clear();
			back.Clear();
			GlassFracture.Split( rest, edge, normal, front, back );
			outside.AddRange( back );
			rest = front.Count > 0 ? front[0] : null;
		}

		return rest;
	}

	/// <summary>0 at the centre, 1 on the region's edge.</summary>
	static float RegionDistance( Vector2 p, Vector2 center, Vector2 radius, bool box )
	{
		var dx = (p.x - center.x) / MathF.Max( radius.x, 0.1f );
		var dy = (p.y - center.y) / MathF.Max( radius.y, 0.1f );
		return box ? MathF.Max( MathF.Abs( dx ), MathF.Abs( dy ) ) : MathF.Sqrt( dx * dx + dy * dy );
	}

	/// <summary>
	/// Knocks a piece out, but if it sits on the frame a thin jagged strip of it stays (in <paramref name="kept"/>);
	/// without <paramref name="keepSill"/>, not on the bottom edge (something drove through it).
	/// </summary>
	void RemoveKeepingRim( Vector2[] piece, List<Vector2[]> kept, bool keepSill = true )
	{
		var rest = piece;
		var inner = new List<Vector2[]>( 2 );
		var rim = new List<Vector2[]>( 2 );
		var scale = Math.Clamp( Size / 120f, 1f, 2.5f );

		foreach ( var (a, b) in _border )
		{
			if ( rest is null || !TouchesEdge( rest, a, b ) )
				continue;

			var dir = (b - a).Normal;
			var inward = new Vector2( -dir.y, dir.x );
			if ( !keepSill && inward.y > 0.7f )
				continue;

			var depth = (0.8f + 3f * Hash01( GlassFracture.Centroid( rest ) )) * scale;

			inner.Clear();
			rim.Clear();
			GlassFracture.Split( rest, a + inward * depth, inward, inner, rim );
			kept.AddRange( rim );
			rest = inner.Count > 0 ? inner[0] : null;
		}

		if ( rest is not null )
			_falling.Add( rest );
	}

	void Shatter( Vector2 point, ref GlassRng rng )
	{
		var size = MathF.Max( _outline.Size.x, _outline.Size.y );
		var spokes = Math.Clamp( 8 + (int)(size / 48f), 8, 16 );
		var web = GlassFracture.MakeWeb( point, ref rng, spokes, rng.Range( 1.5f, 3f ), size * rng.Range( 0.6f, 0.9f ), size * 3f + 50f, 1.45f, 1.9f );

		var cells = new List<Vector2[]>();
		var holes = new List<Vector2[]>();
		foreach ( var piece in _pieces )
			GlassFracture.Cut( piece, web, holes, cells );

		_pieces.Clear();
		_seams.Clear();
		_falling.AddRange( holes );

		var inner = new List<Vector2[]>( 2 );
		var rim = new List<Vector2[]>( 2 );
		foreach ( var cell in cells )
		{
			var rest = cell;
			foreach ( var (a, b) in _border )
			{
				if ( rest is null || !TouchesEdge( rest, a, b ) )
					continue;

				var dir = (b - a).Normal;
				var inward = new Vector2( -dir.y, dir.x );
				var centroid = GlassFracture.Centroid( rest );
				var depth = (1.2f + 4.2f * Hash01( centroid )) * Math.Clamp( size / 90f, 1f, 3f );

				inner.Clear();
				rim.Clear();
				GlassFracture.Split( rest, a + inward * depth, inward, inner, rim );
				_rim.AddRange( rim );
				rest = inner.Count > 0 ? inner[0] : null;
			}

			if ( rest is not null )
				_falling.Add( rest );
		}

		_broken = true;
	}

	/// <summary>A deterministic 0..1 from a position, so the rim doesn't depend on the order cells come in.</summary>
	static float Hash01( Vector2 p )
	{
		var h = GlassRng.Mix( (uint)(int)MathF.Round( p.x * 8f ), (uint)(int)MathF.Round( p.y * 8f ) );
		return (h >> 8) * (1f / 16777216f);
	}

	static bool TouchesEdge( Vector2[] piece, Vector2 a, Vector2 b )
	{
		for ( var i = 0; i < piece.Length; i++ )
		{
			if ( GlassFracture.Along( piece[i], piece[(i + 1) % piece.Length], a, b, 0.06f, out _, out _ ) )
				return true;
		}

		return false;
	}

	/// <summary>
	/// Keeps only the pieces still connected to the frame (through shared edges); the rest go to
	/// <paramref name="falling"/>. Records the shared edges as seams for the crack lines.
	/// </summary>
	void Support( List<Vector2[]> falling )
	{
		_seams.Clear();
		_innerEdges.Clear();
		var count = _pieces.Count;
		if ( count == 0 )
			return;

		// stretches of edge two pieces share: (piece, edge, other piece, its edge, length shared)
		var shared = new List<(int I, int E, int J, int F, float Length)>( count * 2 );

		var bounds = new GlassFracture.BBox2[count];
		var anchored = new bool[count];
		var neighbours = new List<int>[count];

		for ( var i = 0; i < count; i++ )
		{
			bounds[i] = GlassFracture.Bounds( _pieces[i] );
			neighbours[i] = new List<int>( 6 );

			foreach ( var (a, b) in _border )
			{
				if ( TouchesEdge( _pieces[i], a, b ) )
				{
					anchored[i] = true;
					break;
				}
			}
		}

		for ( var i = 0; i < count; i++ )
		{
			var p = _pieces[i];
			for ( var j = i + 1; j < count; j++ )
			{
				if ( !bounds[i].Overlaps( bounds[j], 0.1f ) )
					continue;

				var q = _pieces[j];
				var joined = false;
				for ( var e = 0; e < p.Length && !joined; e++ )
				{
					var a = p[e];
					var b = p[(e + 1) % p.Length];
					for ( var f = 0; f < q.Length; f++ )
					{
						var c = q[f];
						var d = q[(f + 1) % q.Length];
						if ( GlassFracture.Along( a, b, c, d, 0.06f, out var from, out var to ) )
						{
							_seams.Add( (from, to) );
							joined = true;

							// a seam inside the glass: a side face covered all along by neighbours isn't drawn
							if ( e < 64 && f < 64 )
								shared.Add( (i, e, j, f, (to - from).Length) );
							break;
						}
					}
				}

				if ( joined )
				{
					neighbours[i].Add( j );
					neighbours[j].Add( i );
				}
			}
		}

		var held = new bool[count];
		var queue = new Queue<int>();
		for ( var i = 0; i < count; i++ )
		{
			if ( anchored[i] )
			{
				held[i] = true;
				queue.Enqueue( i );
			}
		}

		while ( queue.Count > 0 )
		{
			var i = queue.Dequeue();
			foreach ( var j in neighbours[i] )
			{
				if ( held[j] )
					continue;

				held[j] = true;
				queue.Enqueue( j );
			}
		}

		// an edge can meet several smaller pieces on the other side (a long spoke beside a later web): add up
		// what the pieces staying in the frame cover, and skip the side face only where they cover all of it
		var covered = new Dictionary<(int, int), float>();
		foreach ( var (i, e, j, f, length ) in shared )
		{
			if ( !held[i] || !held[j] )
				continue;

			covered[(i, e)] = (covered.TryGetValue( (i, e), out var ci ) ? ci : 0f) + length;
			covered[(j, f)] = (covered.TryGetValue( (j, f), out var cj ) ? cj : 0f) + length;
		}

		foreach ( var ((i, e), length) in covered )
		{
			var piece = _pieces[i];
			if ( length < (piece[(e + 1) % piece.Length] - piece[e]).Length - 0.1f )
				continue;

			_innerEdges[piece] = (_innerEdges.TryGetValue( piece, out var mask ) ? mask : 0L) | (1L << e);
		}

		for ( var i = count - 1; i >= 0; i-- )
		{
			if ( held[i] )
				continue;

			falling.Add( _pieces[i] );
			_pieces.RemoveAt( i );
		}
	}

	float AttachedArea()
	{
		var area = 0f;
		foreach ( var piece in _pieces )
			area += GlassFracture.Area( piece );

		return area;
	}

	// ---------------------------------------------------------------------------------------------
	// Damage

	void Component.IDamageable.OnDamage( in DamageInfo damage ) => TakeHit( damage );

	/// <summary>Weapons call this per pellet on the host: handle it here so a shotgun makes one hole per pellet.</summary>
	bool Component.IDamageable.OnTraceAttack( in DamageInfo damage )
	{
		TakeHit( damage );
		return true;
	}

	void TakeHit( DamageInfo damage )
	{
		if ( damage is null || _broken )
			return;

		var local = WorldTransform.PointToLocal( damage.Position );
		var point = ClampToOutline( new Vector2( local.y, local.z ) );

		var tags = damage.Tags;
		var explosion = tags is not null && tags.Contains( "explosion" );
		var melee = (tags is not null && tags.Contains( "melee" ))
			|| (damage.Weapon.IsValid() && damage.Weapon.Components.Get<MeleeWeapon>( FindMode.EverythingInSelfAndAncestors ) is not null);
		var blunt = tags is not null && (tags.Contains( "crush" ) || tags.Contains( "impact" ));

		// push the glass away from where the hit came from
		var from = damage.Origin;
		if ( from.IsNearZeroLength && damage.Attacker.IsValid() )
			from = damage.Attacker.WorldPosition;

		var fromLocal = WorldTransform.PointToLocal( from );
		var flags = fromLocal.x > 0f ? FlagReverse : 0;
		var radius = Vector2.Zero;
		var kind = explosion ? GlassHitKind.Explosion : melee ? GlassHitKind.Melee : blunt ? GlassHitKind.Blunt : GlassHitKind.Bullet;

		if ( explosion && !damage.Origin.IsNearZeroLength )
		{
			// RadiusDamage's hit position isn't on the glass: centre on the blast, sized by its damage
			// here and by how far it is from the plane
			var blast = Math.Clamp( damage.Damage * BlastPerDamage, BlastMin, BlastMax );
			var across = MathF.Sqrt( MathF.Max( blast * blast - fromLocal.x * fromLocal.x, blast * blast * 0.12f ) );
			point = ClampToOutline( new Vector2( fromLocal.y, fromLocal.z ) );
			radius = new Vector2( across, across );
		}
		else if ( explosion )
		{
			var blast = Math.Clamp( damage.Damage * BlastPerDamage, BlastMin, BlastMax );
			radius = new Vector2( blast, blast );
		}
		else if ( melee )
		{
			// the hit panel and its neighbours, a slightly different shape each swing
			var r = Math.Clamp( MeleeBase + damage.Damage * MeleePerDamage, MeleeMin, MeleeMax );
			radius = new Vector2( r * Game.Random.Float( 0.85f, 1.15f ), r * Game.Random.Float( 0.85f, 1.15f ) );
			if ( damage.Damage < LightMeleeDamage )
				flags |= FlagLight;
		}
		else if ( blunt )
		{
			var r = Math.Clamp( 4f + damage.Damage * 0.2f, 6f, 30f );
			radius = new Vector2( r, r );
			if ( damage.Damage < LightBluntDamage )
				flags |= FlagLight;
		}
		else if ( damage.Damage >= HeavyBulletDamage )
		{
			radius = new Vector2( 4f, 4f );
		}

		if ( radius.x > 0f )
			flags |= FlagArea;
		else if ( tags is not null && tags.Contains( "bullet" ) )
			flags |= FlagBullet;

		// ordinary glass ignores the kind and strength; laminated and bulletproof glass decide by them (Resolve)
		BreakableWindows.Current?.RequestHit( this, point, flags, radius, kind, damage.Damage );
	}

	public Vector2 ClampToOutline( Vector2 point ) => new(
		Math.Clamp( point.x, _outline.Min.x + 0.5f, _outline.Max.x - 0.5f ),
		Math.Clamp( point.y, _outline.Min.y + 0.5f, _outline.Max.y - 0.5f ) );

	/// <summary>
	/// We asked the host to break a hole for something of ours that is about to go through: let it through
	/// now so it doesn't stop dead against the glass while the answer travels (the hole arrives with the
	/// host's state, which turns the collider back on).
	/// </summary>
	/// <param name="openFrames">Something that brings the whole pane down (<see cref="BodyBringsDown"/>): open the
	/// window-frame prop's collision too, which covers part of the opening, until the host answers.</param>
	public void PredictBreak( bool openFrames = false )
	{
		if ( _broken || _predicted )
			return;

		_predicted = true;
		_predictOpensFrames = openFrames;
		_sincePredicted = 0;
		if ( _collider.IsValid() )
			_collider.Enabled = false;

		if ( openFrames )
			UpdateFrames();
	}

	public bool IsPredicted => _predicted;

	// ---------------------------------------------------------------------------------------------
	// Queries

	/// <summary>
	/// Whether a body at <paramref name="center"/> (radius <paramref name="radius"/>) moving at
	/// <paramref name="velocity"/> reaches the glass within <paramref name="lookahead"/> seconds.
	/// </summary>
	public bool WillHit( Vector3 center, float radius, Vector3 velocity, float lookahead, out Vector2 at, out float speedIn, out bool reverse )
	{
		at = default;
		speedIn = 0f;
		reverse = false;

		var local = WorldTransform.PointToLocal( center );
		var localVelocity = WorldTransform.Rotation.Inverse * velocity;
		var u = local.y;
		var v = local.z;
		var margin = radius * 0.5f;

		if ( u < _outline.Min.x - margin || u > _outline.Max.x + margin || v < _outline.Min.y - margin || v > _outline.Max.y + margin )
			return false;

		// moving towards the plane?
		if ( local.x * localVelocity.x >= 0f )
			return false;

		var gap = MathF.Abs( local.x ) - radius - _halfThickness;
		speedIn = MathF.Abs( localVelocity.x );
		if ( gap > speedIn * lookahead + 2f )
			return false;

		at = ClampToOutline( new Vector2( u, v ) );
		reverse = localVelocity.x < 0f;
		return true;
	}

	/// <summary>
	/// Whether a body with world bounds <paramref name="box"/> moving at <paramref name="velocity"/> reaches the
	/// glass within <paramref name="lookahead"/> seconds. Measured from the box's face, not a sphere around it:
	/// a car's nose is further from its centre than the sphere reached, so below about 230 units a second it
	/// touched the glass, and stopped dead, before the check saw it coming (2026-12-09).
	/// </summary>
	public bool WillHit( BBox box, Vector3 velocity, float lookahead, out Vector2 at, out float speedIn, out bool reverse )
	{
		at = default;
		speedIn = 0f;
		reverse = false;

		var (footCenter, half) = Footprint( box );
		if ( footCenter.x + half.x < _outline.Min.x || footCenter.x - half.x > _outline.Max.x
			|| footCenter.y + half.y < _outline.Min.y || footCenter.y - half.y > _outline.Max.y )
			return false;

		var local = WorldTransform.PointToLocal( box.Center );
		var localVelocity = WorldTransform.Rotation.Inverse * velocity;
		if ( local.x * localVelocity.x >= 0f )
			return false;

		// half the box's depth along the glass normal
		var normal = WorldRotation.Forward;
		var size = box.Size;
		var extent = 0.5f * (MathF.Abs( normal.x ) * size.x + MathF.Abs( normal.y ) * size.y + MathF.Abs( normal.z ) * size.z);

		var gap = MathF.Abs( local.x ) - extent - _halfThickness;
		speedIn = MathF.Abs( localVelocity.x );
		if ( gap > speedIn * lookahead + 2f )
			return false;

		at = ClampToOutline( footCenter );
		reverse = localVelocity.x < 0f;
		return true;
	}

	/// <summary>
	/// Whether a body's swept box (<paramref name="swept"/>: its box now and where it will be shortly) reaches this
	/// glass: overlaps the pane's outline and the slab's thickness. Unlike the box <c>WillHit</c> it doesn't ask which way the body's centre is going, so a car halfway through, sliding along the glass, still
	/// meets the next part of it (2026-12-10). <paramref name="footprint"/> is the swept box's footprint on the pane;
	/// <paramref name="speedIn"/> the speed towards the glass; <paramref name="reverse"/> as for a hit's
	/// <see cref="FlagReverse"/> (from the side the body comes from).
	/// </summary>
	public bool Reaches( BBox swept, Vector3 velocity, out (Vector2 Center, Vector2 Half) footprint, out float speedIn, out bool reverse )
	{
		speedIn = 0f;
		reverse = false;
		footprint = Footprint( swept );

		var (footCenter, half) = footprint;
		if ( footCenter.x + half.x < _outline.Min.x || footCenter.x - half.x > _outline.Max.x
			|| footCenter.y + half.y < _outline.Min.y || footCenter.y - half.y > _outline.Max.y )
			return false;

		// does the box reach the slab?
		var near = float.MaxValue;
		var far = float.MinValue;
		for ( var i = 0; i < 8; i++ )
		{
			var corner = new Vector3( (i & 1) == 0 ? swept.Mins.x : swept.Maxs.x, (i & 2) == 0 ? swept.Mins.y : swept.Maxs.y, (i & 4) == 0 ? swept.Mins.z : swept.Maxs.z );
			var x = WorldTransform.PointToLocal( corner ).x;
			near = MathF.Min( near, x );
			far = MathF.Max( far, x );
		}

		var slab = _halfThickness + 1f;
		if ( far < -slab || near > slab )
			return false;

		var localVelocity = WorldTransform.Rotation.Inverse * velocity;
		speedIn = MathF.Abs( localVelocity.x );
		reverse = speedIn > 1f ? localVelocity.x < 0f : WorldTransform.PointToLocal( swept.Center ).x > 0f;
		return true;
	}

	/// <summary>A world box's footprint on the pane: its centre and half size in (u, v).</summary>
	public (Vector2 Center, Vector2 Half) Footprint( BBox box )
	{
		var min = new Vector2( float.MaxValue, float.MaxValue );
		var max = new Vector2( float.MinValue, float.MinValue );
		for ( var i = 0; i < 8; i++ )
		{
			var corner = new Vector3( (i & 1) == 0 ? box.Mins.x : box.Maxs.x, (i & 2) == 0 ? box.Mins.y : box.Maxs.y, (i & 4) == 0 ? box.Mins.z : box.Maxs.z );
			var local = WorldTransform.PointToLocal( corner );
			min = new Vector2( MathF.Min( min.x, local.y ), MathF.Min( min.y, local.z ) );
			max = new Vector2( MathF.Max( max.x, local.y ), MathF.Max( max.y, local.z ) );
		}

		return ((min + max) * 0.5f, (max - min) * 0.5f);
	}

	/// <summary>Whether a player stands in or right by the frame, so it doesn't regrow around them.</summary>
	public bool SomeoneInFrame()
	{
		foreach ( var player in Scene.GetAllComponents<Player>() )
		{
			if ( !player.IsValid() )
				continue;

			var local = WorldTransform.PointToLocal( player.WorldPosition + Vector3.Up * 36f );
			if ( MathF.Abs( local.x ) < 32f
				&& local.y > _outline.Min.x - 20f && local.y < _outline.Max.x + 20f
				&& local.z > _outline.Min.y - 44f && local.z < _outline.Max.y + 44f )
				return true;
		}

		return false;
	}

	public Vector3 WorldCenter => WorldTransform.PointToWorld( new Vector3( 0f, _outline.Center.x, _outline.Center.y ) );

	public float Size => MathF.Max( _outline.Size.x, _outline.Size.y );

	// ---------------------------------------------------------------------------------------------
	// Effects (clients only)

	void PlayEffects( Hit hit, bool heavy, bool area, bool crackOnly, float areaSize )
	{
		var world = WorldTransform.PointToWorld( new Vector3( 0f, hit.Point.x, hit.Point.y ) );
		var push = (hit.Flags & FlagReverse) != 0 ? -WorldRotation.Forward : WorldRotation.Forward;

		if ( crackOnly )
		{
			// a sharp crackle and a dull knock, nothing falls
			var crackle = Sound.Play( CrackSound, world );
			if ( crackle.IsValid() ) { crackle.Volume = 1f; crackle.Pitch = Game.Random.Float( 0.85f, 1.05f ); }
			var knock = Sound.Play( CrashSound, world );
			if ( knock.IsValid() ) { knock.Volume = 0.25f; knock.Pitch = Game.Random.Float( 1.3f, 1.5f ); }
			return;
		}

		if ( area )
		{
			var size = areaSize;
			var crash = Sound.Play( CrashSound, world );
			if ( crash.IsValid() ) crash.Pitch = Math.Clamp( 1.3f - size / 120f, 0.75f, 1.3f );
			if ( size > 20f )
			{
				var shatter = Sound.Play( ShatterSound, world );
				if ( shatter.IsValid() ) shatter.Pitch = Math.Clamp( 1.1f - size / 200f, 0.7f, 1.1f );
			}
		}
		else if ( heavy )
		{
			var pitch = Math.Clamp( 1.25f - Size / 400f, 0.7f, 1.25f );
			var crash = Sound.Play( CrashSound, world );
			if ( crash.IsValid() ) crash.Pitch = pitch;
			var shatter = Sound.Play( ShatterSound, WorldCenter );
			if ( shatter.IsValid() ) shatter.Pitch = pitch * 0.9f;

			// some of the rim lets go a moment later
			foreach ( var piece in _rim )
			{
				if ( Game.Random.Float( 0f, 1f ) < 0.4f )
					_rimDrops.Add( (piece, Time.Now + Game.Random.Float( 0.35f, 5f )) );
			}

			if ( _rimDrops.Count > 0 )
				BreakableWindows.Current?.WatchRim( this );
		}
		else if ( (hit.Flags & FlagBullet) == 0 )
		{
			Sound.Play( ShatterSound, world );
		}
		else
		{
			var crackle = Sound.Play( CrackSound, world );
			if ( crackle.IsValid() ) { crackle.Volume = 0.6f; crackle.Pitch = Game.Random.Float( 1.1f, 1.4f ); }
		}

		// the biggest pieces make the picture; the crumbs beyond the per-event budget just vanish
		_falling.Sort( ( a, b ) => GlassFracture.Area( b ).CompareTo( GlassFracture.Area( a ) ) );
		var budget = heavy ? ShardsPerShatter : area ? ShardsPerSmash : ShardsPerCrack;
		var strong = heavy || area;
		var spawned = 0;

		foreach ( var piece in _falling )
		{
			if ( spawned++ >= budget )
				break;

			var centroid = GlassFracture.Centroid( piece );
			var away = centroid - hit.Point;
			var distance = away.Length;
			var outward = distance > 0.01f ? WorldRotation * new Vector3( 0f, away.x / distance, away.y / distance ) : Vector3.Zero;

			Vector3 velocity;
			if ( strong )
			{
				var speed = Game.Random.Float( 90f, 260f ) / (1f + distance / 60f) + 25f;
				velocity = push * speed + outward * Game.Random.Float( 10f, 70f ) + Vector3.Up * Game.Random.Float( -10f, 40f );
			}
			else
			{
				velocity = push * Game.Random.Float( 30f, 110f ) + outward * Game.Random.Float( 5f, 25f );
			}

			GlassShards.Spawn( this, piece, velocity, strong ? 1f : 0.5f );
		}
	}

	/// <summary>Called by the system while some of the rim is still due to drop.</summary>
	public void TickRim()
	{
		var now = Time.Now;
		var changed = false;
		for ( var i = _rimDrops.Count - 1; i >= 0; i-- )
		{
			var (piece, at) = _rimDrops[i];
			if ( now < at )
				continue;

			_rimDrops.RemoveAt( i );
			if ( !_rim.Remove( piece ) )
				continue;

			changed = true;
			GlassShards.Spawn( this, piece, WorldRotation.Forward * Game.Random.Float( -20f, 20f ) + Vector3.Down * 10f, 0.6f );
		}

		if ( changed )
			Rebuild();
	}

	/// <summary>Turns a piece of this pane into world space: its centre, plus its corners around that centre.</summary>
	public Transform PieceTransform( Vector2 centroid ) =>
		new( WorldTransform.PointToWorld( new Vector3( 0f, centroid.x, centroid.y ) ), WorldRotation );

	public float HalfThickness => _halfThickness;
	public Material GlassMaterial => _material;

	// ---------------------------------------------------------------------------------------------
	// Geometry

	void Rebuild()
	{
		UpdateFrames();

		if ( !_renderer.IsValid() || !_collider.IsValid() )
			return;

		var vertices = new List<Vertex>( 256 );
		var indices = new List<int>( 384 );
		var collisionPoints = new List<Vector3>( 128 );
		var collisionIndices = new List<int>( 192 );

		foreach ( var piece in _pieces )
		{
			_innerEdges.TryGetValue( piece, out var inner );
			AddSlab( piece, _halfThickness, Vector2.Zero, vertices, indices, collisionPoints, collisionIndices, _textureWorldSize, _uvOffset, inner, _uv );
		}

		foreach ( var piece in _rim )
			AddSlab( piece, _halfThickness, Vector2.Zero, vertices, indices, null, null, _textureWorldSize, _uvOffset, 0, _uv );

		if ( vertices.Count == 0 )
		{
			_renderer.Enabled = false;
			_collider.Enabled = false;
			return;
		}

		// a dedicated server draws nothing: it only needs the collision (explosions, props, its own traces)
		var draw = !Application.IsDedicatedServer;
		var builder = Model.Builder;
		if ( draw )
		{
			builder = builder.AddMesh( MakeMesh( _material, vertices, indices ) );

			var crackVertices = new List<Vertex>( 64 );
			var crackIndices = new List<int>( 96 );
			AddCracks( crackVertices, crackIndices );
			AddImpacts( crackVertices, crackIndices );
			AddMarks( crackVertices, crackIndices );
			if ( crackVertices.Count > 0 )
				builder = builder.AddMesh( MakeMesh( CrackMaterial(), crackVertices, crackIndices ) );
		}

		if ( collisionPoints.Count > 0 )
			builder = builder.AddCollisionMesh( collisionPoints, collisionIndices );

		var model = builder.WithSurface( "glass" ).Create();

		_renderer.Model = model;
		_renderer.Enabled = draw;

		var solid = _pieces.Count > 0 && !_broken && !_predicted;
		_collider.Model = model;
		if ( _collider.Enabled != solid )
			_collider.Enabled = solid;
		else if ( solid )
		{
			// a changed model only reaches physics reliably after a toggle (as with map meshes)
			_collider.Enabled = false;
			_collider.Enabled = true;
		}
	}

	static Mesh MakeMesh( Material material, List<Vertex> vertices, List<int> indices )
	{
		var mins = vertices[0].Position;
		var maxs = vertices[0].Position;
		foreach ( var v in vertices )
		{
			mins = mins.ComponentMin( v.Position );
			maxs = maxs.ComponentMax( v.Position );
		}

		var mesh = new Mesh( material );
		mesh.CreateVertexBuffer( vertices.Count, vertices );
		mesh.CreateIndexBuffer( indices.Count, indices );
		mesh.Bounds = new BBox( mins - 0.5f, maxs + 0.5f );
		return mesh;
	}

	/// <summary>
	/// A slab: the polygon on both faces plus its edges, in the pane's local frame (X = thickness), with the
	/// polygon offset by <paramref name="origin"/>. Collision (both faces) goes to the collision lists if given.
	/// Edges flagged in <paramref name="skipEdges"/> (bit i: edge i to i+1) get no side face: they're seams inside
	/// the glass, and their side faces drew every seam of the web as a line, near and far face both.
	/// </summary>
	public static void AddSlab( Vector2[] polygon, float half, Vector2 origin, List<Vertex> vertices, List<int> indices,
		List<Vector3> collisionPoints, List<int> collisionIndices, float textureWorldSize, Vector2 uvOffset, long skipEdges = 0, GlassUv uv = default )
	{
		var count = polygon.Length;
		if ( count < 3 )
			return;

		var front = Vector3.Forward;
		var tangent = Vector3.Left;

		// front face (+X): fan, CCW as seen from +X
		var start = vertices.Count;
		for ( var i = 0; i < count; i++ )
			vertices.Add( MakeVertex( polygon[i] - origin, half, front, tangent, polygon[i], textureWorldSize, uvOffset, uv ) );

		for ( var i = 1; i < count - 1; i++ )
		{
			indices.Add( start );
			indices.Add( start + i );
			indices.Add( start + i + 1 );
		}

		// back face (-X)
		start = vertices.Count;
		for ( var i = 0; i < count; i++ )
			vertices.Add( MakeVertex( polygon[i] - origin, -half, -front, -tangent, polygon[i], textureWorldSize, uvOffset, uv ) );

		for ( var i = 1; i < count - 1; i++ )
		{
			indices.Add( start );
			indices.Add( start + i + 1 );
			indices.Add( start + i );
		}

		// edges
		for ( var i = 0; i < count; i++ )
		{
			if ( i < 64 && (skipEdges & (1L << i)) != 0 )
				continue;

			var a = polygon[i];
			var b = polygon[(i + 1) % count];
			var edge = b - a;
			if ( edge.LengthSquared < 1e-4f )
				continue;

			var outward2 = new Vector2( edge.y, -edge.x ).Normal;
			var normal = new Vector3( 0f, outward2.x, outward2.y );
			var along = new Vector3( 0f, edge.x, edge.y ).Normal;

			start = vertices.Count;
			vertices.Add( MakeVertex( a - origin, -half, normal, along, a, textureWorldSize, uvOffset, uv ) );
			vertices.Add( MakeVertex( b - origin, -half, normal, along, b, textureWorldSize, uvOffset, uv ) );
			vertices.Add( MakeVertex( b - origin, half, normal, along, b + new Vector2( 0.02f, 0f ), textureWorldSize, uvOffset, uv ) );
			vertices.Add( MakeVertex( a - origin, half, normal, along, a + new Vector2( 0.02f, 0f ), textureWorldSize, uvOffset, uv ) );
			indices.Add( start );
			indices.Add( start + 1 );
			indices.Add( start + 2 );
			indices.Add( start );
			indices.Add( start + 2 );
			indices.Add( start + 3 );
		}

		if ( collisionPoints is null )
			return;

		start = collisionPoints.Count;
		for ( var i = 0; i < count; i++ )
			collisionPoints.Add( new Vector3( half, polygon[i].x - origin.x, polygon[i].y - origin.y ) );
		for ( var i = 0; i < count; i++ )
			collisionPoints.Add( new Vector3( -half, polygon[i].x - origin.x, polygon[i].y - origin.y ) );

		for ( var i = 1; i < count - 1; i++ )
		{
			collisionIndices.Add( start );
			collisionIndices.Add( start + i );
			collisionIndices.Add( start + i + 1 );

			collisionIndices.Add( start + count );
			collisionIndices.Add( start + count + i + 1 );
			collisionIndices.Add( start + count + i );
		}
	}

	static Vertex MakeVertex( Vector2 p, float x, Vector3 normal, Vector3 tangent, Vector2 uvSource, float textureWorldSize, Vector2 uvOffset, GlassUv mapping = default )
	{
		Vector4 uv;
		if ( mapping.IsSet )
		{
			var mapped = mapping.Map( uvSource );
			uv = new Vector4( mapped.x, mapped.y, 0f, 0f );
		}
		else
		{
			uv = new Vector4( (uvSource.x + uvOffset.x) / textureWorldSize, -(uvSource.y + uvOffset.y) / textureWorldSize, 0f, 0f );
		}

		return new Vertex( new Vector3( x, p.x, p.y ), normal, tangent, uv ) { Tangent = new Vector4( tangent, 1f ) };
	}

	/// <summary>For logs and debugging.</summary>
	public string Describe()
	{
		var sb = new StringBuilder();
		sb.Append( $"{Key} ({Type}): {(_broken ? "broken" : _appliedCount > 0 ? "cracked" : "intact")}, {_pieces.Count} pieces, {_rim.Count} rim, {_marks.Count} marks, {AttachedFraction:P0} left, hits {_appliedCount}" );
		return sb.ToString();
	}
}
