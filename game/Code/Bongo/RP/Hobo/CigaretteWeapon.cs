using Sandbox.UI;

/// <summary>
/// The Hobo's cigarette (2026-12-13: "like having a cigarette that they could be smoking"). Purely cosmetic: out,
/// it's held in the right hand with a smouldering tip and a thin wisp; hold attack to take a drag (the hand brings it
/// to the lips, the tip glows, a crackle), let go to lower it and breathe out a puff from the mouth. A long drag (<see cref="HoboExtras.CigLongDrag"/>) may end
/// in a coughing fit (<see cref="HoboExtras.CigCoughChance"/>, the cough's own cooldown permitting).
///
/// Only <see cref="Dragging"/> is synced (the owner sets it); every machine draws its own cigarette from dev shapes, the
/// tip with <see cref="LampFlare"/> and the smoke from the engine's smoke template emitted by hand (as
/// <c>CarTyreSmoke</c> does). Prefab bongo/rp/weapons/cigarette.prefab, a copy of keys.prefab (empty hands, no models).
///
/// In the hand (2026-12-14: "there's no cigarette in the hand either ... maybe the arm comes up and like is
/// holding it to the face"): it sits between the index and middle fingers of the right hand, and on a drag the arm
/// brings it up to the lips over <see cref="HoboExtras.CigRaiseSeconds"/> (IK, <see cref="HoboHands"/>) and lowers it
/// again as the smoke comes out. In your own first person view, where your body isn't drawn, it's held low on the
/// right and rises to the bottom middle of the view during a drag.
///
/// Middle mouse hawks a loogie (2026-12-14: "with the cigarette, I kind of want you to be able to hit middle mouse
/// and ... hawk a loogie"): a throat-clearing rattle and a "ptoo" (<see cref="HoboExtras.HawkSound"/>), then at
/// <see cref="HoboExtras.SpitAt"/> a small pale glob flies from the mouth, through the poop's path in
/// <see cref="HoboFx"/> (host decides, every peer flies its own copy). <see cref="HoboExtras.SpitCooldown"/> between
/// them; not a crime. Only <see cref="Hawks"/> is synced: every machine plays the hawk when it sees it move.
/// </summary>
[Title( "Cigarette" )]
public sealed class CigaretteWeapon : MeleeWeapon
{
	const string SmokePrefab = "templates/gameobject/particles - smoke.prefab";

	/// <summary>The input that hawks a loogie: Sandbox's middle-mouse action (it opens the tool gun's menu, so it does
	/// nothing else with the cigarette out; rebinding it moves both).</summary>
	const string HawkAction = "ToolMenu";

	/// <summary>Host check: the spit starts this close to the spitter's eyes, or it's refused.</summary>
	const float MaxSpitStartDistance = 80f;

	/// <summary>Host: the cooldown's slack for lag (the owner already waited out its own).</summary>
	const float SpitCooldownSlack = 0.5f;

	/// <summary>Share of the spitter's own velocity the spit carries.</summary>
	const float SpitCarry = 0.6f;

	/// <summary>Owner-synced: the hobo is drawing on it now.</summary>
	[Sync] public bool Dragging { get; set; }

	/// <summary>Owner-synced: one more each loogie. Every machine plays the hawk when it sees it change.</summary>
	[Sync] public int Hawks { get; set; }

	// owner
	RealTimeSince _sinceDragStart;
	float _coughAt;
	bool _needRelease;
	float _spitAt;
	float _nextHawk;

	// host
	TimeSince _sinceHostSpit = 999f;

	// every peer: the hawks seen so far (-1: not yet, a late joiner takes the count)
	int _seenHawks = -1;

	// every peer
	GameObject _visual;
	LampFlare _tip;
	GameObject _smoke;
	ParticleEffect _smokeEffect;
	bool _smokeFailed;
	bool _wasDragging;
	RealTimeSince _sinceDragSeen;
	float _glow;
	float _exhaleUntil;
	float _exhaleOwed;
	float _wispOwed;

	/// <summary>0 in the hand at rest, 1 at the lips; follows <see cref="Dragging"/> over <see cref="HoboExtras.CigRaiseSeconds"/>.</summary>
	float _raise;
	SkinnedModelRenderer _ikBody;
	bool _ikOn;
	RealTimeSince _sinceIkOff = 999f;
	Transform _restLocal;
	bool _haveRest;

