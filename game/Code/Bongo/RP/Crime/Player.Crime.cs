/// <summary>
/// bongo.game: the crime loops' door to the host (Crime/CrimeSystem.cs). The host checks job, reach and
/// cooldowns itself; these only say what the player is doing. Also hears this player's guns fire (the weapon's
/// attack event reaches the holder on every peer, the host included), for hold-ups (Crime/CrimeSystem.Gunpoint.cs).
/// </summary>
public sealed partial class Player : BaseCombatWeapon.IEvents
{
	/// <summary>Host: a shot from this player's gun may intimidate a shop clerk (a hold-up starts or hurries).</summary>
	void BaseCombatWeapon.IEvents.OnWeaponEvent( BaseCombatWeapon weapon, string name )
	{
		if ( !Networking.IsHost || name != WeaponEvents.Attack || !weapon.IsValid() ) return;
		if ( GetComponent<PlayerInventory>()?.ActiveWeapon != weapon ) return;
		CrimeSystem.Current?.OnGunfire( this, weapon );
	}

	/// <summary>Owner: started holding use on a register to rob it.</summary>
	[Rpc.Host]
	public void RequestRobStart( string registerKey )
	{
		if ( Rpc.Caller != Network.Owner || !PlayerData.IsValid() ) return;
		CrimeSystem.Current?.TryStartRobbery( PlayerData, registerKey );
	}

	/// <summary>Owner: let go of the register.</summary>
	[Rpc.Host]
	public void RequestRobStop()
	{
		if ( Rpc.Caller != Network.Owner || !PlayerData.IsValid() ) return;
		CrimeSystem.Current?.StopRobbery( PlayerData, "you let go of the register.", holdOnly: true );
	}

	/// <summary>Owner, an officer: held use on a money printer long enough to seize it.</summary>
	[Rpc.Host]
	public void RequestSeizePrinter( GameObject printer )
	{
		if ( Rpc.Caller != Network.Owner || !PlayerData.IsValid() || !printer.IsValid() ) return;
		CrimeSystem.TrySeizePrinter( PlayerData, printer.GetComponent<MoneyPrinter>() );
	}
}
