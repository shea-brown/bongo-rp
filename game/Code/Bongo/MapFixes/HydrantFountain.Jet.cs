using System.Collections.Generic;
using Sandbox;

/// <summary>
/// The solid water of a hydrant fountain, drawn as geometry: <see cref="LineRenderer"/>s (the engine's line shader:
/// lit, translucent, soft where it meets the ground, fogged) instead of sprites.
///
/// - <b>Jet:</b> one ribbon up the geyser, 12 points, tapering from about the stem's width (9) to a broken-up top (50),
///   swaying a little more the higher it gets (a wave running up it) and leaning with the wind. Opaque-looking white
///   at the stem, fading out over the top fifth where the crown's splashes take over.
/// - <b>Spray sheath</b> (full quality): a second, wider (20 to 100), fainter ribbon round the jet, its streaks running
///   slower, so the column has a dense core inside a looser body of water.
/// - <b>Falling sheets:</b> up to 8 ribbons arcing out of the top and down to the ground on ballistic paths, widening
///   as they fall, cut into strands; they sway round the jet and land 50 to 110 out, where the splashes go.
///
/// All of them face the camera by default (<c>bongo.water_tube 0</c>), with the round thickness painted into the
/// texture; <c>bongo.water_tube 1</c> makes the jet and sheath real cylinder tubes (8 sides) to compare.
/// </summary>
public sealed partial class HydrantFountain
{
	const int MaxSheets = 8;
	const int CorePoints = 12;
	const int SheetPoints = 9;
	const int TubeSides = 8;

	/// <summary>World units per repeat of the streak texture along each ribbon.</summary>
	const float CoreTextureLength = 150f;
	const float SheathTextureLength = 220f;
	const float SheetTextureLength = 120f;

	/// <summary>Streak texture repeats a second (before <c>bongo.water_flow</c>): about the water's speed in each.</summary>
	const float CoreFlow = 3.2f;
	const float SheathFlow = 1.8f;
	const float SheetFlow = 2.4f;

	// width (in) and opacity along each ribbon, start to end
	static readonly float[] CoreWidths = { 0f, 9f, 0.25f, 13f, 0.6f, 22f, 0.85f, 36f, 1f, 50f };
	static readonly float[] CoreAlphas = { 0f, 0.95f, 0.55f, 0.88f, 0.8f, 0.55f, 1f, 0f };
	static readonly float[] SheathWidths = { 0f, 20f, 0.3f, 30f, 0.6f, 48f, 0.85f, 78f, 1f, 100f };
	static readonly float[] SheathAlphas = { 0f, 0.32f, 0.5f, 0.28f, 0.8f, 0.16f, 1f, 0f };
	static readonly float[] SheetWidths = { 0f, 10f, 0.4f, 20f, 1f, 36f };
	static readonly float[] SheetAlphas = { 0f, 0f, 0.12f, 0.45f, 0.7f, 0.32f, 1f, 0.08f };

	static readonly Color WaterColor = new( 0.86f, 0.92f, 0.98f );

	sealed class Ribbon
	{
		public GameObject Object;
		public LineRenderer Line;
		public List<Vector3> Points;
		public Material Material;
		public float TextureLength;
		public float Offset;
		public float WidthKey = -1f;
		public float AlphaKey = -1f;
		public int Style = -1;
	}

	Ribbon _core;
	Ribbon _sheath;
	readonly List<Ribbon> _sheets = new();
	readonly Vector3[] _landing = new Vector3[MaxSheets];
	int _landingCount;
	float _time;

	bool HasJet => _core is not null && _core.Line.IsValid();

	void MakeJet()
	{
		if ( !Materials() )
			return;

		_core = MakeRibbon( "jet", CorePoints, JetMaterial, CoreTextureLength );
		_sheath = MakeRibbon( "jet spray", CorePoints, JetMaterial, SheathTextureLength );
		for ( var i = 0; i < MaxSheets; i++ )
			_sheets.Add( MakeRibbon( $"falling sheet {i}", SheetPoints, SheetMaterial, SheetTextureLength ) );
	}

