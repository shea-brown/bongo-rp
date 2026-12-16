using Bongo.RP.UI;

/// <summary>
/// bongo.game: one of the map's payphones (docs/inventory-and-phone.md, "Payphones"). <see cref="PhoneSystem"/> adds
/// one to each booth on every peer, never networked, and numbers them the same everywhere. E opens the payphone on
/// the presser's own machine (<see cref="RpPhone.OpenPayphone"/>); calls go through host RPCs on
/// <see cref="PlayerData"/> that check the player stands at the booth. E on a ringing booth answers it.
/// </summary>
public sealed class Payphone : Component, Component.IPressable
{
	/// <summary>Its place in <see cref="PhoneSystem.Payphones"/>, the same on every peer.</summary>
	public int Index { get; set; }

	/// <summary>"555-0107".</summary>
	public string Number { get; set; }

	public bool IsRinging => PhoneSystem.Current?.IsRinging( this ) == true;

	static Player GetPlayer( IPressable.Event e ) => e.Source.IsValid() ? e.Source.GameObject.Root.GetComponent<Player>() : null;

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e ) => IsRinging
		? new IPressable.Tooltip( "Answer payphone", "ring_volume", $"{Number} is ringing" )
		: new IPressable.Tooltip( "Use payphone", "phone", $"{Number}: {MoneyFormatter.Format( PhoneSystem.PayphoneCost )} a call, 911 free" );

	bool IPressable.CanPress( IPressable.Event e ) => GetPlayer( e ) is { } player && !player.IsDowned && player.Health > 0;

	bool IPressable.Press( IPressable.Event e )
	{
		var player = GetPlayer( e );
		if ( !player.IsValid() || player.IsProxy ) return true;

		var data = player.PlayerData;
		if ( !data.IsValid() ) return true;

		if ( IsRinging )
			data.RequestPayphoneAnswer( Index );

		RpPhone.Current?.OpenPayphone( this );
		return true;
	}
}
