using Sandbox.UI;

/// <summary>
/// bongo.game: the lockdown (docs/jobs-government.md, 6.4). The mayor (or the Police Chief when there's no
/// mayor) calls it with a reason; everyone gets <see cref="LockdownWarningSeconds"/> to get indoors, then for
/// <see cref="LockdownActiveSeconds"/> police can arrest anyone who isn't Government and is caught outdoors
/// (our default for question 8: only when caught, and cars count as outdoors). No automatic wanted.
/// </summary>
public sealed partial class CitySystem
{
	/// <summary>The player who called the lockdown in progress, so it ends if they leave the job.</summary>
	PlayerData _lockdownCaller;

	/// <summary>
	/// The lockdown in progress was started by a game system (a terrorist attack, Crime/Terror/TerrorSystem.cs), not by
	/// the mayor: it has no caller to lose office, stays in force until <see cref="_autoLockdownEndsAt"/> or until that
	/// system ends it, and doesn't use up the mayor's lockdown cooldown. The mayor or chief can still /unlockdown it.
	/// </summary>
	bool _lockdownAutomatic;
	float _autoLockdownEndsAt;

	/// <summary>
	/// Host: a game system puts the city in lockdown until <paramref name="endsAt"/> (the usual warning first, then in
	/// force), shown as called by <paramref name="by"/>. False when a lockdown is already on, or there are no police
	/// to enforce one and the server requires them (<see cref="LockdownNeedsPolice"/>).
	/// </summary>
	public bool StartAutoLockdown( string by, string reason, float endsAt )
	{
		var state = EnsureState();
		if ( !Networking.IsHost || !state.IsValid() || state.LockdownPhase != CityLockdownPhase.None )
			return false;

		if ( LockdownNeedsPolice && !Online.Any( IsOfficer ) )
			return false;

		var left = endsAt - Time.Now;
		if ( left <= 1f )
			return false;

		_lockdownCaller = null;
		_lockdownAutomatic = true;
		_autoLockdownEndsAt = endsAt;

		reason = CleanText( reason, MaxLockdownReason );
		var warning = MathF.Min( LockdownWarningSeconds, left * 0.5f );
		state.LockdownPhase = CityLockdownPhase.Warning;
		state.LockdownPhaseEnds = Time.Now + warning;
		state.LockdownReason = reason;
		state.LockdownBy = by;

		Log.Info( $"[City] Automatic lockdown ({by}): {reason}, until {endsAt:0}." );
		RpChatCommands.Broadcast( $"[City] LOCKDOWN: {reason}. Get indoors within {(int)MathF.Ceiling( warning )} s; police will arrest anyone caught outside." );
		return true;
	}

	/// <summary>Host: the game system that started a lockdown is done with it. Does nothing if the mayor's lockdown is on instead.</summary>
	public void EndAutoLockdown( string line )
	{
		var state = EnsureState();
		if ( !Networking.IsHost || !state.IsValid() || !_lockdownAutomatic || state.LockdownPhase == CityLockdownPhase.None )
			return;

		EndLockdown( state, line );
	}

	public bool TryStartLockdown( PlayerData by, string reason, out string error )
	{
		error = null;
		var state = EnsureState();

		if ( !CanCallLockdown( by ) || !state.IsValid() )
		{
			error = "Only the mayor (or the Police Chief when there's no mayor) can call a lockdown.";
			return false;
		}

		if ( state.LockdownPhase != CityLockdownPhase.None )
		{
			error = "A lockdown is already on. /unlockdown ends it.";
			return false;
		}

		reason = CleanText( reason, MaxLockdownReason );
		if ( reason.Length < MinLockdownReason )
		{
			error = "Usage: /lockdown <reason>. Everyone sees the reason.";
			return false;
		}

		if ( Time.Now < state.NextLockdown )
		{
			error = $"The next lockdown can be called in {JobManager.FormatCooldown( state.NextLockdown - Time.Now )}.";
			return false;
		}

		if ( LockdownNeedsPolice && !Online.Any( IsOfficer ) )
		{
			error = "There are no police online to enforce a lockdown.";
			return false;
		}

		_lockdownCaller = by;
		state.LockdownPhase = CityLockdownPhase.Warning;
		state.LockdownPhaseEnds = Time.Now + LockdownWarningSeconds;
		state.LockdownReason = reason;
		state.LockdownBy = by.DisplayName;
		state.NextLockdown = Time.Now + LockdownCooldownSeconds;

		var title = IsMayor( by ) ? "Mayor" : "Police Chief";
		Log.Info( $"[City] {by.SteamId} {by.DisplayName} called a lockdown: {reason}" );
		RpChatCommands.Broadcast( $"[City] LOCKDOWN called by {title} {by.DisplayName}: {reason}. Get indoors within {(int)LockdownWarningSeconds} s; police will arrest anyone caught outside." );
		return true;
	}

	public bool TryEndLockdown( PlayerData by, out string error )
	{
		error = null;
		var state = EnsureState();

		if ( !CanCallLockdown( by ) || !state.IsValid() )
		{
			error = "Only the mayor (or the Police Chief when there's no mayor) can end a lockdown.";
			return false;
		}

		if ( state.LockdownPhase == CityLockdownPhase.None )
		{
			error = "There's no lockdown on.";
			return false;
		}

		EndLockdown( state, $"[City] {by.DisplayName} ended the lockdown." );
		return true;
	}

	void EndLockdown( CityState state, string line )
	{
		state.LockdownPhase = CityLockdownPhase.None;
		state.LockdownPhaseEnds = 0f;
		state.LockdownReason = null;
		state.LockdownBy = null;
		_lockdownCaller = null;
		_lockdownAutomatic = false;

		Log.Info( $"[City] Lockdown over. {line}" );
		RpChatCommands.Broadcast( line );
	}

	void TickLockdown( CityState state )
	{
		if ( state.LockdownPhase == CityLockdownPhase.None )
			return;

		// it ends with the office of whoever called it (the mayor dies or leaves, the chief steps down); an automatic
		// one has no caller
		if ( !_lockdownAutomatic && !CanCallLockdown( _lockdownCaller ) )
		{
			EndLockdown( state, "[City] The lockdown is over: whoever called it is no longer in office." );
			return;
		}

		if ( Time.Now < state.LockdownPhaseEnds )
			return;

		if ( state.LockdownPhase == CityLockdownPhase.Warning )
		{
			var active = _lockdownAutomatic ? MathF.Max( 1f, _autoLockdownEndsAt - Time.Now ) : LockdownActiveSeconds;
			state.LockdownPhase = CityLockdownPhase.Active;
			state.LockdownPhaseEnds = Time.Now + active;
			RpChatCommands.Broadcast( _lockdownAutomatic
				? "[City] The lockdown is in force until the threat is over. Anyone caught outdoors can be arrested."
				: $"[City] The lockdown is in force for {JobManager.FormatCooldown( LockdownActiveSeconds )}. Anyone caught outdoors can be arrested." );
			return;
		}

		EndLockdown( state, "[City] The lockdown is over." );
	}
}
