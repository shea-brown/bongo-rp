using System.Text.Json;

/// <summary>One station as the radio panel shows it: its index in the host's list, so a pick names the same one.</summary>
public sealed record MediaStationView( int Index, string Title, string Genre );

/// <summary>What the host tells one client's panel when it opens: whether they may change it, and the stations.</summary>
public sealed record MediaPanelInfo( bool CanControl, bool AllowLinks, List<MediaStationView> Stations );

/// <summary>
/// bongo.game media: the radio panel's requests (docs/media-radios-tvs.md, "Radio model and panel"). Each is a host RPC
/// from the panel on the presser's machine; the host checks the caller is near (or in the car), may control it
/// (<see cref="CanControl"/>: as the owner's <see cref="MediaSpeaker.Access"/> allows, and staff; the driver of a car), then answers that client alone,
/// so a refusal shows in the panel rather than as a notice. The same Try* methods as /music do the work.
/// </summary>
public sealed partial class MediaSpeaker
{
	/// <summary>The host accepts panel requests from this close (the panel closes at <see cref="Bongo.Media.UI.MediaPanel"/>'s own distance, less).</summary>
	public const float PanelReach = 320f;

	const string NoStationsPanelText = "No stations are set up yet. Paste a link below.";

	bool PanelCaller( out Connection caller )
	{
		caller = Rpc.Caller;
		if ( !Networking.IsHost || caller is null ) return false;

		var player = Player.FindForConnection( caller );
		// a radio's panel also opens from the hold-C context menu, from afar (MediaContextDock); a car radio's doesn't
		var reach = Kind == MediaSpeakerKind.Car ? PanelReach : MediaContextDock.HostReach;
		return player.IsValid() && player.WorldPosition.Distance( SoundPosition ) <= reach;
	}

	/// <summary>The panel opened: send this client whether it may change the radio, and the station list (the host's).</summary>
	[Rpc.Host]
	public void RequestPanelInfo()
	{
		if ( !PanelCaller( out var caller ) ) return;
		SendPanelInfo( caller );
	}

	void SendPanelInfo( Connection caller )
	{
		var info = new MediaPanelInfo( CanControl( caller ), MediaPolicy.AllowLinks || Staff.IsStaff( caller ), StationViews() );
		using ( Rpc.FilterInclude( caller ) )
		{
			RpcPanelInfo( GameObject, JsonSerializer.Serialize( info ) );
		}
	}

	/// <summary>Host: the stations that can play, as the panel and the car radio picker list them.</summary>
	public static List<MediaStationView> StationViews()
	{
		var stations = new List<MediaStationView>();
		var all = MediaStations.All;
		for ( var i = 0; i < all.Count; i++ )
			if ( all[i].HasUrl ) stations.Add( new MediaStationView( i, all[i].Title, all[i].Genre ) );
		return stations;
	}

	/// <summary>The power button: off, or back on with the last link (or the first station).</summary>
	[Rpc.Host]
	public void RequestPower( bool on )
	{
		if ( !PanelCaller( out var caller ) ) return;

		string reason;
		var ok = on ? TryResume( caller, out reason ) : TryStop( caller, out reason );
		Answer( caller, ok, false, ok ? (IsPlaying ? $"Now playing: {NowPlaying}" : "Off.") : reason );
	}

	/// <summary>A station from the list the host sent (its index in <see cref="MediaStations.All"/>).</summary>
	[Rpc.Host]
	public void RequestStation( int index )
	{
		if ( !PanelCaller( out var caller ) ) return;

		var all = MediaStations.All;
		if ( index < 0 || index >= all.Count || !all[index].HasUrl )
		{
			Answer( caller, false, false, "That station isn't set up any more." );
			SendPanelInfo( caller );
			return;
		}

		var station = all[index];
		var ok = TryPlay( caller, station.Url, station.Title, out var reason );
		Answer( caller, ok, false, ok ? $"Now playing: {NowPlaying}" : reason );
	}

	/// <summary>The owner's "Who can change it" (a <see cref="MediaAccess"/> as an int). Everyone's panel follows the synced value.</summary>
	[Rpc.Host]
	public void RequestAccess( int access )
	{
		if ( !PanelCaller( out var caller ) ) return;

		var ok = TrySetAccess( caller, (MediaAccess)access, out var reason );
		Answer( caller, ok, false, ok ? MediaAccessRules.Describe( Access, OwnerName, (long)caller.SteamId == OwnerSteamId, "radio" ) : reason );
	}

