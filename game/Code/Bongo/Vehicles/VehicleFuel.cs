using Sandbox.UI;

/// <summary>
/// bongo.game: a car's fuel, the "really forgiving" way (2026-12-09; docs/cars-dealer-and-ownership.md, section 9).
/// A full tank lasts about <see cref="TankMinutes"/> minutes of driving: burned at the full rate only with the throttle
/// down, a tenth of it idling, double while boosting. The driver gets one notice at 25% and one at 10% per tank, with
/// the nearest pump. Empty isn't a stop: the car goes into reserve (<see cref="ReservePower"/> of its power, at most
/// <see cref="ReserveMph"/>) for <see cref="ReserveMinutes"/> more minutes of driving; only then does the engine cut.
///
/// The host burns it and syncs <see cref="Fuel"/>; the vehicle panel (VehicleHud) shows it. The drivetrain asks
/// <see cref="LimitThrottle"/> through one hook (FourWheelVehicle.Fuel.cs). Added on the host: before spawn for owned
/// cars (with their saved fuel), and by <see cref="PersonalVehicleSystem"/> to any other car (full tank). Refuel at
/// a gas station's pumps (<see cref="FuelPumps"/>).
/// </summary>
[Title( "Vehicle Fuel" ), Category( "Vehicles" ), Icon( "local_gas_station" )]
public sealed class VehicleFuel : Component
{
	[Title( "Fuel" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 70 )]
	[ConVar( "bongo.cars.fuel", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Cars use fuel. Off: tanks never empty." )]
	public static bool FuelEnabled { get; set; } = true;

	[Title( "Minutes Per Tank" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 71 ), Range( 1, 600 ), Step( 5 )]
	[ConVar( "bongo.cars.fuel_minutes", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Minutes of driving (throttle down) on a full tank. Idling burns a tenth as much." )]
	public static float TankMinutes { get; set; } = 60f;

	[Title( "Reserve Minutes" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 72 ), Range( 0, 60 ), Step( 1 )]
	[ConVar( "bongo.cars.fuel_reserve_minutes", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Minutes of limp-mode driving after the tank reads empty, before the engine cuts." )]
	public static float ReserveMinutes { get; set; } = 5f;

	[Title( "Reserve Power" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 73 ), Range( 0.05f, 1 ), Step( 0.05f )]
	[ConVar( "bongo.cars.fuel_reserve_power", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Fraction of engine power while running on the reserve." )]
	public static float ReservePower { get; set; } = 0.3f;

	[Title( "Reserve Top Speed" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 74 ), Range( 5, 150 ), Step( 5 )]
	[ConVar( "bongo.cars.fuel_reserve_mph", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Top speed in mph while running on the reserve." )]
	public static float ReserveMph { get; set; } = 35f;

	[Title( "Fuel Price" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 75 ), Range( 0, 100 ), Step( 1 )]
	[ConVar( "bongo.cars.fuel_price", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Dollars per unit of fuel at the pumps (a Saba holds 50)." )]
	public static int PricePerUnit { get; set; } = 2;

	/// <summary>Units in a full tank.</summary>
	[Property] public float Capacity { get; set; } = 50f;

	/// <summary>Units left, synced from the host in tenths.</summary>
	[Sync( SyncFlags.FromHost )] public float Fuel { get; set; } = 50f;

	/// <summary>Seconds of reserve driving left once <see cref="Fuel"/> is 0.</summary>
	[Sync( SyncFlags.FromHost )] public float ReserveSecondsLeft { get; set; } = -1f;

	public float Fraction => Capacity > 0 ? Math.Clamp( Fuel / Capacity, 0f, 1f ) : 0f;
	public bool OnReserve => FuelEnabled && Fuel <= 0f && ReserveSecondsLeft > 0f;
	public bool IsDry => FuelEnabled && Fuel <= 0f && ReserveSecondsLeft == 0f;

	/// <summary>Units burned per second of driving, from <see cref="TankMinutes"/>.</summary>
	public float BurnPerSecond => Capacity / (MathF.Max( 1f, TankMinutes ) * 60f);

	FourWheelVehicle _vehicle;
	float _exact = -1f;
	bool _warned25, _warned10, _warnedReserve, _warnedDry;

	protected override void OnStart()
	{
		_vehicle = GetComponent<FourWheelVehicle>();
		if ( Networking.IsHost ) ResetWarnings();
	}

	/// <summary>Host: sets the tank (clamped), clears the reserve and the warnings that no longer apply.</summary>
	public void SetFuel( float units )
	{
		if ( !Networking.IsHost ) return;

		_exact = Math.Clamp( units, 0f, Capacity );
		Fuel = MathF.Round( _exact, 1 );
		if ( _exact > 0f )
		{
			_reserveExact = -1f;
			ReserveSecondsLeft = -1f;
		}
		ResetWarnings();
	}

	/// <summary>Units in the tank, unrounded (host; elsewhere the synced tenths).</summary>
	public float Exact => _exact >= 0f ? _exact : Fuel;

	/// <summary>Host: pours <paramref name="units"/> in (the hands-on pump, <see cref="FuelNozzle"/>), without the tenths rounding piling up.</summary>
	public void AddFuel( float units )
	{
		if ( !Networking.IsHost || units <= 0f ) return;
		SetFuel( Exact + units );
	}

	void ResetWarnings()
	{
		var fraction = Capacity > 0 ? (_exact >= 0 ? _exact : Fuel) / Capacity : 1f;
		_warned25 = fraction <= 0.25f;
		_warned10 = fraction <= 0.10f;
		_warnedReserve = fraction <= 0f && ReserveSecondsLeft >= 0f;
		_warnedDry = fraction <= 0f && ReserveSecondsLeft == 0f;
	}

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost || !FuelEnabled ) return;
		if ( !_vehicle.IsValid() ) _vehicle = GetComponent<FourWheelVehicle>();
		if ( !_vehicle.IsValid() || !_vehicle.IsEngineOn ) return;

		if ( _exact < 0f ) _exact = Math.Clamp( Fuel, 0f, Capacity );

		var rate = _vehicle.ThrottleDown ? 1f : 0.1f;
		if ( _vehicle.Boosting ) rate *= 2f;
		var burn = BurnPerSecond * rate * Time.Delta;

		if ( _exact > 0f )
		{
			_exact = MathF.Max( 0f, _exact - burn );
			var shown = MathF.Round( _exact, 1 );
			if ( _exact > 0f && shown <= 0f ) shown = 0.1f; // never read empty before it is
			if ( shown != Fuel ) Fuel = shown;

			if ( _exact <= 0f )
			{
				Fuel = 0f;
				StartReserve();
			}

			Warn();
			return;
		}

		// the reserve is counted in seconds of driving, at the same rates; whole seconds are synced
		if ( _reserveExact < 0f ) _reserveExact = ReserveSecondsLeft;
		if ( _reserveExact > 0f )
		{
			_reserveExact = MathF.Max( 0f, _reserveExact - rate * Time.Delta );
			var shown = MathF.Ceiling( _reserveExact );
			if ( shown != ReserveSecondsLeft ) ReserveSecondsLeft = shown;
		}

		Warn();
	}

	/// <summary>Seconds of reserve left, exact (host). -1: not on the reserve.</summary>
	float _reserveExact = -1f;

	void StartReserve()
	{
		_reserveExact = MathF.Max( 0f, ReserveMinutes * 60f );
		ReserveSecondsLeft = MathF.Ceiling( _reserveExact );
	}

	/// <summary>Host, from the drivetrain: the driver's throttle after the tank has its say.</summary>
	public float LimitThrottle( float throttle, float absMph )
	{
		if ( !FuelEnabled || throttle == 0f || Fuel > 0f ) return throttle;

		if ( ReserveSecondsLeft > 0f )
		{
			if ( absMph > ReserveMph ) return 0f;
			return throttle * ReservePower;
		}

		// a car added with an empty tank and no reserve started yet gets its reserve now
		if ( ReserveSecondsLeft < 0f )
		{
			StartReserve();
			return ReserveSecondsLeft > 0f ? throttle * ReservePower : 0f;
		}

		return 0f;
	}

	void Warn()
	{
		var driver = Driver();
		var fraction = Fraction;

		if ( !_warned25 && fraction <= 0.25f && fraction > 0.10f )
		{
			_warned25 = true;
			Notify( driver, "local_gas_station", new Color( 1f, 0.71f, 0.28f ), $"Fuel low: about {MinutesLeft()} minutes left. {FuelPumps.NearestPumpText( WorldPosition )}" );
		}
		else if ( !_warned10 && fraction <= 0.10f && fraction > 0f )
		{
			_warned10 = _warned25 = true;
			Notify( driver, "local_gas_station", Color.Red, $"Fuel very low: about {MinutesLeft()} minutes left. {FuelPumps.NearestPumpText( WorldPosition )}" );
		}
		else if ( !_warnedReserve && Fuel <= 0f && ReserveSecondsLeft > 0f )
		{
			_warnedReserve = _warned10 = _warned25 = true;
			Notify( driver, "local_gas_station", Color.Red, $"Out of fuel: running on the reserve, slowly, for about {MathF.Ceiling( ReserveSecondsLeft / 60f )} minutes. {FuelPumps.NearestPumpText( WorldPosition )}" );
		}
		else if ( !_warnedDry && Fuel <= 0f && ReserveSecondsLeft == 0f )
		{
			_warnedDry = _warnedReserve = _warned10 = _warned25 = true;
			Notify( driver, "local_gas_station", Color.Red, $"The engine's cut out: the tank is dry. {FuelPumps.NearestPumpText( WorldPosition )}" );
		}
	}

	int MinutesLeft() => Math.Max( 1, (int)MathF.Round( (_exact >= 0 ? _exact : Fuel) / MathF.Max( 0.0001f, BurnPerSecond ) / 60f ) );

	Connection Driver()
	{
		var occupant = _vehicle?.Seat?.GetOccupant();
		if ( !occupant.IsValid() ) return null;
		return occupant.GetComponent<Player>()?.Network.Owner ?? occupant.Network.Owner;
	}

	static void Notify( Connection driver, string icon, Color color, string text )
	{
		if ( driver is null ) return;
		Notices.SendNotice( driver, icon, color, text, 8 );
	}
}
