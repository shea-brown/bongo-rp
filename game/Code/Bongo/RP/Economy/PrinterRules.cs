/// <summary>A per-printer upgrade (<see cref="MoneyPrinter"/>, bought in <c>PrinterPanel</c>).</summary>
public enum PrinterUpgrade
{
	/// <summary>Takes heat away faster.</summary>
	Cooling,

	/// <summary>Prints faster, makes more heat.</summary>
	Overclock,

	/// <summary>Holds more before it stops.</summary>
	Capacity,

	/// <summary>Quietens the printing hum.</summary>
	Silencer
}

/// <summary>
/// bongo.game: every number of the money printers, their upgrades, heat and racks (docs/jobs-crime-and-trade.md,
/// "Built: printer upgrades and racks"). All server settings under Crime, so we can tune them live. The printer
/// tiers' own .pdef numbers (25 a tick, 8,000 cap) are overridden here by the decided nerf (law research section 6:
/// 10 a tick, 1,500 cap), since changing the .pdef assets needs the editor and a publish; set either convar to 0 to
/// go back to the .pdef's.
///
/// Heat, in percent: a printing printer gains <see cref="HeatRate"/> a second (more per overclock level) and loses
/// <see cref="CoolRate"/> of its heat a second (more per cooling level, and in a rack), so it settles where the two
/// meet: a stock printer at 60%, one overclock level with no cooling at 84% (smoking, never burning), two levels with
/// no cooling above 100% (it burns within about 4 minutes). A full or switched-off printer only cools. Smoke from
/// <see cref="SmokeAt"/>, fire at 100%, broken <see cref="FireSeconds"/> later with its cash.
/// </summary>
public static class PrinterRules
{
	const ConVarFlags Flags = ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved;

	// ---- printing (orders 200-209) ----

	[Title( "Printers: Money Per Print" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 200 ), Range( 0, 500 ), Step( 1 )]
	[ConVar( "bongo.printer.print_amount", Flags, Help = "Money a printer adds each print, every tier (the tiers differ in how often). 0: each tier's own .pdef amount (25)." )]
	public static int PrintAmount { get; set; } = 10;

	[Title( "Printers: Capacity" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 201 ), Range( 0, 50000 ), Step( 100 )]
	[ConVar( "bongo.printer.capacity", Flags, Help = "Money a printer holds before it stops printing, before the Capacity upgrade. 0: each tier's own .pdef cap (8,000)." )]
	public static int Capacity { get; set; } = 1500;

	[Title( "Printers: Max Per Player" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 202 ), Range( 1, 20 ), Step( 1 )]
	[ConVar( "bongo.printer.max_owned", Flags, Help = "Money printers each player may own (racked ones count)." )]
	public static int MaxOwned { get; set; } = 5;

	[Title( "Printers: Hum" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 203 )]
	[ConVar( "bongo.printer.hum", Flags, Help = "Printers hum the whole time they print, so police and thieves can hear them (the Silencer upgrade quietens it). Off: the old hum that plays once when a printer appears." )]
	public static bool Hum { get; set; } = true;

	[Title( "Printers: Silenced Volume" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 204 ), Range( 0, 1 ), Step( 0.05f )]
	[ConVar( "bongo.printer.silencer_volume", Flags, Help = "How loud a printer with the Silencer hums, against a plain one (0: silent)." )]
	public static float SilencedVolume { get; set; } = 0.15f;

	// ---- heat (orders 210-219) ----

	[Title( "Printers: Heat Rate" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 210 ), Range( 0, 10 ), Step( 0.05f )]
	[ConVar( "bongo.printer.heat_rate", Flags, Help = "Heat (percent) a stock printer gains each second while it prints. 0 turns heat off." )]
	public static float HeatRate { get; set; } = 0.6f;

	[Title( "Printers: Cool Rate" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 211 ), Range( 0.001f, 0.2f ), Step( 0.001f )]
	[ConVar( "bongo.printer.cool_rate", Flags, Help = "Share of its heat a stock printer loses each second (0.01: 0.6 at 60%). A stock printer settles at heat_rate / cool_rate (60%)." )]
	public static float CoolRate { get; set; } = 0.01f;

