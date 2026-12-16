using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// bongo.game: the Text Screen tool (docs/text-screens.md). 2026-12-10: "signs that just literally render as
/// like text or like fonts ... you can choose different fonts". Click a surface to put up a sign, or click one of
/// yours to change it to the tool's settings; right click takes yours down; R copies a sign's settings into the
/// tool. Shift+click puts a new one up even over an existing sign.
///
/// The settings are the tool's own [Property] values (kept between sessions as cookies, with presets); a click
/// sends them to the host as one <see cref="TextScreenSpec"/>, which the host cleans and checks before anything
/// is made. The limits (<c>bongo.visitor.limit.textscreens</c>, the spawn rate) are <see cref="PropLimits"/>',
/// who may use it is <see cref="VisitorRules"/>' (<see cref="TextScreens.VisitorsMayUse"/>).
/// </summary>
[Icon( "text_fields" )]
[Title( "Text Screen" )]
[ClassName( "textscreen" )]
[Group( "#tool.group.building" )]
public sealed class TextScreenTool : ToolMode
{
	// ---- sign ----

	[Property, Title( "Style" ), Description( "Text floats on the surface in a font; LED is glowing dots in a dark panel." ), Group( "Sign" ), Order( 0 )]
	public TextScreenStyle Style { get; set; } = TextScreenStyle.Text;

	[Property, Title( "Alignment" ), Group( "Sign" ), Order( 0 )]
	public TextScreenAlign Align { get; set; } = TextScreenAlign.Center;

	[Property, Title( "Backing" ), Description( "A plate behind the text, or a frame round an LED panel." ), Group( "Sign" ), Order( 0 )]
	public bool Backing { get; set; }

	[Property, Title( "Backing Colour" ), Group( "Sign" ), Order( 0 ), ShowIf( nameof( Backing ), true )]
	public Color BackingColor { get; set; } = new Color( 0.06f, 0.06f, 0.08f, 0.9f );

	// ---- LED ----

	[Property, Title( "Dot Size" ), Description( "World units from one LED to the next. A line of text is 10 dots tall." ), Range( TextScreenSpec.MinDotSize, TextScreenSpec.MaxDotSize ), Step( 0.1f ), Group( "LED" ), Order( 1 ), ShowIf( nameof( Style ), TextScreenStyle.Led )]
	public float DotSize { get; set; } = 1.2f;

	[Property, Title( "Scroll" ), Description( "Lines run right to left and come round again." ), Group( "LED" ), Order( 1 ), ShowIf( nameof( Style ), TextScreenStyle.Led )]
	public bool Scroll { get; set; }

	[Property, Title( "Scroll Speed" ), Description( "Dots per second." ), Range( 1f, TextScreenSpec.MaxScrollSpeed ), Step( 1f ), Group( "LED" ), Order( 1 ), ShowIf( nameof( Style ), TextScreenStyle.Led )]
	public float ScrollSpeed { get; set; } = 12f;

	[Property, Title( "Panel Width" ), Description( "Dots across a scrolling panel. A still one fits its text." ), Range( TextScreenSpec.MinLedWidth, TextScreenSpec.MaxLedWidth ), Step( 1 ), Group( "LED" ), Order( 1 ), ShowIf( nameof( Style ), TextScreenStyle.Led )]
	public int LedWidth { get; set; } = 64;

	// ---- lines ----

	[Property, Title( "Text" ), Placeholder( "Your shop's name" ), Group( "Line 1" ), Order( 10 )]
	public string Line1Text { get; set; } = "Open";
	[Property, Title( "Font" ), Group( "Line 1" ), Order( 10 ), ShowIf( nameof( Style ), TextScreenStyle.Text )]
	public TextScreenFont Line1Font { get; set; } = TextScreenFont.PoppinsBold;
	[Property, Title( "Size" ), Range( TextScreenSpec.MinSize, TextScreenSpec.MaxSize ), Step( 0.5f ), Group( "Line 1" ), Order( 10 ), ShowIf( nameof( Style ), TextScreenStyle.Text )]
	public float Line1Size { get; set; } = 12f;
	[Property, Title( "Colour" ), Group( "Line 1" ), Order( 10 )]
	public Color Line1Color { get; set; } = Color.White;
	[Property, Title( "Glow" ), Range( 0f, 1f ), Step( 0.05f ), Group( "Line 1" ), Order( 10 )]
	public float Line1Glow { get; set; }

