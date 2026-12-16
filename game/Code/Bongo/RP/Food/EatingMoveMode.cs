using Sandbox.Movement;

/// <summary>
/// bongo.game: walking slowly while eating (docs/jobs-cook-and-shops.md, "Eating takes time"). The engine's walk,
/// capped at <see cref="SpeedFraction"/> of walk speed while <see cref="PlayerData.IsEating"/>. Scores just above
/// Sandbox's walk (0) and below swimming (10) and ladders (15), so water and ladders still work, and far below the
/// downed crawl (<see cref="DownedMoveMode"/>, 1500). Added by <see cref="FoodClient"/> on the owner's client only,
/// where movement runs.
/// </summary>
[Title( "Eating Walk" ), Category( "Roleplay" ), Icon( "lunch_dining" )]
public sealed class EatingMoveMode : MoveModeWalk
{
	public const int EatingScore = 5;
	public const float SpeedFraction = 0.45f;

	Player _player;

	bool IsEating
	{
		get
		{
			if ( !_player.IsValid() ) _player = GetComponent<Player>();
			return _player.IsValid() && _player.PlayerData?.IsEating == true;
		}
	}

	public override int Score( PlayerController controller ) => IsEating ? EatingScore : -1000;

	public override Vector3 UpdateMove( Rotation eyes, Vector3 input )
	{
		var wish = base.UpdateMove( eyes, input );
		return wish.ClampLength( MathF.Max( 0f, Controller.WalkSpeed * SpeedFraction ) );
	}
}