	Ribbon MakeRibbon( string name, int points, Material material, float textureLength )
	{
		var go = new GameObject( _object, false, name );
		MakeLocal( go );

		// at the world origin, so the points mean the same whether the line reads them as world or local positions
		go.WorldPosition = Vector3.Zero;
		go.WorldRotation = Rotation.Identity;

		var list = new List<Vector3>( points );
		for ( var i = 0; i < points; i++ )
			list.Add( Position + Vector3.Up * i );

		var line = go.AddComponent<LineRenderer>();
		line.UseVectorPoints = true;
		line.VectorPoints = list;
		line.Face = SceneLineObject.FaceMode.Camera;
		line.CylinderSegments = TubeSides;
		line.Opaque = false;
		line.Additive = false;
		line.CastShadows = false;
		line.DepthFeather = 8f; // soft where it meets the pavement
		line.Texturing = line.Texturing with { Material = material, WorldSpace = true, UnitsPerTexture = textureLength };

		// the line's own list, moved in place each frame like Sandbox's punt effect does
		return new Ribbon { Object = go, Line = line, Points = line.VectorPoints ?? list, Material = material, TextureLength = textureLength };
	}

	/// <summary>Move the jet, sheath and sheets for this frame. Returns the top of the geyser.</summary>
	Vector3 UpdateJet( float dt, bool low, Look look )
	{
		_time += dt;

		var flow = MathF.Min( _pressure, 1f );
		var height = GeyserHeight * look.Height * _pressure;
		var lean = MathF.Tan( look.Lean * MathF.PI / 180f );
		var ground = Ground;
		var top = ground + Vector3.Up * height + _leanDirection * (lean * height);

		if ( !HasJet )
			return top;

		// dies down narrower and fainter as the pressure goes
		var width = look.Width * (0.55f + 0.45f * flow);
		var opacity = look.Opacity * (0.4f + 0.6f * flow);

		Column( _core, ground + Vector3.Up * 2f, height * 0.97f, lean, 1f, 0f, look );
		Shape( _core, CoreWidths, width, CoreAlphas, opacity, look, tubeAllowed: true );
		Scroll( _core, CoreFlow * look.Flow * dt );

		if ( !low )
		{
			Column( _sheath, ground + Vector3.Up * 6f, height * 1.04f, lean, 1.8f, 3.1f, look );
			Shape( _sheath, SheathWidths, width, SheathAlphas, opacity, look, tubeAllowed: true );
			Scroll( _sheath, SheathFlow * look.Flow * dt );
		}
		else
		{
			Hide( _sheath );
		}

		_landingCount = 0;
		var count = flow > 0.05f ? look.Sheets : 0;
		for ( var k = 0; k < _sheets.Count; k++ )
		{
			var sheet = _sheets[k];
			if ( k >= count )
			{
				Hide( sheet );
				continue;
			}

			Sheet( sheet, k, count, top, ground, lean, flow, look );
			Shape( sheet, SheetWidths, look.Width, SheetAlphas, opacity, look, tubeAllowed: false );
			Scroll( sheet, SheetFlow * look.Flow * dt );
			_landing[_landingCount++] = sheet.Points[^1];
		}

		return top;
	}

	/// <summary>A column of points from the stem up, leaning over as it rises and swaying with a wave running up it.</summary>
	void Column( Ribbon ribbon, Vector3 start, float height, float lean, float sway, float phase, Look look )
	{
		var points = ribbon.Points;
		var t = _time + _phase + phase;
		var swayScale = MathF.Sqrt( look.Width ) * sway;

		for ( var i = 0; i < points.Count; i++ )
		{
			var f = i / (points.Count - 1f);
			var p = start + Vector3.Up * (f * height) + _leanDirection * (lean * height * f * f);

			var amplitude = (1.5f + 9f * f * f) * swayScale;
			p.x += MathF.Sin( t * 2.1f - f * 5f ) * amplitude;
			p.y += MathF.Sin( t * 1.7f - f * 4.3f + 1.3f ) * amplitude;
			points[i] = p;
		}
	}

	/// <summary>A falling sheet: out of the top and down to the ground on a ballistic arc, swaying round the jet.</summary>
	void Sheet( Ribbon ribbon, int k, int count, Vector3 top, Vector3 ground, float lean, float flow, Look look )
	{
		var angle = k * MathF.PI * 2f / count + _phase + 0.35f * MathF.Sin( _time * 0.5f + k * 1.3f );
		var outward = Radial( angle );

		// each sheet its own reach, breathing a little; the wind that leans the jet carries the water too
		var reach = 38f + 22f * Hash01( k, 3, (int)(_phase * 1000f) );
		var speed = reach * (0.9f + 0.1f * MathF.Sin( _time * 1.1f + k * 2.3f )) * MathF.Sqrt( look.Height ) * flow;
		var horizontal = outward * speed + _leanDirection * (lean * 60f);

		var start = top + outward * 8f + Vector3.Down * 12f;
		var up = 50f * flow;
		var drop = MathF.Max( start.z - ground.z, 1f );
		var duration = (up + MathF.Sqrt( up * up + 2f * Gravity * drop )) / Gravity;

		var points = ribbon.Points;
		for ( var i = 0; i < points.Count; i++ )
		{
			var tau = duration * i / (points.Count - 1f);
			points[i] = start + horizontal * tau + Vector3.Up * (up * tau - 0.5f * Gravity * tau * tau);
		}
	}

