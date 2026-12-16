using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// Turns Rockford's brown grass ground green (2026-12-09: "on the outskirts of the map especially, the grass is a
/// bit brown, even though the trees are all green. I'm almost contemplating replacing this brown, dead-looking grass with
/// green grass pretty much everywhere").
///
/// The brown is the map's own texture: <c>textures/nature/ground_grass03.png</c>, the grass layer of the two big blend
/// materials (verges, outskirts, the south-east field, the beach) and of the flat <c>ground_grass03</c> patches. Its
/// compiler-measured average is linear (0.143, 0.122, 0.073), about sRGB #6A624E: more red than green. The lawns'
/// <c>ajacks_grass01</c> is already green (#455235) and gets only a light touch from the same transform.
///
/// On each map load, client-side, every grass material's grass-layer colour texture is rebuilt once per process from the
/// original (<see cref="Transform"/>: browns and yellows pulled round to green, detail and brightness kept) and set on the
/// material; the dirt and sand layers aren't touched. Meshes painted with them are switched off and on a tick later, as
/// <see cref="TreeCardEdgeFix"/> found the built meshes otherwise keep drawing the old texture. <c>bongo.greengrass 0</c>
/// puts the originals back. The 3D grass (<see cref="MapGrass"/>) takes its blade colour from whichever texture is on
/// the ground (<see cref="BladePalette"/>).
///
/// Meant to be baked later (docs/grass.md, "Baking the recolour"): <c>bongo.greengrass_export</c> writes the results as
/// PNGs, the editor makes them textures shipped with bongo.game, and one line in <see cref="Baked"/> per texture swaps the
/// shipped one in instead of generating it. The material lookup stays the same.
/// </summary>
public sealed class GrassGroundColour : GameObjectSystem<GrassGroundColour>
{
	[ConVar( "bongo.greengrass", ConVarFlags.Saved, Help = "Recolour the map's brown grass ground green: 1 on (default), 0 the map's own colours." )]
	public static int Enabled { get; set; } = 1;

	// The transform's knobs, one place (Transform below). Console values for tuning live; once approved, copy them here
	// as the defaults. Not saved, so a stray tweak doesn't outlive the session.

	[ConVar( "bongo.greengrass_hue", Help = "Recolour: the hue, in degrees, that grass is pulled toward (100 = a slightly yellow green)." )]
	public static float TargetHue { get; set; } = 100f;

	[ConVar( "bongo.greengrass_huekeep", Help = "Recolour: how much of each pixel's own hue difference from the target is kept, 0 to 1 (variation)." )]
	public static float HueKeep { get; set; } = 0.25f;

	[ConVar( "bongo.greengrass_sat", Help = "Recolour: saturation multiplier." )]
	public static float SaturationScale { get; set; } = 1.45f;

	[ConVar( "bongo.greengrass_satmin", Help = "Recolour: least saturation a coloured pixel ends with (brings dull browns up to a living green)." )]
	public static float SaturationMin { get; set; } = 0.42f;

	[ConVar( "bongo.greengrass_satmax", Help = "Recolour: most saturation, so nothing turns neon." )]
	public static float SaturationMax { get; set; } = 0.62f;

	[ConVar( "bongo.greengrass_bright", Help = "Recolour: brightness multiplier on each pixel's original luminance (1 keeps it)." )]
	public static float Brightness { get; set; } = 1.0f;

	/// <summary>Below this saturation a pixel is grey (stones, specks) and keeps its colour; full effect above the second.</summary>
	const float GreyBelow = 0.06f;
	const float ColouredAbove = 0.22f;

	/// <summary>
	/// Hues (degrees) the transform acts on: reds, oranges, yellows and greens. Blues and purples, if a texture has any,
	/// are left alone.
	/// </summary>
	const float HueActsUpTo = 170f;

	/// <summary>
	/// A grass material of the map, the source image of its grass layer (for names, logs and the blades' colour), and how
	/// strongly that texture is recoloured (1 full, 0.5 halfway: the lawns' texture is green already).
	/// </summary>
	readonly record struct GroundMaterial( string Path, string TextureStem, float Strength = 1f );

