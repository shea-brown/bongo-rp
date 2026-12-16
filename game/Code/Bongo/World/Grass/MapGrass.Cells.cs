using System;
using System.Collections.Generic;
using Sandbox;
using RedSnail.GrassTool;

/// <summary>
/// The coverage: which 32-unit cells of the ground grow grass, how much, and of which kind. Worked out near the camera a
/// 512-unit block at a time, spread over frames, and kept until the camera goes far away.
/// </summary>
public sealed partial class MapGrass
{
	/// <summary>Side of a face bucket and of a block of cells, in inches (16 × 16 of the library's 32-unit cells).</summary>
	const float BucketSize = 512f;

	const float CellSize = GrassStorage.CellSize;
	const int CellsPerBlockSide = (int)(BucketSize / CellSize);

	/// <summary>
	/// Points tested in each cell, as offsets from its corner: a 3 × 3 grid with the outer ones 1.5 units in from the
	/// edges. Blades land anywhere in the cell, so every one of them must be on grass with nothing over it; a cell half
	/// on a lawn and half on pavement grows nothing here, and goes to <see cref="MakeEdgeCell"/> instead.
	/// </summary>
	static readonly float[] SampleOffsets = { 1.5f, 16f, 30.5f };

	/// <summary>How far above a point the prop trace starts, and how close above the grass it stops.</summary>
	const float PropTraceHeight = 100f;
	const float PropTraceGap = 1.5f;

	/// <summary>Work per frame: cells tested, physics traces (each grown cell traces up to 5), and point tests (each a
	/// lookup against the block's faces; 128 × 9, the most the 3 × 3 rule alone could do a frame).</summary>
	const int CellsPerFrame = 128;
	const int TracesPerFrame = 480;
	const int PointsPerFrame = 1152;

	/// <summary>Blocks kept made after the camera leaves, before the furthest are forgotten (they are made again).</summary>
	const int MaxCachedBlocks = 700;

	[ConVar( "bongo.grass_edges", Help = "3D grass in cells a kerb or lawn edge cuts through: 0 whole cells only (a bare strip up to 32 in wide), 1 sunk (the cell's blades sink under the kerb or pavement past the edge and shorten toward it), 2 edge masks (default: exact; the grass library's edge-mask shader, our fork shea-brown/GrassTool, docs/grass.md)." )]
	public static int EdgeMode { get; set; } = 2;

	/// <summary>One grassy cell, ready for <see cref="GrassStorage.SetCell"/>, plus its edge mask (0: none).</summary>
	readonly record struct CellGrass( byte Layer, float X, float Y, float Height, float Density, Vector3 Normal, byte Edge );

	/// <summary>A 512-unit block's cells, made once.</summary>
	sealed class Block
	{
		public int Bx, By;
		public readonly List<CellGrass> Cells = new();
		public int Next;
		public bool Done;
	}

	readonly Dictionary<long, Block> _blocks = new();
	readonly float[] _sampleZ = new float[9];
	Block _working;

	/// <summary>Counts for the log and <c>bongo.grass_info</c>.</summary>
	int _cellsTested, _cellsGrown, _tracesRun, _edgeCellsTried, _edgeCellsGrown;

	void ClearBlocks()
	{
		_blocks.Clear();
		_working = null;
		_cellsTested = 0;
		_cellsGrown = 0;
		_tracesRun = 0;
		_edgeCellsTried = 0;
		_edgeCellsGrown = 0;
	}

	static int BucketOf( float v ) => (int)MathF.Floor( v / BucketSize );

	static long Key( int x, int y ) => ((long)x << 32) | (uint)y;

	static float DistanceToBucket( Vector3 p, int bx, int by )
	{
		var x0 = bx * BucketSize;
		var y0 = by * BucketSize;
		var dx = MathF.Max( 0f, MathF.Max( x0 - p.x, p.x - (x0 + BucketSize) ) );
		var dy = MathF.Max( 0f, MathF.Max( y0 - p.y, p.y - (y0 + BucketSize) ) );
		return MathF.Sqrt( dx * dx + dy * dy );
	}