	[Property, Title( "Text" ), Group( "Line 2" ), Order( 11 )]
	public string Line2Text { get; set; } = "";
	[Property, Title( "Font" ), Group( "Line 2" ), Order( 11 ), ShowIf( nameof( Style ), TextScreenStyle.Text )]
	public TextScreenFont Line2Font { get; set; } = TextScreenFont.Poppins;
	[Property, Title( "Size" ), Range( TextScreenSpec.MinSize, TextScreenSpec.MaxSize ), Step( 0.5f ), Group( "Line 2" ), Order( 11 ), ShowIf( nameof( Style ), TextScreenStyle.Text )]
	public float Line2Size { get; set; } = 7f;
	[Property, Title( "Colour" ), Group( "Line 2" ), Order( 11 )]
	public Color Line2Color { get; set; } = Color.White;
	[Property, Title( "Glow" ), Range( 0f, 1f ), Step( 0.05f ), Group( "Line 2" ), Order( 11 )]
	public float Line2Glow { get; set; }

	[Property, Title( "Text" ), Group( "Line 3" ), Order( 12 )]
	public string Line3Text { get; set; } = "";
	[Property, Title( "Font" ), Group( "Line 3" ), Order( 12 ), ShowIf( nameof( Style ), TextScreenStyle.Text )]
	public TextScreenFont Line3Font { get; set; } = TextScreenFont.Poppins;
	[Property, Title( "Size" ), Range( TextScreenSpec.MinSize, TextScreenSpec.MaxSize ), Step( 0.5f ), Group( "Line 3" ), Order( 12 ), ShowIf( nameof( Style ), TextScreenStyle.Text )]
	public float Line3Size { get; set; } = 6f;
	[Property, Title( "Colour" ), Group( "Line 3" ), Order( 12 )]
	public Color Line3Color { get; set; } = Color.White;
	[Property, Title( "Glow" ), Range( 0f, 1f ), Step( 0.05f ), Group( "Line 3" ), Order( 12 )]
	public float Line3Glow { get; set; }

	[Property, Title( "Text" ), Group( "Line 4" ), Order( 13 )]
	public string Line4Text { get; set; } = "";
	[Property, Title( "Font" ), Group( "Line 4" ), Order( 13 ), ShowIf( nameof( Style ), TextScreenStyle.Text )]
	public TextScreenFont Line4Font { get; set; } = TextScreenFont.Poppins;
	[Property, Title( "Size" ), Range( TextScreenSpec.MinSize, TextScreenSpec.MaxSize ), Step( 0.5f ), Group( "Line 4" ), Order( 13 ), ShowIf( nameof( Style ), TextScreenStyle.Text )]
	public float Line4Size { get; set; } = 6f;
	[Property, Title( "Colour" ), Group( "Line 4" ), Order( 13 )]
	public Color Line4Color { get; set; } = Color.White;
	[Property, Title( "Glow" ), Range( 0f, 1f ), Step( 0.05f ), Group( "Line 4" ), Order( 13 )]
	public float Line4Glow { get; set; }

	[Property, Title( "Text" ), Group( "Line 5" ), Order( 14 )]
	public string Line5Text { get; set; } = "";
	[Property, Title( "Font" ), Group( "Line 5" ), Order( 14 ), ShowIf( nameof( Style ), TextScreenStyle.Text )]
	public TextScreenFont Line5Font { get; set; } = TextScreenFont.Poppins;
	[Property, Title( "Size" ), Range( TextScreenSpec.MinSize, TextScreenSpec.MaxSize ), Step( 0.5f ), Group( "Line 5" ), Order( 14 ), ShowIf( nameof( Style ), TextScreenStyle.Text )]
	public float Line5Size { get; set; } = 6f;
	[Property, Title( "Colour" ), Group( "Line 5" ), Order( 14 )]
	public Color Line5Color { get; set; } = Color.White;
	[Property, Title( "Glow" ), Range( 0f, 1f ), Step( 0.05f ), Group( "Line 5" ), Order( 14 )]
	public float Line5Glow { get; set; }

	public override string Description => "Put up a sign: text in a font, or an LED panel";
	public override bool UseSnapGrid => true;

	TextScreen _hovered;
	string _previewJson;
	Vector2 _previewSize;
	RealTimeSince _sinceCount = 999f;
	int _ownedCount;

	protected override void OnStart()
	{
		base.OnStart();

		RegisterAction( ToolInput.Primary, () => _hovered.IsValid() && !Input.Down( "run" ) ? "Change this sign" : "Put up a sign", OnPrimary );
		RegisterAction( ToolInput.Secondary, () => _hovered.IsValid() ? "Take this sign down" : null, OnSecondary );
		RegisterAction( ToolInput.Reload, () => _hovered.IsValid() ? "Copy its settings" : null, OnReload );
	}

