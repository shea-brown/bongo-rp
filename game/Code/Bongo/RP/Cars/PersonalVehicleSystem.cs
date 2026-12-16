using Bongo.UI;
using Sandbox.UI;

/// <summary>
/// bongo.game: owned cars, GTA's way (docs/cars-dealer-and-ownership.md, sections 2 to 6). our answers
/// (2026-12-09): cars are kept across sessions, there's no free starter car (you buy one), you call your car in
/// from anywhere, and a destroyed car comes back through insurance (a mechanic and the tow job come later).
///
/// Host only, apart from the owner's "your car is here" marker:
/// <list type="bullet">
/// <item>Buy at a dealer (<see cref="CarDealers"/>): paid from the bank, then cash; the car waits on the lot.</item>
/// <item>One owned car out at a time. Taking out or calling in another stores the first, unless someone's in it.</item>
/// <item>Call in (/car): delivered after <see cref="DeliveryDelay"/> to a free parking bay near you
/// (<see cref="ParkingSpots"/>) or the side of the street (<see cref="KerbsideSpots"/>), never a gated yard, with a marker. <see cref="CallCooldown"/> between calls; not while wanted, jailed
/// or down.</item>
/// <item>Store (/storecar, or the dealer menu): it goes back with its health and fuel. Storing never repairs or
/// refuels.</item>
/// <item>Wrecked: the record turns Destroyed. The claim (/claim or the dealer menu) costs <see cref="ClaimPercent"/>%
/// of the price, at least <see cref="ClaimMinimum"/>; whoever wrecked it pays instead when they're online and can.
/// <see cref="ClaimSeconds"/> later it's back in storage with full health. The wreck is cleared after
/// <see cref="WreckSeconds"/> or when the claim is paid.</item>
/// <item>The owner leaves: the car is stored after <see cref="LeaveStoreSeconds"/> (a quick reconnect finds it
/// still there). Left empty for <see cref="AbandonMinutes"/> with the owner far away: stored.</item>
/// <item>Repair at the dealership for money (the "NPC repair" of our answer).</item>
/// </list>
/// Every car also gets a fuel tank (<see cref="VehicleFuel"/>): owned ones keep theirs between outings.
/// </summary>
public sealed class PersonalVehicleSystem : GameObjectSystem<PersonalVehicleSystem>, Global.IConnectionEvents
{
	// ---- settings ----

