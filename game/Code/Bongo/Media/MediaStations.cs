using System.Text.Json;

/// <summary>One preset station: a direct audio stream or file the engine's <see cref="MusicPlayer"/> can play.</summary>
public sealed record MediaStation( string Title, string Genre, string Url )
{
	public bool HasUrl => !string.IsNullOrWhiteSpace( Url );
}

/// <summary>
/// bongo.game media, first slice (docs/media-radios-tvs.md, "Built: first slice"): the preset stations and the host's
/// check on any link a player pastes.
///
/// The presets: <see cref="BuiltIn"/>, a few live internet stations (credited in CREDITS.md and the Credits tab), so
/// radios, car radios and the ambient radios in shops play on a fresh server. A host changes them with a data file it
/// reads at start and on <c>/mediatest reload</c>: <c>bongo/media/stations.json</c> in the host's data folder, a JSON
/// list of <c>{ "Title": "...", "Genre": "...", "Url": "https://..." }</c>. When that file has entries they replace the
/// built-in list; an empty list (<c>[]</c>) means no presets at all. Players can always paste links too
/// (<c>/music link &lt;url&gt;</c>, unless <c>bongo.media.allow_links</c> is 0).
///
/// The URLs live in code rather than in an asset: code goes to sbox.game with the package, assets go up on the
/// Workshop item, which Steam's content check scans.
///
/// What plays (engine 26.12, read from Sandbox.Engine's XML docs and IL): <see cref="MusicPlayer.PlayUrl"/> takes only
/// http(s) links that <see cref="Http.IsAllowed"/> passes (no IP addresses, nothing resolving to a private range) and
/// throws otherwise. Decoders since FFmpeg went (2026-04): MP3, FLAC, WAV, Opus, WebM, MP4. No HLS (.m3u8), no AAC
/// radio streams, no playlist files (.pls/.m3u are text pointing at the stream), no YouTube on a radio (no picture
/// means it's against YouTube's policy, and the engine can't play a YouTube page anyway).
/// </summary>
public static class MediaStations
{
	public const string DataPath = "bongo/media/stations.json";

	/// <summary>
	/// The default stations (picked 2026-12-14 for quiet shop music): MP3 streams, live from each station, nothing
	/// bundled. Credited in CREDITS.md and <c>Credits.cs</c>; change both when this list changes.
	/// </summary>
	public static readonly MediaStation[] BuiltIn =
	[
		new( "SomaFM Groove Salad", "Chill", "https://ice4.somafm.com/groovesalad-128-mp3" ),
		new( "SomaFM Secret Agent", "Lounge", "https://ice6.somafm.com/secretagent-128-mp3" ),
		new( "SomaFM Lush", "Chill", "https://ice6.somafm.com/lush-128-mp3" ),
		new( "REYFM Lofi", "Lo-fi", "https://listen.reyfm.de/lofi_320kbps.mp3" ),
		new( "Smooth Chill", "Chill", "https://media-ssl.musicradio.com/ChillMP3" ),
	];

	static MediaStation[] _loaded;

	/// <summary>Host: the stations in use (the data file's, or the built-in list).</summary>
	public static IReadOnlyList<MediaStation> All => _loaded ??= Load();

	/// <summary>The stations that can actually play, in list order.</summary>
	public static IEnumerable<MediaStation> Playable => All.Where( x => x.HasUrl );

	/// <summary>Host: reads the data file again. Returns how many stations have a URL.</summary>
	public static int Reload()
	{
		_loaded = Load();
		return _loaded.Count( x => x.HasUrl );
	}

	static MediaStation[] Load()
	{
		try
		{
			if ( FileSystem.Data is not null && FileSystem.Data.FileExists( DataPath ) )
			{
				var list = JsonSerializer.Deserialize<List<MediaStation>>( FileSystem.Data.ReadAllText( DataPath ) );
				if ( list is { Count: 0 } )
				{
					Log.Info( $"[Media] {DataPath} is an empty list: no preset stations (players can still paste links)." );
					return [];
				}

				var good = list?.Where( x => x is not null && !string.IsNullOrWhiteSpace( x.Title ) ).ToArray() ?? [];
				if ( good.Length > 0 )
				{
					Log.Info( $"[Media] {good.Length} stations from {DataPath} ({good.Count( x => x.HasUrl )} with a URL)." );
					return good;
				}
			}
		}
		catch ( Exception ex )
		{
			Log.Warning( ex, $"[Media] Couldn't read {DataPath}; using the built-in station list." );
		}

		return BuiltIn;
	}

	/// <summary>"3" (1-based) or a title or genre ("jazz").</summary>
	public static MediaStation Find( string query )
	{
		if ( string.IsNullOrWhiteSpace( query ) ) return null;

		var all = All;
		if ( int.TryParse( query, out var number ) )
			return number >= 1 && number <= all.Count ? all[number - 1] : null;

		return all.FirstOrDefault( x => string.Equals( x.Title, query, StringComparison.OrdinalIgnoreCase ) )
			?? all.FirstOrDefault( x => string.Equals( x.Genre, query, StringComparison.OrdinalIgnoreCase ) )
			?? all.FirstOrDefault( x => x.Title.Contains( query, StringComparison.OrdinalIgnoreCase ) );
	}

	/// <summary>The playable station after the one with this URL; null after the last (the radio goes off).</summary>
	public static MediaStation After( string currentUrl )
	{
		var playable = Playable.ToList();
		if ( playable.Count == 0 ) return null;

		var index = playable.FindIndex( x => string.Equals( x.Url, currentUrl, StringComparison.OrdinalIgnoreCase ) );
		return index + 1 < playable.Count ? playable[index + 1] : null;
	}
}

