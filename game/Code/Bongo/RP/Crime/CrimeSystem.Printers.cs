using Sandbox.UI;

/// <summary>
/// bongo.game: printers as contraband (docs/jobs-crime-and-trade.md, "Built: first slice"; the rule is from
/// docs/rp-gameplay-design.md, "Crime": a Government player pressing use on a printer seizes it). Printers are
/// illegal under default law 3 unless the mayor passes the "printers" ordinance (2026-12-03: a mayor may
/// legalise them).
///
/// An officer (Civil Protection or the Police Chief) holds use on a printer for <see cref="SeizeHoldSeconds"/>:
/// the printer is destroyed, the cash printed into it goes to the city treasury, the officer is paid
/// <see cref="PrinterSeizeReward"/> percent of the printer's price by the city (the design's "half its price"; set it
/// to 0 for no reward), and the owner, if online, is made wanted for it. The owner gets no "seized" or "destroyed"
/// notice (2026-12-03: you find out when you come back); admins get the full line in the log.
///
/// Since 2026-12-14 (docs/jobs-crime-and-trade.md, "Built: printer upgrades and racks") the reward counts the
/// upgrades bought for a printer, and a rack is seized whole (<see cref="TrySeizeRack"/>): a longer hold, every
/// printer in it, the reward percent of the rack and everything in it, plus a bonus for a full rack.
/// </summary>
public sealed partial class CrimeSystem
{
	/// <summary>How long an officer holds use on a printer to seize it.</summary>
	public const float SeizeHoldSeconds = 1.5f;

	/// <summary>How close an officer must stand (to the printer's origin).</summary>
	public const float SeizeReach = 200f;

