/// <summary>
/// bongo.game: a place at the side of the street for a called-in car, when no parking bay is near (2026-12-10:
/// "it could spawn on the side of the street"). Found by tracing the ground around the player, host only, once per
/// delivery; nothing is kept.
///
/// A kerb is a step up of <see cref="MinStep"/> to <see cref="MaxStep"/> units from road to pavement (Rockford: roads
/// at z 0, pavements at z 8; up north at 536 and 544). Looked for along the world axes only, which is how Rockford's
/// streets run; a curved kerb is never used. A spot must have:
/// <list type="bullet">
/// <item>flat road under the whole car, with the car <see cref="KerbGap"/> off the kerb;</item>
/// <item>the kerb running straight along the car's whole length (no driveway, corner or dropped kerb);</item>
/// <item>more road beside it (a lane to drive off in, not a strip between a kerb and a wall);</item>
/// <item>nothing overhead within <see cref="Headroom"/> (not indoors or under a bridge), and nothing standing in the
/// car's space, map props included;</item>
/// <item>not in a job-only or government area or a no-delivery yard (<see cref="DoorRules.IsNoDelivery"/>: the
/// police lot has a kerb along its fence).</item>
/// </list>
/// The car faces along the kerb with the kerb on its right, the way traffic parks on Rockford's right-hand roads.
/// </summary>
public static class KerbsideSpots
{
	public const float MinStep = 3f;
	public const float MaxStep = 20f;

	/// <summary>Half the car's width plus a little: room for the widest catalogue car.</summary>
	const float HalfWidth = 48f;

	/// <summary>Half the car's length plus a little (the Saba is 176 long).</summary>
	const float HalfLength = 120f;

	/// <summary>Between the kerb face and the car's side.</summary>
	const float KerbGap = 10f;

	/// <summary>Road wanted beyond the car's outer side.</summary>
	const float LaneWidth = 110f;

	/// <summary>Where the far side is looked at for a step down (the two Rockford roads by the police station are 448 and 512 wide, kerb to kerb).</summary>
	const float FarSide = 300f;

	const float Headroom = 250f;

	/// <summary>Spacing of the samples around each ring, and of the rings.</summary>
	const float SampleSpacing = 96f;
	const float RingSpacing = 150f;

	/// <summary>How far above or below the player the road may be.</summary>
	const float MaxHeightDifference = 160f;

	static readonly Vector3[] Directions = [Vector3.Forward, Vector3.Backward, Vector3.Left, Vector3.Right];
	static readonly float[] Lengthwise = [-HalfLength, 0f, HalfLength];
	static readonly float[] Crosswise = [-HalfWidth, HalfWidth];

	/// <summary>
	/// Host: the nearest kerbside spot at least <paramref name="minDistance"/> from <paramref name="target"/> (so the
	/// car doesn't appear on the player) and at most <paramref name="maxDistance"/>, searched in rings outwards. Null
	/// when there's none.
	/// </summary>
	public static ParkingSpots.Spot? Find( Vector3 target, float minDistance = 300f, float maxDistance = 1500f, GameObject ignore = null )
	{
		var scene = Game.ActiveScene;
		if ( scene is null ) return null;

		var rules = DoorRules.ForScene( scene );

		for ( var radius = minDistance; radius <= maxDistance; radius += RingSpacing )
		{
			var samples = Math.Max( 8, (int)MathF.Ceiling( MathF.PI * 2f * radius / SampleSpacing ) );
			ParkingSpots.Spot? best = null;
			var bestDistance = float.MaxValue;

			for ( var i = 0; i < samples; i++ )
			{
				var angle = MathF.PI * 2f * i / samples;
				var sample = target + new Vector3( MathF.Cos( angle ), MathF.Sin( angle ), 0f ) * radius;

				if ( TryAt( scene, rules, target, sample, ignore ) is not { } spot ) continue;

				var distance = spot.Position.Distance( target );
				if ( distance < minDistance || distance > maxDistance || distance >= bestDistance ) continue;

				best = spot;
				bestDistance = distance;
			}

			// rings go outwards: the first ring with a spot holds the nearest (give or take a ring's width)
			if ( best is not null ) return best;
		}

		return null;
	}

