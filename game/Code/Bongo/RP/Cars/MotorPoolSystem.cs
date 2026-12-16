using Sandbox.UI;

/// <summary>
/// bongo.game: job vehicles from a motor pool (docs/cars-dealer-and-ownership.md section 8, "Built: police motor pool").
/// 2026-12-13, playing Civil Protection: "we need to have an NPC in the garage of the police station ... where
/// police officers can get their vehicles from", and emergency vehicles only for the job.
///
/// A pool is data in the map's rules file (<see cref="DoorRules.MotorPools"/>): an NPC, the jobs it serves, the
/// vehicles it hands out (<see cref="CarCatalog"/> ids) and the bays they appear in. The police station garage is the
/// first; the hospital's ambulance bay is one more entry once there's an ambulance model.
/// <list type="bullet">
/// <item>Press the NPC (<see cref="MotorPoolNpc"/>), pick a vehicle (<see cref="Bongo.RP.UI.MotorPoolMenu"/>): it's
/// free, full of fuel, lights and siren working, in the first clear bay. One per player: taking another sends the
/// first back, unless someone's in it.</item>
/// <item>Not owned, not saved. Anyone in the pool's jobs can drive it and lock or unlock it; nobody else may take the
/// wheel, locked or not (<see cref="RpVehicle.JobAccess"/>, <see cref="RpVehicle.MayDrive"/>).</item>
/// <item>It goes back by itself: left empty in the pool's yard for <see cref="ReturnSeconds"/> after it's been used,
/// empty anywhere for <see cref="AbandonMinutes"/>, or as soon as it's empty once its taker has left the server or
/// changed job. "Return" at the NPC takes it back at once from the yard.</item>
/// <item>Destroyed: the city pays; the taker gets another after <see cref="WreckCooldown"/>. The shell is cleared
/// after <see cref="WreckClearSeconds"/>.</item>
/// </list>
/// Every peer reads the pools and builds the NPCs itself (never networked, like the dealers); the host runs the cars.
/// The rules are read every <see cref="ReadInterval"/> seconds, so an NPC or a bay moved in the .rpdoors file moves
/// without a restart.
/// </summary>
public sealed class MotorPoolSystem : GameObjectSystem<MotorPoolSystem>, ISceneStartup
{
	// ---- settings ----

	[Title( "Dealer Sells Emergency Cars" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 77 )]
	[ConVar( "bongo.cars.dealer_emergency", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "The car dealer sells emergency vehicles (the Saba interceptor) to anyone. Off: they're job-only, from the motor pools." )]
	public static bool DealerSellsEmergency { get; set; } = false;

	[Title( "Job Car Return Time" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 78 ), Range( 5, 600 ), Step( 5 )]
	[ConVar( "bongo.cars.pool_return_seconds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds a used job car stands empty in its motor pool's yard before it goes back." )]
	public static float ReturnSeconds { get; set; } = 30f;