	[Title( "Printer Seizure Reward" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 82 ), Range( 0, 100 ), Step( 5 )]
	[ConVar( "bongo.rp.printer_seize_reward", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Percent of a printer's price paid to the officer who seizes it. The cash in it goes to the city treasury." )]
	public static int PrinterSeizeReward { get; set; } = 50;

	/// <summary>Whether printers are legal right now (the mayor's "printers" ordinance). Every peer.</summary>
	public static bool PrintersLegal => CityState.Current is { } state && state.IsValid() && state.HasOrdinance( CityOrdinance.PrintersLegal );

	/// <summary>Whether this player would seize a printer by holding use on it (an officer, printers illegal). Every peer.</summary>
	public static bool CanSeizePrinters( PlayerData data ) => CitySystem.IsOfficer( data ) && !PrintersLegal;

	/// <summary>Host: <paramref name="officer"/> seizes <paramref name="printer"/>. Tells them why not if they can't.</summary>
	public static bool TrySeizePrinter( PlayerData officer, MoneyPrinter printer )
	{
		if ( !Networking.IsHost || !officer.IsValid() ) return false;

		var body = officer.Player;
		string reason = null;
		if ( !CitySystem.IsOfficer( officer ) ) reason = "Only police seize printers.";
		else if ( PrintersLegal ) reason = "Printers are legal by the mayor's ordinance.";
		else if ( !printer.IsValid() || printer.GameObject.IsDestroyed ) reason = "That printer is gone.";
		else if ( !body.IsValid() || body.Health <= 0 || body.IsDowned ) reason = "You need to be up for that.";
		else if ( body.WorldPosition.Distance( printer.WorldPosition ) > SeizeReach ) reason = "Get closer to the printer.";

		if ( reason is not null )
		{
			Tell( officer, "block", Color.Orange, reason, 3f );
			return false;
		}

		var ownerConnection = printer.GameObject.GetComponent<Ownable>()?.Owner;
		var owner = ownerConnection is null ? null : PlayerData.For( ownerConnection );
		var price = printer.Value; // bongo: the tier's price plus its upgrades (Economy/MoneyPrinter.Upgrades.cs)
		var stored = printer.StoredMoney;
		var title = printer.Title;
		var position = printer.WorldPosition;

		if ( !printer.Seize() )
			return false;

		var toCity = stored > 0 ? CitySystem.Current?.AddToTreasury( stored ) ?? 0 : 0;
		var reward = (int)MathF.Round( price * Math.Clamp( PrinterSeizeReward, 0, 100 ) / 100f );
		if ( reward > 0 )
			officer.GiveMoney( reward );

		// owning one is the crime; the officer's own printer just goes
		if ( owner.IsValid() && owner != officer && !LawSystem.IsPolice( owner ) )
			owner.SetWanted( "Illegal money printer" );

		Log.Info( $"[Crime] {officer.SteamId} {officer.DisplayName} seized {title} at {position} owned by {(owner.IsValid() ? $"{owner.SteamId} {owner.DisplayName}" : ownerConnection?.DisplayName ?? "nobody")}: {stored} to the treasury ({toCity} fitted), {reward} reward" );

		var cityPart = stored > 0 ? $" {MoneyFormatter.Format( stored )} in it went to the city." : "";
		Tell( officer, "local_police", Color.Green, reward > 0
			? $"Printer seized: +{MoneyFormatter.Format( reward )} reward.{cityPart}"
			: $"Printer seized.{cityPart}", 5f );
		return true;
	}

	/// <summary>
	/// Host: <paramref name="officer"/> seizes <paramref name="rack"/> with every printer in it (the hold is the rack's,
	/// <see cref="PrinterRules.RackSeizeSeconds"/>). The cash in them goes to the treasury; the officer gets
	/// <see cref="PrinterSeizeReward"/> percent of the rack's price and of every printer's price and upgrades, plus
	/// <see cref="PrinterRules.RackFullBonus"/> for a full rack; the owner is made wanted.
	/// </summary>
	public static bool TrySeizeRack( PlayerData officer, PrinterRack rack )
	{
		if ( !Networking.IsHost || !officer.IsValid() ) return false;

		var body = officer.Player;
		string reason = null;
		if ( !CitySystem.IsOfficer( officer ) ) reason = "Only police seize printers.";
		else if ( PrintersLegal ) reason = "Printers are legal by the mayor's ordinance.";
		else if ( !rack.IsValid() || rack.GameObject.IsDestroyed ) reason = "That rack is gone.";
		else if ( !body.IsValid() || body.Health <= 0 || body.IsDowned ) reason = "You need to be up for that.";
		else if ( body.WorldPosition.Distance( rack.WorldPosition ) > SeizeReach + 60f ) reason = "Get closer to the rack.";

		if ( reason is not null )
		{
			Tell( officer, "block", Color.Orange, reason, 3f );
			return false;
		}

		var ownerConnection = rack.Owner;
		var owner = ownerConnection is null ? null : PlayerData.For( ownerConnection );
		var printers = rack.Printers.ToList();
		var stored = printers.Sum( x => x.StoredMoney );
		var value = Math.Max( 0, PrinterRules.RackPrice ) + printers.Sum( x => x.Value );
		var full = printers.Count >= rack.Slots;
		var position = rack.WorldPosition;
		var count = printers.Count;

		if ( !rack.Seize() )
			return false;

		var toCity = stored > 0 ? CitySystem.Current?.AddToTreasury( stored ) ?? 0 : 0;
		var reward = (int)MathF.Round( value * Math.Clamp( PrinterSeizeReward, 0, 100 ) / 100f ) + (full ? Math.Max( 0, PrinterRules.RackFullBonus ) : 0);
		if ( reward > 0 )
			officer.GiveMoney( reward );

		if ( owner.IsValid() && owner != officer && !LawSystem.IsPolice( owner ) )
			owner.SetWanted( "Illegal printer rack" );

		Log.Info( $"[Crime] {officer.SteamId} {officer.DisplayName} seized a printer rack ({count} printers{(full ? ", full" : "")}) at {position} owned by {(owner.IsValid() ? $"{owner.SteamId} {owner.DisplayName}" : ownerConnection?.DisplayName ?? "nobody")}: {stored} to the treasury ({toCity} fitted), {reward} reward" );

		var cityPart = stored > 0 ? $" {MoneyFormatter.Format( stored )} in it went to the city." : "";
		Tell( officer, "local_police", Color.Green, reward > 0
			? $"Printer rack seized ({count} printer{(count == 1 ? "" : "s")}): +{MoneyFormatter.Format( reward )} reward.{cityPart}"
			: $"Printer rack seized.{cityPart}", 5f );
		return true;
	}
}
