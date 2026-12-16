/// <summary>
/// /banktest: admin test command for banking (docs/banking.md), so interest and the robbery cut can be tried
/// without waiting or robbing anything. There is deliberately no player command that shows or moves money:
/// banking happens at an ATM or the teller line. A chat command rather than a Superuser one (a faulted
/// Superuser module stops every module after it).
/// </summary>
public static partial class RpChatCommands
{
	/// <summary>Kept apart from the main list so other branches adding commands merge cleanly.</summary>
	static readonly Command[] BankCommands =
	[
		new( "banktest", "/banktest <give N|take N|interest [hours]|robbery>", "Admin: test banking on yourself (give, take) or everyone online (interest, robbery).", BankTestCommand ),
	];

	static void BankTestCommand( Context context )
	{
		if ( !Permissions.Has( context.Sender, Permissions.Admin ) )
		{
			context.Reply( "Only admins can use /banktest." );
			return;
		}

		var args = context.Arguments;
		var sub = args.Length > 0 ? args[0].ToLowerInvariant() : "";
		var number = args.Length > 1 && double.TryParse( args[1], out var parsed ) ? parsed : 0.0;

		switch ( sub )
		{
			case "give" when number >= 1:
				var given = context.Data.GiveBank( (int)Math.Min( number, int.MaxValue ) );
				context.Reply( $"Bank +{MoneyFormatter.Format( given )}: now {MoneyFormatter.Format( context.Data.BankBalance )}." );
				return;

			case "take" when number >= 1:
				var take = (int)Math.Min( number, context.Data.BankBalance );
				context.Data.TryTakeBank( take );
				context.Reply( $"Bank -{MoneyFormatter.Format( take )}: now {MoneyFormatter.Format( context.Data.BankBalance )}." );
				return;

			case "interest":
				var hours = number > 0 ? Math.Min( number, 48.0 ) : 1.0;
				BankSystem.Current?.PayInterestNow( hours );
				context.Reply( $"Paid {hours:0.##} h of interest to everyone online." );
				return;

			case "robbery":
				var total = BankSystem.TakeRobberyCut();
				context.Reply( $"Robbery cut taken: {MoneyFormatter.Format( total )} in all." );
				return;

			default:
				context.Reply( "Usage: /banktest <give N|take N|interest [hours]|robbery>" );
				return;
		}
	}
}
