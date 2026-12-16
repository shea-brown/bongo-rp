/// <summary>
/// bongo.game media: the host's rules for TV links (docs/media-radios-tvs.md, "Built: TVs"). Radios take any audio link
/// (2026-12-09); TVs take YouTube links and direct video files from any host, and other sites only when the server
/// lists them (the design's "site allowlist for video ... Twitch and others only if added"). Twitch and Kick are listed
/// by default: their live channels are how a player "screen shares" onto a TV (2026-12-10: "what if it's like a
/// screen share from your machine?"; game code can't capture a desktop, so the sharer goes live and pastes the channel
/// link). Staff skip the site list, not the blocklist. The same cooldown (<see cref="TryTakeTurn"/>) and log (<see cref="LogChange"/>) as radios.
/// </summary>
public static partial class MediaPolicy
{
	[Title( "Media: Max TVs" ), Group( "Gameplay" ), ServerSettings.Section( "Media" ), Order( 63 ), Range( 0, 10 ), Step( 1 )]
	[ConVar( "bongo.media.max_tvs", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "TVs each player may own." )]
	public static int MaxTvs { get; set; } = 1;

	[Title( "Media: Extra TV Sites" ), Group( "Gameplay" ), ServerSettings.Section( "Media" ), Order( 64 )]
	[ConVar( "bongo.media.tv_sites", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.Saved, Help = "Comma-separated sites TVs may play besides YouTube and direct video files (twitch.tv and kick.com for live channels; also e.g. archive.org, vimeo.com). Empty = none." )]
	public static string TvSites { get; set; } = "twitch.tv,kick.com";

	/// <summary>Video files the engine plays itself (VP9/AV1 WebM, MP4). Audio files belong on a radio.</summary>
	static readonly string[] VideoExtensions = [".webm", ".mp4", ".m4v", ".mkv", ".mov"];

	static readonly string[] AudioExtensions = [".mp3", ".ogg", ".oga", ".opus", ".flac", ".wav", ".m4a", ".aac"];

	/// <summary>YouTube's own hosts (watch pages, shorts, live, music, the short links).</summary>
	public static bool IsYouTubeHost( string host )
	{
		host = host?.ToLowerInvariant() ?? "";
		return host == "youtu.be" || host.EndsWith( ".youtu.be" )
			|| host == "youtube.com" || host.EndsWith( ".youtube.com" )
			|| host == "youtube-nocookie.com" || host.EndsWith( ".youtube-nocookie.com" );
	}

	/// <summary>
	/// Whether a pasted link may go on a TV. Cleans it up (adds https:// when there's no scheme) and says why not when it
	/// can't. <paramref name="staff"/> skips the site list. The blocklist is only known on the host (it isn't replicated),
	/// so a client's own check can pass a link the host then refuses.
	/// </summary>
	public static bool CheckTvLink( string raw, bool staff, out string url, out string reason )
	{
		url = null;
		reason = null;

		var text = raw?.Trim().Trim( '<', '>', '"', '\'' );
		if ( string.IsNullOrWhiteSpace( text ) ) { reason = "Paste a YouTube link or a link to a video file."; return false; }
		if ( text.Length > MaxUrlLength ) { reason = "That link is too long."; return false; }

		if ( !text.Contains( "://" ) ) text = "https://" + text;

		if ( !Uri.TryCreate( text, UriKind.Absolute, out var uri ) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) )
		{
			reason = "Only http and https links play.";
			return false;
		}

		if ( uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6 )
		{
			reason = "Links to IP addresses don't play (the engine refuses them).";
			return false;
		}

		var host = uri.Host.ToLowerInvariant();
		if ( IsBlocked( host ) )
		{
			reason = "That site is blocked on this server.";
			return false;
		}

		url = uri.ToString();
		if ( IsYouTubeHost( host ) ) return true;

		var extension = System.IO.Path.GetExtension( uri.AbsolutePath ).ToLowerInvariant();
		if ( VideoExtensions.Contains( extension ) ) return true;

		if ( AudioExtensions.Contains( extension ) )
		{
			url = null;
			reason = "That's an audio file. Play it on a radio; TVs play YouTube and video files.";
			return false;
		}

		if ( staff || IsListedTvSite( host ) ) return true;

		url = null;
		reason = extension == ".m3u8"
			? "Live stream playlists (.m3u8) only play from sites this server allows."
			: $"TVs play {AllowedTvSitesText}. That site isn't allowed on this server.";
		return false;
	}

	/// <summary>What TVs take, for the panel's hint and refusals: "YouTube, twitch.tv, kick.com links, and WebM or MP4 video files".</summary>
	public static string AllowedTvSitesText
	{
		get
		{
			var sites = (TvSites ?? "").Split( ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries );
			return sites.Length == 0
				? "YouTube and WebM or MP4 video files"
				: $"YouTube, {string.Join( ", ", sites )} links, and WebM or MP4 video files";
		}
	}

	static bool IsListedTvSite( string host )
	{
		if ( string.IsNullOrWhiteSpace( TvSites ) ) return false;

		foreach ( var entry in TvSites.Split( ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries ) )
		{
			var site = entry.ToLowerInvariant();
			if ( host == site || host.EndsWith( "." + site ) )
				return true;
		}

		return false;
	}
}
