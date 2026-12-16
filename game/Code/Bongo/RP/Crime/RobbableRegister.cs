/// <summary>
/// bongo.game: a map cash register a criminal can rob by holding use (Crime/CrimeSystem.cs). Added by
/// <see cref="CrimeSystem"/> to each plain register on every peer, never networked (the <see cref="BankTerminal"/>
/// pattern): the hold runs on the presser's machine (<see cref="RobberyHold"/>) and the host times and pays the
/// robbery. Only criminal jobs get a prompt; for everyone else it's just a prop (the shopkeeper beside it sells).
/// The taco place's registers rob through their <see cref="FoodFixture"/> instead.
/// </summary>
public sealed class RobbableRegister : Component, Component.IPressable
{
	public string Key { get; set; }

	RobberyHold _hold;

	RobberyHold Hold => _hold is not null && _hold.Key == Key ? _hold : _hold = new RobberyHold( Key, hasTapAction: false );

	static Player GetPlayer( IPressable.Event e ) => e.Source.IsValid() ? e.Source.GameObject.Root.GetComponent<Player>() : null;

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e ) => Hold.GetTooltip( GetPlayer( e ), "Rob the register", null );

	bool IPressable.CanPress( IPressable.Event e ) => RobberyHold.CanTryRob( GetPlayer( e ) );

	bool IPressable.Press( IPressable.Event e )
	{
		var player = GetPlayer( e );
		if ( !player.IsValid() || player.IsProxy ) return false;
		return Hold.Press( player );
	}

	bool IPressable.Pressing( IPressable.Event e ) => Hold.Pressing( GetPlayer( e ) );

	void IPressable.Release( IPressable.Event e ) => Hold.Release( GetPlayer( e ) );
}
