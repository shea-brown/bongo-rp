/// <summary>
/// bongo.game: a player's bank balance (docs/banking.md). Cash (<see cref="Money"/>) is what you carry: it
/// can be robbed and part of it drops when you die. The bank is safe, earns a little interest and is
/// reached only at an ATM or the bank's teller line (2026-12-09: no banking by phone).
///
/// The balance is host-authoritative and is not a [Sync] property: only its owner may see it. The host
/// sends it to the owner's machine alone (<see cref="ReceiveBankBalance"/>), which keeps it in
/// <see cref="LocalBankBalance"/> for the ATM panel and the HUD's bank line. Saved with the rest of the
/// player in <see cref="RpSaveData.Bank"/>.
/// </summary>
public sealed partial class PlayerData
{
	/// <summary>Keeps sums inside an int with room to spare.</summary>
	public const int MaxBankBalance = 1_000_000_000;

	/// <summary>Host only: the balance. Always 0 on other peers; the owner reads <see cref="LocalBankBalance"/>.</summary>
	public int BankBalance { get; private set; }

	/// <summary>Owner's machine (and the host): the last balance the host sent. -1 until the first one arrives.</summary>
	public int LocalBankBalance { get; private set; } = -1;

	/// <summary>Owner's machine: the change that came with the last update (+45 salary, -500 withdrawal).</summary>
	public int LocalBankChange { get; private set; }

	/// <summary>Owner's machine: time since <see cref="LocalBankChange"/> arrived, for the HUD's bank line.</summary>
	public RealTimeSince SinceLocalBankChange { get; private set; } = 9999f;

	/// <summary>Host: puts money into the bank from outside (salary, interest, an admin). Returns what fitted.</summary>
	public int GiveBank( int amount )
	{
		if ( !Networking.IsHost || amount <= 0 ) return 0;

		var added = (int)Math.Min( amount, (long)MaxBankBalance - BankBalance );
		if ( added <= 0 ) return 0;

		BankBalance += added;
		OnBankChanged( added );
		return added;
	}

	/// <summary>Host: takes money out of the bank to nowhere (the robbery cut). False if there isn't that much.</summary>
	public bool TryTakeBank( int amount )
	{
		if ( !Networking.IsHost || amount < 0 || amount > BankBalance ) return false;
		if ( amount == 0 ) return true;

		BankBalance -= amount;
		OnBankChanged( -amount );
		return true;
	}

	/// <summary>Host: cash into the bank. Callers check the player is at a terminal (<see cref="BankSystem.TryTransact"/>).</summary>
	public bool TryDeposit( int amount, out string error )
	{
		error = null;
		if ( !Networking.IsHost ) return false;

		if ( amount <= 0 ) { error = "Enter an amount to deposit."; return false; }
		if ( amount > Money ) { error = "You don't have that much cash."; return false; }
		if ( (long)BankBalance + amount > MaxBankBalance ) { error = "The bank can't hold that much."; return false; }

		Money -= amount;
		BankBalance += amount;
		OnBankChanged( amount );
		return true;
	}

	/// <summary>Host: bank into cash.</summary>
	public bool TryWithdraw( int amount, out string error )
	{
		error = null;
		if ( !Networking.IsHost ) return false;

		if ( amount <= 0 ) { error = "Enter an amount to withdraw."; return false; }
		if ( amount > BankBalance ) { error = "You don't have that much in the bank."; return false; }
		if ( (long)Money + amount > int.MaxValue ) { error = "You can't carry that much cash."; return false; }

		BankBalance -= amount;
		Money += amount;
		OnBankChanged( -amount );
		return true;
	}

	/// <summary>Host: one save for both sides of a move (cash and bank are in the same file), then tell the owner.</summary>
	void OnBankChanged( int change )
	{
		SaveRoleplayData();
		SendBankToOwner( change );
	}

	/// <summary>Host: sends the balance to this player's machine only.</summary>
	internal void SendBankToOwner( int change )
	{
		if ( !Networking.IsHost || Network.Owner is null ) return;
		ReceiveBankBalance( BankBalance, change );
	}

	[Rpc.Owner( NetFlags.HostOnly | NetFlags.Reliable )]
	void ReceiveBankBalance( int balance, int change )
	{
		// the first balance after joining is not news; later changes show on the HUD for a few seconds
		var known = LocalBankBalance >= 0;
		LocalBankBalance = balance;

		if ( known && change != 0 )
		{
			LocalBankChange = change;
			SinceLocalBankChange = 0;
		}
	}

	/// <summary>The owner asks for its balance (BankSystem does it once after joining).</summary>
	[Rpc.Host]
	public void RequestBankBalance()
	{
		if ( Rpc.Caller != Network.Owner ) return;
		SendBankToOwner( 0 );
	}

	// RpSaveData.Bank: missing in saves from before banking, which load as 0 (the save version is unchanged).
	void RestoreBankState( RpSaveData data ) => BankBalance = Math.Clamp( data?.Bank ?? 0, 0, MaxBankBalance );
	void WriteBankState( RpSaveData save ) => save.Bank = BankBalance;
}
