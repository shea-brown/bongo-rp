/// <summary>
/// bongo.game media: the picture on flat screens and projectors (docs/media-radios-tvs.md, "Built: flat screens and
/// projectors"), drawn on each client (none on a dedicated server). The CRT keeps its shader (MediaTv.cs).
///
/// The picture is a <see cref="SpriteRenderer"/> facing out of the glass: unlit, opaque, no billboard, its texture the
/// watched video's frame (the same texture <see cref="MediaTvSystem"/> already decodes, so a bigger picture costs
/// nothing more). Checked 2026-12-10 (engine 26.12.08a, a throwaway scene): a sprite with no billboard faces its
/// object's +X, upright, seen from both sides; a VideoPlayer frame shows the right way up on it; and the sprite fits the
/// texture's shape into its Size (the longer side of the texture takes the Size on that side), so the picture keeps the
/// video's shape and letterboxes on the black glass.
///
/// What shows: off, a flat screen is black and a projector throws nothing; on, the video when this machine watches it
/// and has a frame, else a card ("Press E to watch" and the title over the blurred preview, MediaTv.Preview.cs;
/// "Loading..." while it comes). Since 2026-12-10 ("Viewing and control") the Retro TV shows the same card through its
/// CRT shader instead of static.
///
/// A projector traces along its beam (the lens's facing) to the first thing it hits, ignoring players, and lays the
/// picture flat on it: as wide as the distance allows (<see cref="ThrowRatio"/>) up to <see cref="ProjectionWidth"/>,
/// sitting above the beam when it stands on something and below it when it hangs from the ceiling, as a real projector's
/// lens shift does. It traces again when the projector moves, and once a second anyway (a door may have opened). A small
/// additive glow marks the lens while it's on; there's no light cone (a cheap, shadowless one is a later option).
/// </summary>
public sealed partial class MediaTv
{
	/// <summary>The biggest a projector's picture gets (units: 160 is about 4 m, 1600 about 40 m, the side of a building).
	/// Distance alone sizes the picture, with no buttons (2026-12-13: "just position the projector where you can,
	/// naturally"); a bigger picture is dimmer (ProjectorFalloff). ProjectionWidth and its panel request are unused now.</summary>
	public const float DefaultProjectionWidth = 1600f;
	public const float MinProjectionWidth = 60f;
	public const float MaxProjectionWidth = 1600f;
	public const float ProjectionWidthStep = 100f;

	/// <summary>Distance over picture width (a common living-room projector's 1.5): 240 units from a wall gives 160 wide.</summary>
	public const float ThrowRatio = 1.5f;

	/// <summary>Pictures up to this wide are at full brightness (about 4 m).</summary>
	const float FullBrightWidth = 160f;

	/// <summary>How fast a bigger picture dims past <see cref="FullBrightWidth"/>: 2 is a real lamp (light over area), 0 never.</summary>
	[ConVar( "bongo.media.projector_falloff", Help = "Projector dimming with picture size past 4 m: brightness = (160 / width) ^ this. 2 is physical, 0 none. Default 0.8: 8 m wide is about half, 40 m hits the floor." )]
	public static float ProjectorFalloff { get; set; } = 0.8f; // 0.45 was too gentle to notice (2026-12-13); auto exposure eats some

	/// <summary>The dimmest a huge picture gets.</summary>
	[ConVar( "bongo.media.projector_min_bright", Help = "The dimmest a projector picture gets, 0 to 1 (default 0.2)." )]
	public static float ProjectorMinBright { get; set; } = 0.2f;

	/// <summary>How far the beam reaches.</summary>
	public const float ProjectorThrow = 2400f;

	/// <summary>Past this from the camera the picture isn't updated (it stays as it was); further still it's hidden.</summary>
	const float PictureUpdateDistance = 3000f;
	const float PictureHideDistance = 6000f;

	GameObject _pictureObject;
	SpriteRenderer _picture;
	Texture _pictureTexture;
	Vector2 _pictureArea;

	GameObject _glowObject;

	Texture _card;
	string _cardKey;

	bool _hasImage;
	Vector3 _imagePosition;
	Rotation _imageRotation;
	float _imageWidth;

	Vector3 _tracedFrom;
	Rotation _tracedRotation;
	float _tracedWidth;
	RealTimeSince _sinceTrace;

