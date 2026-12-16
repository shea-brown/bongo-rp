using System.Text.Json;
using Sandbox.UI;

/// <summary>
/// bongo.game inventory core (docs/inventory-and-phone.md, "Built: core slice"): 24 pocket slots and the
/// remembered hotbar places, on PlayerData so they outlive the body (as money does). The host owns them; every
/// change is a host RPC checked against the caller, and the result goes to the owner alone as a snapshot
/// (an [Rpc.Owner] call, not [Sync], so nobody else sees what's in your pockets). Saved in the player's file
/// (<see cref="RpSaveData.Inventory"/>) on every change.
///
/// We (2026-12-09): "Any gun can be taken in and out of inventory. Inventory is a way to persist it. Every job
/// gets their stock loadout, but any weapons equipped can be lost upon death. Weapons kept in the inventory are
/// to keep a stock; they're not lost on death."
/// </summary>
public sealed partial class PlayerData
{
	public const int PocketSlots = 24;

	/// <summary>Remembered hotbar places kept per player, most recent first; the oldest go first.</summary>
	public const int MaxHotbarPlaces = 40;

	// ---- host: the truth ----

	readonly PocketItem[] _pockets = new PocketItem[PocketSlots];
	readonly List<HotbarPlace> _hotbarPlaces = new();

	// ---- owner: the last snapshot from the host ----

	readonly PocketItem[] _ownPockets = new PocketItem[PocketSlots];
	readonly List<HotbarPlace> _ownHotbarPlaces = new();

	/// <summary>Owner: counts snapshots received, so UI can tell when to redraw.</summary>
	public int InventoryVersion { get; private set; }

	/// <summary>Owner: true once the host has sent the pockets at least once.</summary>
	public bool HasInventorySnapshot { get; private set; }

	/// <summary>Owner: the pocket in this slot as the host last reported it, or null.</summary>
	public PocketItem GetOwnPocket( int slot ) => slot >= 0 && slot < PocketSlots ? _ownPockets[slot] : null;

	/// <summary>Owner: the remembered hotbar places as the host last reported them.</summary>
	public IReadOnlyList<HotbarPlace> OwnHotbarPlaces => _ownHotbarPlaces;

	/// <summary>Owner: how many pocket slots are filled.</summary>
	public int OwnPocketCount => _ownPockets.Count( x => x is not null );

	// ---- host queries ----

	/// <summary>Host: the pocket in this slot, or null.</summary>
	public PocketItem GetPocket( int slot ) => slot >= 0 && slot < PocketSlots ? _pockets[slot] : null;

	/// <summary>Host: the first empty pocket slot, or -1 when they're full.</summary>
	public int FirstFreePocket()
	{
		for ( var i = 0; i < PocketSlots; i++ )
			if ( _pockets[i] is null ) return i;

		return -1;
	}

	/// <summary>Host: where this item goes when it enters the hotbar, or -1 for its own preferred bucket.</summary>
	public int HotbarBucketFor( string id )
	{
		if ( string.IsNullOrWhiteSpace( id ) ) return -1;
		return _hotbarPlaces.FirstOrDefault( x => string.Equals( x.Id, id, StringComparison.OrdinalIgnoreCase ) )?.Bucket ?? -1;
	}

	/// <summary>
	/// Host: puts items into the pockets, filling stacks first. Returns how many didn't fit. For whatever gives
	/// items later (shops, food); the core slice only stows weapons.
	/// </summary>
	public int AddToPockets( string id, int count, bool contraband = false )
	{
		if ( !Networking.IsHost || ItemCatalog.Get( id ) is null || count <= 0 ) return count;

		var stack = ItemCatalog.StackSizeOf( id );
		for ( var i = 0; i < PocketSlots && count > 0; i++ )
		{
			var pocket = _pockets[i];
			if ( pocket is null || pocket.Contraband != contraband || !string.Equals( pocket.Id, id, StringComparison.OrdinalIgnoreCase ) )
				continue;

			var room = stack - pocket.Count;
			if ( room <= 0 ) continue;

			var moved = Math.Min( room, count );
			pocket.Count += moved;
			count -= moved;
		}

		for ( var i = 0; i < PocketSlots && count > 0; i++ )
		{
			if ( _pockets[i] is not null ) continue;

			var moved = Math.Min( stack, count );
			_pockets[i] = new PocketItem { Slot = i, Id = id, Count = moved, Contraband = contraband };
			count -= moved;
		}

		InventoryChanged();
		return count;
	}

