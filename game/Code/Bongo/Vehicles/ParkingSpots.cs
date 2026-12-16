using System.IO;

/// <summary>
/// bongo.game: where a called-in car can be delivered (docs/cars-dealer-and-ownership.md, section 5). The map's own
/// parking bays: every parking stop prop (parkingstop1) is the back of a bay, and the bay's centre is
/// <see cref="BayDepth"/> in front of or behind it, whichever side the painted bay lines (the
/// ocrp_urban_parking decals) are on.
///
/// Rockford, read from its scene file 2026-12-10: 103 stops (the design doc's 206 counted each prop twice, once for
/// its renderer and once for its collider) and 208 bay-line decals. The stops don't agree which way they face (about
/// half point into their bay, half out of it), hence the decal check; with no decals near, the side with nothing in
/// the way wins. Stops inside job-only door areas (the police station, the hospital) and the map's no-delivery yards
/// (<see cref="DoorRules.NoDeliveryAreas"/>: the police lot) are left out.
///
/// Host only. A car is placed backed into the bay, nose out.
/// </summary>
public sealed class ParkingSpots : GameObjectSystem<ParkingSpots>
{
	public const string StopModel = "parkingstop1";
	public const string BayDecal = "urban_parking";

	/// <summary>From a stop to the middle of its bay (Rockford's dealership lot: stops at y -1120, bay lines at -1232).</summary>
	public const float BayDepth = 112f;

	public readonly record struct Spot( Vector3 Position, float Yaw );

	readonly List<Spot> _spots = new();
	RealTimeSince _sinceScan = 999f;
	int _scans;

	public ParkingSpots( Scene scene ) : base( scene )
	{
		if ( scene.IsEditor ) return;
		Listen( Stage.StartUpdate, 0, Tick, "ParkingSpots" );
	}

	public IReadOnlyList<Spot> Spots => _spots;

	void Tick()
	{
		if ( !Networking.IsHost ) return;

		// the map streams in after the scene starts; look a few times, then stop once we have bays
		if ( _spots.Count > 0 && _scans >= 3 ) return;
		if ( _sinceScan < 10f ) return;
		_sinceScan = 0;
		_scans++;
		Scan();
	}

	static string FileKey( string path )
	{
		if ( string.IsNullOrEmpty( path ) ) return null;
		var name = Path.GetFileNameWithoutExtension( path );
		if ( name.EndsWith( "_c", StringComparison.OrdinalIgnoreCase ) ) name = name[..^2];
		return name;
	}

	void Scan()
	{
		var stops = new List<(Vector3 Position, Vector3 Forward)>();
		foreach ( var renderer in Scene.GetAllComponents<ModelRenderer>() )
		{
			var go = renderer.GameObject;
			if ( !go.IsValid() || !MapProps.IsMapObject( go ) ) continue;

			var key = FileKey( renderer.Model?.ResourcePath ) ?? FileKey( renderer.Model?.Name );
			if ( !string.Equals( key, StopModel, StringComparison.OrdinalIgnoreCase ) ) continue;

			// one stop can carry a renderer and a collider; keep it once
			var position = go.WorldPosition;
			if ( stops.Any( x => x.Position.Distance( position ) < 4f ) ) continue;

			stops.Add( (position, go.WorldRotation.Forward.WithZ( 0 ).Normal) );
		}

		var lines = new List<Vector3>();
		foreach ( var decal in Scene.GetAllComponents<Decal>() )
		{
			if ( !decal.IsValid() || decal.Decals is null ) continue;
			if ( !decal.Decals.Any( x => x is not null && (x.ResourcePath ?? x.ResourceName ?? "").Contains( BayDecal, StringComparison.OrdinalIgnoreCase ) ) ) continue;
			lines.Add( decal.WorldPosition );
		}

		var rules = DoorRules.ForScene( Scene );

		_spots.Clear();
		foreach ( var (position, forward) in stops )
		{
			if ( forward.Length < 0.5f ) continue;

			// which side of the stop the bay is: the side its painted lines are on
			var side = 0f;
			foreach ( var line in lines )
			{
				var delta = line - position;
				if ( MathF.Abs( delta.z ) > 60f || delta.WithZ( 0 ).Length > 250f ) continue;
				side += delta.WithZ( 0 ).Dot( forward );
			}

			Vector3 into;
			if ( side > 1f ) into = forward;
			else if ( side < -1f ) into = -forward;
			else into = IsClear( position + forward * BayDepth ) || !IsClear( position - forward * BayDepth ) ? forward : -forward;

			var centre = position + into * BayDepth;

			// job-only and government areas (the police station, the hospital) and gated yards (the police lot: its
			// bay at (-8560,-6240) was outside the station's box, and a delivery there was trapped behind the barrier
			// arm, 2026-12-10) aren't delivery spots
			if ( rules is not null && rules.IsNoDelivery( centre ) ) continue;

			// backed in: the tail at the stop, the nose to the aisle
			var yaw = MathF.Atan2( into.y, into.x ).RadianToDegree();
			_spots.Add( new Spot( centre, yaw ) );
		}

		if ( _spots.Count > 0 )
			Log.Info( $"[Cars] {_spots.Count} parking bays for deliveries ({stops.Count} stops, {lines.Count} bay lines)." );
	}

