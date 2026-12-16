/// <summary>
/// A roleplay job: what it pays, who can take it, what it hands out. One .jobdef per job under
/// Assets/bongo/rp/jobs. Ported from sousou63/DarkRP (MIT), see docs/darkrp-port.md.
/// </summary>
[AssetType( Name = "RP Job", Extension = "jobdef", Category = "Bongo RP", Flags = AssetTypeFlags.NoEmbedding | AssetTypeFlags.IncludeThumbnails )]
public sealed class JobDefinition : GameResource, IDefinitionResource
{
	public const string DefaultResourcePath = "bongo/rp/jobs/citizen.jobdef";
	public const string GovernmentCategory = "Government";

	[Property] public string Title { get; set; }
	[Property] public string Description { get; set; }

	/// <summary>Civilian, Government, Services, Commerce or Criminal. Government jobs can use government doors.</summary>
	[Property] public string Category { get; set; } = "Civilian";

	[Property] public Color AccentColor { get; set; } = Color.Transparent;

	/// <summary>Paid every salary interval (see RoleplaySystem.SalaryInterval).</summary>
	[Property] public int Salary { get; set; } = 45;

	/// <summary>
	/// The job's slots with few players online, and its floor when <see cref="SlotShare"/> scales it up.
	/// 0 means unlimited. JobManager.EffectiveMaxPlayers is the number to check.
	/// </summary>
	[Property] public int MaxPlayers { get; set; }

	/// <summary>
	/// Fraction of the players online this job may hold, when that's more than <see cref="MaxPlayers"/>:
	/// 0.15 gives 15 slots at 100 players. 0 keeps the job at <see cref="MaxPlayers"/> (leaders stay at 1).
	/// docs/jobs-city-services.md, "Job slots that scale".
	/// </summary>
	[Property, Range( 0f, 1f )] public float SlotShare { get; set; }

	/// <summary>Most slots <see cref="SlotShare"/> can reach. 0 means no cap. Never lowers <see cref="MaxPlayers"/>.</summary>
	[Property] public int SlotCap { get; set; }

	/// <summary>Gets 911 calls (EmergencyCalls) and can /respond, on top of every Government job. The Medic.</summary>
	[Property] public bool TakesEmergencyCalls { get; set; }

	/// <summary>Everyone online votes before the job is given.</summary>
	[Property] public bool RequiresVote { get; set; }

	/// <summary>Chat command that takes the job, like "/police".</summary>
	[Property] public string Command { get; set; }

	[Property] public int Order { get; set; }

	/// <summary>Weapon prefabs given with the job, on top of the Sandbox defaults.</summary>
	[Property] public string[] StartingItems { get; set; } = [];

	/// <summary>Keep the player's own avatar instead of dressing them for the job.</summary>
	[Property] public bool UseOwnerAvatarAppearance { get; set; }

	/// <summary>When dressing for the job, keep the owner's avatar items that don't clash with the job clothing.</summary>
	[Property] public bool PreserveOwnerAvatarAppearance { get; set; } = true;

	/// <summary>Clothing resources worn for the job.</summary>
	[Property] public string[] Clothing { get; set; } = [];

	/// <summary>Can pick locked doors with the lockpick.</summary>
	[Property] public bool CanLockpick { get; set; }

	[Property] public bool IsDefault { get; set; }

	public bool IsGovernment => string.Equals( Category?.Trim(), GovernmentCategory, StringComparison.OrdinalIgnoreCase );

	public static IReadOnlyList<JobDefinition> GetAll()
	{
		return ResourceLibrary.GetAll<JobDefinition>()
			.OrderBy( x => x.Order )
			.ThenBy( x => x.Category )
			.ThenBy( x => x.Title )
			.ToArray();
	}

	public static JobDefinition Get( string resourcePath )
	{
		if ( string.IsNullOrWhiteSpace( resourcePath ) )
			return null;

		return ResourceLibrary.Get<JobDefinition>( resourcePath );
	}

	public static JobDefinition GetDefault()
	{
		return Get( DefaultResourcePath )
			?? GetAll().FirstOrDefault( x => x.IsDefault )
			?? GetAll().FirstOrDefault();
	}

	/// <summary>Finds the job whose chat command is <paramref name="command"/> ("/police" or "police").</summary>
	public static JobDefinition FindByCommand( string command )
	{
		if ( string.IsNullOrWhiteSpace( command ) )
			return null;

		var wanted = command.Trim().TrimStart( '/' );
		return GetAll().FirstOrDefault( x => string.Equals( (x.Command ?? "").TrimStart( '/' ), wanted, StringComparison.OrdinalIgnoreCase ) );
	}

	/// <summary>Finds a job by its resource path, command or title.</summary>
	public static JobDefinition Find( string query )
	{
		if ( string.IsNullOrWhiteSpace( query ) )
			return null;

		return Get( query )
			?? FindByCommand( query )
			?? GetAll().FirstOrDefault( x => string.Equals( x.Title, query.Trim(), StringComparison.OrdinalIgnoreCase ) );
	}

