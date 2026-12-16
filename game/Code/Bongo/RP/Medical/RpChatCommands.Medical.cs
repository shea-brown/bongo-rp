using Sandbox.UI;

/// <summary>
/// The downed and revive chat commands (DownedSystem). /giveup is for anyone who's down; /down and /revive are
/// admin test commands for editor play mode, where one person can't shoot themselves. They stay chat commands
/// rather than Superuser ones for now (a faulted Superuser module stops every module after it).
/// </summary>
public static partial class RpChatCommands
{
	/// <summary>Kept apart from the main list so other branches adding commands merge cleanly.</summary>
	static readonly Command[] MedicalCommands =
	[
		new( "giveup", "/giveup", "While down: give up once allowed (or hold Space).", GiveUpCommand ),
		new( "down", "/down [player] [bleed-out seconds]", "Admin: put a player (or yourself) down, for testing.", DownCommand ),
		new( "revive", "/revive [player]", "Admin: revive a downed player (or yourself) at full health.", ReviveCommand ),
		new( "medtest", "/medtest <job|hurt [hp] [player]|status [player]|reset>", "Admin: test the medic's medkit (become a Medic, hurt someone, see the pay rules).", MedTestCommand ),
	];

	static void GiveUpCommand( Context context )
	{
		if ( context.Player?.IsDowned != true )
		{
			context.Reply( "You're not down." );
			return;
		}

		DownedSystem.GiveUp( context.Player );
	}

	static void DownCommand( Context context )
	{
		if ( !IsAdmin( context ) )
		{
			context.Reply( "Only admins can use /down." );
			return;
		}

		// a trailing number is the bleed-out time
		var arguments = context.Arguments.ToList();
		var seconds = 0f;
		if ( arguments.Count > 0 && float.TryParse( arguments[^1], out var parsed ) )
		{
			seconds = MathF.Max( 5f, parsed );
			arguments.RemoveAt( arguments.Count - 1 );
		}

		var target = context.Data;
		var query = string.Join( " ", arguments );
		if ( !string.IsNullOrWhiteSpace( query ) && !string.Equals( query, "me", StringComparison.OrdinalIgnoreCase ) )
		{
			if ( !TryFindPlayer( query, out target, out var error ) )
			{
				context.Reply( error );
				return;
			}
		}

		var player = target.Player;
		if ( !player.IsValid() )
		{
			context.Reply( $"{target.DisplayName} isn't alive." );
			return;
		}

		if ( player.IsDowned )
		{
			context.Reply( $"{target.DisplayName} is already down." );
			return;
		}

		if ( DownedSystem.Down( player, null, seconds ) )
			context.Reply( $"Put {target.DisplayName} down ({DownedSystem.Clock( player.BleedOutSecondsLeft )} to bleed out)." );
		else
			context.Reply( $"Couldn't put {target.DisplayName} down." );
	}

	static void ReviveCommand( Context context )
	{
		if ( !IsAdmin( context ) )
		{
			context.Reply( "Only admins can use /revive. Medics and first-aid kits: hold E on a downed player." );
			return;
		}

		var target = context.Data;
		if ( context.Arguments.Length > 0 && !string.Equals( context.ArgumentsText, "me", StringComparison.OrdinalIgnoreCase ) )
		{
			if ( !TryFindPlayer( context.ArgumentsText, out target, out var error ) )
			{
				context.Reply( error );
				return;
			}
		}

		var player = target.Player;
		if ( !player.IsValid() || !player.IsDowned )
		{
			context.Reply( $"{target.DisplayName} isn't down." );
			return;
		}

		DownedSystem.Revive( player, null, player.MaxHealth );
		context.Reply( $"Revived {target.DisplayName}." );
	}

