/// <summary>
/// bongo.game gang turf, every client: the ring at each capture point's zone edge, a flat glowing band on the ground.
///
/// 2026-12-14, looking at a captured point: "can we make the ring around the flag take the color as well? And
/// maybe give it a little bit of like a glow"; "instead of it being a ... toroid, it could just be like a flat ... 2D
/// circle"; "more of like a UI element ... not so much like a physical world model, but just like a 2D like indicator
/// that is maybe a little transparent as well." And: "if your job is not as a gangster, you don't see the red circles
/// unless you get close to them. Like they fade in when you get close, but you shouldn't see them from a distance."
///
/// One <see cref="LineRenderer"/> per point, lying flat: <see cref="SceneLineObject.FaceMode.Normal"/> with
/// <c>AutoCalculateNormals</c> off takes each point's normal from the renderer's own transform (read from the engine's
/// IL, 26.12.11), so with the object at the origin, unrotated, the ribbon faces straight up and its width runs
/// sideways across the ground. Each point sits on the ground under it (kerbs, slopes), lifted a little. Unlit, alpha
/// blended, colour above 1 so it reads as glowing, no shadows, no collider. A small texture made in code shapes it
/// across its width (the line shader's u runs across a ribbon): a solid core at the zone's edge, a soft glow fading
/// outwards and a faint tint fading inwards.
/// </summary>
public sealed partial class GangSystem
{
	// ---- the look (client, live: changing one rebuilds the rings) ----

	[ConVar( "bongo.turf_ring_width", Help = "Turf ring look: the solid band at the zone's edge, in units." )]
	public static float RingCoreWidth { get; set; } = 10f;

	[ConVar( "bongo.turf_ring_glow_width", Help = "Turf ring look: how far the soft glow reaches outside the band, in units." )]
	public static float RingGlowWidth { get; set; } = 14f;

	[ConVar( "bongo.turf_ring_fill_width", Help = "Turf ring look: how far the faint tint reaches inside the band, in units." )]
	public static float RingFillWidth { get; set; } = 40f;

	[ConVar( "bongo.turf_ring_alpha", Help = "Turf ring look: how solid the band is, 0 to 1 (the glow and tint are fractions of it)." )]
	public static float RingAlpha { get; set; } = 0.55f;

	[ConVar( "bongo.turf_ring_bright", Help = "Turf ring look: the band's colour times this; above 1 it glows (unlit)." )]
	public static float RingBrightness { get; set; } = 1.5f;

	[ConVar( "bongo.turf_ring_soft", Help = "Turf ring look: 1 = the shaped band (core, glow, inner tint); 0 = a plain flat band, the core only." )]
	public static bool RingSoft { get; set; } = true;

	[ConVar( "bongo.turf_ring_flip", Help = "Turf ring look: 1 draws the ring the other way round, putting the glow inside and the tint outside (if they show the wrong way)." )]
	public static bool RingFlip { get; set; }

	// ---- who sees it from how far (server rule) ----

