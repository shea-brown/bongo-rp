using System.Text.Json;

/// <summary>
/// What survives between sessions for one player: money, RP name, and what's left of a jail sentence
/// or wanted time (so leaving doesn't dodge them). The job does not.
/// </summary>
public sealed class RpSaveData
{
	public int Version { get; set; } = 1;
	public int Money { get; set; }
	public string RoleplayName { get; set; }

	// bongo bank (Bank/PlayerData.Bank.cs). Missing in older files, which read as 0. Don't bump Version for
	// a new field: a file with another version is ignored, which would reset everyone's money.
	public int Bank { get; set; }

	// bongo law (Law/PlayerData.Law.cs). Missing in older files, which read as 0 / null.
	public float JailSecondsLeft { get; set; }
	public float JailDuration { get; set; }
	public float WantedSecondsLeft { get; set; }
	public float WantedDuration { get; set; }
	public string WantedReason { get; set; }

	// bongo inventory (Inventory/PlayerData.Inventory.cs): pockets and hotbar places. Missing in older files, which
	// read as null (empty pockets). Version unchanged on purpose: a version change drops every save.
	public RpInventorySave Inventory { get; set; }

	// bongo cars (Cars/PlayerData.Cars.cs): owned cars. Missing in older files, which read as null (no cars).
	public List<OwnedCarRecord> Cars { get; set; }

	// bongo phone (Phone/PlayerData.Phone.cs): number and contacts. Missing in older files, which read as null (a new
	// number, no contacts).
	public RpPhoneSave Phone { get; set; }

	// bongo RP name prompt (Onboarding/PlayerData.NamePrompt.cs): times the first-join name screen was closed without a
	// name. Missing in older files, which read as 0.
	public int NamePromptSkips { get; set; }

	// bongo gun license (Law/License/PlayerData.GunLicense.cs): play time left on it. Missing in older files, which read as 0
	// (no license).
	public float GunLicenseSecondsLeft { get; set; }
	public float GunLicenseDuration { get; set; }

	public DateTime SavedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// One JSON file per Steam ID in the game's data folder, with a .bak written first so a failed write
/// can't lose the balance. Ported from sousou63/DarkRP (MIT), minus its per-host save id: our server
/// is one host, so the files live under bongo/rp/players directly.
/// </summary>
public static class RpStorage
{
	const int CurrentVersion = 1;
	const string Directory = "bongo/rp/players";

	public static bool TryLoad( long steamId, out RpSaveData data )
	{
		data = null;
		if ( steamId <= 0 )
			return false;

		return TryRead( PrimaryPath( steamId ), out data ) || TryRead( BackupPath( steamId ), out data );
	}

	public static bool Save( long steamId, RpSaveData data )
	{
		if ( steamId <= 0 || data is null )
			return false;

		data.Version = CurrentVersion;
		data.SavedAtUtc = DateTime.UtcNow;

		var json = JsonSerializer.Serialize( data, new JsonSerializerOptions { WriteIndented = true } );

		try
		{
			if ( !FileSystem.Data.DirectoryExists( Directory ) )
				FileSystem.Data.CreateDirectory( Directory );

			FileSystem.Data.WriteAllText( BackupPath( steamId ), json );
			FileSystem.Data.WriteAllText( PrimaryPath( steamId ), json );
			return true;
		}
		catch ( Exception ex )
		{
			Log.Warning( ex, $"[RP] Failed to save player {steamId}." );
			return false;
		}
	}

	static bool TryRead( string path, out RpSaveData data )
	{
		data = null;
		if ( !FileSystem.Data.FileExists( path ) )
			return false;

		try
		{
			var loaded = JsonSerializer.Deserialize<RpSaveData>( FileSystem.Data.ReadAllText( path ) );
			if ( loaded is null || loaded.Version != CurrentVersion )
				return false;

			data = loaded;
			return true;
		}
		catch ( Exception ex )
		{
			Log.Warning( ex, $"[RP] Failed to read '{path}'." );
			return false;
		}
	}

	static string PrimaryPath( long steamId ) => $"{Directory}/{steamId}.json";
	static string BackupPath( long steamId ) => $"{Directory}/{steamId}.bak.json";
}