	// ---- requests from the owner ----

	[Rpc.Host]
	public void RequestInventorySnapshot()
	{
		if ( Rpc.Caller != Network.Owner ) return;
		PushInventory();
	}

	/// <summary>Put a hotbar weapon in a pocket (-1: the first free one).</summary>
	[Rpc.Host]
	public void RequestStowWeapon( BaseCombatWeapon weapon, int pocketSlot )
	{
		if ( Rpc.Caller != Network.Owner ) return;
		Refuse( StowWeapon( weapon, pocketSlot ) );
	}

	/// <summary>Take a pocketed weapon out to the hotbar (-1: its remembered bucket, else its own).</summary>
	[Rpc.Host]
	public void RequestTakeOut( int pocketSlot, int bucket )
	{
		if ( Rpc.Caller != Network.Owner ) return;
		Refuse( TakeOut( pocketSlot, bucket, drop: false ) );
	}

	/// <summary>Move, merge or swap two pocket slots.</summary>
	[Rpc.Host]
	public void RequestMovePocket( int from, int to )
	{
		if ( Rpc.Caller != Network.Owner ) return;
		Refuse( MovePocket( from, to ) );
	}

	/// <summary>Move a hotbar weapon to another bucket, and remember that place for it.</summary>
	[Rpc.Host]
	public void RequestMoveToBucket( BaseCombatWeapon weapon, int bucket )
	{
		if ( Rpc.Caller != Network.Owner ) return;
		Refuse( MoveToBucket( weapon, bucket ) );
	}

	/// <summary>Drop a pocket item into the world in front of you: a gun as itself, anything else (the whole stack) in a bag.</summary>
	[Rpc.Host]
	public void RequestDropPocket( int pocketSlot )
	{
		if ( Rpc.Caller != Network.Owner ) return;
		Refuse( DropItems( pocketSlot, int.MaxValue ) );
	}

	/// <summary>Drop a hotbar weapon into the world, like G.</summary>
	[Rpc.Host]
	public void RequestDropHotbar( BaseCombatWeapon weapon )
	{
		if ( Rpc.Caller != Network.Owner ) return;
		Refuse( DropHotbar( weapon ) );
	}

	/// <summary>Forget every remembered place and put the hotbar back the way Sandbox arranges it.</summary>
	[Rpc.Host]
	public void RequestResetHotbarLayout()
	{
		if ( Rpc.Caller != Network.Owner ) return;

		_hotbarPlaces.Clear();

		if ( Player?.GetComponent<PlayerInventory>() is { } inventory )
		{
			foreach ( var weapon in inventory.Weapons )
				weapon.Slot = Math.Clamp( weapon.PreferredSlot, 0, Math.Max( 0, inventory.MaxSlots - 1 ) );
		}

		InventoryChanged();
	}

	void Refuse( string reason )
	{
		if ( string.IsNullOrEmpty( reason ) || Network.Owner is null ) return;

		Notices.SendNotice( Network.Owner, "block", Color.Red, reason, 3 );
		// the client may have drawn the move already
		PushInventory();
	}

	// ---- host operations; each returns null when done, else why not ----

	bool TryGetLiveInventory( out Player player, out PlayerInventory inventory, out string reason )
	{
		player = Player;
		inventory = player?.GetComponent<PlayerInventory>();
		reason = null;

		if ( !player.IsValid() || !inventory.IsValid() || player.Health <= 0 )
		{
			reason = "You need to be alive for that.";
			return false;
		}

		if ( player.IsDowned )
		{
			reason = "Not while you're down.";
			return false;
		}

		return true;
	}

