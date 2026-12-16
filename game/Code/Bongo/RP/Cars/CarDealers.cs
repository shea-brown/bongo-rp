using System.IO;

/// <summary>
/// bongo.game: the car dealership on Rockford (docs/cars-dealer-and-ownership.md, sections 3 and 10). Two dealer NPCs
/// stand behind the showroom's sales counter, each behind one of its cash registers, facing the customers; pressing
/// one opens the dealer menu (<see cref="Bongo.RP.UI.DealerMenu"/>). New cars and cars taken out here go in the lot's
/// bays in front of the showroom.
///
/// Every peer builds the dealers itself, never networked (like BankSystem's ATMs): they only stand there, look at
/// whoever is near and open a menu, and every peer sees the same map. The host keeps the positions to check that a
/// purchase comes from someone at the counter. A dedicated server builds no bodies, only the positions.
///
/// Positions, from the map's scene file (2026-12-10, not yet walked in game): the counter's registers are
/// cashregister01 at (-4704,-720,40), (-4416,-716,40) and (-4132,-708,40); the back wall is at y -584, so the dealers
/// stand at y -650 behind the first two. They're only placed when those registers are found, which is how a map
/// other than Rockford gets no dealer. The lot's bays are the five with parking stops at y -1120 (x -4720, -4560,
/// -4400, -3728, -3568; the design doc's seven were the painted lines between them), bay centres at y -1232.
/// </summary>
public sealed class CarDealers : GameObjectSystem<CarDealers>, ISceneStartup
{
	public const string RegisterModel = "cashregister01";

	/// <summary>How far from a dealer the host accepts a purchase (player origin to dealer origin, across the counter).</summary>
	public const float UseReach = 260f;

	/// <summary>Where a taken-out car can be from the dealership to be repaired or stored there.</summary>
	public const float LotReach = 2200f;

	/// <summary>Rockford: each dealer stands this far behind (north of) its register.</summary>
	static readonly Vector2[] RockfordDealerSpots = [new( -4704f, -650f ), new( -4416f, -650f )];

	/// <summary>Rockford: dealers face south, at the customers.</summary>
	const float RockfordDealerYaw = -90f;

	/// <summary>Rockford: the lot's bays, backed in towards the showroom, nose to the street (yaw -90).</summary>
	static readonly Vector3[] RockfordLotBays =
	[
		new( -4720f, -1232f, 0f ), new( -4560f, -1232f, 0f ), new( -4400f, -1232f, 0f ),
		new( -3728f, -1232f, 0f ), new( -3568f, -1232f, 0f ),
	];

	const float RockfordLotYaw = -90f;

	readonly List<Transform> _dealers = new();
	readonly List<GameObject> _bodies = new();
	RealTimeSince _sinceScan = 999f;

	public CarDealers( Scene scene ) : base( scene )
	{
		if ( scene.IsEditor ) return;
		Listen( Stage.StartUpdate, 0, Tick, "CarDealers" );
	}

	void ISceneStartup.OnClientInitialize()
	{
		if ( Application.IsDedicatedServer ) return;

		var ui = Scene.CreateObject();
		ui.Name = "Bongo Car Dealer UI";
		ui.NetworkMode = NetworkMode.Never;
		ui.Components.Create<ScreenPanel>();
		ui.Components.Create<Bongo.RP.UI.DealerMenu>();
	}

	/// <summary>Where the dealers stand, on this peer.</summary>
	public IReadOnlyList<Transform> Dealers => _dealers;

	public bool HasDealers => _dealers.Count > 0;

	void Tick()
	{
		if ( _dealers.Count > 0 || _sinceScan < 5f ) return;
		_sinceScan = 0;
		Scan();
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

	void Scan()
	{
		var registers = new List<Vector3>();
		foreach ( var renderer in Scene.GetAllComponents<ModelRenderer>() )
		{
			var go = renderer.GameObject;
			if ( !go.IsValid() || !MapProps.IsMapObject( go ) ) continue;
			if ( !string.Equals( ModelKey( renderer.Model ), RegisterModel, StringComparison.OrdinalIgnoreCase ) ) continue;
			registers.Add( go.WorldPosition );
		}

		foreach ( var spot in RockfordDealerSpots )
		{
			// the register this dealer stands behind must be there: that's how we know this is Rockford's counter
			var register = registers.FirstOrDefault( x => MathF.Abs( x.x - spot.x ) < 40f && MathF.Abs( x.y - (spot.y - 70f) ) < 60f && MathF.Abs( x.z - 40f ) < 60f );
			if ( register == default ) continue;

			// the floor behind the counter (z 0 on Rockford); a hit as high as the counter top means the trace found
			// the counter, so fall back to the register's height less the counter's
			var floor = FloorAt( new Vector3( spot.x, spot.y, register.z ) ) is { } hit && hit.z < register.z - 20f
				? hit
				: new Vector3( spot.x, spot.y, register.z - 40f );
			_dealers.Add( new Transform( floor, Rotation.FromYaw( RockfordDealerYaw ) ) );
		}

		if ( _dealers.Count == 0 ) return;

		Log.Info( $"[Cars] {_dealers.Count} car dealers at the dealership counter." );

		if ( !Application.IsDedicatedServer )
		{
			foreach ( var dealer in _dealers )
				_bodies.Add( CarDealerNpc.Build( Scene, dealer ) );
		}
	}

	Vector3? FloorAt( Vector3 above )
	{
		var trace = Scene.Trace.Ray( above + Vector3.Up * 10f, above + Vector3.Down * 200f )
			.WithoutTags( "player", "trigger" )
			.Run();

		return trace.Hit ? trace.EndPosition : null;
	}

	/// <summary>The dealer nearest a position within <paramref name="reach"/>, or null.</summary>
	public Transform? DealerNear( Vector3 position, float reach = UseReach )
	{
		Transform? best = null;
		var bestDistance = reach;
		foreach ( var dealer in _dealers )
		{
			var distance = dealer.Position.Distance( position );
			if ( distance > bestDistance ) continue;
			best = dealer;
			bestDistance = distance;
		}

		return best;
	}

	/// <summary>Within reach of the dealership (its lot and service area): for repairs and storing at the dealer.</summary>
	public bool AtDealership( Vector3 position ) => DealerNear( position, LotReach ) is not null;

	/// <summary>
	/// Host: a free bay on the dealership lot, else the nearest free parking bay to the dealers. Null with nowhere free.
	/// </summary>
	public ParkingSpots.Spot? FindLotSpot( GameObject ignore = null )
	{
		if ( _dealers.Count == 0 ) return null;

		var index = 0;
		foreach ( var bay in RockfordLotBays )
		{
			index++;
			var ground = ParkingSpots.Ground( bay );
			if ( ground is null || !ParkingSpots.IsClear( ground.Value, ignore ) ) continue;
			LastBayNumber = index;
			return new ParkingSpots.Spot( ground.Value, RockfordLotYaw );
		}

		LastBayNumber = 0;
		return ParkingSpots.Current?.FindDeliverySpot( _dealers[0].Position, 0f, LotReach );
	}

	/// <summary>The bay number <see cref="FindLotSpot"/> last returned (1-5), 0 for a bay off the lot.</summary>
	public int LastBayNumber { get; private set; }

	public override void Dispose()
	{
		foreach ( var body in _bodies )
			if ( body.IsValid() ) body.Destroy();

		_bodies.Clear();
		_dealers.Clear();
		base.Dispose();
	}
}
