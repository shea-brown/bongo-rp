using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// bongo.game: a player-made sign (docs/text-screens.md), placed by the <see cref="TextScreenTool"/>. Up to five
/// lines of text in a choice of fonts, sizes, colours and glow, floating on the surface it was put on, or an LED
/// panel of glowing dots that can scroll.
///
/// The host owns the object and its one synced value, <see cref="Spec"/> (JSON of a <see cref="TextScreenSpec"/>),
/// cleaned on the host however it arrives: the tool, a dupe, a save, the inspector. It's a [Property], so dupes
/// and saves carry it. Everything else is built on each peer from it and never networked or saved: a thin box
/// collider (so tools, the remover and the context menu can hit it) and, on clients, the picture.
///
/// The picture is painted once into a texture (<see cref="Painter"/>) and shown on a flat sprite; it's repainted
/// only when the spec changes, or for a scrolling LED sign when the text moves a whole dot. Beyond
/// <see cref="TextScreens.DrawDistance"/> nothing is drawn, and textures are let go after a while out of range.
/// </summary>
[Title( "Text Screen" ), Icon( "text_fields" ), Group( "Bongo" )]
public sealed partial class TextScreen : Component
{
	/// <summary>What the sign shows, as <see cref="TextScreenSpec"/> JSON. Set by the host only.</summary>
	[Property, Hide, Sync( SyncFlags.FromHost ), Change( nameof( OnSpecChanged ) )]
	public string Spec { get; set; } = "";

	/// <summary>
	/// The sign's front faces local +X; text reads along local +Y (left to right seen from the front).
	/// The root sits this far off the surface it was placed on.
	/// </summary>
	public const float SurfaceOffset = 0.6f;

	/// <summary>Seconds out of range before the textures are let go.</summary>
	const float ReleaseAfter = 30f;

	TextScreenSpec _parsed;
	string _parsedFrom;

	/// <summary>The spec, parsed (cached until it changes).</summary>
	public TextScreenSpec Parsed
	{
		get
		{
			if ( _parsed is null || !ReferenceEquals( _parsedFrom, Spec ) )
			{
				_parsedFrom = Spec;
				_parsed = TextScreenSpec.FromJson( Spec );
			}

			return _parsed;
		}
	}

	/// <summary>The text screen this object is, or is part of.</summary>
	public static TextScreen Find( GameObject go ) => go.IsValid() ? go.GetComponentInParent<TextScreen>( true ) : null;

	/// <summary>The sign's size in world units (local Y by local Z), from the last layout.</summary>
	public Vector2 Size => _layout?.Size ?? new Vector2( 32f, 12f );

	/// <summary>How big a sign with this spec would be, in world units (the tool's placement preview).</summary>
	public static Vector2 SizeOf( TextScreenSpec spec ) => Layout.For( spec ).Size;

	/// <summary>
	/// Where a sign goes for a point on a surface: just off it, facing out. Upright on walls; on floors and
	/// ceilings its top points the way the player is looking, so it reads the right way up to them.
	/// </summary>
	public static Transform PlacementFor( Vector3 position, Vector3 normal, Vector3 viewForward )
	{
		normal = normal.Normal;
		var up = Vector3.Up;

		if ( MathF.Abs( normal.z ) > 0.7f )
		{
			up = viewForward.WithZ( 0f );
			if ( up.LengthSquared < 0.0001f ) up = Vector3.Forward;
		}

		up -= normal * Vector3.Dot( up, normal );
		up = up.LengthSquared < 0.0001f ? Vector3.Forward : up.Normal;

		return new Transform( position + normal * SurfaceOffset, Rotation.LookAt( normal, up ) );
	}

	/// <summary>Host: show a cleaned spec.</summary>
	public void SetSpec( TextScreenSpec clean )
	{
		if ( !Networking.IsHost ) return;
		Spec = clean.ToJson();
	}