	internal string StowWeapon( BaseCombatWeapon weapon, int pocketSlot )
	{
		if ( !Networking.IsHost ) return null;
		if ( !TryGetLiveInventory( out var player, out var inventory, out var reason ) ) return reason;
		if ( !weapon.IsValid() || weapon.Inventory != inventory ) return null;

		var id = ItemCatalog.IdOf( weapon );
		if ( string.IsNullOrEmpty( id ) || ItemCatalog.Get( id ) is null )
			return "That can't go in your pockets.";

		if ( InventoryRules.IsStock( player, id ) )
			return "Job gear stays on your hotbar.";

		if ( pocketSlot < 0 || pocketSlot >= PocketSlots || _pockets[pocketSlot] is not null )
			pocketSlot = FirstFreePocket();

		if ( pocketSlot < 0 )
			return "Your pockets are full.";

		var record = new PocketItem
		{
			Slot = pocketSlot,
			Id = id,
			Count = 1,
			Clip1 = weapon.UsesPrimaryClip ? weapon.Clip1 : -1,
			Clip2 = weapon.UsesSecondaryClip ? weapon.Clip2 : -1,
		};

		// The engine removes and destroys it; the remove event can refuse, which leaves it on the hotbar.
		inventory.Remove( weapon );
		if ( inventory.Weapons.Contains( weapon ) )
			return "You can't put that away right now.";

		_pockets[pocketSlot] = record;
		InventoryChanged();
		return null;
	}

	/// <summary>Host: a pocketed weapon back onto the hotbar, or (with <paramref name="drop"/>) out into the world.</summary>
	internal string TakeOut( int pocketSlot, int bucket, bool drop )
	{
		if ( !Networking.IsHost ) return null;

		var record = GetPocket( pocketSlot );
		if ( record is null ) return null;

		var definition = ItemCatalog.Get( record.Id );
		if ( definition?.Kind != ItemKind.Weapon )
			return drop ? "That can't be dropped yet." : "That can't go on the hotbar.";

		if ( !TryGetLiveInventory( out var player, out var inventory, out var reason ) ) return reason;

		if ( IsJailed )
			return "Not in jail.";

		// The engine allows one of each weapon: a second one would be eaten as an ammo donation.
		if ( inventory.Weapons.Any( x => string.Equals( ItemCatalog.IdOf( x ), record.Id, StringComparison.OrdinalIgnoreCase ) ) )
			return drop
				? $"You're holding a {definition.Title} already. Put it away or drop it with G first."
				: $"You already carry a {definition.Title}. Put it away first.";

		if ( bucket < 0 || bucket >= inventory.MaxSlots )
			bucket = HotbarBucketFor( record.Id );

		if ( bucket >= inventory.MaxSlots )
			bucket = -1;

		var weapon = SpawnIntoHotbar( inventory, record, bucket );
		if ( !weapon.IsValid() )
			return drop ? "You can't drop that right now." : "You can't take that out right now.";

		_pockets[pocketSlot] = null;

		if ( drop )
		{
			inventory.Drop( weapon );
			if ( inventory.Weapons.Contains( weapon ) )
			{
				InventoryChanged();
				return "Couldn't drop it, so it's on your hotbar.";
			}
		}
		else
		{
			if ( bucket >= 0 )
				RememberHotbarPlace( record.Id, bucket );

			inventory.SwitchWeapon( weapon );
		}

		InventoryChanged();
		return null;
	}

	/// <summary>
	/// Host: gives the weapon back as a live object with its magazines. A fresh weapon fills its magazine and, if the
	/// pool for its ammo is empty, seeds the pool with its starting ammo (BaseCombatWeapon.OnAdded, read from the
	/// engine's IL 2026-12-10); the pools are put back so stowing and taking out again isn't free ammo.
	/// </summary>
	static BaseCombatWeapon SpawnIntoHotbar( PlayerInventory inventory, PocketItem record, int bucket )
	{
		var definition = ItemCatalog.Get( record.Id );
		var ammo1 = definition?.AmmoType;
		var ammo2 = definition?.SecondaryAmmoType;
		var before1 = ammo1 is not null ? inventory.GetAmmo( ammo1 ) : 0;
		var before2 = ammo2 is not null ? inventory.GetAmmo( ammo2 ) : 0;

		var added = inventory.Pickup( record.Id, bucket, false );

		if ( ammo2 is not null ) inventory.SetAmmo( ammo2, before2 );
		if ( ammo1 is not null ) inventory.SetAmmo( ammo1, before1 );

		if ( !added ) return null;

		var weapon = inventory.Weapons.FirstOrDefault( x => string.Equals( ItemCatalog.IdOf( x ), record.Id, StringComparison.OrdinalIgnoreCase ) );
		if ( !weapon.IsValid() ) return null;

		if ( record.Clip1 >= 0 && weapon.UsesPrimaryClip )
			weapon.Clip1 = Math.Clamp( record.Clip1, 0, Math.Max( 0, weapon.PrimaryClipSize ) );

		if ( record.Clip2 >= 0 && weapon.UsesSecondaryClip )
			weapon.Clip2 = Math.Clamp( record.Clip2, 0, Math.Max( 0, weapon.SecondaryClipSize ) );

		return weapon;
	}

