using Sandbox.UI;

/// <summary>
/// bongo.game inventory actions behind the I screen's right-click menu (docs/inventory-and-phone.md, "Built: right-click
/// menu"; backlog 2026-12-13, "Right-click items in the inventory: drop, consume, equip"). Dropping anything that isn't a
/// weapon (food, drugs, seeds) puts it in a bag on the ground (<see cref="ContrabandStash"/>, which anyone takes with E);
/// giving moves an item, or a hotbar gun, into the pockets of the player you're looking at. Host-authoritative like the
/// rest of the pockets: every request is checked here and answered with a snapshot.
/// </summary>
public sealed partial class PlayerData
{
	// ---- requests from the owner ----

	/// <summary>Drop <paramref name="count"/> of a non-weapon pocket item in a bag in front of you (weapons: <see cref="RequestDropPocket"/>).</summary>
	[Rpc.Host]
	public void RequestDropItems( int pocketSlot, int count )
	{
		if ( Rpc.Caller != Network.Owner ) return;
		Refuse( DropItems( pocketSlot, count ) );
	}

	/// <summary>Give <paramref name="count"/> of a pocket item to the player on <paramref name="targetConnectionId"/>.</summary>
	[Rpc.Host]
	public void RequestGivePocket( int pocketSlot, int count, Guid targetConnectionId )
	{
		if ( Rpc.Caller != Network.Owner ) return;
		Refuse( GivePocket( pocketSlot, count, targetConnectionId ) );
	}

	/// <summary>Give a hotbar gun (not job gear) to the player on <paramref name="targetConnectionId"/>; it lands in their pockets.</summary>
	[Rpc.Host]
	public void RequestGiveHotbar( BaseCombatWeapon weapon, Guid targetConnectionId )
	{
		if ( Rpc.Caller != Network.Owner ) return;
		Refuse( GiveHotbar( weapon, targetConnectionId ) );
	}

	// ---- host operations; each returns null when done, else why not ----

	/// <summary>Host: a non-weapon pocket item out into the world, in a bag in front of the player.</summary>
	internal string DropItems( int pocketSlot, int count )
	{
		if ( !Networking.IsHost ) return null;

		var record = GetPocket( pocketSlot );
		if ( record is null ) return null;
		if ( ItemCatalog.IsWeapon( record.Id ) ) return TakeOut( pocketSlot, -1, drop: true );

		if ( !TryGetLiveInventory( out var player, out _, out var reason ) ) return reason;
		if ( IsJailed ) return "Not in jail.";

		count = Math.Clamp( count, 1, record.Count );
		var dropped = new PocketItem { Id = record.Id, Count = count, Contraband = record.Contraband };

		record.Count -= count;
		if ( record.Count <= 0 ) _pockets[pocketSlot] = null;

		var forward = player.EyeTransform.Rotation.Forward.WithZ( 0f ).Normal;
		var bag = ContrabandStash.Drop( [dropped], player.WorldPosition + forward * 36f + Vector3.Up * 30f, InventoryRules.DroppedBagSeconds );
		if ( !bag.IsValid() )
		{
			// put it back where it was
			AddToPockets( dropped.Id, dropped.Count, dropped.Contraband );
			return "You can't drop that right now.";
		}

		InventoryChanged();
		return null;
	}

	/// <summary>Host: the player on this connection when they can take something from us now, else null and why not.</summary>
	PlayerData GiveTarget( Guid targetConnectionId, Player giver, out string why )
	{
		why = null;
		var target = Player.FindForConnection( Connection.Find( targetConnectionId ) );

		if ( !target.IsValid() || target == giver || !target.PlayerData.IsValid() )
		{
			why = "Look at a player to give them something.";
			return null;
		}

		if ( target.Health <= 0 || target.IsDowned )
		{
			why = $"{target.RpName} can't take it right now.";
			return null;
		}

		// the reach the client used, with room for both of you moving
		if ( target.WorldPosition.Distance( giver.WorldPosition ) > InventoryRules.GiveReach * 1.5f )
		{
			why = $"Get closer to {target.RpName}.";
			return null;
		}

		return target.PlayerData;
	}