	/// <summary>The volume bar: 0 to 100, for everyone who hears it.</summary>
	[Rpc.Host]
	public void RequestVolume( int percent )
	{
		if ( !PanelCaller( out var caller ) ) return;

		var ok = TrySetVolume( caller, Math.Clamp( percent, 0, 100 ) / 100f, out var reason );
		Answer( caller, ok, false, ok ? $"Volume {Volume * 100:0}%." : reason );
	}

	/// <summary>A pasted link, checked by <see cref="MediaPolicy.CheckLink"/> here as for /music link; a refusal says why.</summary>
	[Rpc.Host]
	public void RequestLink( string raw )
	{
		if ( !PanelCaller( out var caller ) ) return;

		if ( !MediaPolicy.AllowLinks && !Staff.IsStaff( caller ) )
		{
			Answer( caller, false, true, "Links are turned off on this server; pick a station." );
			return;
		}

		if ( !MediaPolicy.CheckLink( raw, out var url, out var reason ) )
		{
			Answer( caller, false, true, reason );
			return;
		}

		var ok = TryPlay( caller, url, null, out reason );
		Answer( caller, ok, true, ok ? $"Now playing: {NowPlaying}. If nothing plays in a few seconds, it isn't a format s&box plays (MP3, FLAC, WAV, Opus)." : reason );
	}

	/// <summary>
	/// A station picked in the panel's browser (<see cref="RadioDirectory"/>, fetched on the client): to the host it's a
	/// link with a title, so the same switch, check (<see cref="MediaPolicy.CheckLink"/>, the blocklist) and log apply.
	/// </summary>
	[Rpc.Host]
	public void RequestDirectoryStation( string url, string title )
	{
		if ( !PanelCaller( out var caller ) ) return;

		if ( !MediaPolicy.AllowLinks && !Staff.IsStaff( caller ) )
		{
			Answer( caller, false, false, "Links are turned off on this server, so the station list is too." );
			return;
		}

		if ( !MediaPolicy.CheckLink( url, out var clean, out var reason ) )
		{
			Answer( caller, false, false, reason );
			return;
		}

		var ok = TryPlay( caller, clean, MediaPolicy.CleanTitle( title ), out reason );
		Answer( caller, ok, false, ok ? $"Now playing: {NowPlaying}" : reason );
	}

	void Answer( Connection to, bool ok, bool aboutLink, string message )
	{
		if ( string.IsNullOrEmpty( message ) ) return;
		if ( message == NoStationsText ) message = NoStationsPanelText;

		using ( Rpc.FilterInclude( to ) )
		{
			RpcPanelReply( GameObject, ok, aboutLink, message );
		}
	}

	/// <summary>Host: opens the panel on one client's screen (bare /music).</summary>
	public static void OpenPanelFor( Connection to, MediaSpeaker speaker )
	{
		if ( !Networking.IsHost || to is null || !speaker.IsValid() ) return;

		using ( Rpc.FilterInclude( to ) )
		{
			RpcOpenPanel( speaker.GameObject );
		}
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void RpcOpenPanel( GameObject speakerObject )
	{
		if ( !speakerObject.IsValid() ) return;
		if ( speakerObject.GetComponent<MediaSpeaker>() is { } speaker && speaker.IsValid() )
			Bongo.Media.UI.MediaPanel.Open( speaker );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void RpcPanelInfo( GameObject speakerObject, string json )
	{
		MediaPanelInfo info;
		try
		{
			info = JsonSerializer.Deserialize<MediaPanelInfo>( json );
		}
		catch ( Exception ex )
		{
			Log.Warning( ex, "[Media] Bad panel info from the host." );
			return;
		}

		Bongo.Media.UI.MediaPanel.Current?.OnInfo( speakerObject, info );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void RpcPanelReply( GameObject speakerObject, bool ok, bool aboutLink, string message )
	{
		Bongo.Media.UI.MediaPanel.Current?.OnReply( speakerObject, ok, aboutLink, message );
	}
}
