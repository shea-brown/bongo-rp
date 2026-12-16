/// <summary>
/// The visible glow of a car lamp: a camera-facing additive sprite at the lens, so you can see the lamp itself and
/// not just what it lights. Brightest seen head-on, still clear at 45-60 degrees, dimmer from the side; beyond
/// <see cref="GrowDistance"/> it keeps its size on screen so a lamp still reads far away.
///
/// Local to each machine: the sprite lives on a child object that is neither saved nor networked, made by whoever
/// owns the flare (<see cref="CarLamps"/>, <see cref="EmergencyLights"/>) on start and destroyed with it. Not made
/// on a dedicated server, which draws nothing.
/// </summary>
public sealed class LampFlare
{
	/// <summary>Round soft glow with a hot core, from the engine's core textures.</summary>
	public const string GlowTexturePath = "textures/particles/flares/particle_flare_4b.vtex";

	/// <summary>Wide horizontal streak, from the engine's core textures.</summary>
	public const string StreakTexturePath = "textures/particles/flares/particle_flare_2.vtex";

	private readonly GameObject _object;
	private readonly SpriteRenderer _sprite;
	private readonly GameObject _parent;

	/// <summary>Which way the lamp shines, in the parent's space.</summary>
	public Vector3 LocalFacing { get; set; }

	/// <summary>Width and height at full brightness, world units at the parent's scale of one.</summary>
	public float Size { get; set; }

	/// <summary>How much of the glow is left seen side-on: a little for a lamp set into the body, more for a light bar.</summary>
	public float SideVisibility { get; set; } = 0.25f;

	/// <summary>
	/// Beyond this distance the flare grows with distance, keeping its size on screen.
	/// </summary>
	public float GrowDistance { get; set; } = 900f;

	private LampFlare( GameObject parent, GameObject obj, SpriteRenderer sprite )
	{
		_parent = parent;
		_object = obj;
		_sprite = sprite;
	}

	/// <summary>
	/// A flare at <paramref name="localPosition"/> in <paramref name="parent"/>'s space, off until <see cref="Update"/>
	/// lights it. Null on a dedicated server.
	/// </summary>
	public static LampFlare Create( GameObject parent, string name, Vector3 localPosition, Vector3 localFacing, float size, string texturePath = GlowTexturePath )
	{
		if ( Application.IsDedicatedServer || !parent.IsValid() ) return null;

		var obj = parent.Scene.CreateObject( false );
		obj.Name = name;
		obj.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		obj.NetworkMode = NetworkMode.Never;
		obj.SetParent( parent, false );
		obj.LocalPosition = localPosition;
		obj.LocalRotation = Rotation.Identity;

		var sprite = obj.Components.Create<SpriteRenderer>();
		sprite.Sprite = Sprite.FromTexture( LoadTexture( texturePath ) );
		sprite.Additive = true;
		sprite.Lighting = false;
		sprite.Shadows = false;
		sprite.Opaque = false;
		sprite.IsSorted = true;
		sprite.DepthFeather = 2f;
		sprite.Billboard = SpriteRenderer.BillboardMode.Always;
		sprite.Size = new Vector2( size, size );
		sprite.Color = Color.Black;
		sprite.Enabled = false;

		obj.Enabled = true;

		return new LampFlare( parent, obj, sprite )
		{
			LocalFacing = localFacing.Normal,
			Size = size,
		};
	}

	/// <summary>
	/// Light the flare. <paramref name="brightness"/> is the additive colour multiplier (0 is off; well above 1 so it
	/// blooms, the way a lamp outshines everything round it); <paramref name="sizeScale"/> grows it (a brake light, a
	/// high beam). Call every frame.
	/// </summary>
	public void Update( Color color, float brightness, float sizeScale = 1f )
	{
		if ( !_sprite.IsValid() ) return;

		var camera = _object.Scene.Camera;
		if ( brightness <= 0.001f || !camera.IsValid() )
		{
			_sprite.Enabled = false;
			return;
		}

		var position = _object.WorldPosition;
		var toCamera = camera.WorldPosition - position;
		var distance = toCamera.Length;
		var facing = _parent.WorldRotation * LocalFacing;
		var view = ViewFactor( distance > 0.01f ? facing.Dot( toCamera / distance ) : 1f );

		var lit = brightness * view;
		if ( lit <= 0.005f )
		{
			_sprite.Enabled = false;
			return;
		}

		// a fixed size up close, then growing with distance so it holds its size on screen and still reads far away
		var scale = MathF.Max( MathF.Abs( _parent.WorldScale.z ), 0.001f );
		var size = Size * scale * sizeScale * (0.6f + 0.4f * view) * MathF.Max( 1f, distance / MathF.Max( GrowDistance, 1f ) );

		_sprite.Enabled = true;
		_sprite.Size = new Vector2( size, size );
		_sprite.Color = (color * lit).WithAlpha( 1f );
	}

	/// <summary>
	/// How much of the glow shows from a view <paramref name="dot"/> off the lamp's axis (1 head-on, 0 side-on):
	/// most of it out to 45-60 degrees, <see cref="SideVisibility"/> from the side, fading out behind the lamp.
	/// </summary>
	private float ViewFactor( float dot )
	{
		if ( dot >= 0f )
			return SideVisibility + (1f - SideVisibility) * MathF.Pow( dot, 0.6f );

		return SideVisibility * (1f + dot / 0.35f).Clamp( 0f, 1f );
	}

	public void Destroy()
	{
		if ( _object.IsValid() )
			_object.Destroy();
	}

	private static readonly Dictionary<string, Texture> _textures = new();

	/// <summary>The engine's flare texture, or a soft round glow made here if it can't be loaded.</summary>
	private static Texture LoadTexture( string path )
	{
		if ( _textures.TryGetValue( path, out var cached ) && cached.IsValid() )
			return cached;

		var texture = Texture.Load( path, false );
		if ( texture is null || !texture.IsValid() || texture.IsError )
			texture = RadialGlow();

		_textures[path] = texture;
		return texture;
	}

	private static Texture _radial;

	private static Texture RadialGlow()
	{
		if ( _radial.IsValid() ) return _radial;

		const int size = 64;
		var pixels = new byte[size * size * 4];
		for ( var y = 0; y < size; y++ )
		{
			for ( var x = 0; x < size; x++ )
			{
				var dx = (x + 0.5f) / size * 2f - 1f;
				var dy = (y + 0.5f) / size * 2f - 1f;
				var r = MathF.Sqrt( dx * dx + dy * dy );

				// a hot core and a soft halo, black at the edge so additive blending leaves no square
				var core = MathF.Max( 0f, 1f - r * 4f );
				var halo = MathF.Pow( MathF.Max( 0f, 1f - r ), 2.5f );
				var v = (byte)(MathF.Min( 1f, core + halo * 0.6f ) * 255f);

				var i = (y * size + x) * 4;
				pixels[i] = v;
				pixels[i + 1] = v;
				pixels[i + 2] = v;
				pixels[i + 3] = v;
			}
		}

		_radial = Texture.Create( size, size ).WithDynamicUsage().Finish();
		_radial.Update( pixels, 0, 0, size, size );
		return _radial;
	}
}
