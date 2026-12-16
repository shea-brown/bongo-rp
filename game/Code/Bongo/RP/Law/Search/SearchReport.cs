/// <summary>
/// What a police search found, sent from the host to the officer alone (<see cref="PoliceSearch"/>) as JSON and shown in
/// <see cref="Bongo.RP.UI.SearchPanel"/>. Nobody else gets it.
/// </summary>
public sealed class SearchReport
{
	/// <summary>The target's PlayerData object id, for the seize buttons.</summary>
	public Guid TargetId { get; set; }

	public string TargetName { get; set; }
	public string TargetJob { get; set; }
	public bool TargetWanted { get; set; }

	/// <summary>False for Government jobs: their guns are issued, no license needed.</summary>
	public bool LicenseRequired { get; set; } = true;

	public bool Licensed { get; set; }

	/// <summary>Seconds left on the license when the report was made.</summary>
	public float LicenseSecondsLeft { get; set; }

	public List<SearchWeaponLine> Weapons { get; set; } = new();
	public List<SearchFinding> Contraband { get; set; } = new();

	/// <summary>Anything else worth knowing ("Owns 2 illegal money printers").</summary>
	public List<string> Notes { get; set; } = new();

	/// <summary>A line about the last seizure, after a seize button ("Seized 2 guns").</summary>
	public string Outcome { get; set; }

	/// <summary>Host <see cref="Time.Now"/> when it was made, so the panel can count the license down.</summary>
	public float MadeAt { get; set; }

	public int IllegalWeaponCount => Weapons.Count( x => x.Illegal );
	public int SeizableContrabandCount => Contraband.Where( x => x.Seizable ).Sum( x => Math.Max( 1, x.Count ) );
}

public sealed class SearchWeaponLine
{
	public string Title { get; set; }

	/// <summary>"In hand", "Hotbar" or "Pockets".</summary>
	public string Where { get; set; }

	/// <summary>Needs a license to carry (a gun, launcher or grenade).</summary>
	public bool Firearm { get; set; }

	/// <summary>Job gear: comes with the job (or with everyone's spawn), so no license is needed for it.</summary>
	public bool Issued { get; set; }

	/// <summary>A firearm, not issued, carried with no license: police may seize it.</summary>
	public bool Illegal { get; set; }
}