	[Title( "Job Car Abandon Time" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 79 ), Range( 1, 60 ), Step( 1 )]
	[ConVar( "bongo.cars.pool_abandon_minutes", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Minutes a job car stands empty anywhere before it goes back to its motor pool." )]
	public static float AbandonMinutes { get; set; } = 5f;

	[Title( "Job Car Wreck Cooldown" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 80 ), Range( 0, 1800 ), Step( 10 )]
	[ConVar( "bongo.cars.pool_wreck_cooldown", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds before someone whose job car was destroyed can take another." )]
	public static float WreckCooldown { get; set; } = 180f;

	/// <summary>How far from the NPC the host accepts a request (player origin to NPC origin).</summary>
	public const float UseReach = 220f;

	/// <summary>A destroyed job car's shell is cleared after this long, if nobody's in it.</summary>
	public const float WreckClearSeconds = 180f;

	/// <summary>A pool with no <see cref="MotorPoolDefinition.ReturnArea"/>: its yard is this far around the NPC.</summary>
	const float DefaultYardRadius = 1500f;

	const float ReadInterval = 2f;

	// ---- the pools, on every peer ----

	/// <summary>One pool as this peer read it: its definition and where its NPC stands (on the floor).</summary>
	public sealed class Pool
	{
		public MotorPoolDefinition Def { get; init; }
		public Transform Npc { get; init; }
		public string Name => Def.Name.Trim();
	}

	List<Pool> _pools = new();
	readonly List<GameObject> _bodies = new();
	string _signature;
	string _npcSignature;
	RealTimeSince _sinceRead = ReadInterval;

	// ---- the cars, on the host ----

	sealed class JobCar
	{
		public GameObject Car;
		public RpVehicle Vehicle;
		public string Pool;
		public long Taker;
		public bool Used;
		public bool Occupied;
		public RealTimeSince SinceOccupied;
		public bool Wrecked;
		public RealTimeSince SinceWrecked;
	}

	readonly List<JobCar> _cars = new();
	readonly Dictionary<long, RealTimeUntil> _cooldowns = new();
	RealTimeSince _sinceTick;
	RealTimeSince _sinceLink;

	public MotorPoolSystem( Scene scene ) : base( scene )
	{
		if ( scene.IsEditor ) return;
		Listen( Stage.StartUpdate, 31, Tick, "MotorPoolSystem" );
	}

	void ISceneStartup.OnClientInitialize()
	{
		if ( Application.IsDedicatedServer ) return;

		var ui = Scene.CreateObject();
		ui.Name = "Bongo Motor Pool UI";
		ui.NetworkMode = NetworkMode.Never;
		ui.Components.Create<ScreenPanel>();
		ui.Components.Create<Bongo.RP.UI.MotorPoolMenu>();
	}

	/// <summary>The pools on this map, as this peer read them.</summary>
	public IReadOnlyList<Pool> Pools => _pools;

	public Pool Find( string name ) =>
		string.IsNullOrWhiteSpace( name ) ? null : _pools.FirstOrDefault( x => string.Equals( x.Name, name.Trim(), StringComparison.OrdinalIgnoreCase ) );

	/// <summary>Whether a player's job may take vehicles from <paramref name="pool"/>.</summary>
	public static bool IsMember( PlayerData data, Pool pool ) =>
		data.IsValid() && pool is not null && RoleplayDoor.IsJobMember( data.CurrentJob, pool.Def.Jobs );

	/// <summary>Whether a position is in the pool's yard (its return area).</summary>
	public static bool InYard( Pool pool, Vector3 position )
	{
		if ( pool is null ) return false;

		var box = pool.Def.ReturnArea;
		if ( box is not null && box.Size.x != 0f && box.Size.y != 0f ) return box.Contains( position );

		return position.Distance( pool.Npc.Position ) < DefaultYardRadius;
	}

	/// <summary>The vehicles a pool hands out, from the catalogue; ids it doesn't know are skipped.</summary>
	public static IEnumerable<CarEntry> VehiclesOf( Pool pool ) =>
		pool is null ? Enumerable.Empty<CarEntry>() : pool.Def.VehicleIds.Select( CarCatalog.Get ).Where( x => x is not null );

	void Tick()
	{
		if ( _sinceRead >= ReadInterval )
		{
			_sinceRead = 0;
			ReadPools();
		}

		if ( !Networking.IsHost || _sinceTick < 0.5f ) return;
		_sinceTick = 0;

		if ( _sinceLink >= 2f )
		{
			_sinceLink = 0;
			LinkStrayCars();
		}

		UpdateCars();
	}

	// ---- reading the pools and building the NPCs ----

	static string Signature( MotorPoolDefinition def ) =>
		$"{def.Name};{def.Jobs};{def.Vehicles};{def.Icon};{NpcSignature( def )};{def.ReturnArea?.Center};{def.ReturnArea?.Size};"
		+ string.Join( ";", (def.Bays ?? new()).Where( x => x is not null ).Select( x => $"{x.Position}@{x.Yaw}" ) );

	static string NpcSignature( MotorPoolDefinition def ) =>
		$"{def.Name}|{def.Icon}|{def.NpcPosition}|{def.NpcYaw}|{string.Join( ",", def.NpcClothing ?? new() )}";

	void ReadPools()
	{
		var map = Scene.GetAllComponents<MapInstance>().FirstOrDefault();
		if ( map is not null && !map.IsLoaded ) return;

		var defs = (DoorRules.ForScene( Scene )?.MotorPools ?? new())
			.Where( x => x is not null && !string.IsNullOrWhiteSpace( x.Name ) )
			.ToList();

		var signature = string.Join( "|", defs.Select( Signature ) );
		if ( signature == _signature ) return;
		_signature = signature;

		var pools = new List<Pool>();
		foreach ( var def in defs )
		{
			if ( pools.Any( x => string.Equals( x.Name, def.Name.Trim(), StringComparison.OrdinalIgnoreCase ) ) )
			{
				Log.Warning( $"[Cars] Two motor pools are called '{def.Name}'; the second is ignored." );
				continue;
			}

			var floor = FloorAt( def.NpcPosition ) ?? def.NpcPosition;
			pools.Add( new Pool { Def = def, Npc = new Transform( floor, Rotation.FromYaw( def.NpcYaw ) ) } );
		}

		_pools = pools;

		if ( pools.Count > 0 )
			Log.Info( $"[Cars] Motor pools: {string.Join( "; ", pools.Select( x => $"{x.Name} ({x.Def.Bays?.Count ?? 0} bays, {string.Join( ", ", VehiclesOf( x ).Select( v => v.Id ) )}, NPC at {x.Npc.Position:0})" ) )}." );

		// the bodies only change when an NPC does, so a bay moved in the file doesn't make them blink
		var npcSignature = string.Join( "|", defs.Select( NpcSignature ) );
		if ( npcSignature == _npcSignature ) return;
		_npcSignature = npcSignature;

		DestroyBodies();
		if ( Application.IsDedicatedServer ) return;

		foreach ( var pool in pools )
			_bodies.Add( MotorPoolNpc.Build( Scene, pool ) );
	}

	Vector3? FloorAt( Vector3 feet )
	{
		var trace = Scene.Trace.Ray( feet + Vector3.Up * 60f, feet + Vector3.Down * 200f )
			.WithoutTags( "player", "trigger", MotorPoolNpc.Tag )
			.Run();

		return trace.Hit ? trace.EndPosition : null;
	}

	void DestroyBodies()
	{
		foreach ( var body in _bodies )
			if ( body.IsValid() ) body.Destroy();

		_bodies.Clear();
	}

	// ---- host: helpers ----

	static PlayerData FindData( long steamId ) => steamId == 0 ? null : PlayerData.All.FirstOrDefault( x => x.IsValid() && x.SteamId == steamId );

	static void Tell( PlayerData data, string icon, Color color, string text, float seconds = 4f )
	{
		if ( data?.Network.Owner is { } connection ) Notices.SendNotice( connection, icon, color, text, seconds );
	}

	static void Refuse( PlayerData data, string text ) => Tell( data, "block", Color.Red, text, 3f );

	static string Upper( string text ) => string.IsNullOrEmpty( text ) ? text : char.ToUpperInvariant( text[0] ) + text[1..];

	/// <summary>"2:05", for cooldowns.</summary>
	public static string Clock( float seconds )
	{
		var total = Math.Max( 0, (int)MathF.Ceiling( seconds ) );
		return $"{total / 60}:{total % 60:00}";
	}

	/// <summary>Host: the job car this player has out (not a wreck), or null.</summary>
	JobCar CarOf( long steamId ) => _cars.FirstOrDefault( x => x.Taker == steamId && !x.Wrecked && x.Car.IsValid() );

	/// <summary>Host: seconds until this player may take another job car after one was destroyed; 0 when they may.</summary>
	public float CooldownFor( PlayerData data ) =>
		data.IsValid() && _cooldowns.TryGetValue( data.SteamId, out var until ) && until > 0f ? (float)until : 0f;

	static string NewPlate()
	{
		// a city vehicle's plate: GOV and three digits
		const string digits = "0123456789";
		var chars = new char[3];
		for ( var i = 0; i < 3; i++ )
			chars[i] = digits[Game.Random.Int( 0, digits.Length - 1 )];
		return "GOV" + new string( chars );
	}

	/// <summary>Host: the first clear bay of the pool and its number (1 up), or null when they're all taken.</summary>
	static (ParkingSpots.Spot Spot, int Number)? FindBay( Pool pool, GameObject ignore )
	{
		var number = 0;
		foreach ( var bay in pool.Def.Bays ?? new() )
		{
			number++;
			if ( bay is null ) continue;

			var ground = ParkingSpots.Ground( bay.Position );
			if ( ground is null || !ParkingSpots.IsClear( ground.Value, ignore ) ) continue;
			return (new ParkingSpots.Spot( ground.Value, bay.Yaw ), number);
		}

		return null;
	}

	// ---- host: taking and returning ----

	/// <summary>Host: a player at the NPC asks for <paramref name="carId"/>.</summary>
	public void Take( Player player, string poolName, string carId )
	{
		if ( !Networking.IsHost || !player.IsValid() ) return;

		var data = player.PlayerData;
		var pool = Find( poolName );
		if ( !data.IsValid() || pool is null ) return;

		if ( player.WorldPosition.Distance( pool.Npc.Position ) > UseReach ) { Refuse( data, $"Talk to the {pool.Name} desk." ); return; }
		if ( !IsMember( data, pool ) ) { Refuse( data, $"Only {RoleplayDoor.MembersLabelFor( pool.Def.Jobs )} take vehicles here." ); return; }
		if ( data.IsJailed ) return;

		var entry = VehiclesOf( pool ).FirstOrDefault( x => string.Equals( x.Id, carId, StringComparison.OrdinalIgnoreCase ) );
		if ( entry is null ) { Refuse( data, "The motor pool doesn't have that." ); return; }

		var cooldown = CooldownFor( data );
		if ( cooldown > 0f ) { Refuse( data, $"Your last car was destroyed. The city gives you another in {Clock( cooldown )}." ); return; }

		// one each: a car already out goes back first, if it's empty
		var current = CarOf( data.SteamId );
		if ( current is not null )
		{
			Sample( current );
			if ( current.Occupied ) { Refuse( data, $"Your {current.Vehicle.Title} is in use. Return it, or wait until it's empty." ); return; }
		}

		var bay = FindBay( pool, current?.Car );
		if ( bay is null ) { Refuse( data, "Every bay in the yard is taken. Clear one, or return a car." ); return; }

		if ( current is not null ) Remove( current, null );

		var car = Spawn( data, pool, entry, bay.Value.Spot );
		if ( car is null ) { Refuse( data, $"The {entry.Title} isn't available on this server right now." ); return; }

		Log.Info( $"[Cars] {data.DisplayName} took a {entry.Title} ({car.Vehicle.Plate}) from the {pool.Name}, bay {bay.Value.Number}." );
		Tell( data, pool.Def.Icon ?? "local_police", Color.White, $"Your {entry.Title} is in bay {bay.Value.Number}. Free, full tank; bring it back when you're done.", 5f );
		data.ShowCarMarker( bay.Value.Spot.Position, entry.Title, car.Vehicle.Plate );
	}

	JobCar Spawn( PlayerData data, Pool pool, CarEntry entry, ParkingSpots.Spot spot )
	{
		var prefab = GameObject.GetPrefab( entry.PrefabPath );
		if ( prefab is null )
		{
			Log.Warning( $"[Cars] No prefab for job car '{entry.Id}' ({entry.PrefabPath})." );
			return null;
		}

		var plate = NewPlate();
		var transform = new Transform( spot.Position + Vector3.Up * 8f, Rotation.FromYaw( spot.Yaw ) );
		var go = prefab.Clone( new CloneConfig { Transform = transform, StartEnabled = false } );
		go.Name = $"{entry.Title} ({plate})";

		// the job's car: every member drives it, nobody else; it starts locked to the rest (RpVehicle)
		var vehicle = go.Components.Create<RpVehicle>();
		vehicle.OwnerSteamId = data.SteamId;
		vehicle.OwnerName = data.DisplayName;
		vehicle.CarId = entry.Id;
		vehicle.Plate = plate;
		vehicle.PoolName = pool.Name;
		vehicle.JobAccess = pool.Def.Jobs ?? "";
		vehicle.Locked = true;

		var tank = go.GetComponent<VehicleFuel>() ?? go.Components.Create<VehicleFuel>();
		tank.Capacity = entry.TankSize;
		tank.Fuel = entry.TankSize;

		// lights and siren on (hold H): the reverse of a civilian's Saba
		foreach ( var lights in go.GetComponentsInChildren<EmergencyLights>( true ) )
			lights.IsEmergencyVehicle = true;

		CarSeats.Prepare( go );

		// no Ownable owner: city property, so only staff can physgun, tool, remove or copy it (PropProtection)
		go.NetworkSpawn( true, null );

		var car = new JobCar { Car = go, Vehicle = vehicle, Pool = pool.Name, Taker = data.SteamId, SinceOccupied = 0 };
		_cars.Add( car );
		return car;
	}

	/// <summary>Host: "Return" at the NPC: the player's job car goes back now, if it's in the yard and empty.</summary>
	public void Return( Player player, string poolName )
	{
		if ( !Networking.IsHost || !player.IsValid() ) return;

		var data = player.PlayerData;
		var pool = Find( poolName );
		if ( !data.IsValid() || pool is null ) return;
		if ( player.WorldPosition.Distance( pool.Npc.Position ) > UseReach ) { Refuse( data, $"Talk to the {pool.Name} desk." ); return; }

		var car = CarOf( data.SteamId );
		if ( car is null ) { Refuse( data, "You haven't got a car out." ); return; }

		var title = car.Vehicle.Title;
		if ( !string.Equals( car.Pool, pool.Name, StringComparison.OrdinalIgnoreCase ) ) { Refuse( data, $"Your {title} belongs to the {car.Pool}." ); return; }
		if ( !InYard( pool, car.Car.WorldPosition ) ) { Refuse( data, $"Bring it back to the yard first. It's {CarText.Where( player.WorldPosition, car.Car.WorldPosition )}." ); return; }

		Sample( car );
		if ( car.Occupied ) { Refuse( data, $"Everyone out of the {title} first." ); return; }

		Remove( car, null );
		Tell( data, "garage", Color.White, $"{Upper( title )} returned." );
	}

	void Remove( JobCar car, string notice )
	{
		if ( car.Car.IsValid() ) car.Car.Destroy();
		_cars.Remove( car );

		var data = FindData( car.Taker );
		if ( data is null ) return;

		data.ClearCarMarker();
		if ( notice is not null ) Tell( data, "garage", Color.White, notice, 5f );
	}

	// ---- host: watching the cars ----

	static void Sample( JobCar car )
	{
		if ( !car.Car.IsValid() ) return;

		car.Occupied = car.Car.GetComponentsInChildren<BaseChair>( true ).Any( x => x.IsOccupied );
		if ( !car.Occupied ) return;

		car.Used = true;
		car.SinceOccupied = 0;
	}

	void UpdateCars()
	{
		foreach ( var car in _cars.ToList() )
		{
			if ( !car.Car.IsValid() || !car.Vehicle.IsValid() )
			{
				_cars.Remove( car );
				continue;
			}

			Sample( car );

			var health = car.Car.GetComponent<CarHealth>();
			if ( !car.Wrecked && health.IsValid() && health.IsWrecked )
			{
				car.Wrecked = true;
				car.SinceWrecked = 0;
				_cooldowns[car.Taker] = MathF.Max( 0f, WreckCooldown );

				var owner = FindData( car.Taker );
				owner?.ClearCarMarker();
				Tell( owner, "car_crash", Color.Red, WreckCooldown >= 1f
					? $"Your {car.Vehicle.Title} was destroyed. The city pays; you can take another in {Clock( WreckCooldown )}."
					: $"Your {car.Vehicle.Title} was destroyed. The city pays; take another at the motor pool.", 6f );
			}

			if ( car.Wrecked )
			{
				if ( car.SinceWrecked > WreckClearSeconds && !car.Occupied ) Remove( car, null );
				continue;
			}

			var title = car.Vehicle.Title;
			var data = FindData( car.Taker );

			// the taker left or changed job: back to the pool as soon as nobody's in it (a non-member at the wheel
			// is put out by RpVehicle; destroying a car with someone inside would take them with it)
			if ( data is null || !RoleplayDoor.IsJobMember( data.CurrentJob, car.Vehicle.JobAccess ) )
			{
				if ( !car.Occupied )
					Remove( car, data is null ? null : $"You're off the job, so your {title} went back to the motor pool." );
				continue;
			}

			if ( car.Occupied ) continue;

			var pool = Find( car.Pool );
			if ( car.Used && pool is not null && InYard( pool, car.Car.WorldPosition ) && car.SinceOccupied > ReturnSeconds )
			{
				Remove( car, $"Your {title} is back in the motor pool." );
				continue;
			}

			if ( car.SinceOccupied > AbandonMinutes * 60f )
				Remove( car, $"Your {title} stood empty for {AbandonMinutes:0} minutes and went back to the motor pool." );
		}

		// forget finished cooldowns
		foreach ( var key in _cooldowns.Where( x => x.Value <= 0f ).Select( x => x.Key ).ToList() )
			_cooldowns.Remove( key );
	}

	/// <summary>Host: job cars in the world this system doesn't know (after a code reload) are taken back on.</summary>
	void LinkStrayCars()
	{
		foreach ( var vehicle in Scene.GetAllComponents<RpVehicle>().ToList() )
		{
			if ( !vehicle.IsValid() || !vehicle.IsJobCar || _cars.Any( x => x.Car == vehicle.GameObject ) ) continue;

			var health = vehicle.GetComponent<CarHealth>();
			_cars.Add( new JobCar
			{
				Car = vehicle.GameObject,
				Vehicle = vehicle,
				Pool = vehicle.PoolName,
				Taker = vehicle.OwnerSteamId,
				Used = true,
				SinceOccupied = 0,
				Wrecked = health.IsValid() && health.IsWrecked,
				SinceWrecked = 0,
			} );
		}
	}

	public override void Dispose()
	{
		DestroyBodies();
		_pools.Clear();
		_cars.Clear();
		base.Dispose();
	}
}