	/// <summary>Where the fingers hold it, along its length from the filter end.</summary>
	const float HeldAt = 1.1f;

	/// <summary>The share of the raise (0 to 1) over which the cigarette slides from the fingers onto the lips: the
	/// last part, once the hand is nearly there, so any miss of the IK shows at the fingers, not the mouth.</summary>
	const float LipsFrom = 0.6f;

	/// <summary>The hand at the mouth: fingers up and this much across the face to the left.</summary>
	const float MouthFingersAcross = 0.45f;

	// first person: forward, right, down from the eye
	/// <summary>Held low on the right of the view.</summary>
	static readonly Vector3 ViewRest = new( 9f, 5f, 6f );
	/// <summary>During a drag: at the bottom middle, filter towards you.</summary>
	static readonly Vector3 ViewDrag = new( 5.5f, 0.9f, 3.2f );
	/// <summary>The cigarette's turn in view at rest (yaw, pitch) and at the lips (degrees).</summary>
	const float ViewRestYaw = 30f, ViewRestPitch = 12f, ViewDragYaw = -8f, ViewDragPitch = 22f;

	/// <summary>The cigarette's length along its own X, from the lips (filter) to the burning end.</summary>
	const float FilterLength = 0.9f;
	const float PaperLength = 2.5f;
	const float AshLength = 0.18f;
	const float Thickness = 0.32f;
	static float TipX => FilterLength + PaperLength + AshLength;

	public CigaretteWeapon()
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

	// hobos keep theirs
	protected override bool OnDrop() => false;

	protected override void OnControl()
	{
		var owner = Owner;
		if ( !owner.IsValid() ) return;

		var alive = !owner.IsDowned && owner.Health > 0f;
		var hawking = _spitAt > 0f;

		// right click: cough on purpose (2026-12-14: "you should be able to right click to do that")
		if ( Input.Pressed( "attack2" ) && alive && !Dragging && !hawking )
			owner.RequestCough( false );

		// middle mouse: hawk a loogie; it flies on the "ptoo"
		if ( Input.Pressed( HawkAction ) && alive && !Dragging && !hawking && RealTime.Now >= _nextHawk )
		{
			Hawks++;
			_spitAt = RealTime.Now + HoboExtras.SpitAt;
			_nextHawk = RealTime.Now + MathF.Max( HoboExtras.SpitAt + 0.1f, HoboExtras.SpitCooldown );
			hawking = true;
		}

		if ( hawking && RealTime.Now >= _spitAt )
		{
			_spitAt = 0f;
			hawking = false;
			if ( alive ) ReleaseSpit( owner );
		}

		// after choking on a drag, let go before the next one
		if ( _needRelease && !Input.Down( "attack1" ) )
			_needRelease = false;

		var down = Input.Down( "attack1" ) && alive && !_needRelease && !hawking;
		if ( down && !Dragging )
		{
			Dragging = true;
			_sinceDragStart = 0;
		}
		else if ( down && Dragging && _sinceDragStart >= HoboExtras.CigLongDrag )
		{
			// held too long: you choke on it and cough (2026-12-14: "you can sit there and like really chief it,
			// but then if you do it for too long, it makes you cough")
			Dragging = false;
			_needRelease = true;
			_coughAt = RealTime.Now + 0.15f;
		}
		else if ( !down && Dragging )
		{
			Dragging = false;

			// a long drag sometimes ends in a fit, once the smoke is on its way out
			if ( _sinceDragStart >= HoboExtras.CigLongDrag * 0.75f && Game.Random.Float() < HoboExtras.CigCoughChance )
				_coughAt = RealTime.Now + 0.7f;
		}

		if ( _coughAt > 0f && RealTime.Now >= _coughAt )
		{
			_coughAt = 0f;
			owner.RequestCough( true );
		}
	}

