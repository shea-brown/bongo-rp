using System.Text.Json;

/// <summary>
/// bongo.game media: the car radio picker's requests (<see cref="Bongo.Vehicles.CarRadioPicker"/>, middle mouse while
/// driving). They go through the driver's own player rather than the radio, because a car gets its radio only on
/// the first pick (<see cref="CarRadio.For"/>); <see cref="CarRadio"/> does the checks. Answers go back to the
/// owner alone.
/// </summary>
public sealed partial class Player
{
	/// <summary>The picker opened: send whether this player may change their car's radio, and the server's stations.</summary>
	[Rpc.Host]
	public void RequestCarRadioInfo()
	{
		if ( Rpc.Caller != Network.Owner ) return;
		CarRadio.SendPickerInfo( this, Rpc.Caller );
	}

	/// <summary>An entry picked in the picker: <paramref name="pick"/> is a <see cref="CarRadioPick"/>.</summary>
	[Rpc.Host]
	public void RequestCarRadioPick( int pick, int index, string url, string title )
	{
		if ( Rpc.Caller != Network.Owner ) return;
		if ( pick < (int)CarRadioPick.Off || pick > (int)CarRadioPick.Link ) return;

		CarRadio.HandlePick( this, Rpc.Caller, (CarRadioPick)pick, index, url, title );
	}

	/// <summary>The picker's volume knob let go: 0 to 100, for everyone who hears the car.</summary>
	[Rpc.Host]
	public void RequestCarRadioVolume( int percent )
	{
		if ( Rpc.Caller != Network.Owner ) return;
		CarRadio.HandleVolume( this, Rpc.Caller, Math.Clamp( percent, 0, 100 ) );
	}

	/// <summary>Owner: the host's answer to <see cref="RequestCarRadioInfo"/>.</summary>
	[Rpc.Owner( NetFlags.HostOnly | NetFlags.Reliable )]
	public void CarRadioPickerInfo( string json )
	{
		MediaPanelInfo info;
		try
		{
			info = JsonSerializer.Deserialize<MediaPanelInfo>( json );
		}
		catch ( Exception ex )
		{
			Log.Warning( ex, "[Media] Bad car radio info from the host." );
			return;
		}

		if ( info is not null ) Bongo.Vehicles.CarRadioPicker.Current?.OnInfo( info );
	}

	/// <summary>Owner: the host's answer to a pick (the station's name, or why not).</summary>
	[Rpc.Owner( NetFlags.HostOnly | NetFlags.Reliable )]
	public void CarRadioPickerReply( bool ok, string message )
	{
		Bongo.Vehicles.CarRadioPicker.Current?.OnReply( ok, message );
	}
}
