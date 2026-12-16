using System.Text.Json;
using System.Threading;

/// <summary>One station from the Radio Browser directory that passed <see cref="RadioDirectory"/>'s filter.</summary>
public sealed record DirectoryStation( string Uuid, string Name, string Url, string Tags, string Country, int Bitrate, int Clicks, int Votes = 0 );

/// <summary>A genre button in the station browser and the directory tags it searches (merged, best liked first).</summary>
public sealed record DirectoryGenre( string Label, string[] Tags );

/// <summary>One page of a search: the playable stations, and whether the directory has more.</summary>
public sealed record DirectoryPage( List<DirectoryStation> Stations, bool HasMore );

/// <summary>
/// bongo.game media: the radio panel's station browser (docs/media-radios-tvs.md, "Built: station browser"). A client
/// of the free Radio Browser directory (https://api.radio-browser.info/), run on each player's own machine while their
/// radio panel is open, so browsing costs the host nothing. Only stations the engine can play come back: MP3, not HLS,
/// and a link <see cref="MediaPolicy.CheckLink"/> passes (http/https, no IP address, no playlist file, no AAC). The host
/// checks the link again when a row is picked.
///
/// One instance per panel (no static cache, so nothing outlives a hotload): results are cached per query for five
/// minutes, each request times out after six seconds, and a mirror that fails is skipped for the next one.
/// </summary>
public sealed class RadioDirectory
{
	public const int PageSize = 30;

	const double CacheSeconds = 300;
	const int TimeoutMs = 6000;
	const int MaxCacheEntries = 64;

	/// <summary>Directory hosts, tried in turn from the last one that answered. "all" is round-robin DNS over the rest.</summary>
	public static readonly string[] Mirrors =
	[
		"all.api.radio-browser.info",
		"de1.api.radio-browser.info",
		"de2.api.radio-browser.info",
		"fi1.api.radio-browser.info",
	];

	/// <summary>
	/// The genre buttons. A null genre is "Popular": the best-liked stations of any kind. Mainstream first (
	/// 2026-12-10: "it should be more like kind of mainstream, like rap, hip hop, pop, stuff of that nature, like 80s").
	/// </summary>
	public static readonly DirectoryGenre[] Genres =
	[
		new( "Top hits", ["top 40", "hits", "charts"] ),
		new( "Hip hop & rap", ["hip hop", "hiphop", "rap"] ),
		new( "R&B", ["rnb", "r&b"] ),
		new( "Pop", ["pop"] ),
		new( "80s", ["80s"] ),
		new( "90s", ["90s"] ),
		new( "Rock", ["rock"] ),
		new( "Country", ["country"] ),
		new( "Dance", ["dance", "edm"] ),
		new( "Chill", ["chill", "lofi"] ),
	];

	/// <summary>
	/// Browsing (no name typed) keeps to English-language stations from these countries, best liked first: the
	/// directory's worldwide "most clicked" list was Italian folk, French sports talk and Christmas music. A name
	/// search finds any station.
	/// </summary>
	static readonly HashSet<string> MainstreamCountries = new( StringComparer.OrdinalIgnoreCase ) { "US", "GB", "CA", "AU", "IE", "NZ" };

	/// <summary>Longer names are keyword lists ("# TOP 100 DJ CHARTS - DJ REMIX & CHARTS RADIO @ TikTok ..."), hidden when browsing.</summary>
	const int MaxBrowseNameLength = 40;

	/// <summary>
	/// Whole words in a station's name or tags that hide it. The directory is open (anyone can add a station), so this
	/// is a floor, not moderation; the host's blocklist (<c>bongo.media.blocklist</c>) still applies to every pick.
	/// </summary>
	static readonly string[] HiddenWords = ["porn", "porno", "sex", "xxx", "erotic", "erotica", "nsfw", "hentai"];

	sealed record CacheEntry( DirectoryPage Page, DateTime At );

	readonly Dictionary<string, CacheEntry> _cache = new();
	int _mirror;

