/// <summary>
/// bongo.game: the mayor's chat commands (docs/jobs-government.md, section 6; CitySystem). The Laws tab of
/// the M menu does the same with buttons. /citytest is an admin test command. Chat commands rather than
/// Superuser ones (a faulted Superuser module stops every module after it).
/// </summary>
public static partial class RpChatCommands
{
	/// <summary>Kept apart from the main list so other branches adding commands merge cleanly.</summary>
	public static readonly Command[] CityCommands =
	[
		new( "laws", "/laws", "Read the city's laws.", LawsCommand ),
		new( "law", "/law <add text|remove n|clear>", "Mayor: post or repeal a law.", LawCommand ),
		new( "ordinance", "/ordinance [name] [on|off]", "Mayor: switch an ordinance the game enforces (curfew, gangban, heavyweapons, printers).", OrdinanceCommand, "ordinances" ),
		new( "tax", "/tax [percent]", "Mayor: set the salary tax. Alone: show it.", TaxCommand ),
		new( "city", "/city", "The mayor, treasury, tax, lockdown and lottery.", CityCommand, "treasury" ),
		new( "lockdown", "/lockdown <reason>", "Mayor (or Chief without a mayor): everyone indoors for 3 minutes.", LockdownCommand ),
		new( "unlockdown", "/unlockdown", "Mayor (or Chief): end the lockdown.", UnlockdownCommand ),
		new( "lottery", "/lottery <price|join>", "Mayor: start a lottery. Everyone else: buy a ticket.", LotteryCommand ),
		new( "citytest", "/citytest <mayor|cooldowns|grace|treasury N>", "Admin: test the mayor's city.", CityTestCommand ),
	];

	static void Answer( Context context, bool ok, string error )
	{
		if ( !ok && !string.IsNullOrWhiteSpace( error ) )
			context.Reply( error );
	}

	static void LawsCommand( Context context )
	{
		var state = CitySystem.Current?.EnsureState();
		var mayor = CitySystem.CurrentMayor;
		context.Reply( mayor.IsValid() ? $"[City] Laws of the city, Mayor {mayor.DisplayName}:" : "[City] Laws of the city (no mayor: default laws only):" );

		foreach ( var line in CitySystem.GetBoard( state ) )
		{
			var pending = line.SecondsUntilInForce > 0f ? $" (in force in {(int)MathF.Ceiling( line.SecondsUntilInForce )} s)" : "";
			context.Reply( $"{line.Number}. {line.Text}{pending}" );
		}
	}

	static void LawCommand( Context context )
	{
		var system = CitySystem.Current;
		if ( system is null ) return;

		var sub = context.Arguments.FirstOrDefault()?.ToLowerInvariant();
		var rest = context.Arguments.Length > 1 ? string.Join( " ", context.Arguments.Skip( 1 ) ) : "";

		switch ( sub )
		{
			case "add":
				Answer( context, system.TryAddLaw( context.Data, rest, out var addError ), addError );
				return;

			case "remove" or "repeal" or "rm":
				if ( !int.TryParse( rest.TrimStart( '#' ), out var number ) )
				{
					context.Reply( "Usage: /law remove <number>. /laws shows the numbers." );
					return;
				}
				Answer( context, system.TryRemoveLaw( context.Data, number, out var removeError ), removeError );
				return;

			case "clear":
				Answer( context, system.TryClearLaws( context.Data, out var clearError ), clearError );
				return;

			default:
				context.Reply( "Usage: /law add <text>, /law remove <number>, /law clear. /laws reads them." );
				return;
		}
	}

	static void OrdinanceCommand( Context context )
	{
		var system = CitySystem.Current;
		var state = system?.EnsureState();
		if ( system is null || !state.IsValid() ) return;

		if ( context.Arguments.Length == 0 )
		{
			foreach ( var info in CitySystem.OrdinanceList )
				context.Reply( $"{info.Key}: {(state.HasOrdinance( info.Ordinance ) ? "ON" : "off")}. {info.LawText}" );
			context.Reply( "Mayor: /ordinance <name> on|off." );
			return;
		}

		var ordinance = CitySystem.FindOrdinance( context.Arguments[0] );
		if ( ordinance is null )
		{
			context.Reply( $"Ordinances: {string.Join( ", ", CitySystem.OrdinanceList.Select( x => x.Key ) )}." );
			return;
		}

		var choice = context.Arguments.Length > 1 ? context.Arguments[1].ToLowerInvariant() : "";
		bool on;
		if ( choice is "on" or "yes" or "1" ) on = true;
		else if ( choice is "off" or "no" or "0" ) on = false;
		else if ( choice == "" ) on = !state.HasOrdinance( ordinance.Ordinance );
		else
		{
			context.Reply( "Usage: /ordinance <name> on|off" );
			return;
		}

		Answer( context, system.TrySetOrdinance( context.Data, ordinance.Ordinance, on, out var error ), error );
	}

