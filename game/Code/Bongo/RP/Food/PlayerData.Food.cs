using Sandbox.UI;

/// <summary>
/// bongo.game food (docs/jobs-cook-and-shops.md, "Built: first slice"; simplified 2026-12-10). Food just restores
/// health ("you eat, like to restore health"): consuming takes a few seconds with the gun down; snacks heal at
/// once, cooked food over a few seconds (it keeps going if you're shot), then slowly over a minute or two
/// ("Nourished", player restaurants 2026-12-10). No fullness, no hunger, no Well fed.
/// One meal at a time, and dishes heal one after another rather than all at once, so a pocket of burgers can't
/// outheal a rifle; a player never sees a refusal for it.
///
/// On PlayerData so it survives a body swap; host-authoritative, synced so the HUD can draw it. Not saved (a
/// session thing). Food comes out of the pockets (Inventory/PlayerData.Inventory.cs) when eating finishes; a
/// cancelled meal isn't used up. <see cref="FoodSystem"/> ticks it on the host.
/// </summary>
public sealed partial class PlayerData
{
	/// <summary>The food being eaten right now, or null.</summary>
	[Sync( SyncFlags.FromHost )] public string EatingId { get; private set; }

	[Sync( SyncFlags.FromHost )] public float EatingEndsAt { get; private set; }
	[Sync( SyncFlags.FromHost )] public float EatingSeconds { get; private set; }

	/// <summary>Health still to come from cooked food eaten (the auto-pick counts it as healed).</summary>
	[Sync( SyncFlags.FromHost )] public float HealingLeft { get; private set; }

	/// <summary>
	/// "Nourished": health still to come from a cooked dish's slow regeneration (<see cref="FoodItem.RegenHeal"/>), rounded
	/// up, and what it started at, for the HUD. Not counted by the auto-pick (it's slow; in a fight you still need food).
	/// </summary>
	[Sync( SyncFlags.FromHost )] public float RegenLeft { get; private set; }

	[Sync( SyncFlags.FromHost )] public float RegenTotal { get; private set; }

	public bool IsNourished => RegenLeft > 0f;

	public bool IsEating => !string.IsNullOrEmpty( EatingId );
	public float EatingFraction => !IsEating || EatingSeconds <= 0f ? 0f : Math.Clamp( 1f - (EatingEndsAt - Time.Now) / EatingSeconds, 0f, 1f );

	// host only: dishes still healing, in the order eaten; only the first heals (see the summary)
	readonly List<(float PerSecond, float Left)> _healing = new();
	int _eatingSlot = -1;

	// host only: the regeneration running now (one at a time)
	float _regenLeft;
	float _regenPerSecond;

	// ---- requests from the owner ----

	/// <summary>Consume the food in this pocket slot.</summary>
	[Rpc.Host]
	public void RequestEatPocket( int slot )
	{
		if ( Rpc.Caller != Network.Owner ) return;
		RefuseFood( StartEating( slot ) );
	}

	/// <summary>Consume whatever in the pockets best fits the health you're missing (the hold-C wheel, /eat, rp_eat).</summary>
	[Rpc.Host]
	public void RequestEatBest()
	{
		if ( Rpc.Caller != Network.Owner ) return;
		EatBest();
	}

	/// <summary>Host: starts on the best food in the pockets, or tells the owner why not (/eat).</summary>
	internal void EatBest() => RefuseFood( StartEating( BestFoodSlot( out var why ) ) ?? why );

	/// <summary>The owner pressed attack or switched weapon: stop eating, nothing used.</summary>
	[Rpc.Host]
	public void RequestCancelEat()
	{
		if ( Rpc.Caller != Network.Owner ) return;
		StopEating();
	}

	/// <summary>Buy one line of an NPC shop or a machine (<see cref="FoodSystem.TryBuy"/> checks you're at one).</summary>
	[Rpc.Host]
	public void RequestShopBuy( string shopId, int index )
	{
		if ( Rpc.Caller != Network.Owner ) return;
		FoodSystem.TryBuy( this, shopId, index );
	}

	/// <summary>A cook buys a supply crate or the cooking station from the M menu's shop (<see cref="FoodSystem.TryBuyCookGear"/>).</summary>
	[Rpc.Host]
	public void RequestBuyCookGear( string id )
	{
		if ( Rpc.Caller != Network.Owner ) return;
		FoodSystem.TryBuyCookGear( this, id, null );
	}

	void RefuseFood( string reason )
	{
		if ( string.IsNullOrEmpty( reason ) || Network.Owner is null ) return;
		Notices.SendNotice( Network.Owner, "no_food", Color.Orange, reason, 3 );
	}

