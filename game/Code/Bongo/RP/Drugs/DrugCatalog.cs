using Sandbox.UI;

/// <summary>One line of a drug job's gear in the M menu shop (<see cref="DrugCatalog.Gear"/>).</summary>
public sealed record DrugGear( string Id, string Title, string Description, string JobPath, string JobTitle, Func<int> Price );

/// <summary>
/// bongo.game drugs (docs/crime-launch-plan.md, slices A and B, "Built: A and B"): the items, who makes them and the
/// makers' gear. Items are code (no GameResource, so a code-only deploy ships them; docs/inventory-and-phone.md,
/// "Where it plugs in"). Weed and meth are <see cref="ItemDefinition.Illegal"/>: they sit in the pockets flagged
/// contraband, drop on death (<see cref="ContrabandStash"/>) and are seized on arrest or by a search
/// (<see cref="Contraband"/>). Seeds are legal.
///
/// Static tables: after merging a change to them, restart the editor before testing (DEVELOPING.md, "Static data survives
/// code reloads"). Every number is a convar.
/// </summary>
public static class DrugCatalog
{
	public const string Weed = "bongo/drugs/weed";
	public const string Meth = "bongo/drugs/meth";
	public const string WeedSeed = "bongo/drugs/weed_seed";

	/// <summary>Grow rooms: water for a <see cref="WaterReservoir"/> (legal), <see cref="WaterReservoir.JugLiters"/> each.</summary>
	public const string WaterJug = "bongo/drugs/water_jug";

	public const string WeedGrowerJobPath = "bongo/rp/jobs/weed_grower.jobdef";

	/// <summary>Slice C: the Meth Cook's job file (Drugs/MethLab.cs).</summary>
	public const string MethCookJobPath = "bongo/rp/jobs/meth_cook.jobdef";

	// the Meth Cook's supplies (legal to carry; a lab turns one of each into a batch)
	public const string Pseudoephedrine = "bongo/drugs/pseudoephedrine";
	public const string LabChemicals = "bongo/drugs/lab_chemicals";
	public const string GasCanister = "bongo/drugs/gas_canister";

	/// <summary>What one batch takes, <see cref="MethLab.SuppliesPerBatch"/> of each.</summary>
	public static readonly string[] MethSupplies = [Pseudoephedrine, LabChemicals, GasCanister];

	// gear ids (the shop line's Path)
	public const string SeedsGear = "bongo/drugs/gear/weed_seeds";
	public const string PotGear = "bongo/drugs/gear/weed_pot";
	public const string LightGear = "bongo/drugs/gear/grow_light";
	public const string BedGear = "bongo/drugs/gear/grow_bed";
	public const string ReservoirGear = "bongo/drugs/gear/water_reservoir";
	public const string JugGear = "bongo/drugs/gear/water_jugs";
	public const string LabGear = "bongo/drugs/gear/meth_lab";
	public const string PseudoGear = "bongo/drugs/gear/pseudoephedrine";
	public const string ChemicalsGear = "bongo/drugs/gear/lab_chemicals";
	public const string GasGear = "bongo/drugs/gear/gas_canister";

	// stock pictures for the pocket tiles (the cloud models' thumbnails aren't known to be renderable before they load)
	const string WeedThumb = "models/citizen_props/trashbag02.vmdl";
	const string MethThumb = "models/citizen_props/wineglass01.vmdl";
	const string SeedThumb = "models/citizen_props/chippacket01.vmdl";
	const string PseudoThumb = "models/citizen_props/cardboardbox01.vmdl";
	const string ChemicalsThumb = "models/sbox/industrial/petrol_can/petrol_can_01.vmdl";
	const string GasThumb = "models/sbox/industrial/gas_cylinder/gas_cylinder_01a.vmdl";
	const string JugThumb = "models/sbox/cemetery/watering_can/watering_can.vmdl";

	// ---- prices and amounts (Section "Crime" in the server settings) ----

