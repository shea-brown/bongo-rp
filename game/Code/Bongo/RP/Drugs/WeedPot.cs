using Sandbox.UI;

/// <summary>Where a pot's plant is (<see cref="WeedPot.Stage"/>).</summary>
public enum WeedStage
{
	Empty,
	Sprout,
	Young,
	Growing,
	Ripe
}

/// <summary>
/// bongo.game: a Weed Grower's plant pot (docs/crime-launch-plan.md, slice B, "Built: A and B"). Bought from the M menu
/// (Shop, Drugs) and placed in front of the buyer like the cook's station: owned, prop protection applies, only the owner
/// moves it, anyone can shoot it apart. Session only (plants aren't saved).
///
/// E on it does the next thing: plant a seed (Weed Growers, from the pockets), water it, harvest when ripe. A watered
/// plant grows from seed to ripe in <see cref="GrowMinutes"/>, <see cref="LightSpeed"/> times faster with a
/// <see cref="GrowLight"/> in reach; a dry one waits. Ripe gives <see cref="Yield"/> bags of weed (illegal, into the
/// pockets). An officer's E seizes the pot (destroyed) for <see cref="RaidBounty"/> if a plant was in it. With
/// <see cref="StealHarvest"/> on, any criminal job can harvest a ripe plant that isn't theirs.
///
/// Looks: the networked object carries only the collider (a stock bucket's shape); every peer draws the pot and plant
/// locally, the sbox.game models by KeepItDev (<see cref="PotModels"/>) once loaded, the bucket until then.
/// </summary>
public sealed class WeedPot : Component, Component.IPressable, IPhysgunEvent, Component.IDamageable
{
	/// <summary>Stock model: the collider's shape, and what's drawn until (or unless) the cloud models load.</summary>
	public const string StockPotModel = "models/sbox/home/plastic_bucket/plastic_bucket_a_open.vmdl";

	/// <summary>
	/// sbox.game models by KeepItDev (2026-12-14, licence field "None", each used by 3 to 5 packages): an empty pot of soil,
	/// then three potted plants. Sizes from their pages: pot 9.3 wide; small 25 x 28 x 23 tall; medium 26 x 30 x 62; big
	/// 32 x 40 x 118 (its pot is 16 wide). Not yet seen in game.
	/// </summary>
	public static readonly string[] PotModels = ["keepitdev.weedsmallempty", "keepitdev.weedsmall", "keepitdev.weedmedium", "keepitdev.weedbig"];

	public const float UseReach = 150f;

	// ---- convars ----

