using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

/// <summary>
/// bongo.game media: screen sharing onto a TV (docs/media-radios-tvs.md, "Built: screen share (spike-ready)"; the research
/// is docs/research-2026-12-10-screen-share-companion.md). 2026-12-10: "I really want to explore the screen share
/// idea, maybe with like a little helper app that just like does the role of OBS, but just does all the configuration
/// and everything for you".
///
/// The route: the TV's owner presses "Share my screen". The host asks the relay (MediaMTX, ops/screenshare/) through its
/// Control API for a publish login that works on one new path only, and sends the owner a link to our share page
/// (ops/screenshare/share.html) with that login in the link's fragment. The engine asks the owner whether to open it
/// (<c>Game.Overlay.OpenUrl</c>); their browser picks a window and publishes it over WHIP. The host polls the relay; once
/// the path is live it deletes the login (the link works once) and puts the path's RTSP url on the TV, which BIMP reads
/// tunnelled over HTTP (Resolver/Live/RtspTunnel.cs), as any live stream. Players never paste these links:
/// <see cref="MediaPolicy.CheckTvLink"/> still refuses rtsp://, and only this system sets one.
///
/// Off unless <c>bongo.media.share_relay</c> names a relay. Staff only unless <c>bongo.media.share_everyone</c>; at most
/// <c>bongo.media.share_max</c> (2) at once, <c>bongo.media.share_minutes</c> (60) each; staff stop them with /share.
/// </summary>
public static class MediaShare
{
	[Title( "Media: Screen Share Relay" ), Group( "Gameplay" ), ServerSettings.Section( "Media" ), Order( 70 )]
	[ConVar( "bongo.media.share_relay", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.Saved, Help = "Screen share relay host (MediaMTX, ops/screenshare): localhost for the spike, share.example.com later. A host name, not an IP. Empty = screen sharing is off." )]
	public static string Relay { get; set; } = "";

	[ConVar( "bongo.media.share_rtsp", ConVarFlags.Server | ConVarFlags.Saved, Help = "What TVs play: the relay's RTSP url ({relay}, {path}). BIMP tunnels it over HTTP on that port; on localhost only 80, 443, 8080 and 8443 are allowed. End it in {path}-tv when the relay's ffmpeg audio hook is on." )]
	public static string RtspTemplate { get; set; } = "rtsp://{relay}:8080/{path}";

	[ConVar( "bongo.media.share_whip", ConVarFlags.Server | ConVarFlags.Saved, Help = "Where the share page publishes (WHIP, {relay}, {path}). Must be on the share page's own host name." )]
	public static string WhipTemplate { get; set; } = "http://{relay}:8889/{path}/whip";

	[ConVar( "bongo.media.share_page", ConVarFlags.Server | ConVarFlags.Saved, Help = "The share page (ops/screenshare/share.html) the sharer's browser opens ({relay}). http is fine on localhost; anywhere else it must be https." )]
	public static string PageTemplate { get; set; } = "http://{relay}:8899/share.html";

	[ConVar( "bongo.media.share_api", ConVarFlags.Server | ConVarFlags.Saved, Help = "The relay's Control API, as the host reaches it ({relay}). On localhost only ports 80, 443, 8080 and 8443 are allowed." )]
	public static string ApiTemplate { get; set; } = "http://{relay}:8443";

	[ConVar( "bongo.media.share_api_key", ConVarFlags.Server | ConVarFlags.Saved | ConVarFlags.Hidden, Help = "user:pass of the relay's API user (empty when the relay lets this machine in without one, as the spike's does)." )]
	public static string ApiKey { get; set; } = "";

	[ConVar( "bongo.media.share_audio", ConVarFlags.Server | ConVarFlags.Saved, Help = "Audio the share page sends: pcmu (phone quality, plays on TVs as it is) or opus (needs the relay's ffmpeg AAC hook and share_rtsp ending in -tv), or none." )]
	public static string Audio { get; set; } = "pcmu";

	[Title( "Media: Everyone May Screen Share" ), Group( "Gameplay" ), ServerSettings.Section( "Media" ), Order( 71 )]
	[ConVar( "bongo.media.share_everyone", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.Saved, Help = "0 = only staff may share their screen to their TV (the default), 1 = every TV owner." )]
	public static bool Everyone { get; set; } = false;

	[ConVar( "bongo.media.share_max", ConVarFlags.Server | ConVarFlags.Saved, Help = "Screen shares at once on this server (2)." )]
	public static int MaxShares { get; set; } = 2;