	// ---- host ----

	/// <summary>
	/// Host: the pocket with the food that best fits the missing health, or -1. Health still to come from food
	/// already eaten counts as healed. Not hurt: nothing (it would be wasted), so the auto-pick keeps it.
	/// Consuming a chosen pocket (<see cref="RequestEatPocket"/>) still works at full health.
	/// </summary>
	internal int BestFoodSlot( out string why )
	{
		why = null;
		var player = Player;
		var hurt = player.IsValid() ? player.MaxHealth - player.Health : 0f;
		var missing = hurt - HealingLeft;

		var best = -1;
		var bestScore = float.MaxValue;
		var anyFood = false;

		for ( var i = 0; i < PocketSlots; i++ )
		{
			var food = FoodCatalog.Get( _pockets[i]?.Id );
			if ( food is null ) continue;

			anyFood = true;
			if ( missing < 1f ) continue;

			// closest heal to what's missing, the cheaper one on a tie
			var score = MathF.Abs( food.Heal - missing ) + food.Price * 0.01f;
			if ( score >= bestScore ) continue;

			bestScore = score;
			best = i;
		}

		if ( best >= 0 ) return best;

		if ( !anyFood ) why = "You have nothing to eat or drink in your pockets.";
		else if ( hurt >= 1f ) why = "What you've had is already healing you to full.";
		else why = "You're not hurt. Open your pockets (I) to have it anyway.";

		return -1;
	}

	/// <summary>Host: starts on the food in a pocket. Null when started, else why not.</summary>
	internal string StartEating( int slot )
	{
		if ( !Networking.IsHost || slot < 0 ) return null;

		var pocket = GetPocket( slot );
		var food = FoodCatalog.Get( pocket?.Id );
		if ( food is null ) return "You can't consume that.";

		var player = Player;
		if ( !player.IsValid() || player.Health <= 0 ) return "You need to be alive for that.";
		if ( player.IsDowned ) return "Not while you're down.";
		if ( IsEating ) return $"You're still having your {FoodCatalog.Get( EatingId )?.Title ?? "food"}.";

		_eatingSlot = slot;
		EatingId = food.Id;
		EatingSeconds = MathF.Max( 0.1f, food.EatSeconds );
		EatingEndsAt = Time.Now + EatingSeconds;
		return null;
	}

	/// <summary>Host: stops eating without using anything up.</summary>
	internal void StopEating()
	{
		if ( !Networking.IsHost ) return;

		EatingId = null;
		EatingEndsAt = 0f;
		_eatingSlot = -1;
	}

	/// <summary>Host, from <see cref="FoodSystem"/>: eating and healing for one step.</summary>
	internal void TickFood( float delta )
	{
		if ( !Networking.IsHost ) return;

		var player = Player;
		var alive = player.IsValid() && player.Health > 0;

		// dead: nothing carries over to the next body
		if ( !alive )
		{
			if ( IsEating ) StopEating();
			if ( _healing.Count > 0 ) { _healing.Clear(); HealingLeft = 0f; }
			if ( _regenLeft > 0f ) SetRegen( 0f, 0f );
		}
		else if ( player.IsDowned && IsEating )
		{
			StopEating();
		}

		if ( alive && IsEating && Time.Now >= EatingEndsAt )
			FinishEating( player );

		if ( alive && !player.IsDowned )
			TickHealing( player, delta );
	}

	void FinishEating( Player player )
	{
		var id = EatingId;
		var slot = _eatingSlot;
		StopEating();

		var food = FoodCatalog.Get( id );
		if ( food is null ) return;

		// still there? (it could have been moved; any stack of the same food will do)
		if ( !TakeOneFromPockets( id, slot ) )
			return;

		if ( food.HealSeconds <= 0f )
			player.Health = MathF.Min( player.MaxHealth, player.Health + food.Heal );
		else
			_healing.Add( (food.Heal / food.HealSeconds, food.Heal) );

		// a cooked dish's slow regeneration: replaces the one running only when it gives more (they don't stack)
		if ( food.RegenHeal > 0 && food.RegenSeconds > 0f && food.RegenHeal > _regenLeft )
			SetRegen( food.RegenHeal, food.RegenHeal / food.RegenSeconds );

		HealingLeft = _healing.Sum( x => x.Left );
		// the eating sound plays on every client while the meal lasts (FoodSounds), so nothing to send here
	}

