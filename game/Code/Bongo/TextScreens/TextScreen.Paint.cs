using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;
using Sandbox.Rendering;

public sealed partial class TextScreen
{
	/// <summary>Texture pixels per world unit for text: aims for a 64 px font on the biggest line, within these.</summary>
	const float MinPixelsPerUnit = 2f;
	const float MaxPixelsPerUnit = 8f;
	const float TargetFontPixels = 64f;

	/// <summary>Largest text texture. RGBA8, so at most 2 MB, and most signs are a tenth of that.</summary>
	const int MaxTextWidth = 1024;
	const int MaxTextHeight = 512;

	/// <summary>LED: texture pixels per dot, and the widest LED texture.</summary>
	const int LedCell = 6;
	const int MaxLedPixels = 1024;

	/// <summary>LED rows per line: 7 for capitals, 2 for descenders, 1 gap. Plus one border row on top.</summary>
	const int LedRowsPerLine = 10;

	/// <summary>The dark glass between the dots, and an unlit dot.</summary>
	static readonly Color LedPanel = new( 0.012f, 0.012f, 0.016f, 1f );
	static readonly Color LedOffDot = new( 0.05f, 0.05f, 0.055f, 1f );

	/// <summary>One line, measured.</summary>
	sealed class LineLayout
	{
		public string Text;
		public bool HasText;
		public string Family;
		public int Weight;
		public bool Italic;
		public float Size;
		public Color Color;
		public float Glow;

		/// <summary>Text: world units. LED: dots.</summary>
		public float Width;
		public float Height;
	}

	/// <summary>Everything the picture and the collider need, worked out once per spec.</summary>
	sealed class Layout
	{
		public TextScreenStyle Style;
		public TextScreenAlign Align;
		public bool IsEmpty;
		public float MaxGlow;
		public float MaxSize;
		public List<LineLayout> Lines = new();

		/// <summary>World units, width (local Y) by height (local Z).</summary>
		public Vector2 Size;

		// Text
		public float PixelsPerUnit;
		public float Margin;
		public float GlowPad;
		public float ContentWidth;
		public bool Backing;
		public Color BackingColor;

		// LED
		public bool Scroll;
		public float ScrollSpeed;
		public int Cols;
		public int Rows;
		public int SourceWidth;
		public int Cell;
		public int FramePixels;
		public float DotSize;
		public int Gap;

		public static Layout For( TextScreenSpec spec )
		{
			var layout = new Layout
			{
				Style = spec.Style,
				Align = spec.Align,
				Backing = spec.Backing,
				BackingColor = TextScreenSpec.FromHex( spec.BackingColor, new Color( 0.06f, 0.06f, 0.08f, 0.9f ) ),
				Scroll = spec.Scroll,
				ScrollSpeed = spec.ScrollSpeed,
				DotSize = spec.DotSize,
			};

			var pixel = spec.Style == TextScreenStyle.Led;
			foreach ( var line in spec.Lines )
			{
				var (family, weight, italic) = pixel ? (TextScreens.PixelFont, 400, false) : TextScreenSpec.FontOf( line.Font );
				var text = line.Text ?? "";
				var entry = new LineLayout
				{
					Text = text,
					HasText = !string.IsNullOrWhiteSpace( text ),
					Family = family,
					Weight = weight,
					Italic = italic,
					Size = line.Size,
					Color = TextScreenSpec.FromHex( line.Color, Color.White ),
					Glow = line.Glow,
				};

				if ( pixel )
				{
					entry.Width = entry.HasText ? MathF.Ceiling( Measure( text, family, weight, TextScreens.PixelFontSize ).x ) : 0f;
					entry.Height = LedRowsPerLine;
				}
				else if ( entry.HasText )
				{
					// Measured at a fixed size and scaled: text layout is near enough linear in size
					const float reference = 64f;
					var measured = Measure( text, family, weight, reference );
					entry.Width = measured.x / reference * line.Size * (italic ? 1.05f : 1f);
					entry.Height = (measured.y > 0f ? measured.y / reference : 1.25f) * line.Size;
				}
				else
				{
					entry.Height = line.Size * 1.2f;
				}

				layout.Lines.Add( entry );
			}

			var visible = layout.Lines.Where( x => x.HasText ).ToList();
			layout.IsEmpty = visible.Count == 0;
			layout.MaxGlow = visible.Count > 0 ? visible.Max( x => x.Glow ) : 0f;
			layout.MaxSize = visible.Count > 0 ? visible.Max( x => x.Size ) : 12f;

			if ( pixel )
				layout.FitLed( spec );
			else
				layout.FitText();

			return layout;
		}

