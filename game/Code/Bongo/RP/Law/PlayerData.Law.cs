/// <summary>
/// bongo.game: the law state of a player (wanted, jailed). On PlayerData so it outlives the Player
/// object: wanted persists through death, and jail survives a respawn. Host writes, everyone reads.
/// Times are <see cref="Time.Now"/> on the host, the same clock JobVoteManager's countdown uses.
/// LawSystem runs the expiry, the arrest and the release; docs/rp-gameplay-design.md, "Law".
/// </summary>
public sealed partial class PlayerData
{
	[Sync( SyncFlags.FromHost )] public bool IsWanted { get; private set; }
	[Sync( SyncFlags.FromHost )] public string WantedReason { get; private set; }

	/// <summary>Display name of whoever made them wanted, or null when a game system did.</summary>
	[Sync( SyncFlags.FromHost )] public string WantedBy { get; private set; }

	[Sync( SyncFlags.FromHost )] public float WantedUntil { get; private set; }
	[Sync( SyncFlags.FromHost )] public float WantedDuration { get; private set; }

	[Sync( SyncFlags.FromHost )] public bool IsJailed { get; private set; }
	[Sync( SyncFlags.FromHost )] public float JailedUntil { get; private set; }
	[Sync( SyncFlags.FromHost )] public float JailDuration { get; private set; }

	public float WantedSecondsLeft => IsWanted ? MathF.Max( 0f, WantedUntil - Time.Now ) : 0f;
	public float JailSecondsLeft => IsJailed ? MathF.Max( 0f, JailedUntil - Time.Now ) : 0f;

	/// <summary>
	/// Host: makes this player wanted, or refreshes the reason and the timer if they already are. The
	/// hook for every loop that detects a crime (register robbery, lockpicking a government door...):
	/// call it with the reason, and the player who reported it if there is one. Tells the player and
	/// the police. <paramref name="seconds"/> of 0 uses the server's wanted time
	/// (<see cref="LawSystem.WantedTime"/>). Returns false with the reason when it can't apply.
	/// </summary>
	public bool SetWanted( string reason, PlayerData setBy = null, float seconds = 0f )
	{
		return SetWanted( reason, setBy, seconds, out _ );
	}

	/// <inheritdoc cref="SetWanted(string, PlayerData, float)"/>
	public bool SetWanted( string reason, PlayerData setBy, float seconds, out string error )
	{
		error = null;

		if ( !Networking.IsHost )
		{
			error = "Only the host can do that.";
			return false;
		}

		if ( IsJailed )
		{
			error = $"{DisplayName} is already in jail.";
			return false;
		}

		// Crime/Terror: during their attack the terrorist is already wanted for it; a game system's own wanted (murder
		// of a downed player, the mayor's killer) adds nothing and doesn't shorten it
		if ( TerrorSystem.AbsorbsWanted( this, setBy ) )
			return true;

		if ( LawSystem.IsExempt( this ) )
		{
			error = $"{DisplayName} is crew and exempt from wanted (server setting).";
			return false;
		}

		reason = string.IsNullOrWhiteSpace( reason ) ? "No reason given" : reason.Trim();
		if ( reason.Length > LawSystem.MaxReasonLength )
			reason = reason[..LawSystem.MaxReasonLength];

		if ( seconds <= 0f )
			seconds = LawSystem.WantedTime;

		seconds = MathF.Max( 1f, seconds );

		var refreshed = IsWanted;
		IsWanted = true;
		WantedReason = reason;
		WantedBy = setBy.IsValid() ? setBy.DisplayName : null;
		WantedDuration = seconds;
		WantedUntil = Time.Now + seconds;

		LawSystem.NotifyWanted( this, setBy, refreshed );
		return true;
	}

	/// <summary>Host: no longer wanted. <paramref name="clearedBy"/> is null when it expired or ended in an arrest.</summary>
	public void ClearWanted( PlayerData clearedBy = null, bool notify = true )
	{
		if ( !Networking.IsHost || !IsWanted ) return;

		IsWanted = false;
		WantedReason = null;
		WantedBy = null;
		WantedUntil = 0f;
		WantedDuration = 0f;

		if ( notify )
			LawSystem.NotifyUnwanted( this, clearedBy );
	}

	/// <summary>Host: records the sentence. LawSystem.Jail is the entry point that also moves the player.</summary>
	internal void SetJailed( float seconds )
	{
		if ( !Networking.IsHost ) return;

		seconds = MathF.Max( 1f, seconds );
		IsJailed = true;
		JailDuration = seconds;
		JailedUntil = Time.Now + seconds;
		SaveRoleplayData();
	}

	/// <summary>Host: the sentence is over. LawSystem.Release is the entry point that also moves the player.</summary>
	internal void ClearJailed()
	{
		if ( !Networking.IsHost || !IsJailed ) return;

		IsJailed = false;
		JailedUntil = 0f;
		JailDuration = 0f;
		SaveRoleplayData();
	}

	/// <summary>Host, from LoadRoleplayData: a player who left mid-sentence (or wanted) picks up where they were.</summary>
	void RestoreLawState( RpSaveData data )
	{
		IsWanted = false;
		IsJailed = false;

		if ( data is null ) return;

		if ( data.JailSecondsLeft > 0f )
		{
			IsJailed = true;
			JailDuration = MathF.Max( data.JailSecondsLeft, data.JailDuration );
			JailedUntil = Time.Now + data.JailSecondsLeft;
		}

		if ( data.WantedSecondsLeft > 0f && !IsJailed )
		{
			IsWanted = true;
			WantedReason = data.WantedReason;
			WantedBy = null;
			WantedDuration = MathF.Max( data.WantedSecondsLeft, data.WantedDuration );
			WantedUntil = Time.Now + data.WantedSecondsLeft;
		}
	}

	/// <summary>Host, from SaveRoleplayData: what's left of the sentence and the wanted time.</summary>
	void WriteLawState( RpSaveData data )
	{
		data.JailSecondsLeft = JailSecondsLeft;
		data.JailDuration = IsJailed ? JailDuration : 0f;
		data.WantedSecondsLeft = WantedSecondsLeft;
		data.WantedDuration = IsWanted ? WantedDuration : 0f;
		data.WantedReason = IsWanted ? WantedReason : null;
	}
}