	/// <summary>Owning client, on the "ptoo": aims from just in front of the mouth and asks the host to spit.</summary>
	void ReleaseSpit( Player owner )
	{
		var eye = owner.EyeTransform;
		var start = HoboHands.InView( eye, HoboExtras.SpitReleaseOffset );

		// don't start it inside a wall right in front of us
		var tr = Scene.Trace.Ray( eye.Position, start ).Radius( 1f )
			.IgnoreGameObjectHierarchy( owner.GameObject )
			.WithoutTags( "trigger" )
			.Run();
		if ( tr.Hit )
			start = eye.Position + (start - eye.Position).Normal * MathF.Max( 0f, tr.Distance - 2f );

		RequestSpit( start, eye.Rotation.Forward );
	}

	[Rpc.Host]
	void RequestSpit( Vector3 start, Vector3 direction )
	{
		var owner = Owner;
		if ( !owner.IsValid() || Rpc.Caller != owner.Network.Owner ) return;

		var data = owner.PlayerData;
		if ( !HoboExtras.IsHobo( data ) )
		{
			Notices.SendNotice( Rpc.Caller, "block", Color.Orange, "Only hobos spit like that.", 3 );
			return;
		}

		if ( data.IsJailed || owner.IsDowned || owner.Health <= 0f ) return;
		if ( _sinceHostSpit < HoboExtras.SpitCooldown - SpitCooldownSlack ) return;
		if ( start.Distance( owner.EyeTransform.Position ) > MaxSpitStartDistance ) return;

		_sinceHostSpit = 0;

		var carried = owner.Controller.IsValid() ? owner.Controller.Velocity : Vector3.Zero;
		var velocity = direction.Normal * HoboExtras.SpitSpeed + Vector3.Up * HoboExtras.SpitLift + carried * SpitCarry;
		HoboFx.HostSpit( owner, start, velocity );
	}

	protected override void OnEnabled()
	{
		base.OnEnabled();
		_wasDragging = false;
		_glow = 0f;
		_exhaleUntil = 0f;
		_raise = 0f;
	}

	protected override void OnDisabled()
	{
		base.OnDisabled();
		if ( !IsProxy ) Dragging = false;
		_spitAt = 0f; // put away mid-hawk: no spit
		ReleaseIk();
		DestroyVisual();
	}

	protected override void OnDestroy()
	{
		ReleaseIk();
		DestroyVisual();
		base.OnDestroy();
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();
		HoldType = HoboExtras.CigHold;
		Handedness = WeaponHandedness.Right;

		// every peer: a hawk starts when the synced count moves (a late joiner just takes the count)
		if ( _seenHawks < 0 )
			_seenHawks = Hawks;
		else if ( Hawks != _seenHawks )
		{
			_seenHawks = Hawks;
			var player = Owner;
			if ( !Application.IsDedicatedServer && IsOut( player ) )
				PlayAtMouth( player, HoboExtras.HawkSound );
		}
	}

	bool IsOut( Player player ) =>
		player.IsValid() && player.GetComponent<PlayerInventory>()?.ActiveWeapon == this && player.Health > 0f;

	// ---- the arm (HoboHandsSystem, before the graph runs) ----

	/// <summary>Every peer, before the body's graph runs: the raise follows the drag, and the arm brings the cigarette to the lips by IK.</summary>
	internal void PoseBody()
	{
		var player = Owner;
		if ( !IsOut( player ) )
		{
			_raise = 0f;
			ReleaseIk();
			return;
		}

		var step = Time.Delta / MathF.Max( 0.05f, HoboExtras.CigRaiseSeconds );
		_raise = Dragging ? MathF.Min( 1f, _raise + step ) : MathF.Max( 0f, _raise - step );

		var body = HoboHands.BodyOf( player );
		var rig = HoboHands.RigFor( body );
		if ( rig is null || !HoboHands.CanPoseArm( player ) || (_ikBody.IsValid() && _ikBody != body) )
		{
			ReleaseIk();
			return;
		}

		if ( _raise <= 0f )
		{
			ReleaseIk();

			// the hand as the hold type has it, for the raise to start from and come back to
			if ( !_ikOn && _sinceIkOff >= HoboHands.RestSettleSeconds && HoboHands.TryHand( body, out var hand ) )
			{
				_restLocal = body.WorldTransform.ToLocal( hand );
				_haveRest = true;
			}
			return;
		}

		if ( !_haveRest && HoboHands.TryHand( body, out var now ) )
		{
			_restLocal = body.WorldTransform.ToLocal( now );
			_haveRest = true;
		}
		if ( !_haveRest ) return;

		// at the mouth: the grip point where the fingers hold it, the filter on the lips, palm to the face
		var lips = LipsTransform( player );
		var facing = Rotation.FromYaw( body.WorldRotation.Yaw() );
		var grip = lips.Position + lips.Rotation.Forward * HeldAt
			+ facing.Forward * MouthOffsetForward + facing.Right * MouthOffsetRight + Vector3.Up * MouthOffsetUp;
		var mouthHand = HoboHands.HandForGrip( rig, HoboHands.ScaleOf( body ), grip,
			Vector3.Up + facing.Left * MouthFingersAcross, lips.Rotation.Forward );

		var rest = body.WorldTransform.ToWorld( _restLocal );
		var target = HoboHands.Lerp( rest, mouthHand, HoboHands.Ease( _raise ) );
		target.Scale = Vector3.One;
		HoboHands.SetHand( body, HoboHands.WithinReach( body, rig, target ) );
		_ikBody = body;
		_ikOn = true;
	}

