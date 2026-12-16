/// <summary>What the in-game browser was opened for: a TV (videos) or a radio (audio streams).</summary>
public enum MediaBrowserKind
{
	Tv,
	Radio,
}

/// <summary>
/// Whether the browser's current page can go on the TV or radio: the link to send (cleaned up), the title for a radio,
/// and a line for the panel (what will happen, or why it can't).
/// </summary>
public readonly record struct MediaBrowserPlayCheck( bool CanPlay, string Url, string Title, string Note )
{
	public static MediaBrowserPlayCheck No( string why ) => new( false, null, null, why );
}

/// <summary>
/// bongo.game media: the in-game browser's rules (docs/media-radios-tvs.md, "Built: in-game browser"). Client side only:
/// what the address bar opens (an address, or a search), and whether the page the player is on is something a TV or a
/// radio plays. The host checks the link again through the panels' usual requests (<see cref="MediaPolicy.CheckTvLink"/>,
/// <see cref="MediaPolicy.CheckLink"/>, the blocklist, cooldown and log), so nothing here is trusted.
/// </summary>
public static class MediaBrowserLinks
{
	public const string TvStartPage = "https://www.youtube.com/";

	/// <summary>The radio panel has its own station browser; the web one starts on the same directory's site.</summary>
	public const string RadioStartPage = "https://www.radio-browser.info/";

	const int MaxAddressLength = 512;

	public static string StartPage( MediaBrowserKind kind ) => kind == MediaBrowserKind.Tv ? TvStartPage : RadioStartPage;

	/// <summary>The quick links over the page. Twitch and Kick only while the server lets TVs play them.</summary>
	public static List<(string Label, string Url)> QuickLinks( MediaBrowserKind kind )
	{
		if ( kind == MediaBrowserKind.Radio )
		{
			return
			[
				("Radio Browser", RadioStartPage),
				("Internet Archive audio", "https://archive.org/details/audio"),
			];
		}

		var links = new List<(string Label, string Url)> { ("YouTube", TvStartPage) };
		if ( MediaPolicy.CheckTvLink( "https://www.twitch.tv/directory", false, out _, out _ ) ) links.Add( ("Twitch", "https://www.twitch.tv/directory") );
		if ( MediaPolicy.CheckTvLink( "https://kick.com/browse", false, out _, out _ ) ) links.Add( ("Kick", "https://kick.com/browse") );
		return links;
	}

	/// <summary>Search terms typed into the address bar: YouTube's search for a TV, Radio Browser's for a radio.</summary>
	public static string SearchUrl( MediaBrowserKind kind, string terms )
	{
		var q = Uri.EscapeDataString( terms.Trim() );
		return kind == MediaBrowserKind.Tv
			? $"https://www.youtube.com/results?search_query={q}"
			: $"https://www.radio-browser.info/search?name={q}"; // checked 2026-12-10: the site adds its own order and filters
	}

	/// <summary>
	/// The address bar: an address opens as it is (https:// added when there's no scheme), anything else is searched for.
	/// Refuses what the engine's limited web surface would refuse anyway, so the player gets a reason instead of nothing.
	/// </summary>
	public static bool TryAddress( string text, MediaBrowserKind kind, out string url, out string reason )
	{
		url = null;
		reason = null;

		text = text?.Trim() ?? "";
		if ( text.Length == 0 ) { reason = "Type an address, or what to search for."; return false; }
		if ( text.Length > MaxAddressLength ) { reason = "That's too long."; return false; }

		if ( !LooksLikeAddress( text ) )
		{
			url = SearchUrl( kind, text );
			return true;
		}

		if ( !text.Contains( "://" ) ) text = "https://" + text;

		if ( !Uri.TryCreate( text, UriKind.Absolute, out var uri ) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) )
		{
			reason = "Only http and https pages open here.";
			return false;
		}

		if ( uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6 || uri.IsLoopback || uri.Host.EndsWith( ".local", StringComparison.OrdinalIgnoreCase ) )
		{
			reason = "Addresses by number and local addresses don't open in game browsers.";
			return false;
		}

		if ( IsEngineRefusedHost( uri.Host ) )
		{
			reason = "Steam's and sbox.game's own sites don't open in game browsers.";
			return false;
		}

