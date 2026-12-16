using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// Rubber marks on the road from every <see cref="FourWheelVehicle"/>: burnouts, donuts, drifts, handbrake skids.
/// Purely cosmetic and per machine, from what the host already syncs (<see cref="FourWheelVehicle.WheelspinSlip"/>
/// per wheel, <see cref="FourWheelVehicle.SkidSpeed"/>) and where each wheel is posed.
///
/// Each wheel lays a strip of engine <see cref="Decal"/>s, so the mark takes on the road's own lighting and only
/// darkens what's under it. Each piece is placed once, when the tyre has covered <see cref="SegmentLength"/>, and never touched
/// again (the first version moved, resized and recoloured live decals every frame, which lagged the game,
/// 2026-12-03). A tyre spinning in place lays a few patches on its spot. Marks go after <see cref="MarkLife"/>
/// seconds, and there are never more than <see cref="MaxMarks"/> (the oldest go first).
/// </summary>
public sealed class CarTyreMarks : GameObjectSystem<CarTyreMarks>
{
	/// <summary>
	/// Seconds a mark lasts.
	/// </summary>
	private const float MarkLife = 40f;

	/// <summary>
	/// The most marks at once, across every car.
	/// </summary>
	private const int MaxMarks = 120;

	/// <summary>
	/// Inches of road one decal covers before the next starts.
	/// </summary>
	private const float SegmentLength = 40f;

	/// <summary>
	/// Tyre slip (in/s) that marks the road, and a sideways slide (<see cref="FourWheelVehicle.SkidSpeed"/>) that does.
	/// </summary>
	private const float SpinMarkStart = 150f;
	private const float SlideMarkStart = 300f;

	/// <summary>
	/// How dark a mark is at most (its alpha), and how far above the road the decal sits and reaches into it, inches.
	/// </summary>
	private const float MarkAlpha = 0.85f;
	private const float Lift = 2f;
	private const float ProjectDepth = 8f;

	/// <summary>
	/// No new marks from cars further from the camera than this, inches.
	/// </summary>
	private const float MaxDistance = 5000f;

	private sealed class Mark
	{
		public GameObject Object;
		public float Born;
	}

	private sealed class WheelTrack
	{
		public bool Marking;
		public Vector3 Start;
		public float InPlace;
		public int Patches;
	}

	/// <summary>
	/// A tyre spinning in place lays a patch this often, seconds, and at most this many on one spot.
	/// </summary>
	private const float PatchEvery = 0.8f;
	private const int MaxPatchesPerSpot = 3;

	private readonly Dictionary<FourWheelVehicle, WheelTrack[]> _cars = new();
	private readonly Queue<Mark> _marks = new();

	private static DecalDefinition _definition;

	public CarTyreMarks( Scene scene ) : base( scene )
	{
		if ( Application.IsHeadless || Application.IsDedicatedServer )
			return;

		Listen( Stage.FinishUpdate, 0, Tick, "CarTyreMarks" );
	}

	private void Tick()
	{
		if ( Scene.IsEditor ) return;

		var dt = Time.Delta;
		if ( dt <= 0 ) return;

		foreach ( var gone in _cars.Keys.Where( v => !v.IsValid() ).ToList() )
			_cars.Remove( gone );

		var camera = Scene.Camera;
		foreach ( var vehicle in Scene.GetAll<FourWheelVehicle>() )
		{
			if ( !vehicle.IsValid() || !vehicle.Active ) continue;
			if ( camera.IsValid() && camera.WorldPosition.Distance( vehicle.WorldPosition ) > MaxDistance ) continue;

			UpdateCar( vehicle, dt );
		}

		ExpireMarks();
	}

