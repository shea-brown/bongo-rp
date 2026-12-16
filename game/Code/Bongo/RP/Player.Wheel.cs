using Sandbox.UI;

/// <summary>
/// Host actions behind the hold-C wheel (RpContextWheel): give money to the player you're looking at, and lock
/// or unlock the door you're looking at. Drop money reuses RequestDropMoney; sell all doors is the M menu's.
/// </summary>
public sealed partial class Player
{
	const float WheelReach = 200f;

	/// <summary>What the local player is looking at, within reach: a player or a roleplay door, or null.</summary>
	public GameObject LookTarget()
	{
		var eye = EyeTransform;
		var tr = Scene.Trace.Ray( eye.Position, eye.Position + eye.Rotation.Forward * WheelReach )
			.IgnoreGameObjectHierarchy( GameObject )
			.Run();

		return tr.Hit && tr.GameObject.IsValid() ? tr.GameObject : null;
	}

	public Player LookedAtPlayer() => LookTarget()?.Root.GetComponent<Player>();

	public RoleplayDoor LookedAtDoor()
	{
		for ( var go = LookTarget(); go.IsValid(); go = go.Parent )
		{
			if ( go.GetComponent<RoleplayDoor>() is { } door )
				return door;
		}

		return null;
	}

	[Rpc.Host]
	public void RequestGiveMoney( Guid targetConnectionId, int amount )
	{
		if ( Rpc.Caller != Network.Owner || !PlayerData.IsValid() ) return;

		var target = Player.FindForConnection( Connection.Find( targetConnectionId ) );
		if ( !target.IsValid() || target == this || !target.PlayerData.IsValid() )
		{
			Notices.SendNotice( Network.Owner, "block", Color.Red, "Look at a player to give them money.", 3 );
			return;
		}

		if ( target.WorldPosition.Distance( WorldPosition ) > WheelReach * 1.5f )
		{
			Notices.SendNotice( Network.Owner, "block", Color.Red, "Get closer to give them money.", 3 );
			return;
		}

		if ( amount <= 0 )
		{
			Notices.SendNotice( Network.Owner, "block", Color.Red, "Enter a valid amount to give.", 3 );
			return;
		}

		if ( !PlayerData.TryTakeMoney( amount ) )
		{
			Notices.SendNotice( Network.Owner, "block", Color.Red, "You don't have enough money.", 3 );
			return;
		}

		target.PlayerData.GiveMoney( amount );
		Notices.SendNotice( Network.Owner, "payments", Color.Green, $"Gave {MoneyFormatter.Format( amount )} to {target.RpName}.", 3 );
		Notices.SendNotice( target.Network.Owner, "payments", Color.Green, $"{RpName} gave you {MoneyFormatter.Format( amount )}.", 4 );
	}
}
