/// <summary>
/// bongo.game: sbox.game Model packages loaded at runtime by ident, shared by everything that draws them (the weed
/// pots; the pattern is <see cref="ArrestBatonModel"/>'s). <see cref="Cloud.Load{T}(string)"/> on the host also registers the
/// package as a requirement, so joining clients install it. Callers ask <see cref="Get"/> every so often and draw a stock
/// model until it answers; a failed package is retried after <see cref="RetrySeconds"/>.
/// </summary>
public static class CloudModels
{
	const float RetrySeconds = 60f;

	sealed class Entry
	{
		public Task Loading;
		public Model Model;
		public bool Failed;
		public bool Logged;
		public RealTimeSince SinceFailure;
	}

	static readonly Dictionary<string, Entry> Entries = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>The model once loaded, else null (and the load is started, or retried after a failure).</summary>
	public static Model Get( string ident )
	{
		if ( string.IsNullOrWhiteSpace( ident ) ) return null;

		if ( !Entries.TryGetValue( ident, out var entry ) )
		{
			entry = new Entry();
			Entries[ident] = entry;
		}

		if ( entry.Model is { IsError: false } ready ) return ready;
		if ( entry.Loading is { IsCompleted: false } ) return null;
		if ( entry.Failed && entry.SinceFailure < RetrySeconds ) return null;

		entry.Loading = LoadAsync( ident, entry );
		return null;
	}

	/// <summary>Starts loading every one of these (scene start), so the first pot placed has them.</summary>
	public static void Preload( IEnumerable<string> idents )
	{
		foreach ( var ident in idents )
			Get( ident );
	}

	static async Task LoadAsync( string ident, Entry entry )
	{
		try
		{
			var model = await Cloud.Load<Model>( ident );
			if ( model is null || model.IsError )
			{
				Fail( ident, entry, "the package gave no model" );
				return;
			}

			entry.Model = model;
			entry.Failed = false;
			Log.Info( $"[Cloud] Model {ident} loaded ({model.ResourcePath}, bounds {model.Bounds.Size})." );
		}
		catch ( Exception ex )
		{
			Fail( ident, entry, ex.Message );
		}
	}

	static void Fail( string ident, Entry entry, string why )
	{
		entry.Failed = true;
		entry.SinceFailure = 0;
		if ( entry.Logged ) return;
		entry.Logged = true;
		Log.Warning( $"[Cloud] Couldn't load the model {ident} ({why}); a stock model stands in." );
	}
}