	static Texture _black;

	protected override void OnPreRender()
	{
		if ( Display == TvDisplay.Retro || Application.IsDedicatedServer ) return;

		var camera = Scene.Camera;
		var distance = camera.IsValid() ? camera.WorldPosition.Distance( WorldPosition ) : 0f;
		if ( distance > PictureHideDistance )
		{
			SetPictureVisible( false );
			SetGlow( false );
			return;
		}

		if ( distance > PictureUpdateDistance && _picture.IsValid() ) return;

		UpdatePicture();
	}

	protected override void OnDisabled()
	{
		DestroyPicture();
	}

	protected override void OnDestroy()
	{
		DestroyPicture();
	}

	void DestroyPicture()
	{
		_pictureObject?.Destroy();
		_pictureObject = null;
		_picture = null;
		_pictureTexture = null;
		_glowObject?.Destroy();
		_glowObject = null;
		_card = null;
		_cardKey = null;
		_hasImage = false;
	}

	void UpdatePicture()
	{
		var on = HasMedia || Status == "Loading...";
		var projector = Display == TvDisplay.Projector;

		if ( projector )
		{
			SetGlow( on );
			if ( !on )
			{
				_hasImage = false;
				SetPictureVisible( false );
				return;
			}

			UpdateProjection();
			if ( !_hasImage )
			{
				SetPictureVisible( false );
				return;
			}
		}

		if ( !EnsurePicture() ) return;

		var texture = PictureTexture( on );
		if ( texture != _pictureTexture )
		{
			_pictureTexture = texture;
			_picture.Sprite = Sprite.FromTexture( texture );
			_pictureArea = default;
		}

		Vector2 area;
		if ( projector )
		{
			_pictureObject.WorldPosition = _imagePosition;
			_pictureObject.WorldRotation = _imageRotation;
			area = new Vector2( _imageWidth, _imageWidth * 9f / 16f );

			// the same lamp spread over a bigger picture is dimmer (2026-12-13: distance is what limits a projector):
			// full brightness up to FullBrightWidth, then a softened inverse-area falloff, never below ProjectorMinBright
			var dim = _imageWidth <= FullBrightWidth ? 1f
				: MathF.Max( ProjectorMinBright, MathF.Pow( FullBrightWidth / _imageWidth, ProjectorFalloff ) );
			_picture.Color = new Color( dim, dim, dim );
		}
		else
		{
			_pictureObject.LocalPosition = ScreenCenter;
			_pictureObject.LocalRotation = ScreenRotation;
			area = ScreenSize.x > 1f ? ScreenSize : MediaTvModels.ScreenSize;
		}

		if ( area != _pictureArea )
		{
			_pictureArea = area;
			_picture.Size = FitSize( texture, area );
		}

		SetPictureVisible( true );
	}

	/// <summary>
	/// Client: whether <paramref name="ray"/> hits the picture as this machine draws it (a projector's picture on the
	/// wall has no collider of its own), and how far along the ray. For the hold-C dock (MediaContextDock).
	/// </summary>
	public bool PictureHit( Ray ray, out float distance )
	{
		distance = 0f;
		if ( !_pictureObject.IsValid() || !_pictureObject.Enabled || _pictureArea.x <= 0f ) return false;

		var center = _pictureObject.WorldPosition;
		var rotation = _pictureObject.WorldRotation;
		var normal = rotation.Forward;
		var facing = Vector3.Dot( ray.Forward, normal );
		if ( MathF.Abs( facing ) < 0.0001f ) return false;

		var t = Vector3.Dot( center - ray.Position, normal ) / facing;
		if ( t <= 0f ) return false;

		var offset = ray.Position + ray.Forward * t - center;
		var scale = _pictureObject.WorldScale.z;
		if ( MathF.Abs( Vector3.Dot( offset, rotation.Right ) ) > _pictureArea.x * scale * 0.5f ) return false;
		if ( MathF.Abs( Vector3.Dot( offset, rotation.Up ) ) > _pictureArea.y * scale * 0.5f ) return false;

		distance = t;
		return true;
	}

	/// <summary>What the glass shows now: the frame, the card, or black.</summary>
	Texture PictureTexture( bool on )
	{
		if ( !on ) return Black;

		var frame = MediaTvSystem.Current?.For( this )?.Texture;
		if ( frame is not null && frame.Width > 4 && frame.Height > 4 ) return frame;

		return CardTexture();
	}

