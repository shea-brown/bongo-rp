/// <summary>
/// The Medic's medkit (medic.jobdef StartingItems; <see cref="MedkitSystem"/> has the rules). Hold attack on a hurt
/// player in reach to heal them; hold alt-attack to patch yourself up, slower. On a downed player, attack starts the
/// ordinary revive hold (<see cref="DownedClient"/> treats it as holding use), so the medkit and E do the same there.
/// Empty hands like the keys (no model; the prefab is bongo/rp/weapons/medkit.prefab, a copy of search_tool.prefab).
///
/// Owner only: finds the target, asks the host every half second while held (a keepalive), tells it on release, and
/// keeps the statics <see cref="MedkitHud"/> draws from. The host times the healing.
/// </summary>
[Title( "Medkit" )]
public sealed class MedkitWeapon : MeleeWeapon
{
	/// <summary>Owner: the player in front of the medkit (hurt, full or down), null when nobody; only while it's out.</summary>
	public static Player LocalTarget => Active ? _localTarget : null;

	/// <summary>Owner: healing <see cref="LocalTarget"/> now (attack held, they need it, the medkit is ready).</summary>
	public static bool LocalHealing => Active && _localHealing;

	/// <summary>Owner: patching ourselves up now (alt-attack held).</summary>
	public static bool LocalSelf => Active && _localSelf;

	/// <summary>Owner: the medkit is out in our hands this frame.</summary>
	public static bool Active => _sinceControl < 0.25f;

	static Player _localTarget;
	static bool _localHealing;
	static bool _localSelf;
	static RealTimeSince _sinceControl = 10f;

	/// <summary>How often the owner repeats its request while held; the host ends a heal after 1.2 s without one.</summary>
	const float RepeatSeconds = 0.5f;

	Player _sentTarget;
	bool _sentSelf;
	bool _sending;
	RealTimeSince _sinceSent;

	public MedkitWeapon()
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

	// medics keep it
	protected override bool OnDrop() => false;

	protected override void OnControl()
	{
		var owner = Owner;
		if ( !owner.IsValid() ) return;

		_sinceControl = 0;

		var alive = !owner.IsDowned && owner.Health > 0f;
		var primary = alive && Input.Down( "attack1" );
		var secondary = alive && !primary && Input.Down( "attack2" );

		var looked = alive ? FindTarget() : null;
		_localTarget = looked;

		var ready = MedkitSystem.CooldownLeft( owner ) <= 0f;

		// a downed player: DownedClient runs the revive hold off our attack, nothing to send here
		Player want = null;
		var self = false;
		if ( primary && looked.IsValid() && !looked.IsDowned && MedkitSystem.NeedsHealing( looked ) && ready )
			want = looked;
		else if ( secondary && ready && MedkitSystem.SelfAmount > 0f && MedkitSystem.NeedsHealing( owner ) )
		{
			want = owner;
			self = true;
		}

		_localHealing = want.IsValid() && !self;
		_localSelf = self;

		if ( !want.IsValid() )
		{
			StopSending();
			return;
		}

		if ( _sending && want == _sentTarget && self == _sentSelf && _sinceSent < RepeatSeconds )
			return;

		_sending = true;
		_sentTarget = want;
		_sentSelf = self;
		_sinceSent = 0;
		owner.RequestMedkitHeal( self ? null : want.GameObject, self );
	}

	void StopSending()
	{
		if ( _sending && Owner.IsValid() )
			Owner.RequestMedkitStop();

		_sending = false;
		_sentTarget = null;
		_sentSelf = false;
	}

	protected override void OnDisabled()
	{
		base.OnDisabled();

		if ( !IsProxy )
		{
			StopSending();
			_localTarget = null;
			_localHealing = false;
			_localSelf = false;
		}
	}

	/// <summary>The living player in front of the medic within reach: the aim, then a fatter trace, like the search tool.</summary>
	Player FindTarget()
	{
		var trace = Scene.Trace.Ray( AimRay, MedkitSystem.Reach )
			.IgnoreGameObjectHierarchy( AimIgnoreRoot )
			.WithoutTags( "playercontroller" )
			.UseHitboxes();

		var tr = trace.Run();
		if ( !tr.Hit || !tr.GameObject.IsValid() || tr.GameObject.GetComponentInParent<Player>( true ) is null )
			tr = trace.Radius( SwingRadius ).Run();

		var target = tr.GameObject.IsValid() ? tr.GameObject.GetComponentInParent<Player>( true ) : null;
		return target.IsValid() && target != Owner && target.Health > 0f ? target : null;
	}
}