		void FitText()
		{
			ContentWidth = Lines.Count > 0 ? Lines.Max( x => x.Width ) : 0f;
			var contentHeight = Lines.Sum( x => x.Height );

			var pad = Backing ? MathF.Max( MaxSize * 0.35f, 1.5f ) : MathF.Max( MaxSize * 0.08f, 0.5f );
			GlowPad = MaxGlow > 0f ? MaxSize * (0.25f + 0.5f * MaxGlow) : 0f;
			Margin = pad + GlowPad;

			Size = new Vector2( MathF.Max( ContentWidth, 1f ) + Margin * 2f, MathF.Max( contentHeight, 1f ) + Margin * 2f );

			var ppu = Math.Clamp( TargetFontPixels / MathF.Max( MaxSize, 1f ), MinPixelsPerUnit, MaxPixelsPerUnit );
			ppu = MathF.Min( ppu, MathF.Min( MaxTextWidth / Size.x, MaxTextHeight / Size.y ) );
			PixelsPerUnit = MathF.Max( ppu, 0.25f );
		}

		void FitLed( TextScreenSpec spec )
		{
			var widest = Lines.Count > 0 ? (int)Lines.Max( x => x.Width ) : 0;
			SourceWidth = Math.Max( widest + 1, 1 );
			Rows = Math.Max( Lines.Count, 1 ) * LedRowsPerLine + 1;
			Cols = Scroll ? spec.LedWidth : widest + 4;
			Cols = Math.Clamp( Cols, 8, TextScreenSpec.MaxLedWidth );
			Gap = Math.Max( Cols / 2, 8 );

			Cell = Math.Clamp( MaxLedPixels / Math.Max( Cols, 1 ), 2, LedCell );
			var frameDots = Backing ? 1.5f : 0f;
			FramePixels = (int)MathF.Round( frameDots * Cell );

			Size = new Vector2( (Cols + frameDots * 2f) * DotSize, (Rows + frameDots * 2f) * DotSize );
		}

		/// <summary>Where a line starts across the content, for its alignment.</summary>
		public float LineX( LineLayout line, float contentLeft, float contentWidth ) => Align switch
		{
			TextScreenAlign.Left => contentLeft,
			TextScreenAlign.Right => contentLeft + contentWidth - line.Width,
			_ => contentLeft + (contentWidth - line.Width) * 0.5f,
		};
	}

	/// <summary>
	/// Text size in pixels at <paramref name="pixels"/>. A dedicated server has no picture to draw and may have no
	/// fonts, so it guesses: the collider is only something to aim at.
	/// </summary>
	static Vector2 Measure( string text, string family, int weight, float pixels )
	{
		if ( string.IsNullOrEmpty( text ) )
			return new Vector2( 0f, pixels * 1.25f );

		if ( !Application.IsDedicatedServer )
		{
			try
			{
				var size = new TextRendering.Scope( text, Color.White, pixels, family, weight ).Measure();
				if ( size.x > 0f && float.IsFinite( size.x ) )
					return size;
			}
			catch ( Exception )
			{
				// fall through to the guess
			}
		}

		var advance = family is "Roboto Mono" or "Inconsolata" ? 0.6f : family == TextScreens.PixelFont ? 0.375f : 0.56f;
		return new Vector2( text.Length * pixels * advance, pixels * 1.25f );
	}

	static Texture MakeTarget( int width, int height, ImageFormat format )
	{
		return Texture.CreateRenderTarget()
			.WithSize( Math.Max( width, 4 ), Math.Max( height, 4 ) )
			.WithFormat( format )
			.WithInitialColor( Color.Transparent )
			.Create();
	}

	// ---- text ----

