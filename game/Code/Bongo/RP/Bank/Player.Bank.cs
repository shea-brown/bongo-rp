/// <summary>
/// bongo.game: the ATM panel's door to the host (docs/banking.md). The host checks the player is standing at
/// an ATM or the teller line before any money moves (<see cref="BankSystem.TryTransact"/>).
/// </summary>
public sealed partial class Player
{
	[Rpc.Host]
	public void RequestBankTransaction( bool deposit, int amount )
	{
		if ( Rpc.Caller != Network.Owner || !PlayerData.IsValid() ) return;
		BankSystem.TryTransact( this, deposit, amount );
	}
}