	/// <summary>
	/// Carry on making the nearest unmade grassy block within <paramref name="reach"/> of the camera, within this
	/// frame's budget. True when a block was finished (the storage needs refilling).
	/// </summary>
	bool MakeBlocksNear( Vector3 camera, float reach )
	{
		if ( _working is null || _working.Done )
		{
			_working = NearestMissing( camera, reach );
			if ( _working is null )
				return false;

			_blocks[Key( _working.Bx, _working.By )] = _working;
		}

		var block = _working;
		var cells = 0;
		var traces = 0;
		var points = 0;
		var total = CellsPerBlockSide * CellsPerBlockSide;

		while ( block.Next < total && cells < CellsPerFrame && traces < TracesPerFrame && points < PointsPerFrame )
		{
			var i = block.Next++;
			var gx = block.Bx * CellsPerBlockSide + i % CellsPerBlockSide;
			var gy = block.By * CellsPerBlockSide + i / CellsPerBlockSide;
			cells++;
			traces += MakeCell( block, gx, gy, ref points );
		}

		_cellsTested += cells;
		_tracesRun += traces;

		if ( block.Next < total )
			return false;

		block.Done = true;
		_working = null;
		return true;
	}

	Block NearestMissing( Vector3 camera, float reach )
	{
		Block best = null;
		var bestDistance = float.MaxValue;
		for ( var bx = BucketOf( camera.x - reach ); bx <= BucketOf( camera.x + reach ); bx++ )
		for ( var by = BucketOf( camera.y - reach ); by <= BucketOf( camera.y + reach ); by++ )
		{
			var key = Key( bx, by );
			if ( _blocks.ContainsKey( key ) || !_grassBuckets.ContainsKey( key ) )
				continue;

			var d = DistanceToBucket( camera, bx, by );
			if ( d > reach || d >= bestDistance )
				continue;

			bestDistance = d;
			best ??= new Block();
			best.Bx = bx;
			best.By = by;
		}

		return best;
	}

	/// <summary>
	/// Test one cell: every sample point on grass with no map surface over it, then nothing static (props: benches, bins,
	/// planters, trunks) over its corners and centre. A cell with some points on open grass and some not is an edge cell
	/// (<see cref="MakeEdgeCell"/>). Returns the physics traces it ran; adds its point tests to <paramref name="points"/>.
	/// </summary>
	int MakeCell( Block block, int gx, int gy, ref int points )
	{
		var bucketKey = Key( block.Bx, block.By );
		if ( !_grassBuckets.TryGetValue( bucketKey, out var faces ) )
			return 0;

		_coverBuckets.TryGetValue( bucketKey, out var cover );

		var edges = Math.Clamp( EdgeMode, 0, 2 );
		var x0 = gx * CellSize;
		var y0 = gy * CellSize;

		// no grass face reaches the cell at all (most of a town block): one look instead of nine
		points++;
		if ( !AnyFaceOver( x0, y0, faces ) )
			return 0;

		var amountSum = 0f;
		GroundFace centreFace = null;
		var zs = _sampleZ;
		var open = 0;
		var openZ = 0f;
		var mixed = false;

		for ( var s = 0; s < 9 && !mixed; s++ )
		{
			var sx = s % 3;
			var sy = s / 3;
			var x = x0 + SampleOffsets[sx];
			var y = y0 + SampleOffsets[sy];
			points++;
			if ( !GrassAt( x, y, faces, out var z, out var amount, out _, out var face ) || Covered( x, y, z, cover ) )
			{
				// whole cells only: one bad point ends it; otherwise an open point seen already makes it an edge cell
				if ( edges == 0 )
					return 0;

				mixed = open > 0;
				continue;
			}

			if ( s > 0 && open == 0 )
			{
				// bad points before the first open one
				mixed = true;
			}

			open++;
			openZ += z;
			zs[s] = z;
			amountSum += amount;
			if ( s == 4 )
				centreFace = face;
		}

		if ( open == 0 )
			return 0;

		if ( mixed )
			return MakeEdgeCell( block, gx, gy, faces, cover, openZ / open, edges, ref points );

		var density = amountSum / 9f;
		if ( density < 0.08f )
			return 0;

		// props and anything else with collision: the four corners and the centre
		var traces = 0;
		for ( var k = 0; k < 5; k++ )
		{
			var sx = k == 4 ? 1 : (k & 1) * 2;
			var sy = k == 4 ? 1 : (k >> 1) * 2;
			traces++;
			if ( PropOver( new Vector3( x0 + SampleOffsets[sx], y0 + SampleOffsets[sy], zs[sy * 3 + sx] ) ) )
				return traces;
		}

		FitCellPlane( zs, out var height, out var normal );
		var layer = LayerFor( centreFace.Kind, OpennessOf( block.Bx, block.By ) );
		block.Cells.Add( new CellGrass( (byte)layer, x0 + CellSize * 0.5f, y0 + CellSize * 0.5f, height, density, normal, 0 ) );
		_cellsGrown++;
		return traces;
	}

