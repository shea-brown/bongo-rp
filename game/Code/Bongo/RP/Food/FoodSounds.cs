/// <summary>
/// bongo.game: eating and drinking sounds (docs/jobs-cook-and-shops.md, "Built: eating sounds"; backlog 2026-12-13,
/// "chips munch, soda sip, a consume sound for food"). Every client watches the synced <see cref="PlayerData.EatingId"/>
/// and plays the food's sound at the eater's head, following them, heard nearby (3D): a crunch for chips and tacos, a
/// sip for drinks, a soft chew for everything else. It plays when eating starts and again while the meal lasts, and
/// fades out if the meal is cancelled. Needs no RPC. The sounds are synthesised by tools/audio/make_food_sounds.py.
/// </summary>
public sealed class FoodSounds : GameObjectSystem<FoodSounds>
{
	public const string Crunch = "bongo/sounds/eat_crunch.sound";
	public const string Chew = "bongo/sounds/eat_chew.sound";
	public const string Sip = "bongo/sounds/drink_sip.sound";

	[Title( "Food: Eating Sound Volume" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 340 ), Range( 0, 2 ), Step( 0.1f )]
	[ConVar( "bongo.food.eat_volume", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Loudness of the eating and drinking sounds players hear from each other (1 normal, 0 off)." )]
	public static float EatVolume { get; set; } = 1f;

	/// <summary>A repeat isn't started with less than this much of the meal left (it would be cut off).</summary>
	[Title( "Food: Eating Sound Repeat Cutoff" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 341 ), Range( 0, 2 ), Step( 0.1f )]
	[ConVar( "bongo.food.eat_repeat_min", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds of a meal that must be left for its eating sound to play again." )]
	public static float RepeatMinSeconds { get; set; } = 0.5f;

	sealed class Eater
	{
		public string FoodId;
		public float EndsAt;
		public SoundHandle Handle;
		public RealTimeSince SincePlayed;
	}

	readonly Dictionary<PlayerData, Eater> _eaters = new();
	readonly List<PlayerData> _gone = new();

	public FoodSounds( Scene scene ) : base( scene )
	{
		if ( scene.IsEditor )
			return;

		Listen( Stage.FinishUpdate, 0, Tick, "FoodSounds" );
	}

	/// <summary>The sound for a food: a crunch, a sip or a chew.</summary>
	public static string SoundFor( FoodItem food ) => food is null ? null : food.Drink ? Sip : food.Crunchy ? Crunch : Chew;

	void Tick()
	{
		if ( Application.IsDedicatedServer ) return;

		foreach ( var data in PlayerData.All )
		{
			if ( !data.IsValid() || !data.IsEating ) continue;

			var player = data.Player;
			if ( !player.IsValid() ) continue;

			var head = player.WorldPosition + Vector3.Up * 60f;

			if ( !_eaters.TryGetValue( data, out var eater ) || eater.FoodId != data.EatingId || eater.EndsAt != data.EatingEndsAt )
			{
				// a new meal (or a new one straight after the last)
				eater?.Handle?.Stop( 0.1f );
				eater = new Eater { FoodId = data.EatingId, EndsAt = data.EatingEndsAt };
				_eaters[data] = eater;
				eater.Handle = Play( data.EatingId, head );
				eater.SincePlayed = 0;
				continue;
			}

			if ( eater.Handle is { IsStopped: false } handle )
			{
				handle.Position = head;
			}
			else if ( eater.SincePlayed > 0.4f && data.EatingEndsAt - Time.Now > RepeatMinSeconds )
			{
				// (the 0.4 s floor: a sound that failed to load must not be retried every frame)
				eater.Handle = Play( data.EatingId, head );
				eater.SincePlayed = 0;
			}
		}

		// meals that ended: a finished one plays out, a cancelled one fades
		_gone.Clear();
		foreach ( var (data, eater) in _eaters )
		{
			if ( data.IsValid() && data.IsEating ) continue;

			var cancelled = !data.IsValid() || Time.Now < eater.EndsAt - 0.15f;
			if ( cancelled ) eater.Handle?.Stop( 0.15f );
			_gone.Add( data );
		}

		foreach ( var data in _gone )
			_eaters.Remove( data );
	}

	static SoundHandle Play( string foodId, Vector3 position )
	{
		if ( EatVolume <= 0f ) return null;

		var path = SoundFor( FoodCatalog.Get( foodId ) );
		if ( path is null ) return null;

		var handle = Sound.Play( path, position );
		if ( handle is not null ) handle.Volume *= EatVolume;
		return handle;
	}
}