	/// <summary>
	/// The materials (Rockford's, from its own package) and the source image of their grass layer, read from the compiled
	/// materials in the map's package (2026-12-09). The slot recoloured is picked from the material's shader and grass
	/// layer (<see cref="MapGrass.ColourSlotFor"/>): <c>g_tColor</c> on the complex ones, <c>g_tColorA</c> or
	/// <c>g_tColorB</c> on the blendable ones, whichever layer is the grass, so a blend's dirt or sand is never touched.
	/// Picked, not found by name: the compiled materials' textures come back with an empty ResourcePath and ResourceName
	/// (seen live 2026-12-09), so matching them by name found nothing on any of the five.
	/// </summary>
	static readonly GroundMaterial[] Materials =
	{
		new( "materials/statua/nature/rockfordgrass1_noprop.vmat", "ground_grass03" ),
		new( "materials/statua/nature/rockfordgrass1.vmat", "ground_grass03" ),
		new( "materials/statua/nature/blendgrasssand01.vmat", "ground_grass03" ),
		new( "materials/nature/ground_grass03.vmat", "ground_grass03" ),
		new( "materials/ajacks/ajacks_grass01.vmat", "ajacks_grass01", 0.5f ),
	};

	/// <summary>
	/// Shipped replacements, by texture stem: once a recoloured texture is baked into bongo.game's own assets, add its
	/// path here (e.g. <c>["ground_grass03"] = "textures/bongo/grass/ground_grass03_green.png"</c>) and it's loaded
	/// instead of generated. Empty until then.
	/// </summary>
	static readonly Dictionary<string, string> Baked = new( StringComparer.OrdinalIgnoreCase )
	{
	};

	/// <summary>The colours of a grass texture, linear: its mean, and the means of its darker and lighter halves.</summary>
	public readonly record struct GroundPalette( Color Mean, Color Dark, Color Light );

	/// <summary>
	/// One source image and what was made of it (kept once per process, across map loads). Textures are told apart by
	/// object and, failing that, by a fingerprint of their pixels: they have no names to go by. The blendable materials
	/// share one compile of <c>ground_grass03</c> and the flat one has its own, so that image usually gives two records.
	/// </summary>
	sealed class Recoloured
	{
		public string Stem;
		public string Name;
		public float Strength = 1f;
		public int Width, Height;
		public long Fingerprint;

		/// <summary>The texture first found with these pixels, and every texture object seen with them since.</summary>
		public Texture Original;
		public readonly List<Texture> Originals = new();

		/// <summary>Materials using it (paths), so the blades take their colour from the most used one.</summary>
		public readonly HashSet<string> MaterialPaths = new( StringComparer.OrdinalIgnoreCase );

		public Texture Green;
		public string GreenKey;

		/// <summary>Every green texture made from this one (a material may still hold an older one after a retune), and their fingerprints.</summary>
		public readonly List<Texture> Made = new();
		public readonly HashSet<long> MadeFingerprints = new();

		public GroundPalette OriginalPalette;
		public GroundPalette GreenPalette;
	}

	static readonly List<Recoloured> Textures = new();

	/// <summary>The texture each material slot had before we touched it ("path|slot"), to put back with <c>bongo.greengrass 0</c>.</summary>
	static readonly Dictionary<string, Texture> SlotOriginals = new( StringComparer.OrdinalIgnoreCase );

	readonly HashSet<MapInstance> _seen = new();
	readonly List<MeshComponent> _reenable = new();
	string _appliedKey;
	RealTimeSince _sinceCheck;

	public GrassGroundColour( Scene scene ) : base( scene )
	{
		if ( Application.IsHeadless || Application.IsDedicatedServer || scene.IsEditor )
			return;

		Listen( Stage.StartUpdate, 0, Tick, "GrassGroundColour" );
	}

	/// <summary>What the transform is set to, so a change of any knob (or of on/off) rebuilds.</summary>
	static string CurrentKey => Enabled == 0
		? "off"
		: $"{TargetHue:0.###}|{HueKeep:0.###}|{SaturationScale:0.###}|{SaturationMin:0.###}|{SaturationMax:0.###}|{Brightness:0.###}";

	void Tick()
	{
		if ( _reenable.Count > 0 )
		{
			foreach ( var mesh in _reenable )
				if ( mesh.IsValid() ) mesh.Enabled = true;
			_reenable.Clear();
		}

		var newMap = false;
		var anyLoaded = false;
		foreach ( var map in Scene.GetAllComponents<MapInstance>() )
		{
			if ( !map.IsLoaded )
			{
				_seen.Remove( map );
				continue;
			}

			anyLoaded = true;
			if ( _seen.Add( map ) )
				newMap = true;
		}

		if ( !anyLoaded )
			return;

		if ( !newMap && (_sinceCheck < 0.5f || CurrentKey == _appliedKey) )
			return;

		_sinceCheck = 0;
		if ( Apply() )
			RebuildMeshes();
	}

