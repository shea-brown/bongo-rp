/// <summary>bongo.game: police search's door to the host (<see cref="PoliceSearch"/>). The host checks job, reach and timing itself.</summary>
public sealed partial class Player
{
	/// <summary>Owner, an officer: started holding the search tool on <paramref name="target"/> (their body).</summary>
	[Rpc.Host]
	public void RequestSearchBegin( GameObject target )
	{
		if ( Rpc.Caller != Network.Owner || !PlayerData.IsValid() || !target.IsValid() ) return;
		PoliceSearch.Current?.BeginFrisk( PlayerData, target.GetComponent<Player>() );
	}

	/// <summary>Owner: held it for the search time.</summary>
	[Rpc.Host]
	public void RequestSearchFinish( GameObject target )
	{
		if ( Rpc.Caller != Network.Owner || !PlayerData.IsValid() || !target.IsValid() ) return;
		PoliceSearch.Current?.FinishFrisk( PlayerData, target.GetComponent<Player>() );
	}

	/// <summary>Owner: let go early or looked away.</summary>
	[Rpc.Host]
	public void RequestSearchCancel()
	{
		if ( Rpc.Caller != Network.Owner || !PlayerData.IsValid() ) return;
		PoliceSearch.Current?.CancelFrisk( PlayerData );
	}

	/// <summary>Owner: a seize button in the search panel. <paramref name="targetData"/> is the searched player's PlayerData object.</summary>
	[Rpc.Host]
	public void RequestSearchSeize( GameObject targetData, int kind )
	{
		if ( Rpc.Caller != Network.Owner || !PlayerData.IsValid() || !targetData.IsValid() ) return;
		if ( kind is < 0 or > 1 ) return;

		PoliceSearch.Current?.Seize( PlayerData, targetData.GetComponent<PlayerData>(), (PoliceSearch.SeizeKind)kind );
	}
}