	[Title( "Printers: Smoke At" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 212 ), Range( 10, 99 ), Step( 1 )]
	[ConVar( "bongo.printer.smoke_at", Flags, Help = "Heat (percent) from which a printer smokes (and its owner is warned). It catches fire at 100." )]
	public static float SmokeAt { get; set; } = 80f;

	[Title( "Printers: Fire Seconds" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 213 ), Range( 1, 120 ), Step( 1 )]
	[ConVar( "bongo.printer.fire_seconds", Flags, Help = "Seconds a printer burns before it breaks (its cash is lost)." )]
	public static float FireSeconds { get; set; } = 12f;

	[Title( "Printers: Overheat Notice" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 214 )]
	[ConVar( "bongo.printer.overheat_notice", Flags, Help = "Tell a printer's owner when it starts smoking and when it catches fire (never who attacked it)." )]
	public static bool OverheatNotice { get; set; } = true;

	// ---- upgrades (orders 220-239) ----

	[Title( "Printers: Cooling Levels" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 220 ), Range( 0, 5 ), Step( 1 )]
	[ConVar( "bongo.printer.cooling_levels", Flags, Help = "Cooling upgrade levels a printer can take (0: not sold)." )]
	public static int CoolingLevels { get; set; } = 3;

	[Title( "Printers: Cooling Price" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 221 ), Range( 0, 10000 ), Step( 25 )]
	[ConVar( "bongo.printer.cooling_price", Flags, Help = "Price of the first Cooling level; each level costs this times its number." )]
	public static int CoolingPrice { get; set; } = 300;

	[Title( "Printers: Cooling Per Level" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 222 ), Range( 0, 300 ), Step( 5 )]
	[ConVar( "bongo.printer.cooling_bonus", Flags, Help = "Percent more heat taken away per Cooling level." )]
	public static float CoolingBonus { get; set; } = 50f;

	[Title( "Printers: Overclock Levels" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 223 ), Range( 0, 5 ), Step( 1 )]
	[ConVar( "bongo.printer.overclock_levels", Flags, Help = "Overclock upgrade levels a printer can take (0: not sold)." )]
	public static int OverclockLevels { get; set; } = 3;

	[Title( "Printers: Overclock Price" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 224 ), Range( 0, 10000 ), Step( 25 )]
	[ConVar( "bongo.printer.overclock_price", Flags, Help = "Price of the first Overclock level; each level costs this times its number." )]
	public static int OverclockPrice { get; set; } = 400;

	[Title( "Printers: Overclock Speed" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 225 ), Range( 0, 200 ), Step( 5 )]
	[ConVar( "bongo.printer.overclock_speed", Flags, Help = "Percent faster printing per Overclock level." )]
	public static float OverclockSpeed { get; set; } = 25f;

	[Title( "Printers: Overclock Heat" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 226 ), Range( 0, 300 ), Step( 5 )]
	[ConVar( "bongo.printer.overclock_heat", Flags, Help = "Percent more heat made per Overclock level." )]
	public static float OverclockHeat { get; set; } = 40f;

	[Title( "Printers: Capacity Levels" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 227 ), Range( 0, 5 ), Step( 1 )]
	[ConVar( "bongo.printer.capacity_levels", Flags, Help = "Capacity upgrade levels a printer can take (0: not sold)." )]
	public static int CapacityLevels { get; set; } = 2;

	[Title( "Printers: Capacity Price" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 228 ), Range( 0, 10000 ), Step( 25 )]
	[ConVar( "bongo.printer.capacity_price", Flags, Help = "Price of the first Capacity level; each level costs this times its number." )]
	public static int CapacityPrice { get; set; } = 500;

	[Title( "Printers: Capacity Per Level" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 229 ), Range( 0, 500 ), Step( 5 )]
	[ConVar( "bongo.printer.capacity_bonus", Flags, Help = "Percent more a printer holds per Capacity level (50: 1,500, 2,250, 3,000)." )]
	public static float CapacityBonus { get; set; } = 50f;