	/// <summary>Width, opacity, lighting and face mode, rebuilt only when they change.</summary>
	static void Shape( Ribbon ribbon, float[] widths, float widthScale, float[] alphas, float alphaScale, Look look, bool tubeAllowed )
	{
		var line = ribbon.Line;
		if ( !line.IsValid() )
			return;

		var tube = tubeAllowed && look.Tube;
		var style = (tube ? 1 : 0) + (look.Lit ? 2 : 0);
		if ( style != ribbon.Style )
		{
			ribbon.Style = style;
			line.Face = tube ? SceneLineObject.FaceMode.Cylinder : SceneLineObject.FaceMode.Camera;
			line.Lighting = look.Lit;

			// a tube's texture runs round it, so it can't have the ribbon's painted-in round thickness
			var material = tube ? RoundMaterial ?? ribbon.Material : ribbon.Material;
			line.Texturing = line.Texturing with { Material = material };
		}

		if ( MathF.Abs( widthScale - ribbon.WidthKey ) > 0.01f )
		{
			ribbon.WidthKey = widthScale;
			var frames = new Curve.Frame[widths.Length / 2];
			for ( var i = 0; i < frames.Length; i++ )
				frames[i] = new Curve.Frame( widths[i * 2], widths[i * 2 + 1] * widthScale );

			line.Width = new Curve( frames );
		}

		if ( MathF.Abs( alphaScale - ribbon.AlphaKey ) > 0.01f )
		{
			ribbon.AlphaKey = alphaScale;
			line.Color = Fade( alphas, alphaScale );
		}

		if ( !ribbon.Object.Enabled )
			ribbon.Object.Enabled = true;
	}

	/// <summary>The water's colour with opacity stops along the ribbon.</summary>
	static Gradient Fade( float[] alphas, float scale )
	{
		var count = alphas.Length / 2;
		var frames = new Gradient.ColorFrame[count];
		for ( var i = 0; i < count; i++ )
			frames[i] = new Gradient.ColorFrame( alphas[i * 2], WaterColor.WithAlpha( Math.Clamp( alphas[i * 2 + 1] * scale, 0f, 1f ) ) );

		var gradient = new Gradient( frames );

		// the colour stops' alpha should carry over (Sandbox's trail tool fades that way); if it didn't, add them
		var last = Math.Clamp( alphas[^1] * scale, 0f, 1f );
		if ( MathF.Abs( gradient.Evaluate( 1f ).a - last ) > 0.05f )
		{
			for ( var i = 0; i < count; i++ )
				gradient.AddAlpha( alphas[i * 2], Math.Clamp( alphas[i * 2 + 1] * scale, 0f, 1f ) );
		}

		return gradient;
	}

	/// <summary>Run the streaks along the ribbon, from its start towards its end.</summary>
	static void Scroll( Ribbon ribbon, float repeats )
	{
		if ( !ribbon.Line.IsValid() )
			return;

		ribbon.Offset = (ribbon.Offset - repeats) % 1000f;
		ribbon.Line.Texturing = ribbon.Line.Texturing with { Offset = ribbon.Offset };
	}

	static void Hide( Ribbon ribbon )
	{
		if ( ribbon is not null && ribbon.Object.IsValid() && ribbon.Object.Enabled )
			ribbon.Object.Enabled = false;
	}

	void HideJet()
	{
		Hide( _core );
		Hide( _sheath );
		foreach ( var sheet in _sheets )
			Hide( sheet );

		_landingCount = 0;
	}

	/// <summary>Somewhere the falling water hits the ground: the end of a sheet, or a ring round the stem.</summary>
	Vector3 LandingPoint()
	{
		if ( _landingCount > 0 )
		{
			var end = _landing[Random.Shared.Int( 0, _landingCount - 1 )];
			return end.WithZ( Ground.z ) + Radial( Angle() ) * Random.Shared.Float( 0f, 15f );
		}

		return Ground + Radial( Angle() ) * Random.Shared.Float( 40f, 90f );
	}

	void ForgetJet()
	{
		_core = null;
		_sheath = null;
		_sheets.Clear();
		_landingCount = 0;
	}
}
