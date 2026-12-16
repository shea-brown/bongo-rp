using Sandbox.UI;

/// <summary>
/// bongo.game trade (docs/crime-launch-plan.md, "Built: E"; docs/jobs-crime-and-trade.md, 5.4): a gun dealer's
/// shipment, a crate of one weapon bought in the M shop's Trade section and placed in front of him. E takes one
/// weapon into your pockets (the hotbar if they're full). Only the owner may take from it, plus whoever he shares
/// props with (<c>bongo.shipment.shared_take</c>), or anyone once he opens it with Shift+E: our "spawn the crate
/// for a one-off deal". Drop it onto (or touch it to) one of his merchant shelves, or use the shelf's panel, and the
/// guns go onto a rung. It disappears empty. Built from code, no prefab: a networked physics prop with a stock crate
/// model.
/// </summary>
public sealed class GunShipment : Component, Component.IPressable, Component.ICollisionListener
{
	/// <summary>Crate models to try, best first (the engine's warehouse crate, the citizen crate, a dev box).</summary>
	static readonly string[] CrateModels =
	[
		"models/sbox/warehouse/woodencrates/woodencrate_01.vmdl",
		"models/citizen_props/crate01.vmdl",
		"models/dev/box.vmdl",
	];

	/// <summary>The weapon's prefab path (its item id).</summary>
	[Sync( SyncFlags.FromHost )] public string WeaponId { get; set; }
	[Sync( SyncFlags.FromHost )] public int Count { get; set; }
	[Sync( SyncFlags.FromHost )] public long OwnerSteamId { get; set; }
	[Sync( SyncFlags.FromHost )] public string OwnerName { get; set; }

	/// <summary>The owner opened it to anyone (Shift+E).</summary>
	[Sync( SyncFlags.FromHost )] public bool Open { get; set; }

	public string WeaponTitle => ItemCatalog.TitleOf( WeaponId );

	TextRenderer _label;
	RealTimeSince _sinceShelfTry = 10f;

	// ---- pressing ----

