using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;
using RedSnail.GrassTool;

/// <summary>
/// 3D grass on the map's grassy ground, as a dense carpet of blades (2026-12-09, after seeing the tuft version:
/// "the grass doesn't look very good" - too sparse and patchy, tufts on the sidewalk - "Try the dense blade carpet").
/// Client-side cosmetics only: every client builds it on its own from the map's mesh faces, nothing is networked, the
/// server never runs it, and nothing collides with it.
///
/// Drawn by Red Snail's Grass Tool (MIT, vendored into <c>Code/ThirdParty/GrassTool</c> from the submodule <c>vendor/grasstool</c>): a compute
/// pass turns a coverage map of 32-unit cells into blades near the camera every frame, thins them with distance, culls
/// them on the GPU and draws them in one indirect draw per layer. This class only fills its coverage, from code instead
/// of its editor brush:
///
/// 1. Once the map's meshes have settled, the faces painted with Rockford's five grass materials are copied out with
///    each corner's grass amount from its vertex blend (so a grass/dirt blend only grows grass on its grassy part), and
///    so is every other surface that could lie over them (<see cref="CollectFaces"/>).
/// 2. Near the camera, a 512-unit block at a time over several frames, each 32-unit cell is tested at 9 points: all on
///    grass, no map surface over any of them (pavement and roads laid over grass that runs on underneath, floors,
///    roofs), and nothing static over its corners or centre (a short physics trace, for props). Only then does the cell
///    grow grass, at the blend's density (<see cref="MakeCell"/>). A cell an edge cuts through (a kerb, the end of a lawn)
///    is tested on a finer grid and grown with its blades past the edge sunk out of sight (<see cref="MakeEdgeCell"/>,
///    <c>bongo.grass_edges</c>).
/// 3. The cells go into five kinds of grass (<see cref="Looks"/>): lawns, verges in town, verges in the open, the big
///    field and the beach, each with its own blade height, width, density and colour, and each drawn as three library
///    layers sharing its coverage (<see cref="Tone"/>: main, deeper green, dry). The colours come from the grass texture
///    on the ground under it (after <see cref="GrassGroundColour"/>'s recolour, when that's on).
///
/// <c>bongo.grass</c> 0/1/2 sets the draw distance and blade count; <c>bongo.grass_width</c>, <c>_height</c>,
/// <c>_density</c> and <c>_tint</c> tune the look live. docs/grass.md has the numbers and what to check.
/// </summary>
public sealed partial class MapGrass : GameObjectSystem<MapGrass>
{
	[ConVar( "bongo.grass", ConVarFlags.Saved, Help = "3D grass on grassy ground: 0 off, 1 low (default: near you), 2 high (further and denser; needs a stronger GPU)." )]
	public static int Quality { get; set; } = 1;

	[ConVar( "bongo.grass_tint", Help = "3D grass: brightness of the blades against the ground's own colour (1 = the same)." )]
	public static float BladeBrightness { get; set; } = 1f;

	// Live tuning knobs, by eye (2026-12-09: "I want it to look like actual grass"). They scale every layer's numbers
	// in Looks and apply within half a second, with no refill: the library hands each layer's definition to the GPU every
	// frame. Not saved, so a stray tweak doesn't outlive the session; copy approved values into Looks.

	[ConVar( "bongo.grass_width", Help = "3D grass: blade width scale (1 = the defaults: lawn blades 0.22 to 0.38 in wide)." )]
	public static float WidthScale { get; set; } = 1f;

	[ConVar( "bongo.grass_height", Help = "3D grass: blade height scale (1 = the defaults: lawn blades 2.4 to 4.4 in tall)." )]
	public static float HeightScale { get; set; } = 1f;

	[ConVar( "bongo.grass_density", Help = "3D grass: blades per cell scale (1 = the defaults). Capped by the blade buffer for bongo.grass 1/2 (logged)." )]
	public static float DensityScale { get; set; } = 1f;

	/// <summary>Square metres per square inch.</summary>
	const float InchSqToMetreSq = 0.0254f * 0.0254f;