	/// <summary>
	/// The card for a screen that's on and has no frame here: "Press E to watch" and the title over the blurred preview
	/// (MediaTv.Preview.cs), or "Loading..." while a link resolves or a watched video loads. Drawn once per change.
	/// </summary>
	Texture CardTexture()
	{
		var watching = MediaTvSystem.Current?.IsWatching( this ) == true;
		var loading = Status == "Loading..." || (watching && HasMedia);
		var top = loading ? "Loading..." : "Press E to watch";
		var background = HasMedia ? PreviewBackground() : null;
		var key = $"{top}|{NowShowing}|{OwnerName}|{KindName}|{background?.GetHashCode()}";
		if ( key != _cardKey || _card is null )
		{
			_cardKey = key;
			_card = MakeCard( top, HasMedia ? NowShowing : "", $"{OwnerName ?? "Someone"}'s {KindName}", background );
		}

		return _card;
	}

	/// <summary>
	/// The sprite's Size for a texture to fill as much of <paramref name="area"/> as its shape allows: a sprite shows its
	/// texture's longer side at the Size on that side (checked 2026-12-10, see the class summary).
	/// </summary>
	static Vector2 FitSize( Texture texture, Vector2 area )
	{
		float w = Math.Max( 1, texture?.Width ?? 16 );
		float h = Math.Max( 1, texture?.Height ?? 9 );
		var longest = MathF.Max( w, h );
		var k = MathF.Min( area.x * longest / w, area.y * longest / h );
		return new Vector2( k, k );
	}

	bool EnsurePicture()
	{
		if ( _picture.IsValid() ) return true;

		var go = Scene.CreateObject( false );
		go.Name = "Picture";
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		go.NetworkMode = NetworkMode.Never;

		// a flat screen's picture rides on the set; a projector's lies on the wall, in the world
		if ( Display != TvDisplay.Projector ) go.SetParent( GameObject, false );

		var sprite = go.Components.Create<SpriteRenderer>();
		sprite.Billboard = SpriteRenderer.BillboardMode.None;
		sprite.Lighting = false;
		sprite.Opaque = true;
		sprite.Shadows = false;
		sprite.FogStrength = 0.5f;
		sprite.Color = Color.White;
		go.Enabled = true;

		_pictureObject = go;
		_picture = sprite;
		_pictureTexture = null;
		_pictureArea = default;
		return true;
	}

	void SetPictureVisible( bool visible )
	{
		if ( _pictureObject.IsValid() && _pictureObject.Enabled != visible )
			_pictureObject.Enabled = visible;
	}

	// ---- projector ----

	/// <summary>The lens and the beam in the world.</summary>
	Vector3 LensPosition => WorldTransform.PointToWorld( ScreenCenter );

	Rotation BeamRotation => WorldRotation * ScreenRotation;

	void UpdateProjection()
	{
		var from = LensPosition;
		var rotation = BeamRotation;
		var moved = from.Distance( _tracedFrom ) > 0.25f || rotation.Distance( _tracedRotation ) > 0.25f || ProjectionWidth != _tracedWidth;
		if ( !moved && _sinceTrace < 1f ) return;

		_tracedFrom = from;
		_tracedRotation = rotation;
		_tracedWidth = ProjectionWidth;
		_sinceTrace = 0;

		var dir = rotation.Forward;
		var trace = Scene.Trace.Ray( from, from + dir * ProjectorThrow )
			.IgnoreGameObjectHierarchy( GameObject )
			.WithoutTags( "player", "trigger" )
			.Run();

		// nothing in reach, or a surface so slanted the picture would smear along it
		if ( !trace.Hit || Vector3.Dot( trace.Normal, -dir ) < 0.3f )
		{
			_hasImage = false;
			return;
		}

		var normal = trace.Normal;
		var width = Math.Clamp( trace.Distance / ThrowRatio, 8f, MaxProjectionWidth ); // distance alone sizes it: no panel cap
		var height = width * 9f / 16f;

		// upright on a wall; on a floor or ceiling the picture's top points along the beam
		var up = MathF.Abs( normal.z ) < 0.7f ? Vector3.Up : dir;
		up = (up - normal * Vector3.Dot( up, normal )).Normal;
		var imageRotation = Rotation.LookAt( normal, up );

		// lens shift: the picture's bottom edge on the beam (its top edge when hung from the ceiling), on walls only
		var shift = MathF.Abs( normal.z ) < 0.7f ? (CeilingMounted ? -height / 2f : height / 2f) : 0f;

		_imagePosition = trace.HitPosition + normal * 0.6f + imageRotation.Up * shift;
		_imageRotation = imageRotation;
		_imageWidth = width;
		_hasImage = true;
	}

