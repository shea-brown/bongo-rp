/// <summary>
/// bongo.game media: staff's screen share controls (docs/media-radios-tvs.md, "Built: screen share (spike-ready)").
/// A chat command rather than a Superuser module (a faulted Superuser module stops every module after it).
/// </summary>
public static partial class RpChatCommands
{
	/// <summary>Kept apart from the main list so other branches adding commands merge cleanly.</summary>
	static readonly Command[] ShareCommands =
	[
		new( "share", "/share [list|stop <player>|stopall]", "Staff: the screen shares running on TVs, and stopping them.", ShareCommand, "screenshare" ),
	];

	static void ShareCommand( Context context )
	{
		if ( !Staff.IsStaff( context.Sender ) )
		{
			context.Reply( "Only staff can use /share. To share your screen, press E on your TV." );
			return;
		}

		var system = MediaShareSystem.Current;
		if ( system is null ) { context.Reply( "Screen sharing isn't running in this scene." ); return; }

		var args = context.Arguments;
		var sub = args.Length > 0 ? args[0].ToLowerInvariant() : "list";
		var by = context.Data?.DisplayName ?? context.Sender.DisplayName;

		switch ( sub )
		{
			case "list" or "info":
			{
				var problem = MediaShare.ConfigProblem();
				context.Reply( problem ?? $"Screen sharing is on: relay {MediaShare.Relay}, {(MediaShare.Everyone ? "every TV owner" : "staff only")}, at most {MediaShare.MaxShares} at once, {MediaShare.MaxMinutes} min each." );

				if ( system.Sessions.Count == 0 ) { context.Reply( "Nobody is sharing a screen." ); return; }
				foreach ( var session in system.Sessions ) context.Reply( session.Describe() );
				return;
			}

			case "stop":
			{
				var rest = args.Length > 1 ? string.Join( ' ', args.Skip( 1 ) ) : "";
				if ( !TryFindPlayer( rest, out var target, out var error ) ) { context.Reply( error ); return; }

				context.Reply( system.StopFor( target.SteamId, $"stopped by staff ({by})" )
					? $"Stopped {target.DisplayName}'s screen share."
					: $"{target.DisplayName} isn't sharing a screen." );
				return;
			}

			case "stopall":
			{
				var count = system.StopAll( $"stopped by staff ({by})" );
				context.Reply( count == 0 ? "Nobody was sharing a screen." : $"Stopped {count} screen share{(count == 1 ? "" : "s")}." );
				return;
			}

			default:
				context.Reply( "Usage: /share [list|stop <player>|stopall]" );
				return;
		}
	}
}