	/// <summary>
	/// What each quality level draws. Low: blades to 1,400 in (36 m), full density to 30 % of that and thinning after.
	/// High: to 2,400 in (61 m), thinning from 35 %, and each layer's high blade count.
	/// </summary>
	readonly record struct Level( float DrawDistance, float FadeFraction, bool High );

	static Level LevelFor( int quality ) => quality >= 2
		? new Level( 2400f, 0.35f, true )
		: new Level( 1400f, 0.30f, false );

	/// <summary>The kinds of grass drawn, <see cref="Tones"/> library layers each.</summary>
	enum Carpet { Lawn, VergeTown, VergeOpen, Field, Beach }

	/// <summary>Verge in a bucket whose 3 × 3 surroundings are at least this much grass counts as open ground.</summary>
	const float OpenGround = 0.55f;

	static Carpet LayerFor( GroundKind kind, float openness ) => kind switch
	{
		GroundKind.Lawn => Carpet.Lawn,
		GroundKind.Field => Carpet.Field,
		GroundKind.Beach => Carpet.Beach,
		_ => openness >= OpenGround ? Carpet.VergeOpen : Carpet.VergeTown,
	};

	/// <summary>
	/// How one kind of grass looks. Heights and widths in inches (world units; the library uses them as they are: Height is
	/// the blade's length, Width its full width at the root, tapering to a point); blades per 32-unit cell (0.66 m²) at
	/// full grass, low and high; <c>Reach</c> scales the draw distance (short lawn blades vanish sooner than tall field
	/// grass); <c>Dry</c> is the share of dry, straw-coloured blades. The colour comes from the ground texture named by
	/// <c>Stem</c> (<see cref="ToneColours"/>).
	/// </summary>
	readonly record struct Look( string Name, string Stem, float HeightMin, float HeightMax, float WidthMin, float WidthMax,
		int BladesLow, int BladesHigh, float Reach, float Curve, float Wind, float Dry, int Seed );

	/// <summary>
	/// Real grass (2026-12-09, after our "biggest freaking blades of grass I've ever seen"): thin blades, many of them.
	/// A lawn blade is 3 to 6 mm wide and, on a lawn due a mow, 6 to 11 cm long; these are about twice real width so a
	/// blade still covers a pixel a few metres away. Lawns 2.4 to 4.4 in, town verges 3 to 6, open verges 5 to 11, the
	/// south-east field 9 to 18 (meadow), the beach short and sparse. Seeds are fixed so every client's grass lands in the
	/// same spots.
	/// </summary>
	static readonly Look[] Looks =
	{
		new( "Lawn", "ajacks_grass01", 2.4f, 4.4f, 0.22f, 0.38f, 320, 520, 0.6f, 0.3f, 0.12f, 0.06f, 1101 ),
		new( "Verge (town)", "ground_grass03", 3f, 6f, 0.24f, 0.42f, 260, 420, 0.65f, 0.32f, 0.15f, 0.1f, 2203 ),
		new( "Verge (open)", "ground_grass03", 5f, 11f, 0.26f, 0.46f, 170, 280, 0.85f, 0.34f, 0.22f, 0.14f, 3307 ),
		new( "Field", "ground_grass03", 9f, 18f, 0.28f, 0.5f, 110, 180, 1f, 0.36f, 0.28f, 0.2f, 4409 ),
		new( "Beach", "ground_grass03", 3f, 7f, 0.22f, 0.4f, 60, 100, 0.6f, 0.32f, 0.2f, 0.3f, 5501 ),
	};

	/// <summary>
	/// Each kind of grass is drawn as three library layers over the same coverage (one shared <see cref="GrassStorage"/>),
	/// each with its own seed and colours, because the library varies a blade's brightness but not its hue: the main
	/// tone, a deeper cooler green, and dry straw blades. Together they give a lawn its mix.
	/// </summary>
	enum Tone { Main, Lush, Dry }

	const int Tones = 3;

	/// <summary>Share of each kind's blades in the deeper green tone.</summary>
	const float LushShare = 0.25f;

