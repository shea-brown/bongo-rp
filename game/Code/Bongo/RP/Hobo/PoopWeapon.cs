using Sandbox.UI;

/// <summary>
/// The Hobo's poop (2026-12-13: "have like a throwable poop, and maybe it like stains like your UI for a second if
/// you get poop thrown on you"). Attack throws a lump in an arc; it never runs out, but each throw waits
/// <see cref="HoboExtras.PoopCooldown"/> (the crosshair dot is red until then). A hit player gets a brown smear over
/// their screen for a couple of seconds and a squelch; the world gets a stain. No damage, not a crime. Hobo only: in
/// hobo.jobdef's StartingItems, and the host checks the job again on every throw. Prefab bongo/rp/weapons/poop.prefab,
/// a copy of keys.prefab (no view or world model).
///
/// In the hand (2026-12-14: "there's not even anything in the hand at all. It just kind of spawns from
/// nowhere"): every machine draws its own lump (<see cref="PoopLump.BuildVisual"/>) in the right hand, low in view in
/// your own first person (since 2026-12-14 a coiled cartoon pile, <see cref="PoopLump.Pile"/>). A throw winds the arm back (<see cref="HoboExtras.PoopWindUp"/>) and swings it forward
/// (<see cref="HoboExtras.PoopSwing"/>); the lump leaves the hand where the thrown one starts, and a new one is in hand
/// once the cooldown's up. On the body the arm is posed by IK (<see cref="HoboHands"/>; the citizen has no throw clip).
/// Only <see cref="Throws"/> is synced; each machine plays the throw when it sees it change.
/// </summary>
[Title( "Poop" )]
public sealed class PoopWeapon : MeleeWeapon
{
	/// <summary>Host check: the throw starts this close to the thrower's eyes, or it's refused.</summary>
	const float MaxStartDistance = 80f;

	/// <summary>Seconds the arm takes to come back down after the poop's gone.</summary>
	const float FollowSeconds = 0.3f;

	/// <summary>Seconds a new lump takes to pop into the hand, and the scale it starts at.</summary>
	const float PopInSeconds = 0.2f;
	const float PopInScale = 0.3f;

	// first person: forward, right, down from the eye
	/// <summary>The lump held low on the right of the view.</summary>
	static readonly Vector3 ViewRest = new( 16f, 8.5f, 9f );
	/// <summary>Drawn back and down for the throw, mostly out of view.</summary>
	static readonly Vector3 ViewCocked = new( 9f, 11f, 13f );
	/// <summary>A new lump comes up into view from here.</summary>
	static readonly Vector3 ViewPopFrom = new( 14f, 8.5f, 17f );
	/// <summary>The pile's turn in view: yaw, pitch (degrees). The pitch leans its top back towards you, so you see it
	/// from the side, as the emoji is drawn, rather than looking down on the coil.</summary>
	const float ViewYaw = 25f, ViewPitch = -25f;
	/// <summary>Inches the pile sits above the grip bone in third person (on the palm, not sunk into the fist).</summary>
	const float HeldAbovePalm = 1f;

	/// <summary>Degrees the lump rolls over during the forward swing.</summary>
	const float ViewSwingRoll = 160f;

	// third person, in arm lengths from the shoulder
	/// <summary>The hand cocked back for the throw: up, back, out to the right.</summary>
	const float CockUp = 0.3f, CockBack = 0.3f, CockOut = 0.25f;

	/// <summary>Owner-synced: one more each throw. Every machine starts the throw when it sees it change.</summary>
	[Sync] public int Throws { get; set; }

	TimeSince _sinceHostThrow = 999f;

	// owner
	float _releaseAt;

	// every peer
	int _seenThrows = -1;
	RealTimeSince _sinceThrow = 999f;
	GameObject _lump;
	SkinnedModelRenderer _ikBody;
	bool _ikOn;
	RealTimeSince _sinceIkOff = 999f;
	Transform _restLocal;
	bool _haveRest;

	public PoopWeapon()
	{
		PrimaryAutomatic = false;
		SecondaryAutomatic = false;
		Damage = 0f;
		SwingForce = 0f;
	}

	/// <summary>Owning client: starts the throw; the poop flies at the end of the swing (<see cref="Release"/>).</summary>
	public override void PrimaryAttack()
	{
		var owner = Owner;
		if ( !owner.IsValid() || owner.IsDowned || owner.Health <= 0f ) return;

		SetNextPrimaryFire( MathF.Max( MathF.Max( 0.3f, HoboExtras.PoopCooldown ), HoboExtras.PoopRelease + 0.05f ) );

		Throws++;
		_seenThrows = Throws;
		_sinceThrow = 0;
		_releaseAt = RealTime.Now + HoboExtras.PoopRelease;
	}