	[ConVar( "bongo.hobo.cig_mouth_forward", ConVarFlags.Replicated | ConVarFlags.Server, Help = "Live tuning: inches forward to move the hand's target at the mouth during a drag (if the IK hand misses the lips)." )]
	public static float MouthOffsetForward { get; set; } = 0f;

	[ConVar( "bongo.hobo.cig_mouth_right", ConVarFlags.Replicated | ConVarFlags.Server, Help = "Live tuning: inches to the right to move the hand's target at the mouth during a drag." )]
	public static float MouthOffsetRight { get; set; } = 0f;

	[ConVar( "bongo.hobo.cig_mouth_up", ConVarFlags.Replicated | ConVarFlags.Server, Help = "Live tuning: inches up to move the hand's target at the mouth during a drag." )]
	public static float MouthOffsetUp { get; set; } = 0f;

	void ReleaseIk()
	{
		if ( !_ikOn ) return;
		HoboHands.ReleaseHand( _ikBody );
		_ikOn = false;
		_ikBody = null;
		_sinceIkOff = 0;
	}

	protected override void OnPreRender()
	{
		base.OnPreRender();
		if ( Application.IsDedicatedServer ) return;

		var player = Owner;
		if ( !IsOut( player ) )
		{
			if ( !IsProxy && Dragging ) Dragging = false;
			DestroyVisual();
			return;
		}

		if ( !_visual.IsValid() )
			BuildVisual();
		if ( !_visual.IsValid() ) return;

		var firstPerson = HoboHands.IsFirstPerson( player );
		_visual.WorldTransform = Place( player, firstPerson );

		var dt = Time.Delta;
		UpdateDrag( player, dt );
		UpdateTip( dt );
		UpdateSmoke( player, firstPerson, dt );
	}

	/// <summary>
	/// Between the fingers of the body's right hand, sliding onto the lips at the top of a drag (on the lips if the
	/// body has no hand bones); in your own first person view, low on the right, rising to the bottom middle.
	/// </summary>
	Transform Place( Player player, bool firstPerson )
	{
		var raise = HoboHands.Ease( _raise );

		if ( firstPerson )
		{
			var eye = player.EyeTransform;
			var offset = Vector3.Lerp( ViewRest, ViewDrag, raise );
			var rest = Rotation.FromYaw( ViewRestYaw ) * Rotation.FromPitch( ViewRestPitch );
			var drag = Rotation.FromPitch( ViewDragPitch ) * Rotation.FromYaw( ViewDragYaw );
			return new Transform( HoboHands.InView( eye, offset ), eye.Rotation * Rotation.Slerp( rest, drag, raise ) );
		}

		var lips = LipsTransform( player );
		var body = HoboHands.BodyOf( player );
		if ( !HoboHands.TryGrip( body, HoboHands.RigFor( body ), out var grip ) )
			return lips;

		// the grip's X runs out of the back of the hand: the filter on the palm side, towards the face when it's raised
		var inFingers = new Transform( grip.Position - grip.Rotation.Forward * HeldAt, grip.Rotation );
		var onLips = HoboHands.Ease( (_raise - LipsFrom) / (1f - LipsFrom) );
		var place = HoboHands.Lerp( inFingers, lips, onLips );
		place.Scale = Vector3.One;
		return place;
	}