	static float ShareOf( Look look, Tone tone ) => tone switch
	{
		Tone.Lush => LushShare,
		Tone.Dry => look.Dry,
		_ => 1f - LushShare - look.Dry,
	};

	/// <summary>Library defaults, for a map whose grass textures weren't read (linear).</summary>
	static readonly Color FallbackGround = new( 0.09f, 0.145f, 0.047f );

	/// <summary>Most blades the shared buffer may hold, low and high (48 bytes each: 14 MB and 58 MB); the density scale is capped to fit.</summary>
	const int MaxBufferLow = 300_000;
	const int MaxBufferHigh = 1_200_000;

	/// <summary>Meshes read per frame while collecting the faces.</summary>
	const int MeshesPerFrame = 24;

	/// <summary>Refill the library's coverage no more often than this (it re-uploads a layer's chunks each time).</summary>
	const float FillInterval = 0.4f;

	/// <summary>Blocks further than this past the draw distance are left out of the coverage.</summary>
	const float KeepMargin = 1024f;

	/// <summary>Grass is generated a bit beyond the draw distance, so it's there before it thins in.</summary>
	const float MakeMargin = 256f;

	enum Phase { Waiting, Collecting, Ready }

	Phase _phase = Phase.Waiting;
	RealTimeSince _sinceScan;
	int _lastMeshCount = -1;
	int _builtMeshCount = -1;
	int _changedChecks;
	List<MeshComponent> _pendingMeshes;
	int _pendingIndex;

	GameObject _rendererObject;
	GrassRenderer _renderer;

	/// <summary>The library layers, <see cref="Tones"/> per kind (index kind × Tones + tone), and each kind's coverage, shared by its tones.</summary>
	readonly List<GrassLayer> _layers = new();
	readonly GrassStorage[] _storages = new GrassStorage[5];

	int _appliedQuality = -1;
	string _appliedKey;
	float _appliedDensity = 1f;
	float _cappedDensityLogged = -1f;
	RealTimeSince _sinceSettings;

	bool _fillDirty;
	string _cellsKey;
	RealTimeSince _sinceFill;
	RealTimeSince _sinceRangeCheck;
	readonly HashSet<long> _filledBlocks = new();
	readonly int[] _layerCells = new int[5];
	bool _loggedReady;

	/// <summary>What the grass is doing, for the console (<c>bongo.grass_info</c>) and play-mode checks.</summary>
	public string Status { get; private set; } = "waiting for the map";

	/// <summary>Cells with grass in the coverage right now, over every layer.</summary>
	public int FilledCells { get; private set; }

	public MapGrass( Scene scene ) : base( scene )
	{
		if ( Application.IsHeadless || Application.IsDedicatedServer || scene.IsEditor )
			return;

		_sinceScan = 10f;
		Listen( Stage.FinishUpdate, 0, Tick, "MapGrass" );
	}

	public override void Dispose()
	{
		base.Dispose();
		if ( _rendererObject.IsValid() )
			_rendererObject.Destroy();
	}

	[ConCmd( "bongo.grass_info", Help = "Print what the 3D grass is doing: faces found, area, cells tested and grown, blades budget." )]
	public static void PrintInfo()
	{
		var grass = Current;
		if ( grass is null )
		{
			Log.Info( "MapGrass: no grass system in this scene" );
			return;
		}

		var layers = string.Join( ", ", Looks.Select( ( l, i ) => $"{l.Name} {grass._layerCells[i]}" ) );
		var blades = grass._layers.Count == Looks.Length * Tones
			? string.Join( ", ", Looks.Select( ( l, i ) => $"{l.Name} {string.Join( "+", Enumerable.Range( 0, Tones ).Select( t => grass._layers[i * Tones + t].Enabled ? grass._layers[i * Tones + t].Definition.BladesPerCell : 0 ) )}" ) )
			: "not set up";
		Log.Info( $"MapGrass: {grass.Status}; bongo.grass {Quality}; {grass._blocks.Count} blocks made ({grass._cellsTested} cells tested, {grass._cellsGrown} grow grass, {grass._tracesRun} traces; "
			+ $"bongo.grass_edges {EdgeMode}: {grass._edgeCellsGrown} of {grass._edgeCellsTried} edge cells grow); "
			+ $"in the carpet now: {grass.FilledCells} cells ({layers}); blades per cell, main+lush+dry: {blades}; "
			+ $"bongo.grass_width {WidthScale:0.###}, _height {HeightScale:0.###}, _density {DensityScale:0.###} (drawn at {grass._appliedDensity:0.###}), _tint {BladeBrightness:0.###}; "
			+ $"blade buffer {grass._renderer?.MaxGrassObjects ?? 0:N0}" );
	}