	[Title( "Printers: Silencer Price" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 230 ), Range( 0, 10000 ), Step( 25 )]
	[ConVar( "bongo.printer.silencer_price", Flags, Help = "Price of the Silencer upgrade (one level). 0 still sells it, free." )]
	public static int SilencerPrice { get; set; } = 350;

	[Title( "Printers: Silencer Sold" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 231 )]
	[ConVar( "bongo.printer.silencer", Flags, Help = "Whether the Silencer upgrade is sold." )]
	public static bool SilencerSold { get; set; } = true;

	// ---- racks (orders 240-259) ----

	[Title( "Printer Racks: Price" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 240 ), Range( 0, 50000 ), Step( 50 )]
	[ConVar( "bongo.printer.rack_price", Flags, Help = "Price of a printer rack in the M shop (Printers)." )]
	public static int RackPrice { get; set; } = 1500;

	[Title( "Printer Racks: Per Player" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 241 ), Range( 0, 5 ), Step( 1 )]
	[ConVar( "bongo.printer.max_racks", Flags, Help = "Printer racks each player may own (0: racks aren't sold)." )]
	public static int MaxRacks { get; set; } = 1;

	[Title( "Printer Racks: Slots" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 242 ), Range( 1, 6 ), Step( 1 )]
	[ConVar( "bongo.printer.rack_slots", Flags, Help = "Printers one rack holds (fixed when the rack is placed)." )]
	public static int RackSlots { get; set; } = 4;

	[Title( "Printer Racks: Cooling" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 243 ), Range( 0, 300 ), Step( 5 )]
	[ConVar( "bongo.printer.rack_cooling", Flags, Help = "Percent more heat taken away from a printer in a rack (shared fans; 50 is a free Cooling level)." )]
	public static float RackCooling { get; set; } = 50f;

	[Title( "Printer Racks: Print Bonus" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 244 ), Range( 0, 200 ), Step( 5 )]
	[ConVar( "bongo.printer.rack_print_bonus", Flags, Help = "Percent faster printing for a printer in a rack." )]
	public static float RackPrintBonus { get; set; } = 10f;

	[Title( "Printer Racks: Health" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 245 ), Range( 1, 5000 ), Step( 10 )]
	[ConVar( "bongo.printer.rack_health", Flags, Help = "Damage a rack's frame takes before it breaks and drops its printers. Shots that land on a printer in it hurt that printer instead." )]
	public static float RackHealth { get; set; } = 400f;

	[Title( "Printer Racks: Steal Seconds" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 246 ), Range( 0, 60 ), Step( 0.5f )]
	[ConVar( "bongo.printer.rack_steal_seconds", Flags, Help = "Seconds a criminal holds E on someone else's rack to take the cash in all its printers." )]
	public static float RackStealSeconds { get; set; } = 8f;

	[Title( "Printer Racks: Seize Seconds" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 247 ), Range( 0, 60 ), Step( 0.5f )]
	[ConVar( "bongo.printer.rack_seize_seconds", Flags, Help = "Seconds an officer holds E on a rack to seize it with every printer in it." )]
	public static float RackSeizeSeconds { get; set; } = 3f;

	[Title( "Printer Racks: Full Rack Bonus" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 248 ), Range( 0, 20000 ), Step( 50 )]
	[ConVar( "bongo.printer.rack_full_bonus", Flags, Help = "Extra paid by the city to the officer who seizes a full rack, on top of the seize reward percent of the rack and every printer and upgrade in it." )]
	public static int RackFullBonus { get; set; } = 500;

	[Title( "Printer Racks: Fire Spread" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 249 ), Range( 0, 20 ), Step( 0.1f )]
	[ConVar( "bongo.printer.rack_fire_spread", Flags, Help = "Heat (percent a second) a burning printer adds to every other printer in its rack." )]
	public static float RackFireSpread { get; set; } = 1.5f;