		url = uri.ToString();
		return true;
	}

	/// <summary>An address rather than search terms: has a scheme, or is one word with a dot and a name after it.</summary>
	static bool LooksLikeAddress( string text )
	{
		if ( text.Contains( "://" ) ) return true;
		if ( text.Any( char.IsWhiteSpace ) ) return false;

		var host = text.Split( '/', '?', '#' )[0];
		if ( host.Equals( "localhost", StringComparison.OrdinalIgnoreCase ) || host.StartsWith( "localhost:", StringComparison.OrdinalIgnoreCase ) ) return true;

		var colon = host.IndexOf( ':' );
		if ( colon >= 0 ) host = host[..colon];

		var dot = host.LastIndexOf( '.' );
		if ( dot <= 0 || dot >= host.Length - 2 ) return false;

		var tld = host[(dot + 1)..];
		return tld.All( char.IsLetterOrDigit );
	}

	/// <summary>The engine's own list (WebSurface.cs, sbox-public): Steam's sites and sbox.game never load in a game's surface.</summary>
	static readonly string[] EngineRefusedHosts =
	[
		"steampowered.com", "steamchina.com", "steamcommunity.com", "steamgames.com", "steamusercontent.com",
		"steamcontent.com", "steamstatic.com", "sbox.game",
	];

	static bool IsEngineRefusedHost( string host )
	{
		host = host.ToLowerInvariant();
		if ( host == "sbox.game" || host.EndsWith( ".sbox.game" ) ) return true;
		return EngineRefusedHosts.Any( x => x != "sbox.game" && host.EndsWith( x ) );
	}

	// ---- what the current page is ----

	/// <summary>Twitch paths that aren't channels.</summary>
	static readonly HashSet<string> TwitchNotChannels = new( StringComparer.OrdinalIgnoreCase )
	{
		"directory", "search", "settings", "subscriptions", "inventory", "wallet", "drops", "friends", "messages",
		"downloads", "jobs", "p", "turbo", "prime", "store", "login", "signup", "videos", "products", "bits",
		"broadcast", "creatorcamp", "following", "moderator", "popout", "u", "user", "team", "teams", "event",
	};

	/// <summary>Kick paths that aren't channels.</summary>
	static readonly HashSet<string> KickNotChannels = new( StringComparer.OrdinalIgnoreCase )
	{
		"browse", "categories", "category", "search", "following", "dashboard", "settings", "login", "signup",
		"terms-of-service", "privacy-policy", "community-guidelines", "dmca-policy", "about", "faq", "video", "clips",
	};

	static readonly string[] VideoExtensions = [".webm", ".mp4", ".m4v", ".mkv", ".mov"];

	static readonly string[] AudioExtensions = [".mp3", ".ogg", ".oga", ".opus", ".flac", ".wav"];

	/// <summary>
	/// Whether this page plays on a TV: a YouTube video (watch, youtu.be, shorts, live, embed), a Twitch channel, video
	/// or clip, a Kick channel or video, or a video file; then the same check the TV's link box runs.
	/// </summary>
	public static MediaBrowserPlayCheck ForTv( string pageUrl, bool staff )
	{
		if ( string.IsNullOrWhiteSpace( pageUrl ) || !Uri.TryCreate( pageUrl, UriKind.Absolute, out var uri ) )
			return MediaBrowserPlayCheck.No( "Open a video, then play it on the TV." );

		var host = uri.Host.ToLowerInvariant();
		var parts = uri.AbsolutePath.Split( '/', StringSplitOptions.RemoveEmptyEntries );
		var first = parts.Length > 0 ? parts[0] : "";
		string link = null;
		var live = false;

		if ( host == "youtu.be" || host.EndsWith( ".youtu.be" ) )
		{
			if ( parts.Length == 0 ) return MediaBrowserPlayCheck.No( "Open a video, then play it on the TV." );
			link = $"https://youtu.be/{parts[0]}";
		}
		else if ( MediaPolicy.IsYouTubeHost( host ) )
		{
			var v = QueryValue( uri, "v" );
			if ( first == "watch" && !string.IsNullOrWhiteSpace( v ) )
				link = $"https://www.youtube.com/watch?v={Uri.EscapeDataString( v )}";
			else if ( first is "shorts" or "live" or "embed" && parts.Length >= 2 )
				link = $"https://www.youtube.com/{first}/{parts[1]}";
			else if ( first.StartsWith( '@' ) && parts.Length == 2 && parts[1] == "live" )
				link = $"https://www.youtube.com/{first}/live";
			else if ( first == "playlist" )
				return MediaBrowserPlayCheck.No( "That's a playlist. Open one of its videos, then play it." );
			else if ( first == "results" )
				return MediaBrowserPlayCheck.No( "Pick a video from the results." );
			else if ( first.StartsWith( '@' ) || first is "channel" or "c" or "user" )
				return MediaBrowserPlayCheck.No( "That's a channel. Open one of its videos." );
			else
				return MediaBrowserPlayCheck.No( "Open a video, then play it on the TV." );
		}
		else if ( host == "clips.twitch.tv" )
		{
			if ( parts.Length == 0 ) return MediaBrowserPlayCheck.No( "Open a clip, then play it on the TV." );
			link = $"https://clips.twitch.tv/{parts[0]}";
		}
		else if ( host is "twitch.tv" or "www.twitch.tv" or "m.twitch.tv" )
		{
			if ( first == "videos" && parts.Length >= 2 )
				link = $"https://www.twitch.tv/videos/{parts[1]}";
			else if ( parts.Length >= 3 && parts[1] == "clip" )
				link = $"https://www.twitch.tv/{first}/clip/{parts[2]}";
			else if ( parts.Length == 1 && !TwitchNotChannels.Contains( first ) )
			{
				link = $"https://www.twitch.tv/{first}";
				live = true;
			}
			else
				return MediaBrowserPlayCheck.No( "Open a channel, a past broadcast or a clip, then play it on the TV." );
		}
		else if ( host is "kick.com" or "www.kick.com" )
		{
			if ( first == "video" && parts.Length >= 2 )
				link = $"https://kick.com/video/{parts[1]}";
			else if ( parts.Length >= 3 && parts[1] is "videos" or "clips" )
				link = $"https://kick.com/{first}/{parts[1]}/{parts[2]}";
			else if ( parts.Length == 1 && !KickNotChannels.Contains( first ) )
			{
				link = $"https://kick.com/{first}";
				live = true;
			}
			else
				return MediaBrowserPlayCheck.No( "Open a channel or a video, then play it on the TV." );
		}
		else
		{
			var extension = System.IO.Path.GetExtension( uri.AbsolutePath ).ToLowerInvariant();
			if ( VideoExtensions.Contains( extension ) ) link = uri.ToString();
			else if ( AudioExtensions.Contains( extension ) ) return MediaBrowserPlayCheck.No( "That's an audio file. Play it on a radio." );
			else return MediaBrowserPlayCheck.No( "This page isn't a video. TVs play YouTube videos, live channels and video files." );
		}

		if ( !MediaPolicy.CheckTvLink( link, staff, out var clean, out var reason ) )
			return MediaBrowserPlayCheck.No( reason );

		return new MediaBrowserPlayCheck( true, clean, null, live
			? "Plays the channel live for everyone watching. If they aren't live, the TV says so."
			: "Plays for everyone watching this TV. The browser closes so it doesn't play twice." );
	}

	/// <summary>
	/// Whether this page plays on a radio: an audio file, or something that looks like a stream (Chromium's own player
	/// for it has the file name as its title); then the same check the radio's link box runs.
	/// </summary>
	public static MediaBrowserPlayCheck ForRadio( string pageUrl, string pageTitle )
	{
		if ( string.IsNullOrWhiteSpace( pageUrl ) || !Uri.TryCreate( pageUrl, UriKind.Absolute, out var uri ) )
			return MediaBrowserPlayCheck.No( "Open a station's stream, then play it on the radio." );

		if ( !MediaPolicy.CheckLink( pageUrl, out var clean, out var reason ) )
			return MediaBrowserPlayCheck.No( reason );

		var lastPart = uri.AbsolutePath.Split( '/', StringSplitOptions.RemoveEmptyEntries ).LastOrDefault() ?? "";
		// Chromium titles a bare media file or stream with its file name ("song.mp3", "groovesalad-128-mp3"), or the url
		var mediaDocument = !string.IsNullOrWhiteSpace( pageTitle )
			&& (lastPart.Length > 0 && string.Equals( pageTitle.Trim(), Uri.UnescapeDataString( lastPart ), StringComparison.OrdinalIgnoreCase )
				|| string.Equals( pageTitle.Trim(), pageUrl.Trim(), StringComparison.OrdinalIgnoreCase ));

		var title = mediaDocument ? null : MediaPolicy.CleanTitle( pageTitle );
		var extension = System.IO.Path.GetExtension( uri.AbsolutePath ).ToLowerInvariant();
		if ( AudioExtensions.Contains( extension ) )
			return new MediaBrowserPlayCheck( true, clean, title, "Plays for everyone near the radio. The browser closes so it doesn't play twice." );

		if ( VideoExtensions.Contains( extension ) )
			return MediaBrowserPlayCheck.No( "That's a video file. Play it on a TV." );

		if ( mediaDocument || LooksLikeStream( uri ) )
			return new MediaBrowserPlayCheck( true, clean, title, "Looks like a stream. If nothing plays in a few seconds, it isn't one s&box plays (MP3, Ogg, FLAC, WAV)." );

		return MediaBrowserPlayCheck.No( "This is a web page. Open a station's stream link (often ending in .mp3 or /stream), then play it." );
	}

	/// <summary>Icecast and Shoutcast style stream addresses: "stream", "listen", "icecast" in the host or path, or ";" at the end.</summary>
	static bool LooksLikeStream( Uri uri )
	{
		var host = uri.Host.ToLowerInvariant();
		var path = uri.AbsolutePath.ToLowerInvariant();
		if ( path.EndsWith( ';' ) ) return true;
		if ( path.EndsWith( ".html" ) || path.EndsWith( ".htm" ) || path.EndsWith( ".php" ) || path.EndsWith( ".aspx" ) ) return false;

		string[] words = ["stream", "listen", "icecast", "shoutcast", "/live"];
		return words.Any( w => host.Contains( w.TrimStart( '/' ) ) || path.Contains( w ) );
	}

	static string QueryValue( Uri uri, string key )
	{
		var query = uri.Query.TrimStart( '?' );
		foreach ( var pair in query.Split( '&', StringSplitOptions.RemoveEmptyEntries ) )
		{
			var eq = pair.IndexOf( '=' );
			var name = eq < 0 ? pair : pair[..eq];
			if ( !string.Equals( name, key, StringComparison.Ordinal ) ) continue;
			return eq < 0 ? "" : Uri.UnescapeDataString( pair[(eq + 1)..].Replace( '+', ' ' ) );
		}

		return null;
	}
}