	void Tick()
	{
		switch ( _phase )
		{
			case Phase.Waiting:
				if ( _sinceScan >= 1f )
				{
					_sinceScan = 0;
					TryStart();
				}
				return;

			case Phase.Collecting:
				CollectSome();
				return;
		}

		// the map went away or changed (map switch, play restart): start over
		if ( _sinceScan >= 2f )
		{
			_sinceScan = 0;
			if ( MapChanged() )
			{
				Reset( "the map changed" );
				return;
			}
		}

		Draw();
	}

	/// <summary>Start collecting once a map is loaded and its meshes have stopped arriving.</summary>
	void TryStart()
	{
		var maps = Scene.GetAllComponents<MapInstance>().ToList();
		if ( maps.Count > 0 && !maps.Any( m => m.IsValid() && m.IsLoaded ) )
			return;

		var meshes = Scene.GetAllComponents<MeshComponent>().ToList();
		var settled = meshes.Count > 0 && meshes.Count == _lastMeshCount;
		_lastMeshCount = meshes.Count;
		if ( !settled )
			return;

		_builtMeshCount = meshes.Count;
		BeginCollect( meshes );
		_phase = Phase.Collecting;
		Status = "reading the map's grass faces";
	}

	/// <summary>
	/// True when the map unloaded, or its mesh count stays different over two checks (one check's difference can be a
	/// mesh switched off for a tick by <see cref="GrassGroundColour"/> or <see cref="TreeCardEdgeFix"/>).
	/// </summary>
	bool MapChanged()
	{
		var maps = Scene.GetAllComponents<MapInstance>().ToList();
		if ( maps.Count > 0 && !maps.Any( m => m.IsValid() && m.IsLoaded ) )
			return true;

		if ( Scene.GetAllComponents<MeshComponent>().Count() == _builtMeshCount )
		{
			_changedChecks = 0;
			return false;
		}

		return ++_changedChecks >= 2;
	}

	void CollectSome()
	{
		var end = Math.Min( _pendingMeshes.Count, _pendingIndex + MeshesPerFrame );
		for ( ; _pendingIndex < end; _pendingIndex++ )
			CollectFaces( _pendingMeshes[_pendingIndex] );

		if ( _pendingIndex < _pendingMeshes.Count )
			return;

		_pendingMeshes = null;
		_phase = Phase.Ready;
		_fillDirty = true;

		Status = _grassFaces.Count == 0
			? "no grass materials on this map"
			: $"{_grassFaces.Count} grass faces, {_grassArea:N0} m² of grass ({_faceArea:N0} m² of grass-painted ground) in {_grassBuckets.Count} blocks, {_coverFaces.Count} faces that can cover it";

		var low = LevelFor( 1 );
		var high = LevelFor( 2 );
		Log.Info( $"MapGrass: {Status}; blade carpet to {low.DrawDistance:0} in on low (buffer {Capacity( low, 1f ):N0}), {high.DrawDistance:0} in on high (buffer {Capacity( high, 1f ):N0}); bongo.grass {Quality}" );
	}

	void Reset( string why )
	{
		ClearFaces();
		ClearCarpet();
		_phase = Phase.Waiting;
		_lastMeshCount = -1;
		_builtMeshCount = -1;
		_changedChecks = 0;
		_pendingMeshes = null;
		_loggedReady = false;
		Status = $"waiting for the map ({why})";
	}

	void ClearCarpet()
	{
		foreach ( var storage in _storages )
			storage?.ClearAll();

		_filledBlocks.Clear();
		Array.Clear( _layerCells );
		FilledCells = 0;
	}

