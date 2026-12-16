/// <summary>
/// A seventh weapon slot for roleplay items (keys, lockpick, baton: PreferredSlot 6, key 7), so they don't
/// crowd Sandbox's slot 1 of tools (2026-12-03). Sandbox's player prefab sets six slots and is a
/// Facepunch asset, so the count is raised from code on every peer, for every inventory in the scene.
/// </summary>
public sealed class RpInventorySlots : GameObjectSystem<RpInventorySlots>
{
	public const int Slots = 7;

	RealTimeSince _sinceCheck;

	public RpInventorySlots( Scene scene ) : base( scene )
	{
		if ( scene.IsEditor )
			return;

		Listen( Stage.StartUpdate, 0, Tick, "RpInventorySlots" );
	}

	void Tick()
	{
		if ( _sinceCheck < 0.5f )
			return;

		_sinceCheck = 0;

		foreach ( var inventory in Scene.GetAllComponents<PlayerInventory>() )
		{
			if ( inventory.IsValid() && inventory.MaxSlots < Slots )
				inventory.MaxSlots = Slots;
		}
	}
}
