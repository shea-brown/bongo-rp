using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Sandbox;

/// <summary>How a text screen draws its lines.</summary>
public enum TextScreenStyle
{
	/// <summary>Plain text in a font, floating on the surface, with an optional plate behind it.</summary>
	[Title( "Text" ), Icon( "text_fields" )]
	Text,

	/// <summary>Glowing dots in a dark panel, like a shop's LED sign; can scroll.</summary>
	[Title( "LED" ), Icon( "grid_on" )]
	Led,
}

/// <summary>Where each line sits across the sign.</summary>
public enum TextScreenAlign
{
	[Title( "Left" ), Icon( "format_align_left" )]
	Left,

	[Title( "Center" ), Icon( "format_align_center" )]
	Center,

	[Title( "Right" ), Icon( "format_align_right" )]
	Right,
}

/// <summary>
/// The fonts a text screen line can use: the families that ship with the engine (core/fonts) or with Sandbox
/// (Assets/fonts), in the weights that read well on a sign. Nothing is downloaded, so every client has them.
/// Signs in dupes and saves store these: add new ones at the end, never reorder or remove.
/// </summary>
public enum TextScreenFont
{
	[Title( "Poppins Bold" )] PoppinsBold,
	[Title( "Poppins" )] Poppins,
	[Title( "Poppins Black" )] PoppinsBlack,
	[Title( "Poppins Italic" )] PoppinsItalic,
	[Title( "Inter" )] Inter,
	[Title( "Inter Bold" )] InterBold,
	[Title( "Inter Black" )] InterBlack,
	[Title( "Roboto" )] Roboto,
	[Title( "Roboto Bold" )] RobotoBold,
	[Title( "Roboto Condensed Bold" )] RobotoCondensed,
	[Title( "Roboto Mono" )] RobotoMono,
	[Title( "Inconsolata (typewriter)" )] Inconsolata,
	[Title( "Pixel (at01)" )] Pixel,
}

/// <summary>One line of a text screen.</summary>
public sealed class TextScreenLine
{
	public string Text { get; set; } = "";
	public TextScreenFont Font { get; set; } = TextScreenFont.PoppinsBold;

	/// <summary>Height of the line in world units (Text style). LED lines take the sign's dot size instead.</summary>
	public float Size { get; set; } = 12f;

	/// <summary>Colour as RRGGBB hex.</summary>
	public string Color { get; set; } = "FFFFFF";

	/// <summary>0 = none, 1 = strong halo.</summary>
	public float Glow { get; set; }
}

/// <summary>
/// bongo.game: everything a text screen shows (docs/text-screens.md). The tool sends it to the host as JSON, the host
/// cleans it (<see cref="Clean"/>: lengths, ranges, the word filter) and puts it on <see cref="TextScreen.Spec"/>,
/// which is synced to everyone and saved with dupes and saves.
/// </summary>
public sealed class TextScreenSpec
{
	public const int MaxLines = 5;
	public const int MaxLineLength = 48;
	public const float MinSize = 3f;
	public const float MaxSize = 48f;
	public const float MinDotSize = 0.4f;
	public const float MaxDotSize = 4f;
	public const int MinLedWidth = 16;
	public const int MaxLedWidth = 160;
	public const float MaxScrollSpeed = 40f;

	public List<TextScreenLine> Lines { get; set; } = new();
	public TextScreenStyle Style { get; set; } = TextScreenStyle.Text;
	public TextScreenAlign Align { get; set; } = TextScreenAlign.Center;

	/// <summary>A plate behind the text (Text style), or a frame round the panel (LED style).</summary>
	public bool Backing { get; set; }

	/// <summary>The plate's colour, RRGGBBAA hex.</summary>
	public string BackingColor { get; set; } = "101014E6";

	/// <summary>LED: world units from one dot to the next.</summary>
	public float DotSize { get; set; } = 1.2f;

	/// <summary>LED: lines run right to left and wrap round.</summary>
	public bool Scroll { get; set; }

	/// <summary>LED: dots per second.</summary>
	public float ScrollSpeed { get; set; } = 12f;

	/// <summary>LED: how many dots wide a scrolling panel is (a still one fits its text).</summary>
	public int LedWidth { get; set; } = 64;

	/// <summary>Lines with something in them, in order.</summary>
	public IEnumerable<TextScreenLine> VisibleLines => Lines.Where( x => !string.IsNullOrWhiteSpace( x?.Text ) );

	public bool IsEmpty => !VisibleLines.Any();

	public string ToJson() => Json.Serialize( this );

	public static TextScreenSpec FromJson( string json )
	{
		if ( string.IsNullOrWhiteSpace( json ) )
			return new TextScreenSpec();

		try
		{
			return Json.Deserialize<TextScreenSpec>( json ) ?? new TextScreenSpec();
		}
		catch ( Exception )
		{
			return new TextScreenSpec();
		}
	}

