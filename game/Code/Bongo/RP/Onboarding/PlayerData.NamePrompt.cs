/// <summary>
/// bongo.game: the first-join RP name prompt (RpNamePrompt, docs/ui-design.md "First-join RP name screen").
/// "Never set an RP name" is simply <see cref="RoleplayName"/> being empty: a returning player with a name
/// never sees the prompt. Closing it without a name counts as a skip, saved in <see cref="RpSaveData.NamePromptSkips"/>;
/// after <see cref="MaxNamePromptSkips"/> skips it stops asking (the M menu's Wallet tab and /name still work).
/// Host writes, the owner reads.
/// </summary>
public sealed partial class PlayerData
{
	/// <summary>Skips before the prompt stops asking: the first showing and one reminder.</summary>
	public const int MaxNamePromptSkips = 2;

	/// <summary>How often this player closed the name prompt without picking a name. Saved.</summary>
	[Sync( SyncFlags.FromHost )] public int NamePromptSkips { get; private set; }

	/// <summary>Whether the name prompt should still ask this player: no RP name yet, and not skipped for good.</summary>
	public bool NeedsNamePrompt => string.IsNullOrWhiteSpace( RoleplayName ) && NamePromptSkips < MaxNamePromptSkips;

	/// <summary>Owner: the prompt was closed without a name. Ignored once a name is set.</summary>
	[Rpc.Host]
	public void RequestSkipNamePrompt()
	{
		if ( Rpc.Caller != Network.Owner || !string.IsNullOrWhiteSpace( RoleplayName ) )
			return;

		NamePromptSkips = Math.Min( NamePromptSkips + 1, MaxNamePromptSkips );
		SaveRoleplayData();
	}

	/// <summary>
	/// Host, for /rpnametest reset (and run_csharp tests): back to a first join (no RP name, no skips), saved, and the
	/// owner's screen forgets it already showed the prompt this session, so it shows again as for a new player.
	/// </summary>
	public void ResetNamePrompt()
	{
		if ( !Networking.IsHost ) return;

		RoleplayName = null;
		NamePromptSkips = 0;
		SaveRoleplayData();

		if ( Network.Owner is not null )
			ReceiveNamePromptReset();
	}

	/// <summary>Host, for /rpnametest show: opens the prompt on this player's screen now, whatever the saved state.</summary>
	public void ShowNamePromptToOwner()
	{
		if ( !Networking.IsHost || Network.Owner is null ) return;
		ReceiveShowNamePrompt();
	}

	[Rpc.Owner( NetFlags.HostOnly | NetFlags.Reliable )]
	void ReceiveShowNamePrompt() => Bongo.RP.UI.RpNamePrompt.Current?.OpenForTesting();

	[Rpc.Owner( NetFlags.HostOnly | NetFlags.Reliable )]
	void ReceiveNamePromptReset() => Bongo.RP.UI.RpNamePrompt.Current?.ForgetSession();

	// RpSaveData.NamePromptSkips: missing in older saves, which read as 0 (the save version is unchanged).
	void RestoreNamePromptState( RpSaveData data ) => NamePromptSkips = Math.Clamp( data?.NamePromptSkips ?? 0, 0, MaxNamePromptSkips );
	void WriteNamePromptState( RpSaveData save ) => save.NamePromptSkips = NamePromptSkips;
}
