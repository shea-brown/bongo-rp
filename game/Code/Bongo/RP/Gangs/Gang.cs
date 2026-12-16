/// <summary>
/// bongo.game: the two street gangs (docs/jobs-crime-and-trade.md, "Built: gang turf"; 2026-12-14: "I'm seeing
/// it as like a red team versus blue team type thing"). Stored as an int on synced state, so keep the numbers.
/// </summary>
public enum Gang
{
	None = 0,
	Red = 1,
	Blue = 2,
}

/// <summary>
/// bongo.game: who's in which gang, every peer. A Red Gangster is Red, a Blue Gangster is Blue (one job each, so the
/// scoreboard colours them from the jobdef), and the Mob Boss leads whichever gang he picked (<c>/gang red|blue</c>;
/// <see cref="PlayerData.BossGang"/>, given the smaller gang when he takes the job).
///
/// The Red job is the old <c>gangster.jobdef</c>, retitled: keeping its path means no stale compiled
/// <c>gangster.jobdef_c</c> lingers as a third, gangless job in the editor or a publish, and the city's gang ban and
/// older test commands that name the path keep working.
/// </summary>
public static class Gangs
{
	public const string RedJobPath = "bongo/rp/jobs/gangster.jobdef";
	public const string BlueJobPath = "bongo/rp/jobs/blue_gangster.jobdef";
	public const string MobBossJobPath = "bongo/rp/jobs/mob_boss.jobdef";

	public static readonly Color RedColor = new( 0.92f, 0.2f, 0.2f );
	public static readonly Color BlueColor = new( 0.22f, 0.45f, 1f );
	public static readonly Color NeutralColor = new( 0.86f, 0.86f, 0.84f );

	public static Color ColorOf( Gang gang ) => gang switch
	{
		Gang.Red => RedColor,
		Gang.Blue => BlueColor,
		_ => NeutralColor,
	};

	/// <summary>"Red", "Blue", "nobody".</summary>
	public static string NameOf( Gang gang ) => gang switch
	{
		Gang.Red => "Red",
		Gang.Blue => "Blue",
		_ => "nobody",
	};

	/// <summary>"the Red gang", "the Blue gang", "nobody".</summary>
	public static string TheGang( Gang gang ) => gang == Gang.None ? "nobody" : $"the {NameOf( gang )} gang";

	public static Gang Rival( Gang gang ) => gang switch
	{
		Gang.Red => Gang.Blue,
		Gang.Blue => Gang.Red,
		_ => Gang.None,
	};

	public static bool TryParse( string text, out Gang gang )
	{
		gang = (text ?? "").Trim().ToLowerInvariant() switch
		{
			"red" or "r" => Gang.Red,
			"blue" or "b" => Gang.Blue,
			"none" or "neutral" or "nobody" or "n" => Gang.None,
			_ => (Gang)(-1),
		};
		return (int)gang >= 0;
	}

	static bool HasJob( PlayerData data, string path ) =>
		data.IsValid() && string.Equals( data.JobDefinitionPath, path, StringComparison.OrdinalIgnoreCase );

	public static bool IsMobBoss( PlayerData data ) => HasJob( data, MobBossJobPath );

	/// <summary>The gang job for <paramref name="gang"/>: Red Gangster or Blue Gangster.</summary>
	public static string JobPathOf( Gang gang ) => gang switch
	{
		Gang.Red => RedJobPath,
		Gang.Blue => BlueJobPath,
		_ => null,
	};

	/// <summary>Which gang <paramref name="data"/> is in. Every peer (job and boss choice are synced).</summary>
	public static Gang GangOf( PlayerData data )
	{
		if ( !data.IsValid() ) return Gang.None;
		if ( HasJob( data, RedJobPath ) ) return Gang.Red;
		if ( HasJob( data, BlueJobPath ) ) return Gang.Blue;
		if ( IsMobBoss( data ) && data.BossGang is 1 or 2 ) return (Gang)data.BossGang;
		return Gang.None;
	}

	/// <summary>Players online, with a connection.</summary>
	public static IEnumerable<PlayerData> Online => PlayerData.All.Where( x => x.IsValid() && x.Network.Owner is not null );

	public static IEnumerable<PlayerData> Members( Gang gang ) => gang == Gang.None ? [] : Online.Where( x => GangOf( x ) == gang );

	/// <summary>The gang with fewer members online (Red on a tie): where a new gangster or Mob Boss goes.</summary>
	public static Gang Smaller( PlayerData except = null )
	{
		var red = Online.Count( x => x != except && GangOf( x ) == Gang.Red );
		var blue = Online.Count( x => x != except && GangOf( x ) == Gang.Blue );
		return blue < red ? Gang.Blue : Gang.Red;
	}

	/// <summary>
	/// "gangster" (the job's old command and title) as a job: the smaller gang's. Null for anything else. For test
	/// commands that still say <c>/crimetest job gangster</c>.
	/// </summary>
	public static JobDefinition JobForAlias( string name )
	{
		var wanted = (name ?? "").Trim().TrimStart( '/' );
		if ( !string.Equals( wanted, "gangster", StringComparison.OrdinalIgnoreCase ) ) return null;
		return JobDefinition.Get( JobPathOf( Smaller() ) );
	}
}