	/// <summary>
	/// The blade buffer a level needs at a density scale: the largest single layer's blades (layers draw one after another
	/// out of the one buffer) in a full circle of its draw distance, after the library's distance thinning, × 0.6. Only the
	/// part in view is ever generated (the GPU culls to the screen, padded 150 units), so overrunning it (which makes far
	/// grass flicker) shouldn't happen. 48 bytes a blade.
	/// </summary>
	static int Capacity( Level level, float density ) =>
		Math.Max( 30000, (int)(MathF.Ceiling( RawCapacity( level, density ) / 10000f ) * 10000f) );

	static float RawCapacity( Level level, float density )
	{
		var most = 0f;
		foreach ( var look in Looks )
		{
			var distance = level.DrawDistance * look.Reach;
			var cells = MathF.PI * distance * distance / (CellSize * CellSize);
			for ( var t = 0; t < Tones; t++ )
			{
				var blades = BladesPerCell( look, (Tone)t, level, density ) * cells * MeanThinning( level.FadeFraction ) * 0.6f;
				most = MathF.Max( most, blades );
			}
		}

		return most;
	}

	static int BladesPerCell( Look look, Tone tone, Level level, float density ) =>
		Math.Max( 0, (int)MathF.Round( (level.High ? look.BladesHigh : look.BladesLow) * density * ShareOf( look, tone ) ) );

	/// <summary>
	/// <see cref="DensityScale"/> as drawn: scaled down, if need be, until the buffer it needs fits the level's cap
	/// (<see cref="MaxBufferLow"/>, <see cref="MaxBufferHigh"/>).
	/// </summary>
	static float DrawnDensity( Level level )
	{
		var wanted = Math.Clamp( DensityScale, 0f, 10f );
		var cap = level.High ? MaxBufferHigh : MaxBufferLow;
		var need = RawCapacity( level, wanted );
		return need <= cap ? wanted : wanted * cap / need * 0.98f;
	}

	/// <summary>
	/// Average share of blades kept over a disc when they're full out to <paramref name="fade"/> of the radius and fall off
	/// as the square of the distance left after it (the library's thinning).
	/// </summary>
	static float MeanThinning( float fade ) => fade * fade + 2f * (1f - fade) * (fade / 3f + (1f - fade) / 12f);

	void Draw()
	{
		var quality = Math.Clamp( Quality, 0, 2 );
		if ( quality == 0 || _grassFaces.Count == 0 )
		{
			if ( _rendererObject.IsValid() && _rendererObject.Enabled )
				_rendererObject.Enabled = false;

			return;
		}

		var camera = Scene.Camera;
		if ( !camera.IsValid() )
			return;

		EnsureRenderer();
		if ( !_rendererObject.Enabled )
			_rendererObject.Enabled = true;

		var level = LevelFor( quality );
		ApplySettings( quality, level );

		// edge cells depend on the edge mode and on how tall the blades are (sunk ones must end under the surface): make
		// the blocks again when either changes
		var edges = Math.Clamp( EdgeMode, 0, 2 );
		var cellsKey = edges == 0 ? "0" : $"{edges}|{Math.Clamp( HeightScale, 0.05f, 20f ):0.###}";
		if ( cellsKey != _cellsKey )
		{
			if ( _cellsKey is not null )
			{
				ClearBlocks();
				_fillDirty = true;
			}

			_cellsKey = cellsKey;
		}

		var position = camera.WorldPosition;
		if ( MakeBlocksNear( position, level.DrawDistance + MakeMargin ) )
			_fillDirty = true;

		// blocks left behind drop out of the coverage now and then
		if ( _sinceRangeCheck > 2f )
		{
			_sinceRangeCheck = 0;
			var keep = level.DrawDistance + KeepMargin;
			foreach ( var key in _filledBlocks )
			{
				if ( _blocks.TryGetValue( key, out var block ) && DistanceToBucket( position, block.Bx, block.By ) > keep )
				{
					_fillDirty = true;
					break;
				}
			}

			ForgetFarBlocks( position, level.DrawDistance );
		}

		if ( _fillDirty && _sinceFill >= FillInterval )
			Fill( position, level );
	}