	/// <summary>
	/// The plane a whole cell's blades are rooted on (the library roots every blade of a cell on one plane through its
	/// centre), from its 9 sample heights <paramref name="zs"/> (row-major, <see cref="SampleOffsets"/>): the least-squares
	/// slope of the samples, which is the triangle's own slope when they all lie on one triangle of the drawn ground and
	/// the best compromise when a crease of a displacement runs through the cell; then lowered until no sample is below
	/// it, so blades may sink a little at a crease but never float (2026-12-13: a centre height with the whole face's
	/// averaged normal floated up to 6 in on twisted quads). <paramref name="height"/> is the plane at the cell centre.
	/// </summary>
	static void FitCellPlane( float[] zs, out float height, out Vector3 normal )
	{
		// the offsets are symmetric about the centre (-14.5, 0, 14.5), so the slopes separate
		var sxz = 0f;
		var syz = 0f;
		var sxx = 0f;
		for ( var s = 0; s < 9; s++ )
		{
			var dx = SampleOffsets[s % 3] - CellSize * 0.5f;
			var dy = SampleOffsets[s / 3] - CellSize * 0.5f;
			sxz += dx * zs[s];
			syz += dy * zs[s];
			sxx += dx * dx;
		}

		var a = sxz / sxx;
		var b = syz / sxx;
		var slope = MathF.Sqrt( a * a + b * b );
		if ( slope > MaxSlope )
		{
			a *= MaxSlope / slope;
			b *= MaxSlope / slope;
		}

		height = float.MaxValue;
		for ( var s = 0; s < 9; s++ )
		{
			var dx = SampleOffsets[s % 3] - CellSize * 0.5f;
			var dy = SampleOffsets[s / 3] - CellSize * 0.5f;
			height = MathF.Min( height, zs[s] - a * dx - b * dy );
		}

		normal = new Vector3( -a, -b, 1f ).Normal;
	}

	/// <summary>True if any grass face's bounds overlap the cell at (<paramref name="x0"/>, <paramref name="y0"/>).</summary>
	bool AnyFaceOver( float x0, float y0, List<int> faces )
	{
		foreach ( var index in faces )
		{
			var face = _grassFaces[index];
			if ( face.MaxX >= x0 && face.MinX <= x0 + CellSize && face.MaxY >= y0 && face.MinY <= y0 + CellSize )
				return true;
		}

		return false;
	}

	/// <summary>Anything static with collision over a grass point, from <see cref="PropTraceHeight"/> down to just above it.</summary>
	bool PropOver( Vector3 at )
	{
		var tr = Scene.Trace.Ray( at + Vector3.Up * PropTraceHeight, at + Vector3.Up * PropTraceGap )
			.IgnoreDynamic()
			.WithoutTags( "player", "trigger", "ragdoll", "debris" )
			.Run();

		return tr.Hit;
	}

