/// <summary>bongo.game trade (docs/crime-launch-plan.md, "Built: E"): the M shop's Trade section, the client's requests.</summary>
public sealed partial class Player
{
	[Rpc.Host]
	public void RequestBuyShipment( string weaponPath )
	{
		if ( Rpc.Caller != Network.Owner ) return;
		GunShipment.TryBuy( this, weaponPath );
	}

	[Rpc.Host]
	public void RequestBuyShelf()
	{
		if ( Rpc.Caller != Network.Owner ) return;
		MerchantShelf.TryBuy( this );
	}
}
