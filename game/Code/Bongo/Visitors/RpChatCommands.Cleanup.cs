using Sandbox.UI;

/// <summary>
/// /cleanup: remove your own props, building blocks and tool pieces; staff can name a player (or a Steam ID, for
/// someone who has left) to remove theirs (docs/visitor-tier.md). Removes what <see cref="PropLimits"/> counts:
/// what came from the spawn menu, spawner tool, dupes and placing tools, not RP shop items or dropped money.
/// A plain chat command rather than a Superuser command: a faulted Superuser module stops every module after it.
/// </summary>
public static partial class RpChatCommands
{
	static void CleanupCommand( Context context )
	{
		if ( PropLimits.Current is not { } limits )
			return;

		if ( string.IsNullOrWhiteSpace( context.ArgumentsText ) )
		{
			var removed = limits.RemoveAll( (long)context.Sender.SteamId, context.Sender );
			Notices.SendNotice( context.Sender, "cleaning_services", Color.Green, removed == 1 ? "Removed 1 of your things." : $"Removed {removed} of your things.", 3 );
			return;
		}

		if ( !Staff.IsStaff( context.Sender ) )
		{
			context.Reply( "Only staff can clean up someone else's props. /cleanup alone removes yours." );
			return;
		}

		var query = context.ArgumentsText.Trim();
		if ( TryFindPlayer( query, out var target, out var error ) )
		{
			var owner = target.Network.Owner;
			var removed = limits.RemoveAll( target.SteamId, owner );
			context.Reply( $"Removed {removed} things of {target.DisplayName}." );
			if ( owner is not null && owner != context.Sender )
				Notices.SendNotice( owner, "cleaning_services", Color.Orange, $"Staff removed your props ({removed}).", 4 );

			Log.Info( $"[PropLimits] {context.Sender.DisplayName} cleaned up {removed} things of {target.DisplayName}" );
			return;
		}

		// Someone who has left: by Steam ID
		if ( long.TryParse( query, out var steamId ) && limits.Knows( steamId, out var name ) )
		{
			var removed = limits.RemoveAll( steamId );
			context.Reply( $"Removed {removed} things of {name ?? query}." );
			Log.Info( $"[PropLimits] {context.Sender.DisplayName} cleaned up {removed} things of {name ?? query} (not connected)" );
			return;
		}

		context.Reply( error );
	}
}
