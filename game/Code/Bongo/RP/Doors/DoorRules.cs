/// <summary>
/// Who may use the doors in parts of one map. MapDoors spawns a RoleplayDoor for every door the map
/// ships; before it goes out on the network, the source door's position is looked up here and the
/// first area that contains it decides the door: public (the spawn lobby), government, a list of jobs
/// (the police station), or purchasable at another price. Doors in no area stay purchasable at the
/// prefab's price. One .rpdoors file per map under Assets/bongo/rp/doors.
/// It also holds the map's jail cells (LawSystem), elevators (ElevatorSystem) and glass types per building
/// (BuildingGlass), since those are per-map places tied to the same buildings and the map lookup is the fiddly part.
/// Likewise the yards where called-in cars aren't left (NoDeliveryAreas), the barrier arms (Barriers) and the motor
/// pools where jobs take their vehicles (MotorPools, run by MotorPoolSystem), and where the drug buyer stands
/// (DrugBuyerSpots, DrugBuyerSystem).
/// </summary>
[AssetType( Name = "RP Door Rules", Extension = "rpdoors", Category = "Bongo RP", Flags = AssetTypeFlags.NoEmbedding )]
public sealed class DoorRules : GameResource
{
	/// <summary>
	/// Map idents these rules apply to. The host and the client can name the same map differently
	/// (package ident, Workshop id), so list every name it goes by.
	/// </summary>
	[Property] public List<string> Maps { get; set; } = new();

	/// <summary>Checked in order; the first area containing a door wins.</summary>
	[Property] public List<DoorArea> Areas { get; set; } = new();

	/// <summary>
	/// Where arrested players appear, one point per cell, a little above the floor. LawSystem fills the
	/// least occupied cell and turns the player to face the middle of the cell block. Empty means the
	/// map has no jail: arrested players serve their time disarmed at an ordinary spawn point.
	/// </summary>
	[Property, Group( "Jail" )] public List<Vector3> JailCells { get; set; } = new();

	/// <summary>
	/// The map's elevators (ElevatorSystem, docs/elevators.md): per elevator who may use it and its stops,
	/// each a box around the car's inside at that floor. The map's door, button and car props near each
	/// box are found by model name and replaced.
	/// </summary>
	[Property, Group( "Elevators" )] public List<ElevatorDefinition> Elevators { get; set; } = new();

	/// <summary>
	/// Building boxes with a glass type (docs/glass.md, "Glass types"): the first box containing a pane's centre
	/// decides whether it's ordinary, laminated or bulletproof glass; panes in no box are ordinary. Read on every
	/// peer when the map's glass is built (<see cref="BuildingGlass"/>), so a change needs a map reload.
	/// </summary>
	[Property, Group( "Glass" )] public List<GlassArea> GlassAreas { get; set; } = new();

	/// <summary>
	/// Boxes where a called-in car is never delivered (<see cref="ParkingSpots"/>, <see cref="KerbsideSpots"/>): fenced
	/// and gated yards a car can't drive out of, like the police lot behind its barrier arm (2026-12-10). Job-only
	/// and government door areas are left out already; these are for yards that hold no door of their own.
	/// </summary>
	[Property, Group( "Cars" )] public List<MapBox> NoDeliveryAreas { get; set; } = new();

	/// <summary>
	/// The map's barrier arms (<see cref="BarrierGates"/>): each static arm prop is replaced by one that lifts when a
	/// member of its jobs comes near, and stays down for everyone else.
	/// </summary>
	[Property, Group( "Barriers" )] public List<BarrierDefinition> Barriers { get; set; } = new();

	/// <summary>
	/// Where jobs take their vehicles for free (<see cref="MotorPoolSystem"/>, docs/cars-dealer-and-ownership.md section 8):
	/// the police station garage now, the hospital's ambulance bay later. Each is an NPC, the jobs it serves, the
	/// vehicles it hands out and the bays they appear in. Read every few seconds, so moving the NPC or a bay works
	/// without a restart.
	/// </summary>
	[Property, Group( "Cars" )] public List<MotorPoolDefinition> MotorPools { get; set; } = new();

	/// <summary>
	/// Where the drug buyer may stand (<see cref="DrugBuyerSystem"/>, docs/crime-launch-plan.md slice A): back alleys,
	/// usually a dumpster. He picks one of these every <c>bongo.drugs.buyer_move_minutes</c> and stands at the nearest
	/// clear spot within a few metres of it, so a point on the dumpster itself is fine. Empty: the code's own list for
	/// Rockford (<see cref="DrugBuyerSystem"/>), none on other maps.
	/// </summary>
	[Property, Group( "Crime" )] public List<MapSpot> DrugBuyerSpots { get; set; } = new();