	/// <summary>
	/// One page of stations, best liked first: matching <paramref name="name"/> (two letters or more, else any) and
	/// any of the genre's tags (null: any genre). Throws when no mirror answers; honours <paramref name="token"/>.
	/// </summary>
	public async Task<DirectoryPage> SearchAsync( string name, DirectoryGenre genre, int page, CancellationToken token )
	{
		name = CleanQuery( name );
		var key = $"{name}|{genre?.Label}|{page}";
		if ( _cache.TryGetValue( key, out var hit ) && (DateTime.UtcNow - hit.At).TotalSeconds < CacheSeconds )
			return hit.Page;

		var tags = genre?.Tags ?? [null];
		var fetches = tags.Select( tag => FetchAsync( SearchPath( name, tag, page ), token ) ).ToArray();
		var bodies = await GameTask.WhenAll( fetches );

		var hasMore = false;
		var all = new List<DirectoryStation>();
		foreach ( var body in bodies )
		{
			all.AddRange( Parse( body, out var rawCount ) );
			if ( rawCount >= PageSize ) hasMore = true;
		}

		var stations = Merge( all );
		if ( string.IsNullOrEmpty( name ) ) stations = stations.Where( IsMainstream ).ToList();

		var result = new DirectoryPage( stations, hasMore );

		if ( _cache.Count >= MaxCacheEntries ) _cache.Clear();
		_cache[key] = new CacheEntry( result, DateTime.UtcNow );
		return result;
	}

	/// <summary>
	/// Tells the directory a station was played (Radio Browser asks apps to, it ranks stations by it). Fire and
	/// forget; failures are ignored.
	/// </summary>
	public void ReportClick( string uuid )
	{
		if ( !Guid.TryParse( uuid, out var id ) ) return;
		_ = ReportClickAsync( id );
	}

	async Task ReportClickAsync( Guid id )
	{
		try
		{
			await FetchAsync( $"/json/url/{id:D}", CancellationToken.None );
		}
		catch ( Exception )
		{
			// a missed click count doesn't matter
		}
	}

	async Task<string> FetchAsync( string pathAndQuery, CancellationToken token )
	{
		Exception last = null;
		var start = _mirror;

		for ( var i = 0; i < Mirrors.Length; i++ )
		{
			token.ThrowIfCancellationRequested();
			var index = (start + i) % Mirrors.Length;

			using var timeout = CancellationTokenSource.CreateLinkedTokenSource( token );
			timeout.CancelAfter( TimeoutMs );

			try
			{
				var body = await Http.RequestStringAsync( $"https://{Mirrors[index]}{pathAndQuery}", cancellationToken: timeout.Token );
				_mirror = index;
				return body;
			}
			catch ( Exception ex ) when ( !token.IsCancellationRequested )
			{
				last = ex;
			}
		}

		throw last ?? new InvalidOperationException( "No station directory mirror answered." );
	}

	/// <summary>Browsing: a station from an English-speaking country with a name, not a keyword list.</summary>
	static bool IsMainstream( DirectoryStation station ) =>
		MainstreamCountries.Contains( station.Country )
		&& station.Name.Length <= MaxBrowseNameLength
		&& !station.Name.StartsWith( '#' ) && !station.Name.StartsWith( '_' );

	/// <summary>The search request: MP3 only, working stations only, best liked first; browsing keeps to English ones.</summary>
	public static string SearchPath( string name, string tag, int page )
	{
		var path = $"/json/stations/search?codec=MP3&hidebroken=true&order=votes&reverse=true&limit={PageSize}&offset={Math.Max( page, 0 ) * PageSize}";
		if ( !string.IsNullOrEmpty( name ) ) path += "&name=" + Uri.EscapeDataString( name );
		else path += "&language=english";
		if ( !string.IsNullOrEmpty( tag ) ) path += "&tag=" + Uri.EscapeDataString( tag );
		return path;
	}

	/// <summary>The search box's text as a name query: trimmed, at most 60 characters; empty under two letters.</summary>
	public static string CleanQuery( string text )
	{
		var query = string.Join( ' ', (text ?? "").Split( (char[])null, StringSplitOptions.RemoveEmptyEntries ) );
		if ( query.Length < 2 ) return "";
		return query.Length > 60 ? query[..60] : query;
	}