	/// <summary>
	/// Host: the spec as it may be shown. Lines capped in count and length, control characters gone, numbers in
	/// range, colours valid, and any line the word filter refuses blanked. <paramref name="blocked"/> says whether
	/// the filter blanked anything.
	/// </summary>
	public static TextScreenSpec Clean( TextScreenSpec spec, out bool blocked )
	{
		blocked = false;
		spec ??= new TextScreenSpec();

		var clean = new TextScreenSpec
		{
			Style = Enum.IsDefined( spec.Style ) ? spec.Style : TextScreenStyle.Text,
			Align = Enum.IsDefined( spec.Align ) ? spec.Align : TextScreenAlign.Center,
			Backing = spec.Backing,
			BackingColor = CleanHex( spec.BackingColor, "101014E6", true ),
			DotSize = Clamp( spec.DotSize, MinDotSize, MaxDotSize, 1.2f ),
			Scroll = spec.Scroll,
			ScrollSpeed = Clamp( spec.ScrollSpeed, 1f, MaxScrollSpeed, 12f ),
			LedWidth = Math.Clamp( spec.LedWidth, MinLedWidth, MaxLedWidth ),
		};

		foreach ( var line in (spec.Lines ?? new()).Take( MaxLines ) )
		{
			var text = CleanText( line?.Text );
			if ( text.Length > 0 && TextScreens.IsBlocked( text ) )
			{
				blocked = true;
				text = "";
			}

			clean.Lines.Add( new TextScreenLine
			{
				Text = text,
				Font = line is not null && Enum.IsDefined( line.Font ) ? line.Font : TextScreenFont.PoppinsBold,
				Size = Clamp( line?.Size ?? 12f, MinSize, MaxSize, 12f ),
				Color = CleanHex( line?.Color, "FFFFFF", false ),
				Glow = Clamp( line?.Glow ?? 0f, 0f, 1f, 0f ),
			} );
		}

		// Trailing empty lines say nothing and only cost space
		while ( clean.Lines.Count > 0 && string.IsNullOrEmpty( clean.Lines[^1].Text ) )
			clean.Lines.RemoveAt( clean.Lines.Count - 1 );

		return clean;
	}

	/// <summary>Host: <see cref="Clean(TextScreenSpec, out bool)"/> on JSON, giving JSON.</summary>
	public static string Clean( string json, out bool blocked ) => Clean( FromJson( json ), out blocked ).ToJson();

	/// <summary>One line of plain text: no line breaks, tabs or other control characters, capped.</summary>
	public static string CleanText( string text )
	{
		if ( string.IsNullOrEmpty( text ) )
			return "";

		var sb = new StringBuilder( Math.Min( text.Length, MaxLineLength ) );
		foreach ( var c in text )
		{
			if ( sb.Length >= MaxLineLength ) break;

			// Control and format characters (bidi overrides, zero-width joiners) can't be seen and can hide words
			var category = char.GetUnicodeCategory( c );
			if ( char.IsControl( c ) || category is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator )
			{
				sb.Append( ' ' );
				continue;
			}

			// Lone surrogates break text layout
			if ( char.IsSurrogate( c ) ) continue;

			sb.Append( c );
		}

		return sb.ToString().TrimEnd();
	}

	static float Clamp( float value, float min, float max, float fallback ) =>
		float.IsFinite( value ) ? Math.Clamp( value, min, max ) : fallback;

	/// <summary>RRGGBB (or RRGGBBAA with <paramref name="alpha"/>) in upper case, or the fallback.</summary>
	static string CleanHex( string hex, string fallback, bool alpha )
	{
		hex = (hex ?? "").Trim().TrimStart( '#' ).ToUpperInvariant();
		if ( hex.Length == 6 && alpha ) hex += "FF";
		var length = alpha ? 8 : 6;
		if ( hex.Length != length || !hex.All( Uri.IsHexDigit ) ) return fallback;
		return hex;
	}

	public static string ToHex( Color color, bool alpha )
	{
		static int Byte( float v ) => (int)MathF.Round( Math.Clamp( float.IsFinite( v ) ? v : 0f, 0f, 1f ) * 255f );
		var hex = $"{Byte( color.r ):X2}{Byte( color.g ):X2}{Byte( color.b ):X2}";
		return alpha ? hex + $"{Byte( color.a ):X2}" : hex;
	}

	public static Color FromHex( string hex, Color fallback )
	{
		hex = (hex ?? "").Trim().TrimStart( '#' );
		if ( (hex.Length != 6 && hex.Length != 8) || !hex.All( Uri.IsHexDigit ) ) return fallback;

		float Part( int i ) => int.Parse( hex.Substring( i, 2 ), NumberStyles.HexNumber, CultureInfo.InvariantCulture ) / 255f;
		return new Color( Part( 0 ), Part( 2 ), Part( 4 ), hex.Length == 8 ? Part( 6 ) : 1f );
	}

	/// <summary>Font family, weight and italic for a font choice.</summary>
	public static (string Family, int Weight, bool Italic) FontOf( TextScreenFont font ) => font switch
	{
		TextScreenFont.Poppins => ("Poppins", 400, false),
		TextScreenFont.PoppinsBlack => ("Poppins", 900, false),
		TextScreenFont.PoppinsItalic => ("Poppins", 600, true),
		TextScreenFont.Inter => ("Inter", 400, false),
		TextScreenFont.InterBold => ("Inter", 700, false),
		TextScreenFont.InterBlack => ("Inter", 900, false),
		TextScreenFont.Roboto => ("Roboto", 400, false),
		TextScreenFont.RobotoBold => ("Roboto", 700, false),
		TextScreenFont.RobotoCondensed => ("Roboto Condensed", 700, false),
		TextScreenFont.RobotoMono => ("Roboto Mono", 500, false),
		TextScreenFont.Inconsolata => ("Inconsolata", 700, false),
		TextScreenFont.Pixel => (TextScreens.PixelFont, 400, false),
		_ => ("Poppins", 700, false),
	};
}