	[Title( "Printer Racks: Snap Reach" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 250 ), Range( 0, 100 ), Step( 1 )]
	[ConVar( "bongo.printer.rack_snap", Flags, Help = "A printer of the owner's let go of within this many units of the rack goes into a free slot (0: only from the panel)." )]
	public static float RackSnap { get; set; } = 16f;

	[Title( "Printer Racks: Built Frame Only" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 251 )]
	[ConVar( "bongo.printer.rack_built", Flags, Help = "Always build racks as a steel frame, never from the stock shelving model (affects racks placed after the change)." )]
	public static bool RackBuiltOnly { get; set; } = false;

	// ---- reading them ----

	/// <summary>How far the owner may be from a printer or rack to work it (host check, feet to origin).</summary>
	public const float UseReach = 200f;

	/// <summary>How close the owner's rack must be for "Put in rack".</summary>
	public const float RackReach = 300f;

	public static int MaxLevel( PrinterUpgrade upgrade ) => upgrade switch
	{
		PrinterUpgrade.Cooling => Math.Max( 0, CoolingLevels ),
		PrinterUpgrade.Overclock => Math.Max( 0, OverclockLevels ),
		PrinterUpgrade.Capacity => Math.Max( 0, CapacityLevels ),
		PrinterUpgrade.Silencer => SilencerSold ? 1 : 0,
		_ => 0,
	};

	/// <summary>What buying level <paramref name="level"/> (1 for the first) costs.</summary>
	public static int PriceOf( PrinterUpgrade upgrade, int level )
	{
		level = Math.Max( 1, level );
		return upgrade switch
		{
			PrinterUpgrade.Cooling => Math.Max( 0, CoolingPrice ) * level,
			PrinterUpgrade.Overclock => Math.Max( 0, OverclockPrice ) * level,
			PrinterUpgrade.Capacity => Math.Max( 0, CapacityPrice ) * level,
			PrinterUpgrade.Silencer => Math.Max( 0, SilencerPrice ),
			_ => 0,
		};
	}

	public static string TitleOf( PrinterUpgrade upgrade ) => upgrade switch
	{
		PrinterUpgrade.Cooling => "Cooling",
		PrinterUpgrade.Overclock => "Overclock",
		PrinterUpgrade.Capacity => "Capacity",
		PrinterUpgrade.Silencer => "Silencer",
		_ => upgrade.ToString(),
	};

	public static string IconOf( PrinterUpgrade upgrade ) => upgrade switch
	{
		PrinterUpgrade.Cooling => "ac_unit",
		PrinterUpgrade.Overclock => "speed",
		PrinterUpgrade.Capacity => "inventory_2",
		PrinterUpgrade.Silencer => "volume_off",
		_ => "upgrade",
	};

	/// <summary>One line on what a level of it does.</summary>
	public static string EffectOf( PrinterUpgrade upgrade ) => upgrade switch
	{
		PrinterUpgrade.Cooling => $"+{CoolingBonus:0}% heat taken away per level",
		PrinterUpgrade.Overclock => $"+{OverclockSpeed:0}% print speed, +{OverclockHeat:0}% heat per level",
		PrinterUpgrade.Capacity => $"+{CapacityBonus:0}% held per level",
		PrinterUpgrade.Silencer => SilencedVolume <= 0f ? "No printing hum" : $"Hum at {SilencedVolume * 100f:0}% volume",
		_ => "",
	};

	public static readonly PrinterUpgrade[] All = [PrinterUpgrade.Cooling, PrinterUpgrade.Overclock, PrinterUpgrade.Capacity, PrinterUpgrade.Silencer];

	/// <summary>"Heat 62%", coloured words for the tooltip.</summary>
	public static string HeatWord( float heat, bool onFire ) =>
		onFire ? "ON FIRE" : heat >= 100f ? "burning" : heat >= SmokeAt ? "OVERHEATING" : heat >= SmokeAt - 20f ? "hot" : heat >= 25f ? "warm" : "cool";
}
