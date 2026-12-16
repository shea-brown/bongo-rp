/// <summary>
/// Hold attack at a locked door for a few seconds to pick it open. Only jobs with CanLockpick (the
/// thief) get anywhere with it; the door says so in its tooltip. Ported from sousou63/DarkRP (MIT).
/// </summary>
[Title( "Lockpick" )]
public sealed class LockpickWeapon : MeleeWeapon
{
	const float TraceDistance = 220.0f;
	const float HoldSeconds = 8.0f;
	const float AttemptSoundInterval = 2.0f;

	RoleplayDoor _target;
	TimeSince _holdTime;
	TimeSince _sinceAttemptSound;
	bool _triggered;

	public LockpickWeapon()
	{
		PrimaryAutomatic = false;
		SecondaryAutomatic = false;
		Damage = 0f;
		SwingForce = 0f;
	}

	// the lock is worked from Think, nothing is swung
	public override bool CanPrimaryAttack() => false;
	public override bool CanSecondaryAttack() => false;

	protected override void Think()
	{
		base.Think();

		if ( !IsHeld )
		{
			ResetHold();
			return;
		}

		var player = Owner;
		var door = KeysWeapon.FindLookedDoor( this, TraceDistance );

		if ( !door.IsValid() || !player.IsValid() || !door.CanAttemptLockpick( player ) || !door.Door.IsValid() || !door.Door.IsLocked )
		{
			ResetHold();
			return;
		}

		if ( !Input.Down( "attack1" ) )
		{
			ResetHold();
			return;
		}

		if ( _target != door )
		{
			ResetHold();
			_target = door;
			_holdTime = 0;
			_sinceAttemptSound = AttemptSoundInterval;
		}

		if ( _sinceAttemptSound >= AttemptSoundInterval )
		{
			_sinceAttemptSound = 0;
			door.RequestLockpickAttemptSound();
		}

		var progress = Math.Clamp( _holdTime.Relative / HoldSeconds, 0f, 1f );
		door.LockpickProgress = progress;

		if ( progress < 1f || _triggered )
			return;

		_triggered = true;
		door.RequestLockpick();
	}

	void ResetHold()
	{
		if ( _target.IsValid() )
			_target.LockpickProgress = 0f;

		_target = null;
		_triggered = false;
	}

	protected override void OnHolstered()
	{
		ResetHold();
		base.OnHolstered();
	}

	protected override void SwingEffects( ShotEffect shot ) { }
}
