using Bongo.RP.UI;

/// <summary>
/// bongo.game: an ATM or a teller register that opens the ATM panel when pressed (docs/banking.md).
/// <see cref="BankSystem"/> adds one to each matching map prop on every peer, so it is never networked:
/// pressing it opens the panel on the presser's own machine, and the money moves through a host RPC
/// (<see cref="Player.RequestBankTransaction"/>) that checks the player is standing at one.
/// </summary>
public sealed class BankTerminal : Component, Component.IPressable
{
	public enum Kinds { Atm, Teller }

	public Kinds Kind { get; set; }

	public bool IsTeller => Kind == Kinds.Teller;

	static Player GetPlayer( IPressable.Event e ) => e.Source.IsValid() ? e.Source.GameObject.Root.GetComponent<Player>() : null;

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e ) => IsTeller
		? new IPressable.Tooltip( "Bank teller", "account_balance", "Deposit or withdraw cash" )
		: new IPressable.Tooltip( "Use ATM", "local_atm", "Deposit or withdraw cash" );

	bool IPressable.CanPress( IPressable.Event e ) => GetPlayer( e ) is { } player && !player.IsDowned;

	bool IPressable.Press( IPressable.Event e )
	{
		var player = GetPlayer( e );
		if ( player.IsValid() && !player.IsProxy )
			AtmPanel.Current?.Open( this );

		return true;
	}
}
