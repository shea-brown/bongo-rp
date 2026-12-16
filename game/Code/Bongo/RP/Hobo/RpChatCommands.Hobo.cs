/// <summary>
/// bongo.game Hobo extras (docs/jobs-crime-and-trade.md, "Built: Hobo extras"): /cough, and /hobotest for admins to
/// try the extras alone. A static table: a new command needs a full editor restart (DEVELOPING.md).
/// </summary>
public static partial class RpChatCommands
{
	/// <summary>Kept apart from the main list so other branches adding commands merge cleanly.</summary>
	static readonly Command[] HoboCommands =
	[
		new( "cough", "/cough", "Hobos: a nasty hacking cough everyone near you hears.", CoughCommand, "hack" ),
		new( "hobotest", "/hobotest <job|hitme|spitme|smear [seconds]|cough>", "Admin: test the hobo extras on yourself.", HoboTestCommand ),
	];

	static void CoughCommand( Context context )
	{
		if ( !context.Player.IsValid() )
		{
			context.Reply( "You need to be alive for that." );
			return;
		}

		var why = context.Player.TryCough();
		if ( why is not null )
			context.Reply( why );
	}

	static void HoboTestCommand( Context context )
	{
		if ( !Permissions.Has( context.Sender, Permissions.Admin ) )
		{
			context.Reply( "Only admins can use /hobotest." );
			return;
		}

		var args = context.Arguments;
		var sub = args.Length > 0 ? args[0].ToLowerInvariant() : "";
		var player = context.Player;

		switch ( sub )
		{
			// become a Hobo now, no cooldown or slot check
			case "job":
			{
				var job = JobDefinition.Get( HoboExtras.JobPath ) ?? JobDefinition.Find( "Hobo" );
				if ( job is null )
				{
					context.Reply( $"No {HoboExtras.JobPath} loaded." );
					return;
				}

				if ( !RoleplaySystem.TryChangeJob( context.Data, job, true, out var reason ) && !string.IsNullOrEmpty( reason ) )
					context.Reply( reason );
				else
					context.Reply( "You're a Hobo. Poop and cigarette are in slot 7; /cough coughs." );
				return;
			}

			// a poop thrown at you from 3 m in front, so the hit, the smear and the squelch can be seen alone
			case "hitme":
			{
				if ( !player.IsValid() )
				{
					context.Reply( "You need to be alive for that." );
					return;
				}

				var eye = player.EyeTransform;
				var facing = Rotation.FromYaw( eye.Rotation.Yaw() );
				var start = player.WorldPosition + Vector3.Up * 60f + facing.Forward * 120f;
				var target = player.WorldPosition + Vector3.Up * 50f;
				var velocity = (target - start).Normal * 500f + Vector3.Up * 60f;
				HoboFx.HostThrowFrom( start, velocity );
				context.Reply( "Incoming." );
				return;
			}

			// a loogie spat at you from 2 m in front: the glob, the little splat, the pale smear
			case "spitme":
			{
				if ( !player.IsValid() )
				{
					context.Reply( "You need to be alive for that." );
					return;
				}

				var eye = player.EyeTransform;
				var facing = Rotation.FromYaw( eye.Rotation.Yaw() );
				var start = player.WorldPosition + Vector3.Up * 64f + facing.Forward * 80f;
				var target = player.WorldPosition + Vector3.Up * 60f;
				var velocity = (target - start).Normal * 700f + Vector3.Up * 60f;
				HoboFx.HostThrowFrom( start, velocity, HoboProjectile.Spit );
				context.Reply( "Hhhkkk... ptoo." );
				return;
			}

			// only the screen smear, on your machine
			case "smear":
			{
				var seconds = args.Length > 1 && float.TryParse( args[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s ) ? Math.Clamp( s, 0.2f, 20f ) : HoboExtras.PoopSmearSeconds;
				HoboFx.HostSmear( context.Sender, seconds );
				return;
			}

			// a cough with no job or cooldown check
			case "cough":
				if ( player.IsValid() ) HoboFx.HostCough( player );
				return;

			default:
				context.Reply( "/hobotest job | hitme | spitme | smear [seconds] | cough" );
				return;
		}
	}
}