	protected override IEnumerable<ToolHint> ExtraHints => _hovered.IsValid() ? [new( "Put up another", ["run", "attack1"] )] : [];

	protected override bool ShouldDisplaySnapGrid( GameObject go ) =>
		(Input.Down( "run" ) || !TextScreen.Find( go ).IsValid()) && base.ShouldDisplaySnapGrid( go );

	public override ToolStatus? Status
	{
		get
		{
			if ( _sinceCount > 0.5f )
			{
				_sinceCount = 0;
				_ownedCount = Scene.GetAllComponents<TextScreen>().Count( x => x.IsValid() && x.GetComponent<Ownable>()?.Owner == Connection.Local );
			}

			var max = PropLimits.MaxTextScreens;
			if ( Staff.LocalIsStaff || max < 0 )
				return new ToolStatus( $"{_ownedCount} signs up" );

			return new ToolStatus( $"{_ownedCount} / {max} signs", Hint: _ownedCount >= max ? "Take one down to put up another" : null );
		}
	}

	public override void OnControl()
	{
		var point = TraceSelect();
		_hovered = Input.Down( "run" ) ? null : TextScreen.Find( point.GameObject );
		IsValidState = point.IsValid();

		base.OnControl();

		if ( _hovered.IsValid() )
		{
			DrawOutline( _hovered.WorldTransform, _hovered.Size, Color.White.WithAlpha( 0.8f ) );
			return;
		}

		if ( !point.IsValid() ) return;

		// The outline of the sign the click would put up, re-measured only when the settings change
		var json = BuildSpec().ToJson();
		if ( !string.Equals( json, _previewJson, StringComparison.Ordinal ) )
		{
			_previewJson = json;
			_previewSize = TextScreen.SizeOf( TextScreenSpec.Clean( BuildSpec(), out _ ) );
		}

		var surface = point.WorldTransform();
		DrawOutline( TextScreen.PlacementFor( surface.Position, surface.Forward, AimRay.Forward ), _previewSize, Color.White.WithAlpha( 0.5f ) );
	}

	static void DrawOutline( Transform transform, Vector2 size, Color color )
	{
		var right = transform.Rotation.Right * size.x * 0.5f;
		var up = transform.Rotation.Up * size.y * 0.5f;
		var center = transform.Position;

		var a = center - right + up;
		var b = center + right + up;
		var c = center + right - up;
		var d = center - right - up;

		var overlay = Game.ActiveScene.DebugOverlay;
		overlay.Line( a, b, color );
		overlay.Line( b, c, color );
		overlay.Line( c, d, color );
		overlay.Line( d, a, color );
	}

	/// <summary>The tool's settings as a spec. The host cleans it again; this only keeps the request small.</summary>
	TextScreenSpec BuildSpec()
	{
		var spec = new TextScreenSpec
		{
			Style = Style,
			Align = Align,
			Backing = Backing,
			BackingColor = TextScreenSpec.ToHex( BackingColor, true ),
			DotSize = DotSize,
			Scroll = Scroll,
			ScrollSpeed = ScrollSpeed,
			LedWidth = LedWidth,
		};

		spec.Lines.Add( Line( Line1Text, Line1Font, Line1Size, Line1Color, Line1Glow ) );
		spec.Lines.Add( Line( Line2Text, Line2Font, Line2Size, Line2Color, Line2Glow ) );
		spec.Lines.Add( Line( Line3Text, Line3Font, Line3Size, Line3Color, Line3Glow ) );
		spec.Lines.Add( Line( Line4Text, Line4Font, Line4Size, Line4Color, Line4Glow ) );
		spec.Lines.Add( Line( Line5Text, Line5Font, Line5Size, Line5Color, Line5Glow ) );
		return spec;
	}

	static TextScreenLine Line( string text, TextScreenFont font, float size, Color color, float glow ) => new()
	{
		Text = TextScreenSpec.CleanText( text ),
		Font = font,
		Size = size,
		Color = TextScreenSpec.ToHex( color, false ),
		Glow = glow,
	};