	/// <summary>Put the right texture (green or original) on every grass material of the map. True if any changed.</summary>
	bool Apply()
	{
		var key = CurrentKey;
		var changed = 0;
		var onMap = 0;
		var done = 0;
		var missing = new List<string>();

		foreach ( var ground in Materials )
		{
			var material = Material.Load( ground.Path );
			// not on this map (a missing material can come back as the engine's error material)
			if ( material is null || !string.Equals( material.ResourcePath, ground.Path, StringComparison.OrdinalIgnoreCase ) )
				continue;

			onMap++;
			var slot = MapGrass.ColourSlotFor( ground.Path );
			var current = slot is null ? null : material.GetTexture( slot );
			if ( current is null || !current.IsValid() )
			{
				missing.Add( $"{ground.Path} ({slot ?? "no slot"})" );
				continue;
			}

			var source = SourceOf( current, ground, out var ours );
			if ( source is null )
			{
				missing.Add( $"{ground.Path} ({slot}: unreadable)" );
				continue;
			}

			var slotKey = $"{ground.Path}|{slot}";
			if ( !ours && !SlotOriginals.ContainsKey( slotKey ) )
				SlotOriginals[slotKey] = current;

			var original = SlotOriginals.TryGetValue( slotKey, out var o ) && o.IsValid() ? o : source.Original;
			var wanted = key == "off" ? original : GreenOf( source, key );
			if ( wanted is null || !wanted.IsValid() )
				wanted = original;

			if ( material.GetTexture( slot ) != wanted )
			{
				material.Set( slot, wanted );
				changed++;
			}

			done++;
		}

		_appliedKey = key;

		if ( missing.Count > 0 )
			Log.Warning( $"GrassGroundColour: no grass colour texture on {string.Join( ", ", missing )}; left as it is" );

		if ( onMap > 0 && changed > 0 )
		{
			var means = string.Join( ", ", Textures.Select( t => $"{t.Name} {Hex( t.OriginalPalette.Mean )} -> {(key == "off" ? "(off)" : Hex( t.GreenPalette.Mean ))}" ) );
			Log.Info( key == "off"
				? $"GrassGroundColour: map's own grass colours back on {done} of {onMap} materials ({means})"
				: $"GrassGroundColour: {done} of {onMap} grass materials recoloured green ({means})" );
		}

		return changed > 0;
	}

	/// <summary>
	/// The record for a slot's texture: the same object as one seen before, else the same pixels (an original seen through
	/// another object, or one of our greens), else a new one. <paramref name="ours"/> is true when the slot already holds a
	/// green we made.
	/// </summary>
	static Recoloured SourceOf( Texture current, GroundMaterial ground, out bool ours )
	{
		ours = false;
		foreach ( var r in Textures )
		{
			if ( r.Made.Contains( current ) )
			{
				ours = true;
				r.MaterialPaths.Add( ground.Path );
				return r;
			}

			if ( r.Originals.Contains( current ) )
			{
				r.MaterialPaths.Add( ground.Path );
				return r;
			}
		}

		var bitmap = current.GetBitmap( 0 );
		if ( bitmap is null )
			return null;

		var pixels = bitmap.GetPixels();
		var fingerprint = Fingerprint( pixels, bitmap.Width, bitmap.Height );

		foreach ( var r in Textures )
		{
			if ( r.MadeFingerprints.Contains( fingerprint ) )
			{
				ours = true;
				r.MaterialPaths.Add( ground.Path );
				return r;
			}

			if ( r.Fingerprint == fingerprint && string.Equals( r.Stem, ground.TextureStem, StringComparison.OrdinalIgnoreCase ) )
			{
				r.Originals.Add( current );
				r.MaterialPaths.Add( ground.Path );
				return r;
			}
		}

		var sameStem = Textures.Count( t => string.Equals( t.Stem, ground.TextureStem, StringComparison.OrdinalIgnoreCase ) );
		var record = new Recoloured
		{
			Stem = ground.TextureStem,
			Name = sameStem == 0 ? ground.TextureStem : $"{ground.TextureStem}_{sameStem + 1}",
			Strength = ground.Strength,
			Width = bitmap.Width,
			Height = bitmap.Height,
			Fingerprint = fingerprint,
			Original = current,
			OriginalPalette = PaletteOf( pixels ),
		};
		record.Originals.Add( current );
		record.MaterialPaths.Add( ground.Path );
		Textures.Add( record );
		return record;
	}