	/// <summary>On the lips: the filter at the mouth, pointing the way the body faces, drooping a little.</summary>
	static Transform LipsTransform( Player player )
	{
		var mouth = HoboExtras.MouthOf( player );
		// hanging from the lips: pointing the way the body faces, drooping a little, a touch to one side
		var facing = Rotation.FromYaw( player.EyeTransform.Rotation.Yaw() );
		var droop = facing * Rotation.FromYaw( 10f ) * Rotation.FromPitch( 14f );
		return new Transform( mouth.Position + facing.Right * 0.5f, droop );
	}

	void UpdateDrag( Player player, float dt )
	{
		var dragging = Dragging;
		if ( dragging && !_wasDragging )
		{
			_sinceDragSeen = 0;
			PlayAtMouth( player, HoboExtras.DragSound );
		}
		else if ( !dragging && _wasDragging )
		{
			// breathe out: longer after a longer drag
			var held = (float)_sinceDragSeen;
			var full = MathF.Max( 0.2f, HoboExtras.CigLongDrag );
			if ( held > 0.3f )
			{
				_exhaleUntil = RealTime.Now + HoboExtras.CigExhaleSeconds * Math.Clamp( held / full, 0.35f, 1f );
				PlayAtMouth( player, HoboExtras.ExhaleSound );
			}
		}

		_wasDragging = dragging;
	}

	static void PlayAtMouth( Player player, string sound )
	{
		var handle = Sound.Play( sound, HoboExtras.MouthOf( player ).Position );
		if ( !handle.IsValid() ) return;
		handle.Parent = player.GameObject;
		handle.FollowParent = true;
	}

	void UpdateTip( float dt )
	{
		if ( _tip is null ) return;

		var max = HoboExtras.CigGlow;
		// a drag brightens it over half a second; it dies back to a smoulder over a second
		var target = Dragging ? max * Math.Clamp( _sinceDragSeen / 0.5f, 0.35f, 1f ) : max * 0.2f;
		var rate = Dragging ? 4f : 1.2f;
		_glow = _glow.LerpTo( target, Math.Clamp( dt * rate, 0f, 1f ) );

		var flicker = 0.9f + 0.1f * MathF.Sin( RealTime.Now * 23f ) * MathF.Sin( RealTime.Now * 7.3f );
		_tip.Update( new Color( 1f, 0.42f, 0.1f ), _glow * flicker, Dragging ? 1.3f : 1f );
	}

	void UpdateSmoke( Player player, bool firstPerson, float dt )
	{
		var amount = HoboExtras.CigSmoke;
		if ( amount <= 0f ) return;

		var effect = GetSmoke();
		if ( !effect.IsValid() ) return;

		const int Max = 40;

		// a thin wisp off the burning end, all the time (not in first person: it would stand in front of your eyes)
		if ( !firstPerson )
		{
			_wispOwed += 1.6f * amount * dt;
			var tip = _visual.WorldTransform.PointToWorld( new Vector3( TipX, 0f, 0f ) );
			while ( _wispOwed >= 1f )
			{
				_wispOwed -= 1f;
				if ( effect.ParticleCount >= Max ) break;
				Puff( effect, tip, Vector3.Up * 10f + Vector3.Random * 2f, 0.06f );
			}
		}

		// breathed out from the mouth after a drag
		if ( RealTime.Now < _exhaleUntil )
		{
			_exhaleOwed += 16f * amount * dt;
			var mouth = firstPerson ? player.EyeTransform.Position + player.EyeTransform.Rotation.Forward * 10f + Vector3.Down * 3f : HoboExtras.MouthOf( player ).Position;
			var forward = player.EyeTransform.Rotation.Forward;
			while ( _exhaleOwed >= 1f )
			{
				_exhaleOwed -= 1f;
				if ( effect.ParticleCount >= Max ) break;
				Puff( effect, mouth, forward * 30f + Vector3.Up * 6f + Vector3.Random * 6f, 0.1f );
			}
		}
		else
		{
			_exhaleOwed = 0f;
		}
	}

	static void Puff( ParticleEffect effect, Vector3 at, Vector3 velocity, float scale )
	{
		var p = effect.Emit( at, Random.Shared.Float() );
		p.Velocity = velocity;
		p.StartScale *= scale;
		p.Size *= scale;
	}