	public DoorArea FindArea( Vector3 position ) => Areas?.FirstOrDefault( x => x is not null && x.Contains( position ) );

	/// <summary>
	/// Whether a called-in car may not be left at <paramref name="position"/>: in a job-only or government area (the
	/// police station, the hospital) or in one of the <see cref="NoDeliveryAreas"/>.
	/// </summary>
	public bool IsNoDelivery( Vector3 position )
	{
		if ( FindArea( position ) is { Access: DoorAccess.Jobs or DoorAccess.Government } )
			return true;

		return NoDeliveryAreas?.Any( x => x is not null && x.Contains( position ) ) ?? false;
	}

	public bool AppliesTo( string mapName )
	{
		var wanted = NormalizeMap( mapName );
		return wanted is not null && (Maps?.Any( x => NormalizeMap( x ) == wanted ) ?? false);
	}

	/// <summary>The rules for a map, or null when it has none.</summary>
	public static DoorRules ForMap( string mapName )
	{
		if ( string.IsNullOrWhiteSpace( mapName ) )
			return null;

		return ResourceLibrary.GetAll<DoorRules>().FirstOrDefault( x => x.AppliesTo( mapName ) );
	}

	/// <summary>
	/// The rules for the map loaded in <paramref name="scene"/>, by the same name MapDoors uses: the
	/// MapInstance's map, else the launch map.
	/// </summary>
	public static DoorRules ForScene( Scene scene )
	{
		var map = scene?.GetAllComponents<MapInstance>().FirstOrDefault( x => !string.IsNullOrWhiteSpace( x.MapName ) );
		return ForMap( map?.MapName ?? LaunchArguments.Map );
	}

	/// <summary>"emrald.rockford#local", "Emrald.Rockford", "emrald.rockford" and its Workshop id all compare equal.</summary>
	static string NormalizeMap( string name ) => MapIdents.Normalize( name );
}

/// <summary>A named box on a map, in world units.</summary>
public sealed class MapBox
{
	/// <summary>For logs and the docs, like "Police lot".</summary>
	[Property] public string Name { get; set; }

	[Property] public Vector3 Center { get; set; }

	/// <summary>Full width, depth and height of the box, in world units.</summary>
	[Property] public Vector3 Size { get; set; } = new( 256, 256, 256 );

	public bool Contains( Vector3 position )
	{
		var half = Size * 0.5f;
		var d = position - Center;
		return MathF.Abs( d.x ) <= MathF.Abs( half.x )
			&& MathF.Abs( d.y ) <= MathF.Abs( half.y )
			&& MathF.Abs( d.z ) <= MathF.Abs( half.z );
	}
}

/// <summary>A named point on a map, with the way something there faces (<see cref="DoorRules.DrugBuyerSpots"/>).</summary>
public sealed class MapSpot
{
	/// <summary>What players are told, like "the alley behind the supermarket".</summary>
	[Property] public string Name { get; set; }

	[Property] public Vector3 Position { get; set; }

	/// <summary>Degrees; 0 faces +X. Ignored where the code picks a facing itself.</summary>
	[Property] public float Yaw { get; set; }
}

/// <summary>One barrier arm on a map (<see cref="DoorRules.Barriers"/>, <see cref="BarrierGates"/>).</summary>
public sealed class BarrierDefinition
{
	/// <summary>For logs, like "Police lot".</summary>
	[Property] public string Name { get; set; }

	/// <summary>The arm prop's model file name without extension, like "pdarm".</summary>
	[Property] public string Model { get; set; }

	/// <summary>Where the map places the arm prop (its origin). The prop with that model nearest this point is used.</summary>
	[Property] public Vector3 Position { get; set; }

	/// <summary>Who lifts it by coming near: Jobs (the list in <see cref="Jobs"/>), Government, or Public (everyone).</summary>
	[Property] public DoorAccess Access { get; set; } = DoorAccess.Jobs;

	/// <summary>For <see cref="DoorAccess.Jobs"/>: comma-separated job resource names or categories, as on DoorArea.</summary>
	[Property] public string Jobs { get; set; }

	/// <summary>How near (across the ground, from the middle of the lowered arm) a member has to come for it to lift.</summary>
	[Property] public float Radius { get; set; } = 500f;
}

/// <summary>One motor pool (<see cref="DoorRules.MotorPools"/>, <see cref="MotorPoolSystem"/>).</summary>
public sealed class MotorPoolDefinition
{
	/// <summary>Shown on the NPC and its menu, and names the pool on its cars: "Police motor pool". Keep it unique.</summary>
	[Property] public string Name { get; set; }