	// ---- Edge cells (2026-12-10, we: blades stopped a cell short of kerbs) ----
	//
	// The library can't place grass in part of a cell: its 32-unit grid is fixed, and a cell's blades land anywhere in
	// it. So a cell a kerb or lawn edge cuts through is tested on a finer grid, and then either
	// 1 (sunk): its plane, which the library roots every blade on, is tilted and lowered so that every blade past the
	//   edge is buried under the surface there (pavement, road, kerb top), while those on the lawn stand on it, shorter
	//   toward the edge. A kerb or step taller than the blades hides them as they are, with no tilt; or
	// 2 (masks): blades past a straight line through the cell are dropped by the library's shader. That needs a small
	//   library change (the edge byte in the cell's unused top 8 bits; docs/grass.md, "Edges"); the pinned library
	//   ignores the byte and would spill the blades over the edge.

	/// <summary>The fine grid: 8 × 8 points, 4 units apart, 2 in from the cell's edges.</summary>
	const int FineSteps = 8;
	const float FineStart = 2f;
	const float FineStep = 4f;

	/// <summary>A surface on or over the grass up to this high is taken as solid down to it (kerbs, steps, slabs); a
	/// higher one (an overhang, a roof) hides nothing but the ground itself.</summary>
	const float SolidCover = 16f;

	/// <summary>How far below the lawn the road or pavement beside it is still looked for (a kerb drop).</summary>
	const float EdgeDrop = 24f;

	/// <summary>Sunk blades end at least this far below the surface they're under.</summary>
	const float HideMargin = 0.5f;

	/// <summary>Steepest plane an edge cell may get (1: 45°; the library's slope limit is set at 0.6, about 53°).</summary>
	const float MaxSlope = 1f;

	/// <summary>Edge cells showing less grass than this share of a full cell aren't grown (their blades are mostly hidden).</summary>
	const float MinEdgeShare = 0.1f;

	/// <summary>Edge masks: the line stops this far short of the first point that must go, in steps of
	/// <see cref="EdgeMaskStep"/> from the cell centre (level 16 is through it), along one of 8 directions.</summary>
	const float EdgeMaskSafety = 1f;
	const float EdgeMaskStep = 1.5f;
	const int EdgeMaskLevelZero = 16;

	/// <summary>What is at a point of an edge cell.</summary>
	enum EdgeState : byte
	{
		/// <summary>Grass with nothing over it.</summary>
		Open,

		/// <summary>Grass under a surface, or other ground beside the grass: blades rooted at least their height below
		/// <see cref="EdgePoint.Ceiling"/> are hidden.</summary>
		Under,

		/// <summary>Nothing to hide blades under (a drop, or ground we don't read).</summary>
		Bare,
	}

	struct EdgePoint
	{
		public float X, Y, Z, Ceiling, Amount;
		public EdgeState State;
		public GroundFace Face;

		/// <summary>Normal of the drawn triangle under an open or covered grass point.</summary>
		public Vector3 Normal;
	}

	readonly List<EdgePoint> _edgePoints = new();
	readonly EdgePoint[] _fine = new EdgePoint[FineSteps * FineSteps];

	/// <summary>Tilts tried for a sunk cell, on top of the lawn's own slope: none, then 16 directions × 7 steepnesses.</summary>
	static readonly Vector2[] SlopeTries = MakeSlopeTries();

	static Vector2[] MakeSlopeTries()
	{
		float[] steepness = { 0.06f, 0.12f, 0.2f, 0.3f, 0.42f, 0.56f, 0.75f };
		var tries = new List<Vector2> { Vector2.Zero };
		for ( var d = 0; d < 16; d++ )
		{
			var angle = d * MathF.PI / 8f;
			foreach ( var s in steepness )
				tries.Add( new Vector2( MathF.Cos( angle ) * s, MathF.Sin( angle ) * s ) );
		}

		return tries.ToArray();
	}

