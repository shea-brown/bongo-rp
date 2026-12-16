/// <summary>
/// bongo.game: where things stand around a meth lab, in the lab's own space, the same on every peer (and on a dedicated
/// server): the table top, the beaker, the two spots on the table the batch is poured into, and the cooling rack beside
/// the table with its shelves (docs/crime-launch-plan.md, "Hands-on meth").
///
/// The rack is Facepunch's stock bar rack <see cref="RackModel"/>, a sheet-pan rack. Read from its compiled model's
/// physics hulls (2026-12-14, decoding the vmdl_c's PHYS block): 41.8 wide (x), 33.7 deep (y), 73 tall; four corner posts;
/// a solid bottom board with its top at 12.96; then pairs of side rails (front and back, along x, at y +/-14.9, each 2.2
/// wide) with their tops at 23.79, 31.76, 39.73, 47.71 and 55.68 (8 apart, 5.6 clear between a rail and the next); and a
/// top frame at 73. A tray rests across a pair of rails, so trays are 38 by 30 (<see cref="MethTray.Size"/>): wider than
/// the rails' inner gap (27.7), inside the posts (40 by 30.1). The shelves are found again from the model's collision at
/// runtime (the measured heights are the fallback), so a changed model still lines up.
///
/// Unlike the old dressing, the rack has collision: a local child of the lab with the rack model's collider, so it's part
/// of the lab's body on the host (trays rest on its rails, it moves with the lab) and players bump into it everywhere.
/// </summary>
public sealed partial class MethLab
{
	/// <summary>Stock: Facepunch's kitchen bar rack, the cooling rack beside every lab (on the side away from the gas cylinder).</summary>
	public const string RackModel = "models/sbox/kitchen/kitchen_shelving/kitchen_shelving_02.vmdl";

	/// <summary>The rack's shelf tops in its model space, measured from its physics hulls (used if they can't be read at runtime).</summary>
	static readonly float[] MeasuredShelves = [12.96f, 23.79f, 31.76f, 39.73f, 47.71f, 55.68f];

	sealed class Layout
	{
		public BBox Table;
		public bool HasRack;
		public Model Rack;
		public Transform RackTransform;
		public BBox RackBox;
		public List<Transform> Slots = new();
	}

	static Layout _layout;

	static Layout Geometry => _layout ??= BuildLayout();

	/// <summary>The table's box in the lab's space (its top is <c>Maxs.z</c>).</summary>
	public static BBox TableBox => Geometry.Table;

	/// <summary>The rack's shelves, bottom first: where a tray's base centre sits on each, in the lab's space.</summary>
	public static IReadOnlyList<Transform> RackSlots => Geometry.Slots;

	public static bool HasRack => Geometry.HasRack;

	/// <summary>The rack's box in the lab's space (for the steam over it, and the HUD).</summary>
	public static BBox RackBox => Geometry.RackBox;

	/// <summary>Where the beaker stands: the table's far end from the trays.</summary>
	public static Vector3 BeakerSpot
	{
		get
		{
			var t = TableBox;
			return new Vector3( MathF.Max( t.Center.x, t.Maxs.x - 11f ), t.Center.y, t.Maxs.z );
		}
	}

	/// <summary>Tray <paramref name="index"/> of <paramref name="count"/> on the table (its base centre): side by side across the table, at the end away from the beaker.</summary>
	public static Vector3 TableSpot( int index, int count )
	{
		var t = TableBox;
		var size = MethTray.Size;
		var x = MathF.Min( t.Center.x, t.Mins.x + size.x * 0.5f + 1.5f );
		var step = size.y + 2f;
		var y = t.Center.y + (index - (Math.Max( 1, count ) - 1) * 0.5f) * step;
		return new Vector3( x, y, t.Maxs.z + 0.1f );
	}