	internal string GivePocket( int pocketSlot, int count, Guid targetConnectionId )
	{
		if ( !Networking.IsHost ) return null;

		var record = GetPocket( pocketSlot );
		if ( record is null ) return null;

		if ( !TryGetLiveInventory( out var player, out _, out var reason ) ) return reason;
		if ( IsJailed ) return "Not in jail.";

		var target = GiveTarget( targetConnectionId, player, out var why );
		if ( target is null ) return why;

		var title = ItemCatalog.TitleOf( record.Id );

		if ( ItemCatalog.IsWeapon( record.Id ) )
		{
			// a gun keeps its magazine and its stolen flag
			var slot = target.FirstFreePocket();
			if ( slot < 0 ) return $"{target.DisplayName}'s pockets are full.";

			var moved = record.Copy();
			moved.Slot = slot;
			moved.Count = 1;
			_pockets[pocketSlot] = null;
			target._pockets[slot] = moved;

			InventoryChanged();
			target.InventoryChanged();
			ToldGiven( target, title, 1 );
			return null;
		}

		count = Math.Clamp( count, 1, record.Count );
		if ( !target.CanFitItem( record.Id, count, record.Contraband ) )
			return $"{target.DisplayName}'s pockets are full.";

		record.Count -= count;
		if ( record.Count <= 0 ) _pockets[pocketSlot] = null;

		var left = target.AddToPockets( record.Id, count, record.Contraband );
		if ( left > 0 )
			AddToPockets( record.Id, left, record.Contraband ); // can't happen after CanFitItem; never lose it

		InventoryChanged();
		ToldGiven( target, title, count - left );
		return null;
	}

	internal string GiveHotbar( BaseCombatWeapon weapon, Guid targetConnectionId )
	{
		if ( !Networking.IsHost ) return null;
		if ( !TryGetLiveInventory( out var player, out var inventory, out var reason ) ) return reason;
		if ( !weapon.IsValid() || weapon.Inventory != inventory ) return null;
		if ( IsJailed ) return "Not in jail.";

		var id = ItemCatalog.IdOf( weapon );
		if ( string.IsNullOrEmpty( id ) || ItemCatalog.Get( id ) is null ) return "That can't be given.";
		if ( InventoryRules.IsStock( player, id ) ) return "Job gear stays on your hotbar.";

		var target = GiveTarget( targetConnectionId, player, out var why );
		if ( target is null ) return why;

		var slot = target.FirstFreePocket();
		if ( slot < 0 ) return $"{target.DisplayName}'s pockets are full.";

		var record = new PocketItem
		{
			Slot = slot,
			Id = id,
			Count = 1,
			Clip1 = weapon.UsesPrimaryClip ? weapon.Clip1 : -1,
			Clip2 = weapon.UsesSecondaryClip ? weapon.Clip2 : -1,
		};

		var title = ItemCatalog.NameOf( weapon );

		// as with stowing: the engine removes and destroys it, and the remove event can refuse
		inventory.Remove( weapon );
		if ( inventory.Weapons.Contains( weapon ) )
			return "You can't give that away right now.";

		target._pockets[slot] = record;
		target.InventoryChanged();
		InventoryChanged();
		ToldGiven( target, title, 1 );
		return null;
	}

	void ToldGiven( PlayerData target, string title, int count )
	{
		var what = count > 1 ? $"{count} {title}" : title;
		Log.Info( $"[RP] {SteamId} {DisplayName} gave {what} to {target.SteamId} {target.DisplayName}" );

		if ( Network.Owner is { } me )
			Notices.SendNotice( me, "redeem", Color.Green, $"Gave {what} to {target.DisplayName}.", 3 );

		if ( target.Network.Owner is { } them )
			Notices.SendNotice( them, "redeem", Color.Green, $"{DisplayName} gave you {what}. It's in your pockets (I).", 4 );
	}
}