	/// <summary>The green texture for these settings, made (or loaded from <see cref="Baked"/>) on first use.</summary>
	static Texture GreenOf( Recoloured source, string key )
	{
		if ( source.Green is not null && source.Green.IsValid() && source.GreenKey == key )
			return source.Green;

		if ( Baked.TryGetValue( source.Stem, out var bakedPath ) )
		{
			var baked = Texture.Load( bakedPath );
			var bakedBitmap = baked is not null && baked.IsValid() ? baked.GetBitmap( 0 ) : null;
			if ( bakedBitmap is not null )
			{
				var bakedPixels = bakedBitmap.GetPixels();
				source.Green = baked;
				source.GreenKey = key;
				source.Made.Add( baked );
				source.MadeFingerprints.Add( Fingerprint( bakedPixels, bakedBitmap.Width, bakedBitmap.Height ) );
				source.GreenPalette = PaletteOf( bakedPixels );
				return baked;
			}

			Log.Warning( $"GrassGroundColour: baked texture {bakedPath} didn't load; generating {source.Name} instead" );
		}

		var bitmap = source.Original.GetBitmap( 0 );
		if ( bitmap is null )
			return null;

		var pixels = bitmap.GetPixels();
		for ( var i = 0; i < pixels.Length; i++ )
			pixels[i] = Transform( pixels[i], source.Strength );

		bitmap.SetPixels( pixels );
		source.GreenPalette = PaletteOf( pixels );
		source.MadeFingerprints.Add( Fingerprint( pixels, bitmap.Width, bitmap.Height ) );
		source.Green = bitmap.ToTexture( true );
		source.GreenKey = key;
		source.Made.Add( source.Green );
		return source.Green;
	}

	/// <summary>
	/// The recolour, per pixel, in the texture's own (sRGB) values. A pixel's hue is pulled toward
	/// <see cref="TargetHue"/>, keeping <see cref="HueKeep"/> of its own difference so the texture's variation survives;
	/// its saturation is scaled and kept between <see cref="SaturationMin"/> and <see cref="SaturationMax"/>; then it's
	/// rescaled to its original luminance (times <see cref="Brightness"/>), so detail and brightness don't change. Grey
	/// pixels and blue-purple ones are left alone, with a soft edge. Alpha is kept. <paramref name="strength"/> scales
	/// the whole effect (0 none, 1 full).
	/// </summary>
	public static Color Transform( Color c, float strength = 1f )
	{
		RgbToHsv( c.r, c.g, c.b, out var h, out var s, out var v );

		var weight = SmoothStep( (s - GreyBelow) / (ColouredAbove - GreyBelow) ) * Math.Clamp( strength, 0f, 1f );
		if ( h > HueActsUpTo && h < 345f )
			weight = 0f;
		else if ( h >= 345f )
			weight *= (h - 345f) / 15f;

		if ( weight <= 0f )
			return c;

		var target = TargetHue;
		var newHue = target + Wrap( h - target ) * HueKeep;
		var newSat = Math.Clamp( s * SaturationScale, SaturationMin, SaturationMax );

		h = h + Wrap( newHue - h ) * weight;
		s = s + (newSat - s) * weight;
		if ( h < 0f ) h += 360f;
		if ( h >= 360f ) h -= 360f;

		HsvToRgb( h, s, v, out var r, out var g, out var b );

		var before = Luma( c.r, c.g, c.b ) * (1f + (Brightness - 1f) * weight);
		var after = Luma( r, g, b );
		if ( after > 1e-4f )
		{
			var k = before / after;
			r *= k;
			g *= k;
			b *= k;
		}

		return new Color( Math.Clamp( r, 0f, 1f ), Math.Clamp( g, 0f, 1f ), Math.Clamp( b, 0f, 1f ), c.a );
	}

	/// <summary>
	/// The colours, linear, of the grass texture now on the ground for <paramref name="stem"/> (green or original), for the
	/// 3D blades: of the textures from that image, the one most materials use. False until the map's materials are read.
	/// </summary>
	public static bool BladePalette( string stem, out GroundPalette palette )
	{
		var r = Textures
			.Where( t => string.Equals( t.Stem, stem, StringComparison.OrdinalIgnoreCase ) )
			.OrderByDescending( t => t.MaterialPaths.Count )
			.FirstOrDefault();

		if ( r is null )
		{
			palette = default;
			return false;
		}

		palette = Enabled != 0 && r.Green is not null && r.Green.IsValid() ? r.GreenPalette : r.OriginalPalette;
		return true;
	}