	[ConVar( "bongo.media.share_minutes", ConVarFlags.Server | ConVarFlags.Saved, Help = "Minutes one screen share may run (60)." )]
	public static int MaxMinutes { get; set; } = 60;

	/// <summary>How long the sharer has to pick a window before the share is called off.</summary>
	public const float StartWindowSeconds = 180f;

	/// <summary>Seconds between a player's shares (staff skip it).</summary>
	public const float CooldownSeconds = 60f;

	/// <summary>Screen sharing is set up on this server (replicated, so the panel knows whether to offer it).</summary>
	public static bool Enabled => !string.IsNullOrWhiteSpace( Relay );

	/// <summary>Whether this player may share at all (the TV must be theirs too). Host, or a client for its own UI.</summary>
	public static bool MayShare( Connection connection ) => Enabled && connection is not null && (Everyone || Staff.IsStaff( connection ));

	public static bool LocalMayShare => Enabled && (Everyone || Staff.LocalIsStaff);

	/// <summary>A template with the relay and path put in.</summary>
	public static string Fill( string template, string path ) =>
		(template ?? "").Replace( "{relay}", (Relay ?? "").Trim() ).Replace( "{path}", path ?? "" );

	/// <summary>
	/// The http url the engine's <see cref="Http.IsAllowed"/> should judge for a TV link. An rtsp:// link is read by
	/// BIMP as HTTP on the same host and port (RtspTunnel: the link's port, else 554; https on 443 for rtsps), so that's
	/// what is checked; any other link is itself. Used by MediaTvSystem's off-main-thread link check.
	/// </summary>
	public static string CheckableUrl( string url )
	{
		if ( !Uri.TryCreate( url, UriKind.Absolute, out var uri ) || !Bimp.Resolver.Live.LiveStream.IsRtsp( uri ) ) return url;

		var secure = uri.Scheme.Equals( "rtsps", StringComparison.OrdinalIgnoreCase );
		var port = uri.IsDefaultPort || uri.Port <= 0 ? (secure ? 443 : 554) : uri.Port;
		return $"{(secure ? "https" : "http")}://{uri.Host}:{port}{uri.PathAndQuery}";
	}

	/// <summary>Host: why the relay settings can't work, or null.</summary>
	public static string ConfigProblem()
	{
		if ( !Enabled ) return "Screen sharing is off on this server.";

		// the engine refuses IP addresses (loopback aside: Http.IsAllowed checks loopback first)
		if ( !Uri.TryCreate( $"http://{Relay.Trim()}/", UriKind.Absolute, out var relay ) )
			return "bongo.media.share_relay isn't a host name.";
		if ( relay.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6 && !relay.IsLoopback )
			return "The screen share relay is set to an IP address, which the engine refuses: give it a host name.";

		if ( !Uri.TryCreate( Fill( RtspTemplate, "share-test" ), UriKind.Absolute, out var rtsp ) || !Bimp.Resolver.Live.LiveStream.IsRtsp( rtsp ) )
			return "bongo.media.share_rtsp isn't an rtsp:// link.";

		if ( !Uri.TryCreate( Fill( PageTemplate, null ), UriKind.Absolute, out var page ) || (page.Scheme != Uri.UriSchemeHttp && page.Scheme != Uri.UriSchemeHttps) )
			return "bongo.media.share_page isn't an http(s) link.";

		if ( !Uri.TryCreate( Fill( ApiTemplate, null ), UriKind.Absolute, out _ ) )
			return "bongo.media.share_api isn't a link.";

		return null;
	}

	// ---- the relay's Control API (host) ----

	static Dictionary<string, string> ApiHeaders()
	{
		var key = ApiKey?.Trim();
		return string.IsNullOrEmpty( key ) ? null : new() { ["Authorization"] = "Basic " + Convert.ToBase64String( Encoding.UTF8.GetBytes( key ) ) };
	}

	static string Api( string route ) => Fill( ApiTemplate, null ).TrimEnd( '/' ) + route;

	static CancellationTokenSource Timeout() { var cts = new CancellationTokenSource(); cts.CancelAfter( 8000 ); return cts; }