	EdgePoint Probe( float x, float y, float zRef, List<int> faces, List<int> cover, ref int points )
	{
		points++;
		var p = new EdgePoint { X = x, Y = y };
		if ( GrassAt( x, y, faces, out var z, out var amount, out var normal, out var face ) )
		{
			p.Z = z;
			p.Amount = amount;
			p.Face = face;
			p.Normal = normal;
			if ( !LowestCover( x, y, z, cover, out var coverZ ) )
			{
				p.State = EdgeState.Open;
				return p;
			}

			p.State = EdgeState.Under;
			p.Ceiling = coverZ - z <= SolidCover ? coverZ : z;
			return p;
		}

		p.Z = zRef;
		if ( SurfaceBetween( x, y, zRef - EdgeDrop, zRef + SolidCover, cover, out var surfaceZ ) )
		{
			p.State = EdgeState.Under;
			p.Ceiling = surfaceZ;
			return p;
		}

		p.State = EdgeState.Bare;
		return p;
	}

	/// <summary>
	/// A cell with open grass on part of it: test it on the fine grid (plus the midpoint of every open/not-open pair of
	/// neighbours, so the edge is placed to 2 units), trace props over its open corners and centre as a whole cell does,
	/// then fit a sunk plane or an edge mask (<see cref="EdgeMode"/>). Returns the traces it ran.
	/// </summary>
	int MakeEdgeCell( Block block, int gx, int gy, List<int> faces, List<int> cover, float zRef, int mode, ref int points )
	{
		_edgeCellsTried++;
		var x0 = gx * CellSize;
		var y0 = gy * CellSize;
		var cx = x0 + CellSize * 0.5f;
		var cy = y0 + CellSize * 0.5f;

		var fine = _fine;
		for ( var j = 0; j < FineSteps; j++ )
		for ( var i = 0; i < FineSteps; i++ )
			fine[j * FineSteps + i] = Probe( x0 + FineStart + i * FineStep, y0 + FineStart + j * FineStep, zRef, faces, cover, ref points );

		var pts = _edgePoints;
		pts.Clear();
		pts.AddRange( fine );

		for ( var j = 0; j < FineSteps; j++ )
		for ( var i = 0; i < FineSteps; i++ )
		{
			var p = fine[j * FineSteps + i];
			if ( i + 1 < FineSteps && (p.State == EdgeState.Open) != (fine[j * FineSteps + i + 1].State == EdgeState.Open) )
				pts.Add( Probe( p.X + FineStep * 0.5f, p.Y, zRef, faces, cover, ref points ) );

			if ( j + 1 < FineSteps && (p.State == EdgeState.Open) != (fine[(j + 1) * FineSteps + i].State == EdgeState.Open) )
				pts.Add( Probe( p.X, p.Y + FineStep * 0.5f, zRef, faces, cover, ref points ) );
		}

		// the open point nearest the centre says what kind of grass this is and how the lawn slopes
		var nearest = -1;
		var nearestDistance = float.MaxValue;
		var bare = false;
		for ( var k = 0; k < pts.Count; k++ )
		{
			var p = pts[k];
			bare |= p.State == EdgeState.Bare;
			if ( p.State != EdgeState.Open )
				continue;

			var d = (p.X - cx) * (p.X - cx) + (p.Y - cy) * (p.Y - cy);
			if ( d < nearestDistance )
			{
				nearestDistance = d;
				nearest = k;
			}
		}

		if ( nearest < 0 || (bare && mode == 1) )
			return 0;

		// props over the open corners and centre of the fine grid, as a whole cell
		var traces = 0;
		for ( var k = 0; k < 5; k++ )
		{
			var i = k == 4 ? FineSteps / 2 : (k & 1) * (FineSteps - 1);
			var j = k == 4 ? FineSteps / 2 : (k >> 1) * (FineSteps - 1);
			var p = fine[j * FineSteps + i];
			if ( p.State != EdgeState.Open )
				continue;

			traces++;
			if ( PropOver( new Vector3( p.X, p.Y, p.Z ) ) )
				return traces;
		}

		// the lawn's slope: the drawn triangle under the open point nearest the centre
		var face = pts[nearest].Face;
		var lawn = pts[nearest].Normal;
		var layer = LayerFor( face.Kind, OpennessOf( block.Bx, block.By ) );
		var look = Looks[(int)layer];
		var heightScale = Math.Clamp( HeightScale, 0.05f, 20f );
		var hide = look.HeightMax * heightScale + HideMargin;
		var mean = (look.HeightMin + look.HeightMax) * 0.5f * heightScale;

		float height, share, density;
		Vector3 normal;
		byte edge = 0;
		if ( mode == 2 )
		{
			if ( !FitEdgeMask( pts, cx, cy, lawn, hide, out height, out edge, out share, out density ) )
				return traces;

			normal = lawn;
		}
		else
		{
			if ( !FitSunkPlane( pts, cx, cy, lawn, hide, mean, out height, out normal, out share, out density ) )
				return traces;
		}

		if ( share < MinEdgeShare || density < 0.08f )
			return traces;

		block.Cells.Add( new CellGrass( (byte)layer, cx, cy, height, density, normal, edge ) );
		_cellsGrown++;
		_edgeCellsGrown++;
		return traces;
	}