	[Title( "Turf: Ring Fade Start" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 320 ), Range( 0, 5000 ), Step( 25 )]
	[ConVar( "bongo.turf.ring_near", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Players not in a gang see a capture point's ring at full strength within this many units of its edge; it fades out from here to bongo.turf.ring_far. Gang members see every ring from anywhere." )]
	public static float RingNear { get; set; } = 150f;

	[Title( "Turf: Ring Fade End" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 321 ), Range( 0, 10000 ), Step( 25 )]
	[ConVar( "bongo.turf.ring_far", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Players not in a gang don't see a capture point's ring beyond this many units from its edge (the flag stays visible to everyone)." )]
	public static float RingFar { get; set; } = 600f;

	const int RingSegments = 64;
	/// <summary>Radians of the tiny extra step at each end of the ring (closes the seam; overlap is negligible).</summary>
	const float SeamStep = 0.0003f; // 0.002 left a faint brighter line where the ends overlapped (2026-12-14)
	/// <summary>Above the ground at the band's line, so it never z-fights the pavement.</summary>
	const float RingLift = 1.5f;
	/// <summary>On a slope, the band may sit up to this much higher than the ground at its line, so its uphill edge isn't buried.</summary>
	const float RingMaxSlopeLift = 6f;
	/// <summary>Softens where the band meets the ground (line shader depth feather, units).</summary>
	const float RingDepthFeather = 1f;
	/// <summary>The glow's strength at the band's edge, and the inner tint's at its start, as fractions of the band's alpha.</summary>
	const float RingGlowAlpha = 0.4f;
	const float RingFillAlpha = 0.16f;
	/// <summary>Contested: the band flashes towards white this much at its peak; under attack, towards the attacker's colour.</summary>
	const float RingPulseRate = 8f;
	const float RingAttackPulseRate = 4f;
	const int RingTextureWidth = 128;

	static Texture _ringTexture;
	static string _ringTextureLook;

	/// <summary>This client's gang and body, refreshed with the flags (4 times a second).</summary>
	Gang _viewerGang;
	Player _viewer;

	/// <summary>Everything a ring is built from beyond its point: a change rebuilds the rings.</summary>
	static string RingLook() => FormattableString.Invariant( $"{RingCoreWidth:0.##}/{RingGlowWidth:0.##}/{RingFillWidth:0.##}/{RingSoft}/{RingFlip}" );

	void UpdateViewer()
	{
		var data = PlayerData.All.FirstOrDefault( x => x.IsValid() && x.IsMe );
		_viewerGang = Gangs.GangOf( data );
		_viewer = Player.FindLocalPlayer();
	}

	Vector3? ViewerPosition()
	{
		if ( _viewer.IsValid() ) return _viewer.WorldPosition;
		return Scene.Camera.IsValid() ? Scene.Camera.WorldPosition : null;
	}

	/// <summary>How much of the ring this client sees: all of it in a gang, else by distance from the zone's edge.</summary>
	float RingVisibility( TurfPointState state )
	{
		if ( _viewerGang != Gang.None ) return 1f;
		if ( ViewerPosition() is not { } at ) return 0f;

		var fromEdge = MathF.Max( 0f, at.WithZ( 0 ).Distance( state.Position.WithZ( 0 ) ) - state.Radius );
		var near = MathF.Max( 0f, RingNear );
		var far = MathF.Max( near + 1f, RingFar );
		var x = Math.Clamp( (fromEdge - near) / (far - near), 0f, 1f );
		return 1f - x * x * (3f - 2f * x); // smoothstep out
	}

	/// <summary>The band's widths in units: the core, and how far it reaches inside and outside the core.</summary>
	static (float HalfCore, float Inside, float Outside) RingWidths( float radius )
	{
		var halfCore = MathF.Max( 1f, RingCoreWidth ) * 0.5f;
		var inside = RingSoft ? Math.Clamp( RingFillWidth, 0f, MathF.Max( 0f, radius - halfCore - 1f ) ) : 0f;
		var outside = RingSoft ? MathF.Max( 0f, RingGlowWidth ) : 0f;
		return (halfCore, inside, outside);
	}

	LineRenderer BuildRing( GameObject root, Vector3 foot, float radius )
	{
		var ringObject = MakeLocal( root, "Ring" );
		ringObject.WorldPosition = Vector3.Zero; // points are world positions, and the normal is this object's up
		ringObject.WorldRotation = Rotation.Identity;

		var (halfCore, inside, outside) = RingWidths( radius );
		var halfWidth = halfCore + (inside + outside) * 0.5f;
		var centre = radius + (outside - inside) * 0.5f; // the ribbon's middle line
		var innerEdge = radius - halfCore - inside;
		var outerEdge = radius + halfCore + outside;

		// the ring's ends are square to their own segment, so a plain closed loop left a wedge-shaped gap where the
		// first and last segments meet (2026-12-14: "a bit of a hard break in the circle"); a tiny extra step
		// along the circle before the start and after the end makes both ends square to the same tangent, so they meet
		// ...and the end stops exactly where the start begins (one step short of a full turn), so nothing is drawn twice:
		// -s, 0, ..., 2pi - segment, 2pi - 2s, 2pi - s
		var angles = new List<float>( RingSegments + 3 ) { -SeamStep };
		for ( var i = 0; i < RingSegments; i++ )
			angles.Add( MathF.PI * 2f * i / RingSegments );
		angles.Add( MathF.PI * 2f - 2f * SeamStep );
		angles.Add( MathF.PI * 2f - SeamStep );

		var points = new List<Vector3>( angles.Count );
		foreach ( var a in angles )
		{
			// counter-clockwise from above puts the line's u = 0 on the inside (line_cs.shader: the width runs along
			// cross(back along the line, normal)); the texture is drawn that way round
			var angle = RingFlip ? -a : a;
			var dir = new Vector3( MathF.Cos( angle ), MathF.Sin( angle ), 0f );

			// on the ground at the band's line; raised (a little) if its inner or outer edge would be buried
			var line = Ground( foot + dir * radius, 80f, 160f ) ?? foot.z;
			var z = line;
			if ( inside + outside > 0f )
			{
				var inner = Ground( foot + dir * innerEdge, 80f, 160f ) ?? line;
				var outer = Ground( foot + dir * outerEdge, 80f, 160f ) ?? line;
				z = MathF.Min( MathF.Max( line, MathF.Max( inner, outer ) ), line + RingMaxSlopeLift );
			}

			points.Add( (foot + dir * centre).WithZ( z + RingLift ) );
		}

		var ring = ringObject.Components.Create<LineRenderer>();
		ring.UseVectorPoints = true;
		ring.VectorPoints = points;
		ring.Face = SceneLineObject.FaceMode.Normal;
		ring.AutoCalculateNormals = false;
		ring.Width = halfWidth; // the line's width is each side of its middle
		ring.Color = Gangs.NeutralColor.WithAlpha( RingAlpha );
		ring.Lighting = false;
		ring.Opaque = false;
		ring.Additive = false;
		ring.CastShadows = false;
		ring.DepthFeather = RingDepthFeather;
		// no texturing material: with materials/default/white.vmat the line ignored its Color and drew white (seen
		// 2026-12-14); a texture goes on the line's own default material instead
		if ( RingSoft && RingTexture( halfCore, inside, outside ) is { } texture )
			ring.Texturing = ring.Texturing with { Texture = texture };
		return ring;
	}

	/// <summary>
	/// The band's shape across its width (u: 0 inside, 1 outside; the same all along it): white, alpha a solid core, a
	/// glow fading out each side, and the faint tint fading in towards the middle. One texture for every ring (their
	/// proportions are the same); remade when the look changes.
	/// </summary>
	static Texture RingTexture( float halfCore, float inside, float outside )
	{
		var look = RingLook();
		if ( _ringTexture is not null && _ringTextureLook == look ) return _ringTexture;

		const int w = RingTextureWidth;
		const int h = 4;
		var total = inside + halfCore * 2f + outside;
		var glow = MathF.Max( 1f, outside );
		var pixels = new byte[w * h * 4];
		for ( var x = 0; x < w; x++ )
		{
			// signed distance from the zone's edge in units, outwards positive
			var d = (x + 0.5f) / w * total - (inside + halfCore);
			var past = MathF.Abs( d ) - halfCore;

			var core = Math.Clamp( 0.5f - past, 0f, 1f ); // a one-unit soft edge
			var g = 1f - Math.Clamp( past / glow, 0f, 1f );
			var a = RingGlowAlpha * g * g;
			if ( d < 0f && inside > 0f )
				a += RingFillAlpha * (1f - Math.Clamp( past / inside, 0f, 1f ));
			a = MathF.Max( core, a );

			// the outermost texels clear, so filtering never smears the band past its ends
			if ( x == 0 || x == w - 1 ) a = 0f;

			var alpha = (byte)Math.Clamp( (int)MathF.Round( a * 255f ), 0, 255 );
			for ( var y = 0; y < h; y++ )
			{
				var i = (y * w + x) * 4;
				pixels[i] = pixels[i + 1] = pixels[i + 2] = 255;
				pixels[i + 3] = alpha;
			}
		}

		_ringTexture = Texture.Create( w, h ).WithData( pixels ).Finish();
		_ringTextureLook = look;
		return _ringTexture;
	}

	/// <summary>Every frame: the band in the owner's colour (pulsing when contested or under attack), faded by distance for players outside the gangs.</summary>
	void AnimateRing( Flag flag, float t )
	{
		if ( !flag.Ring.IsValid() ) return;

		var state = flag.State;
		var visible = RingVisibility( state );
		var show = visible > 0.001f;
		if ( flag.Ring.Enabled != show ) flag.Ring.Enabled = show;
		if ( !show ) return;

		var color = Gangs.ColorOf( state.OwnerGang );
		if ( state.Contested )
			color = Color.Lerp( color, Color.White, 0.5f + 0.5f * MathF.Sin( t * RingPulseRate ) );
		else if ( state.UnderAttack )
			color = Color.Lerp( color, Gangs.ColorOf( state.CapturerGang ), 0.5f + 0.5f * MathF.Sin( t * RingAttackPulseRate ) );

		var bright = MathF.Max( 0f, RingBrightness );
		flag.Ring.Color = new Color( color.r * bright, color.g * bright, color.b * bright, Math.Clamp( RingAlpha, 0f, 1f ) * visible );
	}
}