	/// <summary>Version of the colours <see cref="BladePalette"/> gives, bumped whenever they may have changed.</summary>
	public static string ColourKey => $"{Enabled}|{CurrentKey}|{Textures.Count}|{Textures.Count( t => t.Green is not null )}";

	/// <summary>Switch every enabled mesh painted with a grass material off; <see cref="Tick"/> switches them on next tick.</summary>
	void RebuildMeshes()
	{
		var paths = new HashSet<string>( Materials.Select( m => m.Path ), StringComparer.OrdinalIgnoreCase );
		foreach ( var mesh in Scene.GetAllComponents<MeshComponent>() )
		{
			if ( !mesh.Enabled || mesh.Mesh is null ) continue;
			foreach ( var face in mesh.Mesh.FaceHandles )
			{
				var path = mesh.Mesh.GetFaceMaterial( face )?.ResourcePath;
				if ( path is null || !paths.Contains( path ) ) continue;
				mesh.Enabled = false;
				_reenable.Add( mesh );
				break;
			}
		}
	}

	[ConCmd( "bongo.greengrass_export", Help = "Dev: write each grass ground texture, original and recoloured, as PNGs under the game's data folder: bongo.greengrass_export [subfolder]" )]
	public static void Export( string folder = "greengrass" )
	{
		if ( Textures.Count == 0 )
		{
			Log.Info( "GrassGroundColour: nothing to export yet (load Rockford first)" );
			return;
		}

		folder = string.IsNullOrWhiteSpace( folder ) ? "greengrass" : folder.Trim().Trim( '/', '\\' );
		if ( !FileSystem.Data.DirectoryExists( folder ) )
			FileSystem.Data.CreateDirectory( folder );

		var key = CurrentKey == "off" ? $"{TargetHue:0.###}|{HueKeep:0.###}|{SaturationScale:0.###}|{SaturationMin:0.###}|{SaturationMax:0.###}|{Brightness:0.###}" : CurrentKey;
		var written = new List<string>();
		foreach ( var r in Textures )
		{
			var name = r.Name;
			var original = r.Original.GetBitmap( 0 );
			if ( original is not null )
			{
				FileSystem.Data.WriteAllBytes( $"{folder}/{name}_original.png", original.ToPng() );
				written.Add( $"{name}_original.png" );
			}

			var green = GreenOf( r, key );
			var bitmap = green?.GetBitmap( 0 );
			if ( bitmap is not null )
			{
				FileSystem.Data.WriteAllBytes( $"{folder}/{name}_green.png", bitmap.ToPng() );
				written.Add( $"{name}_green.png" );
			}
		}

		var settings = $"hue {TargetHue}, huekeep {HueKeep}, sat {SaturationScale}, satmin {SaturationMin}, satmax {SaturationMax}, bright {Brightness}";
		FileSystem.Data.WriteAllText( $"{folder}/settings.txt", settings + "\n" );
		Log.Info( $"GrassGroundColour: wrote {string.Join( ", ", written )} and settings.txt ({settings}) to {FileSystem.Data.GetFullPath( folder )}" );
	}

	[ConCmd( "bongo.greengrass_info", Help = "Print the grass ground textures found and their mean colours before and after the recolour." )]
	public static void PrintInfo()
	{
		if ( Textures.Count == 0 )
		{
			Log.Info( "GrassGroundColour: no grass textures read yet" );
			return;
		}

		foreach ( var r in Textures )
		{
			var mats = string.Join( ", ", r.MaterialPaths.Select( m => System.IO.Path.GetFileNameWithoutExtension( m ) ) );
			var before = r.OriginalPalette;
			var after = r.GreenPalette;
			Log.Info( $"GrassGroundColour: {r.Name} ({r.Width}x{r.Height}, on {mats}): mean {Hex( before.Mean )} (dark {Hex( before.Dark )}, light {Hex( before.Light )}) -> "
				+ (r.Green is null ? "not made" : $"{Hex( after.Mean )} (dark {Hex( after.Dark )}, light {Hex( after.Light )})") + $" (bongo.greengrass {Enabled})" );
		}
	}

