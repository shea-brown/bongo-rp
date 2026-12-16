/// <summary>
/// The search tool, carried by Civil Protection and the Police Chief (their .jobdef StartingItems): hold attack on a
/// player within <see cref="PoliceSearch.Reach"/> for <see cref="PoliceSearch.SearchSeconds"/> to search them
/// (<see cref="PoliceSearch"/>). Empty hands, like the keys (no model; the prefab is
/// bongo/rp/weapons/search_tool.prefab, a copy of keys.prefab). The hold runs on the officer's machine and the host
/// times it again; looking away or letting go cancels it.
/// </summary>
[Title( "Search Tool" )]
public sealed class SearchToolWeapon : MeleeWeapon
{
	/// <summary>Owner: the player being frisked right now, for the panel's progress bar; null when not frisking.</summary>
	public static Player LocalTarget => _sinceControl < 0.25f ? _localTarget : null;

	/// <summary>Owner: 0 to 1 through the frisk.</summary>
	public static float LocalProgress => LocalTarget.IsValid() ? _localProgress : 0f;

	static Player _localTarget;
	static float _localProgress;
	static RealTimeSince _sinceControl;

	Player _target;
	RealTimeSince _held;
	bool _sent;

	public SearchToolWeapon()
	{
		PrimaryAutomatic = false;
		SecondaryAutomatic = false;
		Damage = 0f;
		SwingForce = 0f;
	}

	// it never swings: OnControl does the hold
	public override bool CanPrimaryAttack() => false;
	public override void PrimaryAttack() { }
	protected override void SwingEffects( ShotEffect shot ) { }

	// police keep it
	protected override bool OnDrop() => false;

	protected override void OnControl()
	{
		var owner = Owner;
		if ( !owner.IsValid() ) return;

		_sinceControl = 0;

		var down = Input.Down( "attack1" ) && !owner.IsDowned && owner.Health > 0;
		var looked = down ? FindTarget() : null;

		if ( !down || looked != _target )
			Stop();

		if ( !down || !looked.IsValid() )
			return;

		if ( _target is null )
		{
			_target = looked;
			_held = 0;
			_sent = false;
			owner.RequestSearchBegin( looked.GameObject );
		}

		_localTarget = _target;
		_localProgress = Math.Clamp( _held / MathF.Max( 0.1f, PoliceSearch.SearchSeconds ), 0f, 1f );

		if ( !_sent && _held >= PoliceSearch.SearchSeconds )
		{
			_sent = true;
			owner.RequestSearchFinish( _target.GameObject );
		}
	}

	void Stop()
	{
		if ( _target is not null && !_sent && Owner.IsValid() )
			Owner.RequestSearchCancel();

		_target = null;
		_sent = false;
		_localTarget = null;
		_localProgress = 0f;
	}

	protected override void OnDisabled()
	{
		base.OnDisabled();
		_target = null;
		_localTarget = null;
		_localProgress = 0f;
	}

	/// <summary>The player in front of the holder within reach: the aim, then a fatter trace, like the baton's swing.</summary>
	Player FindTarget()
	{
		var trace = Scene.Trace.Ray( AimRay, PoliceSearch.Reach )
			.IgnoreGameObjectHierarchy( AimIgnoreRoot )
			.WithoutTags( "playercontroller" )
			.UseHitboxes();

		var tr = trace.Run();
		if ( !tr.Hit || !tr.GameObject.IsValid() || tr.GameObject.GetComponentInParent<Player>( true ) is null )
			tr = trace.Radius( SwingRadius ).Run();

		var target = tr.GameObject.IsValid() ? tr.GameObject.GetComponentInParent<Player>( true ) : null;
		return target.IsValid() && target != Owner && target.Health > 0 ? target : null;
	}
}