	public Color GetDisplayColor()
	{
		if ( AccentColor.a > 0f )
			return AccentColor;

		return Category?.Trim() switch
		{
			"Government" => new Color( 0.4549f, 0.7529f, 0.9882f ),
			"Services" => new Color( 0.3882f, 0.9020f, 0.7451f ),
			"Commerce" => new Color( 1.0000f, 0.8196f, 0.4000f ),
			"Criminal" => new Color( 1.0000f, 0.5294f, 0.5294f ),
			_ => new Color( 0.8471f, 0.9098f, 1.0000f )
		};
	}
}

public static class JobManager
{
	public const float JobChangeCooldownSeconds = 60.0f;

	public static int CountPlayers( JobDefinition definition ) => CountPlayers( definition?.ResourcePath );

	public static int CountPlayers( string resourcePath )
	{
		if ( string.IsNullOrWhiteSpace( resourcePath ) || Game.ActiveScene is null )
			return 0;

		return Game.ActiveScene.GetAll<PlayerData>()
			.Count( x => string.Equals( x.JobDefinitionPath, resourcePath, StringComparison.OrdinalIgnoreCase ) );
	}

	/// <summary>Whether there is room in the job. The player's current job always has room for them.</summary>
	public static bool CanJoin( PlayerData player, JobDefinition definition, out string reason )
	{
		reason = null;

		if ( player is null || definition is null )
		{
			reason = "Invalid job selection.";
			return false;
		}

		if ( string.Equals( player.JobDefinitionPath, definition.ResourcePath, StringComparison.OrdinalIgnoreCase ) )
			return true;

		var max = EffectiveMaxPlayers( definition );
		if ( max > 0 && CountPlayers( definition ) >= max )
		{
			reason = "This job is full.";
			return false;
		}

		// Government/CitySystem: a mayor killed in office waits before running again
		if ( !CitySystem.CanTakeJob( player, definition, out reason ) )
			return false;

		return true;
	}

	/// <summary>Players in the server right now (a PlayerData is destroyed when its player leaves).</summary>
	public static int CountOnline()
	{
		if ( Game.ActiveScene is null )
			return 0;

		return Game.ActiveScene.GetAll<PlayerData>().Count( x => x.IsValid() && x.Network.Owner is not null );
	}

	/// <summary>
	/// The job's slots right now: the larger of its floor (<see cref="JobDefinition.MaxPlayers"/>) and its
	/// share of the players online, the share capped at <see cref="JobDefinition.SlotCap"/>. 0 means
	/// unlimited. Players already in the job keep it when the number drops; the job just stops taking new
	/// ones until it's under again.
	/// </summary>
	public static int EffectiveMaxPlayers( JobDefinition definition ) => EffectiveMaxPlayers( definition, CountOnline() );

	/// <inheritdoc cref="EffectiveMaxPlayers(JobDefinition)"/>
	public static int EffectiveMaxPlayers( JobDefinition definition, int online )
	{
		// Crime/Terror: the Terrorist's slots are server settings (1, scaling slowly to bongo.terror.max_slots)
		if ( TerrorSystem.IsTerroristJob( definition ) )
			return TerrorSystem.Slots( online );

		if ( definition is null || definition.MaxPlayers <= 0 )
			return 0;

		var floor = definition.MaxPlayers;
		if ( definition.SlotShare <= 0f )
			return floor;

		// in double, less a hair: 100 x 0.15f is 15.0000006 in float, which would round up to 16
		var scaled = (int)Math.Ceiling( Math.Max( 0, online ) * (double)definition.SlotShare - 0.0001 );
		if ( definition.SlotCap > 0 )
			scaled = Math.Min( scaled, definition.SlotCap );

		return Math.Max( floor, scaled );
	}

	/// <summary>Whether someone not in the job can take it now (the M menu's "full").</summary>
	public static bool IsFull( JobDefinition definition )
	{
		var max = EffectiveMaxPlayers( definition );
		return max > 0 && CountPlayers( definition ) >= max;
	}

	/// <summary>"3 / 8", or "3 / Unlimited" (<paramref name="unlimited"/>).</summary>
	public static string FormatSlots( JobDefinition definition, string unlimited = "Unlimited" )
	{
		var count = CountPlayers( definition );
		var max = EffectiveMaxPlayers( definition );
		return max > 0 ? $"{count} / {max}" : $"{count} / {unlimited}";
	}

	public static string FormatCooldown( float seconds )
	{
		var wholeSeconds = Math.Max( 0, (int)MathF.Ceiling( seconds ) );
		var minutes = wholeSeconds / 60;
		var remainingSeconds = wholeSeconds % 60;

		if ( minutes <= 0 ) return $"{remainingSeconds}s";
		if ( remainingSeconds <= 0 ) return $"{minutes}m";
		return $"{minutes}m {remainingSeconds}s";
	}
}