	void OnSpecChanged( string oldValue, string newValue )
	{
		// The host shows only what it has cleaned, however the value arrived
		if ( Networking.IsHost && !string.IsNullOrEmpty( newValue ) )
		{
			var clean = TextScreenSpec.Clean( newValue, out _ );
			if ( !string.Equals( clean, newValue, StringComparison.Ordinal ) )
			{
				Spec = clean;
				return;
			}
		}

		_layoutDirty = true;
		_paintDirty = true;
	}

	protected override void OnStart()
	{
		// Dupes and saves set the spec before the object starts, without the change callback
		if ( Networking.IsHost && !string.IsNullOrEmpty( Spec ) )
		{
			var clean = TextScreenSpec.Clean( Spec, out _ );
			if ( !string.Equals( clean, Spec, StringComparison.Ordinal ) )
				Spec = clean;
		}

		_layoutDirty = true;
		_paintDirty = true;
		UpdateLayout();
	}

	protected override void OnUpdate()
	{
		if ( _layoutDirty )
			UpdateLayout();

		if ( Application.IsDedicatedServer )
			return;

		UpdateVisibility();
	}

	protected override void OnDisabled()
	{
		SetShown( false );
	}

	protected override void OnDestroy()
	{
		ReleaseTextures();
	}

	// ---- layout and collision (every peer) ----

	bool _layoutDirty = true;
	Layout _layout;
	GameObject _collision;
	BoxCollider _collider;

	void UpdateLayout()
	{
		_layoutDirty = false;
		_layout = Layout.For( Parsed );

		if ( !_collision.IsValid() )
		{
			_collision = new GameObject( GameObject, true, "Text Screen Collision" );
			_collision.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			_collision.NetworkMode = NetworkMode.Never;
			_collision.LocalTransform = new global::Transform( Vector3.Zero, Rotation.Identity, 1f );
			_collider = _collision.AddComponent<BoxCollider>();
		}

		// A thin slab just behind the picture, reaching back to the surface: something to aim at, not a wall
		var size = _layout.Size;
		_collider.Scale = new Vector3( SurfaceOffset + 0.2f, MathF.Max( size.x, 2f ), MathF.Max( size.y, 2f ) );
		_collider.Center = new Vector3( -(SurfaceOffset + 0.2f) * 0.5f, 0f, 0f );
	}

	// ---- picture (clients) ----

	bool _paintDirty = true;
	bool _shown;
	float _fade = -1f;
	RealTimeSince _sinceHidden;

	GameObject _visual;
	SpriteRenderer _main;
	SpriteRenderer _glow;

	void UpdateVisibility()
	{
		var camera = Scene.Camera;
		if ( !camera.IsValid() )
			return;

		var max = MathF.Max( 100f, TextScreens.DrawDistance );
		var distance = camera.WorldPosition.Distance( WorldPosition );
		var show = distance < (_shown ? max * 1.03f : max) && _layout is { IsEmpty: false };

		if ( !show )
		{
			if ( _shown ) SetShown( false );
			if ( HasTextures && _sinceHidden > ReleaseAfter ) ReleaseTextures();
			return;
		}

		if ( _paintDirty || !HasTextures )
			Paint();

		if ( !_shown ) SetShown( true );

		if ( _main.IsValid() && _main.FlipHorizontal != MirrorTest )
			ApplyMirror();

		// Fade out over the last tenth of the range rather than popping
		var fade = Math.Clamp( (max - distance) / (max * 0.1f), 0f, 1f );
		if ( MathF.Abs( fade - _fade ) > 0.02f || (fade >= 1f && _fade < 1f) )
		{
			_fade = fade;
			ApplyTint();
		}

		if ( _layout.Style == TextScreenStyle.Led && _layout.Scroll )
			TickScroll();
	}

	void SetShown( bool shown )
	{
		_shown = shown;
		if ( !shown ) _sinceHidden = 0;
		if ( _visual.IsValid() ) _visual.Enabled = shown;
	}