	/// <summary>
	/// Host: a relay login that may publish to <paramref name="path"/> only (MediaMTX's internal users, added at runtime
	/// through <c>POST /v3/config/internal-users/add</c>, v1.22.1). Returns the login's runtime id, for deleting it.
	/// </summary>
	public static async Task<string> AddPublisherAsync( string path, string token )
	{
		var body = new JsonObject
		{
			["user"] = path,
			["pass"] = token,
			["ips"] = new JsonArray(),
			["permissions"] = new JsonArray( new JsonObject { ["action"] = "publish", ["path"] = path } ),
		};

		using var timeout = Timeout();
		var text = await Http.RequestStringAsync( Api( "/v3/config/internal-users/add" ), "POST", Http.CreateJsonContent( body ), ApiHeaders(), timeout.Token );
		using var doc = JsonDocument.Parse( text );
		return doc.RootElement.TryGetProperty( "id", out var id ) ? id.GetString() : null;
	}

	/// <summary>Host: removes a publish login (the share went live, or ended). A login that's already gone is fine.</summary>
	public static async Task DeletePublisherAsync( string id )
	{
		if ( string.IsNullOrEmpty( id ) ) return;

		try
		{
			using var timeout = Timeout();
			await Http.RequestStringAsync( Api( $"/v3/config/internal-users/delete/{Uri.EscapeDataString( id )}" ), "DELETE", null, ApiHeaders(), timeout.Token );
		}
		catch ( System.Net.Http.HttpRequestException e ) when ( e.StatusCode == System.Net.HttpStatusCode.NotFound ) { }
		catch ( Exception e )
		{
			Log.Warning( $"[Media] screen share: couldn't remove relay login {id}: {e.Message}" );
		}
	}

	/// <summary>Host: whether the relay has a live publisher on the path, and how many read it. Null when it couldn't ask.</summary>
	public static async Task<(bool Live, int Readers)?> PathStateAsync( string path )
	{
		try
		{
			using var timeout = Timeout();
			var text = await Http.RequestStringAsync( Api( $"/v3/paths/get/{path}" ), "GET", null, ApiHeaders(), timeout.Token );
			using var doc = JsonDocument.Parse( text );
			var root = doc.RootElement;

			// "ready" is deprecated in v1.22 in favour of "available" / "online"; take any
			var live = Flag( root, "online" ) || Flag( root, "available" ) || Flag( root, "ready" );
			var readers = root.TryGetProperty( "readerCount", out var count ) && count.ValueKind == JsonValueKind.Number ? count.GetInt32()
				: root.TryGetProperty( "readers", out var list ) && list.ValueKind == JsonValueKind.Array ? list.GetArrayLength() : 0;
			return (live, readers);
		}
		catch ( System.Net.Http.HttpRequestException e ) when ( e.StatusCode == System.Net.HttpStatusCode.NotFound )
		{
			// nobody publishes there (yet)
			return (false, 0);
		}
		catch ( Exception e )
		{
			Log.Warning( $"[Media] screen share: couldn't ask the relay about {path}: {e.Message}" );
			return null;
		}
	}

	static bool Flag( JsonElement root, string name ) => root.TryGetProperty( name, out var value ) && value.ValueKind == JsonValueKind.True;

	/// <summary>Host: disconnects whoever publishes to the path over WebRTC (the share page). Viewers drop with it.</summary>
	public static async Task KickPublisherAsync( string path )
	{
		try
		{
			string text;
			using ( var timeout = Timeout() )
				text = await Http.RequestStringAsync( Api( "/v3/webrtc/sessions/list?itemsPerPage=1000" ), "GET", null, ApiHeaders(), timeout.Token );

			var ids = new List<string>();
			using ( var doc = JsonDocument.Parse( text ) )
			{
				if ( doc.RootElement.TryGetProperty( "items", out var items ) && items.ValueKind == JsonValueKind.Array )
				{
					foreach ( var item in items.EnumerateArray() )
					{
						var itemPath = item.TryGetProperty( "path", out var p ) ? p.GetString() : null;
						var state = item.TryGetProperty( "state", out var s ) ? s.GetString() : null;
						if ( itemPath == path && state == "publish" && item.TryGetProperty( "id", out var id ) ) ids.Add( id.GetString() );
					}
				}
			}

			foreach ( var id in ids )
			{
				using var timeout = Timeout();
				await Http.RequestStringAsync( Api( $"/v3/webrtc/sessions/kick/{id}" ), "POST", null, ApiHeaders(), timeout.Token );
			}
		}
		catch ( Exception e )
		{
			Log.Warning( $"[Media] screen share: couldn't disconnect the sender of {path}: {e.Message}" );
		}
	}
}