	static Layout BuildLayout()
	{
		var layout = new Layout();

		var stock = Model.Load( StockLabModel );
		layout.Table = stock is { IsError: false } ? stock.Bounds : new BBox( new Vector3( -30, -32, 0 ), new Vector3( 33, 32, 41 ) );

		var model = Model.Load( RackModel );
		if ( model is not { IsError: false } ) return layout;

		// natural size unless that's silly (kept 40-90 units tall)
		var size = model.Bounds.Size;
		var scale = size.z > 90f ? 80f / size.z : size.z < 40f ? 60f / MathF.Max( 1f, size.z ) : 1f;
		var t = layout.Table;
		var origin = new Vector3(
			t.Center.x - model.Bounds.Center.x * scale,
			t.Mins.y - model.Bounds.Maxs.y * scale - 3f,
			t.Mins.z - model.Bounds.Mins.z * scale );

		layout.HasRack = true;
		layout.Rack = model;
		layout.RackTransform = new Transform( origin, Rotation.Identity, scale );
		layout.RackBox = new BBox( origin + model.Bounds.Mins * scale, origin + model.Bounds.Maxs * scale );

		var shelves = FindRackShelves( model );
		if ( shelves.Count < 2 ) shelves = MeasuredShelves.ToList();

		// the tray's base centre over the rack's middle, on each shelf
		var middle = new Vector3( model.Bounds.Center.x, model.Bounds.Center.y, 0f );
		foreach ( var z in shelves )
			layout.Slots.Add( new Transform( origin + new Vector3( middle.x, middle.y, z ) * scale + Vector3.Up * 0.05f, Rotation.Identity ) );

		return layout;
	}

	/// <summary>
	/// Shelf tops from the rack's collision (model space): a level board covering a good part of the footprint, or a pair
	/// of level rails along x on opposite sides at the same height. The top frame doesn't count. Empty if unreadable.
	/// </summary>
	static List<float> FindRackShelves( Model model )
	{
		var bounds = model.PhysicsBounds.Size.LengthSquared > 1f ? model.PhysicsBounds : model.Bounds;
		var footprint = MathF.Max( 1f, bounds.Size.x * bounds.Size.y );
		var pieces = new List<BBox>();

		try
		{
			foreach ( var part in model.Physics?.Parts ?? [] )
			{
				var t = part.Transform;
				foreach ( var hull in part.Hulls )
				{
					var box = default( BBox );
					var any = false;
					foreach ( var line in hull.GetLines() )
					{
						foreach ( var p in new[] { t.PointToWorld( line.Start ), t.PointToWorld( line.End ) } )
						{
							box = any ? box.AddPoint( p ) : new BBox( p, p );
							any = true;
						}
					}

					if ( any && box.Size.z <= 4f ) pieces.Add( box );
				}
			}
		}
		catch ( Exception ex )
		{
			Log.Warning( $"[Drugs] Couldn't read the meth rack's collision ({ex.Message}); using the measured shelves." );
			return new();
		}

		var shelves = new List<float>();
		foreach ( var group in pieces.GroupBy( x => (int)MathF.Round( x.Maxs.z ) ) )
		{
			var top = group.Max( x => x.Maxs.z );
			if ( top > bounds.Mins.z + bounds.Size.z * 0.92f ) continue;

			var board = group.Any( x => x.Size.x * x.Size.y >= footprint * 0.25f );
			var rails = group.Where( x => x.Size.x >= bounds.Size.x * 0.6f && x.Size.y <= bounds.Size.y * 0.2f ).ToList();
			var pair = rails.Any( x => x.Center.y < bounds.Center.y - bounds.Size.y * 0.25f ) && rails.Any( x => x.Center.y > bounds.Center.y + bounds.Size.y * 0.25f );
			if ( board || pair ) shelves.Add( top );
		}

		shelves.Sort();
		return shelves;
	}

	GameObject _rackObject;

	/// <summary>Every peer: the cooling rack beside the table, a local child with the rack's collider (and its model, where something draws).</summary>
	void BuildRack()
	{
		if ( _rackObject.IsValid() || !HasRack ) return;

		var layout = Geometry;
		var go = Scene.CreateObject();
		go.Name = "Lab cooling rack";
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		go.NetworkMode = NetworkMode.Never;
		go.SetParent( GameObject, false );
		go.LocalTransform = layout.RackTransform;

		var collider = go.Components.Create<ModelCollider>();
		collider.Model = layout.Rack;

		if ( !Application.IsDedicatedServer )
			go.Components.Create<ModelRenderer>().Model = layout.Rack;

		_rackObject = go;
	}

	protected override void OnStart()
	{
		BuildRack();
	}
}