	/// <summary>
	/// Mean colour of the pixels (every 4th) in linear light, and of the darker and lighter halves of them (split at the
	/// mean luminance), for the blades' roots, tips and tones.
	/// </summary>
	static GroundPalette PaletteOf( Color[] pixels )
	{
		if ( pixels is null || pixels.Length == 0 )
			return new GroundPalette( Color.Black, Color.Black, Color.Black );

		var n = (pixels.Length + 3) / 4;
		var lin = new Vector3[n];
		double lumaSum = 0;
		for ( var i = 0; i < n; i++ )
		{
			var p = pixels[i * 4];
			var v = new Vector3( ToLinear( p.r ), ToLinear( p.g ), ToLinear( p.b ) );
			lin[i] = v;
			lumaSum += Luma( v.x, v.y, v.z );
		}

		var split = (float)(lumaSum / n);
		Vector3 all = default, dark = default, light = default;
		int darkN = 0, lightN = 0;
		foreach ( var v in lin )
		{
			all += v;
			if ( Luma( v.x, v.y, v.z ) < split ) { dark += v; darkN++; }
			else { light += v; lightN++; }
		}

		static Color Of( Vector3 sum, int count ) => count == 0 ? Color.Black : new Color( sum.x / count, sum.y / count, sum.z / count );
		var mean = Of( all, n );
		return new GroundPalette( mean, darkN == 0 ? mean : Of( dark, darkN ), lightN == 0 ? mean : Of( light, lightN ) );
	}

	/// <summary>A fingerprint of a texture's pixels (size and a sparse sample), to tell textures apart without names.</summary>
	static long Fingerprint( Color[] pixels, int width, int height )
	{
		unchecked
		{
			var h = 1469598103934665603L;
			h = (h ^ width) * 1099511628211L;
			h = (h ^ height) * 1099511628211L;
			if ( pixels is null )
				return h;

			for ( var i = 0; i < pixels.Length; i += 61 )
			{
				var p = pixels[i];
				var packed = ((int)(p.r * 255f + 0.5f) << 16) | ((int)(p.g * 255f + 0.5f) << 8) | (int)(p.b * 255f + 0.5f);
				h = (h ^ packed) * 1099511628211L;
			}

			return h;
		}
	}

	/// <summary>A linear colour as sRGB hex, for the log.</summary>
	static string Hex( Color linear )
	{
		static int Byte( float v ) => (int)MathF.Round( Math.Clamp( ToGamma( v ), 0f, 1f ) * 255f );
		return $"#{Byte( linear.r ):X2}{Byte( linear.g ):X2}{Byte( linear.b ):X2}";
	}

	static float ToLinear( float c ) => c <= 0.04045f ? c / 12.92f : MathF.Pow( (c + 0.055f) / 1.055f, 2.4f );
	static float ToGamma( float c ) => c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow( c, 1f / 2.4f ) - 0.055f;

	static float Luma( float r, float g, float b ) => 0.2126f * r + 0.7152f * g + 0.0722f * b;

	/// <summary>An angle difference in degrees, wrapped to -180..180.</summary>
	static float Wrap( float d )
	{
		d %= 360f;
		if ( d > 180f ) d -= 360f;
		if ( d < -180f ) d += 360f;
		return d;
	}

	static float SmoothStep( float t )
	{
		t = Math.Clamp( t, 0f, 1f );
		return t * t * (3f - 2f * t);
	}

	static void RgbToHsv( float r, float g, float b, out float h, out float s, out float v )
	{
		var max = MathF.Max( r, MathF.Max( g, b ) );
		var min = MathF.Min( r, MathF.Min( g, b ) );
		var d = max - min;
		v = max;
		s = max <= 1e-6f ? 0f : d / max;

		if ( d <= 1e-6f )
		{
			h = 0f;
			return;
		}

		if ( max == r ) h = 60f * (((g - b) / d) % 6f);
		else if ( max == g ) h = 60f * ((b - r) / d + 2f);
		else h = 60f * ((r - g) / d + 4f);

		if ( h < 0f ) h += 360f;
	}

	static void HsvToRgb( float h, float s, float v, out float r, out float g, out float b )
	{
		var c = v * s;
		var x = c * (1f - MathF.Abs( (h / 60f) % 2f - 1f ));
		var m = v - c;
		(r, g, b) = (int)(h / 60f) switch
		{
			0 => (c, x, 0f),
			1 => (x, c, 0f),
			2 => (0f, c, x),
			3 => (0f, x, c),
			4 => (x, 0f, c),
			_ => (c, 0f, x),
		};

		r += m;
		g += m;
		b += m;
	}
}