	void EnsureVisual()
	{
		if ( _visual.IsValid() )
			return;

		_visual = new GameObject( GameObject, false, "Text Screen Picture" );
		_visual.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		_visual.NetworkMode = NetworkMode.Never;
		_visual.LocalTransform = new global::Transform( Vector3.Zero, Rotation.Identity, 1f );

		_main = MakeSprite( _visual, "Text", 0f );
		_glow = MakeSprite( _visual, "Glow", -0.15f );
		_glow.Additive = true;
	}

	static SpriteRenderer MakeSprite( GameObject parent, string name, float depth )
	{
		var go = new GameObject( parent, true, name );
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		go.NetworkMode = NetworkMode.Never;
		go.LocalPosition = new Vector3( depth, 0f, 0f );
		go.LocalRotation = Rotation.Identity;

		var sprite = go.AddComponent<SpriteRenderer>();
		sprite.Billboard = SpriteRenderer.BillboardMode.None;
		sprite.Shadows = false;
		sprite.Opaque = false;
		sprite.IsSorted = true;
		sprite.DepthFeather = 0f;
		sprite.Enabled = false;
		return sprite;
	}

	/// <summary>
	/// The sprites' tint: brightness for glow and LEDs (the sprite tint goes past 1, sprite_ps.shader unpacks it
	/// with an exponent), and the fade near the draw distance.
	/// </summary>
	void ApplyTint()
	{
		if ( !_main.IsValid() || _layout is null )
			return;

		var alpha = _fade < 0f ? 1f : _fade;
		var mainGain = _layout.Style == TextScreenStyle.Led ? 1f : 1f + _layout.MaxGlow * 0.6f;
		_main.Color = (Color.White * mainGain).WithAlpha( alpha );

		var glowGain = _layout.Style == TextScreenStyle.Led ? 0.35f + _layout.MaxGlow * 0.9f : 0.6f + _layout.MaxGlow * 1.6f;
		_glow.Color = (Color.White * glowGain * alpha).WithAlpha( alpha );
	}

	/// <summary>Paint the picture from the current layout and put it on the sprites.</summary>
	void Paint()
	{
		_paintDirty = false;
		EnsureVisual();
		ReleaseTextures();

		var layout = _layout;
		if ( layout is null || layout.IsEmpty )
			return;

		try
		{
			if ( layout.Style == TextScreenStyle.Led )
				PaintLed( layout );
			else
				PaintText( layout );
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"[TextScreen] Couldn't paint {GameObject.Name}" );
			ReleaseTextures();
			return;
		}

		ApplyMirror();
		ApplyTint();
	}

	/// <summary>
	/// Test switch for the first play-test (docs/text-screens.md): if signs read back to front from the front,
	/// the sprite's horizontal axis is the other way round from what sprite_ps.shader suggests. Set it and the
	/// fix is a one-liner here.
	/// </summary>
	[ConVar( "bongo.textscreen.mirror", Help = "Test switch: flip text screens left to right (if they read back to front)." )]
	public static bool MirrorTest { get; set; }

	void ApplyMirror()
	{
		if ( _main.IsValid() ) _main.FlipHorizontal = MirrorTest;
		if ( _glow.IsValid() ) _glow.FlipHorizontal = MirrorTest;
	}

	bool HasTextures => _mainTexture.IsValid();

	Texture _mainTexture;
	Texture _glowTexture;
	Texture _ledSource;
	Texture _ledFrame;
	Texture _ledMask;
	int _ledStep = int.MinValue;

	void ReleaseTextures()
	{
		if ( _main.IsValid() ) { _main.Sprite = null; _main.Enabled = false; }
		if ( _glow.IsValid() ) { _glow.Sprite = null; _glow.Enabled = false; }

		_mainTexture?.Dispose();
		_glowTexture?.Dispose();
		_ledSource?.Dispose();
		_ledFrame?.Dispose();
		_ledMask?.Dispose();
		_mainTexture = _glowTexture = _ledSource = _ledFrame = _ledMask = null;
		_ledStep = int.MinValue;
	}
}
