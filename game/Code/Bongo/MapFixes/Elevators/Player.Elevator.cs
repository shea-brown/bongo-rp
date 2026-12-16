/// <summary>
/// bongo.game: moving a player for an elevator ride. The owning client simulates its own movement, so
/// the host can't set a client's position; it asks the owner to move itself.
/// </summary>
public sealed partial class Player
{
	/// <summary>Owner: jump to <paramref name="position"/> and stop, as TriggerTeleport does.</summary>
	[Rpc.Owner( NetFlags.HostOnly | NetFlags.Reliable )]
	public void ElevatorTeleport( Vector3 position )
	{
		WorldPosition = position;
		GameObject.Transform.ClearInterpolation();

		if ( Controller.IsValid() && Controller.Body.IsValid() )
			Controller.Body.Velocity = Vector3.Zero;
	}

	/// <summary>Owner: ride along with <paramref name="car"/> until it stops (ElevatorCarrySystem).</summary>
	[Rpc.Owner( NetFlags.HostOnly | NetFlags.Reliable )]
	public void ElevatorCarry( GameObject car )
	{
		ElevatorCarrySystem.Current?.Begin( this, car );
	}

	/// <summary>Owner: fade the screen to black for a car-less ride, hiding the move (RpScreenFade).</summary>
	[Rpc.Owner( NetFlags.HostOnly | NetFlags.Reliable )]
	public void ElevatorFade( float blackSeconds )
	{
		Bongo.RP.UI.RpScreenFade.Flash( blackSeconds );
	}
}
