/// <summary>
/// bongo.game: the motor pool menu's doors to the host (<see cref="MotorPoolSystem"/>). The system checks the player
/// stands by the pool's NPC and is in its jobs.
/// </summary>
public sealed partial class Player
{
	/// <summary>Take <paramref name="carId"/> from the motor pool <paramref name="pool"/>.</summary>
	[Rpc.Host]
	public void RequestMotorPoolTake( string pool, string carId )
	{
		if ( Rpc.Caller != Network.Owner || Health <= 0 || IsDowned ) return;
		MotorPoolSystem.Current?.Take( this, pool, carId );
		SendMotorPoolStatus();
	}

	/// <summary>Hand your job car back at the NPC (it must be in the pool's yard and empty).</summary>
	[Rpc.Host]
	public void RequestMotorPoolReturn( string pool )
	{
		if ( Rpc.Caller != Network.Owner || Health <= 0 || IsDowned ) return;
		MotorPoolSystem.Current?.Return( this, pool );
	}

	/// <summary>The menu asks how long until it may hand out another car (after a destroyed one).</summary>
	[Rpc.Host]
	public void RequestMotorPoolStatus()
	{
		if ( Rpc.Caller != Network.Owner ) return;
		SendMotorPoolStatus();
	}

	void SendMotorPoolStatus() => ReceiveMotorPoolStatus( MotorPoolSystem.Current?.CooldownFor( PlayerData ) ?? 0f );

	[Rpc.Owner( NetFlags.HostOnly | NetFlags.Reliable )]
	void ReceiveMotorPoolStatus( float cooldownSeconds ) => Bongo.RP.UI.MotorPoolMenu.Current?.SetCooldown( cooldownSeconds );
}