	/// <summary>Who takes vehicles here: comma-separated job resource names or categories, as on a door; empty means government.</summary>
	[Property] public string Jobs { get; set; }

	/// <summary>The vehicles it hands out: comma-separated <see cref="CarCatalog"/> ids, like "saba95_police".</summary>
	[Property] public string Vehicles { get; set; }

	/// <summary>Where the NPC stands (its feet; the floor is found below this) and which way it faces.</summary>
	[Property] public Vector3 NpcPosition { get; set; }

	[Property] public float NpcYaw { get; set; }

	/// <summary>The NPC's clothes, .clothing paths; empty for a plain shirt and trousers.</summary>
	[Property] public List<string> NpcClothing { get; set; } = new();

	/// <summary>A material icon for the NPC's prompt and the menu, like "local_police".</summary>
	[Property] public string Icon { get; set; } = "local_police";

	/// <summary>Where vehicles appear: the first clear bay, in this order.</summary>
	[Property] public List<MotorPoolBay> Bays { get; set; } = new();

	/// <summary>The pool's yard: a car left empty in here goes back on its own, and "Return" works from in here.</summary>
	[Property] public MapBox ReturnArea { get; set; }

	/// <summary>The vehicle ids in <see cref="Vehicles"/>, trimmed.</summary>
	public IEnumerable<string> VehicleIds => (Vehicles ?? "").Split( ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries );
}

/// <summary>A motor pool's parking bay: the middle of the bay on the ground, and the way a car in it faces.</summary>
public sealed class MotorPoolBay
{
	[Property] public Vector3 Position { get; set; }

	[Property] public float Yaw { get; set; }
}

public enum DoorAccess
{
	/// <summary>Anyone can buy it; <see cref="DoorArea.Price"/> overrides the price when above zero.</summary>
	Purchasable,

	/// <summary>Never locked, never owned.</summary>
	Public,

	/// <summary>Locked at start; only government jobs use and lock it.</summary>
	Government,

	/// <summary>Locked at start; only the jobs in <see cref="DoorArea.Jobs"/> use and lock it.</summary>
	Jobs,

	/// <summary>
	/// A shop run by NPC clerks (the gas stations, the supermarket): like <see cref="Public"/>, never locked or owned,
	/// but the door says "Shop" (2026-12-10: odd that they're "listed as public doors"). Restaurants are
	/// players' places and stay <see cref="Purchasable"/>.
	/// </summary>
	Shop,
}

public sealed class DoorArea
{
	/// <summary>Shown on the door's tooltip, like "Police Station".</summary>
	[Property] public string Name { get; set; }

	[Property] public Vector3 Center { get; set; }

	/// <summary>Full width, depth and height of the box, in world units.</summary>
	[Property] public Vector3 Size { get; set; } = new( 256, 256, 256 );

	[Property] public DoorAccess Access { get; set; }

	/// <summary>
	/// For <see cref="DoorAccess.Jobs"/>: comma-separated job resource names (the .jobdef file name,
	/// like "civil_protection") or job categories (like "Government").
	/// </summary>
	[Property] public string Jobs { get; set; }

	/// <summary>For <see cref="DoorAccess.Purchasable"/>: the price, or 0 to keep the prefab's.</summary>
	[Property] public int Price { get; set; }

	public bool Contains( Vector3 position )
	{
		var half = Size * 0.5f;
		var d = position - Center;
		return MathF.Abs( d.x ) <= MathF.Abs( half.x )
			&& MathF.Abs( d.y ) <= MathF.Abs( half.y )
			&& MathF.Abs( d.z ) <= MathF.Abs( half.z );
	}

	/// <summary>Host, before the door is network-spawned.</summary>
	public void ApplyTo( RoleplayDoor door )
	{
		if ( door is null )
			return;

		door.AreaName = Name;

		switch ( Access )
		{
			case DoorAccess.Public:
				door.IsPublic = true;
				break;

			case DoorAccess.Shop:
				door.IsPublic = true;
				door.IsShop = true;
				break;

			case DoorAccess.Government:
				door.IsGovernment = true;
				break;

			case DoorAccess.Jobs:
				door.AllowedJobs = Jobs;
				break;

			default:
				if ( Price > 0 )
					door.PurchasePrice = Price;
				break;
		}

		// RoleplayDoor.OnStart locks restricted doors too; doing it here means the door goes out
		// on the network already locked.
		if ( door.IsRestricted && door.Door.IsValid() )
			door.Door.IsLocked = true;
	}
}
