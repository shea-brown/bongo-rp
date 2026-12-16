using Sandbox.UI;

/// <summary>Where a lab's batch is (<see cref="MethLab.State"/>).</summary>
public enum MethLabState
{
	Empty,
	/// <summary>Some of the three supplies are in (E adds them one at a time).</summary>
	Loading,
	/// <summary>All three in: hold E and move the mouse side to side to shake it up (MethLab.Process.cs).</summary>
	Mixing,
	Cooking,
	/// <summary>The cook is done: hold E to pour it into the trays, which then become props (<see cref="MethTray"/>).</summary>
	Pouring,
	/// <summary>With bongo.meth.full_process 0 only, the finished cook: E bags it.</summary>
	Done,
	Burning
}

/// <summary>
/// bongo.game: a Meth Cook's lab station (docs/crime-launch-plan.md, slice C, "Built: C"). Bought from the M menu (Shop,
/// Drugs) and placed in front of the buyer like the weed pots: owned, prop protection applies, only the owner moves it,
/// anyone can shoot it apart. Session only.
///
/// E adds the supplies one at a time from the pockets (<see cref="DrugCatalog.Pseudoephedrine"/>, <see cref="DrugCatalog.LabChemicals"/>,
/// <see cref="DrugCatalog.GasCanister"/>, a short pour each); then a shake to mix them (MethLab.Process.cs). Then the heat game: holding E opens the burner, letting go
/// closes it, and the burner takes a moment to come up and die down, so the heat overshoots. The batch cooks while
/// the temperature is between <see cref="TempLow"/> and <see cref="TempHigh"/> for <see cref="CookMinutes"/>. Too hot
/// cooks on but spoils purity (fewer bags) and fills a danger gauge; when it's full the lab catches fire and blows up
/// <see cref="FuseSeconds"/> later (an explosion, a 911 alarm, the lab gone). Too cold stalls the cook, and a batch
/// left cold for <see cref="ColdRuinSeconds"/> spoils. Late in the cook the batch makes its own heat
/// (<see cref="Exotherm"/>). After the cook (MethLab.Process.cs, 2026-12-14: "you poured it out onto sheets and you
/// put those sheets into cooling racks and then you had to crack the sheets"): hold E to pour it into trays without
/// spilling; the trays become props (<see cref="MethTray"/>) you carry to the cooling rack beside the lab (MethLab.Rack.cs),
/// back to the table to smash, and bag: <see cref="Yield"/> times the purity (less what was spilled) as meth (illegal,
/// <see cref="Contraband.Give"/>), shared between the trays.
///
/// Police: smoke rises from a lab while it cooks, officers within <see cref="SmellRadius"/> are told they smell it,
/// and an officer's E seizes the lab for <see cref="RaidBounty"/>. A hot lab that's shot apart explodes.
///
/// Looks: the networked object is a stock old oven (the collider); each peer adds the dressing, smoke, fire and a status
/// glow locally (<see cref="MethLabVisual"/>).
/// </summary>
public sealed partial class MethLab : Component, Component.IPressable, IPhysgunEvent, Component.IDamageable
{
	/// <summary>Stock model and collider: Facepunch's old oven (the food cart uses it too; the dressing tells them apart).</summary>
	public const string StockLabModel = "models/sbox/kitchen/kitchen_work_counter_03/kitchen_work_counter_03.vmdl"; // a steel work table (2026-12-14): the old oven's textures render broken blue

	public const float UseReach = 150f;

	/// <summary>Room temperature, the lowest a lab gets. Display units are made up ("°"), not a real recipe.</summary>
	public const float Ambient = 70f;

	// ---- convars (Section "Crime") ----