	/// <summary>
	/// Host: nothing that moves stands in a car's space here (cars, players, props, NPCs). The map's static geometry
	/// doesn't count; the floor and bay furniture belong there.
	/// </summary>
	public static bool IsClear( Vector3 centre, GameObject ignore = null )
	{
		var scene = Game.ActiveScene;
		if ( scene is null ) return false;

		foreach ( var go in scene.FindInPhysics( new Sphere( centre + Vector3.Up * 48f, 95f ) ) )
		{
			if ( !go.IsValid() || go.Tags.Has( "trigger" ) ) continue;
			if ( ignore.IsValid() && go.Root == ignore.Root ) continue;
			if ( ToolMode.IsWorldObject( go ) ) continue;

			var root = go.Root;
			var moving = root.GetComponent<Rigidbody>() is not null || root.GetComponent<Player>() is not null
				|| root.GetComponent<FourWheelVehicle>() is not null || root.GetComponentInChildren<Sandbox.Npcs.BaseNpc>() is not null;
			if ( !moving && MapProps.IsMapObject( go ) ) continue;

			return false;
		}

		return true;
	}

	/// <summary>
	/// Host: the ground under a point, for putting a car down. Null when there's nothing within reach below.
	/// </summary>
	public static Vector3? Ground( Vector3 point )
	{
		var scene = Game.ActiveScene;
		var trace = scene.Trace.Ray( point + Vector3.Up * 120f, point + Vector3.Down * 400f )
			.WithoutTags( "player", "trigger" )
			.Run();

		if ( !trace.Hit ) return null;

		// a car or prop isn't ground
		if ( trace.GameObject.IsValid() && trace.GameObject.Root.GetComponent<Rigidbody>() is not null ) return null;
		return trace.EndPosition;
	}

	/// <summary>
	/// Host: a free bay for a delivery to <paramref name="target"/>: the nearest at least <paramref name="minDistance"/>
	/// away (so the car doesn't appear on top of you) within <paramref name="maxDistance"/>; failing that the nearest
	/// free one at any distance (unless <paramref name="anyDistance"/> is false). Null with no free bay (or no bays on
	/// this map).
	/// </summary>
	public Spot? FindDeliverySpot( Vector3 target, float minDistance = 350f, float maxDistance = 3000f, bool anyDistance = true )
	{
		Spot? nearestFree = null;
		var rules = DoorRules.ForScene( Scene );

		foreach ( var spot in _spots.OrderBy( x => x.Position.Distance( target ) ) )
		{
			var distance = spot.Position.Distance( target );

			// sorted: past the range with something in hand (or nothing wanted past it), nothing better is coming
			if ( distance > maxDistance && (nearestFree is not null || !anyDistance) ) break;

			// checked again here as well as at the scan, in case the rules changed since (a data edit in the editor)
			if ( rules is not null && rules.IsNoDelivery( spot.Position ) ) continue;
			if ( !IsClear( spot.Position ) || Ground( spot.Position ) is null ) continue;

			if ( distance >= minDistance && distance <= maxDistance ) return spot;
			nearestFree ??= spot;
		}

		return nearestFree;
	}
}