	static void TaxCommand( Context context )
	{
		var system = CitySystem.Current;
		var state = system?.EnsureState();
		if ( system is null || !state.IsValid() ) return;

		if ( context.Arguments.Length == 0 )
		{
			context.Reply( $"[City] Salary tax {state.TaxPercent}%. Treasury {MoneyFormatter.Format( state.Treasury )}." );
			return;
		}

		if ( !int.TryParse( context.Arguments[0].TrimEnd( '%' ), out var percent ) )
		{
			context.Reply( $"Usage: /tax <0 to {CitySystem.MaxTaxPercent}>" );
			return;
		}

		Answer( context, system.TrySetTax( context.Data, percent, out var error ), error );
	}

	static void CityCommand( Context context )
	{
		var state = CitySystem.Current?.EnsureState();
		if ( !state.IsValid() ) return;

		var mayor = CitySystem.CurrentMayor;
		context.Reply( $"[City] Mayor: {(mayor.IsValid() ? mayor.DisplayName : "nobody")}. Treasury {MoneyFormatter.Format( state.Treasury )}. Salary tax {state.TaxPercent}%." );

		var on = CitySystem.OrdinanceList.Where( x => state.HasOrdinance( x.Ordinance ) ).Select( x => x.Title ).ToList();
		context.Reply( $"[City] Ordinances: {(on.Count == 0 ? "none" : string.Join( ", ", on ))}. /laws for the full board." );

		if ( state.LockdownPhase != CityLockdownPhase.None )
			context.Reply( $"[City] Lockdown ({state.LockdownReason}): {(state.LockdownPhase == CityLockdownPhase.Warning ? "starts" : "ends")} in {JobManager.FormatCooldown( state.LockdownSecondsLeft )}." );

		if ( state.LotteryActive )
			context.Reply( $"[City] Lottery: {MoneyFormatter.Format( state.LotteryFee )} a ticket, pot {MoneyFormatter.Format( state.LotteryPot )}, drawn in {(int)MathF.Ceiling( state.LotterySecondsLeft )} s." );
	}

	static void LockdownCommand( Context context )
	{
		var system = CitySystem.Current;
		if ( system is null ) return;
		Answer( context, system.TryStartLockdown( context.Data, context.ArgumentsText, out var error ), error );
	}

	static void UnlockdownCommand( Context context )
	{
		var system = CitySystem.Current;
		if ( system is null ) return;
		Answer( context, system.TryEndLockdown( context.Data, out var error ), error );
	}

	static void LotteryCommand( Context context )
	{
		var system = CitySystem.Current;
		var state = system?.EnsureState();
		if ( system is null || !state.IsValid() ) return;

		var first = context.Arguments.FirstOrDefault()?.ToLowerInvariant();

		if ( first is null )
		{
			context.Reply( state.LotteryActive
				? $"[City] Lottery: {MoneyFormatter.Format( state.LotteryFee )} a ticket, pot {MoneyFormatter.Format( state.LotteryPot )}, drawn in {(int)MathF.Ceiling( state.LotterySecondsLeft )} s. /lottery join"
				: "No lottery running. Mayor: /lottery <ticket price>." );
			return;
		}

		if ( first is "join" or "buy" or "enter" )
		{
			Answer( context, system.TryJoinLottery( context.Data, out var joinError ), joinError );
			return;
		}

		if ( !int.TryParse( first.TrimStart( '$' ), out var fee ) )
		{
			context.Reply( "Usage: /lottery <ticket price> (mayor) or /lottery join" );
			return;
		}

		Answer( context, system.TryStartLottery( context.Data, fee, out var error ), error );
	}

	static void CityTestCommand( Context context )
	{
		if ( !Permissions.Has( context.Sender, Permissions.Admin ) )
		{
			context.Reply( "Only admins can use /citytest." );
			return;
		}

		var system = CitySystem.Current;
		if ( system is null ) return;

		var args = context.Arguments;
		var sub = args.Length > 0 ? args[0].ToLowerInvariant() : "";

		switch ( sub )
		{
			case "mayor":
				var job = JobDefinition.Get( CitySystem.MayorJobPath );
				if ( job is null )
				{
					context.Reply( $"No job at {CitySystem.MayorJobPath}." );
					return;
				}
				RoleplaySystem.ApplyJob( context.Data, job, true );
				context.Reply( "You're the mayor (no vote). /citytest grace ends the grace period." );
				return;

			case "cooldowns":
				system.ResetCooldowns();
				context.Reply( "City cooldowns and mayor lockouts cleared." );
				return;

			case "grace":
				system.EndGracePeriod();
				context.Reply( "The mayor's grace period is over: his next death costs him the job." );
				return;

			case "treasury" when args.Length > 1 && int.TryParse( args[1], out var amount ) && amount > 0:
				var added = system.AddToTreasury( amount );
				context.Reply( $"Treasury +{MoneyFormatter.Format( added )}: now {MoneyFormatter.Format( system.EnsureState().Treasury )}." );
				return;

			default:
				context.Reply( "Usage: /citytest <mayor|cooldowns|grace|treasury N>" );
				return;
		}
	}
}
