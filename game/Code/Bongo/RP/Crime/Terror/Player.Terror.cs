using Sandbox.UI;

/// <summary>
/// bongo.game: the Terrorist's door to the host (Crime/Terror/TerrorSystem.cs), from the hold-C wheel's "Start attack".
/// The host checks the job, the cooldown and the police online itself.
/// </summary>
public sealed partial class Player
{
	/// <summary>Owner, a Terrorist: start an attack where you stand.</summary>
	[Rpc.Host]
	public void RequestStartAttack()
	{
		if ( Rpc.Caller != Network.Owner || !PlayerData.IsValid() ) return;

		var system = TerrorSystem.Current;
		if ( system is null ) return;

		if ( !system.TryStartAttack( PlayerData, false, out var error ) && !string.IsNullOrEmpty( error ) )
			Notices.SendNotice( Network.Owner, "block", Color.Orange, error, 4 );
	}
}
