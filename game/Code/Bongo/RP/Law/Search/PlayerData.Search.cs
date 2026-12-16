using System.Text.Json;

/// <summary>
/// bongo.game: what a police search (<see cref="PoliceSearch"/>) needs from a player's pockets on the host, and the
/// report coming back to the officer. Kept beside the search so the inventory files stay as they are.
/// </summary>
public sealed partial class PlayerData
{
	/// <summary>Host: copies of every filled pocket.</summary>
	internal List<PocketItem> PocketsForSearch()
	{
		var list = new List<PocketItem>();
		if ( !Networking.IsHost ) return list;

		for ( var i = 0; i < PocketSlots; i++ )
			if ( _pockets[i] is { } pocket ) list.Add( pocket.Copy() );

		return list;
	}

	/// <summary>Host: empties the pockets that match <paramref name="match"/>. Returns how many items went (stack counts).
	/// Wraps the drugs code's <see cref="RemovePockets"/>, which returns the items.</summary>
	internal int RemovePocketsCount( Func<PocketItem, bool> match ) => RemovePockets( match ).Sum( x => Math.Max( 1, x.Count ) );

	/// <summary>Host: shows <paramref name="report"/> to this player (the officer) alone.</summary>
	internal void SendSearchReport( SearchReport report )
	{
		if ( !Networking.IsHost || report is null || Network.Owner is null ) return;
		ReceiveSearchReport( JsonSerializer.Serialize( report ) );
	}

	[Rpc.Owner( NetFlags.HostOnly )]
	void ReceiveSearchReport( string json )
	{
		SearchReport report;
		try
		{
			report = JsonSerializer.Deserialize<SearchReport>( json );
		}
		catch ( Exception ex )
		{
			Log.Warning( ex, "[Law] Bad search report." );
			return;
		}

		if ( report is not null )
			Bongo.RP.UI.SearchPanel.Show( report );
	}
}
