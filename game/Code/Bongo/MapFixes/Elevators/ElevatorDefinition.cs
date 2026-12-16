/// <summary>
/// One elevator on a map, read from the map's DoorRules (<see cref="DoorRules.Elevators"/>). It is a
/// teleport elevator: each stop is a box (the car's inside at that floor), and a ride moves everyone in
/// the source box to the same spot in the destination box. ElevatorSystem finds the map's door, button
/// and car props by model file name near each stop's box and replaces them (docs/elevators.md).
/// </summary>
public sealed class ElevatorDefinition
{
	/// <summary>
	/// Unique on the map. Also the tooltip label for a restricted elevator: "Police" shows "Police only".
	/// </summary>
	[Property] public string Name { get; set; }

	/// <summary>
	/// Who may call and send it: Public (or Purchasable) is everyone, Government is government jobs,
	/// Jobs is the list in <see cref="Jobs"/>. Anyone standing in the car rides along when a member sends it.
	/// </summary>
	[Property] public DoorAccess Access { get; set; } = DoorAccess.Public;

	/// <summary>For <see cref="DoorAccess.Jobs"/>: comma-separated job resource names or categories, as on DoorArea.</summary>
	[Property] public string Jobs { get; set; }

	/// <summary>
	/// Model file name (no extension) of a car that moves between the stops, like "elevator". Empty when
	/// the map has no car model (each stop is its own room and only the riders move).
	/// </summary>
	[Property] public string CarModel { get; set; }

	/// <summary>At least two. The inside button of a car goes to the next stop in this list, wrapping round.</summary>
	[Property] public List<ElevatorStop> Stops { get; set; } = new();
}

public sealed class ElevatorStop
{
	/// <summary>Shown on the buttons: "Go to Jail".</summary>
	[Property] public string Name { get; set; }

	/// <summary>Centre of the car's inside at this stop, in world units.</summary>
	[Property] public Vector3 Center { get; set; }

	/// <summary>Full width, depth and height of the car's inside. Players whose position is in it ride.</summary>
	[Property] public Vector3 Size { get; set; } = new( 120, 120, 140 );

	/// <summary>
	/// Where the car model's origin goes at this stop. Zero: the car keeps the offset from the box centre
	/// it has at the stop where the map places it.
	/// </summary>
	[Property] public Vector3 CarPosition { get; set; }

	public bool HasCarPosition => !CarPosition.IsNearlyZero();

	/// <summary>Whether a point is in the box grown by <paramref name="margin"/> on every side.</summary>
	public bool Contains( Vector3 position, float margin = 0f )
	{
		var half = new Vector3( MathF.Abs( Size.x ), MathF.Abs( Size.y ), MathF.Abs( Size.z ) ) * 0.5f;
		var d = position - Center;
		return MathF.Abs( d.x ) <= half.x + margin
			&& MathF.Abs( d.y ) <= half.y + margin
			&& MathF.Abs( d.z ) <= half.z + margin;
	}

	/// <summary>Distance from a point to the box, zero inside it.</summary>
	public float DistanceTo( Vector3 position )
	{
		var half = new Vector3( MathF.Abs( Size.x ), MathF.Abs( Size.y ), MathF.Abs( Size.z ) ) * 0.5f;
		var d = position - Center;
		var x = MathF.Max( MathF.Abs( d.x ) - half.x, 0f );
		var y = MathF.Max( MathF.Abs( d.y ) - half.y, 0f );
		var z = MathF.Max( MathF.Abs( d.z ) - half.z, 0f );
		return MathF.Sqrt( x * x + y * y + z * z );
	}
}
