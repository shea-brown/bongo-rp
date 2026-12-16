/// <summary>
/// bongo.game: /attack for the Terrorist and /attacktest for admins (Crime/Terror/TerrorSystem.cs). Chat commands
/// rather than Superuser ones (a faulted Superuser module stops every module after it).
/// </summary>
public static partial class RpChatCommands
{
	/// <summary>Kept apart from the main list so other branches adding commands merge cleanly.</summary>
	static readonly Command[] TerrorCommands =
	[
		new( "attack", "/attack", "Terrorist: start an attack where you stand, when one is allowed (see your HUD).", AttackCommand ),
		new( "attacktest", "/attacktest <job|start|stop|ready|info>", "Admin: test terrorist attacks on yourself.", AttackTestCommand ),
	];

	static void AttackCommand( Context context )
	{
		var system = TerrorSystem.Current;
		if ( system is null )
		{
			context.Reply( "No terror system in this scene." );
			return;
		}

		if ( !system.TryStartAttack( context.Data, false, out var error ) && !string.IsNullOrEmpty( error ) )
			context.Reply( error );
	}

	static void AttackTestCommand( Context context )
	{
		if ( !Permissions.Has( context.Sender, Permissions.Admin ) )
		{
			context.Reply( "Only admins can use /attacktest." );
			return;
		}

		var system = TerrorSystem.Current;
		if ( system is null )
		{
			context.Reply( "No terror system in this scene." );
			return;
		}

		var data = context.Data;
		var sub = context.Arguments.Length > 0 ? context.Arguments[0].ToLowerInvariant() : "";

		switch ( sub )
		{
			// /attacktest job: become the Terrorist now, no cooldown or slot check
			case "job":
			{
				var job = JobDefinition.Get( TerrorSystem.JobPath );
				if ( job is null )
				{
					context.Reply( "The Terrorist job isn't loaded (terrorist.jobdef not compiled yet?)." );
					return;
				}

				if ( !RoleplaySystem.TryChangeJob( data, job, true, out var reason ) && !string.IsNullOrEmpty( reason ) )
					context.Reply( reason );
				else
					context.Reply( "You're the Terrorist. /attacktest start begins an attack now; /attack uses the real rules." );
				return;
			}

			// /attacktest start: an attack where you stand, skipping the cooldown and the police needed
			case "start":
				if ( system.TryStartAttack( data, true, out var error ) )
					context.Reply( "Attack started (cooldown and police check skipped). /attacktest stop ends it." );
				else if ( !string.IsNullOrEmpty( error ) )
					context.Reply( error );
				return;

			case "stop":
				context.Reply( system.StopAttack( "stopped by an admin" ) ? "Attack stopped; the cooldown has started." : "No attack under way." );
				return;

			case "ready":
				system.MakeReady();
				context.Reply( "The next attack may start now." );
				return;

			case "info":
				context.Reply( system.Describe() );
				return;

			default:
				context.Reply( "Usage: /attacktest <job|start|stop|ready|info>" );
				return;
		}
	}
}
