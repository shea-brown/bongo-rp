/// <summary>
/// The law chat commands (LawSystem). /wanted and /unwanted are for Government jobs; /jail and /unjail
/// are for admins until they move into BongoRpModule (Superuser, with its audit log). An admin may
/// also /wanted themselves, so one person can test the loop in editor play mode.
/// </summary>
public static partial class RpChatCommands
{
	static bool IsAdmin( Context context ) => Permissions.Has( context.Sender, Permissions.Admin );

	static void Wanted( Context context )
	{
		if ( context.Arguments.Length == 0 )
		{
			ListWanted( context );
			return;
		}

		if ( !LawSystem.IsPolice( context.Data ) && !IsAdmin( context ) )
		{
			context.Reply( "Only Government jobs can make someone wanted." );
			return;
		}

		if ( !TryFindPlayerAndRest( context, out var target, out var reason ) )
			return;

		if ( string.IsNullOrWhiteSpace( reason ) )
		{
			context.Reply( "Usage: /wanted <player> <reason>" );
			return;
		}

		if ( target == context.Data && !IsAdmin( context ) )
		{
			context.Reply( "You can't make yourself wanted." );
			return;
		}

		if ( !target.SetWanted( reason, context.Data, 0f, out var error ) )
			context.Reply( error );
	}

	static void ListWanted( Context context )
	{
		var wanted = PlayerData.All.Where( x => x.IsValid() && x.IsWanted ).ToList();
		if ( wanted.Count == 0 )
		{
			context.Reply( "Nobody is wanted. Police: /wanted <player> <reason>" );
			return;
		}

		foreach ( var data in wanted )
			context.Reply( $"[Wanted] {data.DisplayName}: {data.WantedReason} ({JobManager.FormatCooldown( data.WantedSecondsLeft )} left)" );
	}

	static void Unwanted( Context context )
	{
		if ( !LawSystem.IsPolice( context.Data ) && !IsAdmin( context ) )
		{
			context.Reply( "Only Government jobs can clear wanted." );
			return;
		}

		if ( !TryFindPlayerAndRest( context, out var target, out _ ) )
			return;

		if ( !target.IsWanted )
		{
			context.Reply( $"{target.DisplayName} isn't wanted." );
			return;
		}

		target.ClearWanted( context.Data );
	}

	static void JailCommand( Context context )
	{
		if ( !IsAdmin( context ) )
		{
			context.Reply( "Only admins can jail directly. Police: hit a wanted player with the arrest baton." );
			return;
		}

		if ( !TryFindPlayerAndRest( context, out var target, out var rest ) )
			return;

		var seconds = LawSystem.JailTime;
		if ( !string.IsNullOrWhiteSpace( rest ) )
		{
			if ( !float.TryParse( rest.Trim(), out seconds ) || seconds <= 0f )
			{
				context.Reply( "Usage: /jail <player> [seconds]" );
				return;
			}
		}

		LawSystem.Jail( target, seconds, context.Data );
		context.Reply( $"Jailed {target.DisplayName} for {JobManager.FormatCooldown( seconds )}." );
	}

	static void UnjailCommand( Context context )
	{
		if ( !IsAdmin( context ) )
		{
			context.Reply( "Only admins can release prisoners." );
			return;
		}

		if ( !TryFindPlayerAndRest( context, out var target, out _ ) )
			return;

		if ( !target.IsJailed )
		{
			context.Reply( $"{target.DisplayName} isn't in jail." );
			return;
		}

		LawSystem.Release( target, context.Data );
		context.Reply( $"Released {target.DisplayName}." );
	}
}