	/// <summary>Admin, editor play mode: the medkit (MedkitSystem) alone. Hurting needs no weapon or second player.</summary>
	static void MedTestCommand( Context context )
	{
		if ( !IsAdmin( context ) )
		{
			context.Reply( "Only admins can use /medtest." );
			return;
		}

		var args = context.Arguments;
		var sub = args.Length > 0 ? args[0].ToLowerInvariant() : "";

		switch ( sub )
		{
			// become a Medic now, no cooldown or slot check: the medkit comes with the job (slot 7)
			case "job":
			{
				var job = JobDefinition.Get( DownedSystem.MedicJobPath ) ?? JobDefinition.Find( "Medic" );
				if ( job is null )
				{
					context.Reply( $"No {DownedSystem.MedicJobPath} loaded." );
					return;
				}

				if ( !RoleplaySystem.TryChangeJob( context.Data, job, true, out var reason ) && !string.IsNullOrEmpty( reason ) )
					context.Reply( reason );
				else
					context.Reply( "You're a Medic. The medkit is in slot 7: attack heals the player in front of you, alt-attack heals you." );
				return;
			}

			// take health away without downing: /medtest hurt 60, /medtest hurt 30 Sam
			case "hurt":
			{
				var amount = 50f;
				var rest = args.Skip( 1 ).ToList();
				if ( rest.Count > 0 && float.TryParse( rest[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed ) )
				{
					amount = Math.Clamp( parsed, 1f, 1000f );
					rest.RemoveAt( 0 );
				}

				var target = context.Data;
				var query = string.Join( " ", rest );
				if ( !string.IsNullOrWhiteSpace( query ) && !string.Equals( query, "me", StringComparison.OrdinalIgnoreCase ) )
				{
					if ( !TryFindPlayer( query, out target, out var error ) )
					{
						context.Reply( error );
						return;
					}
				}

				var player = target.Player;
				if ( !player.IsValid() || player.Health <= 0f || player.IsDowned )
				{
					context.Reply( $"{target.DisplayName} isn't up." );
					return;
				}

				player.Health = MathF.Max( 1f, player.Health - amount );
				context.Reply( $"{target.DisplayName} is at {player.Health:0} / {player.MaxHealth:0} HP." );
				return;
			}

			// cooldown and the patient's pay window
			case "status":
			{
				var target = context.Data;
				var query = string.Join( " ", args.Skip( 1 ) );
				if ( !string.IsNullOrWhiteSpace( query ) && !string.Equals( query, "me", StringComparison.OrdinalIgnoreCase ) )
				{
					if ( !TryFindPlayer( query, out target, out var error ) )
					{
						context.Reply( error );
						return;
					}
				}

				var system = MedkitSystem.Current;
				var me = context.Player;
				context.Reply( $"[Medkit] Medic: {DownedSystem.IsMedic( context.Data )}, holding it: {MedkitSystem.HoldsMedkit( me )}, ready in {MedkitSystem.CooldownLeft( me ):0.#} s. "
					+ $"Heal +{MedkitSystem.HealAmount:0} HP / {MedkitSystem.HealInterval:0.##} s, self +{MedkitSystem.SelfAmount:0} HP / {MedkitSystem.SelfInterval:0.##} s, reach {MedkitSystem.Reach:0}, cooldown {MedkitSystem.Cooldown:0.#} s." );
				context.Reply( $"[Medkit] Pay {MedkitSystem.PayPerHp:0.##} per HP, up to {MedkitSystem.PayHpCap:0} HP per patient per {MedkitSystem.PayWindow:0} s, medics pay: {MedkitSystem.PayForMedics}, treasury only: {MedkitSystem.PayNeedsTreasury}, treasury {MoneyFormatter.Format( CityState.Current?.Treasury ?? 0 )}. "
					+ (system?.DescribePatient( target ) ?? "no MedkitSystem") );
				return;
			}

			// forget every patient's pay window and your cooldown
			case "reset":
				MedkitSystem.Current?.ResetForTesting( context.Player );
				context.Reply( "[Medkit] Pay windows and your cooldown cleared." );
				return;

			default:
				context.Reply( "/medtest job | hurt [hp] [player] | status [player] | reset" );
				return;
		}
	}
}
