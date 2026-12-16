/// <summary>
/// Which hotbar weapons are a job's stock loadout. Stock gear comes back on every spawn, so it can't be stowed
/// (or every death would add a free gun to the pockets), isn't dropped on death and can't be dropped from the
/// I screen. Runs on the host and on the owner (the job is synced, the loadout lists are on the player prefab).
/// </summary>
public static class InventoryRules
{
	/// <summary>How far away the player you look at can be for the I screen's Give (the host allows half as much again).</summary>
	[Title( "Inventory: Give Reach" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 330 ), Range( 50, 500 ), Step( 10 )]
	[ConVar( "bongo.inventory.give_reach", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Units: how close the player you look at must be to give them an item from the inventory (I, right-click, Give)." )]
	public static float GiveReach { get; set; } = 200f;

	/// <summary>How long a bag dropped from the I screen (food, seeds, anything that isn't a gun) lies there.</summary>
	[Title( "Inventory: Dropped Bag Lifetime" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 331 ), Range( 10, 1800 ), Step( 10 )]
	[ConVar( "bongo.inventory.dropped_bag_seconds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds a bag of items dropped from the inventory lies on the ground before it's cleared away." )]
	public static float DroppedBagSeconds { get; set; } = 300f;

	public static bool IsStock( Player player, string id )
	{
		if ( string.IsNullOrWhiteSpace( id ) ) return true;

		if ( string.Equals( id, RoleplaySystem.KeysPrefab, StringComparison.OrdinalIgnoreCase ) )
			return true;

		var job = player?.CurrentJob;
		if ( job?.StartingItems is { } jobItems && jobItems.Any( x => string.Equals( x, id, StringComparison.OrdinalIgnoreCase ) ) )
			return true;

		// Sandbox's own starters (crowbar, physgun, toolgun, camera), from the player prefab; not its USP, which only the
		// jobs that list it start with (2026-12-14), so anyone else's USP was bought and counts as theirs
		if ( string.Equals( id, RoleplaySystem.StarterPistolPrefab, StringComparison.OrdinalIgnoreCase ) )
			return false;
		var inventory = player?.GetComponent<PlayerInventory>();
		if ( inventory?.StartingItems is { } starters && starters.Any( x => string.Equals( ItemCatalog.IdOfPrefab( x ), id, StringComparison.OrdinalIgnoreCase ) ) )
			return true;

		return false;
	}

	public static bool IsStock( Player player, BaseCombatWeapon weapon ) => IsStock( player, ItemCatalog.IdOf( weapon ) );
}
