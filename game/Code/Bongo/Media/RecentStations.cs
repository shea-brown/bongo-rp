using System.Text.Json;

/// <summary>One station this machine played recently: what the car radio picker shows and what it sends back.</summary>
public sealed class RecentStation
{
	public string Name { get; set; }
	public string Url { get; set; }
}

/// <summary>
/// bongo.game media: the stations this player picked lately (docs/media-radios-tvs.md, "Built: car radio picker"),
/// newest first, at most <see cref="Max"/>. Picks from the radio panel's station browser and from the car radio
/// picker count once the host accepted them; the server's own stations don't (the picker lists them anyway).
///
/// Saved on this machine only, as a JSON string in a game cookie (<see cref="CookieName"/>). Nothing is kept in a
/// static: every read goes to the cookie, so a hotload loses nothing. Bad entries (no name, a link
/// <see cref="MediaPolicy.CheckLink"/> refuses, repeats) are dropped on read; a cookie that won't parse reads as empty.
/// </summary>
public static class RecentStations
{
	public const string CookieName = "bongo.media.recent_stations";
	public const int Max = 10;

	/// <summary>The saved list, cleaned: newest first, no repeats, every link one the host would accept today.</summary>
	public static List<RecentStation> Load()
	{
		List<RecentStation> raw;
		try
		{
			var json = Game.Cookies.Get( CookieName, "" );
			raw = string.IsNullOrWhiteSpace( json ) ? null : JsonSerializer.Deserialize<List<RecentStation>>( json );
		}
		catch ( Exception ex )
		{
			Log.Warning( $"[Media] Couldn't read the recent stations ({ex.Message}); starting a new list." );
			raw = null;
		}

		return Clean( raw );
	}

	/// <summary>Puts a station at the top (moving it up if it's already there) and saves.</summary>
	public static void Add( string name, string url )
	{
		if ( !MediaPolicy.CheckLink( url, out var clean, out _ ) ) return;

		var list = Load();
		list.RemoveAll( x => string.Equals( x.Url, clean, StringComparison.OrdinalIgnoreCase ) );
		list.Insert( 0, new RecentStation { Name = MediaPolicy.CleanTitle( name ) ?? MediaPolicy.LabelFor( clean ), Url = clean } );
		if ( list.Count > Max ) list.RemoveRange( Max, list.Count - Max );

		try
		{
			Game.Cookies.Set( CookieName, JsonSerializer.Serialize( list ) );
		}
		catch ( Exception ex )
		{
			Log.Warning( $"[Media] Couldn't save the recent stations: {ex.Message}" );
		}
	}

	static List<RecentStation> Clean( List<RecentStation> raw )
	{
		var result = new List<RecentStation>();
		if ( raw is null ) return result;

		var seen = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var entry in raw )
		{
			if ( entry is null || !MediaPolicy.CheckLink( entry.Url, out var url, out _ ) ) continue;
			if ( !seen.Add( url ) ) continue;

			result.Add( new RecentStation { Name = MediaPolicy.CleanTitle( entry.Name ) ?? MediaPolicy.LabelFor( url ), Url = url } );
			if ( result.Count >= Max ) break;
		}

		return result;
	}
}
