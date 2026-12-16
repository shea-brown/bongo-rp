using Bimp.Resolver;

/// <summary>
/// bongo.game media: the blurred preview people who aren't watching see on a screen that's on (docs/media-radios-tvs.md,
/// "Viewing and control (2026-12-10)"). 2026-12-10: "it could be cool for like having like a dynamic world to
/// where you can go by and see ... oh hey cool, somebody's like watching something. But also like there's a lot of
/// potential for abuse ... Maybe we could just kind of have it do like a blurred sort of preview."
///
/// The cheapest route: no video is decoded for it. The site's own still image (a YouTube video's thumbnail, a live
/// Twitch channel's preview, refetched every 90 s so it changes) is fetched once per item on each client that sees the
/// screen, shrunk to 24 x 14 pixels (nothing in it can be read: faces, text and anything harmful are colour blobs),
/// scaled back up smoothly, blurred and darkened, and the card's "Press E to watch" and title are drawn over it
/// (MediaTv.Display.cs, <c>MakeCard</c>). Kick, direct files and other sites have no still to fetch and keep the plain
/// dark card. Images are cached by URL (at most <see cref="MaxCached"/>), shared by every screen showing the same item.
/// Nothing is fetched for screens off, watched, or further than the picture updates (1,500 units).
/// </summary>
public sealed partial class MediaTv
{
	const int PreviewWidth = 640, PreviewHeight = 360;
	const int MaxCached = 12;
	const float LiveRefreshSeconds = 90f;

	sealed class PreviewImage
	{
		public Bitmap Blurred;
		public RealTimeSince Fetched;
		public bool Live;
	}

	static readonly Dictionary<string, PreviewImage> _previews = new();
	static readonly HashSet<string> _fetching = new();

	/// <summary>The still image to blur for what's on, or null when the site has none we can fetch.</summary>
	public static string PreviewUrlFor( string playUrl )
	{
		if ( !PlayToken.IsToken( playUrl ) ) return null;

		PlayToken token;
		try
		{
			token = PlayToken.Parse( playUrl );
		}
		catch ( Exception )
		{
			return null;
		}

		if ( token is null || string.IsNullOrWhiteSpace( token.Id ) ) return null;
		var id = token.Id;

		switch ( token.Extractor )
		{
			case "yt":
				return IsSafeId( id ) ? $"https://i.ytimg.com/vi/{id}/mqdefault.jpg" : null;

			case "twitch" when id.StartsWith( "live:", StringComparison.Ordinal ):
				var login = id["live:".Length..];
				return IsSafeId( login ) ? $"https://static-cdn.jtvnw.net/previews-ttv/live_user_{login}-320x180.jpg" : null;

			default:
				return null;
		}
	}

	/// <summary>Letters, digits, '-' and '_' only, so an id can't steer the URL anywhere else.</summary>
	static bool IsSafeId( string id ) => id.Length is > 0 and <= 64 && id.All( c => char.IsAsciiLetterOrDigit( c ) || c is '-' or '_' );

	/// <summary>
	/// Client: the blurred still for what this screen shows, or null (none for this site, or still coming; the card is
	/// drawn again once it arrives).
	/// </summary>
	Bitmap PreviewBackground()
	{
		var url = PreviewUrlFor( PlayUrl );
		if ( url is null ) return null;

		if ( _previews.TryGetValue( url, out var image ) )
		{
			if ( image.Live && image.Fetched > LiveRefreshSeconds && !_fetching.Contains( url ) ) _ = FetchPreviewAsync( url, true );
			return image.Blurred;
		}

		if ( !_fetching.Contains( url ) ) _ = FetchPreviewAsync( url, url.Contains( "previews-ttv", StringComparison.Ordinal ) );
		return null;
	}

	static async Task FetchPreviewAsync( string url, bool live )
	{
		_fetching.Add( url );
		try
		{
			var bytes = await Http.RequestBytesAsync( url );
			var blurred = bytes is { Length: > 0 } ? Blur( Bitmap.CreateFromBytes( bytes ) ) : null;

			if ( _previews.Count >= MaxCached && !_previews.ContainsKey( url ) )
			{
				var oldest = _previews.OrderByDescending( x => (float)x.Value.Fetched ).First().Key;
				_previews.Remove( oldest );
			}

			// a failed fetch is remembered too (no picture), so it isn't asked for every frame; live ones retry later
			_previews[url] = new PreviewImage { Blurred = blurred, Fetched = 0, Live = live };
		}
		catch ( Exception ex )
		{
			Log.Info( $"[Media] No preview image from <{url}>: {ex.Message}" );
			_previews[url] = new PreviewImage { Blurred = null, Fetched = 0, Live = live };
		}
		finally
		{
			_fetching.Remove( url );
		}
	}

	/// <summary>Shrinks the still to a few colour blobs, scales it back up smoothly, blurs it and darkens it.</summary>
	static Bitmap Blur( Bitmap source )
	{
		if ( source is null || source.Width < 2 || source.Height < 2 ) return null;

		var tiny = source.Resize( 24, 14, true );
		var big = tiny.Resize( PreviewWidth, PreviewHeight, true );
		big.Blur( 14f, true );

		// dark enough that the card's text reads on any picture
		big.SetFill( new Color( 0.02f, 0.025f, 0.035f, 0.4f ) );
		big.DrawRect( 0, 0, PreviewWidth, PreviewHeight );
		return big;
	}
}