	static bool IsLocalOwner( long steamId ) => Connection.Local is { } local && (long)local.SteamId == steamId;

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e )
	{
		var what = $"{Count} × {WeaponTitle}";
		if ( IsLocalOwner( OwnerSteamId ) )
			return new IPressable.Tooltip( "Take one", "inventory_2", $"{what}. Shift+E: {(Open ? "lock it to you again" : "let anyone take")}. Drop it on your shelf to stock it." );

		return Open
			? new IPressable.Tooltip( "Take one", "inventory_2", $"{what}, from {OwnerName}" )
			: new IPressable.Tooltip( "Gun shipment", "inventory_2", $"{what}. {OwnerName}'s: only they can open it." );
	}

	bool IPressable.CanPress( IPressable.Event e ) => Count > 0;

	bool IPressable.Press( IPressable.Event e )
	{
		var player = e.Source.IsValid() ? e.Source.GameObject.Root.GetComponent<Player>() : null;
		if ( !player.IsValid() || player.IsProxy ) return true;

		if ( IsLocalOwner( OwnerSteamId ) && Input.Down( "run" ) )
			RequestToggleOpen();
		else
			RequestTake();

		return true;
	}

	// ---- host ----

	/// <summary>Host: whether this connection may take from the crate.</summary>
	public bool MayTake( Connection who )
	{
		if ( who is null ) return false;

		var id = (long)who.SteamId;
		return id == OwnerSteamId || Open || (TradeRules.ShipmentSharedTake && PropSharingSystem.SharesWith( OwnerSteamId, id ));
	}

	[Rpc.Host]
	void RequestTake()
	{
		var caller = Rpc.Caller;
		if ( GameObject.IsDestroyed || Count <= 0 || caller is null ) return;

		var player = TradeRules.CallerNear( caller, WorldPosition, TradeRules.ShelfReach );
		if ( !player.IsValid() ) return;

		if ( !MayTake( caller ) )
		{
			Notices.SendNotice( caller, "block", Color.Red, $"That's {OwnerName}'s shipment. Buy from their shelf.", 3 );
			return;
		}

		var data = player.PlayerData;
		var title = WeaponTitle;
		if ( data.PocketRoomFor( WeaponId ) > 0 )
		{
			data.AddToPockets( WeaponId, 1 );
		}
		else
		{
			var inventory = player.GetComponent<PlayerInventory>();
			var holding = inventory.IsValid() && inventory.Weapons.Any( x => string.Equals( ItemCatalog.IdOf( x ), WeaponId, StringComparison.OrdinalIgnoreCase ) );
			if ( !inventory.IsValid() || holding || !inventory.Pickup( WeaponId, false ) )
			{
				Notices.SendNotice( caller, "block", Color.Red, "Your pockets are full.", 3 );
				return;
			}
		}

		Notices.SendNotice( caller, "inventory_2", Color.Green, $"Took a {title} ({Count - 1} left).", 2 );
		TakeOut( 1 );
	}

	[Rpc.Host]
	void RequestToggleOpen()
	{
		var caller = Rpc.Caller;
		if ( caller is null || (long)caller.SteamId != OwnerSteamId ) return;

		Open = !Open;
		Notices.SendNotice( caller, Open ? "lock_open" : "lock", Color.White, Open ? "Anyone can take from this shipment now." : "Only you can take from this shipment again.", 3 );
	}

	/// <summary>Host: removes up to <paramref name="count"/> weapons; the crate goes when it's empty. Returns how many came out.</summary>
	public int TakeOut( int count )
	{
		if ( !Networking.IsHost || count <= 0 ) return 0;

		var taken = Math.Min( count, Count );
		Count -= taken;
		if ( Count <= 0 )
			GameObject.Destroy();

		return taken;
	}

	/// <summary>Host: dropped onto one of the owner's shelves, the guns go on a rung.</summary>
	void Component.ICollisionListener.OnCollisionStart( Collision collision )
	{
		if ( !Networking.IsHost || GameObject.IsDestroyed || Count <= 0 ) return;

		var shelf = collision.Other.GameObject?.Root?.GetComponent<MerchantShelf>();
		if ( !shelf.IsValid() || shelf.OwnerSteamId != OwnerSteamId ) return;

		// one try a second, so a crate resting on a full shelf doesn't spam
		if ( _sinceShelfTry < 1f ) return;
		_sinceShelfTry = 0;

		shelf.StockFromCrate( this, -1 );
	}

	// ---- buying ----

	public static int CountOwned( long steamId )
	{
		if ( steamId == 0 || Game.ActiveScene is null ) return 0;
		return Game.ActiveScene.GetAll<GunShipment>().Count( x => x.IsValid() && x.Count > 0 && x.OwnerSteamId == steamId );
	}

	/// <summary>Host: sells a shipment of an M shop weapon and puts the crate in front of the buyer.</summary>
	public static void TryBuy( Player player, string weaponPath )
	{
		if ( !Networking.IsHost || !player.IsValid() || player.Network.Owner is null ) return;

		var owner = player.Network.Owner;
		var item = ShopCatalog.FindShipment( weaponPath );
		if ( !ShopCatalog.CanBuy( player.PlayerData, item, out var reason ) )
		{
			Notices.SendNotice( owner, "block", Color.Red, reason, 3 );
			return;
		}

		var steamId = (long)owner.SteamId;
		if ( CountOwned( steamId ) >= TradeRules.MaxShipmentsPerPlayer )
		{
			Notices.SendNotice( owner, "block", Color.Red, $"You already have {TradeRules.MaxShipmentsPerPlayer} shipments out. Empty one first.", 3 );
			return;
		}

		if ( !player.PlayerData.TryTakeMoney( item.Price ) )
			return;

		if ( Spawn( player, item.Path, Math.Max( 1, TradeRules.ShipmentSize ) ) is not null )
		{
			Notices.SendNotice( owner, "$", Color.Green, $"{item.Title} bought for {MoneyFormatter.Format( item.Price )}. E takes one; drop it on your shelf to sell.", 4 );
			return;
		}

		player.PlayerData.GiveMoney( item.Price );
		Notices.SendNotice( owner, "block", Color.Red, "Unable to place the shipment right now.", 3 );
	}

	/// <summary>Host: a crate of <paramref name="count"/> of a weapon, owned by the player, in front of them. No price or limit.</summary>
	public static GunShipment Spawn( Player owner, string weaponPath, int count )
	{
		if ( !Networking.IsHost || !owner.IsValid() || owner.Network.Owner is null || !ItemCatalog.IsWeapon( weaponPath ) ) return null;

		var title = ItemCatalog.TitleOf( weaponPath );
		GameObject go = null;
		foreach ( var model in CrateModels )
		{
			go = CookStation.SpawnProp( owner, model, Color.White, $"Gun shipment ({title}, {owner.Network.Owner.DisplayName})" );
			if ( go is not null ) break;
		}

		if ( go is null ) return null;

		// the dev box is 50 units: shrink it to a crate's size
		if ( go.GetComponent<ModelRenderer>()?.Model?.ResourcePath?.Contains( "dev/box" ) == true )
			go.WorldScale = Vector3.One * 0.6f;

		var crate = go.Components.Create<GunShipment>();
		crate.WeaponId = weaponPath;
		crate.Count = count;
		crate.OwnerSteamId = (long)owner.Network.Owner.SteamId;
		crate.OwnerName = owner.PlayerData?.DisplayName ?? owner.Network.Owner.DisplayName;

		go.Enabled = true;
		go.NetworkSpawn();
		return crate;
	}

	// ---- the label (every client) ----

	int _labelHash;

	protected override void OnUpdate()
	{
		if ( Application.IsDedicatedServer ) return;

		var hash = HashCode.Combine( WeaponId, Count, OwnerName, Open );
		if ( hash == _labelHash && _label.IsValid() ) return;

		_labelHash = hash;
		RefreshLabel();
	}

	void RefreshLabel()
	{
		if ( Application.IsDedicatedServer || !GameObject.IsValid() ) return;

		if ( !_label.IsValid() )
		{
			var go = new GameObject( GameObject, true, "Shipment label" );
			go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			_label = go.Components.Create<TextRenderer>();
			_label.Billboard = TextRenderer.BillboardMode.YOnly;
			_label.Scale = 0.06f;
		}

		var top = GameObject.GetComponent<ModelRenderer>()?.Model?.Bounds.Maxs.z ?? 20f;
		_label.GameObject.LocalPosition = Vector3.Up * (top + 8f);
		_label.GameObject.WorldScale = Vector3.One;

		var text = $"{WeaponTitle} × {Count}\n{OwnerName}'s shipment{(Open ? " (open)" : "")}";
		_label.TextScope = new TextRendering.Scope( text, Color.White, 36, "Poppins", 700 )
		{
			Outline = new TextRendering.Outline { Enabled = true, Size = 4, Color = Color.Black.WithAlpha( 0.9f ) }
		};
	}
}