	ParticleEffect GetSmoke()
	{
		if ( _smokeEffect.IsValid() ) return _smokeEffect;
		if ( _smokeFailed || !_visual.IsValid() ) return null;

		var fx = GameObject.Clone( SmokePrefab, new CloneConfig { Transform = global::Transform.Zero, Parent = _visual, StartEnabled = false } );
		var effect = fx.IsValid() ? fx.GetComponentInChildren<ParticleEffect>( true ) : null;
		if ( !effect.IsValid() )
		{
			_smokeFailed = true;
			fx?.Destroy();
			Log.Warning( $"Cigarette: couldn't load {SmokePrefab}, no smoke" );
			return null;
		}

		fx.Name = "Cigarette smoke";
		fx.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		fx.NetworkMode = NetworkMode.Never;

		// emitted by hand, from the tip and the mouth
		foreach ( var emitter in fx.GetComponentsInChildren<ParticleEmitter>( true ) )
			emitter.Enabled = false;
		foreach ( var renderer in fx.GetComponentsInChildren<ParticleSpriteRenderer>( true ) )
			renderer.Shadows = false;

		effect.MaxParticles = 40;
		effect.Lifetime = new ParticleFloat( 1.8f, 3.0f );
		// puffs spread out as they drift, as real smoke does (2026-12-14: "they're all staying like one size"):
		// the template's 50 to 60 becomes 35 growing to 160 over each puff's life
		effect.Scale = new ParticleFloat { Type = ParticleFloat.ValueType.Range, Evaluation = ParticleFloat.EvaluationType.Life, ConstantA = 35f, ConstantB = 160f };
		effect.Tint = new Color( 0.82f, 0.82f, 0.8f );

		fx.Enabled = true;
		_smoke = fx;
		_smokeEffect = effect;
		return effect;
	}

	void BuildVisual()
	{
		var go = Scene.CreateObject( false );
		go.Name = "cigarette";
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		go.NetworkMode = NetworkMode.Never;
		go.SetParent( GameObject, true );

		// round, from a cylinder made in code: a speckled tan filter, a thin gold band, white paper, a glowing ring and grey ash
		var cyl = HoboExtras.Cylinder;
		var t = Thickness;
		const float Band = 0.07f;
		const float Ember = 0.06f;
		HoboExtras.AddShape( go, "filter", cyl, new Vector3( FilterLength * 0.5f, 0f, 0f ), new Vector3( FilterLength, t, t ), new Color( 0.8f, 0.55f, 0.3f ) );
		HoboExtras.AddShape( go, "band", cyl, new Vector3( FilterLength - Band * 0.5f, 0f, 0f ), new Vector3( Band, t * 1.02f, t * 1.02f ), new Color( 0.85f, 0.7f, 0.35f ) );
		HoboExtras.AddShape( go, "paper", cyl, new Vector3( FilterLength + PaperLength * 0.5f, 0f, 0f ), new Vector3( PaperLength, t * 0.98f, t * 0.98f ), new Color( 0.95f, 0.94f, 0.9f ) );
		HoboExtras.AddShape( go, "ember", cyl, new Vector3( FilterLength + PaperLength - Ember * 0.5f, 0f, 0f ), new Vector3( Ember, t * 0.96f, t * 0.96f ), new Color( 1f, 0.38f, 0.1f ) );
		HoboExtras.AddShape( go, "ash", cyl, new Vector3( FilterLength + PaperLength + AshLength * 0.5f, 0f, 0f ), new Vector3( AshLength, t * 0.9f, t * 0.9f ), new Color( 0.38f, 0.36f, 0.34f ) );

		go.Enabled = true;
		_visual = go;

		_tip = LampFlare.Create( go, "cigarette tip", new Vector3( TipX + 0.05f, 0f, 0f ), Vector3.Forward, 1.1f );
		if ( _tip is not null )
		{
			_tip.SideVisibility = 1f;
			_tip.GrowDistance = 500f;
		}
	}

	void DestroyVisual()
	{
		_tip?.Destroy();
		_tip = null;
		if ( _visual.IsValid() ) _visual.Destroy();
		_visual = null;
		_smoke = null;
		_smokeEffect = null;
	}
}