	/// <summary>R on a sign: take its settings into the tool.</summary>
	void CopySettings( TextScreenSpec spec )
	{
		Style = spec.Style;
		Align = spec.Align;
		Backing = spec.Backing;
		BackingColor = TextScreenSpec.FromHex( spec.BackingColor, BackingColor );
		DotSize = spec.DotSize;
		Scroll = spec.Scroll;
		ScrollSpeed = spec.ScrollSpeed;
		LedWidth = spec.LedWidth;

		TextScreenLine At( int i ) => i < spec.Lines.Count ? spec.Lines[i] : new TextScreenLine { Text = "" };

		var l = At( 0 ); Line1Text = l.Text; Line1Font = l.Font; Line1Size = l.Size; Line1Color = TextScreenSpec.FromHex( l.Color, Color.White ); Line1Glow = l.Glow;
		l = At( 1 ); Line2Text = l.Text; Line2Font = l.Font; Line2Size = l.Size; Line2Color = TextScreenSpec.FromHex( l.Color, Color.White ); Line2Glow = l.Glow;
		l = At( 2 ); Line3Text = l.Text; Line3Font = l.Font; Line3Size = l.Size; Line3Color = TextScreenSpec.FromHex( l.Color, Color.White ); Line3Glow = l.Glow;
		l = At( 3 ); Line4Text = l.Text; Line4Font = l.Font; Line4Size = l.Size; Line4Color = TextScreenSpec.FromHex( l.Color, Color.White ); Line4Glow = l.Glow;
		l = At( 4 ); Line5Text = l.Text; Line5Font = l.Font; Line5Size = l.Size; Line5Color = TextScreenSpec.FromHex( l.Color, Color.White ); Line5Glow = l.Glow;
	}

	// ---- actions (owner) ----

	void OnPrimary()
	{
		var point = TraceSelect();
		if ( !point.IsValid() ) return;

		var spec = BuildSpec();
		if ( spec.IsEmpty )
		{
			ShootFailEffects( point );
			return;
		}

		PlaceOrUpdate( point, spec.ToJson(), Input.Down( "run" ) );
		ShootEffects( point );
	}

	void OnSecondary()
	{
		if ( !_hovered.IsValid() ) return;

		var point = TraceSelect();
		Remove( _hovered.GameObject );
		if ( point.IsValid() ) ShootEffects( point );
	}

	void OnReload()
	{
		if ( !_hovered.IsValid() ) return;

		CopySettings( _hovered.Parsed );
		this.SaveCookies();

		var point = TraceSelect();
		if ( point.IsValid() ) ShootEffects( point );
	}

	// ---- host ----

	[Rpc.Host( NetFlags.OwnerOnly )]
	public void PlaceOrUpdate( SelectionPoint point, string specJson, bool forceNew )
	{
		var caller = Rpc.Caller;
		if ( !point.IsValid() || !Player.IsValid() || specJson is null || specJson.Length > 16384 ) return;
		if ( !CanTarget( point ) ) return;

		var spec = TextScreenSpec.Clean( TextScreenSpec.FromJson( specJson ), out var blocked );
		if ( blocked )
			TextScreens.Notify( caller, "block", Color.Red, "Some of that text isn't allowed on signs, so that line was left blank." );

		if ( spec.IsEmpty )
			return;

		var existing = forceNew ? null : TextScreen.Find( point.GameObject );
		if ( existing.IsValid() )
		{
			if ( !CanTarget( existing.GameObject ) || !TextScreens.TakeEdit( caller ) ) return;
			if ( !FireToolAction( ToolInput.Primary, updatingExisting: true ) ) return;

			existing.SetSpec( spec );
			TextScreens.LogChange( caller, "changed a sign", spec );
			FirePostToolAction( ToolInput.Primary );
			return;
		}

		if ( !FireToolAction( ToolInput.Primary ) ) return;

		var surface = point.WorldTransform();
		var go = new GameObject( false, "Text Screen" );
		go.Tags.Add( "removable" );
		go.Tags.Add( "textscreen" );
		go.WorldTransform = TextScreen.PlacementFor( surface.Position, surface.Forward, Player.EyeTransform.Forward );

		// On a prop (or a car), it goes where the prop goes; on the map it stays put
		if ( !point.IsWorld )
			go.SetParent( point.GameObject, true );

		var screen = go.AddComponent<TextScreen>();
		screen.Spec = spec.ToJson();
		Ownable.Set( go, caller );

		go.NetworkSpawn( true, null );
		Track( go );

		var undo = Player.Undo.Create();
		undo.Name = "Text Screen";
		undo.Icon = "text_fields";
		undo.Add( go );

		TextScreens.LogChange( caller, "put up a sign", spec );
		FirePostToolAction( ToolInput.Primary );
	}

	[Rpc.Host( NetFlags.OwnerOnly )]
	public void Remove( GameObject target )
	{
		var screen = TextScreen.Find( target );
		if ( !screen.IsValid() ) return;
		if ( !CanTarget( screen.GameObject ) ) return;
		if ( !FireToolAction( ToolInput.Secondary ) ) return;

		TextScreens.LogChange( Rpc.Caller, "took down a sign", screen.Parsed );
		screen.GameObject.Destroy();
		FirePostToolAction( ToolInput.Secondary );
	}
}
