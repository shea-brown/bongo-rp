/// <summary>
/// One line of contraband a police search found on a player (docs/crime-launch-plan.md, slice D). Plain data, sent to
/// the searching officer as JSON, so keep it to simple properties.
/// </summary>
public sealed class SearchFinding
{
	/// <summary>
	/// What it is, unique per kind: an <see cref="ItemCatalog"/> id for a pocket item (<c>bongo/items/weed</c>), or any
	/// stable key of your own. A hook's finding replaces the search's own "flagged pocket item" line with the same key,
	/// so an item listed by both is shown once.
	/// </summary>
	public string Key { get; set; }

	/// <summary>Shown to the officer: "Meth", "Stolen goods".</summary>
	public string Title { get; set; }

	public int Count { get; set; } = 1;

	/// <summary>Optional small print: "in a bag", "worth about $1,200".</summary>
	public string Note { get; set; }

	/// <summary>The wanted reason when this is seized and the target wasn't wanted yet: "Possession of meth". Null: "Carrying contraband".</summary>
	public string Crime { get; set; }

	/// <summary>False for something the officer only learns about here and deals with elsewhere (a printer seized where it stands).</summary>
	public bool Seizable { get; set; } = true;

	/// <summary>Which registered source found it (filled in by the search).</summary>
	public string Source { get; set; }
}

/// <summary>
/// bongo.game: how other systems add contraband to a police search without editing the search
/// (<see cref="PoliceSearch"/>, docs/crime-launch-plan.md, "Built: D"). Register once per process, on the host (a static
/// constructor or a system's startup is fine; registering the same id again replaces the old one, so a code reload
/// doesn't double it):
/// <code>
/// SearchHooks.Register( "drugs",
///     find: target => Contraband.Of( target ).Select( x => new SearchFinding { Key = x.Id, Title = x.Title, Count = x.Count, Crime = "Possession of drugs" } ),
///     seize: ( target, officer ) => Contraband.Seize( target ) );
/// </code>
/// <para><b>find</b> runs on the host when an officer completes a search: return what the target carries (empty or
/// null for nothing). <b>seize</b> runs on the host when the officer presses "Seize contraband": take it all away and
/// return how many things were taken (0 for nothing). It may be null for a source that only reports. Exceptions are
/// caught and logged, so one broken source doesn't break the search.</para>
/// <para>Pocket items with <see cref="PocketItem.Contraband"/> set are already found and seized by the search itself
/// (source "pockets"); a hook that returns a finding with the same <see cref="SearchFinding.Key"/> as such an item
/// takes over its line. Illegal money printers the target owns are listed (source "printers") but stay where they are:
/// police seize a printer by holding use on it.</para>
/// </summary>
public static class SearchHooks
{
	public sealed class Source
	{
		public string Id { get; init; }
		public Func<PlayerData, IEnumerable<SearchFinding>> Find { get; init; }
		public Func<PlayerData, PlayerData, int> Seize { get; init; }
	}

	static readonly Dictionary<string, Source> Sources = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>
	/// Adds (or replaces) a contraband source. <paramref name="find"/>: host, the target's contraband.
	/// <paramref name="seize"/>: host, (target, officer) takes it and returns how many things were taken; null if it
	/// can't be seized from a search.
	/// </summary>
	public static void Register( string id, Func<PlayerData, IEnumerable<SearchFinding>> find, Func<PlayerData, PlayerData, int> seize = null )
	{
		if ( string.IsNullOrWhiteSpace( id ) || find is null ) return;
		Sources[id.Trim()] = new Source { Id = id.Trim(), Find = find, Seize = seize };
	}

	public static void Unregister( string id )
	{
		if ( !string.IsNullOrWhiteSpace( id ) ) Sources.Remove( id.Trim() );
	}

	/// <summary>The registered sources, in no particular order.</summary>
	public static IEnumerable<Source> All => Sources.Values;

	/// <summary>Host: every registered source's findings on <paramref name="target"/>, each tagged with its source.</summary>
	internal static List<SearchFinding> FindAll( PlayerData target )
	{
		var found = new List<SearchFinding>();
		if ( !target.IsValid() ) return found;

		foreach ( var source in Sources.Values.ToList() )
		{
			try
			{
				foreach ( var finding in source.Find( target ) ?? Enumerable.Empty<SearchFinding>() )
				{
					if ( finding is null || finding.Count <= 0 || string.IsNullOrWhiteSpace( finding.Title ) ) continue;
					finding.Source = source.Id;
					found.Add( finding );
				}
			}
			catch ( Exception ex )
			{
				Log.Warning( ex, $"[Law] Search source '{source.Id}' failed to list contraband." );
			}
		}

		return found;
	}

	/// <summary>Host: asks every source that can seize to take its contraband. Returns how many things were taken in all.</summary>
	internal static int SeizeAll( PlayerData target, PlayerData officer )
	{
		var taken = 0;
		if ( !target.IsValid() ) return taken;

		foreach ( var source in Sources.Values.ToList() )
		{
			if ( source.Seize is null ) continue;

			try
			{
				taken += Math.Max( 0, source.Seize( target, officer ) );
			}
			catch ( Exception ex )
			{
				Log.Warning( ex, $"[Law] Search source '{source.Id}' failed to seize contraband." );
			}
		}

		return taken;
	}
}