	internal string MovePocket( int from, int to )
	{
		if ( !Networking.IsHost || from == to ) return null;
		if ( from < 0 || from >= PocketSlots || to < 0 || to >= PocketSlots ) return null;

		var source = _pockets[from];
		if ( source is null ) return null;

		var target = _pockets[to];

		// same item, room in the stack: merge
		if ( target is not null && target.Contraband == source.Contraband
			&& string.Equals( target.Id, source.Id, StringComparison.OrdinalIgnoreCase ) )
		{
			var room = ItemCatalog.StackSizeOf( target.Id ) - target.Count;
			if ( room > 0 )
			{
				var moved = Math.Min( room, source.Count );
				target.Count += moved;
				source.Count -= moved;
				if ( source.Count <= 0 ) _pockets[from] = null;

				InventoryChanged();
				return null;
			}
		}

		_pockets[to] = source;
		_pockets[from] = target;
		source.Slot = to;
		if ( target is not null ) target.Slot = from;

		InventoryChanged();
		return null;
	}

	internal string MoveToBucket( BaseCombatWeapon weapon, int bucket )
	{
		if ( !Networking.IsHost ) return null;

		var inventory = Player?.GetComponent<PlayerInventory>();
		if ( !inventory.IsValid() || !weapon.IsValid() || weapon.Inventory != inventory ) return null;
		if ( bucket < 0 || bucket >= inventory.MaxSlots ) return null;

		var id = ItemCatalog.IdOf( weapon );
		if ( string.IsNullOrEmpty( id ) ) return "That one can't be moved.";

		RememberHotbarPlace( id, bucket );
		weapon.Slot = bucket;

		InventoryChanged();
		return null;
	}

	internal string DropHotbar( BaseCombatWeapon weapon )
	{
		if ( !Networking.IsHost ) return null;
		if ( !TryGetLiveInventory( out var player, out var inventory, out var reason ) ) return reason;
		if ( !weapon.IsValid() || weapon.Inventory != inventory ) return null;

		if ( InventoryRules.IsStock( player, ItemCatalog.IdOf( weapon ) ) )
			return "Job gear can't be dropped.";

		inventory.Drop( weapon );
		return null;
	}

	/// <summary>Host: puts this item's remembered place first, replacing any older one for it.</summary>
	void RememberHotbarPlace( string id, int bucket )
	{
		if ( string.IsNullOrWhiteSpace( id ) ) return;

		_hotbarPlaces.RemoveAll( x => string.Equals( x.Id, id, StringComparison.OrdinalIgnoreCase ) );
		_hotbarPlaces.Insert( 0, new HotbarPlace { Id = id, Bucket = bucket } );

		if ( _hotbarPlaces.Count > MaxHotbarPlaces )
			_hotbarPlaces.RemoveRange( MaxHotbarPlaces, _hotbarPlaces.Count - MaxHotbarPlaces );
	}

	/// <summary>Host: moves every weapon that has a remembered place into it. Returns whether anything moved.</summary>
	internal bool ApplyHotbarLayout( PlayerInventory inventory )
	{
		if ( !Networking.IsHost || !inventory.IsValid() || _hotbarPlaces.Count == 0 ) return false;

		var moved = false;
		foreach ( var weapon in inventory.Weapons )
		{
			var bucket = HotbarBucketFor( ItemCatalog.IdOf( weapon ) );
			if ( bucket < 0 || bucket >= inventory.MaxSlots || weapon.Slot == bucket ) continue;

			weapon.Slot = bucket;
			moved = true;
		}

		return moved;
	}

