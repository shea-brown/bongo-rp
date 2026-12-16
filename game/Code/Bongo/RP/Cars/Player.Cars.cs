using Sandbox.UI;

/// <summary>
/// bongo.game: the dealer menu's and the pumps' doors to the host (docs/cars-dealer-and-ownership.md). Everything at
/// the dealer checks the player stands at one (<see cref="CarDealers.DealerNear"/>); the pump checks its own.
/// </summary>
public sealed partial class Player
{
	bool CanUseCarCounter( out PlayerData data )
	{
		data = PlayerData;
		if ( Rpc.Caller != Network.Owner || !data.IsValid() || Health <= 0 || IsDowned ) return false;

		if ( CarDealers.Current?.DealerNear( WorldPosition ) is null )
		{
			Notices.SendNotice( Network.Owner, "block", Color.Red, "Talk to a car dealer at the counter.", 3 );
			return false;
		}

		return true;
	}

	[Rpc.Host]
	public void RequestBuyCar( string carId )
	{
		if ( !CanUseCarCounter( out var data ) ) return;
		PersonalVehicleSystem.Current?.Buy( data, carId );
	}

	/// <summary>"Take out here": put an owned car on the dealership lot.</summary>
	[Rpc.Host]
	public void RequestTakeOutCar( string recordId )
	{
		if ( !CanUseCarCounter( out var data ) ) return;
		PersonalVehicleSystem.Current?.TakeOutAtLot( data, data.FindCarRecord( recordId ) );
	}

	[Rpc.Host]
	public void RequestRepairCar( string recordId )
	{
		if ( !CanUseCarCounter( out var data ) ) return;
		PersonalVehicleSystem.Current?.Repair( data, data.FindCarRecord( recordId ) );
	}

	[Rpc.Host]
	public void RequestSellCar( string recordId )
	{
		if ( !CanUseCarCounter( out var data ) ) return;
		PersonalVehicleSystem.Current?.Sell( data, data.FindCarRecord( recordId ) );
	}

	/// <summary>Store, from anywhere (the dealer menu now, the phone later).</summary>
	[Rpc.Host]
	public void RequestStoreCar( string recordId )
	{
		if ( Rpc.Caller != Network.Owner || PlayerData is not { } data ) return;
		PersonalVehicleSystem.Current?.Store( data, data.FindCarRecord( recordId ) );
	}

	/// <summary>Claim on the insurance, from anywhere (GTA's phone call).</summary>
	[Rpc.Host]
	public void RequestClaimCar( string recordId )
	{
		if ( Rpc.Caller != Network.Owner || PlayerData is not { } data ) return;
		PersonalVehicleSystem.Current?.Claim( data, data.FindCarRecord( recordId ) );
	}

	/// <summary>Call the car in, from anywhere.</summary>
	[Rpc.Host]
	public void RequestCallCar( string recordId )
	{
		if ( Rpc.Caller != Network.Owner || PlayerData is not { } data ) return;
		PersonalVehicleSystem.Current?.CallIn( data, data.FindCarRecord( recordId ) );
	}

	/// <summary>Fill up at a pump in one press (<see cref="FuelPumps"/>), when the server has quick fill on.</summary>
	[Rpc.Host]
	public void RequestRefuel()
	{
		if ( Rpc.Caller != Network.Owner || Health <= 0 || IsDowned || !FuelPumps.QuickFill ) return;
		FuelPumps.TryRefuel( this );
	}

	/// <summary>Take the nozzle off the pump at <paramref name="pumpPosition"/> (<see cref="FuelNozzle"/>).</summary>
	[Rpc.Host]
	public void RequestTakeNozzle( Vector3 pumpPosition )
	{
		if ( Rpc.Caller != Network.Owner || Health <= 0 || IsDowned || FuelPumps.QuickFill ) return;
		FuelPumps.TakeNozzle( this, pumpPosition );
	}

	/// <summary>Hang up the nozzle you're using.</summary>
	[Rpc.Host]
	public void RequestHangUpNozzle()
	{
		if ( Rpc.Caller != Network.Owner ) return;
		FuelPumps.HangUpNozzle( this );
	}

	/// <summary>Holding use at <paramref name="car"/>'s fuel door with the nozzle (on), or letting go (off).</summary>
	[Rpc.Host]
	public void RequestNozzleFlow( GameObject car, bool on )
	{
		if ( Rpc.Caller != Network.Owner ) return;
		FuelNozzle.HeldBy( Scene, GameObject )?.RequestFlow( car, on && Health > 0 && !IsDowned );
	}
}
