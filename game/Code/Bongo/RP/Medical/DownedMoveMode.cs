using Sandbox.Movement;

/// <summary>
/// bongo.game: the downed crawl (2026-12-09: "you can kind of hobble and crawl very slowly, or give up").
/// Movement is the engine's walk, crouched (the collider stays the crouched hull), at
/// <see cref="DownedSystem.CrawlSpeed"/> of walk speed (0.15 of 275, about 41 units a second).
/// What the body looks like is <see cref="DownedPose"/>'s: the citizen has no crawl clip, so it's posed from code.
///
/// A move mode beside Sandbox's own (walk 0, swim 10, ladder 15, noclip 1000): it scores
/// <see cref="CrawlScore"/> while the player is down, so it wins over all of them (no ladders, no swimming up,
/// no noclip), and loses to SitMoveMode's 10000, so a seat still takes a downed body (the chair path with
/// <see cref="DownedSystem.Crawl"/> off, or a car later). It's a <see cref="MoveModeWalk"/>, so ground, steps and
/// slopes behave as walking does.
///
/// Added by <see cref="DownedClient"/> on the owner's client only, where input and movement run (local, not
/// networked: every peer poses the body from the synced IsDowned, DownedPose). While it's the active mode the owner's controller is held:
/// crouched (duck button cleared, so nothing stands them up), no jump (JumpSpeed 0; Space is the give-up hold), and
/// no pressing (EnablePressing off: no doors, no getting into cars, no buttons). The old values come back when the
/// mode ends, which is when a revive clears IsDowned. Sprint does nothing: the speed is capped.
/// </summary>
[Title( "Downed Crawl" ), Category( "Roleplay" ), Icon( "accessible" )]
public sealed class DownedMoveMode : MoveModeWalk
{
	/// <summary>Above every Sandbox move mode but a seat (SitMoveMode, 10000).</summary>
	public const int CrawlScore = 1500;

	Player _player;
	bool _held;
	float _jumpSpeed;
	string _duckButton;
	bool _enablePressing;

	bool IsDowned
	{
		get
		{
			if ( !_player.IsValid() )
				_player = GetComponent<Player>();

			return _player.IsValid() && _player.IsDowned;
		}
	}

	public override int Score( PlayerController controller ) => IsDowned ? CrawlScore : -1000;

	public override Vector3 UpdateMove( Rotation eyes, Vector3 input )
	{
		var wish = base.UpdateMove( eyes, input );
		var speed = MathF.Max( 0f, Controller.WalkSpeed * DownedSystem.CrawlSpeed );
		return wish.ClampLength( speed );
	}

	/// <summary>
	/// The eye the third person camera hangs off: the crouched eye, or <see cref="DownedPose.EyeHeight"/> above the
	/// ground while the body lies in a crawl pose and that's set. Owner only (this mode only exists there), so it moves
	/// nobody else's view; other peers only use our eyes for where the head looks.
	/// </summary>
	public override Transform CalculateEyeTransform()
	{
		var eyes = base.CalculateEyeTransform();

		if ( IsDowned && DownedPose.ActivePose != DownedPose.PoseCrouch && DownedPose.EyeHeight > 0f )
			eyes.Position = Controller.WorldPosition + Vector3.Up * DownedPose.EyeHeight;

		return eyes;
	}

	public override void OnModeBegin()
	{
		base.OnModeBegin();

		if ( IsProxy || _held )
			return;

		_held = true;
		_jumpSpeed = Controller.JumpSpeed;
		_duckButton = Controller.DuckButton;
		_enablePressing = Controller.EnablePressing;

		Controller.JumpSpeed = 0f;
		Controller.DuckButton = "";
		Controller.EnablePressing = false;

		if ( Controller.Pressed.IsValid() )
			Controller.StopPressing();

		Controller.UpdateDucking( true );
	}

	public override void PrePhysicsStep()
	{
		// stays crouched: nothing else should stand them up, but a crouch that didn't take is tried again
		if ( !IsProxy && _held && !Controller.IsDucking )
			Controller.UpdateDucking( true );

		base.PrePhysicsStep();
	}

	public override void OnModeEnd( MoveMode next )
	{
		base.OnModeEnd( next );
		Release();
	}

	protected override void OnDisabled()
	{
		base.OnDisabled();
		Release();
	}

	/// <summary>Gives the controller its own settings back. With the duck button back, the controller stands them up when there's room.</summary>
	void Release()
	{
		if ( !_held )
			return;

		_held = false;

		if ( !Controller.IsValid() )
			return;

		Controller.JumpSpeed = _jumpSpeed;
		Controller.DuckButton = _duckButton;
		Controller.EnablePressing = _enablePressing;
	}
}
