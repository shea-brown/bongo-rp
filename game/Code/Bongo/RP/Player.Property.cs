using Sandbox.UI;

/// <summary>
/// bongo.game: the M menu's Property tab, host side. Selling the doors you own from anywhere (one,
/// or all of them with one summary notice) and choosing who may touch your props. Prop sharing
/// itself is Superuser's; PropSharingSystem turns these choices into its share and unshare commands.
/// </summary>
public sealed partial class Player
{
	/// <summary>Most players one owner can pick by hand; the job, friends and government toggles don't count.</summary>
	const int MaxChosenPropShares = 256;

	/// <summary>Sells every door the caller owns, refunding what each cost, with one notice for the lot. A double door counts once.</summary>
	[Rpc.Host]
	public void RequestSellAllDoors()
	{
		if ( Rpc.Caller != Network.Owner || !PlayerData.IsValid() ) return;

		var owner = Network.Owner;

		// one leaf per owned double door: selling it sells and refunds both
		var doors = OwnedDoors( owner ).Where( x => x.CountsAsOwnedDoor ).ToList();
		if ( doors.Count == 0 )
		{
			Notices.SendNotice( owner, "block", Color.Red, "You don't own any doors.", 3 );
			return;
		}

		var sold = 0;
		var total = 0;
		string error = null;
		foreach ( var door in doors )
		{
			if ( !door.IsValid() || !door.IsOwnedBy( owner ) )
				continue;

			if ( door.TrySell( this, out var refund, out var reason ) )
			{
				sold++;
				total += refund;
			}
			else
			{
				error ??= reason;
			}
		}

		if ( sold == 0 )
		{
			Notices.SendNotice( owner, "block", Color.Red, error ?? "Unable to sell your doors right now.", 3 );
			return;
		}

		var doorWord = sold == 1 ? "door" : "doors";
		Notices.SendNotice( owner, "$", Color.Green, $"Sold {sold} {doorWord} for {MoneyFormatter.Format( total )}.", 3 );
	}

	/// <summary>Sells one of the caller's doors from the menu, wherever they are. The door is named by its GameObject id.</summary>
	[Rpc.Host]
	public void RequestSellDoor( Guid doorObjectId )
	{
		if ( Rpc.Caller != Network.Owner || !PlayerData.IsValid() ) return;

		var owner = Network.Owner;
		var door = OwnedDoors( owner ).FirstOrDefault( x => x.GameObject.Id == doorObjectId );
		if ( door is null )
		{
			Notices.SendNotice( owner, "block", Color.Red, "You don't own that door.", 3 );
			return;
		}

		var pair = door.OwnedPartner is not null;
		if ( door.TrySell( this, out var refund, out var error ) )
			Notices.SendNotice( owner, "$", Color.Green, $"{(pair ? "Double door" : "Door")} sold for {MoneyFormatter.Format( refund )}.", 3 );
		else
			Notices.SendNotice( owner, "block", Color.Red, error, 3 );
	}

	static List<RoleplayDoor> OwnedDoors( Connection owner )
	{
		if ( owner is null || Game.ActiveScene is null )
			return [];

		return Game.ActiveScene.GetAllComponents<RoleplayDoor>()
			.Where( x => x.IsValid() && x.IsOwnedBy( owner ) )
			.ToList();
	}

	/// <summary>Lets one player touch everything the caller spawns, or stops them.</summary>
	[Rpc.Host]
	public void RequestSetPropShare( long steamId, bool share )
	{
		if ( Rpc.Caller != Network.Owner || !PlayerData.IsValid() ) return;
		if ( steamId == 0 || steamId == PlayerData.SteamId ) return;

		PropSharingSystem.Current?.SetChosen( PlayerData, steamId, share, MaxChosenPropShares );
	}

	/// <summary>Shares the caller's props with everyone who has the same job, following job changes.</summary>
	[Rpc.Host]
	public void RequestSetPropShareJob( bool share )
	{
		if ( Rpc.Caller != Network.Owner || !PlayerData.IsValid() ) return;

		PropSharingSystem.Current?.SetJob( PlayerData, share );
	}

	/// <summary>Shares the caller's props with everyone in a government job, following job changes.</summary>
	[Rpc.Host]
	public void RequestSetPropShareGovernment( bool share )
	{
		if ( Rpc.Caller != Network.Owner || !PlayerData.IsValid() ) return;

		PropSharingSystem.Current?.SetGovernment( PlayerData, share );
	}

	/// <summary>Lets everyone the caller shares props with also use the caller's cars and radios, or stops it.</summary>
	[Rpc.Host]
	public void RequestSetPropShareEntities( bool share )
	{
		if ( Rpc.Caller != Network.Owner || !PlayerData.IsValid() ) return;

		PropSharingSystem.Current?.SetEntities( PlayerData, share );
	}

	/// <summary>
	/// Shares the caller's props with their Steam friends on the server. Only the client knows its
	/// friends, so it sends their Steam IDs (comma separated), again whenever that set changes. A
	/// client could list anyone, but it only opens up its own props.
	/// </summary>
	[Rpc.Host]
	public void RequestSetPropShareFriends( bool share, string friendSteamIds )
	{
		if ( Rpc.Caller != Network.Owner || !PlayerData.IsValid() ) return;

		var friends = new HashSet<long>();
		foreach ( var token in (friendSteamIds ?? "").Split( ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries ) )
		{
			if ( friends.Count >= MaxChosenPropShares ) break;
			if ( long.TryParse( token, out var id ) && id != 0 && id != PlayerData.SteamId )
				friends.Add( id );
		}

		PropSharingSystem.Current?.SetFriends( PlayerData, share, friends );
	}
}