	/// <summary>
	/// The best plane for a sunk edge cell: the lawn's slope plus each of <see cref="SlopeTries"/>, each as high as it
	/// can go with no open point's blades floating and every other point's blades at least <paramref name="hide"/> under
	/// its surface; best is the one showing the most blade (how far each open point's blades stand above the lawn, at
	/// the mean blade height <paramref name="mean"/>). <paramref name="share"/>: that over a full cell's.
	/// </summary>
	static bool FitSunkPlane( List<EdgePoint> pts, float cx, float cy, Vector3 lawn, float hide, float mean,
		out float height, out Vector3 normal, out float share, out float density )
	{
		height = 0;
		normal = lawn;
		share = 0;
		density = 0;

		var a0 = -lawn.x / lawn.z;
		var b0 = -lawn.y / lawn.z;
		var best = 0f;
		var found = false;

		foreach ( var tilt in SlopeTries )
		{
			var a = a0 + tilt.x;
			var b = b0 + tilt.y;
			if ( a * a + b * b > MaxSlope * MaxSlope )
				continue;

			var c = float.MaxValue;
			foreach ( var p in pts )
			{
				var bound = p.State == EdgeState.Open ? p.Z : p.Ceiling - hide;
				c = MathF.Min( c, bound - a * (p.X - cx) - b * (p.Y - cy) );
			}

			var shown = 0f;
			foreach ( var p in pts )
			{
				if ( p.State != EdgeState.Open )
					continue;

				var depth = p.Z - (c + a * (p.X - cx) + b * (p.Y - cy));
				shown += MathF.Max( 0f, mean - MathF.Max( depth, 0f ) );
			}

			if ( shown <= best )
				continue;

			best = shown;
			found = true;
			height = c;
			normal = new Vector3( -a, -b, 1f ).Normal;
		}

		if ( !found )
			return false;

		share = best / (mean * pts.Count);

		var amount = 0f;
		var open = 0;
		foreach ( var p in pts )
		{
			if ( p.State != EdgeState.Open )
				continue;

			amount += p.Amount;
			open++;
		}

		density = amount / open;
		return true;
	}

