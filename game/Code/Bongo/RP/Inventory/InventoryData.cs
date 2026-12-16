/// <summary>
/// One filled pocket slot: plain data on the host, not a GameObject. A stowed weapon keeps its magazines here;
/// its reserve ammo stays in the engine's pool on the player either way.
/// </summary>
public sealed class PocketItem
{
	/// <summary>0 to <see cref="PlayerData.PocketSlots"/> - 1.</summary>
	public int Slot { get; set; }

	/// <summary>An <see cref="ItemCatalog"/> id: a weapon's prefab path, or a registered item id.</summary>
	public string Id { get; set; }

	public int Count { get; set; } = 1;

	/// <summary>A stowed weapon's primary and secondary magazine, or -1 for "full / not used".</summary>
	public int Clip1 { get; set; } = -1;
	public int Clip2 { get; set; } = -1;

	/// <summary>
	/// Stolen goods not yet fenced, or anything illegal (drugs, <see cref="ItemDefinition.Illegal"/>): dropped from the
	/// pockets on death (2026-12-09) and seized on arrest (<see cref="Contraband"/>).
	/// </summary>
	public bool Contraband { get; set; }

	public PocketItem Copy() => new() { Slot = Slot, Id = Id, Count = Count, Clip1 = Clip1, Clip2 = Clip2, Contraband = Contraband };
}

/// <summary>A remembered hotbar place: where an item goes whenever it enters the hotbar (bucket 0 is key 1).</summary>
public sealed class HotbarPlace
{
	public string Id { get; set; }
	public int Bucket { get; set; }
}

/// <summary>
/// The inventory's part of a player's save file (<see cref="RpSaveData.Inventory"/>). Its own type so the save
/// file gains one optional field: older files don't have it and read as empty, and the file version stays the
/// same (a version change would drop every save, money included).
/// </summary>
public sealed class RpInventorySave
{
	public List<PocketItem> Pockets { get; set; } = new();
	public List<HotbarPlace> Hotbar { get; set; } = new();
}

/// <summary>What the host sends the owner after every change: the pockets and the remembered hotbar places.</summary>
public sealed class InventorySnapshot
{
	public List<PocketItem> Pockets { get; set; } = new();
	public List<HotbarPlace> Hotbar { get; set; } = new();
}