	/// <summary>Owning client, at the end of the swing: aims and asks the host to throw.</summary>
	void Release()
	{
		var owner = Owner;
		if ( !owner.IsValid() || owner.IsDowned || owner.Health <= 0f ) return;

		var eye = owner.EyeTransform;
		var forward = eye.Rotation.Forward;
		var start = HoboHands.InView( eye, HoboExtras.PoopReleaseOffset );

		// don't start it inside a wall right in front of us
		var tr = Scene.Trace.Ray( eye.Position, start ).Radius( 3f )
			.IgnoreGameObjectHierarchy( owner.GameObject )
			.WithoutTags( "trigger" )
			.Run();
		if ( tr.Hit )
			start = eye.Position + (start - eye.Position).Normal * MathF.Max( 0f, tr.Distance - 4f );

		RequestThrow( start, forward );
		KickView();
	}

	[Rpc.Host]
	void RequestThrow( Vector3 start, Vector3 direction )
	{
		var owner = Owner;
		if ( !owner.IsValid() || Rpc.Caller != owner.Network.Owner ) return;

		var data = owner.PlayerData;
		if ( !HoboExtras.IsHobo( data ) )
		{
			Notices.SendNotice( Rpc.Caller, "block", Color.Orange, "Only hobos throw poop.", 3 );
			return;
		}

		if ( data.IsJailed || owner.IsDowned || owner.Health <= 0f ) return;

		// a little slack for lag; the owner already waited out its own cooldown
		if ( _sinceHostThrow < HoboExtras.PoopCooldown - 0.5f ) return;
		if ( start.Distance( owner.EyeTransform.Position ) > MaxStartDistance ) return;

		_sinceHostThrow = 0;

		var aim = direction.Normal;
		var carried = owner.Controller.IsValid() ? owner.Controller.Velocity : Vector3.Zero;
		var velocity = aim * HoboExtras.PoopSpeed + Vector3.Up * 110f + carried * 0.6f;
		HoboFx.HostThrow( owner, start, velocity );
	}

	// the lump is thrown, nothing swings
	protected override void SwingEffects( ShotEffect shot ) { }

	// hobos keep their poop
	protected override bool OnDrop() => false;

	protected override void OnUpdate()
	{
		base.OnUpdate();

		HoldType = HoboExtras.PoopHold;
		Handedness = WeaponHandedness.Right;

		// every peer: a throw starts when the synced count moves (a late joiner just takes the count)
		if ( _seenThrows < 0 )
			_seenThrows = Throws;
		else if ( Throws != _seenThrows )
		{
			_seenThrows = Throws;
			_sinceThrow = 0;
		}

		if ( !IsProxy && _releaseAt > 0f && RealTime.Now >= _releaseAt )
		{
			_releaseAt = 0f;
			Release();
		}
	}

	protected override void OnDisabled()
	{
		base.OnDisabled();
		_releaseAt = 0f; // put away mid-swing: no throw
		ReleaseIk();
		DestroyLump();
	}

	protected override void OnDestroy()
	{
		ReleaseIk();
		DestroyLump();
		base.OnDestroy();
	}

	bool IsOut( Player player ) =>
		player.IsValid() && player.GetComponent<PlayerInventory>()?.ActiveWeapon == this && player.Health > 0f;

	// ---- the arm (HoboHandsSystem, before the graph runs) ----

	/// <summary>Every peer, before the body's graph runs: the throw's arm motion by IK, else the hold type's own pose.</summary>
	internal void PoseBody()
	{
		var player = Owner;
		var body = HoboHands.BodyOf( player );
		if ( !IsOut( player ) || !body.IsValid() || !HoboHands.CanPoseArm( player ) )
		{
			ReleaseIk();
			return;
		}

		if ( _ikBody.IsValid() && _ikBody != body ) ReleaseIk();

		var t = (float)_sinceThrow;
		var windUp = MathF.Max( 0f, HoboExtras.PoopWindUp );
		var release = HoboExtras.PoopRelease;
		var rig = HoboHands.RigFor( body );

		if ( rig is null || t >= release + FollowSeconds )
		{
			ReleaseIk();

			// the hand as the hold type has it, for the throw to start from and come back to
			if ( !_ikOn && _sinceIkOff >= HoboHands.RestSettleSeconds && HoboHands.TryHand( body, out var hand ) )
			{
				_restLocal = body.WorldTransform.ToLocal( hand );
				_haveRest = true;
			}
			return;
		}

		var scale = HoboHands.ScaleOf( body );
		var length = rig.Length * scale;
		var shoulder = HoboHands.Shoulder( body );
		var facing = Rotation.FromYaw( body.WorldRotation.Yaw() );

		var rest = _haveRest ? body.WorldTransform.ToWorld( _restLocal ) : CockedHand( rig, scale, shoulder, length, facing );
		var cocked = CockedHand( rig, scale, shoulder, length, facing );
		var thrown = HoboHands.HandForGrip( rig, scale, HoboHands.InView( player.EyeTransform, HoboExtras.PoopReleaseOffset ),
			facing.Forward + Vector3.Down * 0.2f, Vector3.Up );

		Transform target;
		if ( t < windUp )
			target = HoboHands.Lerp( rest, cocked, HoboHands.Ease( t / windUp ) );
		else if ( t < release )
		{
			// the swing speeds up into the release
			var s = Math.Clamp( (t - windUp) / MathF.Max( 0.01f, release - windUp ), 0f, 1f );
			target = HoboHands.Lerp( cocked, thrown, s * s );
		}
		else
			target = HoboHands.Lerp( thrown, rest, HoboHands.Ease( (t - release) / FollowSeconds ) );

		target.Scale = Vector3.One;
		HoboHands.SetHand( body, HoboHands.WithinReach( body, rig, target ) );
		_ikBody = body;
		_ikOn = true;
	}