	void PaintText( Layout layout )
	{
		var ppu = layout.PixelsPerUnit;
		var width = (int)MathF.Ceiling( layout.Size.x * ppu );
		var height = (int)MathF.Ceiling( layout.Size.y * ppu );

		// Cleared to the text's own colour at zero alpha, so the anti-aliased edges don't darken towards black
		var edge = layout.Lines.FirstOrDefault( x => x.HasText )?.Color ?? Color.White;

		_mainTexture = MakeTarget( width, height, ImageFormat.RGBA8888 );
		using ( var paint = Painter.Begin( _mainTexture ) )
		{
			paint.Clear( edge.WithAlpha( 0f ) );

			if ( layout.Backing )
			{
				var inset = layout.GlowPad * ppu;
				var radius = MathF.Min( layout.MaxSize * 0.3f * ppu, 32f );
				paint.Fill = layout.BackingColor;
				paint.Rect( new Rect( inset, inset, width - inset * 2f, height - inset * 2f ), radius );
			}

			DrawLines( paint, layout, ppu, false );
		}

		_main.Sprite = Sprite.FromTexture( _mainTexture );
		_main.Size = layout.Size;
		_main.Opaque = false;
		_main.IsSorted = true;
		_main.Lighting = layout.MaxGlow <= 0f;
		_main.Enabled = true;

		if ( layout.MaxGlow <= 0f )
		{
			_glow.Enabled = false;
			return;
		}

		// The halo: a half-size copy with a wide blurred shadow, added on behind the text
		var glowPpu = ppu * 0.5f;
		_glowTexture = MakeTarget( (int)MathF.Ceiling( layout.Size.x * glowPpu ), (int)MathF.Ceiling( layout.Size.y * glowPpu ), ImageFormat.RGBA8888 );
		using ( var paint = Painter.Begin( _glowTexture ) )
		{
			paint.Clear( Color.Transparent );
			DrawLines( paint, layout, glowPpu, true );
		}

		_glow.GameObject.LocalPosition = new Vector3( -0.15f, 0f, 0f );
		_glow.Sprite = Sprite.FromTexture( _glowTexture );
		_glow.Size = layout.Size;
		_glow.Lighting = false;
		_glow.Enabled = true;
	}

	static void DrawLines( Painter paint, Layout layout, float ppu, bool glow )
	{
		var y = layout.Margin;
		foreach ( var line in layout.Lines )
		{
			if ( line.HasText && (!glow || line.Glow > 0f) )
			{
				var pixels = line.Size * ppu;
				var x = layout.LineX( line, layout.Margin, layout.ContentWidth );

				var style = new TextStyle( line.Family, pixels, glow ? line.Color.WithAlpha( line.Glow ) : line.Color )
				{
					FontWeight = line.Weight,
					Italic = line.Italic,
					Alignment = TextFlag.LeftTop | TextFlag.SingleLine,
				};

				if ( glow )
					style = style.WithShadow( line.Color.WithAlpha( MathF.Min( 1f, 0.45f + line.Glow * 0.55f ) ), pixels * (0.15f + 0.45f * line.Glow), Vector2.Zero );

				paint.TextStyle = style;
				paint.Text( line.Text, new Rect( x * ppu, y * ppu, (line.Width * 1.25f + line.Size) * ppu, line.Height * 1.5f * ppu ) );
			}

			y += line.Height;
		}
	}

	// ---- LED ----

	void PaintLed( Layout layout )
	{
		// Every line's text once, one pixel per dot, left aligned in its band; frames are cut from it
		_ledSource = MakeTarget( layout.SourceWidth, layout.Rows, ImageFormat.RGBA16161616F );
		using ( var paint = Painter.Begin( _ledSource ) )
		{
			paint.Clear( Color.Transparent );

			for ( var i = 0; i < layout.Lines.Count; i++ )
			{
				var line = layout.Lines[i];
				if ( !line.HasText ) continue;

				// HDR, so lit dots bloom; glow makes them brighter still
				var lit = (line.Color * (1.25f + line.Glow * 2.5f)).WithAlpha( 1f );
				paint.TextStyle = new TextStyle( TextScreens.PixelFont, TextScreens.PixelFontSize, lit ) { Alignment = TextFlag.LeftTop | TextFlag.SingleLine };

				// Caps on whole rows: at01's caps start 4.375 px below the text's top, as on the toolgun's screen
				var top = 1 + i * LedRowsPerLine - TextScreens.PixelCapTop;
				using ( paint.Scope() )
				{
					paint.Translate( 0f, top - MathF.Floor( top ) );
					paint.Text( line.Text, new Rect( 0f, MathF.Floor( top ), layout.SourceWidth + 16f, TextScreens.PixelFontSize * 1.5f ) );
				}
			}
		}

		_ledFrame = MakeTarget( layout.Cols, layout.Rows, ImageFormat.RGBA16161616F );
		_ledMask = MakeLedMask( layout.Cols, layout.Rows, layout.Cell );
		_mainTexture = MakeTarget( layout.Cols * layout.Cell + layout.FramePixels * 2, layout.Rows * layout.Cell + layout.FramePixels * 2, ImageFormat.RGBA16161616F );

		_ledStep = int.MinValue;
		var step = layout.Scroll ? ScrollStep( layout ) : 0;
		PaintLedFrame( layout, step );
		_ledStep = step;

		// Translucent like the text style, though the panel is solid: an opaque sprite ignores the fade near the draw distance
		_main.Sprite = Sprite.FromTexture( _mainTexture );
		_main.Size = layout.Size;
		_main.Opaque = false;
		_main.IsSorted = true;
		_main.Lighting = false;
		_main.Enabled = true;

		// A soft glow: the dot-per-pixel frame, stretched with bilinear filtering and added on just in front
		_glow.GameObject.LocalPosition = new Vector3( 0.08f, 0f, 0f );
		_glow.Sprite = Sprite.FromTexture( _ledFrame );
		_glow.Size = new Vector2( layout.Cols * layout.DotSize, layout.Rows * layout.DotSize );
		_glow.Lighting = false;
		_glow.Enabled = true;
	}