	private void UpdateCar( FourWheelVehicle vehicle, float dt )
	{
		if ( !_cars.TryGetValue( vehicle, out var tracks ) )
		{
			tracks = [new(), new(), new(), new()];
			_cars[vehicle] = tracks;
		}

		// the slide that isn't just the spin (SkidSpeed is the fastest of both)
		var slip = vehicle.WheelspinSlip;
		var maxSlip = MathF.Max( MathF.Max( MathF.Abs( slip.x ), MathF.Abs( slip.y ) ), MathF.Max( MathF.Abs( slip.z ), MathF.Abs( slip.w ) ) );
		var sliding = vehicle.SkidSpeed > maxSlip + 1f && vehicle.SkidSpeed > SlideMarkStart;

		var scale = MathF.Max( MathF.Abs( vehicle.WorldScale.z ), 0.001f );
		var rotation = vehicle.WorldRotation;

		for ( int i = 0; i < FourWheelVehicle.WheelCount; i++ )
		{
			var track = tracks[i];
			var axle = i < 2 ? vehicle.FrontAxle : vehicle.RearAxle;

			var onGround = vehicle.HasSuspensionState && vehicle.SuspensionTravel[i] < (axle.SpringAdditionalLength - 0.5f) * scale;
			var spinning = MathF.Abs( slip[i] ) > SpinMarkStart;
			if ( !onGround || !vehicle.IsEngineOn || !(spinning || sliding) )
			{
				track.Marking = false;
				continue;
			}

			// the road right under the tyre
			var radius = axle.WheelRadius * scale;
			var centre = vehicle.WheelPosition( i );
			var tr = Scene.Trace.Ray( centre, centre + rotation.Down * (radius * 1.6f) )
				.IgnoreGameObjectHierarchy( vehicle.GameObject.Root )
				.WithoutTags( "player" )
				.Run();

			if ( !tr.Hit )
			{
				track.Marking = false;
				continue;
			}

			var width = MathF.Max( 2f, axle.TyreWidth * scale * 0.8f );
			var contact = tr.HitPosition;
			var strength = spinning
				? VehicleMath.RemapValClamped( MathF.Abs( slip[i] ), SpinMarkStart, SpinMarkStart * 3f, 0.5f, 1f )
				: VehicleMath.RemapValClamped( vehicle.SkidSpeed, SlideMarkStart, SlideMarkStart * 2.5f, 0.5f, 1f );

			if ( !track.Marking )
			{
				// a new strip starts here; nothing is drawn until a piece is finished
				track.Marking = true;
				track.Start = contact;
				track.InPlace = 0;
				continue;
			}

			var travelled = (contact - track.Start).Length;
			if ( travelled > SegmentLength * scale )
			{
				// a finished piece: placed once and never touched again
				CreateMark( track.Start, contact, tr.Normal, width, strength );
				track.Start = contact;
				track.InPlace = 0;
			}
			else if ( travelled < width )
			{
				// a tyre spinning in place: a patch now and then, a few at most on one spot
				track.InPlace += dt;
				if ( track.InPlace > PatchEvery && track.Patches < MaxPatchesPerSpot )
				{
					CreateMark( contact - rotation.Forward * width * 0.6f, contact + rotation.Forward * width * 0.6f, tr.Normal, width, strength );
					track.InPlace = 0;
					track.Patches++;
				}
			}

			if ( travelled >= width )
				track.Patches = 0;
		}
	}

	/// <summary>
	/// Lay one piece of mark from start to end, flat on the road. Decals are placed once and left alone: moving,
	/// resizing or recolouring one every frame is what lagged the game (2026-12-03).
	/// </summary>
	private void CreateMark( Vector3 start, Vector3 end, Vector3 normal, float width, float strength )
	{
		var definition = GetDefinition();
		if ( definition is null ) return;

		var along = end - start;
		along -= normal * along.Dot( normal );
		var length = along.Length;
		var direction = length > 0.5f ? along / length : normal.Cross( Vector3.Left ).Normal;

		var go = new GameObject( true, "tyre mark" );
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		go.WorldPosition = (start + end) * 0.5f + normal * Lift;
		go.WorldRotation = Rotation.LookAt( -normal, direction );

		var decal = go.Components.Create<Decal>();
		decal.Decals = [definition];
		decal.Depth = ProjectDepth;
		decal.Transient = true;
		decal.Rotation = 0f; // the default is a random 0-360 spin (for splats), which scattered the marks into crosswise dashes
		decal.Size = new Vector2( width, MathF.Max( length + width * 0.5f, width * 1.2f ) );
		decal.ColorTint = Color.White.WithAlpha( MarkAlpha * strength );

		_marks.Enqueue( new Mark { Object = go, Born = Time.Now } );

		// the oldest go first
		while ( _marks.Count > MaxMarks )
			_marks.Dequeue().Object?.Destroy();
	}

	/// <summary>
	/// Clear marks away at the end of their life. Oldest first, so only the front of the queue is ever looked at.
	/// </summary>
	private void ExpireMarks()
	{
		var now = Time.Now;
		while ( _marks.Count > 0 && (now - _marks.Peek().Born > MarkLife || !_marks.Peek().Object.IsValid()) )
			_marks.Dequeue().Object?.Destroy();
	}

	/// <summary>
	/// One decal for every mark: a dark rubber strip made here, soft at its sides, with a little streaking along it.
	/// </summary>
	private static DecalDefinition GetDefinition()
	{
		if ( _definition is not null ) return _definition;

		const int width = 16;
		const int height = 64;
		var pixels = new byte[width * height * 4];

		for ( var y = 0; y < height; y++ )
		{
			// soft ends, so overlapping pieces blend into one strip
			var v = (y + 0.5f) / height;
			var ends = MathF.Min( 1f, MathF.Min( v, 1f - v ) / 0.15f ) * 0.4f + 0.6f;

			for ( var x = 0; x < width; x++ )
			{
				var across = MathF.Abs( (x + 0.5f) / width * 2f - 1f );
				var sides = 1f - VehicleMath.RemapValClamped( across, 0.6f, 1f, 0f, 1f );

				// tread streaks: some columns darker than others
				var streak = 0.75f + 0.25f * (((x * 7 + 3) % 5) / 4f);

				var i = (y * width + x) * 4;
				pixels[i] = 14;
				pixels[i + 1] = 14;
				pixels[i + 2] = 14;
				pixels[i + 3] = (byte)(255f * sides * ends * streak);
			}
		}

		var texture = Texture.Create( width, height ).WithDynamicUsage().Finish();
		texture.Update( pixels, 0, 0, width, height );

		_definition = new DecalDefinition
		{
			ColorTexture = texture,
			// 1 x 1: Decal.Size multiplies these (its default is 1,1), so each mark's Size is its real size in
			// inches. With 12 x 40 here the first marks came out 12x too wide and 40x too long ("massive").
			Width = 1,
			Height = 1,
		};

		return _definition;
	}
}
