/// <summary>
/// bongo.game trade (docs/crime-launch-plan.md, "Built: E"): what shelves and shipment crates need from the pockets
/// (docs/inventory-and-phone.md, "Selling from a shop"). Host only; the pockets themselves are PlayerData.Inventory.cs.
/// </summary>
public sealed partial class PlayerData
{
	/// <summary>Host: how many of this item the pockets can still take (filling stacks, then empty slots).</summary>
	public int PocketRoomFor( string id, bool contraband = false )
	{
		if ( !Networking.IsHost || TradeRules.Item( id ) is null ) return 0;

		var stack = ItemCatalog.StackSizeOf( id );
		var room = 0;
		for ( var i = 0; i < PocketSlots; i++ )
		{
			var pocket = _pockets[i];
			if ( pocket is null )
			{
				room += stack;
				continue;
			}

			if ( pocket.Contraband == contraband && string.Equals( pocket.Id, id, StringComparison.OrdinalIgnoreCase ) )
				room += Math.Max( 0, stack - pocket.Count );
		}

		return room;
	}

	/// <summary>
	/// Host: takes up to <paramref name="count"/> out of one pocket slot and returns what was taken (null when the slot
	/// is empty). The caller puts it somewhere (a shelf) or gives it back with <see cref="AddToPockets"/>.
	/// </summary>
	internal PocketItem TakeFromPocket( int slot, int count )
	{
		if ( !Networking.IsHost || count <= 0 ) return null;

		var pocket = GetPocket( slot );
		if ( pocket is null ) return null;

		var taken = pocket.Copy();
		taken.Count = Math.Min( count, pocket.Count );

		pocket.Count -= taken.Count;
		if ( pocket.Count <= 0 ) _pockets[slot] = null;

		InventoryChanged();
		return taken;
	}
}
