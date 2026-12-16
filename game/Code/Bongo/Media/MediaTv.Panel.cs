/// <summary>
/// bongo.game media: the TV panel's requests (docs/media-radios-tvs.md, "Built: TVs"), as the radio's
/// (MediaSpeaker.Panel.cs): each is a host RPC from the panel on the presser's machine; the host checks the caller is
/// near and may control it, does the work through the Try* methods (cooldown, log), then answers that client alone.
/// Watching is not a request: it's this machine's own choice (<see cref="MediaTvSystem"/>).
/// </summary>
public sealed partial class MediaTv
{
	/// <summary>The host accepts panel requests from this close (the panel closes a little nearer).</summary>
	public const float PanelReach = 320f;

	bool PanelCaller( out Connection caller )
	{
		caller = Rpc.Caller;
		if ( !Networking.IsHost || caller is null ) return false;

		var player = Player.FindForConnection( caller );
		// the panel also opens from the hold-C context menu, from afar (MediaContextDock); a projector's picture can be a
		// beam's length from the box
		var reach = MediaContextDock.HostReach + (Display == TvDisplay.Projector ? ProjectorThrow : 0f);
		return player.IsValid() && player.WorldPosition.Distance( WorldPosition ) <= reach;
	}

	/// <summary>The panel opened: tell this client whether it may change the TV.</summary>
	[Rpc.Host]
	public void RequestPanelInfo()
	{
		if ( !PanelCaller( out var caller ) ) return;
		SendPanelInfo( caller );
	}

	void SendPanelInfo( Connection caller )
	{
		using ( Rpc.FilterInclude( caller ) )
		{
			RpcPanelInfo( GameObject, CanControl( caller ), MediaPolicy.AllowLinks || Staff.IsStaff( caller ) );
		}
	}

	/// <summary>A pasted link: checked by <see cref="MediaPolicy.CheckTvLink"/> (with the blocklist), resolved, shown.</summary>
	[Rpc.Host]
	public void RequestLink( string raw )
	{
		if ( !PanelCaller( out var caller ) ) return;
		_ = PlayLinkAsync( caller, raw );
	}

	async Task PlayLinkAsync( Connection caller, string raw )
	{
		if ( !MediaPolicy.AllowLinks && !Staff.IsStaff( caller ) )
		{
			Answer( caller, false, true, "Links are turned off on this server." );
			return;
		}

		if ( !MediaPolicy.CheckTvLink( raw, Staff.IsStaff( caller ), out var url, out var reason ) )
		{
			Answer( caller, false, true, reason );
			return;
		}

		Answer( caller, true, false, "Loading the link..." );
		var (ok, message) = await TryPlayAsync( caller, url );
		if ( message is null || !this.IsValid() ) return;
		Answer( caller, ok, true, message );
	}

	[Rpc.Host]
	public void RequestStop()
	{
		if ( !PanelCaller( out var caller ) ) return;

		var ok = TryStop( caller, out var reason );
		Answer( caller, ok, false, ok ? "Off." : reason );
	}

	[Rpc.Host]
	public void RequestPause( bool paused )
	{
		if ( !PanelCaller( out var caller ) ) return;

		var ok = TrySetPaused( caller, paused, out var reason );
		Answer( caller, ok, false, ok ? (paused ? "Paused." : "Playing.") : reason );
	}

	/// <summary>Skip by a number of seconds (negative goes back); 0 with <paramref name="restart"/> goes to the start.</summary>
	[Rpc.Host]
	public void RequestSeek( int seconds, bool restart )
	{
		if ( !PanelCaller( out var caller ) ) return;

		var target = restart ? 0f : CurrentTime + Math.Clamp( seconds, -600, 600 );
		var ok = TrySeek( caller, target, out var reason );
		if ( !ok ) Answer( caller, false, false, reason );
	}

	/// <summary>The owner's "Who can change it" (a <see cref="MediaAccess"/> as an int). Everyone's panel follows the synced value.</summary>
	[Rpc.Host]
	public void RequestAccess( int access )
	{
		if ( !PanelCaller( out var caller ) ) return;

		var ok = TrySetAccess( caller, (MediaAccess)access, out var reason );
		Answer( caller, ok, false, ok ? MediaAccessRules.Describe( Access, OwnerName, (long)caller.SteamId == OwnerSteamId, KindName ) : reason );
	}

	/// <summary>The volume bar: 0 to 100, for everyone watching.</summary>
	[Rpc.Host]
	public void RequestVolume( int percent )
	{
		if ( !PanelCaller( out var caller ) ) return;

		var ok = TrySetVolume( caller, Math.Clamp( percent, 0, 100 ) / 100f, out var reason );
		Answer( caller, ok, false, ok ? $"Volume {Volume * 100:0}%." : reason );
	}

	/// <summary>
	/// A projector's largest picture (units wide), from the panel's Smaller / Bigger. Who may change it as for the rest,
	/// but not on the change cooldown: it's the set's own setting, not what plays.
	/// </summary>
	[Rpc.Host]
	public void RequestProjectionWidth( int width )
	{
		if ( !PanelCaller( out var caller ) || Display != TvDisplay.Projector ) return;

		if ( !CanControl( caller ) )
		{
			Answer( caller, false, false, MediaAccessRules.Refusal( Access, OwnerName, KindName ) );
			return;
		}

		ProjectionWidth = Math.Clamp( width, MinProjectionWidth, MaxProjectionWidth );
		MediaPolicy.LogChange( caller, Where(), $"picture up to {ProjectionWidth:0} wide" );
		Answer( caller, true, false, $"Picture up to {ProjectionWidth / 39.37f:0.0} m wide." );
	}

	void Answer( Connection to, bool ok, bool aboutLink, string message )
	{
		if ( string.IsNullOrEmpty( message ) ) return;

		using ( Rpc.FilterInclude( to ) )
		{
			RpcPanelReply( GameObject, ok, aboutLink, message );
		}
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void RpcPanelInfo( GameObject tvObject, bool canControl, bool allowLinks )
	{
		Bongo.Media.UI.TvPanel.Current?.OnInfo( tvObject, canControl, allowLinks );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void RpcPanelReply( GameObject tvObject, bool ok, bool aboutLink, string message )
	{
		Bongo.Media.UI.TvPanel.Current?.OnReply( tvObject, ok, aboutLink, message );
	}
}