	[Title( "Weed: Buyer Price" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 100 ), Range( 0, 2000 ), Step( 5 )]
	[ConVar( "bongo.drugs.weed_price", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "What the drug buyer pays for one bag of weed, before the police scale (bongo.drugs.police_scale)." )]
	public static int WeedPrice { get; set; } = 40;

	[Title( "Meth: Buyer Price" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 101 ), Range( 0, 5000 ), Step( 5 )]
	[ConVar( "bongo.drugs.meth_price", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "What the drug buyer pays for one bag of meth, before the police scale." )]
	public static int MethPrice { get; set; } = 120;

	[Title( "Drugs: Pay More With Police Online" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 102 )]
	[ConVar( "bongo.drugs.police_scale", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Drug sales pay the crime payout scale (1 + 0.5 per officer online, at most 2.5), like register robberies." )]
	public static bool PoliceScale { get; set; } = true;

	[Title( "Weed: Seed Pack Price" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 110 ), Range( 0, 5000 ), Step( 5 )]
	[ConVar( "bongo.weed.seed_price", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Price of a pack of weed seeds in the Weed Grower's shop." )]
	public static int SeedPackPrice { get; set; } = 120;

	[Title( "Weed: Seeds Per Pack" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 111 ), Range( 1, 50 ), Step( 1 )]
	[ConVar( "bongo.weed.seed_pack", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seeds in one pack." )]
	public static int SeedsPerPack { get; set; } = 4;

	[Title( "Weed: Pot Price" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 112 ), Range( 0, 5000 ), Step( 5 )]
	[ConVar( "bongo.weed.pot_price", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Price of a plant pot in the Weed Grower's shop." )]
	public static int PotPrice { get; set; } = 150;

	[Title( "Weed: Grow Light Price" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 113 ), Range( 0, 10000 ), Step( 10 )]
	[ConVar( "bongo.weed.light_price", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Price of a grow light in the Weed Grower's shop." )]
	public static int LightPrice { get; set; } = 600;

	/// <summary>Every drug job's gear, for the M menu's Drugs section (the Meth Cook's prices are on <see cref="MethLab"/>).</summary>
	public static readonly DrugGear[] Gear =
	[
		new( SeedsGear, "Weed seeds", "A pack of seeds. Press E on an empty pot of yours to plant one.", WeedGrowerJobPath, "Weed Grower", () => SeedPackPrice ),
		new( PotGear, "Plant pot", "Placed in front of you. Plant a seed, water it (E), and it grows through four stages in about 10 minutes. Harvest with E.", WeedGrowerJobPath, "Weed Grower", () => PotPrice ),
		new( LightGear, "Grow light", "Placed in front of you. Pots and grow bed plants near it grow faster.", WeedGrowerJobPath, "Weed Grower", () => LightPrice ),
		new( BedGear, "Grow bed", "A pallet with a grid of plant sites, placed in front of you. Plant with E (Shift+E plants them all). Needs a drip line from a water reservoir; lay several side by side for a grow room.", WeedGrowerJobPath, "Weed Grower", () => GrowBed.Price ),
		new( ReservoirGear, "Water reservoir", "A water drum, placed in front of you. Pour water jugs in (E), then run drip lines to your grow beds (E on it, then E on each bed).", WeedGrowerJobPath, "Weed Grower", () => WaterReservoir.ReservoirPrice ),
		new( JugGear, "Water jugs", "A pack of water jugs for your reservoir (E on it pours them in).", WeedGrowerJobPath, "Weed Grower", () => WaterReservoir.JugPackPrice ),
		new( LabGear, "Meth lab", "Placed in front of you. Load a batch (E with one of each supply), then hold E to heat it and keep it in the band until it's done. Too hot and it catches fire and explodes.", MethCookJobPath, "Meth Cook", () => MethLab.LabPrice ),
		new( PseudoGear, "Pseudoephedrine", "Cold pills, the batch's base. One of each of the three supplies makes a batch.", MethCookJobPath, "Meth Cook", () => MethLab.PseudoPrice ),
		new( ChemicalsGear, "Lab chemicals", "A jug of chemicals. One of each of the three supplies makes a batch.", MethCookJobPath, "Meth Cook", () => MethLab.ChemicalsPrice ),
		new( GasGear, "Gas canister", "Fuel for the lab's burner. One of each of the three supplies makes a batch.", MethCookJobPath, "Meth Cook", () => MethLab.GasPrice ),
	];

	static bool _registered;

	/// <summary>Registers the drug items with <see cref="ItemCatalog"/>. Cheap after the first call; every peer.</summary>
	public static void EnsureRegistered()
	{
		if ( _registered ) return;
		_registered = true;

		ItemCatalog.Register( new ItemDefinition
		{
			Id = Weed,
			Title = "Weed",
			Description = "A bag of weed. Illegal: police seize it, and it drops where you die. The drug buyer pays for it (/dealer).",
			Kind = ItemKind.Item,
			StackSize = 50,
			Thumb = $"thumb:{WeedThumb}",
			Illegal = true,
		} );

		ItemCatalog.Register( new ItemDefinition
		{
			Id = Meth,
			Title = "Meth",
			Description = "A bag of meth. Illegal: police seize it, and it drops where you die. The drug buyer pays well for it (/dealer).",
			Kind = ItemKind.Item,
			StackSize = 50,
			Thumb = $"thumb:{MethThumb}",
			Illegal = true,
		} );

		ItemCatalog.Register( new ItemDefinition
		{
			Id = WeedSeed,
			Title = "Weed Seeds",
			Description = "Plant one in a pot or grow bed of yours (E on it; Shift+E on a bed plants every empty site). Weed Growers only.",
			Kind = ItemKind.Item,
			StackSize = 20,
			Thumb = $"thumb:{SeedThumb}",
		} );

		ItemCatalog.Register( new ItemDefinition
		{
			Id = WaterJug,
			Title = "Water Jug",
			Description = "Water for a grow room's reservoir: E on the reservoir pours it in (Weed Growers).",
			Kind = ItemKind.Item,
			StackSize = 20,
			Thumb = $"thumb:{JugThumb}",
		} );

		// the Meth Cook's supplies: legal, so a search doesn't flag them (docs/crime-launch-plan.md, "Built: C")
		ItemCatalog.Register( new ItemDefinition
		{
			Id = Pseudoephedrine,
			Title = "Pseudoephedrine",
			Description = "Cold pills. A meth lab takes one of these, lab chemicals and a gas canister per batch (Meth Cooks).",
			Kind = ItemKind.Item,
			StackSize = 10,
			Thumb = $"thumb:{PseudoThumb}",
		} );

		ItemCatalog.Register( new ItemDefinition
		{
			Id = LabChemicals,
			Title = "Lab Chemicals",
			Description = "A jug of chemicals. A meth lab takes one per batch (Meth Cooks).",
			Kind = ItemKind.Item,
			StackSize = 10,
			Thumb = $"thumb:{ChemicalsThumb}",
		} );

		ItemCatalog.Register( new ItemDefinition
		{
			Id = GasCanister,
			Title = "Gas Canister",
			Description = "Fuel for a meth lab's burner. One per batch (Meth Cooks).",
			Kind = ItemKind.Item,
			StackSize = 10,
			Thumb = $"thumb:{GasThumb}",
		} );
	}

	public static bool IsDrug( string id ) =>
		string.Equals( id, Weed, StringComparison.OrdinalIgnoreCase ) || string.Equals( id, Meth, StringComparison.OrdinalIgnoreCase );

	/// <summary>What the buyer pays for one of this item right now (police scale included), or 0 if he doesn't buy it.</summary>
	public static int BuyerPrice( string id )
	{
		var basePrice = string.Equals( id, Weed, StringComparison.OrdinalIgnoreCase ) ? WeedPrice
			: string.Equals( id, Meth, StringComparison.OrdinalIgnoreCase ) ? MethPrice
			: 0;

		if ( basePrice <= 0 ) return 0;
		return (int)MathF.Round( basePrice * (PoliceScale ? CrimeSystem.PayoutScale() : 1f) );
	}

	// ---- jobs ----

	public static bool HasJob( PlayerData data, string jobPath, string title )
	{
		var job = data?.CurrentJob;
		if ( job is null ) return false;

		return string.Equals( job.ResourcePath, jobPath, StringComparison.OrdinalIgnoreCase )
			|| string.Equals( job.Title, title, StringComparison.OrdinalIgnoreCase );
	}

	public static bool IsWeedGrower( PlayerData data ) => HasJob( data, WeedGrowerJobPath, "Weed Grower" );

	public static bool IsMethCook( PlayerData data ) => HasJob( data, MethCookJobPath, "Meth Cook" );

	/// <summary>A drug job (Weed Grower, Meth Cook): the M menu's shop opens on Drugs for them.</summary>
	public static bool MakesDrugs( PlayerData data ) => IsWeedGrower( data ) || IsMethCook( data );

	static bool IsMethSupplyGear( string id ) => id is PseudoGear or ChemicalsGear or GasGear;

	static string SupplyOf( string gearId ) => gearId switch
	{
		PseudoGear => Pseudoephedrine,
		ChemicalsGear => LabChemicals,
		GasGear => GasCanister,
		_ => null,
	};

	// ---- the shop ----

	public static DrugGear FindGear( string id ) => Gear.FirstOrDefault( x => string.Equals( x.Id, id, StringComparison.OrdinalIgnoreCase ) );

	/// <summary>The M menu's Drugs section (<see cref="ShopItemKind.Drugs"/>). Built each time so prices follow the convars.</summary>
	public static IEnumerable<ShopItem> ShopItems => Gear.Select( x => new ShopItem( ShopItemKind.Drugs, x.Id, x.Title, x.Price(), x.Description ) );

	public static bool MayBuy( PlayerData data, DrugGear gear ) => gear is not null && HasJob( data, gear.JobPath, gear.JobTitle );

	/// <summary>"Yours out: 3 / 8", for the shop line.</summary>
	public static string GearLine( string id, Connection owner ) => id switch
	{
		PotGear => $"Pots out: {WeedPot.CountOwned( owner )} / {WeedPot.MaxPots}",
		LightGear => $"Lights out: {GrowLight.CountOwned( owner )} / {GrowLight.MaxLights}",
		SeedsGear => $"{SeedsPerPack} seeds a pack, into your pockets",
		BedGear => $"Beds out: {GrowBed.CountOwned( owner )} / {GrowBed.MaxBeds}; {Math.Clamp( GrowBed.BedCols, 1, 9 )}x{Math.Clamp( GrowBed.BedRows, 1, 9 )} sites each",
		ReservoirGear => $"Reservoirs out: {WaterReservoir.CountOwned( owner )} / {WaterReservoir.MaxReservoirs}; {(int)WaterReservoir.Capacity} L",
		JugGear => $"{WaterReservoir.JugsPerPack} jugs of {(int)WaterReservoir.JugLiters} L, into your pockets",
		LabGear => $"Labs out: {MethLab.CountOwned( owner )} / {MethLab.MaxLabs}",
		PseudoGear or ChemicalsGear or GasGear => $"{MethLab.SupplyPack} a pack, into your pockets; a batch takes {MethLab.SuppliesPerBatch}",
		_ => "",
	};

	/// <summary>Host: a drug job buys a line of its gear. Cash first, then the bank (as cook gear is paid).</summary>
	public static void TryBuyGear( PlayerData data, string id )
	{
		if ( !Networking.IsHost || !data.IsValid() || data.Network.Owner is not { } to ) return;

		var gear = FindGear( id );
		var player = data.Player;
		var price = gear?.Price() ?? 0;

		string reason = null;
		if ( gear is null ) reason = "That isn't sold here.";
		else if ( !player.IsValid() || player.Health <= 0 || player.IsDowned ) reason = "You need to be up for that.";
		else if ( data.IsJailed ) reason = "Not in jail.";
		else if ( !MayBuy( data, gear ) ) reason = $"{gear.JobTitle}s only. Take the job (M menu, Jobs).";
		else if ( FoodSystem.FundsFor( data ) < price ) reason = $"You need {MoneyFormatter.Format( price )} in cash or the bank.";
		else if ( gear.Id == PotGear && WeedPot.CountOwned( to ) >= WeedPot.MaxPots ) reason = $"You have {WeedPot.MaxPots} pots out already.";
		else if ( gear.Id == LightGear && GrowLight.CountOwned( to ) >= GrowLight.MaxLights ) reason = $"You have {GrowLight.MaxLights} grow lights out already.";
		else if ( gear.Id == SeedsGear && !data.CanFitInPockets( WeedSeed, Math.Max( 1, SeedsPerPack ) ) ) reason = "Your pockets are full.";
		else if ( gear.Id == BedGear && GrowBed.CountOwned( to ) >= GrowBed.MaxBeds ) reason = $"You have {GrowBed.MaxBeds} grow beds out already.";
		else if ( gear.Id == ReservoirGear && WaterReservoir.CountOwned( to ) >= WaterReservoir.MaxReservoirs ) reason = $"You have {WaterReservoir.MaxReservoirs} reservoirs out already.";
		else if ( gear.Id == JugGear && !data.CanFitInPockets( WaterJug, Math.Max( 1, WaterReservoir.JugsPerPack ) ) ) reason = "Your pockets are full.";
		else if ( gear.Id == LabGear && MethLab.CountOwned( to ) >= MethLab.MaxLabs ) reason = $"You have {MethLab.MaxLabs} meth labs out already.";
		else if ( IsMethSupplyGear( gear.Id ) && !data.CanFitInPockets( SupplyOf( gear.Id ), Math.Max( 1, MethLab.SupplyPack ) ) ) reason = "Your pockets are full.";

		if ( reason is not null )
		{
			Notices.SendNotice( to, "block", Color.Orange, reason, 3 );
			return;
		}

		if ( !PersonalVehicleSystem.TryPay( data, price, bankFirst: false ) ) return;

		var done = gear.Id switch
		{
			SeedsGear => data.AddToPockets( WeedSeed, Math.Max( 1, SeedsPerPack ) ) == 0,
			PotGear => WeedPot.TrySpawn( player ),
			LightGear => GrowLight.TrySpawn( player ),
			BedGear => GrowBed.TrySpawn( player ),
			ReservoirGear => WaterReservoir.TrySpawn( player ),
			JugGear => data.AddToPockets( WaterJug, Math.Max( 1, WaterReservoir.JugsPerPack ) ) == 0,
			LabGear => MethLab.TrySpawn( player ),
			PseudoGear or ChemicalsGear or GasGear => data.AddToPockets( SupplyOf( gear.Id ), Math.Max( 1, MethLab.SupplyPack ) ) == 0,
			_ => false,
		};

		if ( !done )
		{
			data.GiveMoney( price );
			Notices.SendNotice( to, "block", Color.Orange, "Couldn't do that here; you got your money back as cash.", 3 );
			return;
		}

		var where = gear.Id == SeedsGear || gear.Id == JugGear || IsMethSupplyGear( gear.Id ) ? ", in your pockets (I)" : ", in front of you";
		Notices.SendNotice( to, "$", Color.Green, $"{gear.Title}: {MoneyFormatter.Format( price )}{where}.", 3 );
	}
}