	/// <summary>The first dish still healing heals at its own rate; the next starts when it's done.</summary>
	void TickHealing( Player player, float delta )
	{
		TickRegen( player, delta );

		if ( _healing.Count == 0 ) return;

		var heal = 0f;
		while ( delta > 0f && _healing.Count > 0 )
		{
			var (perSecond, left) = _healing[0];
			if ( perSecond <= 0f || left <= perSecond * delta + 0.001f )
			{
				// this dish finishes within the step; the rest of the step goes to the next one
				heal += left;
				delta -= perSecond > 0f ? left / perSecond : delta;
				_healing.RemoveAt( 0 );
				continue;
			}

			heal += perSecond * delta;
			_healing[0] = (perSecond, left - perSecond * delta);
			delta = 0f;
		}

		if ( heal > 0f )
			player.Health = MathF.Min( player.MaxHealth, player.Health + heal );

		HealingLeft = _healing.Sum( x => x.Left );
	}

	/// <summary>
	/// The slow regeneration runs on its clock whether or not you're hurt (an effect that lasts a couple of minutes,
	/// not a pool to bank); it pauses while you're down.
	/// </summary>
	void TickRegen( Player player, float delta )
	{
		if ( _regenLeft <= 0f ) return;

		var heal = MathF.Min( _regenLeft, _regenPerSecond * delta );
		_regenLeft -= heal;
		if ( heal > 0f && player.Health < player.MaxHealth )
			player.Health = MathF.Min( player.MaxHealth, player.Health + heal );

		if ( _regenLeft <= 0.001f )
			SetRegen( 0f, 0f );
		else if ( MathF.Ceiling( _regenLeft ) != RegenLeft )
			RegenLeft = MathF.Ceiling( _regenLeft );
	}

	/// <summary>Host: starts a regeneration of <paramref name="total"/> health at <paramref name="perSecond"/>, or ends it (0).</summary>
	void SetRegen( float total, float perSecond )
	{
		_regenLeft = MathF.Max( 0f, total );
		_regenPerSecond = perSecond;
		RegenTotal = _regenLeft;
		RegenLeft = MathF.Ceiling( _regenLeft );
	}

	/// <summary>Host, for /foodtest regen: the slow regeneration of this food, as if it had just been eaten.</summary>
	internal void StartRegenForTest( FoodItem food )
	{
		if ( Networking.IsHost && food is { RegenHeal: > 0, RegenSeconds: > 0f } )
			SetRegen( food.RegenHeal, food.RegenHeal / food.RegenSeconds );
	}

	/// <summary>Host, for tests: stops eating and clears healing still to come, the regeneration too.</summary>
	internal void ResetFood()
	{
		StopEating();
		_healing.Clear();
		HealingLeft = 0f;
		SetRegen( 0f, 0f );
	}

	// ---- pockets: non-weapon items (Inventory/PlayerData.Inventory.cs owns the slots) ----

	/// <summary>Host: whether <paramref name="count"/> of an item would fit in the pockets right now.</summary>
	internal bool CanFitInPockets( string id, int count )
	{
		if ( ItemCatalog.Get( id ) is null || count <= 0 ) return false;

		var stack = ItemCatalog.StackSizeOf( id );
		var room = 0;
		for ( var i = 0; i < PocketSlots && room < count; i++ )
		{
			var pocket = _pockets[i];
			if ( pocket is null ) room += stack;
			else if ( !pocket.Contraband && string.Equals( pocket.Id, id, StringComparison.OrdinalIgnoreCase ) ) room += Math.Max( 0, stack - pocket.Count );
		}

		return room >= count;
	}

	/// <summary>Host: removes one of this item, from <paramref name="preferredSlot"/> if it's there, else from any stack.</summary>
	internal bool TakeOneFromPockets( string id, int preferredSlot = -1 )
	{
		if ( !Networking.IsHost || string.IsNullOrWhiteSpace( id ) ) return false;

		var slot = -1;
		if ( preferredSlot >= 0 && preferredSlot < PocketSlots && string.Equals( _pockets[preferredSlot]?.Id, id, StringComparison.OrdinalIgnoreCase ) )
			slot = preferredSlot;

		for ( var i = 0; i < PocketSlots && slot < 0; i++ )
			if ( string.Equals( _pockets[i]?.Id, id, StringComparison.OrdinalIgnoreCase ) ) slot = i;

		if ( slot < 0 ) return false;

		var pocket = _pockets[slot];
		pocket.Count--;
		if ( pocket.Count <= 0 ) _pockets[slot] = null;

		InventoryChanged();
		return true;
	}

	/// <summary>Owner: whether the pockets (last snapshot) hold any food.</summary>
	public bool OwnHasFood()
	{
		for ( var i = 0; i < PocketSlots; i++ )
			if ( FoodCatalog.IsFood( _ownPockets[i]?.Id ) ) return true;

		return false;
	}
}