	[Title( "Owned Cars Per Player" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 60 ), Range( 1, 20 ), Step( 1 )]
	[ConVar( "bongo.cars.max_owned", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Most cars one player can own." )]
	public static int MaxOwned { get; set; } = 5;

	[Title( "Car Call-In Cooldown" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 61 ), Range( 0, 600 ), Step( 5 )]
	[ConVar( "bongo.cars.call_cooldown", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds between calling your car in." )]
	public static float CallCooldown { get; set; } = 60f;

	[Title( "Car Delivery Time" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 62 ), Range( 0, 120 ), Step( 1 )]
	[ConVar( "bongo.cars.delivery_delay", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds from calling your car in until it's parked near you." )]
	public static float DeliveryDelay { get; set; } = 20f;

	[Title( "Insurance Claim %" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 63 ), Range( 0, 100 ), Step( 1 )]
	[ConVar( "bongo.cars.claim_percent", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "An insurance claim on a destroyed car costs this percent of what it cost." )]
	public static int ClaimPercent { get; set; } = 10;

	[Title( "Insurance Claim Minimum" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 64 ), Range( 0, 10000 ), Step( 50 )]
	[ConVar( "bongo.cars.claim_min", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Least an insurance claim costs, in dollars." )]
	public static int ClaimMinimum { get; set; } = 250;

	[Title( "Insurance Claim Time" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 65 ), Range( 0, 1800 ), Step( 10 )]
	[ConVar( "bongo.cars.claim_seconds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds from paying a claim until the car is back in storage." )]
	public static float ClaimSeconds { get; set; } = 90f;

	[Title( "Car Repair $ Per Point" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 66 ), Range( 0, 10 ), Step( 0.05f )]
	[ConVar( "bongo.cars.repair_per_point", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Dollars per point of car health the dealer repairs (a Saba has 1000)." )]
	public static float RepairPerPoint { get; set; } = 0.25f;

	[Title( "Car Sell-Back %" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 67 ), Range( 0, 100 ), Step( 5 )]
	[ConVar( "bongo.cars.sell_percent", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "The dealer buys a stored car back for this percent of what it cost." )]
	public static int SellPercent { get; set; } = 50;

	/// <summary>A wreck nobody claims is cleared after this long.</summary>
	public const float WreckSeconds = 180f;

	/// <summary>An owner's car stays this long after they leave, for a quick reconnect.</summary>
	public const float LeaveStoreSeconds = 60f;

	/// <summary>Empty this long with the owner far away (or dead): stored.</summary>
	public const float AbandonMinutes = 15f;
	public const float AbandonDistance = 3000f;

	const string MarkerKey = "car:mine";

	// ---- host state ----

	sealed class LiveCar
	{
		public GameObject Car;
		public string RecordId;
		public long Owner;
		public float Health = 1f;
		public float Fuel = -1f;
		public bool Occupied;
		public RealTimeSince SinceOccupied;
		public bool OwnerGone;
		public RealTimeSince SinceOwnerGone;
		public bool Wrecked;
		public RealTimeSince SinceWrecked;
	}

	sealed class Delivery
	{
		public long Owner;
		public string RecordId;
		public RealTimeUntil Due;
	}

	readonly Dictionary<string, LiveCar> _live = new( StringComparer.OrdinalIgnoreCase );
	readonly List<Delivery> _deliveries = new();
	readonly Dictionary<long, RealTimeSince> _sinceCall = new();

	RealTimeSince _sinceTick;
	RealTimeSince _sinceSlow;
	RealTimeSince _sinceSave;

	// ---- owner's machine ----

	Vector3? _markerAt;

	public PersonalVehicleSystem( Scene scene ) : base( scene )
	{
		if ( scene.IsEditor ) return;
		Listen( Stage.StartUpdate, 30, Tick, "PersonalVehicleSystem" );
	}

	void Tick()
	{
		if ( !Application.IsDedicatedServer ) UpdateLocalMarker();
		if ( !Networking.IsHost ) return;

		if ( _sinceTick < 0.25f ) return;
		_sinceTick = 0;

		RunDeliveries();
		UpdateLiveCars();

		if ( _sinceSlow >= 2f )
		{
			_sinceSlow = 0;
			LinkStrayCars();
			GiveTanks();
			FinishClaims();
		}

		// the health and fuel of cars that are out reach the file now and then, not only when they go back
		if ( _sinceSave >= 120f )
		{
			_sinceSave = 0;
			foreach ( var owner in _live.Values.Where( x => !x.OwnerGone ).Select( x => x.Owner ).Distinct().ToList() )
				FindOwner( owner )?.SaveRoleplayData();
		}
	}

	// ---- helpers ----

	static PlayerData FindOwner( long steamId ) => steamId == 0 ? null : PlayerData.All.FirstOrDefault( x => x.IsValid() && x.SteamId == steamId );

	static Connection Conn( PlayerData data ) => data?.Network.Owner;

	static void Tell( PlayerData data, string icon, Color color, string text, float seconds = 4f )
	{
		if ( Conn( data ) is { } connection ) Notices.SendNotice( connection, icon, color, text, seconds );
	}

	static void Refuse( PlayerData data, string text ) => Tell( data, "block", Color.Red, text, 3f );

	LiveCar LiveFor( OwnedCarRecord record ) =>
		record is not null && _live.TryGetValue( record.Id, out var live ) && live.Car.IsValid() ? live : null;

	/// <summary>Host: the cost of claiming a destroyed car.</summary>
	public static int ClaimFee( OwnedCarRecord record )
	{
		var price = record.PricePaid > 0 ? record.PricePaid : CarCatalog.Get( record.CarId )?.Price ?? 0;
		return Math.Max( ClaimMinimum, (int)MathF.Ceiling( price * ClaimPercent / 100f ) );
	}

	public static int SellPrice( OwnedCarRecord record ) => Math.Max( 0, (int)MathF.Floor( record.PricePaid * SellPercent / 100f ) );

	static int RepairCost( CarHealth health ) =>
		health.IsValid() && !health.IsWrecked ? (int)MathF.Ceiling( MathF.Max( 0f, health.MaxHealth - health.Health ) * RepairPerPoint ) : 0;

	/// <summary>
	/// Host: takes <paramref name="amount"/> from a player, from the bank first (a card at the dealer) or cash first (at
	/// the pump), the rest from the other. False, with nothing taken, when they haven't got it between the two.
	/// </summary>
	public static bool TryPay( PlayerData data, int amount, bool bankFirst )
	{
		if ( !Networking.IsHost || !data.IsValid() || amount < 0 ) return false;
		if ( amount == 0 ) return true;

		var bank = Math.Max( 0, data.BankBalance );
		var cash = Math.Max( 0, data.Money );
		if ( (long)bank + cash < amount ) return false;

		var fromBank = bankFirst ? Math.Min( bank, amount ) : Math.Max( 0, amount - cash );
		var fromCash = amount - fromBank;
		if ( fromCash > cash || fromBank > bank ) return false;

		if ( fromBank > 0 && !data.TryTakeBank( fromBank ) ) return false;
		if ( fromCash > 0 && !data.TryTakeMoney( fromCash ) )
		{
			if ( fromBank > 0 ) data.GiveBank( fromBank );
			return false;
		}

		return true;
	}

	static string NewPlate()
	{
		const string letters = "ABCDEFGHJKLMNPRSTUVWXYZ";
		const string digits = "23456789";
		var chars = new char[6];
		for ( var i = 0; i < 6; i++ )
			chars[i] = i < 3 ? letters[Game.Random.Int( 0, letters.Length - 1 )] : digits[Game.Random.Int( 0, digits.Length - 1 )];
		return new string( chars );
	}

	// ---- snapshot for the owner ----

	/// <summary>Host: what the owner's menus show.</summary>
	public static OwnedCarsSnapshot BuildSnapshot( PlayerData data )
	{
		var system = Current;
		var snapshot = new OwnedCarsSnapshot { MaxOwned = MaxOwned };

		if ( system is not null && system._sinceCall.TryGetValue( data.SteamId, out var since ) )
			snapshot.CallCooldown = Math.Max( 0, (int)MathF.Ceiling( CallCooldown - since ) );

		foreach ( var record in data.CarRecords )
		{
			var live = system?.LiveFor( record );
			var health = live?.Car.GetComponent<CarHealth>();
			var tank = live?.Car.GetComponent<VehicleFuel>();
			var capacity = CarCatalog.Get( record.CarId )?.TankSize ?? 50f;

			var view = new OwnedCarView
			{
				Id = record.Id,
				CarId = record.CarId,
				Title = CarCatalog.TitleOf( record.CarId ),
				Plate = record.Plate,
				State = record.State,
				Health = live is not null && health.IsValid() ? health.Fraction : record.State == OwnedCarState.Destroyed ? 0f : record.Health,
				Fuel = live is not null && tank.IsValid() ? tank.Fraction : record.Fuel < 0 ? 1f : Math.Clamp( record.Fuel / MathF.Max( 1f, capacity ), 0f, 1f ),
				Occupied = live?.Occupied ?? false,
				SellPrice = record.State == OwnedCarState.Stored ? SellPrice( record ) : 0,
				RepairCost = record.State == OwnedCarState.Out ? RepairCost( health ) : 0,
			};

			if ( record.State == OwnedCarState.Destroyed )
			{
				if ( record.ClaimReadyAtUtc is { } ready )
					view.ClaimSecondsLeft = Math.Max( 1, (int)Math.Ceiling( (ready - DateTime.UtcNow).TotalSeconds ) );
				else
					view.ClaimCost = ClaimFee( record );
			}

			snapshot.Cars.Add( view );
		}

		return snapshot;
	}

	// ---- buying, taking out, storing ----

	/// <summary>Host: buy a car at the dealer. The caller checked the buyer is at the counter.</summary>
	public void Buy( PlayerData data, string carId )
	{
		if ( !Networking.IsHost || !data.IsValid() ) return;

		var entry = CarCatalog.Get( carId );
		if ( entry is null ) { Refuse( data, "The dealer doesn't sell that." ); return; }

		// emergency vehicles are job-only (2026-12-13): police get theirs at the station garage (MotorPoolSystem)
		if ( !CarCatalog.IsForSale( entry ) )
		{
			Refuse( data, entry.Emergency ? $"The dealer doesn't sell the {entry.Title}: emergency vehicles come with the job." : "The dealer doesn't sell that." );
			return;
		}

		if ( data.CarRecords.Count >= MaxOwned )
		{
			Refuse( data, $"You own {data.CarRecords.Count} cars, the most allowed. Sell one back first." );
			return;
		}

		if ( !TryPay( data, entry.Price, bankFirst: true ) )
		{
			Refuse( data, $"The {entry.Title} is {MoneyFormatter.Format( entry.Price )}; you have {MoneyFormatter.Format( data.Money + Math.Max( 0, data.BankBalance ) )} in cash and bank." );
			return;
		}

		var record = new OwnedCarRecord
		{
			Id = Guid.NewGuid().ToString( "N" ),
			CarId = entry.Id,
			Plate = NewPlate(),
			Health = 1f,
			Fuel = -1f,
			State = OwnedCarState.Stored,
			PurchasedUtc = DateTime.UtcNow,
			PricePaid = entry.Price,
		};

		data.AddCarRecord( record );
		data.CarsChanged();
		Log.Info( $"[Cars] {data.DisplayName} bought a {entry.Title} ({record.Plate}) for {entry.Price}." );

		Tell( data, "directions_car", Color.White, $"You bought a {entry.Title} for {MoneyFormatter.Format( entry.Price )}. Plate {record.Plate}.", 5f );

		if ( !TakeOutAtLot( data, record, quiet: true ) )
			Tell( data, "directions_car", Color.White, "The lot is full, so it's in storage: call it in with /car.", 5f );
	}

	/// <summary>Host: put a car on the dealership lot (new purchases, "Take out here").</summary>
	public bool TakeOutAtLot( PlayerData data, OwnedCarRecord record, bool quiet = false )
	{
		if ( !Networking.IsHost || !data.IsValid() || record is null ) return false;

		if ( record.State is OwnedCarState.Destroyed or OwnedCarState.Impounded )
		{
			if ( !quiet ) Refuse( data, $"Your {CarCatalog.TitleOf( record.CarId )} is {record.State.ToString().ToLowerInvariant()}." );
			return false;
		}

		var live = LiveFor( record );
		if ( live is { Occupied: true } ) { Refuse( data, $"Your {CarCatalog.TitleOf( record.CarId )} is occupied." ); return false; }
		if ( !StoreOthers( data, record ) ) return false;

		var dealers = CarDealers.Current;
		var spot = dealers?.FindLotSpot( live?.Car );
		if ( spot is null )
		{
			if ( !quiet ) Refuse( data, "The lot is full right now. Call your car in with /car instead." );
			return false;
		}

		if ( live is not null && !Store( data, record, quietly: true ) )
		{
			Refuse( data, $"Your {CarCatalog.TitleOf( record.CarId )} is occupied." );
			return false;
		}

		if ( SpawnCar( data, record, spot.Value ) is null ) return false;

		var bay = dealers.LastBayNumber;
		var where = bay > 0 ? $"on the lot, bay {bay}" : "near the dealership";
		Tell( data, "directions_car", Color.White, $"Your {CarCatalog.TitleOf( record.CarId )} is waiting {where}.", 5f );
		data.ShowCarMarker( spot.Value.Position, CarCatalog.TitleOf( record.CarId ), record.Plate );
		return true;
	}

	/// <summary>Host: one car out at a time. Stores the player's other cars that are out; false if one is occupied.</summary>
	bool StoreOthers( PlayerData data, OwnedCarRecord keep )
	{
		foreach ( var other in data.CarRecords.Where( x => x != keep && x.State == OwnedCarState.Out ).ToList() )
		{
			if ( !Store( data, other, quietly: true ) )
			{
				Refuse( data, $"Your {CarCatalog.TitleOf( other.CarId )} is occupied; you can have one car out at a time." );
				return false;
			}
		}

		return true;
	}

	/// <summary>Host: send a car that's out back to storage, as it is (no repair, no refuel).</summary>
	public bool Store( PlayerData data, OwnedCarRecord record, bool quietly = false )
	{
		if ( !Networking.IsHost || record is null ) return false;

		var live = LiveFor( record );
		if ( live is not null ) Sample( live );

		if ( live is { Occupied: true } )
		{
			if ( !quietly ) Refuse( data, $"Your {CarCatalog.TitleOf( record.CarId )} is occupied." );
			return false;
		}

		if ( record.State != OwnedCarState.Out && live is null )
		{
			if ( !quietly ) Refuse( data, $"Your {CarCatalog.TitleOf( record.CarId )} isn't out." );
			return false;
		}

		if ( live is not null )
		{
			if ( !live.Wrecked )
			{
				record.Health = live.Health;
				record.Fuel = live.Fuel;
			}

			live.Car.Destroy();
			_live.Remove( record.Id );
		}

		if ( record.State == OwnedCarState.Out ) record.State = OwnedCarState.Stored;
		_deliveries.RemoveAll( x => x.RecordId == record.Id );

		data?.CarsChanged();
		data?.ClearCarMarker();
		if ( !quietly ) Tell( data, "garage", Color.White, $"Your {CarCatalog.TitleOf( record.CarId )} is back in storage." );
		return true;
	}

	/// <summary>Host: the dealer buys a stored car back.</summary>
	public void Sell( PlayerData data, OwnedCarRecord record )
	{
		if ( !Networking.IsHost || !data.IsValid() || record is null ) return;
		if ( record.State != OwnedCarState.Stored ) { Refuse( data, "Store the car before selling it." ); return; }

		var price = SellPrice( record );
		data.RemoveCarRecord( record );
		if ( price > 0 ) data.GiveBank( price );
		data.CarsChanged();
		Tell( data, "sell", Color.White, $"Sold your {CarCatalog.TitleOf( record.CarId )} for {MoneyFormatter.Format( price )}, paid into your bank.", 5f );
	}

	/// <summary>Host: the dealership repairs a car that's out and near it, for money.</summary>
	public void Repair( PlayerData data, OwnedCarRecord record )
	{
		if ( !Networking.IsHost || !data.IsValid() || record is null ) return;

		var live = LiveFor( record );
		var health = live?.Car.GetComponent<CarHealth>();
		if ( live is null || !health.IsValid() ) { Refuse( data, "Bring the car to the dealership to repair it." ); return; }
		if ( health.IsWrecked ) { Refuse( data, "It's a wreck: claim it on the insurance instead." ); return; }
		if ( CarDealers.Current?.AtDealership( live.Car.WorldPosition ) != true ) { Refuse( data, "Bring the car to the dealership to repair it." ); return; }

		var cost = RepairCost( health );
		if ( cost <= 0 ) { Refuse( data, "It doesn't need repairing." ); return; }

		if ( !TryPay( data, cost, bankFirst: true ) ) { Refuse( data, $"The repair is {MoneyFormatter.Format( cost )}." ); return; }

		health.Repair();
		Sample( live );
		data.CarsChanged();
		Tell( data, "build", Color.White, $"Your {CarCatalog.TitleOf( record.CarId )} is repaired: {MoneyFormatter.Format( cost )}." );
	}

	// ---- calling in ----

	/// <summary>Host: the owner asks for their car to be brought to them.</summary>
	public void CallIn( PlayerData data, OwnedCarRecord record )
	{
		if ( !Networking.IsHost || !data.IsValid() || record is null ) return;

		var title = CarCatalog.TitleOf( record.CarId );
		var player = data.Player;

		if ( !player.IsValid() || player.Health <= 0 ) { Refuse( data, "You can't call a car while you're dead." ); return; }
		if ( player.IsDowned ) { Refuse( data, "You can't call a car while you're down." ); return; }
		if ( data.IsJailed ) { Refuse( data, "Not from jail." ); return; }
		if ( data.IsWanted ) { Refuse( data, "Nobody will deliver a car to someone who's wanted." ); return; }

		if ( record.State == OwnedCarState.Destroyed )
		{
			Refuse( data, record.ClaimReadyAtUtc is null ? $"Your {title} was destroyed. Claim it on the insurance first (/claim)." : $"Your {title} is still with the insurers." );
			return;
		}

		if ( record.State == OwnedCarState.Impounded ) { Refuse( data, $"Your {title} is impounded." ); return; }

		if ( LiveFor( record ) is { Occupied: true } ) { Refuse( data, $"Your {title} is occupied." ); return; }

		if ( _deliveries.Any( x => x.Owner == data.SteamId ) ) { Refuse( data, "A car is already on its way to you." ); return; }

		if ( _sinceCall.TryGetValue( data.SteamId, out var since ) && since < CallCooldown )
		{
			Refuse( data, $"You can call a car again in {MathF.Ceiling( CallCooldown - since )} s." );
			return;
		}

		_sinceCall[data.SteamId] = 0;
		_deliveries.Add( new Delivery { Owner = data.SteamId, RecordId = record.Id, Due = MathF.Max( 0f, DeliveryDelay ) } );
		Tell( data, "directions_car", Color.White, DeliveryDelay >= 1f ? $"Your {title} is on its way: about {MathF.Round( DeliveryDelay )} seconds." : $"Your {title} is on its way." );
		data.PushCars();
	}

	void RunDeliveries()
	{
		for ( var i = _deliveries.Count - 1; i >= 0; i-- )
		{
			var delivery = _deliveries[i];
			if ( delivery.Due > 0 ) continue;
			_deliveries.RemoveAt( i );

			var data = FindOwner( delivery.Owner );
			var record = data?.FindCarRecord( delivery.RecordId );
			if ( record is null ) continue;

			Deliver( data, record );
		}
	}

	void Deliver( PlayerData data, OwnedCarRecord record )
	{
		var title = CarCatalog.TitleOf( record.CarId );
		var player = data.Player;
		if ( !player.IsValid() || player.Health <= 0 ) { Refuse( data, $"Your {title} delivery was cancelled." ); ResetCooldown( data ); return; }
		if ( record.State is OwnedCarState.Destroyed or OwnedCarState.Impounded ) return;

		var live = LiveFor( record );
		if ( live is { Occupied: true } ) { Refuse( data, $"Your {title} is occupied." ); ResetCooldown( data ); return; }
		if ( !StoreOthers( data, record ) ) { ResetCooldown( data ); return; }

		var spot = FindSpotNear( player, live?.Car );
		if ( spot is null )
		{
			Refuse( data, $"There's nowhere to park your {title} near you. Try again somewhere with parking." );
			ResetCooldown( data );
			return;
		}

		if ( live is not null && !Store( data, record, quietly: true ) )
		{
			Refuse( data, $"Your {title} is occupied." );
			ResetCooldown( data );
			return;
		}

		if ( SpawnCar( data, record, spot.Value ) is null ) { ResetCooldown( data ); return; }

		Tell( data, "directions_car", Color.White, $"Your {title} is parked {CarText.Where( player.WorldPosition, spot.Value.Position )}.", 5f );
		data.ShowCarMarker( spot.Value.Position, title, record.Plate );
	}

	void ResetCooldown( PlayerData data ) => _sinceCall.Remove( data.SteamId );

	/// <summary>Within this of the player, a parking bay or the side of the street, whichever is nearer.</summary>
	const float NearDelivery = 1500f;

	/// <summary>
	/// Where a called-in car goes: the nearer of a free parking bay and a spot at the side of the street
	/// (<see cref="KerbsideSpots"/>) within <see cref="NearDelivery"/>; failing both, a bay further off; on a map without
	/// bays or kerbs, a clear patch of ground beside the player. Never a gated yard (<see cref="DoorRules.IsNoDelivery"/>).
	/// </summary>
	static ParkingSpots.Spot? FindSpotNear( Player player, GameObject ignore )
	{
		var target = player.WorldPosition;
		var bays = ParkingSpots.Current;
		var hasBays = bays is not null && bays.Spots.Count > 0;

		var bay = hasBays ? bays.FindDeliverySpot( target, 350f, NearDelivery, anyDistance: false ) : null;
		var kerb = KerbsideSpots.Find( target, 300f, bay is { } b ? MathF.Min( NearDelivery, b.Position.Distance( target ) ) : NearDelivery, ignore );

		if ( kerb is not null ) return kerb;
		if ( bay is not null ) return bay;
		if ( hasBays ) return bays.FindDeliverySpot( target );

		var rules = DoorRules.ForScene( player.Scene );
		var forward = player.Controller.IsValid() ? player.Controller.EyeAngles.WithPitch( 0 ).ToRotation().Forward : player.WorldRotation.Forward;
		for ( var i = 0; i < 8; i++ )
		{
			var direction = Rotation.FromYaw( i * 45f ) * forward;
			var ground = ParkingSpots.Ground( player.WorldPosition + direction * 350f + Vector3.Up * 40f );
			if ( ground is null || MathF.Abs( ground.Value.z - player.WorldPosition.z ) > 120f ) continue;
			if ( rules is not null && rules.IsNoDelivery( ground.Value ) ) continue;
			if ( !ParkingSpots.IsClear( ground.Value, ignore ) ) continue;

			// side-on to the player, so they can walk up to the door
			var yaw = MathF.Atan2( direction.y, direction.x ).RadianToDegree() + 90f;
			return new ParkingSpots.Spot( ground.Value, yaw );
		}

		return null;
	}

	// ---- the car in the world ----

	GameObject SpawnCar( PlayerData data, OwnedCarRecord record, ParkingSpots.Spot spot )
	{
		var entry = CarCatalog.Get( record.CarId );
		var prefab = entry is null ? null : GameObject.GetPrefab( entry.PrefabPath );
		if ( prefab is null )
		{
			Refuse( data, "That car isn't available on this server right now." );
			Log.Warning( $"[Cars] No prefab for car '{record.CarId}' ({entry?.PrefabPath})." );
			return null;
		}

		var transform = new Transform( spot.Position + Vector3.Up * 8f, Rotation.FromYaw( spot.Yaw ) );
		var go = prefab.Clone( new CloneConfig { Transform = transform, StartEnabled = false } );
		go.Name = $"{entry.Title} ({record.Plate})";

		var owned = go.Components.Create<RpVehicle>();
		owned.OwnerSteamId = data.SteamId;
		owned.OwnerName = data.DisplayName;
		owned.RecordId = record.Id;
		owned.CarId = record.CarId;
		owned.Plate = record.Plate;
		owned.Locked = true; // locked to everyone but the owner (and who they share with) until they unlock it
		if ( record.Health < 0.999f ) owned.PendingHealthFraction = record.Health;

		var tank = go.GetComponent<VehicleFuel>() ?? go.Components.Create<VehicleFuel>();
		tank.Capacity = entry.TankSize;
		tank.Fuel = record.Fuel < 0f ? entry.TankSize : Math.Clamp( record.Fuel, 0f, entry.TankSize );

		// the Saba is the police interceptor: its light bar stays dark and the hold-H menu off on a civilian's car
		foreach ( var lights in go.GetComponentsInChildren<EmergencyLights>( true ) )
			lights.IsEmergencyVehicle = false;

		// driver and passenger seats, before the spawn so they go out with it (Vehicles/CarSeats.cs)
		CarSeats.Prepare( go );

		Ownable.Set( go, Conn( data ) );
		go.NetworkSpawn( true, null );

		record.State = OwnedCarState.Out;
		_live[record.Id] = new LiveCar
		{
			Car = go,
			RecordId = record.Id,
			Owner = data.SteamId,
			Health = record.Health,
			Fuel = tank.Fuel,
			SinceOccupied = 0,
		};

		data.CarsChanged();
		return go;
	}

	static void Sample( LiveCar live )
	{
		if ( !live.Car.IsValid() ) return;

		if ( live.Car.GetComponent<CarHealth>() is { } health && health.IsValid() )
			live.Health = health.IsWrecked ? 0f : health.Fraction;

		if ( live.Car.GetComponent<VehicleFuel>() is { } tank && tank.IsValid() )
			live.Fuel = tank.Fuel;

		live.Occupied = live.Car.GetComponentsInChildren<BaseChair>( true ).Any( x => x.IsOccupied );
		if ( live.Occupied ) live.SinceOccupied = 0;
	}

	void UpdateLiveCars()
	{
		foreach ( var live in _live.Values.ToList() )
		{
			var data = FindOwner( live.Owner );
			var record = data?.FindCarRecord( live.RecordId );

			// removed by something else (the remover, a cleanup): back to storage as it was last seen
			if ( !live.Car.IsValid() )
			{
				_live.Remove( live.RecordId );
				if ( record is { State: OwnedCarState.Out } )
				{
					record.State = OwnedCarState.Stored;
					record.Health = live.Health;
					record.Fuel = live.Fuel;
					data.CarsChanged();
					Tell( data, "garage", Color.White, $"Your {CarCatalog.TitleOf( record.CarId )} was put back in storage." );
				}

				continue;
			}

			Sample( live );

			var health = live.Car.GetComponent<CarHealth>();
			if ( !live.Wrecked && health.IsValid() && health.IsWrecked )
			{
				live.Wrecked = true;
				live.SinceWrecked = 0;
				OnWrecked( data, record, health );
			}

			if ( live.Wrecked )
			{
				if ( live.SinceWrecked > WreckSeconds && !live.Occupied )
				{
					live.Car.Destroy();
					_live.Remove( live.RecordId );
				}

				continue;
			}

			// the owner left: keep it a minute for a reconnect, then put it away (its values were saved on leaving)
			if ( data is null )
			{
				if ( !live.OwnerGone )
				{
					live.OwnerGone = true;
					live.SinceOwnerGone = 0;
				}

				if ( live.SinceOwnerGone > LeaveStoreSeconds && !live.Occupied )
				{
					live.Car.Destroy();
					_live.Remove( live.RecordId );
				}

				continue;
			}

			live.OwnerGone = false;

			// abandoned: empty for a long while with the owner far off or dead
			if ( record is { State: OwnedCarState.Out } && !live.Occupied && live.SinceOccupied > AbandonMinutes * 60f )
			{
				var owner = data.Player;
				if ( !owner.IsValid() || owner.WorldPosition.Distance( live.Car.WorldPosition ) > AbandonDistance )
					Store( data, record );
			}
		}
	}

	void OnWrecked( PlayerData data, OwnedCarRecord record, CarHealth health )
	{
		if ( record is null || record.State != OwnedCarState.Out ) return;

		record.State = OwnedCarState.Destroyed;
		record.Health = 0f;
		record.ClaimReadyAtUtc = null;
		record.DestroyedBy = 0;

		// whoever blew it up pays the claim (2026-12-09), unless the owner was wanted (police business)
		var attacker = health.LastAttacker;
		var attackerPlayer = attacker.IsValid() ? attacker.GetComponentInParent<Player>() ?? attacker.Root.GetComponent<Player>() : null;
		var attackerId = attackerPlayer?.Network.Owner is { } attackerConnection ? (long)attackerConnection.SteamId : 0L;
		if ( attackerId != 0 && attackerId != data.SteamId && !data.IsWanted )
			record.DestroyedBy = attackerId;

		data.CarsChanged();
		data.ClearCarMarker();

		var fee = ClaimFee( record );
		var payer = record.DestroyedBy != 0 ? " The player who wrecked it pays, if they can." : "";
		Tell( data, "car_crash", Color.Red, $"Your {CarCatalog.TitleOf( record.CarId )} was destroyed. Claim it back on the insurance for {MoneyFormatter.Format( fee )} with /claim or at the dealer.{payer}", 8f );
	}

	/// <summary>Host: pay the insurance on a destroyed car; it's back in storage <see cref="ClaimSeconds"/> later.</summary>
	public void Claim( PlayerData data, OwnedCarRecord record )
	{
		if ( !Networking.IsHost || !data.IsValid() || record is null ) return;

		var title = CarCatalog.TitleOf( record.CarId );
		if ( record.State != OwnedCarState.Destroyed ) { Refuse( data, $"Your {title} isn't destroyed." ); return; }
		if ( record.ClaimReadyAtUtc is not null ) { Refuse( data, $"The claim on your {title} is already being handled." ); return; }

		var fee = ClaimFee( record );

		// the player who wrecked it pays if they're here and can afford it
		var culprit = record.DestroyedBy != 0 && record.DestroyedBy != data.SteamId ? FindOwner( record.DestroyedBy ) : null;
		if ( culprit is not null && TryPay( culprit, fee, bankFirst: true ) )
		{
			Tell( culprit, "car_crash", Color.Red, $"You paid {MoneyFormatter.Format( fee )} for wrecking {data.DisplayName}'s {title}.", 6f );
			Tell( data, "verified", Color.White, $"{culprit.DisplayName} paid the claim on your {title}." );
		}
		else if ( TryPay( data, fee, bankFirst: true ) )
		{
			Tell( data, "verified", Color.White, $"Claim paid: {MoneyFormatter.Format( fee )}." );
		}
		else
		{
			Refuse( data, $"The claim is {MoneyFormatter.Format( fee )}." );
			return;
		}

		record.ClaimReadyAtUtc = DateTime.UtcNow.AddSeconds( MathF.Max( 0f, ClaimSeconds ) );

		// the shell goes when the claim's made
		if ( _live.TryGetValue( record.Id, out var live ) )
		{
			if ( live.Car.IsValid() && !live.Occupied ) live.Car.Destroy();
			_live.Remove( record.Id );
		}

		data.CarsChanged();
		Tell( data, "directions_car", Color.White, $"Your {title} will be back in storage in {MathF.Round( ClaimSeconds )} seconds; then call it in with /car.", 5f );
	}

	void FinishClaims()
	{
		var now = DateTime.UtcNow;
		foreach ( var data in PlayerData.All.Where( x => x.IsValid() ).ToList() )
		{
			var changed = false;
			foreach ( var record in data.CarRecords )
			{
				if ( record.State != OwnedCarState.Destroyed || record.ClaimReadyAtUtc is not { } ready || ready > now ) continue;

				record.State = OwnedCarState.Stored;
				record.Health = 1f;
				record.ClaimReadyAtUtc = null;
				record.DestroyedBy = 0;
				changed = true;
				Tell( data, "directions_car", Color.White, $"Your {CarCatalog.TitleOf( record.CarId )} is back from the insurers. Call it in with /car.", 5f );
			}

			if ( changed ) data.CarsChanged();
		}
	}

	/// <summary>
	/// Host: owned cars in the world the system isn't tracking (after a code reload, or a car still standing when its
	/// owner reconnects) are taken back on. A copy of an owned car (the duplicator) loses its ownership instead.
	/// </summary>
	void LinkStrayCars()
	{
		foreach ( var owned in Scene.GetAllComponents<RpVehicle>().ToList() )
		{
			if ( !owned.IsValid() || string.IsNullOrEmpty( owned.RecordId ) ) continue;

			if ( _live.TryGetValue( owned.RecordId, out var known ) )
			{
				if ( known.Car == owned.GameObject || !known.Car.IsValid() )
				{
					known.Car = owned.GameObject;
					continue;
				}

				// a second car claiming the same record: a copy
				var copy = owned.GameObject;
				owned.Destroy();
				if ( copy.Network.Active ) copy.Network.Refresh();
				continue;
			}

			var live = new LiveCar { Car = owned.GameObject, RecordId = owned.RecordId, Owner = owned.OwnerSteamId, SinceOccupied = 0 };
			Sample( live );
			_live[owned.RecordId] = live;

			var data = FindOwner( owned.OwnerSteamId );
			var record = data?.FindCarRecord( owned.RecordId );
			if ( record is { State: OwnedCarState.Stored } )
			{
				record.State = OwnedCarState.Out;
				data.PushCars();
			}
		}
	}

	/// <summary>Host: every car gets a tank; cars the dealer didn't sell (staff spawns) start full.</summary>
	void GiveTanks()
	{
		foreach ( var vehicle in Scene.GetAllComponents<FourWheelVehicle>().ToList() )
		{
			if ( !vehicle.IsValid() || vehicle.IsProxy || vehicle.GetComponent<VehicleFuel>() is not null ) continue;

			var tank = vehicle.Components.Create<VehicleFuel>();
			tank.Capacity = 50f;
			tank.Fuel = tank.Capacity;

			if ( vehicle.GameObject.Network.Active ) vehicle.GameObject.Network.Refresh();
		}
	}

	// ---- joining and leaving ----

	/// <summary>Host, from LoadRoleplayData: a car still standing from before a quick reconnect is theirs again.</summary>
	internal void OnOwnerLoaded( PlayerData data )
	{
		foreach ( var record in data.CarRecords )
		{
			if ( !_live.TryGetValue( record.Id, out var live ) || !live.Car.IsValid() || live.Owner != data.SteamId ) continue;

			record.State = live.Wrecked ? record.State : OwnedCarState.Out;
			live.OwnerGone = false;
		}
	}

	/// <summary>Host, before saving: the health and fuel of this player's cars that are out.</summary>
	internal void WriteLiveValues( PlayerData data )
	{
		foreach ( var record in data.CarRecords )
		{
			if ( record.State != OwnedCarState.Out ) continue;

			var live = LiveFor( record );
			if ( live is null || live.Wrecked ) continue;

			Sample( live );
			record.Health = live.Health;
			record.Fuel = live.Fuel;
		}
	}

	void Global.IConnectionEvents.OnPlayerLeft( PlayerData playerData )
	{
		if ( !Networking.IsHost || !playerData.IsValid() ) return;

		_deliveries.RemoveAll( x => x.Owner == playerData.SteamId );

		foreach ( var live in _live.Values.Where( x => x.Owner == playerData.SteamId ) )
		{
			live.OwnerGone = true;
			live.SinceOwnerGone = 0;
		}

		// the file gets the cars' health and fuel now (WriteCarState); "Out" reads back as "Stored"
		playerData.SaveRoleplayData();
	}

	// ---- the owner's marker ----

	internal static void ShowLocalMarker( Vector3 position, string title, string detail )
	{
		var system = Current;
		if ( system is null ) return;

		system._markerAt = position;
		WorldMarkers.Current?.Set( new WorldMarker
		{
			Key = MarkerKey,
			Position = position + Vector3.Up * 70f,
			Icon = "directions_car",
			Title = title,
			Detail = string.IsNullOrEmpty( detail ) ? "Your car" : $"Your car, {detail}",
			Color = new Color( 0.44f, 0.94f, 0.69f ),
		} );
	}

	internal static void ClearLocalMarker()
	{
		if ( Current is { } system ) system._markerAt = null;
		WorldMarkers.Current?.Remove( MarkerKey );
	}

	void UpdateLocalMarker()
	{
		if ( _markerAt is not { } at ) return;

		var player = Player.FindLocalPlayer();
		if ( !player.IsValid() ) return;

		// there, or already driving
		if ( player.WorldPosition.Distance( at ) < 220f || player.GetComponentInParent<FourWheelVehicle>().IsValid() )
			ClearLocalMarker();
	}

	public override void Dispose()
	{
		_live.Clear();
		_deliveries.Clear();
		base.Dispose();
	}
}

/// <summary>Distances and directions in notices: "120 m north-east".</summary>
public static class CarText
{
	/// <summary>Map units are inches.</summary>
	const float MetresPerUnit = 0.0254f;

	public static string Where( Vector3 from, Vector3 to )
	{
		var delta = (to - from).WithZ( 0 );
		var metres = delta.Length * MetresPerUnit;
		if ( metres < 8f ) return "right here";

		var distance = metres >= 1000f ? $"{metres / 1000f:0.0} km" : $"{Math.Max( 10, (int)MathF.Round( metres / 10f ) * 10 )} m";
		return $"{distance} {Compass( delta )}";
	}

	/// <summary>World +x is east and +y north (Rockford's overview in the map survey).</summary>
	static string Compass( Vector3 delta )
	{
		var angle = MathF.Atan2( delta.y, delta.x ).RadianToDegree();
		string[] names = ["east", "north-east", "north", "north-west", "west", "south-west", "south", "south-east"];
		var index = (int)MathF.Round( ((angle % 360f) + 360f) % 360f / 45f ) % 8;
		return names[index];
	}
}
