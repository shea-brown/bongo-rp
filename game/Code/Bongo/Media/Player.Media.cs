/// <summary>bongo.game media: the M menu shop's door for radios (Media/MediaRadio.cs) and TVs (Media/MediaTv.cs).</summary>
public sealed partial class Player
{
	[Rpc.Host]
	public void RequestBuyMedia( string id )
	{
		if ( Rpc.Caller != Network.Owner ) return;
		if ( MediaTv.FindShopItem( id ) is not null ) MediaTv.TryBuy( this, id );
		else MediaRadio.TryBuy( this, id );
	}
}