	void EnsureRenderer()
	{
		if ( _rendererObject.IsValid() && _renderer.IsValid() )
			return;

		_layers.Clear();
		for ( var i = 0; i < Looks.Length; i++ )
		{
			var look = Looks[i];
			_storages[i] = new GrassStorage();
			for ( var t = 0; t < Tones; t++ )
			{
				_layers.Add( new GrassLayer
				{
					Name = $"{look.Name} ({(Tone)t})",
					Seed = look.Seed + t * 101,
					Enabled = true,
					Definition = new GrassDefinition(),
					Storage = _storages[i],
				} );
			}
		}

		_rendererObject = Scene.CreateObject();
		_rendererObject.Name = "MapGrass (blade carpet)";
		_rendererObject.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		_renderer = _rendererObject.Components.Create<GrassRenderer>( false );
		_renderer.Layers = _layers;
		_renderer.CullPadding = 150f;
		_renderer.Enabled = true;

		_appliedQuality = -1;
		_appliedKey = null;
		_filledBlocks.Clear();
		_fillDirty = true;
	}

	/// <summary>
	/// Push the quality level, the tuning knobs and the ground colours into the layers' definitions when any changed
	/// (checked twice a second). The library reads the definitions every frame, so none of this needs a refill; only a
	/// change of quality does (the draw distance, so which blocks are kept).
	/// </summary>
	void ApplySettings( int quality, Level level )
	{
		if ( quality == _appliedQuality && _sinceSettings < 0.5f )
			return;

		_sinceSettings = 0;
		var key = $"{quality}|{GrassGroundColour.ColourKey}|{BladeBrightness:0.####}|{WidthScale:0.####}|{HeightScale:0.####}|{DensityScale:0.####}";
		if ( key == _appliedKey )
			return;

		var distanceChanged = quality != _appliedQuality;
		_appliedQuality = quality;
		_appliedKey = key;

		var density = DrawnDensity( level );
		_appliedDensity = density;
		if ( density < Math.Clamp( DensityScale, 0f, 10f ) - 1e-3f && MathF.Abs( _cappedDensityLogged - DensityScale ) > 1e-4f )
		{
			_cappedDensityLogged = DensityScale;
			Log.Warning( $"MapGrass: bongo.grass_density {DensityScale:0.###} needs more than the {(level.High ? MaxBufferHigh : MaxBufferLow):N0}-blade buffer of bongo.grass {quality}; drawing {density:0.###}" );
		}

		_renderer.MaxGrassObjects = Capacity( level, density );

		var width = Math.Clamp( WidthScale, 0.05f, 20f );
		var height = Math.Clamp( HeightScale, 0.05f, 20f );
		var brightness = Math.Clamp( BladeBrightness, 0.2f, 3f );

		for ( var i = 0; i < Looks.Length; i++ )
		{
			var look = Looks[i];
			var distance = level.DrawDistance * look.Reach;
			var palette = GrassGroundColour.BladePalette( look.Stem, out var p )
				? p
				: new GrassGroundColour.GroundPalette( FallbackGround, Scale( FallbackGround, 0.7f ), Scale( FallbackGround, 1.3f ) );

			for ( var t = 0; t < Tones; t++ )
			{
				var tone = (Tone)t;
				var layer = _layers[i * Tones + t];
				var definition = layer.Definition;
				var blades = BladesPerCell( look, tone, level, density );
				layer.Enabled = blades > 0;

				definition.Style = GrassStyle.Blades;
				definition.BladesPerCell = Math.Max( blades, 1 );
				definition.MaxDistance = distance;
				definition.FadeStart = distance * level.FadeFraction;
				definition.SlopeLimit = 0.6f;
				definition.Height = new RangedFloat( look.HeightMin * height, look.HeightMax * height );
				definition.Width = new RangedFloat( look.WidthMin * width, look.WidthMax * width );
				definition.Curve = tone == Tone.Dry ? look.Curve * 1.35f : look.Curve;
				definition.AlignToGround = 0.35f;
				definition.WindStrength = look.Wind;
				definition.WindSpeed = 1.3f;
				definition.WindDirection = new Vector2( 1f, 0.35f );
				definition.WindWaveScale = 0.0016f;

				// lit like the ground under it: mostly as if facing up; dark roots (the canopy's shade), some light through
				// the blade, and a wide per-blade brightness spread so no two neighbours match
				definition.NormalUpBias = 0.75f;
				definition.RootOcclusion = 0.4f;
				definition.Transmission = 0.35f;
				definition.Wrap = 0.5f;
				definition.ColorVariation = 0.3f;

				var (root, tip) = ToneColours( palette, tone );
				definition.RootColor = Scale( root, brightness );
				definition.TipColor = Scale( tip, brightness );
			}
		}

		if ( distanceChanged )
			_fillDirty = true;
	}

