/// <summary>
/// bongo.game: a player's gun license (docs/crime-launch-plan.md, "Built: D"). Bought from the clerk at the town hall
/// desk (<see cref="GunLicenseOffice"/>), valid for <see cref="GunLicenseOffice.Minutes"/> of play; it makes carrying a
/// firearm legal when police search you (<see cref="PoliceSearch"/>). On PlayerData so it outlives the body, and saved
/// with the rest of the player (what's left of it, like wanted time). Host writes, everyone reads (the HUD and the
/// clerk's menu show it to its holder; the search reads it on the host).
/// </summary>
public sealed partial class PlayerData
{
	/// <summary>Host <see cref="Time.Now"/> when the license runs out; 0 for none.</summary>
	[Sync( SyncFlags.FromHost )] public float GunLicenseUntil { get; private set; }

	/// <summary>How long the current license was issued for, for the HUD's drain.</summary>
	[Sync( SyncFlags.FromHost )] public float GunLicenseDuration { get; private set; }

	public bool HasGunLicense => GunLicenseUntil > 0f && GunLicenseUntil > Time.Now;

	public float GunLicenseSecondsLeft => HasGunLicense ? GunLicenseUntil - Time.Now : 0f;

	/// <summary>Host: a license valid for <paramref name="seconds"/> from now (replacing any time left).</summary>
	internal void GrantGunLicense( float seconds )
	{
		if ( !Networking.IsHost ) return;

		seconds = MathF.Max( 1f, seconds );
		GunLicenseDuration = seconds;
		GunLicenseUntil = Time.Now + seconds;
		SaveRoleplayData();
	}

	/// <summary>Host: no license (revoked, or expired and tidied up).</summary>
	internal void ClearGunLicense()
	{
		if ( !Networking.IsHost || GunLicenseUntil <= 0f ) return;

		GunLicenseUntil = 0f;
		GunLicenseDuration = 0f;
		SaveRoleplayData();
	}

	/// <summary>Host, from SaveRoleplayData.</summary>
	void WriteGunLicenseState( RpSaveData data )
	{
		data.GunLicenseSecondsLeft = GunLicenseSecondsLeft;
		data.GunLicenseDuration = HasGunLicense ? GunLicenseDuration : 0f;
	}

	/// <summary>Host, from LoadRoleplayData: a player who left with time on their license gets it back. Null: a new player.</summary>
	void RestoreGunLicenseState( RpSaveData data )
	{
		GunLicenseUntil = 0f;
		GunLicenseDuration = 0f;

		if ( data is null || data.GunLicenseSecondsLeft <= 0f ) return;

		GunLicenseDuration = MathF.Max( data.GunLicenseSecondsLeft, data.GunLicenseDuration );
		GunLicenseUntil = Time.Now + data.GunLicenseSecondsLeft;
	}
}