	/// <summary>The hand drawn back behind the right shoulder, fingers up, palm forward.</summary>
	static Transform CockedHand( HoboHands.ArmRig rig, float scale, Vector3 shoulder, float length, Rotation facing )
	{
		var grip = shoulder + Vector3.Up * (length * CockUp) - facing.Forward * (length * CockBack) + facing.Right * (length * CockOut);
		return HoboHands.HandForGrip( rig, scale, grip, Vector3.Up - facing.Forward * 0.3f, -facing.Forward );
	}

	void ReleaseIk()
	{
		if ( !_ikOn ) return;
		HoboHands.ReleaseHand( _ikBody );
		_ikOn = false;
		_ikBody = null;
		_sinceIkOff = 0;
	}

	// ---- the lump in the hand (OnPreRender, after the bones) ----

	protected override void OnPreRender()
	{
		base.OnPreRender();
		if ( Application.IsDedicatedServer ) return;

		var player = Owner;
		if ( !IsOut( player ) )
		{
			DestroyLump();
			return;
		}

		var t = (float)_sinceThrow;
		var release = HoboExtras.PoopRelease;
		var back = HoboExtras.PoopBackInHand;

		// gone from the hand between leaving it and the cooldown
		var inHand = t < release || t >= back;
		if ( !inHand )
		{
			if ( _lump.IsValid() ) _lump.Enabled = false;
			return;
		}

		if ( !_lump.IsValid() )
			_lump = PoopLump.BuildVisual( GameObject, "poop in hand" );
		if ( !_lump.IsValid() ) return;

		_lump.Enabled = true;

		// a new one pops in after a throw (not the first time it's taken out)
		var pop = t >= back && t < back + PopInSeconds ? HoboHands.Ease( (t - back) / PopInSeconds ) : 1f;

		var place = HoboHands.IsFirstPerson( player ) ? ViewPlace( player, t, pop ) : BodyPlace( player );
		if ( place is not { } transform )
		{
			_lump.Enabled = false;
			return;
		}

		transform.Scale = MathX.Lerp( PopInScale, 1f, pop );
		_lump.WorldTransform = transform;
	}

	/// <summary>Your own first person view: low on the right, drawn back, swung forward to where the thrown one starts.</summary>
	Transform ViewPlace( Player player, float t, float pop )
	{
		var eye = player.EyeTransform;
		var windUp = MathF.Max( 0f, HoboExtras.PoopWindUp );
		var release = HoboExtras.PoopRelease;

		Vector3 offset;
		var roll = 0f;
		if ( t < windUp )
			offset = Vector3.Lerp( ViewRest, ViewCocked, HoboHands.Ease( t / windUp ) );
		else if ( t < release )
		{
			var s = Math.Clamp( (t - windUp) / MathF.Max( 0.01f, release - windUp ), 0f, 1f );
			offset = Vector3.Lerp( ViewCocked, HoboExtras.PoopReleaseOffset, s * s );
			roll = ViewSwingRoll * s * s;
		}
		else
			offset = Vector3.Lerp( ViewPopFrom, ViewRest, pop );

		var rotation = eye.Rotation * Rotation.FromYaw( ViewYaw ) * Rotation.FromPitch( ViewPitch ) * Rotation.FromRoll( roll );
		return new Transform( HoboHands.InView( eye, offset ), rotation );
	}

	/// <summary>Everyone else (and you in third person): in the body's right hand.</summary>
	Transform? BodyPlace( Player player )
	{
		var body = HoboHands.BodyOf( player );
		var rig = HoboHands.RigFor( body );
		// upright on the hand whichever way the grip bone turns: a pile reads by its outline, tip up
		if ( HoboHands.TryHold( body, rig, out var hold ) )
			return new Transform( hold.Position + Vector3.Up * HeldAbovePalm, Rotation.FromYaw( body.WorldRotation.Yaw() ) );

		// no hand bones: at the right hip
		if ( !body.IsValid() ) return null;
		var facing = Rotation.FromYaw( body.WorldRotation.Yaw() );
		return new Transform( body.WorldPosition + Vector3.Up * 36f + facing.Right * 10f + facing.Forward * 4f, facing );
	}

	void DestroyLump()
	{
		if ( _lump.IsValid() ) _lump.Destroy();
		_lump = null;
	}
}
