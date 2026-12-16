using System.IO;

/// <summary>
/// bongo.game: where a car's fuel door is, for the hands-on pump (<see cref="FuelNozzle"/>,
/// docs/cars-dealer-and-ownership.md, "Built: hands-on refuelling"). No car model has a fuel port of its own, so it's a
/// point in the car's local space (x forward, y left, z up): from <see cref="Offsets"/> by body model name, else
/// worked out from the body's bounds (the rear quarter, on the left, at shoulder height). Same answer on every peer.
/// </summary>
public static class FuelPort
{
	/// <summary>
	/// Per body model (file name without extension). The Saba95 (body x -89.7..89.7, y -42.9..42.9, z 0..60.3; rear wheel
	/// at x -58.8, z 12, radius about 15, read in play 2026-12-10): above the back of the rear wheel arch, on the driver's
	/// (left) side, at the waist line, a hair outside the panel.
	/// </summary>
	public static readonly Dictionary<string, Vector3> Offsets = new( StringComparer.OrdinalIgnoreCase )
	{
		["saba95"] = new Vector3( -68f, 43.5f, 34f ),
	};

	/// <summary>The fuel door in the car's local space.</summary>
	public static Vector3 LocalPosition( GameObject car )
	{
		if ( !car.IsValid() ) return default;

		var renderer = BodyRenderer( car );
		var key = ModelKey( renderer?.Model );
		if ( key is not null && Offsets.TryGetValue( key, out var offset ) ) return offset;

		// no entry: the body's bounds, from the model (local) or the box collider
		BBox bounds;
		if ( renderer?.Model is { IsError: false } model && renderer.GameObject == car )
			bounds = model.Bounds;
		else if ( car.GetComponent<BoxCollider>() is { } box )
			bounds = BBox.FromPositionAndSize( box.Center, box.Scale );
		else
			bounds = BBox.FromPositionAndSize( new Vector3( 0, 0, 30 ), new Vector3( 180, 86, 60 ) );

		var size = bounds.Size;
		return new Vector3( bounds.Mins.x + size.x * 0.12f, bounds.Maxs.y + 0.5f, bounds.Mins.z + size.z * 0.56f );
	}

	/// <summary>The fuel door in world space.</summary>
	public static Vector3 WorldPosition( GameObject car ) => car.IsValid() ? car.WorldTransform.PointToWorld( LocalPosition( car ) ) : default;

	/// <summary>Straight out of the car at the fuel door (the side it's on), in world space.</summary>
	public static Vector3 WorldOutward( GameObject car )
	{
		if ( !car.IsValid() ) return Vector3.Up;
		var local = LocalPosition( car );
		return local.y >= 0 ? car.WorldRotation.Left : car.WorldRotation.Right;
	}

	static ModelRenderer BodyRenderer( GameObject car )
	{
		var own = car.GetComponent<ModelRenderer>();
		if ( own.IsValid() && own.Model is { IsError: false } ) return own;

		// the largest renderer that isn't a person in it
		return car.GetComponentsInChildren<ModelRenderer>()
			.Where( x => x.Model is { IsError: false } && x.GameObject.Root.GetComponent<Player>() is null && x.GetComponentInParent<Player>() is null )
			.MaxBy( x => x.Model.Bounds.Size.LengthSquared );
	}

	static string ModelKey( Model model )
	{
		var path = model?.ResourcePath;
		if ( string.IsNullOrEmpty( path ) ) path = model?.Name;
		if ( string.IsNullOrEmpty( path ) ) return null;

		var name = Path.GetFileNameWithoutExtension( path );
		if ( name.EndsWith( "_c", StringComparison.OrdinalIgnoreCase ) ) name = name[..^2];
		return name;
	}
}