	static int ScrollStep( Layout layout ) => (int)MathF.Floor( RealTime.Now * layout.ScrollSpeed );

	/// <summary>Scrolling LED signs: repaint when the text has moved a whole dot, no more.</summary>
	void TickScroll()
	{
		if ( !_ledFrame.IsValid() || _layout is null )
			return;

		var step = ScrollStep( _layout );
		if ( step == _ledStep )
			return;

		_ledStep = step;
		PaintLedFrame( _layout, step );
	}

	/// <summary>Cut this frame's lines from the source into the dot-per-pixel frame, then draw the panel from it.</summary>
	void PaintLedFrame( Layout layout, int step )
	{
		using ( var paint = Painter.Begin( _ledFrame ) )
		{
			paint.Clear( Color.Transparent );

			for ( var i = 0; i < layout.Lines.Count; i++ )
			{
				var line = layout.Lines[i];
				if ( !line.HasText ) continue;

				var width = (int)line.Width;
				using ( paint.Scope() )
				{
					// This line's band, inside the one-dot border: the source holds every line, the clip picks one
					paint.Clip( new Rect( 1f, i * LedRowsPerLine, layout.Cols - 2f, LedRowsPerLine + 1f ) );

					if ( layout.Scroll )
					{
						// Enters on the right, leaves on the left, and comes round again after a gap
						var period = width + layout.Gap;
						var offset = ((step % period) + period) % period;
						var x = layout.Cols - 1 - offset;
						while ( x > 1 - width ) x -= period;
						for ( ; x < layout.Cols - 1; x += period )
							paint.Texture( _ledSource, new Rect( x, 0f, layout.SourceWidth, layout.Rows ), Color.White, FilterMode.Point );
					}
					else
					{
						var x = MathF.Round( layout.LineX( line, 2f, layout.Cols - 4f ) );
						paint.Texture( _ledSource, new Rect( x, 0f, layout.SourceWidth, layout.Rows ), Color.White, FilterMode.Point );
					}
				}
			}
		}

		using ( var paint = Painter.Begin( _mainTexture ) )
		{
			paint.Clear( layout.Backing ? layout.BackingColor.WithAlpha( 1f ) : LedPanel );

			var grid = new Rect( layout.FramePixels, layout.FramePixels, layout.Cols * layout.Cell, layout.Rows * layout.Cell );

			// Unlit dots everywhere, the lit ones as squares over them, then the glass with round holes on top
			paint.Fill = LedOffDot;
			paint.Rect( grid, 0f );
			paint.Texture( _ledFrame, grid, Color.White, FilterMode.Point );
			paint.Texture( _ledMask, grid, Color.White, FilterMode.Point );
		}
	}

	/// <summary>The panel's glass: opaque, with a round hole for every dot. Made once per sign on the CPU.</summary>
	static Texture MakeLedMask( int cols, int rows, int cell )
	{
		var width = cols * cell;
		var height = rows * cell;

		// One cell's coverage, repeated
		var coverage = new byte[cell * cell];
		var radius = cell * 0.4f;
		var center = cell * 0.5f;
		for ( var y = 0; y < cell; y++ )
		{
			for ( var x = 0; x < cell; x++ )
			{
				var dx = x + 0.5f - center;
				var dy = y + 0.5f - center;
				var d = MathF.Sqrt( dx * dx + dy * dy );
				coverage[y * cell + x] = (byte)(Math.Clamp( d - radius + 0.5f, 0f, 1f ) * 255f);
			}
		}

		var r = (byte)(LedPanel.r * 255f);
		var g = (byte)(LedPanel.g * 255f);
		var b = (byte)(LedPanel.b * 255f);

		var pixels = new byte[width * height * 4];
		for ( var y = 0; y < height; y++ )
		{
			var row = (y % cell) * cell;
			for ( var x = 0; x < width; x++ )
			{
				var i = (y * width + x) * 4;
				pixels[i] = r;
				pixels[i + 1] = g;
				pixels[i + 2] = b;
				pixels[i + 3] = coverage[row + x % cell];
			}
		}

		var texture = Texture.Create( width, height ).WithDynamicUsage().Finish();
		texture.Update( pixels, 0, 0, width, height );
		return texture;
	}
}