/// <summary>
/// bongo.game media: the host's rules for what plays (docs/media-radios-tvs.md, "Automated moderation"; first slice
/// only has the link check, a blocklist, a per-player cooldown and the log).
/// </summary>
public static partial class MediaPolicy
{
	[Title( "Media: Allow Links" ), Group( "Gameplay" ), ServerSettings.Section( "Media" ), Order( 60 )]
	[ConVar( "bongo.media.allow_links", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Players may paste any audio link into a radio. 0 = presets only, staff still may." )]
	public static bool AllowLinks { get; set; } = true;

	[Title( "Media: Blocked Hosts" ), Group( "Gameplay" ), ServerSettings.Section( "Media" ), Order( 61 )]
	[ConVar( "bongo.media.blocklist", ConVarFlags.Server | ConVarFlags.Saved, Help = "Comma-separated host names radios refuse (example.com also blocks www.example.com)." )]
	public static string Blocklist { get; set; } = "";

	[Title( "Media: Max Radios" ), Group( "Gameplay" ), ServerSettings.Section( "Media" ), Order( 62 ), Range( 0, 10 ), Step( 1 )]
	[ConVar( "bongo.media.max_radios", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Radios each player may own." )]
	public static int MaxRadios { get; set; } = 1;

	/// <summary>Seconds between one player's changes to media (stations, links, volume), so a radio can't be strobed.</summary>
	public const float ChangeCooldown = 1.0f;

	const int MaxUrlLength = 512;

	static readonly Dictionary<long, RealTimeSince> _lastChange = new();

	/// <summary>Host: false (and a reason) while this player changed media less than a second ago.</summary>
	public static bool TryTakeTurn( Connection caller, out string reason )
	{
		reason = null;
		if ( caller is null ) return true;

		var id = (long)caller.SteamId;
		if ( _lastChange.TryGetValue( id, out var since ) && since < ChangeCooldown )
		{
			reason = "Slow down a little.";
			return false;
		}

		if ( _lastChange.Count > 512 ) _lastChange.Clear();
		_lastChange[id] = 0;
		return true;
	}

	/// <summary>
	/// Host: whether a pasted link may go on a radio. Cleans it up (adds https:// when there's no scheme) and says why
	/// not when it can't. The engine checks again on every client (<see cref="Http.IsAllowed"/>: DNS, private ranges).
	/// </summary>
	public static bool CheckLink( string raw, out string url, out string reason )
	{
		url = null;
		reason = null;

		var text = raw?.Trim().Trim( '<', '>', '"', '\'' );
		if ( string.IsNullOrWhiteSpace( text ) ) { reason = "Paste a link to an audio stream or file."; return false; }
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
		if ( host.Contains( "youtube.com" ) || host == "youtu.be" || host.EndsWith( ".youtu.be" ) )
		{
			reason = "YouTube doesn't play on radios; it plays on TVs (Media in the M menu shop). Paste an audio stream or MP3 link.";
			return false;
		}

		if ( IsBlocked( host ) )
		{
			reason = "That site is blocked on this server.";
			return false;
		}

		var extension = System.IO.Path.GetExtension( uri.AbsolutePath ).ToLowerInvariant();
		switch ( extension )
		{
			case ".m3u8":
				reason = "HLS streams (.m3u8) don't play in s&box. Most stations also offer an MP3 stream.";
				return false;
			case ".pls":
			case ".m3u":
			case ".asx":
			case ".xspf":
				reason = $"That's a playlist file ({extension}). Open it and paste the stream link inside instead.";
				return false;
			case ".aac":
			case ".m4a":
				reason = "AAC streams don't play in s&box. Look for the station's MP3 stream.";
				return false;
		}

		url = uri.ToString();
		return true;
	}

	static bool IsBlocked( string host )
	{
		if ( string.IsNullOrWhiteSpace( Blocklist ) ) return false;

		foreach ( var entry in Blocklist.Split( ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries ) )
		{
			var blocked = entry.ToLowerInvariant();
			if ( host == blocked || host.EndsWith( "." + blocked ) )
				return true;
		}

		return false;
	}

	/// <summary>A title a client sent (a station browser pick): one line, no control characters, at most 48 characters.</summary>
	public static string CleanTitle( string title )
	{
		if ( string.IsNullOrWhiteSpace( title ) ) return null;

		var clean = new string( title.Where( c => !char.IsControl( c ) ).ToArray() );
		clean = string.Join( ' ', clean.Split( (char[])null, StringSplitOptions.RemoveEmptyEntries ) );
		if ( clean.Length > 48 ) clean = clean[..48].TrimEnd();
		return clean.Length == 0 ? null : clean;
	}

	/// <summary>A short label for a link: its file name, or its host.</summary>
	public static string LabelFor( string url )
	{
		if ( !Uri.TryCreate( url, UriKind.Absolute, out var uri ) ) return "Link";

		var file = System.IO.Path.GetFileNameWithoutExtension( Uri.UnescapeDataString( uri.AbsolutePath ) );
		var label = string.IsNullOrWhiteSpace( file ) ? uri.Host : file;
		return label.Length > 40 ? label[..40] : label;
	}

	/// <summary>Host: one line in the server log per change, so a complaint can be checked later.</summary>
	public static void LogChange( Connection by, string where, string what )
	{
		var who = by is null ? "the game" : $"{(long)by.SteamId} {by.DisplayName}";
		Log.Info( $"[Media] {who}: {where}: {what}" );
	}
}