	/// <summary>Host, on death: takes the contraband out of the pockets (it drops with the body). Returns what was taken.</summary>
	internal List<PocketItem> TakeContraband()
	{
		var taken = new List<PocketItem>();
		if ( !Networking.IsHost ) return taken;

		for ( var i = 0; i < PocketSlots; i++ )
		{
			if ( _pockets[i] is not { Contraband: true } pocket ) continue;

			taken.Add( pocket );
			_pockets[i] = null;
		}

		if ( taken.Count > 0 )
			InventoryChanged();

		return taken;
	}

	// ---- snapshots and saving ----

	void InventoryChanged()
	{
		PushInventory();
		SaveRoleplayData();
	}

	/// <summary>Host: sends the owner their pockets and hotbar places.</summary>
	internal void PushInventory()
	{
		if ( !Networking.IsHost || Network.Owner is null ) return;

		var snapshot = new InventorySnapshot
		{
			Pockets = _pockets.Where( x => x is not null ).Select( x => x.Copy() ).ToList(),
			Hotbar = _hotbarPlaces.Select( x => new HotbarPlace { Id = x.Id, Bucket = x.Bucket } ).ToList(),
		};

		ReceiveInventorySnapshot( JsonSerializer.Serialize( snapshot ) );
	}

	[Rpc.Owner( NetFlags.HostOnly )]
	void ReceiveInventorySnapshot( string json )
	{
		InventorySnapshot snapshot;
		try
		{
			snapshot = JsonSerializer.Deserialize<InventorySnapshot>( json );
		}
		catch ( Exception ex )
		{
			Log.Warning( ex, "[RP] Bad inventory snapshot." );
			return;
		}

		Array.Clear( _ownPockets );
		foreach ( var pocket in snapshot?.Pockets ?? [] )
		{
			if ( pocket is not null && pocket.Slot >= 0 && pocket.Slot < PocketSlots )
				_ownPockets[pocket.Slot] = pocket;
		}

		_ownHotbarPlaces.Clear();
		_ownHotbarPlaces.AddRange( snapshot?.Hotbar ?? [] );

		HasInventorySnapshot = true;
		InventoryVersion++;
	}

	/// <summary>Host, from SaveRoleplayData: the pockets and hotbar places into the save file.</summary>
	void WriteInventoryState( RpSaveData data )
	{
		data.Inventory = new RpInventorySave
		{
			Pockets = _pockets.Where( x => x is not null ).Select( x => x.Copy() ).ToList(),
			Hotbar = _hotbarPlaces.Select( x => new HotbarPlace { Id = x.Id, Bucket = x.Bucket } ).ToList(),
		};
	}

	/// <summary>
	/// Host, from LoadRoleplayData. A file from before the inventory has no <see cref="RpSaveData.Inventory"/> and
	/// starts empty. Unknown ids are kept (a prefab missing on this build shouldn't delete someone's gun).
	/// </summary>
	void RestoreInventoryState( RpSaveData data )
	{
		Array.Clear( _pockets );
		_hotbarPlaces.Clear();

		var saved = data?.Inventory;
		if ( saved is null ) return;

		foreach ( var pocket in saved.Pockets ?? [] )
		{
			if ( pocket is null || string.IsNullOrWhiteSpace( pocket.Id ) || pocket.Count <= 0 ) continue;
			if ( pocket.Slot < 0 || pocket.Slot >= PocketSlots || _pockets[pocket.Slot] is not null ) continue;

			// food isn't kept between sessions (docs/jobs-cook-and-shops.md, section 8: cheap, and saving it invites hoarding)
			if ( FoodCatalog.IsFood( pocket.Id ) ) continue;

			_pockets[pocket.Slot] = pocket.Copy();
		}

		foreach ( var place in saved.Hotbar ?? [] )
		{
			if ( place is null || string.IsNullOrWhiteSpace( place.Id ) || place.Bucket < 0 ) continue;
			if ( _hotbarPlaces.Count >= MaxHotbarPlaces ) break;
			if ( _hotbarPlaces.Any( x => string.Equals( x.Id, place.Id, StringComparison.OrdinalIgnoreCase ) ) ) continue;

			_hotbarPlaces.Add( new HotbarPlace { Id = place.Id, Bucket = place.Bucket } );
		}
	}
}
