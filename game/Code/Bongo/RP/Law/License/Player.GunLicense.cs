/// <summary>bongo.game: the gun license clerk's door to the host (<see cref="GunLicenseOffice"/>). The host checks everything itself.</summary>
public sealed partial class Player
{
	/// <summary>Owner: pressed "Apply" or "Renew" in the clerk's menu.</summary>
	[Rpc.Host]
	public void RequestBuyGunLicense()
	{
		if ( Rpc.Caller != Network.Owner || !PlayerData.IsValid() ) return;
		GunLicenseOffice.Current?.TryBuy( PlayerData );
	}
}
