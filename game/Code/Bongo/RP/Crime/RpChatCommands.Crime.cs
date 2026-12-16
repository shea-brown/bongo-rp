/// <summary>
/// bongo.game: /crimetest, for admins to try the crime loops alone (Crime/CrimeSystem.cs). A chat command rather
/// than a Superuser one (a faulted Superuser module stops every module after it).
/// </summary>
public static partial class RpChatCommands
{
	/// <summary>Kept apart from the main list so other branches adding commands merge cleanly.</summary>
	static readonly Command[] CrimeCommands =
	[
		new( "crimetest", "/crimetest <job [name]|registers|rob|threat|killclerk|skip|stop|close|reset|printer [tier]|seize|heat <0-100>|fire|upgrade <kind|all>|pinfo|rack|rackfill [tier]|racksteal|rackseize|info>", "Admin: test register robbery, hold-ups, shooting the clerk, store closing, printers (heat, upgrades, racks) and their seizure on yourself.", CrimeTestCommand ),
	];

	static void CrimeTestCommand( Context context )
	{
		if ( !Permissions.Has( context.Sender, Permissions.Admin ) )
		{
			context.Reply( "Only admins can use /crimetest." );
			return;
		}

		var system = CrimeSystem.Current;
		var args = context.Arguments;
		var sub = args.Length > 0 ? args[0].ToLowerInvariant() : "";
		var player = context.Player;
		var data = context.Data;

		if ( system is null )
		{
			context.Reply( "No crime system in this scene." );
			return;
		}

		if ( (sub is "rob" or "threat" or "killclerk" or "close" or "printer" or "seize" or "registers" or "heat" or "fire" or "upgrade" or "pinfo" or "rack" or "rackfill" or "racksteal" or "rackseize") && !player.IsValid() )
		{
			context.Reply( "You need to be alive for that." );
			return;
		}

		switch ( sub )
		{
			// /crimetest job [gangster|thief|mobboss|cp|chief|citizen]: switch job now, no cooldown or vote
			case "job":
			{
				var name = args.Length > 1 ? string.Join( ' ', args.Skip( 1 ) ) : "gangster";
				var job = JobDefinition.FindByCommand( name ) ?? JobDefinition.Find( name ) ?? Gangs.JobForAlias( name ); // "gangster": the smaller gang's
				if ( job is null )
				{
					context.Reply( $"No job \"{name}\". /jobs lists them." );
					return;
				}

				if ( !RoleplaySystem.TryChangeJob( data, job, true, out var reason ) && !string.IsNullOrEmpty( reason ) )
					context.Reply( reason );
				else
					context.Reply( $"You're {job.Title} ({job.Category}). Criminal: {CrimeSystem.IsCriminal( data )}, can seize printers: {CrimeSystem.CanSeizePrinters( data )}." );
				return;
			}

			case "registers":
				context.Reply( system.Registers.Count == 0 ? "No registers found on this map." : system.Describe( player.WorldPosition ) );
				return;

			// /crimetest rob: start robbing the nearest register within reach, as if holding use (no hold needed;
			// the robbery still stops if you walk off). All the real checks apply: job, cooldowns, reach.
			case "rob":
			{
				var register = system.FindRegisterNear( player.WorldPosition, CrimeSystem.RobReach );
				if ( register is null )
				{
					var nearest = system.FindRegisterNear( player.WorldPosition, 100000f );
					context.Reply( nearest is null ? "No registers on this map." : $"No register within {(int)CrimeSystem.RobReach}. Nearest: {nearest.Key} at {nearest.Place}, {(int)nearest.Position.Distance( player.WorldPosition )} away." );
					return;
				}

				if ( system.TryStartRobbery( data, register.Key ) )
					context.Reply( $"Robbing {register.Key} at {register.Place}. /crimetest skip to finish now, /crimetest stop to let go." );
				return;
			}

			// /crimetest threat: hold up the nearest clerk within the gunpoint range, as if you'd aimed at him (the real
			// checks apply; the robbery then needs a gun on him like any hold-up, or it stalls and fails)
			case "threat":
			{
				if ( system.StartGunpointNear( data, CrimeSystem.GunpointRange, out var why ) )
					context.Reply( "Hold-up started. Keep a gun on the clerk (or shoot near him); /crimetest skip finishes it now." );
				else if ( !string.IsNullOrEmpty( why ) )
					context.Reply( why );
				return;
			}

			// /crimetest killclerk: the nearest living clerk within the gunpoint range dies as if you'd shot him (a robbery
			// there ends with the bag so far on the counter, his store closes, you're wanted); /crimetest reset revives him
			case "killclerk":
			{
				if ( system.KillClerkNear( data, CrimeSystem.GunpointRange, out var why ) )
					context.Reply( "Clerk down. /crimetest reset brings him back (and opens the store)." );
				else if ( !string.IsNullOrEmpty( why ) )
					context.Reply( why );
				return;
			}

			// /crimetest close: the store at the nearest register closes now, as if it had just been robbed (/crimetest reset opens it)
			case "close":
			{
				var register = system.FindRegisterNear( player.WorldPosition, 100000f );
				if ( register is null )
				{
					context.Reply( "No registers on this map." );
					return;
				}

				if ( register.IsTaco || CrimeSystem.StoreClosedMinutes <= 0f )
				{
					context.Reply( register.IsTaco ? "The taco place is a player's restaurant: robbing it doesn't close it." : "bongo.rp.store_closed_minutes is 0: stores don't close." );
					return;
				}

				system.CloseStoreNow( register );
				context.Reply( $"{register.Place} ({register.Key}) closed for {CrimeSystem.StoreClosedMinutes:0.#} min. /crimetest reset opens it." );
				return;
			}

			case "skip":
				context.Reply( system.FinishNow( data ) ? "Robbery finished." : "You aren't robbing anything." );
				return;

			case "stop":
				system.StopRobbery( data, "stopped by /crimetest." );
				return;

			case "reset":
				system.ResetCooldowns();
				context.Reply( "Every robbery cooldown cleared (registers, server-wide, robbers) and every closed store opened." );
				return;

			// /crimetest printer [bronze|silver|gold|diamond]: a printer of yours in front of you, free, with some cash in it
			case "printer":
			{
				var tier = args.Length > 1 ? args[1] : "bronze";
				var definition = MoneyPrinterDefinition.GetAll().FirstOrDefault( x => x.Title?.Contains( tier, StringComparison.OrdinalIgnoreCase ) == true )
					?? MoneyPrinterDefinition.GetAll().FirstOrDefault();
				if ( definition is null )
				{
					context.Reply( "No printer definitions loaded." );
					return;
				}

				if ( !MoneyPrinter.TrySpawn( player, definition ) )
				{
					context.Reply( "Couldn't place a printer here." );
					return;
				}

				var printer = NearestPrinter( player.WorldPosition, 400f );
				if ( printer.IsValid() ) printer.StoredMoney = 300;
				context.Reply( $"{definition.Title} placed (not charged), {MoneyFormatter.Format( 300 )} in it. As an officer (/crimetest job cp), hold use on it or /crimetest seize." );
				return;
			}

			// /crimetest seize: the nearest printer within reach, as if you held use on it (officer only, the real checks)
			case "seize":
			{
				var printer = NearestPrinter( player.WorldPosition, CrimeSystem.SeizeReach );
				if ( !printer.IsValid() )
				{
					context.Reply( $"No printer within {(int)CrimeSystem.SeizeReach}." );
					return;
				}

				CrimeSystem.TrySeizePrinter( data, printer );
				return;
			}

			// printers (docs/jobs-crime-and-trade.md, "Built: printer upgrades and racks"): the nearest printer within 400
			// /crimetest heat <0-100>: set its heat (below 100 puts a fire out)
			case "heat":
			{
				var printer = NearestPrinter( player.WorldPosition, 400f );
				if ( !printer.IsValid() ) { context.Reply( "No printer within 400. /crimetest printer places one." ); return; }

				var value = args.Length > 1 && float.TryParse( args[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var h ) ? h : PrinterRules.SmokeAt + 5f;
				printer.SetHeat( value );
				context.Reply( $"{printer.Title} heat set to {printer.Heat:0}% (smokes from {PrinterRules.SmokeAt:0}%, fire at 100). It settles at {printer.SettleHeat:0}% while printing." );
				return;
			}

			// /crimetest fire: the nearest printer catches fire now
			case "fire":
			{
				var printer = NearestPrinter( player.WorldPosition, 400f );
				if ( !printer.IsValid() ) { context.Reply( "No printer within 400." ); return; }

				printer.Ignite();
				context.Reply( $"{printer.Title} is on fire; it breaks in {PrinterRules.FireSeconds:0} s. /crimetest heat 0 puts it out." );
				return;
			}

			// /crimetest upgrade <cooling|overclock|capacity|silencer|all>: the next level, free
			case "upgrade":
			{
				var printer = NearestPrinter( player.WorldPosition, 400f );
				if ( !printer.IsValid() ) { context.Reply( "No printer within 400." ); return; }

				var which = args.Length > 1 ? args[1].ToLowerInvariant() : "all";
				var kinds = which == "all" ? PrinterRules.All : PrinterRules.All.Where( x => x.ToString().StartsWith( which, StringComparison.OrdinalIgnoreCase ) ).ToArray();
				if ( kinds.Length == 0 ) { context.Reply( "Upgrades: cooling, overclock, capacity, silencer, all." ); return; }

				foreach ( var kind in kinds )
					printer.TryUpgrade( data, kind, charge: false );

				context.Reply( $"{printer.Title}: {printer.UpgradeSummary()}. Prints every {printer.Interval:0.#} s, holds {MoneyFormatter.Format( printer.MaxStored )}, settles at {printer.SettleHeat:0}%." );
				return;
			}

			// /crimetest pinfo: the nearest printer's numbers
			case "pinfo":
			{
				var printer = NearestPrinter( player.WorldPosition, 400f );
				if ( !printer.IsValid() ) { context.Reply( "No printer within 400." ); return; }

				context.Reply( $"{printer.Title} (owner {printer.Owner?.DisplayName ?? "nobody"}): {printer.StatusLine()}. {MoneyFormatter.Format( printer.PrintAmount )} every {printer.Interval:0.#} s ({printer.PerMinute:0}/min), heat gain {printer.HeatGain:0.##}/s, cool x{printer.CoolScale:0.##}, settles {printer.SettleHeat:0}%, value {MoneyFormatter.Format( printer.Value )}{(printer.IsRacked ? $", rack slot {printer.RackSlot + 1}" : "")}." );
				return;
			}

			// /crimetest rack: a printer rack of yours in front of you, free (ignores the one-per-player limit)
			case "rack":
			{
				var rack = PrinterRack.Spawn( player );
				context.Reply( rack.IsValid()
					? $"Printer rack placed ({rack.Slots} slots, {(string.IsNullOrEmpty( rack.ModelPath ) ? "built frame" : rack.ModelPath)}). /crimetest rackfill fills it."
					: "Couldn't place a rack here." );
				return;
			}

			// /crimetest rackfill [tier]: free printers of yours into your nearest rack, $300 in each
			case "rackfill":
			{
				var rack = PrinterRack.FindFor( player.Network.Owner, player.WorldPosition, 600f, needsSpace: true );
				if ( !rack.IsValid() ) { context.Reply( "No rack of yours with a free slot within 600. /crimetest rack places one." ); return; }

				var tier = args.Length > 1 ? args[1] : "bronze";
				var definition = MoneyPrinterDefinition.GetAll().FirstOrDefault( x => x.Title?.Contains( tier, StringComparison.OrdinalIgnoreCase ) == true )
					?? MoneyPrinterDefinition.GetAll().FirstOrDefault();
				if ( definition is null ) { context.Reply( "No printer definitions loaded." ); return; }

				var added = 0;
				while ( rack.FreeSlot() >= 0 && added < 6 )
				{
					var before = Game.ActiveScene.GetAllComponents<MoneyPrinter>().Select( x => x.Id ).ToHashSet();
					if ( !MoneyPrinter.TrySpawn( player, definition ) ) break;

					var fresh = Game.ActiveScene.GetAllComponents<MoneyPrinter>().FirstOrDefault( x => !before.Contains( x.Id ) );
					if ( !fresh.IsValid() || !rack.TryAdd( fresh, quiet: true ) ) break;
					fresh.StoredMoney = 300;
					added++;
				}

				context.Reply( $"{added} {definition.Title}s racked ({rack.Count}/{rack.Slots}), {MoneyFormatter.Format( 300 )} in each. Officers: /crimetest rackseize; criminals: /crimetest racksteal." );
				return;
			}

			// /crimetest racksteal: take the cash from the nearest rack as a thief would (skips the job and owner checks)
			case "racksteal":
			{
				var rack = Game.ActiveScene.GetAll<PrinterRack>().Where( x => x.IsValid() ).OrderBy( x => x.WorldPosition.Distance( player.WorldPosition ) ).FirstOrDefault();
				if ( !rack.IsValid() || rack.WorldPosition.Distance( player.WorldPosition ) > 400f ) { context.Reply( "No rack within 400." ); return; }

				var taken = rack.Steal( data, checks: false );
				context.Reply( $"Took {MoneyFormatter.Format( taken )} from the rack (the real hold is {PrinterRules.RackStealSeconds:0.#} s of E for a criminal job on someone else's rack)." );
				return;
			}

			// /crimetest rackseize: seize the nearest rack as if you held E on it (officer only, the real checks)
			case "rackseize":
			{
				var rack = Game.ActiveScene.GetAll<PrinterRack>().Where( x => x.IsValid() ).OrderBy( x => x.WorldPosition.Distance( player.WorldPosition ) ).FirstOrDefault();
				if ( !rack.IsValid() ) { context.Reply( "No rack in the scene." ); return; }

				CrimeSystem.TrySeizeRack( data, rack );
				return;
			}

			case "info":
				context.Reply( $"Officers online {CrimeSystem.OfficersOnline()}, register pay {MoneyFormatter.Format( CrimeSystem.RobberyPay() )} (x{CrimeSystem.RobPayScale():0.0} of {MoneyFormatter.Format( CrimeSystem.RegisterPay )}, +{CrimeSystem.RobPayPerOfficer:0.##} per officer, max x{CrimeSystem.RobPayMaxScale:0.#}), drug payout scale x{CrimeSystem.PayoutScale():0.0}, clerk dies after {CrimeSystem.ClerkHits} hits, hold {CrimeSystem.RobSeconds:0} s; hold-ups: range {CrimeSystem.GunpointRange:0}, alarm after {CrimeSystem.AlarmDelay:0.#} s or {CrimeSystem.AlarmGrace:0.#} s unthreatened, fail after {CrimeSystem.StallSeconds:0.#} s, shot x{CrimeSystem.ShotBoost:0.#}; stores close {CrimeSystem.StoreClosedMinutes:0.#} min; cooldowns: {system.DescribeCooldowns( data )}; printers legal: {CrimeSystem.PrintersLegal}, seize reward {CrimeSystem.PrinterSeizeReward}%; treasury {MoneyFormatter.Format( CityState.Current?.Treasury ?? 0 )}." );
				return;

			default:
				context.Reply( "Usage: /crimetest <job [name]|registers|rob|threat|killclerk|skip|stop|close|reset|printer [tier]|seize|heat <0-100>|fire|upgrade <kind|all>|pinfo|rack|rackfill [tier]|racksteal|rackseize|info>" );
				return;
		}
	}

	static MoneyPrinter NearestPrinter( Vector3 position, float reach )
	{
		if ( Game.ActiveScene is null ) return null;

		return Game.ActiveScene.GetAllComponents<MoneyPrinter>()
			.Where( x => x.IsValid() && x.WorldPosition.Distance( position ) <= reach )
			.OrderBy( x => x.WorldPosition.Distance( position ) )
			.FirstOrDefault();
	}
}