	[Title( "Meth: Lab Price" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 150 ), Range( 0, 20000 ), Step( 50 )]
	[ConVar( "bongo.meth.lab_price", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Price of a meth lab in the Meth Cook's shop." )]
	public static int LabPrice { get; set; } = 1000;

	[Title( "Meth: Pseudoephedrine Price" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 151 ), Range( 0, 5000 ), Step( 5 )]
	[ConVar( "bongo.meth.pseudo_price", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Price of a pack of pseudoephedrine (bongo.meth.supply_pack of them)." )]
	public static int PseudoPrice { get; set; } = 60;

	[Title( "Meth: Lab Chemicals Price" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 152 ), Range( 0, 5000 ), Step( 5 )]
	[ConVar( "bongo.meth.chemicals_price", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Price of a pack of lab chemicals." )]
	public static int ChemicalsPrice { get; set; } = 50;

	[Title( "Meth: Gas Canister Price" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 153 ), Range( 0, 5000 ), Step( 5 )]
	[ConVar( "bongo.meth.gas_price", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Price of a pack of gas canisters." )]
	public static int GasPrice { get; set; } = 40;

	[Title( "Meth: Supplies Per Pack" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 154 ), Range( 1, 20 ), Step( 1 )]
	[ConVar( "bongo.meth.supply_pack", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "How many of a supply one purchase gives." )]
	public static int SupplyPack { get; set; } = 1;

	[Title( "Meth: Supplies Per Batch" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 155 ), Range( 1, 10 ), Step( 1 )]
	[ConVar( "bongo.meth.supplies_per_batch", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "How many of each of the three supplies one batch uses." )]
	public static int SuppliesPerBatch { get; set; } = 1;

	[Title( "Meth: Yield" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 156 ), Range( 1, 50 ), Step( 1 )]
	[ConVar( "bongo.meth.yield", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Bags of meth from a perfect batch (times its purity, at least 1)." )]
	public static int Yield { get; set; } = 5;

	[Title( "Meth: Cook Minutes" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 157 ), Range( 0.25f, 30 ), Step( 0.25f )]
	[ConVar( "bongo.meth.cook_minutes", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Minutes a batch must spend at cooking heat (bongo.meth.temp_low and above)." )]
	public static float CookMinutes { get; set; } = 0.75f; // 4, then 1.5 ("way too long ... Maybe like two minutes at max ... Maybe less"), then 1 ("reduce the time on this to like one minute"), all 2026-12-14; 0.75 2026-12-15 ("a bit shorter (the heating part)")

	[Title( "Meth: Band Low" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 158 ), Range( 100, 400 ), Step( 5 )]
	[ConVar( "bongo.meth.temp_low", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Bottom of the cooking band (game degrees; the room is 70). Below it the cook stalls." )]
	public static float TempLow { get; set; } = 195f; // 2026-12-14 harder ("too gentle ... very, very easy")

	[Title( "Meth: Band High" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 159 ), Range( 110, 500 ), Step( 5 )]
	[ConVar( "bongo.meth.temp_high", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Top of the cooking band. Above it purity drops and the danger gauge fills." )]
	public static float TempHigh { get; set; } = 220f; // 2026-12-14 harder ("too gentle ... very, very easy")

	[Title( "Meth: Burner Heat" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 160 ), Range( 1, 200 ), Step( 1 )]
	[ConVar( "bongo.meth.heat_rate", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Degrees a second the burner adds when fully open (holding E)." )]
	public static float HeatRate { get; set; } = 40f;

	[Title( "Meth: Cooling" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 161 ), Range( 0.01f, 1 ), Step( 0.01f )]
	[ConVar( "bongo.meth.cool_rate", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Heat lost each second, as a share of how far above the room the lab is (0.1: 13 degrees a second at 200)." )]
	public static float CoolRate { get; set; } = 0.1f;

	[Title( "Meth: Burner Lag" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 162 ), Range( 0, 10 ), Step( 0.1f )]
	[ConVar( "bongo.meth.burner_lag", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds the burner takes to die down after letting go of E (comes up twice as fast). The overshoot that makes it a game." )]
	public static float BurnerLag { get; set; } = 2f; // 2026-12-14 harder ("too gentle ... very, very easy")

	[Title( "Meth: Heat Wobble" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 163 ), Range( 0, 50 ), Step( 0.5f )]
	[ConVar( "bongo.meth.wobble", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Random drift of a cooking batch, up to this many degrees a second either way, changing every couple of seconds." )]
	public static float Wobble { get; set; } = 10f; // 2026-12-14 harder ("too gentle ... very, very easy")

	[Title( "Meth: Runaway Heat" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 164 ), Range( 0, 50 ), Step( 0.5f )]
	[ConVar( "bongo.meth.exotherm", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Degrees a second a batch adds by itself at the end of the cook, rising from nothing at the halfway mark." )]
	public static float Exotherm { get; set; } = 8f;

	[Title( "Meth: Overheat Seconds" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 165 ), Range( 1, 120 ), Step( 0.5f )]
	[ConVar( "bongo.meth.overheat_seconds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds just over the band before the lab catches fire (sooner the hotter it is; the gauge drains at half speed in the band)." )]
	public static float OverheatSeconds { get; set; } = 10f;

	[Title( "Meth: Fire Fuse" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 166 ), Range( 0, 60 ), Step( 0.5f )]
	[ConVar( "bongo.meth.fuse_seconds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds a burning lab takes to explode. Time to run." )]
	public static float FuseSeconds { get; set; } = 6f;

	[Title( "Meth: Purity Loss" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 167 ), Range( 0, 0.5f ), Step( 0.005f )]
	[ConVar( "bongo.meth.purity_loss", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Purity lost each second over the band (0.02: 2% a second). The yield is scaled by purity." )]
	public static float PurityLoss { get; set; } = 0.04f; // 2026-12-14 harder ("too gentle ... very, very easy")

	[Title( "Meth: Cold Ruin Seconds" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 168 ), Range( 5, 600 ), Step( 5 )]
	[ConVar( "bongo.meth.cold_ruin_seconds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds a started batch can sit below the band before it spoils (the gauge drains twice as fast at heat)." )]
	public static float ColdRuinSeconds { get; set; } = 25f; // 2026-12-14 harder ("too gentle ... very, very easy")

	[Title( "Meth: Cold Cook Speed" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 169 ), Range( 0, 1 ), Step( 0.05f )]
	[ConVar( "bongo.meth.cold_speed", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "How fast a batch cooks below the band, against full speed (0: it stalls)." )]
	public static float ColdSpeed { get; set; } = 0f;

	[Title( "Meth: Max Labs" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 170 ), Range( 1, 10 ), Step( 1 )]
	[ConVar( "bongo.meth.max_labs", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Meth labs each player may have out." )]
	public static int MaxLabs { get; set; } = 2;

	[Title( "Meth: Lab Health" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 171 ), Range( 1, 2000 ), Step( 5 )]
	[ConVar( "bongo.meth.lab_health", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Damage a meth lab takes before it breaks." )]
	public static float LabHealth { get; set; } = 100f;

	[Title( "Meth: Hot Lab Explodes When Broken" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 172 )]
	[ConVar( "bongo.meth.shot_explodes", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "A lab broken by damage while a batch in it is at cooking heat explodes." )]
	public static bool ShotExplodes { get; set; } = true;

	[Title( "Meth: Blast Radius" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 173 ), Range( 0, 2000 ), Step( 10 )]
	[ConVar( "bongo.meth.blast_radius", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Reach of a lab explosion (units)." )]
	public static float BlastRadius { get; set; } = 300f;

	[Title( "Meth: Blast Damage" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 174 ), Range( 0, 1000 ), Step( 5 )]
	[ConVar( "bongo.meth.blast_damage", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Damage at the centre of a lab explosion." )]
	public static float BlastDamage { get; set; } = 120f;

	[Title( "Meth: Explosion Calls 911" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 175 )]
	[ConVar( "bongo.meth.blast_alarm", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "A lab explosion sends police an automatic 911 alarm at the spot." )]
	public static bool BlastAlarm { get; set; } = true;

	[Title( "Meth: Raid Bounty" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 176 ), Range( 0, 10000 ), Step( 10 )]
	[ConVar( "bongo.meth.raid_bounty", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "What an officer gets for seizing a meth lab (E on it)." )]
	public static int RaidBounty { get; set; } = 250;

	[Title( "Meth: Smell Radius" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 177 ), Range( 0, 5000 ), Step( 25 )]
	[ConVar( "bongo.meth.smell_radius", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Officers this close to a cooking lab (units) are told they smell chemicals. 0: off." )]
	public static float SmellRadius { get; set; } = 800f;

	[Title( "Meth: Smell Interval" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 178 ), Range( 5, 600 ), Step( 5 )]
	[ConVar( "bongo.meth.smell_seconds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds between a cooking lab's smell notices to nearby officers." )]
	public static float SmellSeconds { get; set; } = 45f;

	[Title( "Meth: Criminals Can Steal Batches" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 179 )]
	[ConVar( "bongo.meth.steal_batch", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Any criminal job can bag a finished batch in someone else's lab (the owner is told)." )]
	public static bool StealBatch { get; set; } = true;

	/// <summary>This machine only: the lab's status glow (a small point light without shadows).</summary>
	[ConVar( "bongo.meth.lab_glow", ConVarFlags.Saved, Help = "Draw the meth labs' status glow (1) or not (0). This machine only." )]
	public static bool Glow { get; set; } = true;

	// ---- state (host truth, synced) ----

	/// <summary>Where the batch is (<see cref="State"/> adds the fire on top).</summary>
	[Sync( SyncFlags.FromHost )] public MethLabState Stage { get; set; } = MethLabState.Empty;
	[Sync( SyncFlags.FromHost )] public bool OnFire { get; set; }

	/// <summary>Someone is holding E on it right now (the burner is opening).</summary>
	[Sync( SyncFlags.FromHost )] public bool Heating { get; set; }

	[Sync( SyncFlags.FromHost )] public float Temperature { get; set; } = Ambient;

	/// <summary>0 to 1: the cook.</summary>
	[Sync( SyncFlags.FromHost )] public float Progress { get; set; }

	/// <summary>0 to 1: overheating; at 1 the lab catches fire.</summary>
	[Sync( SyncFlags.FromHost )] public float Danger { get; set; }

	/// <summary>0 to 1: a started batch sitting cold; at 1 it spoils.</summary>
	[Sync( SyncFlags.FromHost )] public float Chill { get; set; }

	/// <summary>0.2 to 1: the yield's scale.</summary>
	[Sync( SyncFlags.FromHost )] public float Purity { get; set; } = 1f;

	/// <summary>Bags waiting in a finished batch.</summary>
	[Sync( SyncFlags.FromHost )] public int BatchYield { get; set; }

	/// <summary>Seconds left before a burning lab explodes.</summary>
	[Sync( SyncFlags.FromHost )] public float FuseLeft { get; set; }

	[Sync( SyncFlags.FromHost )] public float Health { get; set; } = 100f;

	public MethLabState State => OnFire ? MethLabState.Burning : Stage;

	/// <summary>A batch is in (cooking or later), not just some supplies.</summary>
	public bool Loaded => Stage is MethLabState.Mixing or MethLabState.Cooking or MethLabState.Pouring or MethLabState.Done;

	/// <summary>The heat game is on.</summary>
	public bool Cooking => Stage == MethLabState.Cooking;

	/// <summary>Ready to bag.</summary>
	public bool Ready => Stage == MethLabState.Done;

	public Connection Owner => GameObject.GetComponent<Ownable>()?.Owner;

	public static float BandLow => MathF.Min( TempLow, TempHigh - 5f );
	public static float BandHigh => MathF.Max( TempHigh, TempLow + 5f );

	public bool TooHot => Temperature > BandHigh;
	public bool TooCold => Temperature < BandLow;

	bool _broken;
	float _burner;
	float _wobble;
	float _wobbleTarget;
	RealTimeSince _sinceWobble;
	RealTimeSince _sinceSmell;
	/// <summary>Who holds E on it (the burner while cooking, the pour while pouring), kept alive by re-sent requests.</summary>
	Connection _holder;
	RealTimeUntil _holdFor;

	// presser's machine: holding E to heat or pour
	bool _holding;
	RealTimeSince _sinceHoldSent;

	// ---- host: the cook ----

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost || IsProxy || _broken || GameObject.IsDestroyed ) return;

		var dt = Time.Delta;
		if ( dt <= 0f ) return;

		if ( OnFire )
		{
			if ( Heating ) Heating = false;
			Temperature += 30f * dt;
			FuseLeft = MathF.Max( 0f, FuseLeft - dt );
			if ( FuseLeft <= 0f )
				Explode( "caught fire" );
			return;
		}

		var cooking = Stage == MethLabState.Cooking;
		var holding = (cooking || Stage is MethLabState.Pouring or MethLabState.Mixing) && _holder is not null && _holdFor > 0f;
		if ( !holding ) _holder = null;
		var heating = cooking && holding;
		if ( Heating != heating ) Heating = heating;

		// the burner lags behind the key: up in half the lag, down in the lag
		var lag = MathF.Max( 0.05f, BurnerLag );
		_burner = heating ? MathF.Min( 1f, _burner + dt / (lag * 0.5f) ) : MathF.Max( 0f, _burner - dt / lag );

		if ( _sinceWobble > 2f )
		{
			_sinceWobble = 0;
			_wobbleTarget = Game.Random.Float( -1f, 1f ) * Wobble;
		}
		_wobble = _wobble.LerpTo( _wobbleTarget, MathF.Min( 1f, dt * 1.5f ) );

		var self = cooking ? _wobble + (Progress > 0.5f ? Exotherm * (Progress - 0.5f) * 2f : 0f) : 0f;
		var change = _burner * HeatRate - MathF.Max( 0f, CoolRate ) * (Temperature - Ambient) + self;
		Temperature = Math.Clamp( Temperature + change * dt, Ambient, 999f );

		if ( !cooking )
		{
			if ( Danger > 0f ) Danger = MathF.Max( 0f, Danger - dt / MathF.Max( 1f, OverheatSeconds ) );
			if ( Chill > 0f ) Chill = 0f;
			UpdateProcess( dt, holding );
			return;
		}

		var low = BandLow;
		var high = BandHigh;
		var rate = 1f / (MathF.Max( 0.05f, CookMinutes ) * 60f);
		var overheat = MathF.Max( 0.5f, OverheatSeconds );

		if ( Temperature > high )
		{
			// still cooks, but spoils and heads for a fire, faster the hotter
			Progress += rate * dt;
			Danger += dt / overheat * (1f + (Temperature - high) / MathF.Max( 5f, high - low ));
			Purity = MathF.Max( 0.2f, Purity - MathF.Max( 0f, PurityLoss ) * dt );
		}
		else if ( Temperature >= low )
		{
			Progress += rate * dt;
			Danger = MathF.Max( 0f, Danger - dt / (overheat * 2f) );
			Chill = MathF.Max( 0f, Chill - dt * 2f / MathF.Max( 1f, ColdRuinSeconds ) );
		}
		else
		{
			Progress += rate * Math.Clamp( ColdSpeed, 0f, 1f ) * dt;
			Danger = MathF.Max( 0f, Danger - dt / (overheat * 2f) );
			if ( Progress > 0f )
			{
				Chill += dt / MathF.Max( 1f, ColdRuinSeconds );
				// a started batch going cold spoils too, at half the overheat rate (it only stalled before, 2026-12-14)
				Purity = MathF.Max( 0.2f, Purity - MathF.Max( 0f, PurityLoss ) * 0.5f * dt );
			}
		}

		if ( Danger >= 1f )
		{
			Ignite();
			return;
		}

		if ( Chill >= 1f )
		{
			Spoil();
			return;
		}

		if ( Progress >= 1f )
		{
			Finish();
			return;
		}

		if ( Temperature >= low && _sinceSmell > MathF.Max( 5f, SmellSeconds ) )
		{
			_sinceSmell = 0;
			TellOfficersNearby();
		}
	}

	void Ignite()
	{
		OnFire = true;
		Heating = false;
		_holder = null;
		FuseLeft = MathF.Max( 0f, FuseSeconds );
		Danger = 1f;

		Log.Info( $"[Drugs] A meth lab owned by {Owner?.DisplayName} caught fire at {WorldPosition}" );
		if ( Owner is { } owner )
			Tell( owner, "local_fire_department", Color.Red, "Your meth lab caught fire! It's going to blow: get away!", 5f );

		// anyone standing near it gets the same warning
		foreach ( var data in PlayerData.All )
		{
			if ( !data.IsValid() || data.Network.Owner is not { } to || to == Owner ) continue;
			if ( data.Player is { } player && player.IsValid() && player.WorldPosition.Distance( WorldPosition ) < MathF.Max( 200f, BlastRadius * 1.5f ) )
				Tell( to, "local_fire_department", Color.Red, "Something's on fire nearby. It smells like chemicals...", 4f );
		}
	}

	void Spoil()
	{
		Log.Info( $"[Drugs] A meth batch owned by {Owner?.DisplayName} went cold and spoiled" );
		ResetBatch();
		if ( Owner is { } owner )
			Tell( owner, "ac_unit", Color.Orange, "Your meth batch sat cold too long and spoiled.", 4f );
	}

	void Finish()
	{
		Progress = 1f;
		Heating = false;
		_holder = null;
		BatchYield = ComputeYield();

		Log.Info( $"[Drugs] A meth batch owned by {Owner?.DisplayName} finished cooking: {BatchYield} bags, purity {Purity:P0}" );

		if ( !FullProcess )
		{
			Stage = MethLabState.Done;
			if ( Owner is { } done )
				Tell( done, "science", Color.Green, $"Your batch is done: {BatchYield} bags ({(int)MathF.Round( Purity * 100f )}% pure). E on the lab to bag it.", 5f );
			return;
		}

		StartPouring();
		if ( Owner is { } owner )
			Tell( owner, "science", Color.Green, $"Cooked ({(int)MathF.Round( Purity * 100f )}% pure). Hold E to pour it into the trays; tip it too far and it spills.", 5f );
	}

	void ResetBatch()
	{
		Stage = MethLabState.Empty;
		Heating = false;
		_holder = null;
		Progress = 0f;
		Danger = 0f;
		Chill = 0f;
		Purity = 1f;
		BatchYield = 0;
		ResetProcess();
	}

	void TellOfficersNearby()
	{
		var radius = SmellRadius;
		if ( radius <= 0f ) return;

		foreach ( var data in PlayerData.All )
		{
			if ( !data.IsValid() || !CitySystem.IsOfficer( data ) || data.Network.Owner is not { } to ) continue;
			if ( data.Player is not { } player || !player.IsValid() ) continue;

			var distance = player.WorldPosition.Distance( WorldPosition );
			if ( distance > radius ) continue;

			var metres = (int)MathF.Max( 5f, MathF.Round( distance * 0.0254f / 5f ) * 5f );
			Tell( to, "science", Color.Yellow, $"You smell chemicals cooking somewhere close (about {metres} m). Look for smoke.", 5f );
		}
	}

	/// <summary>Host: the blast. Damage around it, a 911 alarm, the lab gone.</summary>
	void Explode( string why )
	{
		if ( _broken ) return;
		_broken = true;

		var position = WorldPosition + Vector3.Up * 24f;
		Log.Info( $"[Drugs] A meth lab owned by {Owner?.DisplayName} exploded at {WorldPosition} ({why})" );

		if ( BlastRadius > 0f )
		{
			Explosion.Spawn( new ExplosionEvent
			{
				Source = GameObject,
				Attacker = GameObject,
				Position = position,
				Rotation = WorldRotation,
				Radius = BlastRadius,
				Damage = MathF.Max( 0f, BlastDamage ),
				ForceScale = 1.5f,
			} );
		}

		if ( BlastAlarm )
			EmergencyCalls.Current?.PlaceAlarm( "Explosion", "Explosion reported. Neighbours smelled chemicals before it went up.", WorldPosition );

		if ( Owner is { } owner )
			Tell( owner, "warning", Color.Red, "Your meth lab exploded.", 5f );

		GameObject.Destroy();
	}

	// ---- pressing ----

	static Player GetPlayer( IPressable.Event e ) => e.Source.IsValid() ? e.Source.GameObject.Root.GetComponent<Player>() : null;

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e )
	{
		var data = GetPlayer( e )?.PlayerData;

		if ( OnFire )
			return new IPressable.Tooltip( "Meth lab ON FIRE", "local_fire_department", $"It's going to blow in {(int)MathF.Ceiling( FuseLeft )} s. Get away!" );

		if ( CitySystem.IsOfficer( data ) )
			return new IPressable.Tooltip( "Seize meth lab", "gavel", $"{(Loaded ? (Ready ? "A finished batch inside. " : "A batch cooking. ") : "")}E: seize it (+{MoneyFormatter.Format( Math.Max( 0, RaidBounty ) )})" );

		// the gauge under the crosshair already says the rest: the prompt is just the verb (2026-12-14: it
		// repeated the gauge with a text bar "[####----]")
		if ( FindLocalFocus() == this )
			return new IPressable.Tooltip( ShortPrompt( data ), "science", "" );

		var temp = $"{(int)Temperature}°";
		var band = $"{(int)BandLow}-{(int)BandHigh}°";
		var pure = $"{(int)MathF.Round( Purity * 100f )}% pure";
		return State switch
		{
			MethLabState.Done => new IPressable.Tooltip( "Meth ready", "science", $"{BatchYield} bags, {pure}. E: bag it" ),
			MethLabState.Cooking => new IPressable.Tooltip( $"Cooking meth {(int)(Progress * 100f)}%", "science",
				$"{temp} {(TooHot ? "TOO HOT, let go" : TooCold ? "too cold" : "good")} (keep {band}). Hold E: heat" ),
			MethLabState.Mixing => new IPressable.Tooltip( $"Mixing meth {(int)(Mix * 100f)}%", "science", "Hold E and move the mouse side to side: shake" ),
			MethLabState.Pouring => new IPressable.Tooltip( $"Pouring meth {(int)(Poured * 100f)}%", "science", $"{pure}. Hold E: pour" ),
			MethLabState.Loading => new IPressable.Tooltip( "Meth lab", "science", $"{SupplyCount} of 3 supplies in. E: add the next" ),
			_ => new IPressable.Tooltip( "Meth lab", "science",
				$"Empty. E: add the supplies ({SuppliesPerBatch} each of pseudoephedrine, lab chemicals, gas canister; Meth Cook)" ),
		};
	}

	bool IPressable.CanPress( IPressable.Event e ) => GetPlayer( e ) is { } player && !player.IsDowned && player.Health > 0;

	/// <summary>On the presser's machine: whether this press is a hold (the burner, the pour) rather than a use.</summary>
	bool WantsHold( Player player )
	{
		var data = player?.PlayerData;
		return (Stage is MethLabState.Cooking or MethLabState.Pouring or MethLabState.Mixing) && !OnFire && data.IsValid() && !CitySystem.IsOfficer( data ) && DrugCatalog.IsMethCook( data );
	}

	bool IPressable.Press( IPressable.Event e )
	{
		var player = GetPlayer( e );
		_holding = false;
		if ( !player.IsValid() || player.IsProxy ) return true;

		if ( WantsHold( player ) )
		{
			_holding = true;
			_sinceHoldSent = 0;
			RequestHold( true );
			return true;
		}

		RequestUse();
		return true;
	}

	bool IPressable.Pressing( IPressable.Event e )
	{
		if ( !_holding ) return false;

		// shaking: the mouse strokes are measured and sent instead (RequestShake keeps the hold alive)
		if ( Stage == MethLabState.Mixing )
		{
			PressingShake();
			return true;
		}

		// keep the burner open (the flask tipping): the host lets go on its own if these stop coming
		if ( _sinceHoldSent > 0.2f )
		{
			_sinceHoldSent = 0;
			RequestHold( true );
		}

		return true;
	}

	void IPressable.Release( IPressable.Event e )
	{
		if ( _holding )
			RequestHold( false );

		_holding = false;
		StopShake();
	}

	void Tell( Connection to, string icon, Color color, string text, float seconds = 3f )
	{
		if ( to is not null )
			Notices.SendNotice( to, icon, color, text, seconds );
	}

	/// <summary>The presser holds (true) or lets go of (false) the burner, or the pour. Re-sent while held; it lets go on its own after 0.6 s.</summary>
	[Rpc.Host]
	public void RequestHold( bool on )
	{
		var caller = Rpc.Caller;
		if ( caller is null || _broken || GameObject.IsDestroyed ) return;

		if ( !on )
		{
			if ( _holder == caller ) { _holdFor = 0; _shakeSpeed = 0f; }
			return;
		}

		var data = PlayerData.For( caller );
		var player = data.IsValid() ? data.Player : null;
		if ( !player.IsValid() || player.Health <= 0 || player.IsDowned || data.IsJailed ) return;
		if ( player.WorldPosition.Distance( WorldPosition ) > UseReach + 50f ) return;
		if ( !(Stage is MethLabState.Cooking or MethLabState.Pouring or MethLabState.Mixing) || OnFire || CitySystem.IsOfficer( data ) || !DrugCatalog.IsMethCook( data ) ) return;

		if ( !GameObject.HasAccess( caller ) )
		{
			// tell once per press, not on every keep-alive
			if ( _holder != caller && _holdFor <= 0f )
				Tell( caller, "block", Color.Orange, "That isn't your lab." );
			return;
		}

		if ( _holder != caller ) _shakeSpeed = 0f;
		_holder = caller;
		_holdFor = 0.6f;
	}

	/// <summary>The presser asks for whatever comes next: seize (police), add a supply, the next step, bag.</summary>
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

		if ( OnFire )
		{
			Tell( caller, "local_fire_department", Color.Red, "It's on fire. Get away from it!" );
			return;
		}

		if ( CitySystem.IsOfficer( data ) )
		{
			Seize( data );
			return;
		}

		if ( State == MethLabState.Done )
		{
			Bag( data, caller, mine );
			return;
		}

		if ( !DrugCatalog.IsMethCook( data ) ) { Tell( caller, "block", Color.Orange, Stage is MethLabState.Empty ? "Only Meth Cooks cook here (M menu, Jobs)." : "Only Meth Cooks know how to run this." ); return; }
		if ( !mine ) { Tell( caller, "block", Color.Orange, "That isn't your lab." ); return; }

		switch ( State )
		{
			case MethLabState.Empty:
			case MethLabState.Loading:
				AddSupply( data, caller );
				return;

			case MethLabState.Mixing:
				Tell( caller, "info", Color.Yellow, $"Mixed {(int)(Mix * 100f)}%. Hold E and move the mouse side to side to shake it." );
				return;

			case MethLabState.Pouring:
				Tell( caller, "info", Color.Yellow, $"Poured {(int)(Poured * 100f)}%. Hold E to tip the flask; past the line it spills." );
				return;

			default:
				Tell( caller, "info", Color.Yellow, $"Cooking: {(int)(Progress * 100f)}%, {(int)Temperature}°. Hold E to heat; keep it at {(int)BandLow}-{(int)BandHigh}°." );
				return;
		}
	}

	void Bag( PlayerData data, Connection caller, bool mine )
	{
		var stealing = !mine;
		if ( stealing && !(StealBatch && CrimeSystem.IsCriminal( data )) )
		{
			Tell( caller, "block", Color.Orange, "That isn't your lab." );
			return;
		}

		var count = Math.Max( 1, BatchYield );
		if ( !Contraband.CanGive( data, DrugCatalog.Meth, count ) )
		{
			Tell( caller, "block", Color.Orange, "Your pockets are full." );
			return;
		}

		Contraband.Give( data, DrugCatalog.Meth, count );
		ResetBatch();

		Log.Info( $"[Drugs] {data.SteamId} {data.DisplayName} bagged {count} meth{(stealing ? $" from a lab owned by {Owner?.DisplayName}" : "")}" );
		Tell( caller, "science", Color.Green, $"Bagged {count} meth (pockets, I). Sell it to the drug buyer: /dealer.", 4f );

		if ( stealing && Owner is { } owner && owner != caller )
			Tell( owner, "warning", Color.Orange, "Someone bagged the batch in your meth lab.", 4f );
	}

	void Seize( PlayerData officer )
	{
		_broken = true;

		// the trays on its rack and table go with it
		var trays = MethTray.AtLab( this );
		foreach ( var tray in trays ) tray.Remove();

		var bounty = Math.Max( 0, RaidBounty ) + trays.Count * Math.Max( 0, TrayBounty );
		if ( bounty > 0 )
			officer.GiveMoney( bounty );

		Log.Info( $"[Drugs] {officer.SteamId} {officer.DisplayName} seized a meth lab owned by {Owner?.DisplayName} (batch: {State}, {trays.Count} trays, bounty {bounty})" );
		var what = trays.Count > 0 ? $"Meth lab and {trays.Count} tray{(trays.Count == 1 ? "" : "s")} seized" : "Meth lab seized";
		Tell( officer.Network.Owner, "gavel", Color.Green, bounty > 0 ? $"{what}: +{MoneyFormatter.Format( bounty )}." : $"{what}.", 4f );
		if ( Owner is { } owner )
			Tell( owner, "warning", Color.Red, "Police seized one of your meth labs.", 4f );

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

		// a hot batch (or a burning lab) goes up when it's smashed
		if ( OnFire || (ShotExplodes && Cooking && Temperature >= BandLow) )
		{
			Explode( "broken while hot" );
			return;
		}

		_broken = true;
		if ( Owner is { } owner )
			Tell( owner, "warning", Color.Orange, "One of your meth labs was smashed.", 4f );

		CookStation.PlayBreakEffects( WorldPosition );
		GameObject.Destroy();
	}

	// ---- spawning and counting ----

	public static int CountOwned( Connection owner )
	{
		if ( owner is null || Game.ActiveScene is null ) return 0;
		return Game.ActiveScene.GetAll<MethLab>().Count( x => x.IsValid() && x.Owner == owner );
	}

	/// <summary>Host: an empty lab of the player's on whatever they look at (as the weed pots are placed).</summary>
	public static bool TrySpawn( Player owner )
	{
		if ( !Networking.IsHost || !owner.IsValid() ) return false;

		var go = CookStation.SpawnProp( owner, StockLabModel, Color.White, "Meth lab" );
		if ( go is null ) return false;

		var lab = go.Components.Create<MethLab>();
		lab.Health = LabHealth;
		go.Components.Create<MethLabVisual>();

		go.Enabled = true;
		go.NetworkSpawn();
		return true;
	}

	/// <summary>
	/// On this peer: the lab the local player is working at, for the HUD (and the short use prompt): their own, empty
	/// ones too, or anyone's with something in it if they're a Meth Cook.
	/// </summary>
	public static MethLab FindLocalFocus( float reach = 220f )
	{
		var player = Player.FindLocalPlayer();
		if ( !player.IsValid() || Game.ActiveScene is null ) return null;

		var data = player.PlayerData;
		var cook = DrugCatalog.IsMethCook( data );
		var local = Connection.Local;

		return Game.ActiveScene.GetAll<MethLab>()
			.Where( x => x.IsValid() && (x.Owner == local || (cook && (x.Stage != MethLabState.Empty || x.OnFire))) )
			.Select( x => (lab: x, distance: x.WorldPosition.Distance( player.WorldPosition )) )
			.Where( x => x.distance <= reach )
			.OrderBy( x => x.distance )
			.Select( x => x.lab )
			.FirstOrDefault();
	}
}
