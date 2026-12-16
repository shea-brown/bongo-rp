/// <summary>
/// /rpnametest: staff test command for the first-join RP name screen (RpNamePrompt). A chat command rather than a
/// Superuser one (a faulted Superuser module stops every module after it).
/// </summary>
public static partial class RpChatCommands
{
	/// <summary>Kept apart from the main list so other branches adding commands merge cleanly.</summary>
	static readonly Command[] NamePromptCommands =
	[
		new( "rpnametest", "/rpnametest <reset|show|status>", "Staff: test the first-join RP name screen on yourself. reset clears your RP name so it shows as for a new player.", NamePromptTestCommand ),
	];

	static void NamePromptTestCommand( Context context )
	{
		if ( !Staff.IsMember( context.Sender ) )
		{
			context.Reply( "Only staff can use /rpnametest." );
			return;
		}

		var data = context.Data;
		switch ( context.Arguments.FirstOrDefault()?.ToLowerInvariant() )
		{
			case "reset":
				var old = data.RoleplayName;
				data.ResetNamePrompt();
				context.Reply( $"[RP name] Reset: no RP name{(string.IsNullOrWhiteSpace( old ) ? "" : $" (was {old})")}, no skips. The name screen shows once you're alive and nobody's hurting you." );
				return;

			case "show":
				data.ShowNamePromptToOwner();
				context.Reply( "[RP name] Showing the name screen. Your saved state is unchanged." );
				return;

			case "status":
				context.Reply( $"[RP name] Name: {(string.IsNullOrWhiteSpace( data.RoleplayName ) ? "none (Steam name)" : data.RoleplayName)}. Skips {data.NamePromptSkips}/{PlayerData.MaxNamePromptSkips}. Screen due: {(data.NeedsNamePrompt ? "yes" : "no")}." );
				return;

			default:
				context.Reply( "Usage: /rpnametest reset (clear your RP name and skips), show (open the screen now), status." );
				return;
		}
	}
}
