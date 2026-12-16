using System;
using Sandbox;
using Sandbox.Rendering;

/// <summary>
/// The textures and materials the hydrant water draws with, all made here in code once per session and shared by
/// every fountain: nothing new to compile in the editor, nothing to ship. Round three (docs/world-react.md).
///
/// - <b>Jet:</b> a streaky white water texture for <see cref="LineRenderer"/> (u along the line, tiling; v across).
///   Across the width its opacity follows a round column's thickness (sqrt(1 - x^2)) with ragged edges, so a flat
///   ribbon turned to the camera reads as a solid round body of water: thick and white in the middle, thin at the
///   sides. Its normal map tilts left and right across the width like a cylinder's surface, so the line shader's
///   lighting shades one side and catches a highlight on the other; the streaks add glints that run with the flow.
/// - <b>Sheet:</b> the same with the streaks cut into separate strands, for the water falling back down.
/// - <b>Round:</b> the jet without the thickness profile, for the cylinder tube (<c>bongo.water_tube 1</c>), where
///   v runs round the tube.
/// - <b>Wet ground:</b> two multiply decals with ragged round edges: a dark glossy puddle and a lighter wet patch.
///
/// Static, so they survive Play restarts in the editor: after changing anything in this file, restart the editor.
/// </summary>
public sealed partial class HydrantFountain
{
	const string LineMaterialPath = "materials/default/default_line.vmat";
	const string LineShaderPath = "shaders/line.shader";

	const int StreakAlong = 256;
	const int StreakAcross = 64;

	static Material _jetMaterial;
	static Material _sheetMaterial;
	static Material _roundMaterial;
	static DecalDefinition _puddleDecal;
	static DecalDefinition _wetDecal;
	static bool _materialsFailed;

	enum StreakKind { Jet, Sheet, Round }

	static Material JetMaterial => Materials() ? _jetMaterial : null;
	static Material SheetMaterial => Materials() ? _sheetMaterial : null;
	static Material RoundMaterial => Materials() ? _roundMaterial : null;

	static bool Materials()
	{
		if ( _jetMaterial is not null )
			return true;

		if ( _materialsFailed )
			return false;

		var rma = SolidTexture( 40, 0, 255 ); // roughness about 0.15: wet and shiny, not a mirror

		_jetMaterial = LineMaterial( MakeStreaks( StreakKind.Jet, 11, out var jetNormal ), jetNormal, rma );
		_sheetMaterial = LineMaterial( MakeStreaks( StreakKind.Sheet, 23, out var sheetNormal ), sheetNormal, rma );
		_roundMaterial = LineMaterial( MakeStreaks( StreakKind.Round, 37, out var roundNormal ), roundNormal, rma );

		if ( _jetMaterial is null || _sheetMaterial is null || _roundMaterial is null )
		{
			_materialsFailed = true;
			_jetMaterial = null;
			Log.Warning( $"HydrantFountain: couldn't make a line material from {LineMaterialPath} or {LineShaderPath}, no water jet (particles only)" );
			return false;
		}

		return true;
	}

	/// <summary>A copy of the engine's own line material with our textures in it.</summary>
	static Material LineMaterial( Texture color, Texture normal, Texture rma )
	{
		Material material = null;
		var template = Material.Load( LineMaterialPath );
		if ( template is not null && template.IsValid && (template.ShaderName?.Contains( "line", StringComparison.OrdinalIgnoreCase ) ?? false) )
			material = template.CreateCopy();

		material ??= Material.FromShader( LineShaderPath );
		if ( material is null || !material.IsValid )
			return null;

		material.Set( "g_tColor", color );
		material.Set( "g_tNormal", normal );
		material.Set( "g_tRma", rma );
		return material;
	}

	static Texture SolidTexture( byte r, byte g, byte b )
	{
		var pixels = new byte[4 * 4 * 4];
		for ( var i = 0; i < pixels.Length; i += 4 )
		{
			pixels[i] = r;
			pixels[i + 1] = g;
			pixels[i + 2] = b;
			pixels[i + 3] = 255;
		}

		return Texture.Create( 4, 4 ).WithData( pixels ).Finish();
	}