	void SetGlow( bool on )
	{
		if ( !on )
		{
			if ( _glowObject.IsValid() && _glowObject.Enabled ) _glowObject.Enabled = false;
			return;
		}

		if ( !_glowObject.IsValid() )
		{
			var go = Scene.CreateObject( false );
			go.Name = "Lens glow";
			go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			go.NetworkMode = NetworkMode.Never;
			go.SetParent( GameObject, false );
			go.LocalPosition = ScreenCenter;

			var glow = go.Components.Create<SpriteRenderer>();
			var texture = Texture.Load( LampFlare.GlowTexturePath, false );
			if ( texture is not null ) glow.Sprite = Sprite.FromTexture( texture );
			glow.Billboard = SpriteRenderer.BillboardMode.Always;
			glow.Additive = true;
			glow.Lighting = false;
			glow.Opaque = false;
			glow.Shadows = false;
			glow.Size = new Vector2( 7f, 7f );
			glow.Color = new Color( 0.9f, 0.92f, 1f, 1f ) * 0.8f;
			_glowObject = go;
		}

		if ( !_glowObject.Enabled ) _glowObject.Enabled = true;
	}

	// ---- the card and black ----

	static Texture Black
	{
		get
		{
			if ( _black is not null ) return _black;

			var bitmap = new Bitmap( 16, 9 );
			bitmap.Clear( new Color( 0.012f, 0.012f, 0.016f ) );
			_black = bitmap.ToTexture( false );
			return _black;
		}
	}

	/// <summary>
	/// The card a TV that's on shows to people not watching: dark, in the Civic panel's type (Poppins), drawn once per
	/// change into a 640 x 360 texture.
	/// </summary>
	static Texture MakeCard( string headline, string title, string whose, Bitmap background = null )
	{
		const int w = 640, h = 360;
		var bitmap = new Bitmap( w, h );
		bitmap.Clear( new Color( 0.035f, 0.04f, 0.055f ) );

		if ( background is not null )
		{
			// the blurred preview (MediaTv.Preview.cs), darkened evenly over the whole card: one surface, no band
			// (2026-12-13: the lighter top and darker band below should be "all consistent, all one thing")
			bitmap.DrawBitmap( background, new Rect( 0, 0, w, h ) );
			bitmap.SetFill( new Color( 0.03f, 0.035f, 0.05f, 0.55f ) );
			bitmap.DrawRect( 0, 0, w, h );
		}

		DrawCentered( bitmap, whose, new Color( 0.62f, 0.66f, 0.74f ), 22, 400, 56 );
		DrawCentered( bitmap, headline, Color.White, 44, 600, 124 );
		if ( !string.IsNullOrWhiteSpace( title ) )
			DrawCentered( bitmap, title, new Color( 0.82f, 0.86f, 0.94f ), 26, 400, 196 );

		return bitmap.ToTexture( false );
	}

	/// <summary>One line centred at <paramref name="y"/> (its top), shortened with "..." to fit.</summary>
	static void DrawCentered( Bitmap bitmap, string text, Color color, float size, int weight, float y )
	{
		if ( string.IsNullOrEmpty( text ) ) return;

		var maxWidth = bitmap.Width - 48f;
		var scope = new TextRendering.Scope( text, color, size, "Poppins", weight );
		var measured = scope.Measure();
		while ( measured.x > maxWidth && text.Length > 4 )
		{
			text = text.Substring( 0, text.Length - 4 ).TrimEnd() + "...";
			scope = new TextRendering.Scope( text, color, size, "Poppins", weight );
			measured = scope.Measure();
		}

		// Center put the text right of centre (2026-12-10): measure and place from the left instead
		bitmap.DrawText( scope, new Rect( (bitmap.Width - measured.x) / 2f, y, measured.x + 2f, measured.y + 2f ), TextFlag.LeftTop );
	}
}