	[Title( "Weed: Grow Minutes" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 130 ), Range( 1, 120 ), Step( 0.5f )]
	[ConVar( "bongo.weed.grow_minutes", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Minutes from seed to ripe for a watered plant without a grow light." )]
	public static float GrowMinutes { get; set; } = 10f;

	[Title( "Weed: Grow Light Speed" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 131 ), Range( 1, 10 ), Step( 0.1f )]
	[ConVar( "bongo.weed.light_speed", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "How many times faster a plant grows with a grow light in reach (bongo.weed.light_radius)." )]
	public static float LightSpeed { get; set; } = 1.6f;

	[Title( "Weed: Water Minutes" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 132 ), Range( 0.5f, 60 ), Step( 0.5f )]
	[ConVar( "bongo.weed.water_minutes", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Minutes one watering lasts; a dry plant stops growing until it's watered again." )]
	public static float WaterMinutes { get; set; } = 4f;

	[Title( "Weed: Harvest Yield" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 133 ), Range( 1, 50 ), Step( 1 )]
	[ConVar( "bongo.weed.yield", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Bags of weed from one ripe plant." )]
	public static int Yield { get; set; } = 6;

	[Title( "Weed: Max Pots" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 134 ), Range( 1, 50 ), Step( 1 )]
	[ConVar( "bongo.weed.max_pots", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Plant pots each player may have out." )]
	public static int MaxPots { get; set; } = 6;

	[Title( "Weed: Pot Health" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 135 ), Range( 1, 1000 ), Step( 5 )]
	[ConVar( "bongo.weed.pot_health", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Damage a plant pot takes before it breaks." )]
	public static float PotHealth { get; set; } = 60f;

	[Title( "Weed: Raid Bounty" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 136 ), Range( 0, 5000 ), Step( 10 )]
	[ConVar( "bongo.weed.raid_bounty", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "What an officer gets for seizing a pot with a plant in it (E on it)." )]
	public static int RaidBounty { get; set; } = 100;

	[Title( "Weed: Criminals Can Steal Harvests" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 137 )]
	[ConVar( "bongo.weed.steal_harvest", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Any criminal job can harvest a ripe plant that isn't theirs (the owner is told)." )]
	public static bool StealHarvest { get; set; } = true;

	[Title( "Weed: Ripe Plant Size" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 138 ), Range( 0.1f, 3 ), Step( 0.05f )]
	[ConVar( "bongo.weed.ripe_scale", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Look only: the ripe plant's size against the pot's (its model is 118 units tall)." )]
	public static float RipeScale { get; set; } = 0.6f;

	[Title( "Weed: Growing Plant Size" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 139 ), Range( 0.1f, 3 ), Step( 0.05f )]
	[ConVar( "bongo.weed.growing_scale", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Look only: the half-grown plant's size against the pot's." )]
	public static float GrowingScale { get; set; } = 0.85f;

	// ---- state (host truth, synced) ----

	[Sync( SyncFlags.FromHost )] public bool Planted { get; set; }

	/// <summary>0 to 1: seed to ripe.</summary>
	[Sync( SyncFlags.FromHost )] public float Growth { get; set; }

	/// <summary>0 to 1: one watering is 1, used up over <see cref="WaterMinutes"/>.</summary>
	[Sync( SyncFlags.FromHost )] public float Water { get; set; }

	/// <summary>A grow light was in reach at the last tick.</summary>
	[Sync( SyncFlags.FromHost )] public bool Lit { get; set; }

	[Sync( SyncFlags.FromHost )] public float Health { get; set; } = 60f;

	public WeedStage Stage => !Planted ? WeedStage.Empty
		: Growth >= 1f ? WeedStage.Ripe
		: Growth >= 0.6f ? WeedStage.Growing
		: Growth >= 0.25f ? WeedStage.Young
		: WeedStage.Sprout;

	public Connection Owner => GameObject.GetComponent<Ownable>()?.Owner;

	RealTimeSince _sinceTick;
	bool _broken;

	// ---- host: growing ----

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost || IsProxy || _sinceTick < 1f ) return;

		var delta = (float)_sinceTick;
		_sinceTick = 0;

		if ( !Planted || Growth >= 1f )
		{
			if ( Lit ) Lit = false;
			return;
		}

		var lit = GrowLight.InReach( WorldPosition );
		if ( Lit != lit ) Lit = lit;

		if ( Water <= 0f ) return;

		var rate = 1f / (MathF.Max( 0.05f, GrowMinutes ) * 60f) * (lit ? MathF.Max( 1f, LightSpeed ) : 1f);
		Growth = MathF.Min( 1f, Growth + rate * delta );
		Water = MathF.Max( 0f, Water - delta / (MathF.Max( 0.1f, WaterMinutes ) * 60f) );
	}

	/// <summary>Seconds until ripe at the current rate, if watered all the way.</summary>
	public float SecondsToRipe => MathF.Max( 0f, (1f - Growth) * MathF.Max( 0.05f, GrowMinutes ) * 60f / (Lit ? MathF.Max( 1f, LightSpeed ) : 1f) );

	// ---- pressing ----

	static Player GetPlayer( IPressable.Event e ) => e.Source.IsValid() ? e.Source.GameObject.Root.GetComponent<Player>() : null;

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e )
	{
		var player = GetPlayer( e );
		var data = player?.PlayerData;

		if ( CitySystem.IsOfficer( data ) )
			return new IPressable.Tooltip( "Seize plant pot", "gavel", Planted ? $"A weed plant ({StageName( Stage )}). E: seize it" : "An empty plant pot. E: seize it" );

		var water = Water > 0f ? $"water for {JobManager.FormatCooldown( Water * WaterMinutes * 60f )}" : "needs water";
		return Stage switch
		{
			WeedStage.Empty => new IPressable.Tooltip( "Plant pot", "yard", "Empty. E: plant a seed (Weed Grower)" ),
			WeedStage.Ripe => new IPressable.Tooltip( "Weed plant, ripe", "grass", $"E: harvest {Yield} bags" ),
			_ => new IPressable.Tooltip( $"Weed plant ({StageName( Stage )})", "potted_plant",
				$"{(int)(Growth * 100f)}%, {water}{(Lit ? ", under a grow light" : "")}. {(Water < 0.75f ? "E: water it" : $"Ripe in about {JobManager.FormatCooldown( SecondsToRipe )}")}" ),
		};
	}

	public static string StageName( WeedStage stage ) => stage switch
	{
		WeedStage.Sprout => "sprout",
		WeedStage.Young => "young",
		WeedStage.Growing => "growing",
		WeedStage.Ripe => "ripe",
		_ => "empty",
	};

	bool IPressable.CanPress( IPressable.Event e ) => GetPlayer( e ) is { } player && !player.IsDowned && player.Health > 0;

	bool IPressable.Press( IPressable.Event e )
	{
		var player = GetPlayer( e );
		if ( player.IsValid() && !player.IsProxy )
			RequestUse();

		return true;
	}

	void Tell( Connection to, string icon, Color color, string text, float seconds = 3f )
	{
		if ( to is not null )
			Notices.SendNotice( to, icon, color, text, seconds );
	}

	/// <summary>The presser asks for whatever comes next: seize (police), harvest, plant, water.</summary>
	[Rpc.Host]
	public void RequestUse()
	{
		var caller = Rpc.Caller;
		var data = PlayerData.For( caller );
		var player = data.IsValid() ? data.Player : null;
		if ( !player.IsValid() || player.Health <= 0 || player.IsDowned || GameObject.IsDestroyed || _broken ) return;
		if ( player.WorldPosition.Distance( WorldPosition ) > UseReach ) return;
		if ( data.IsJailed ) return;

		Use( data, caller );
	}

	/// <summary>Host: does the next thing for this player (also /drugtest).</summary>
	internal void Use( PlayerData data, Connection caller )
	{
		var mine = GameObject.HasAccess( caller );

		if ( CitySystem.IsOfficer( data ) )
		{
			Seize( data );
			return;
		}

		switch ( Stage )
		{
			case WeedStage.Ripe:
				Harvest( data, caller, mine );
				return;

			case WeedStage.Empty:
			{
				if ( !DrugCatalog.IsWeedGrower( data ) ) { Tell( caller, "block", Color.Orange, "Only Weed Growers plant here (M menu, Jobs)." ); return; }
				if ( !mine ) { Tell( caller, "block", Color.Orange, "That isn't your pot." ); return; }
				if ( data.TakeFromPockets( DrugCatalog.WeedSeed, 1 ) != 1 ) { Tell( caller, "block", Color.Orange, "You have no seeds. Buy some in the M menu (Shop, Drugs)." ); return; }

				Planted = true;
				Growth = 0f;
				Water = 0f;
				Tell( caller, "yard", Color.Green, "Planted. Now water it (E)." );
				return;
			}

			default:
			{
				if ( !mine ) { Tell( caller, "block", Color.Orange, "That isn't your plant." ); return; }
				if ( Water >= 0.75f ) { Tell( caller, "info", Color.Yellow, $"It's watered. Ripe in about {JobManager.FormatCooldown( SecondsToRipe )}{(Lit ? "" : "; a grow light nearby speeds it up")}." ); return; }

				Water = 1f;
				PlayWaterSound( WorldPosition );
				Tell( caller, "water_drop", Color.Green, $"Watered: good for {JobManager.FormatCooldown( WaterMinutes * 60f )}." );
				return;
			}
		}
	}

	void Harvest( PlayerData data, Connection caller, bool mine )
	{
		var stealing = !mine;
		if ( stealing && !(StealHarvest && CrimeSystem.IsCriminal( data )) )
		{
			Tell( caller, "block", Color.Orange, "That isn't your plant." );
			return;
		}

		var yield = Math.Max( 1, Yield );
		if ( !Contraband.CanGive( data, DrugCatalog.Weed, yield ) )
		{
			Tell( caller, "block", Color.Orange, "Your pockets are full." );
			return;
		}

		Contraband.Give( data, DrugCatalog.Weed, yield );
		Planted = false;
		Growth = 0f;
		Water = 0f;

		Log.Info( $"[Drugs] {data.SteamId} {data.DisplayName} harvested {yield} weed{(stealing ? $" from a pot owned by {Owner?.DisplayName}" : "")}" );
		Tell( caller, "grass", Color.Green, $"Harvested {yield} bags of weed (pockets, I). Sell them to the drug buyer: /dealer.", 4f );

		if ( stealing && Owner is { } owner && owner != caller )
			Tell( owner, "warning", Color.Orange, "Someone harvested one of your weed plants.", 4f );
	}

	void Seize( PlayerData officer )
	{
		var hadPlant = Planted;
		_broken = true;

		var bounty = hadPlant ? Math.Max( 0, RaidBounty ) : 0;
		if ( bounty > 0 )
			officer.GiveMoney( bounty );

		Log.Info( $"[Drugs] {officer.SteamId} {officer.DisplayName} seized a weed pot owned by {Owner?.DisplayName} (plant: {hadPlant}, bounty {bounty})" );
		Tell( officer.Network.Owner, "gavel", Color.Green, bounty > 0 ? $"Weed plant seized: +{MoneyFormatter.Format( bounty )}." : "Plant pot seized.", 4f );
		if ( Owner is { } owner )
			Tell( owner, "warning", Color.Red, "Police seized one of your weed plants.", 4f );

		CookStation.PlayBreakEffects( WorldPosition );
		GameObject.Destroy();
	}

	void IPhysgunEvent.OnPhysgunGrab( IPhysgunEvent.GrabEvent e )
	{
		var owner = Owner;
		if ( owner is not null && e.Grabber != owner )
			e.Cancelled = true;
	}

	void IDamageable.OnDamage( in DamageInfo damage )
	{
		if ( !Networking.IsHost || _broken || GameObject.IsDestroyed || damage.Damage <= 0f ) return;

		Health = MathF.Max( 0f, Health - damage.Damage );
		if ( Health > 0f ) return;

		_broken = true;
		if ( Owner is { } owner )
			Tell( owner, "warning", Color.Orange, "One of your plant pots was smashed.", 4f );

		CookStation.PlayBreakEffects( WorldPosition );
		GameObject.Destroy();
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void PlayWaterSound( Vector3 position )
	{
		if ( Application.IsDedicatedServer ) return;
		Sound.Play( "sounds/ui/ui.spawn.sound", position );
	}

	// ---- spawning and counting ----

	public static int CountOwned( Connection owner )
	{
		if ( owner is null || Game.ActiveScene is null ) return 0;
		return Game.ActiveScene.GetAll<WeedPot>().Count( x => x.IsValid() && x.Owner == owner );
	}

	/// <summary>Host: an empty pot of the player's on whatever they look at (as the cook's station is placed).</summary>
	public static bool TrySpawn( Player owner )
	{
		if ( !Networking.IsHost || !owner.IsValid() ) return false;

		var go = CookStation.SpawnProp( owner, StockPotModel, Color.White, "Plant pot" );
		if ( go is null ) return false;

		// every peer draws the pot itself (WeedPotVisual); the networked object keeps the collider and physics
		go.Components.Get<ModelRenderer>()?.Destroy();

		var pot = go.Components.Create<WeedPot>();
		pot.Health = PotHealth;
		go.Components.Create<WeedPotVisual>();

		go.Enabled = true;
		go.NetworkSpawn();
		return true;
	}
}

/// <summary>
/// Draws a <see cref="WeedPot"/> on this peer, never networked: the KeepItDev pot and plant models for its stage once
/// they've loaded (<see cref="CloudModels"/>), the stock bucket until then. The models are fitted to the bucket's width,
/// so the collider and the pot line up whichever is drawn.
/// </summary>
public sealed class WeedPotVisual : Component
{
	ModelRenderer _pot;
	ModelRenderer _plant;
	RealTimeSince _sinceCheck = 999f;

	/// <summary>
	/// The plant's scale through its life, as a share of the stage model's full size: within each stage it grows
	/// smoothly from the first number to the second (2026-12-14: "does the weed not grow gradually").
	/// </summary>
	static readonly (float From, float To)[] StageGrowth =
	{
		(0f, 0f),       // empty
		(0.30f, 0.65f), // sprout: the small plant, starting tiny
		(0.65f, 1.00f), // young: the small plant to full size
		(0.70f, 1.00f), // growing: the medium plant
		(1.00f, 1.00f), // ripe: the big plant
	};

	protected override void OnStart()
	{
		if ( Application.IsDedicatedServer ) return;
		_pot = MakeRenderer( "Pot visual" );
		_plant = MakeRenderer( "Plant visual" );
		CloudModels.Preload( WeedPot.PotModels );
	}

	ModelRenderer MakeRenderer( string name )
	{
		var go = Scene.CreateObject();
		go.Name = name;
		go.NetworkMode = NetworkMode.Never;
		go.Flags |= GameObjectFlags.NotSaved;
		go.SetParent( GameObject, false );
		go.LocalTransform = global::Transform.Zero;
		return go.Components.Create<ModelRenderer>();
	}

	protected override void OnUpdate()
	{
		if ( !_pot.IsValid() || !_plant.IsValid() || _sinceCheck < 0.25f ) return;
		_sinceCheck = 0;

		var pot = GameObject.GetComponent<WeedPot>();
		var stock = Model.Load( WeedPot.StockPotModel );
		if ( !pot.IsValid() || stock is null ) return;

		// the networked pot's own bucket renderer comes back after spawn (the prop adds one), and drawn beside ours it
		// showed the cloud pot's dirt poking out through the bucket (2026-12-14). Ours draws the bucket itself
		// until the cloud models load, so the root's is never needed.
		if ( GameObject.Components.Get<ModelRenderer>() is { } bucket && bucket.Enabled )
			bucket.Enabled = false;

		var empty = CloudModels.Get( WeedPot.PotModels[0] );
		if ( empty is null )
		{
			// the bucket until the cloud models come (or if they never do); the tooltip still tells the stage
			Place( _pot, stock, 1f, stock.Bounds.Mins.z, stock );
			_plant.Enabled = false;
			return;
		}

		// the empty pot always, its width fitted to the bucket's
		var fit = stock.Bounds.Size.x / MathF.Max( 1f, empty.Bounds.Size.x );
		Place( _pot, empty, fit, stock.Bounds.Mins.z, stock );

		var stage = pot.Stage;
		var index = stage switch
		{
			WeedStage.Sprout or WeedStage.Young => 1,
			WeedStage.Growing => 2,
			WeedStage.Ripe => 3,
			_ => 0,
		};
		var model = index == 0 ? null : CloudModels.Get( WeedPot.PotModels[index] );
		if ( model is null )
		{
			_plant.Enabled = false;
			return;
		}

		// where in its stage the plant is, 0 to 1, from the synced Growth (stages: 0.25, 0.6, 1)
		var (lo, hi) = stage switch
		{
			WeedStage.Sprout => (0f, 0.25f),
			WeedStage.Young => (0.25f, 0.6f),
			WeedStage.Growing => (0.6f, 1f),
			_ => (1f, 1f),
		};
		var t = hi > lo ? Math.Clamp( (pot.Growth - lo) / (hi - lo), 0f, 1f ) : 1f;
		var (from, to) = StageGrowth[(int)stage];
		var stageScale = index switch { 2 => WeedPot.GrowingScale, 3 => WeedPot.RipeScale, _ => 1f };
		var k = fit * stageScale * MathX.Lerp( from, to, t );

		// the plant model has its own pot: nest it inside ours with the rims level, so as it grows its pot stays hidden
		// in the real one and the plant comes up out of the same soil
		var rim = stock.Bounds.Mins.z + empty.Bounds.Size.z * fit;
		Place( _plant, model, k, rim - empty.Bounds.Size.z * k, stock );
	}

	/// <summary>Draws <paramref name="model"/> at <paramref name="scale"/>, centred on the bucket, its bottom at <paramref name="bottomZ"/>.</summary>
	static void Place( ModelRenderer renderer, Model model, float scale, float bottomZ, Model stock )
	{
		if ( renderer.Model != model ) renderer.Model = model;
		renderer.Enabled = true;

		var bounds = model.Bounds;
		var centre = bounds.Center * scale;
		var stockCentre = stock.Bounds.Center;
		renderer.GameObject.LocalTransform = new Transform(
			new Vector3( stockCentre.x - centre.x, stockCentre.y - centre.y, bottomZ - bounds.Mins.z * scale ),
			Rotation.Identity,
			scale );
	}
}