	/// <summary>A streak texture and its normal map: x (u) along the flow, tiling; y (v) across.</summary>
	static Texture MakeStreaks( StreakKind kind, int seed, out Texture normalTexture )
	{
		const int w = StreakAlong;
		const int h = StreakAcross;

		var height = new float[w * h];
		for ( var y = 0; y < h; y++ )
		{
			var v = y / (h - 1f);
			for ( var x = 0; x < w; x++ )
			{
				var u = x / (float)w;
				height[y * w + x] = Noise( u, v, 3, 10, seed ) * 0.55f + Noise( u, v, 6, 22, seed + 1 ) * 0.3f + Noise( u, v, 12, 40, seed + 2 ) * 0.15f;
			}
		}

		var color = new byte[w * h * 4];
		var normal = new byte[w * h * 4];

		for ( var y = 0; y < h; y++ )
		{
			var across = (y + 0.5f) / h * 2f - 1f;
			for ( var x = 0; x < w; x++ )
			{
				var s = height[y * w + x];

				// a round column's thickness across the ribbon, its edges ragged along the flow
				var edge = 0.78f + 0.22f * Noise( x / (float)w, 0.5f, 5, 1, seed + 7 );
				var inside = MathF.Abs( across ) < edge;
				var thickness = kind == StreakKind.Round ? 1f : inside ? MathF.Sqrt( 1f - (across / edge) * (across / edge) ) : 0f;

				var alpha = kind switch
				{
					StreakKind.Sheet => thickness * Math.Clamp( (s - 0.38f) / 0.3f, 0f, 1f ),
					StreakKind.Round => Math.Clamp( 0.35f + 0.8f * s, 0f, 1f ),
					_ => MathF.Pow( thickness, 0.6f ) * MathF.Min( 1f, 0.45f + 0.75f * s ),
				};

				// aerated water is white; the denser streaks a little brighter
				var bright = MathF.Min( 1f, 0.72f + 0.4f * s * s );

				var i = (y * w + x) * 4;
				color[i] = (byte)(255f * bright * 0.93f);
				color[i + 1] = (byte)(255f * bright * 0.97f);
				color[i + 2] = (byte)(255f * bright);
				color[i + 3] = (byte)(255f * Math.Clamp( alpha, 0f, 1f ));

				// streak bumps, plus (on the ribbons) a cylinder's tilt across the width
				var dx = (height[y * w + (x + 1) % w] - height[y * w + (x + w - 1) % w]) * 4f;
				var dy = (height[Math.Min( y + 1, h - 1 ) * w + x] - height[Math.Max( y - 1, 0 ) * w + x]) * 4f;
				var nx = -dx;
				var ny = -dy + (kind != StreakKind.Round && inside ? across / edge * 0.75f : 0f);
				var length = nx * nx + ny * ny;
				if ( length > 0.95f )
				{
					var k = MathF.Sqrt( 0.95f / length );
					nx *= k;
					ny *= k;
				}

				var nz = MathF.Sqrt( MathF.Max( 0f, 1f - nx * nx - ny * ny ) );
				normal[i] = (byte)((nx * 0.5f + 0.5f) * 255f);
				normal[i + 1] = (byte)((ny * 0.5f + 0.5f) * 255f);
				normal[i + 2] = (byte)((nz * 0.5f + 0.5f) * 255f);
				normal[i + 3] = 255;
			}
		}

		normalTexture = Texture.Create( w, h ).WithMips().WithData( normal ).Finish();
		return Texture.Create( w, h ).WithMips().WithData( color ).Finish();
	}

	static DecalDefinition PuddleDecal => _puddleDecal ??= MakeWetDecal( 0.55f, 0.57f, 0.6f, 15, 51 );
	static DecalDefinition WetDecal => _wetDecal ??= MakeWetDecal( 0.74f, 0.75f, 0.77f, 70, 67 );

	/// <summary>
	/// A ragged round patch that darkens what it lands on (multiply) and makes it shiny (low roughness). White
	/// outside the patch as well as transparent, so it leaves the ground alone there whichever way the blend reads.
	/// </summary>
	static DecalDefinition MakeWetDecal( float r, float g, float b, byte roughness, int seed )
	{
		const int size = 128;
		var pixels = new byte[size * size * 4];

		for ( var y = 0; y < size; y++ )
		{
			for ( var x = 0; x < size; x++ )
			{
				var dx = (x + 0.5f) / size * 2f - 1f;
				var dy = (y + 0.5f) / size * 2f - 1f;
				var radius = MathF.Sqrt( dx * dx + dy * dy );
				var angle = (MathF.Atan2( dy, dx ) / MathF.PI + 1f) * 0.5f; // 0..1 round the patch

				// a ragged rim (water runs further one way than another) and a patchy inside
				var rim = 0.72f + 0.2f * Noise( angle, 0.5f, 7, 1, seed ) + 0.08f * Noise( angle, 0.5f, 19, 1, seed + 1 );
				var mask = Math.Clamp( (rim - radius) / 0.18f, 0f, 1f );
				mask *= 0.78f + 0.22f * Noise( x / (float)size, y / (float)size, 6, 6, seed + 2 );
				mask = mask * mask * (3f - 2f * mask);

				var i = (y * size + x) * 4;
				pixels[i] = (byte)(255f * (1f + (r - 1f) * mask));
				pixels[i + 1] = (byte)(255f * (1f + (g - 1f) * mask));
				pixels[i + 2] = (byte)(255f * (1f + (b - 1f) * mask));
				pixels[i + 3] = (byte)(255f * mask);
			}
		}

		return new DecalDefinition
		{
			ColorTexture = Texture.Create( size, size ).WithMips().WithData( pixels ).Finish(),
			RoughMetalOcclusionTexture = SolidTexture( roughness, 0, 255 ),
			BlendMode = DecalBlendMode.Multiply,
			// 1 x 1: Decal.Size multiplies these, so each decal's Size is its real size in inches (DEVELOPING.md)
			Width = 1,
			Height = 1,
		};
	}

	/// <summary>Value noise in 0..1: <paramref name="u"/> wraps every <paramref name="cellsU"/> cells, v doesn't.</summary>
	static float Noise( float u, float v, int cellsU, int cellsV, int seed )
	{
		var fu = u * cellsU;
		var fv = v * cellsV;
		var iu = (int)MathF.Floor( fu );
		var iv = (int)MathF.Floor( fv );
		var tu = fu - iu;
		var tv = fv - iv;
		tu = tu * tu * (3f - 2f * tu);
		tv = tv * tv * (3f - 2f * tv);

		var u0 = ((iu % cellsU) + cellsU) % cellsU;
		var u1 = (u0 + 1) % cellsU;
		var a = Hash01( u0, iv, seed );
		var b = Hash01( u1, iv, seed );
		var c = Hash01( u0, iv + 1, seed );
		var d = Hash01( u1, iv + 1, seed );

		var bottom = a + (b - a) * tu;
		var top = c + (d - c) * tu;
		return bottom + (top - bottom) * tv;
	}

	static float Hash01( int x, int y, int seed )
	{
		unchecked
		{
			var n = (uint)(x * 374761393 + y * 668265263 + seed * 1013904223);
			n = (n ^ (n >> 13)) * 1274126177u;
			n ^= n >> 16;
			return (n & 0xffff) / 65535f;
		}
	}
}