	/// <summary>The stations in one response that the engine can play. <paramref name="rawCount"/> counts every row.</summary>
	public static List<DirectoryStation> Parse( string json, out int rawCount )
	{
		var list = new List<DirectoryStation>();
		rawCount = 0;

		using var doc = JsonDocument.Parse( json );
		if ( doc.RootElement.ValueKind != JsonValueKind.Array ) return list;

		foreach ( var row in doc.RootElement.EnumerateArray() )
		{
			rawCount++;
			if ( row.ValueKind != JsonValueKind.Object ) continue;

			var station = FromRow( row );
			if ( station is not null ) list.Add( station );
		}

		return list;
	}

	static DirectoryStation FromRow( JsonElement row )
	{
		if ( !string.Equals( Text( row, "codec" ), "MP3", StringComparison.OrdinalIgnoreCase ) ) return null;
		if ( Number( row, "hls" ) != 0 ) return null;

		var raw = Text( row, "url_resolved" );
		if ( string.IsNullOrWhiteSpace( raw ) || !raw.Contains( "://" ) ) return null;
		if ( !MediaPolicy.CheckLink( raw, out var url, out _ ) ) return null;

		// the title the host will show (MediaPolicy.CleanTitle there too), so the row and "Now playing" match
		var name = MediaPolicy.CleanTitle( Text( row, "name" ) );
		if ( string.IsNullOrEmpty( name ) ) return null;

		var tagList = (Text( row, "tags" ) ?? "")
			.Split( ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries )
			.ToList();

		if ( HasHiddenWord( name ) || tagList.Any( HasHiddenWord ) ) return null;

		var tags = string.Join( ", ", tagList.Select( x => x.TrimStart( '#' ).Trim().ToLowerInvariant() ).Where( IsShownTag ).Take( 3 ) );

		var country = (Text( row, "countrycode" ) ?? "").Trim().ToUpperInvariant();
		if ( country.Length != 2 ) country = "";

		return new DirectoryStation( Text( row, "stationuuid" ) ?? "", name, url, tags, country, Number( row, "bitrate" ), Number( row, "clickcount" ), Number( row, "votes" ) );
	}

	/// <summary>Drops repeats (the directory lists many stations more than once: same link, or same name and country), best liked first.</summary>
	static List<DirectoryStation> Merge( List<DirectoryStation> stations )
	{
		var urls = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var names = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var result = new List<DirectoryStation>();

		foreach ( var station in stations.OrderByDescending( x => x.Votes ).ThenByDescending( x => x.Clicks ) )
		{
			if ( !urls.Add( station.Url ) || !names.Add( $"{station.Name}|{station.Country}" ) ) continue;
			result.Add( station );
		}

		return result;
	}

	/// <summary>Tags worth showing under a name: not years or numbers ("1950"), not the codec ("mp3"), not long phrases.</summary>
	static bool IsShownTag( string tag )
	{
		if ( tag.Length < 2 || tag.Length > 20 ) return false;
		if ( !tag.Any( char.IsLetter ) ) return false;
		return tag is not ("mp3" or "aac" or "ogg" or "stream" or "radio" or "online");
	}

	static bool HasHiddenWord( string text )
	{
		if ( string.IsNullOrEmpty( text ) ) return false;

		var lower = text.ToLowerInvariant();
		var start = 0;
		for ( var i = 0; i <= lower.Length; i++ )
		{
			if ( i < lower.Length && char.IsLetterOrDigit( lower[i] ) ) continue;
			if ( i > start && HiddenWords.Contains( lower[start..i] ) ) return true;
			start = i + 1;
		}

		return false;
	}

	static string Text( JsonElement row, string key ) =>
		row.TryGetProperty( key, out var value ) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

	static int Number( JsonElement row, string key ) =>
		row.TryGetProperty( key, out var value ) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32( out var n ) ? n : 0;
}
