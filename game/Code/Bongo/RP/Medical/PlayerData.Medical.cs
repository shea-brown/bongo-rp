/// <summary>
/// bongo.game: first-aid kits carried (docs/jobs-medic-downed.md, section 10). There's no inventory yet, so a kit
/// is a count on PlayerData, bought from the M menu's Supplies tab and used up by a revive (DownedSystem). Like
/// bought weapons, kits are lost on death and not saved between sessions. They move into the inventory once it
/// exists (docs/inventory-and-phone.md).
/// </summary>
public sealed partial class PlayerData
{
	public const int MaxFirstAidKits = 3;

	[Sync( SyncFlags.FromHost )] public int FirstAidKits { get; private set; }

	/// <summary>Host: adds kits up to <see cref="MaxFirstAidKits"/>. Returns false when they're full.</summary>
	public bool GiveFirstAidKit( int count = 1 )
	{
		if ( !Networking.IsHost || count <= 0 || FirstAidKits >= MaxFirstAidKits )
			return false;

		FirstAidKits = Math.Min( MaxFirstAidKits, FirstAidKits + count );
		return true;
	}

	/// <summary>Host: uses one kit. False when they have none.</summary>
	public bool TryUseFirstAidKit()
	{
		if ( !Networking.IsHost || FirstAidKits <= 0 )
			return false;

		FirstAidKits--;
		return true;
	}

	/// <summary>Host: on death.</summary>
	internal void ClearFirstAidKits()
	{
		if ( Networking.IsHost )
			FirstAidKits = 0;
	}
}
