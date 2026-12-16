using Sandbox.UI;

/// <summary>
/// bongo.game drugs (docs/crime-launch-plan.md, "Built: A and B"): the pocket helpers drugs need on top of the
/// inventory core (Inventory/PlayerData.Inventory.cs owns the slots), and the owner's requests: sell to the drug buyer,
/// buy a drug job's gear. Host-authoritative like the rest of the pockets.
/// </summary>
public sealed partial class PlayerData
{
	// ---- requests from the owner ----

	/// <summary>Sell every bag of weed and meth to the drug buyer you're standing at (<see cref="DrugBuyerSystem.TrySell"/>).</summary>
	[Rpc.Host]
	public void RequestSellDrugs()
	{
		if ( Rpc.Caller != Network.Owner ) return;
		DrugBuyerSystem.Current?.TrySell( this );
	}

	/// <summary>Buy a line of a drug job's gear from the M menu's shop (<see cref="DrugCatalog.TryBuyGear"/>).</summary>
	[Rpc.Host]
	public void RequestBuyDrugGear( string id )
	{
		if ( Rpc.Caller != Network.Owner ) return;
		DrugCatalog.TryBuyGear( this, id );
	}

	// ---- host: pocket helpers (any non-weapon item) ----

	/// <summary>Host: the filled pockets themselves (not copies); for <see cref="Contraband"/>. Don't keep them.</summary>
	internal IEnumerable<PocketItem> HostPockets => _pockets.Where( x => x is not null );

	/// <summary>Host: how many of this item are in the pockets, every stack.</summary>
	internal int CountInPockets( string id )
	{
		if ( string.IsNullOrWhiteSpace( id ) ) return 0;

		var count = 0;
		foreach ( var pocket in _pockets )
			if ( pocket is not null && string.Equals( pocket.Id, id, StringComparison.OrdinalIgnoreCase ) ) count += pocket.Count;

		return count;
	}

	/// <summary>Host: removes up to <paramref name="count"/> of an item, smallest stacks first. Returns how many came out.</summary>
	internal int TakeFromPockets( string id, int count )
	{
		if ( !Networking.IsHost || string.IsNullOrWhiteSpace( id ) || count <= 0 ) return 0;

		var taken = 0;
		foreach ( var pocket in _pockets.Where( x => x is not null && string.Equals( x.Id, id, StringComparison.OrdinalIgnoreCase ) ).OrderBy( x => x.Count ).ToList() )
		{
			var moved = Math.Min( pocket.Count, count - taken );
			pocket.Count -= moved;
			taken += moved;
			if ( pocket.Count <= 0 ) _pockets[pocket.Slot] = null;
			if ( taken >= count ) break;
		}

		if ( taken > 0 )
			InventoryChanged();

		return taken;
	}

	/// <summary>Host: takes every pocket that matches out of the pockets. Returns them.</summary>
	internal List<PocketItem> RemovePockets( Func<PocketItem, bool> match )
	{
		var taken = new List<PocketItem>();
		if ( !Networking.IsHost || match is null ) return taken;

		for ( var i = 0; i < PocketSlots; i++ )
		{
			if ( _pockets[i] is not { } pocket || !match( pocket ) ) continue;

			taken.Add( pocket );
			_pockets[i] = null;
		}

		if ( taken.Count > 0 )
			InventoryChanged();

		return taken;
	}

	/// <summary>Host: whether <paramref name="count"/> of an item fit, counting only stacks with the same contraband flag.</summary>
	internal bool CanFitItem( string id, int count, bool contraband )
	{
		if ( ItemCatalog.Get( id ) is null || count <= 0 ) return false;

		var stack = ItemCatalog.StackSizeOf( id );
		var room = 0;
		for ( var i = 0; i < PocketSlots && room < count; i++ )
		{
			var pocket = _pockets[i];
			if ( pocket is null ) room += stack;
			else if ( pocket.Contraband == contraband && string.Equals( pocket.Id, id, StringComparison.OrdinalIgnoreCase ) ) room += Math.Max( 0, stack - pocket.Count );
		}

		return room >= count;
	}
}
