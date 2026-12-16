/// <summary>
/// bongo.game: the eater's own machine while eating (docs/jobs-cook-and-shops.md, "Eating takes time"). The gun
/// stays down: attack does nothing but cancel the meal, and so does switching weapon (nothing is used up). Walking
/// is slowed by <see cref="EatingMoveMode"/>, added here the first time. Taking damage doesn't cancel. Also the
/// <c>rp_eat</c> console command, for players who want eating on a key of their own (<c>bind x rp_eat</c>).
/// </summary>
public sealed class FoodClient : GameObjectSystem<FoodClient>
{
	BaseCombatWeapon _weaponAtStart;
	bool _wasEating;
	RealTimeSince _sinceCancel;

	public FoodClient( Scene scene ) : base( scene )
	{
		if ( scene.IsEditor )
			return;

		// before the weapons read their input this frame
		Listen( Stage.StartUpdate, -10, Tick, "FoodClient" );
	}

	static PlayerData LocalData => PlayerData.All.FirstOrDefault( x => x.IsValid() && x.IsMe );

	void Tick()
	{
		if ( Application.IsDedicatedServer ) return;

		var data = LocalData;
		var player = Player.FindLocalPlayer();
		if ( !data.IsValid() || !player.IsValid() || !data.IsEating )
		{
			_wasEating = false;
			return;
		}

		if ( !player.GetComponent<EatingMoveMode>( true ).IsValid() )
			player.GameObject.AddComponent<EatingMoveMode>( true );

		var weapon = player.GetComponent<PlayerInventory>()?.ActiveWeapon;
		if ( !_wasEating )
		{
			_wasEating = true;
			_weaponAtStart = weapon;
		}

		var attacked = Input.Pressed( "attack1" ) || Input.Pressed( "attack2" );
		Input.Clear( "attack1" );
		Input.Clear( "attack2" );

		if ( (attacked || weapon != _weaponAtStart) && _sinceCancel > 0.5f )
		{
			_sinceCancel = 0;
			data.RequestCancelEat();
		}
	}

	[ConCmd( "rp_eat", Help = "Eat or drink whatever in your pockets best fits your missing health (same as /eat or /consume)." )]
	static void EatCommand() => LocalData?.RequestEatBest();
}
