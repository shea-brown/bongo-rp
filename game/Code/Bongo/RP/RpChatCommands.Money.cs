/// <summary>
/// /givemoney: staff hand out money for testing (2026-12-13: "give me a command for that"). Staff means a
/// Superuser member, player view or not (<see cref="Staff.IsMember"/>), so it works while testing as a player.
/// /givemoney gives you 10,000; /givemoney 500 gives you 500; /givemoney 500 Lisa gives Lisa 500.
/// </summary>
public static partial class RpChatCommands
{
	const int DefaultGift = 10_000;
	const int MaxGift = 10_000_000;

	static void GiveMoneyCommand( Context context )
	{
		if ( !Staff.IsMember( context.Data.Network.Owner ) )
		{
			context.Reply( "Only staff can give money." );
			return;
		}

		var amount = DefaultGift;
		var target = context.Data;

		if ( context.Arguments.Length > 0 )
		{
			var text = context.Arguments[0].Replace( ",", "" ).Replace( "$", "" );
			if ( !int.TryParse( text, out amount ) || amount <= 0 || amount > MaxGift )
			{
				context.Reply( $"Usage: /givemoney [amount, 1 to {MaxGift:N0}] [player]" );
				return;
			}

			if ( context.Arguments.Length > 1 )
			{
				if ( !TryFindPlayer( string.Join( " ", context.Arguments.Skip( 1 ) ), out var found, out var error ) )
				{
					context.Reply( error );
					return;
				}
				target = found;
			}
		}

		target.GiveMoney( amount );
		Log.Info( $"[Money] {context.Data.DisplayName} gave {target.DisplayName} {amount} with /givemoney" );
		context.Reply( target == context.Data ? $"Gave you {MoneyFormatter.Format( amount )}." : $"Gave {target.DisplayName} {MoneyFormatter.Format( amount )}." );
	}
}