	/// <summary>
	/// A tone's root and tip colours (linear) from the ground texture's colours: the main tone runs from the texture's
	/// darker half (roots) to its lighter half (tips), so the carpet matches the ground it stands on; the deeper tone is
	/// darker and a little bluer; the dry tone is straw, keeping the ground's brightness.
	/// </summary>
	static (Color Root, Color Tip) ToneColours( GrassGroundColour.GroundPalette palette, Tone tone )
	{
		switch ( tone )
		{
			case Tone.Lush:
			{
				var cool = new Color( palette.Mean.r * 0.8f, palette.Mean.g, palette.Mean.b * 1.15f );
				return (Scale( palette.Dark, 0.5f ), Scale( cool, 0.95f ));
			}

			case Tone.Dry:
			{
				var light = palette.Light;
				var luma = 0.2126f * light.r + 0.7152f * light.g + 0.0722f * light.b;
				var straw = new Color( luma * 1.45f, luma * 1.2f, luma * 0.45f );
				var tip = new Color( light.r + (straw.r - light.r) * 0.7f, light.g + (straw.g - light.g) * 0.7f, light.b + (straw.b - light.b) * 0.7f );
				return (Scale( palette.Mean, 0.6f ), tip);
			}

			default:
				return (Scale( palette.Dark, 0.6f ), Scale( palette.Light, 1.1f ));
		}
	}

	static Color Scale( Color c, float k ) => new( c.r * k, c.g * k, c.b * k );

	/// <summary>
	/// Refill every layer's coverage with the made blocks within reach of the camera. The library re-uploads a layer when
	/// its storage changes, so this runs only when blocks were made or left behind, at most every <see cref="FillInterval"/>.
	/// </summary>
	void Fill( Vector3 camera, Level level )
	{
		_fillDirty = false;
		_sinceFill = 0;

		foreach ( var storage in _storages )
			storage?.ClearAll();

		_filledBlocks.Clear();
		Array.Clear( _layerCells );
		var keep = level.DrawDistance + KeepMargin;
		var total = 0;

		foreach ( var (key, block) in _blocks )
		{
			if ( !block.Done || DistanceToBucket( camera, block.Bx, block.By ) > keep )
				continue;

			_filledBlocks.Add( key );
			foreach ( var cell in block.Cells )
			{
				_storages[cell.Layer].SetCell( cell.X, cell.Y, cell.Density, cell.Height, cell.Normal );
				if ( cell.Edge != 0 )
					SetEdgeMask( _storages[cell.Layer], cell.X, cell.Y, cell.Edge );

				_layerCells[cell.Layer]++;
				total++;
			}
		}

		FilledCells = total;
		Status = Status.Split( "; carpet" )[0] + $"; carpet {total} cells near the camera";

		if ( !_loggedReady && total > 0 )
		{
			_loggedReady = true;
			var layers = string.Join( ", ", Looks.Select( ( l, i ) => $"{l.Name} {_layerCells[i]}" ) );
			Log.Info( $"MapGrass: blade carpet drawing {total} cells ({layers}) within {level.DrawDistance:0} in, blade buffer {_renderer.MaxGrassObjects:N0}" );
		}
	}
}
