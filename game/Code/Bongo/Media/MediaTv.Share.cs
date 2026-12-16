/// <summary>Where a TV's screen share is (docs/media-radios-tvs.md, "Built: screen share (spike-ready)").</summary>
public enum TvShareState
{
	None,

	/// <summary>The relay login exists and the sharer's browser has the link; nothing has arrived yet.</summary>
	Waiting,

	/// <summary>The sharer's screen is on the relay and the TV plays it.</summary>
	Live,
}

/// <summary>
/// bongo.game media: a TV's screen share, the synced half and the panel's requests (<see cref="MediaShareSystem"/> runs
/// the shares on the host; <see cref="MediaShare"/> has the settings and the relay's API).
/// </summary>
public sealed partial class MediaTv
{
	[Sync( SyncFlags.FromHost )] public TvShareState ShareState { get; set; }
	[Sync( SyncFlags.FromHost )] public string SharerName { get; set; }
	[Sync( SyncFlags.FromHost )] public long SharerSteamId { get; set; }

	public bool IsSharing => ShareState != TvShareState.None;

	/// <summary>This machine's player is the one sharing to it.</summary>
	public bool IsMyShare => IsSharing && SharerSteamId != 0 && SharerSteamId == (long)(Connection.Local?.SteamId ?? default);

	/// <summary>The panel's "Share my screen": the host checks, makes the share and sends this client the share page link.</summary>
	[Rpc.Host]
	public void RequestShareStart()
	{
		if ( !PanelCaller( out var caller ) ) return;

		var system = MediaShareSystem.Current;
		if ( system is null ) { Answer( caller, false, false, "Screen sharing isn't running on this server." ); return; }

		_ = system.StartAsync( this, caller );
	}

	/// <summary>The panel's "Stop sharing" (the sharer, or staff).</summary>
	[Rpc.Host]
	public void RequestShareStop()
	{
		if ( !PanelCaller( out var caller ) ) return;

		string reason = null;
		var ok = MediaShareSystem.Current is { } system && system.TryStop( this, caller, out reason );
		Answer( caller, ok, false, ok ? "Screen share stopped." : reason ?? "Nothing is being shared." );
	}

	/// <summary>Host: a line under the panel's controls for this client (the share's answers).</summary>
	internal void ShareAnswer( Connection to, bool ok, string message ) => Answer( to, ok, false, message );

	/// <summary>Host: the share page link, to the sharer alone (it carries their one-time login).</summary>
	internal void SendShareLink( Connection to, string url )
	{
		using ( Rpc.FilterInclude( to ) )
		{
			RpcShareLink( GameObject, url );
		}
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void RpcShareLink( GameObject tvObject, string url )
	{
		MediaShareSystem.OnShareLink( tvObject, url );
	}

	/// <summary>
	/// Host: the share is live on the relay; play it (a live item, as a pasted live link would be, but set here and
	/// nowhere else: players can't paste rtsp:// links).
	/// </summary>
	internal void StartShareItem( Uri viewUrl, Connection sharer, string sharerName )
	{
		var item = Bimp.MediaSource.LiveItem( viewUrl, false );
		StartItem( item, sharer );
		Title = $"{sharerName}'s screen";
		ChangedBy = sharerName;
	}
}