	/// <summary>A spot at the kerb nearest a sample point on the road, or null.</summary>
	static ParkingSpots.Spot? TryAt( Scene scene, DoorRules rules, Vector3 target, Vector3 sample, GameObject ignore )
	{
		if ( GroundZ( scene, sample, target.z ) is not { } road ) return null;

		foreach ( var toKerb in Directions )
		{
			// a step up within a car's width of the sample, toward the kerb
			if ( GroundZ( scene, sample + toKerb * 64f, road ) is not { } beyond || !IsStep( beyond - road ) ) continue;

			// where the step is, to 8 units
			var kerb = 64f;
			for ( var t = 8f; t <= 64f; t += 8f )
			{
				if ( GroundZ( scene, sample + toKerb * t, road ) is { } z && z - road > MinStep * 0.5f )
				{
					kerb = t;
					break;
				}
			}

			var kerbLine = sample.WithZ( road ) + toKerb * (kerb - 4f);
			var centre = kerbLine - toKerb * (HalfWidth + KerbGap);
			if ( IsSpot( scene, rules, centre, toKerb, road, ignore ) )
			{
				// the kerb on the car's right: forward = the kerb direction turned a quarter left
				var yaw = MathF.Atan2( toKerb.x, -toKerb.y ).RadianToDegree();
				return new ParkingSpots.Spot( centre, yaw );
			}
		}

		return null;
	}

	static bool IsStep( float rise ) => rise >= MinStep && rise <= MaxStep;

	static bool IsSpot( Scene scene, DoorRules rules, Vector3 centre, Vector3 toKerb, float road, GameObject ignore )
	{
		if ( rules is not null && rules.IsNoDelivery( centre ) ) return false;

		var along = new Vector3( -toKerb.y, toKerb.x, 0f );

		foreach ( var s in Lengthwise )
		{
			// flat road under both sides of the car
			foreach ( var w in Crosswise )
			{
				if ( GroundZ( scene, centre + along * s + toKerb * w, road ) is not { } z || MathF.Abs( z - road ) > 3f ) return false;
			}

			// the kerb runs the car's whole length: pavement just past it
			var pavement = GroundZ( scene, centre + along * s + toKerb * (HalfWidth + KerbGap + 16f), road );
			if ( pavement is not { } p || !IsStep( p - road ) ) return false;
		}

		// a lane beside the car
		if ( GroundZ( scene, centre - toKerb * (HalfWidth + LaneWidth), road ) is not { } lane || MathF.Abs( lane - road ) > 3f ) return false;

		// and no kerb down a little further out: that would make this a raised pavement or a plaza, with the road beyond
		if ( GroundZ( scene, centre - toKerb * FarSide, road ) is { } far && IsStep( road - far ) ) return false;

		// open above: not inside a building or under a bridge
		var up = scene.Trace.Ray( centre + Vector3.Up * 40f, centre + Vector3.Up * Headroom )
			.WithoutTags( "player", "trigger" )
			.Run();
		if ( up.Hit ) return false;

		// nothing in the car's space, from above the kerb's height to the roof (map props too)
		var half = new Vector3( MathF.Abs( along.x ) * HalfLength + MathF.Abs( toKerb.x ) * HalfWidth, MathF.Abs( along.y ) * HalfLength + MathF.Abs( toKerb.y ) * HalfWidth, 25f );
		var box = scene.Trace.Box( new BBox( -half, half ), centre + Vector3.Up * 46f, centre + Vector3.Up * 47f )
			.WithoutTags( "trigger" )
			.Run();
		if ( box.Hit || box.StartedSolid ) return false;

		return ParkingSpots.IsClear( centre, ignore );
	}

	/// <summary>The height of the static ground under a point, near <paramref name="near"/>; null on anything that moves, or nothing.</summary>
	static float? GroundZ( Scene scene, Vector3 point, float near )
	{
		var trace = scene.Trace.Ray( point.WithZ( near + MaxHeightDifference ), point.WithZ( near - MaxHeightDifference ) )
			.WithoutTags( "player", "trigger" )
			.Run();

		if ( !trace.Hit || trace.StartedSolid ) return null;
		if ( trace.Normal.z < 0.9f ) return null;

		var go = trace.GameObject;
		if ( go.IsValid() && (go.Root.GetComponent<Rigidbody>() is not null || go.Root.GetComponent<FourWheelVehicle>() is not null) ) return null;

		return trace.EndPosition.z;
	}
}
