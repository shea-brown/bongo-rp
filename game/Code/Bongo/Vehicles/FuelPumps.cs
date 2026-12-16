using System.IO;
using Sandbox.UI;

/// <summary>
/// bongo.game: the gas stations' pumps (docs/cars-dealer-and-ownership.md, section 9). Every peer finds the map's pumps
/// by model file name (shellpump1: Rockford has eight, four at the west station around (-13920, 2640) and four at the
/// north-east one around (288, 3950), read from the map's scene file 2026-12-10) and adds a local, never-networked
/// <see cref="FuelPump"/> to each, the way BankSystem does ATMs. Pressing one takes its nozzle (<see cref="FuelNozzle"/>,
/// the hands-on way, since 2026-12-10) through a host RPC (<see cref="Player.RequestTakeNozzle"/>); with
/// <see cref="QuickFill"/> on it fills up the car you're next to in one press instead (<see cref="Player.RequestRefuel"/>,
/// the first slice's way). The host checks against its own list that you're standing at one.
/// </summary>
public sealed class FuelPumps : GameObjectSystem<FuelPumps>
{
	public static readonly string[] PumpModels = ["shellpump1"];

	[Title( "Quick Fill At Pumps" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 76 )]
	[ConVar( "bongo.cars.fuel_quick", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Pumps fill the car beside them in one press, instead of taking the nozzle to the car's fuel door." )]
	public static bool QuickFill { get; set; } = false;

	/// <summary>How far from a pump (player origin to pump origin) the host accepts a refuel.</summary>
	public const float UseReach = 220f;

	/// <summary>How far from the pump the car may stand.</summary>
	public const float CarReach = 650f;

	const float ScanInterval = 5f;

	readonly List<FuelPump> _pumps = new();
	RealTimeSince _sinceScan = ScanInterval;

	public FuelPumps( Scene scene ) : base( scene )
	{
		if ( scene.IsEditor ) return;
		Listen( Stage.StartUpdate, 0, Tick, "FuelPumps" );
	}

	public IReadOnlyList<FuelPump> Pumps => _pumps;

	void Tick()
	{
		if ( _sinceScan < ScanInterval ) return;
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
		_pumps.RemoveAll( x => !x.IsValid() );
		var before = _pumps.Count;

		foreach ( var renderer in Scene.GetAllComponents<ModelRenderer>() )
		{
			var go = renderer.GameObject;
			if ( !go.IsValid() || !go.Enabled ) continue;

			var key = ModelKey( renderer.Model );
			if ( key is null || !PumpModels.Any( x => string.Equals( x, key, StringComparison.OrdinalIgnoreCase ) ) ) continue;

			// map props only: a pump model spawned from the spawn menu isn't a gas station
			if ( go.Components.Get<FuelPump>() is not null || !MapProps.IsMapObject( go ) ) continue;

			var pump = go.Components.Create<FuelPump>();
			_pumps.Add( pump );
		}

		if ( _pumps.Count != before )
			Log.Info( $"[Cars] {_pumps.Count} fuel pumps found." );
	}

	/// <summary>The nearest pump to a position, or null.</summary>
	public FuelPump Nearest( Vector3 position ) => _pumps.Where( x => x.IsValid() ).MinBy( x => (x.WorldPosition - position).LengthSquared );

	/// <summary>"Nearest pump: 1.2 km north-west." for the fuel warnings, or "" with no pumps on the map.</summary>
	public static string NearestPumpText( Vector3 from )
	{
		var pump = Current?.Nearest( from );
		if ( !pump.IsValid() ) return "";

		return $"Nearest pump: {CarText.Where( from, pump.WorldPosition )}.";
	}

	/// <summary>
	/// Host: fill up a car for <paramref name="player"/> at a pump: the car they're in, else the nearest one within
	/// <see cref="CarReach"/> of the pump that they own, share or just got out of. Paid at the pump (cash, then bank);
	/// a player short of money buys what they can afford.
	/// </summary>
	public static void TryRefuel( Player player )
	{
		if ( !Networking.IsHost || !player.IsValid() || player.PlayerData is not { } data ) return;

		var connection = player.Network.Owner;
		var pump = Current?.Nearest( player.WorldPosition );
		if ( !pump.IsValid() || pump.WorldPosition.Distance( player.WorldPosition ) > UseReach )
		{
			Notices.SendNotice( connection, "block", Color.Red, "Stand at a pump to fill up.", 3 );
			return;
		}

		var tank = FindCarAt( player, pump.WorldPosition );
		if ( !tank.IsValid() )
		{
			Notices.SendNotice( connection, "local_gas_station", Color.Red, "Park your car by the pump first.", 3 );
			return;
		}

		var space = tank.Capacity - tank.Fuel;
		if ( space < 0.5f && tank.Fuel > 0f )
		{
			Notices.SendNotice( connection, "local_gas_station", Color.White, "The tank's already full.", 3 );
			return;
		}

		var price = Math.Max( 0, VehicleFuel.PricePerUnit );
		var units = MathF.Max( space, 0.1f );
		var cost = (int)MathF.Ceiling( units * price );

		var funds = (long)data.Money + Math.Max( 0, data.BankBalance );
		if ( cost > funds )
		{
			units = price > 0 ? MathF.Floor( funds / (float)price ) : units;
			cost = (int)MathF.Ceiling( units * price );
			if ( units < 1f )
			{
				Notices.SendNotice( connection, "block", Color.Red, $"Fuel is {MoneyFormatter.Format( price )} a unit; you can't afford any.", 3 );
				return;
			}
		}

		if ( cost > 0 && !PersonalVehicleSystem.TryPay( data, cost, bankFirst: false ) )
		{
			Notices.SendNotice( connection, "block", Color.Red, "The payment didn't go through.", 3 );
			return;
		}

		tank.SetFuel( tank.Fuel + units );
		Notices.SendNotice( connection, "local_gas_station", Color.White, $"Filled up: {units:0.#} units for {MoneyFormatter.Format( cost )}.", 4 );
	}

	/// <summary>
	/// Who may fill which car: yours, shared with you (props and "cars and radios" in the M menu), or nobody's (staff
	/// spawns). Host (sharing is only known there).
	/// </summary>
	public static bool MayFuel( VehicleFuel tank, Connection connection )
	{
		if ( !tank.IsValid() || connection is null ) return false;

		// spawn-menu cars have a lock too now (car-passengers) but stay anyone's to fuel; dealer cars need access
		var owned = tank.GetComponent<RpVehicle>();
		return !owned.IsValid() || !owned.IsDealerCar || owned.HasAccess( connection );
	}

	/// <summary>The pump at <paramref name="position"/> (this peer's own), or null.</summary>
	public FuelPump PumpAt( Vector3 position )
	{
		var pump = Nearest( position );
		return pump.IsValid() && pump.WorldPosition.Distance( position ) < 4f ? pump : null;
	}

	/// <summary>Host: <paramref name="player"/> takes the nozzle off the pump at <paramref name="pumpPosition"/>.</summary>
	public static void TakeNozzle( Player player, Vector3 pumpPosition )
	{
		if ( !Networking.IsHost || !player.IsValid() || player.IsSeated ) return;

		var connection = player.Network.Owner;
		var pump = Current?.PumpAt( pumpPosition );
		if ( !pump.IsValid() || pump.WorldPosition.Distance( player.WorldPosition ) > UseReach )
		{
			Notices.SendNotice( connection, "block", Color.Red, "Stand at a pump to take the nozzle.", 3 );
			return;
		}

		var scene = player.Scene;
		var existing = FuelNozzle.ForPump( scene, pump.WorldPosition );
		if ( existing.IsValid() )
		{
			if ( existing.Holder == player.GameObject )
			{
				existing.HangUp();
				return;
			}

			var name = existing.HolderPlayer?.PlayerData?.DisplayName;
			Notices.SendNotice( connection, "local_gas_station", Color.White, $"{(string.IsNullOrEmpty( name ) ? "Someone" : name)} is using this pump.", 3 );
			return;
		}

		// one nozzle a person: taking a second puts the first back
		FuelNozzle.HeldBy( scene, player.GameObject )?.HangUp();

		FuelNozzle.Create( pump, player );
	}

	/// <summary>Host: <paramref name="player"/> hangs up the nozzle they're using.</summary>
	public static void HangUpNozzle( Player player )
	{
		if ( !Networking.IsHost || !player.IsValid() ) return;
		FuelNozzle.HeldBy( player.Scene, player.GameObject )?.HangUp();
	}

	static VehicleFuel FindCarAt( Player player, Vector3 pump )
	{
		var connection = player.Network.Owner;

		var seated = player.GetComponentInParent<FourWheelVehicle>()?.GetComponent<VehicleFuel>();
		if ( seated.IsValid() ) return seated;

		VehicleFuel best = null;
		var bestDistance = float.MaxValue;
		foreach ( var tank in Game.ActiveScene.GetAllComponents<VehicleFuel>() )
		{
			if ( !tank.IsValid() ) continue;

			var distance = tank.WorldPosition.Distance( pump );
			if ( distance > CarReach ) continue;

			// someone else's owned car only if they share with you; unowned cars (staff spawns) are anyone's
			if ( !MayFuel( tank, connection ) ) continue;

			if ( distance < bestDistance )
			{
				best = tank;
				bestDistance = distance;
			}
		}

		return best;
	}
}

/// <summary>
/// bongo.game: a gas pump you can press (<see cref="FuelPumps"/>): takes its nozzle (<see cref="FuelNozzle"/>) or hangs
/// it back up; with <see cref="FuelPumps.QuickFill"/> on, fills up the car beside it in one press. Local to each peer,
/// never networked.
/// </summary>
public sealed class FuelPump : Component, Component.IPressable
{
	static Player GetPlayer( IPressable.Event e ) => e.Source.IsValid() ? e.Source.GameObject.Root.GetComponent<Player>() : null;

	FuelNozzle Nozzle => FuelNozzle.ForPump( Scene, WorldPosition );

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e )
	{
		var price = $"{MoneyFormatter.Format( VehicleFuel.PricePerUnit )} a unit";
		if ( FuelPumps.QuickFill )
			return new IPressable.Tooltip( "Fill up", "local_gas_station", $"{price}, for the car beside the pump" );

		var nozzle = Nozzle;
		if ( nozzle.IsValid() )
		{
			var player = GetPlayer( e );
			if ( player.IsValid() && nozzle.Holder == player.GameObject )
				return new IPressable.Tooltip( "Hang up the nozzle", "local_gas_station", nozzle.Dispensed > 0f ? $"{nozzle.Dispensed:0.#} units, {MoneyFormatter.Format( nozzle.ShownCost )}" : null );

			var name = nozzle.HolderPlayer?.PlayerData?.DisplayName;
			return new IPressable.Tooltip( "Pump in use", "local_gas_station", string.IsNullOrEmpty( name ) ? null : $"{name} has the nozzle" );
		}

		return new IPressable.Tooltip( "Take the nozzle", "local_gas_station", $"{price}. Take it to your car's fuel door" );
	}

	bool IPressable.CanPress( IPressable.Event e )
	{
		if ( GetPlayer( e ) is not { } player || player.IsDowned ) return false;
		if ( FuelPumps.QuickFill ) return true;

		var nozzle = Nozzle;
		return !nozzle.IsValid() || nozzle.Holder == player.GameObject;
	}

	bool IPressable.Press( IPressable.Event e )
	{
		var player = GetPlayer( e );
		if ( !player.IsValid() || player.IsProxy ) return true;

		if ( FuelPumps.QuickFill )
		{
			player.RequestRefuel();
			Sound.Play( "sounds/ui/ui.spawn.sound" );
			return true;
		}

		var nozzle = Nozzle;
		if ( nozzle.IsValid() && nozzle.Holder == player.GameObject )
			player.RequestHangUpNozzle();
		else
			player.RequestTakeNozzle( WorldPosition );

		return true;
	}
}
