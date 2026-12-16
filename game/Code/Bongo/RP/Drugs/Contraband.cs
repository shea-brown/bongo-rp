using Sandbox.UI;

/// <summary>One kind of contraband a player carries, totalled over their pocket stacks (<see cref="Contraband.Of"/>).</summary>
/// <param name="Id">The <see cref="ItemCatalog"/> id (<see cref="DrugCatalog.Weed"/>, a weapon prefab path, ...).</param>
/// <param name="Title">What to call it in a list ("Weed", "M4A1").</param>
/// <param name="Count">How many, all stacks together.</param>
/// <param name="Illegal">Illegal to carry at all (drugs, <see cref="ItemDefinition.Illegal"/>).</param>
/// <param name="Stolen">Flagged stolen in the pockets and not illegal by kind (stolen goods, a stolen gun).</param>
/// <param name="StreetValue">What the drug buyer would pay for all of it right now; 0 for what he doesn't buy.</param>
public sealed record ContrabandItem( string Id, string Title, int Count, bool Illegal, bool Stolen, int StreetValue );

/// <summary>
/// bongo.game: what contraband a player carries, and taking it off them (docs/crime-launch-plan.md, slice A; the
/// police search of slice D reads this). Contraband is any pocket flagged <see cref="PocketItem.Contraband"/> (stolen
/// goods) or holding an <see cref="ItemDefinition.Illegal"/> item (drugs). Hotbar weapons aren't contraband here: a
/// search lists those itself (the gun license decides whether they're legal).
///
/// Host only: the pockets live on the host. On arrest (<see cref="LawSystem.Jail"/>) everything is seized while
/// <see cref="SeizeOnArrest"/> is on.
/// </summary>
public static class Contraband
{
	[Title( "Contraband: Seized On Arrest" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 120 )]
	[ConVar( "bongo.drugs.seize_on_arrest", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Going to jail takes every drug and stolen item out of the player's pockets." )]
	public static bool SeizeOnArrest { get; set; } = true;

	/// <summary>Whether a pocket counts as contraband: flagged stolen, or an illegal item.</summary>
	public static bool IsContraband( PocketItem pocket ) =>
		pocket is not null && (pocket.Contraband || ItemCatalog.Get( pocket.Id )?.Illegal == true);

	/// <summary>Host: every kind of contraband in this player's pockets, with counts. Empty for a clean player (or off the host).</summary>
	public static List<ContrabandItem> Of( PlayerData data )
	{
		var list = new List<ContrabandItem>();
		if ( !Networking.IsHost || !data.IsValid() ) return list;

		foreach ( var group in data.HostPockets.Where( IsContraband ).GroupBy( x => x.Id, StringComparer.OrdinalIgnoreCase ) )
			list.Add( Describe( group.Key, group.Sum( x => x.Count ), group.Any( x => x.Contraband ) ) );

		return list.OrderByDescending( x => x.StreetValue ).ThenBy( x => x.Title ).ToList();
	}

	/// <summary>Host: whether this player carries anything that's contraband.</summary>
	public static bool Carries( PlayerData data ) => Networking.IsHost && data.IsValid() && data.HostPockets.Any( IsContraband );

	/// <summary>"12 Weed, 3 Meth" (or "nothing").</summary>
	public static string Summary( IEnumerable<ContrabandItem> items )
	{
		var parts = items?.Select( x => $"{x.Count} {x.Title}" ).ToList() ?? new();
		return parts.Count == 0 ? "nothing" : string.Join( ", ", parts );
	}

	/// <summary>
	/// Host: takes every piece of contraband out of the player's pockets and destroys it. Tells the player (and the
	/// officer, when <paramref name="by"/> is given) what was taken, and logs it. Returns what was taken; empty when
	/// they were clean. No reward: callers that pay a bounty decide it from the returned <see cref="ContrabandItem.StreetValue"/>.
	/// </summary>
	public static List<ContrabandItem> Seize( PlayerData data, PlayerData by = null, string why = null )
	{
		var taken = new List<ContrabandItem>();
		if ( !Networking.IsHost || !data.IsValid() ) return taken;

		var pockets = data.RemovePockets( IsContraband );
		if ( pockets.Count == 0 ) return taken;

		foreach ( var group in pockets.GroupBy( x => x.Id, StringComparer.OrdinalIgnoreCase ) )
			taken.Add( Describe( group.Key, group.Sum( x => x.Count ), group.Any( x => x.Contraband ) ) );

		var summary = Summary( taken );
		var reason = string.IsNullOrWhiteSpace( why ) ? "" : $" ({why})";
		Log.Info( $"[Crime] Contraband seized from {data.SteamId} {data.DisplayName}{(by.IsValid() ? $" by {by.SteamId} {by.DisplayName}" : "")}{reason}: {summary}" );

		if ( data.Network.Owner is { } owner )
			Notices.SendNotice( owner, "gavel", Color.Red, by.IsValid() ? $"{by.DisplayName} seized your contraband: {summary}." : $"Contraband seized: {summary}.", 5 );

		if ( by.IsValid() && by != data && by.Network.Owner is { } officer )
			Notices.SendNotice( officer, "inventory_2", Color.Green, $"Seized from {data.DisplayName}: {summary}.", 5 );

		return taken;
	}

	/// <summary>
	/// Host: puts items into the pockets with the right flag (illegal items go in as contraband). Returns how many
	/// didn't fit. What drug makers call to hand out product.
	/// </summary>
	public static int Give( PlayerData data, string id, int count )
	{
		if ( !Networking.IsHost || !data.IsValid() ) return count;
		return data.AddToPockets( id, count, ItemCatalog.Get( id )?.Illegal == true );
	}

	/// <summary>Host: whether <paramref name="count"/> of an item would fit, with the flag <see cref="Give"/> would use.</summary>
	public static bool CanGive( PlayerData data, string id, int count ) =>
		data.IsValid() && data.CanFitItem( id, count, ItemCatalog.Get( id )?.Illegal == true );

	static ContrabandItem Describe( string id, int count, bool flagged )
	{
		var illegal = ItemCatalog.Get( id )?.Illegal == true;
		return new ContrabandItem( id, ItemCatalog.TitleOf( id ), count, illegal, flagged && !illegal, DrugCatalog.BuyerPrice( id ) * count );
	}
}
