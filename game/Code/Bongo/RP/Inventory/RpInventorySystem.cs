/// <summary>
/// bongo.game inventory core, host side (docs/inventory-and-phone.md, "Built: core slice"):
/// <list type="bullet">
/// <item>Hotbar layout: a weapon with a remembered place is moved into it whenever it enters the hotbar (spawn,
/// job change, purchase, pickup, taking it out of a pocket). The engine's <c>BaseInventoryItem.Slot</c> is synced
/// and settable, so this is one assignment on the host; no Facepunch file changes.</item>
/// <item>Death: every equipped gun that isn't stock job gear drops where you die, and so do contraband pockets
/// (2026-12-09). Death drops are cleared after <see cref="DeathDropLifetime"/> unless someone takes them.
/// The pockets are otherwise safe. Stock gear is destroyed with the body as before and given back on spawn.</item>
/// </list>
/// </summary>
public sealed class RpInventorySystem : GameObjectSystem<RpInventorySystem>, Global.IPlayerEvents, Component.IDamageable.IEvents
{
	/// <summary>Seconds a gun dropped on death lies there before it's cleared away.</summary>
	public const float DeathDropLifetime = 300f;

	const string DeathDropTag = "bongo_deathdrop";

	readonly List<BaseCombatWeapon> _entered = new();
	RealTimeSince _sinceSweep;

	public RpInventorySystem( Scene scene ) : base( scene )
	{
		if ( scene.IsEditor )
			return;

		Listen( Stage.StartUpdate, 20, Tick, "RpInventorySystem" );
	}

	void Tick()
	{
		if ( !Networking.IsHost ) return;

		// weapons that entered a hotbar last frame (the pickup event runs before the engine assigns the slot)
		if ( _entered.Count > 0 )
		{
			foreach ( var weapon in _entered )
			{
				if ( weapon.IsValid() && weapon.Inventory is PlayerInventory inventory )
					inventory.Player?.PlayerData?.ApplyHotbarLayout( inventory );
			}

			_entered.Clear();
		}

		// and a slow sweep for anything that got in some other way
		if ( _sinceSweep < 0.5f ) return;
		_sinceSweep = 0;

		foreach ( var inventory in Scene.GetAllComponents<PlayerInventory>() )
		{
			if ( inventory.IsValid() )
				inventory.Player?.PlayerData?.ApplyHotbarLayout( inventory );
		}
	}

	void Global.IPlayerEvents.OnPlayerPickup( PlayerPickupEvent e )
	{
		if ( !Networking.IsHost || e.Cancelled || !e.Weapon.IsValid() ) return;

		e.Weapon.GameObject.Tags.Remove( DeathDropTag );
		_entered.Add( e.Weapon );
	}

	void Component.IDamageable.IEvents.OnDied( Component.IDamageable.DeathEvent e )
	{
		if ( !Networking.IsHost || !e.Victim.IsValid() ) return;

		var player = e.Victim.GetComponent<Player>();
		if ( !player.IsValid() ) return;

		DropOnDeath( player );
	}

	/// <summary>
	/// Host: runs inside Player.Kill, after the forced holster and before the body is destroyed, so the weapons are
	/// still in the inventory and go through the engine's own drop (thrown from the body, kept magazines).
	/// </summary>
	static void DropOnDeath( Player player )
	{
		var inventory = player.GetComponent<PlayerInventory>();
		var origin = player.WorldPosition + Vector3.Up * 40f;
		var owner = player.Network.Owner;
		var count = 0;

		if ( inventory.IsValid() )
		{
			foreach ( var weapon in inventory.Weapons.ToList() )
			{
				if ( !weapon.IsValid() || InventoryRules.IsStock( player, weapon ) ) continue;

				inventory.Drop( weapon );
				if ( !weapon.IsValid() || inventory.Weapons.Contains( weapon ) ) continue;

				weapon.WorldPosition = Scatter( origin, count++ );
				MarkDeathDrop( weapon );
			}
		}

		var data = player.PlayerData;
		if ( !data.IsValid() ) return;

		var contraband = data.TakeContraband();

		// drugs and other non-weapon contraband go in one bag at the body (Drugs/ContrabandStash.cs)
		if ( ContrabandStash.Drop( contraband, Scatter( origin, count ) ).IsValid() )
			count++;

		foreach ( var pocket in contraband )
		{
			// a stolen gun drops as itself
			var weapon = SpawnWorldWeapon( pocket, Scatter( origin, count ), owner );
			if ( !weapon.IsValid() ) continue;

			count++;
			MarkDeathDrop( weapon );
		}
	}

	static Vector3 Scatter( Vector3 origin, int index )
	{
		if ( index == 0 ) return origin;

		var angle = index * 2.4f;
		return origin + new Vector3( MathF.Cos( angle ), MathF.Sin( angle ), 0f ) * 14f;
	}

	static void MarkDeathDrop( BaseCombatWeapon weapon )
	{
		weapon.GameObject.Tags.Add( DeathDropTag );
		weapon.Invoke( DeathDropLifetime, () =>
		{
			if ( !weapon.IsValid() || weapon.Inventory.IsValid() || !weapon.GameObject.Tags.Has( DeathDropTag ) ) return;
			weapon.GameObject.Destroy();
		} );
	}

	/// <summary>Host: a pocket weapon as a live pickup in the world, the way the spawn menu places one.</summary>
	internal static BaseCombatWeapon SpawnWorldWeapon( PocketItem record, Vector3 position, Connection owner )
	{
		if ( record is null || !ItemCatalog.IsWeapon( record.Id ) ) return null;

		var go = GameObject.Clone( record.Id, new CloneConfig { Transform = new Transform( position ), StartEnabled = false } );
		if ( go is null ) return null;

		var weapon = go.GetComponent<BaseCombatWeapon>( true );
		if ( !weapon.IsValid() )
		{
			go.Destroy();
			return null;
		}

		// a weapon only fills a magazine that's below 0 when it's picked up, so this survives the pickup
		if ( record.Clip1 >= 0 && weapon.UsesPrimaryClip ) weapon.Clip1 = record.Clip1;
		if ( record.Clip2 >= 0 && weapon.UsesSecondaryClip ) weapon.Clip2 = record.Clip2;

		go.Tags.Add( "removable" );
		if ( weapon is not BaseSandboxWeapon )
			WeaponControls.Attach( weapon );

		Ownable.Set( go, owner );
		go.NetworkSpawn( true, null );

		if ( weapon is BaseSandboxWeapon sandboxWeapon )
			sandboxWeapon.DropIntoWorld( position, Vector3.Up * 50f, owner );

		return weapon;
	}
}
