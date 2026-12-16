/// <summary>
/// bongo.game: supplies a job starts with that aren't weapons (StartingItems holds prefabs only). Medics get
/// first-aid kits (2026-12-13: "the medic should spawn with that"), topped up on taking the job and on every
/// spawn, since kits are lost on death. Host only.
/// </summary>
public static class JobSupplies
{
	/// <summary>First-aid kits a medic is topped up to (the carry limit is PlayerData.MaxFirstAidKits).</summary>
	public const int MedicKits = 2;

	public static void Give( PlayerData data )
	{
		if ( !Networking.IsHost || !data.IsValid() ) return;

		if ( string.Equals( data.CurrentJob?.ResourceName, "medic", System.StringComparison.OrdinalIgnoreCase ) && data.FirstAidKits < MedicKits )
			data.GiveFirstAidKit( MedicKits - data.FirstAidKits );
	}
}