	/// <summary>
	/// The best edge mask: on the lawn's own plane, the line (one of 8 directions, 45° apart, at a level in
	/// <see cref="EdgeMaskStep"/>s from the centre) that keeps the most open points and none whose blades would show where
	/// they shouldn't (points not open, unless their blades are hidden anyway under a kerb or step taller than them).
	/// <paramref name="edge"/> packs it for the shader: direction in bits 0-2, level (1-31) in bits 3-7; 0 is no mask.
	/// </summary>
	static bool FitEdgeMask( List<EdgePoint> pts, float cx, float cy, Vector3 lawn, float hide,
		out float height, out byte edge, out float share, out float density )
	{
		edge = 0;
		share = 0;
		density = 0;

		var a = -lawn.x / lawn.z;
		var b = -lawn.y / lawn.z;
		height = float.MaxValue;
		foreach ( var p in pts )
		{
			if ( p.State == EdgeState.Open )
				height = MathF.Min( height, p.Z - a * (p.X - cx) - b * (p.Y - cy) );
		}

		if ( height == float.MaxValue )
			return false;

		var bestKept = 0;
		var bestAmount = 0f;
		for ( var d = 0; d < 8; d++ )
		{
			var angle = d * MathF.PI / 4f;
			var dx = MathF.Cos( angle );
			var dy = MathF.Sin( angle );

			var limit = float.MaxValue;
			foreach ( var p in pts )
			{
				if ( p.State == EdgeState.Open )
					continue;

				var hidden = p.State == EdgeState.Under && height + a * (p.X - cx) + b * (p.Y - cy) <= p.Ceiling - hide;
				if ( !hidden )
					limit = MathF.Min( limit, (p.X - cx) * dx + (p.Y - cy) * dy - EdgeMaskSafety );
			}

			var level = 0;
			var keep = float.MaxValue;
			if ( limit != float.MaxValue )
			{
				level = Math.Min( (int)MathF.Floor( limit / EdgeMaskStep ) + EdgeMaskLevelZero, 31 );
				if ( level < 1 )
					continue;

				keep = (level - EdgeMaskLevelZero) * EdgeMaskStep;
			}

			var kept = 0;
			var amount = 0f;
			foreach ( var p in pts )
			{
				if ( p.State != EdgeState.Open || (p.X - cx) * dx + (p.Y - cy) * dy > keep )
					continue;

				kept++;
				amount += p.Amount;
			}

			if ( kept <= bestKept )
				continue;

			bestKept = kept;
			bestAmount = amount;
			edge = level == 0 ? (byte)0 : (byte)((level << 3) | d);

			// nothing needs masking: every direction keeps everything
			if ( level == 0 )
				break;
		}

		if ( bestKept == 0 )
			return false;

		share = (float)bestKept / pts.Count;
		density = bestAmount / bestKept;
		return true;
	}

	/// <summary>
	/// Write an edge mask into the top byte of a cell the storage already holds (the library's <c>Cell.Packed</c> keeps
	/// bits 24-31 unused; <see cref="GrassStorage.SetCell"/> clears them). Same cell lookup as the library's.
	/// </summary>
	static void SetEdgeMask( GrassStorage storage, float x, float y, byte edge )
	{
		const int res = GrassStorage.ChunkResolution;
		var cellX = (int)MathF.Floor( x / CellSize );
		var cellY = (int)MathF.Floor( y / CellSize );
		var coord = new GrassStorage.ChunkCoord( FloorDiv( cellX, res ), FloorDiv( cellY, res ) );
		if ( !storage.Chunks.TryGetValue( coord, out var cells ) )
			return;

		var index = Mod( cellY, res ) * res + Mod( cellX, res );
		cells[index].Packed = (cells[index].Packed & 0x00FFFFFFu) | ((uint)edge << 24);
	}

	static int FloorDiv( int a, int b ) => a >= 0 ? a / b : ~(~a / b);

	static int Mod( int a, int b )
	{
		var r = a % b;
		return r < 0 ? r + b : r;
	}

	/// <summary>Forget blocks far behind the camera once there are many (they're made again if it comes back).</summary>
	void ForgetFarBlocks( Vector3 camera, float distance )
	{
		if ( _blocks.Count <= MaxCachedBlocks )
			return;

		var far = distance * 2f + BucketSize;
		var forget = new List<long>();
		foreach ( var (key, block) in _blocks )
		{
			if ( block != _working && DistanceToBucket( camera, block.Bx, block.By ) > far )
				forget.Add( key );
		}

		foreach ( var key in forget )
			_blocks.Remove( key );
	}
}
