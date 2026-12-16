/// <summary>
/// bongo.game: the roleplay state of a player, on PlayerData because it has to outlive the Player
/// object (which dies with the player). Money and RP name persist to disk (RpStorage), with the
/// rest of a jail sentence or wanted time (Law/PlayerData.Law.cs); the job is per session. Host writes, everyone reads. Ported from sousou63/DarkRP (MIT), where this lived on
/// Player and was reloaded from disk on every spawn.
/// </summary>
public sealed partial class PlayerData
{
	public const int MinRoleplayNameLength = 3;
	public const int MaxRoleplayNameLength = 24;
	public const string DefaultJobTitle = "Citizen";

	[Sync( SyncFlags.FromHost )] public int Money { get; private set; }
	[Sync( SyncFlags.FromHost )] public string JobDefinitionPath { get; private set; } = JobDefinition.DefaultResourcePath;
	[Sync( SyncFlags.FromHost )] public string JobTitle { get; private set; } = DefaultJobTitle;

	/// <summary>The name chosen with /name, or null for the Steam name.</summary>
	[Sync( SyncFlags.FromHost )] public string RoleplayName { get; private set; }

	/// <summary>Host-set <see cref="Time.Now"/> of the next payday, for the HUD's salary bar.</summary>
	[Sync( SyncFlags.FromHost )] public float NextPaydayTime { get; private set; }

	/// <summary>Host: when the next salary arrives.</summary>
	internal void SetNextPayday( float time ) => NextPaydayTime = time;

	/// <summary>Host only. Starts expired so a fresh join can pick a job at once.</summary>
	internal TimeSince TimeSinceJobChange { get; set; } = JobManager.JobChangeCooldownSeconds;

	bool _restoringRoleplayData;

	public JobDefinition CurrentJob => JobDefinition.Get( JobDefinitionPath ) ?? JobDefinition.GetDefault();

	/// <summary>The RP name if one is set, else the Steam name.</summary>
	public string DisplayName => string.IsNullOrWhiteSpace( RoleplayName ) ? Network.Owner?.DisplayName ?? "Unknown" : RoleplayName;

	public long SteamId => (long)(Network.Owner?.SteamId ?? default);

	/// <summary>This player's live Player, or null while they're dead.</summary>
	public Player Player => Network.Owner is null ? null : Player.FindForConnection( Network.Owner );

	public bool CanAfford( int amount ) => amount >= 0 && amount <= Money;

	public void GiveMoney( int amount )
	{
		if ( !Networking.IsHost || amount <= 0 ) return;

		Money += amount;
		SaveRoleplayData();
	}

	public bool TryTakeMoney( int amount )
	{
		if ( !Networking.IsHost || amount < 0 || !CanAfford( amount ) ) return false;

		Money -= amount;
		SaveRoleplayData();
		return true;
	}

	public void SetMoney( int amount )
	{
		if ( !Networking.IsHost ) return;

		Money = Math.Max( 0, amount );
		SaveRoleplayData();
	}

	/// <summary>Records the job. RoleplaySystem.ApplyJob is the entry point that also hands out items and clothing.</summary>
	internal void SetJob( JobDefinition definition )
	{
		if ( !Networking.IsHost || definition is null ) return;

		JobDefinitionPath = definition.ResourcePath;
		JobTitle = string.IsNullOrWhiteSpace( definition.Title ) ? DefaultJobTitle : definition.Title.Trim();
	}

	/// <summary>Sets the RP name after validating it. Returns false with the reason when it can't be used.</summary>
	public bool TrySetRoleplayName( string roleplayName, out string error )
	{
		error = null;
		if ( !Networking.IsHost ) return false;

		if ( !TryNormalizeRoleplayName( roleplayName, out var normalized, out error ) )
			return false;

		if ( string.Equals( RoleplayName, normalized, StringComparison.Ordinal ) )
		{
			error = "You're already using this RP name.";
			return false;
		}

		if ( IsRoleplayNameTaken( normalized ) )
		{
			error = "This RP name is already taken.";
			return false;
		}

		RoleplayName = normalized;
		SaveRoleplayData();
		return true;
	}

	public static bool TryNormalizeRoleplayName( string value, out string normalizedName, out string error )
	{
		normalizedName = null;
		error = $"RP name must be {MinRoleplayNameLength}-{MaxRoleplayNameLength} characters.";

		if ( string.IsNullOrWhiteSpace( value ) )
			return false;

		normalizedName = string.Join( " ", value.Trim().Split( ' ', StringSplitOptions.RemoveEmptyEntries ) );
		if ( normalizedName.Length < MinRoleplayNameLength || normalizedName.Length > MaxRoleplayNameLength )
			return false;

		foreach ( var character in normalizedName )
		{
			if ( char.IsLetterOrDigit( character ) || character is ' ' or '-' or '_' or '\'' )
				continue;

			error = "RP name can only contain letters, numbers, spaces, apostrophes, '-' or '_'.";
			normalizedName = null;
			return false;
		}

		error = null;
		return true;
	}

	bool IsRoleplayNameTaken( string normalizedName )
	{
		foreach ( var other in All )
		{
			if ( !other.IsValid() || other == this )
				continue;

			if ( string.Equals( other.DisplayName, normalizedName, StringComparison.OrdinalIgnoreCase ) )
				return true;
		}

		return false;
	}

	/// <summary>Host: restores money and RP name from disk, or starts a new player with the starting money.</summary>
	internal void LoadRoleplayData()
	{
		if ( !Networking.IsHost ) return;

		_restoringRoleplayData = true;
		try
		{
			if ( RpStorage.TryLoad( SteamId, out var data ) )
			{
				Money = Math.Max( 0, data.Money );
				RoleplayName = TryNormalizeRoleplayName( data.RoleplayName, out var name, out _ ) ? name : null;
				RestoreLawState( data );
				RestoreBankState( data );
			}
			else
			{
				Money = Math.Max( 0, RoleplaySystem.StartingMoney );
				RoleplayName = null;
				RestoreLawState( null );
				RestoreBankState( null );
			}

			// inventory (Inventory/PlayerData.Inventory.cs); data is null for a new player
			RestoreInventoryState( data );
			RestoreCarState( data ); // cars (Cars/PlayerData.Cars.cs); data is null for a new player
			RestorePhoneState( data ); // phone number and contacts (Phone/PlayerData.Phone.cs)
			RestoreNamePromptState( data ); // first-join name prompt skips (Onboarding/PlayerData.NamePrompt.cs)
			RestoreGunLicenseState( data ); // gun license time left (Law/License/PlayerData.GunLicense.cs)
		}
		finally
		{
			_restoringRoleplayData = false;
		}
	}

	internal void SaveRoleplayData()
	{
		if ( !Networking.IsHost || _restoringRoleplayData ) return;

		var save = new RpSaveData { Money = Money, RoleplayName = RoleplayName };
		WriteLawState( save );
		WriteBankState( save );
		WriteInventoryState( save );
		WriteCarState( save );
		WritePhoneState( save );
		WriteNamePromptState( save );
		WriteGunLicenseState( save );
		RpStorage.Save( SteamId, save );
	}
}
