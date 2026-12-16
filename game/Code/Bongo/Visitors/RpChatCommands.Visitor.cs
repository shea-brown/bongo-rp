/// <summary>
/// /visitor: a staff member plays as a visitor, so they can test the visitor tier on themselves
/// (docs/visitor-tier.md). Alone it toggles; "on" or "off" sets it. A plain chat command rather than a
/// Superuser command: a faulted Superuser module stops every module after it.
/// </summary>
public static partial class RpChatCommands
{
	static void VisitorCommand( Context context )
	{
		var on = !context.Data.PlayingAsVisitor;

		if ( context.Arguments.Length > 0 )
		{
			switch ( context.Arguments[0].ToLowerInvariant() )
			{
				case "on" or "1" or "true" or "yes":
					on = true;
					break;
				case "off" or "0" or "false" or "no":
					on = false;
					break;
				default:
					context.Reply( "Usage: /visitor [on|off]" );
					return;
			}
		}

		VisitorRules.SetPlayingAsVisitor( context.Data, on );
	}
}
