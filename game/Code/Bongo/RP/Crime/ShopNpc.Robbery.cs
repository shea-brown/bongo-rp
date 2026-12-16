/// <summary>
/// bongo.game: the clerk's reaction to a robbery (Crime/CrimeSystem.cs), his store closing after one
/// (Crime/CrimeSystem.Closures.cs), and his death when he's shot (Crime/CrimeSystem.Clerk.cs). Every peer, on its own
/// copy of the clerk, from the synced <see cref="CrimeState"/>; nothing per frame is networked:
///
/// - A register within <see cref="CrimeSystem.ClerkReach"/> being robbed: hands up, palms out, surprised face (and
///   a few seconds after it ends). At gunpoint: hands up for <see cref="CrimeSystem.ClerkHandsUpSeconds"/> when
///   first threatened, then (2026-12-14: "I wish that there were like an animation for them like getting out
///   of the register ... it's them just standing there doing nothing") he empties the till: he steps up to the
///   register, his left hand holds the drawer and his right carries handfuls from the drawer to a pile of cash
///   bundles on the counter, one cycle per <see cref="CrimeSystem.ClerkTillCycle"/>, faster while a shot hurries him
///   (he cowers for <see cref="CrimeSystem.ClerkFlinchSeconds"/> first). The pile grows with the robbery's progress
///   and goes when it ends. His hands drop when nobody is threatening him (he's going for the alarm).
/// - His store closed after a robbery: he cowers for <see cref="CrimeSystem.ClerkLeaveSeconds"/>, then goes away
///   (the body is hidden; the use box stays and says "Closed") until it reopens.
/// - Shot dead: his body becomes a ragdoll (the player corpse's recipe, Player.CreateRagdoll), thrown by the shot,
///   for <see cref="CrimeSystem.ClerkCorpseSeconds"/>; his use box goes too. He's back when the host clears him.
///
/// The animgraph has no hands-up or till pose, so the hands are placed by IK (the ik.hand_* Target parameters, as
/// DownedPose does), from the model's bind pose; cowering is the graph's crouch (<c>duck</c>) with the hands
/// lowered by <see cref="CowerDrop"/>.
/// </summary>
public sealed partial class ShopNpc
{
	/// <summary>How long the hands stay up after the robbery ends.</summary>
	const float HandsUpLinger = 4f;

	/// <summary>Where the hands go, in arm lengths from the shoulder: up, out to the side, forward.</summary>
	const float HandsUp = 0.72f, HandsOut = 0.3f, HandsForward = 0.18f;

	/// <summary>How far the shoulders sink when he crouches to cower (a guess from the citizen's crouch; check on screen).</summary>
	const float CowerDrop = 22f;

	/// <summary>
	/// The till, from the register's origin (its base on the counter): the drawer is <see cref="DrawerOut"/> toward
	/// the clerk and <see cref="DrawerUp"/> up; the cash pile is <see cref="PileOut"/> toward him and
	/// <see cref="PileSide"/> to his right. Guesses from the register model's size; check on screen.
	/// </summary>
	const float DrawerOut = 7f, DrawerUp = 4f, PileOut = 5f, PileSide = 16f;

	/// <summary>How high a hand lifts between the drawer and the pile, and how far forward the clerk leans (aim_body_pitch, degrees).</summary>
	const float HandArc = 5f, TillLean = 20f;

	/// <summary>One cash bundle: the money stack model at scale 1 is about 2.8 x 6.2 x 1.6, origin at its base.</summary>
	const string BundleModel = "bongo/rp/models/money/money_stack.vmdl";
	const float BundleWidth = 3.2f, BundleHeight = 1.7f;

	enum Pose { None, HandsUp, Cower, Till }

	sealed class ArmRig
	{
		public Vector3 ShoulderL, ShoulderR;
		public float LengthL, LengthR;
		public Rotation KeyL, KeyR;
	}

	ArmRig _arms;
	bool _armsTried;
	RealTimeSince _sinceRobCheck;
	float _handsUpUntil;
	bool _handsShown;
	CrimeState.Robbery _robbery;
	float _closedLeft;
	bool _closedSeen;
	RealTimeSince _sinceClosed;
	bool _gone;

	CrimeSystem.Register _register;
	CrimeState.DeadClerk _dead;
	bool _deadSeen;
	GameObject _corpse;

	bool _robberySeen;
	RealTimeSince _sinceRobberyStart;
	bool _wasHurried;
	RealTimeSince _sinceHurried;
	float _tillPhase;
	bool _dropped;
	float _step;
	bool _leaning;
	readonly List<GameObject> _bundles = new();

	/// <summary>Whether this clerk has his hands up (or in the till) right now.</summary>
	public bool IsHandsUp => _handsShown;

	/// <summary>Seconds until his store opens again after a robbery, 0 when it's open (every peer, from the synced state).</summary>
	public float ClosedLeft => _closedLeft;

	/// <summary>The store's closed and he's gone home: no body, a "Closed" prompt where he stood.</summary>
	public bool IsGone => _gone;

	/// <summary>Every peer, the host included (and a dedicated one): he's been shot dead and isn't back yet.</summary>
	public bool IsDead => CrimeSystem.DeadClerkFor( this ) is not null;

	/// <summary>Every peer: the prompt while his store is closed (or he's dead), or null when it's open.</summary>
	IPressable.Tooltip? ClosedTooltip()
	{
		if ( _dead is { } dead )
			return new IPressable.Tooltip( "Closed", "do_not_disturb_on", $"The clerk was shot. Opens again in {JobManager.FormatCooldown( MathF.Max( 0f, dead.BackAt - Time.Now ) )}" );

		if ( _closedLeft <= 0f ) return null;
		return new IPressable.Tooltip( "Closed", "do_not_disturb_on", $"Robbed. Opens again in {JobManager.FormatCooldown( _closedLeft )}" );
	}

	/// <summary>Every peer: a criminal looking at a clerk who can be held up learns how.</summary>
	string RobberyHint( Player player )
	{
		if ( !RobberyHold.CanTryRob( player ) || CrimeSystem.Current?.RegisterForClerk( this ) is null ) return null;
		return "Point a gun at him to rob the till";
	}

	void UpdateRobbed()
	{
		if ( _sinceRobCheck >= 0.2f )
		{
			_sinceRobCheck = 0;
			_closedLeft = CrimeSystem.Current?.ClosedLeftAt( WorldPosition ) ?? 0f;
			_robbery = CrimeSystem.FindRobberyNear( WorldPosition, CrimeSystem.ClerkReach );
			_dead = CrimeSystem.DeadClerkFor( this );
			_register = CrimeSystem.Current?.RegisterForClerk( this );
			if ( _robbery is { Stalled: false } )
				_handsUpUntil = Time.Now + HandsUpLinger;
		}

		if ( _dead is { } dead )
		{
			UpdateDead( dead );
			return;
		}

		if ( _deadSeen )
			Revive();

		var pose = Pose.None;

		if ( _closedLeft > 0f )
		{
			if ( !_closedSeen )
			{
				_closedSeen = true;
				_sinceClosed = 0;
			}

			ClearBundles();
			_robberySeen = false;

			if ( _sinceClosed >= CrimeSystem.ClerkLeaveSeconds )
			{
				SetGone( true );
				return;
			}

			pose = Pose.Cower;
		}
		else
		{
			if ( _closedSeen )
			{
				_closedSeen = false;
				SetGone( false );
			}

			if ( _robbery is { } robbery )
				pose = RobberyPose( robbery );
			else
			{
				_robberySeen = false;
				_wasHurried = false;
				if ( Time.Now < _handsUpUntil )
					pose = Pose.HandsUp;
			}
		}

		ApplyPose( pose );
		UpdateBundles( pose );
	}

	/// <summary>What he does in a robbery: hands up at first, then the till (at gunpoint), cowering when a shot first hurries him.</summary>
	Pose RobberyPose( CrimeState.Robbery robbery )
	{
		if ( !_robberySeen )
		{
			_robberySeen = true;
			_sinceRobberyStart = 0;
			_tillPhase = 0f;
		}

		if ( robbery.Hurried && !_wasHurried )
			_sinceHurried = 0;
		_wasHurried = robbery.Hurried;

		if ( robbery.Stalled ) return Pose.None;

		// the register hold: the robber's at the till himself, the clerk just keeps his hands up
		if ( !robbery.Gunpoint || _register is null ) return robbery.Hurried ? Pose.Cower : Pose.HandsUp;

		if ( _sinceRobberyStart < CrimeSystem.ClerkHandsUpSeconds ) return Pose.HandsUp;
		if ( robbery.Hurried && _sinceHurried < CrimeSystem.ClerkFlinchSeconds ) return Pose.Cower;
		return Pose.Till;
	}

	void ApplyPose( Pose pose )
	{
		var parameters = _body.Animation.Parameters;

		// a step toward the register for the till, eased in and out
		var stepTarget = pose == Pose.Till ? MathF.Max( 0f, CrimeSystem.ClerkTillStep ) : 0f;
		_step = _step.LerpTo( stepTarget, MathF.Min( 1f, Time.Delta * 6f ) );
		if ( MathF.Abs( _step ) < 0.05f ) _step = 0f;
		_body.LocalPosition = Vector3.Forward * _step;

		if ( (pose == Pose.Till) != _leaning )
		{
			_leaning = pose == Pose.Till;
			parameters.TrySet( "aim_body_pitch", _leaning ? TillLean : 0f );
			parameters.TrySet( "aim_body_yaw", 0f );
			parameters.TrySet( "aim_body_weight", _leaning ? 1f : 0f );
		}

		if ( pose == Pose.None )
		{
			ReleaseHands();
			return;
		}

		_handsShown = true;
		parameters.TrySet( "face_override", "surprise" );

		var arms = GetArms();

		if ( pose == Pose.Till )
		{
			if ( arms is not null && _register is not null )
				TillHands( arms );
			return;
		}

		var drop = 0f;
		if ( pose == Pose.Cower )
		{
			parameters.TrySet( "duck", 1f ); // after NpcBody.Idle, which sets it to 0 every frame
			drop = CowerDrop;
		}

		if ( arms is null ) return;

		var body = _body.WorldTransform;
		var forward = WorldRotation.Forward;
		var left = WorldRotation.Left;
		var down = Vector3.Down * drop;

		SetHand( "hand_left", body.PointToWorld( arms.ShoulderL ) + down, arms.LengthL, left, -left, arms.KeyL, forward );
		SetHand( "hand_right", body.PointToWorld( arms.ShoulderR ) + down, arms.LengthR, -left, left, arms.KeyR, forward );
	}

	void ReleaseHands()
	{
		if ( !_handsShown || !_body.IsValid() ) return;

		var parameters = _body.Animation.Parameters;
		parameters.TrySet( "ik.hand_left.enabled", false );
		parameters.TrySet( "ik.hand_right.enabled", false );
		parameters.TrySet( "face_override", "NO_OVERRIDE" );
		_handsShown = false;
	}

	// ---- the till ----

	/// <summary>Toward the clerk from his register, flat.</summary>
	Vector3 TowardClerk()
	{
		var to = (WorldPosition - _register.Position).WithZ( 0f );
		return to.Length < 1f ? -WorldRotation.Forward : to.Normal;
	}

	/// <summary>Where bundle <paramref name="index"/> sits on the pile: two side by side, then the next layer up.</summary>
	Vector3 BundleSpot( int index )
	{
		var toClerk = TowardClerk();
		var right = -WorldRotation.Left;
		var column = index % 2;
		var layer = index / 2;
		return _register.Position + toClerk * (PileOut + (column - 0.5f) * BundleWidth) + right * PileSide + Vector3.Up * (layer * BundleHeight);
	}

	/// <summary>
	/// The till loop: the left hand holds the drawer, the right one dips into it, carries a handful over to the pile
	/// in an arc, drops it and goes back. A full cycle takes <see cref="CrimeSystem.ClerkTillCycle"/> (shorter while
	/// he's hurried); the hand reaching the pile (half way) is when a new bundle may appear.
	/// </summary>
	void TillHands( ArmRig arms )
	{
		var pace = _robbery is { Hurried: true } ? MathF.Max( 1f, CrimeSystem.ShotBoost ) : 1f;
		var before = _tillPhase;
		_tillPhase += Time.Delta / MathF.Max( 0.2f, CrimeSystem.ClerkTillCycle ) * pace;
		if ( before < 0.5f && _tillPhase >= 0.5f ) _dropped = true;
		if ( _tillPhase >= 1f ) _tillPhase -= MathF.Floor( _tillPhase );

		var toClerk = TowardClerk();
		var right = -WorldRotation.Left;
		var drawer = _register.Position + toClerk * DrawerOut + Vector3.Up * DrawerUp;
		var pile = BundleSpot( _bundles.Count ) + Vector3.Up * 3f;

		var p = _tillPhase;
		Vector3 hand;
		if ( p < 0.2f )
			hand = drawer + Vector3.Down * (1.5f * MathF.Sin( p / 0.2f * MathF.PI ));
		else if ( p < 0.5f )
		{
			var s = Ease( (p - 0.2f) / 0.3f );
			hand = Vector3.Lerp( drawer, pile, s ) + Vector3.Up * (MathF.Sin( s * MathF.PI ) * HandArc);
		}
		else if ( p < 0.65f )
			hand = pile;
		else
		{
			var s = Ease( (p - 0.65f) / 0.35f );
			hand = Vector3.Lerp( pile, drawer, s ) + Vector3.Up * (MathF.Sin( s * MathF.PI ) * HandArc);
		}

		var holding = drawer - right * 6f + Vector3.Up * (2f + 0.5f * MathF.Sin( p * MathF.PI * 2f ));

		var body = _body.WorldTransform;
		var left = WorldRotation.Left;
		ReachHand( "hand_right", body.PointToWorld( arms.ShoulderR ), arms.LengthR, hand, left, arms.KeyR );
		ReachHand( "hand_left", body.PointToWorld( arms.ShoulderL ), arms.LengthL, holding, -left, arms.KeyL );
	}

	static float Ease( float t )
	{
		t = Math.Clamp( t, 0f, 1f );
		return t * t * (3f - 2f * t);
	}

	/// <summary>One hand at a point (pulled in to within reach of its shoulder), palm down, fingers forward and a little down.</summary>
	void ReachHand( string ik, Vector3 shoulder, float length, Vector3 target, Vector3 thumbSide, Rotation key )
	{
		var to = target - shoulder;
		var reach = length * 0.95f;
		if ( to.Length > reach ) target = shoulder + to.Normal * reach;

		var flat = to.WithZ( 0f );
		var fingers = ((flat.Length < 0.5f ? WorldRotation.Forward : flat.Normal) + Vector3.Down * 0.6f).Normal;
		var rotation = Basis( fingers, thumbSide ) * key;

		var parameters = _body.Animation.Parameters;
		parameters.TrySet( $"ik.{ik}", _body.WorldTransform.ToLocal( new Transform( target, rotation ) ) );
		parameters.TrySet( $"ik.{ik}.enabled", true );
	}

	/// <summary>
	/// The pile of cash on the counter follows the bag: one bundle per 1/<see cref="CrimeSystem.ClerkBundles"/> of
	/// the robbery's progress, placed as his hand reaches the pile (or at once when it's behind, e.g. a late joiner).
	/// Only a hold-up at gunpoint at a clerk's register has one; it's cleared when the robbery ends.
	/// </summary>
	void UpdateBundles( Pose pose )
	{
		var dropped = _dropped;
		_dropped = false;

		var target = _robbery is { Gunpoint: true } robbery && _register is not null
			? (int)MathF.Floor( robbery.Progress * Math.Max( 0, CrimeSystem.ClerkBundles ) )
			: 0;

		if ( target <= 0 || _bundles.Count > target )
		{
			ClearBundles();
			if ( target <= 0 ) return;
		}

		if ( _bundles.Count >= target ) return;
		if ( pose == Pose.Till && !dropped && _bundles.Count >= target - 1 ) return;

		AddBundle();
	}

	void AddBundle()
	{
		var index = _bundles.Count;
		var go = new GameObject( true, "Till cash" );
		go.NetworkMode = NetworkMode.Never;
		go.Flags |= GameObjectFlags.NotSaved;
		go.WorldPosition = BundleSpot( index );
		go.WorldRotation = Rotation.LookAt( TowardClerk() ) * Rotation.FromYaw( Game.Random.Float( -10f, 10f ) );

		var renderer = go.Components.Create<ModelRenderer>();
		var model = Model.Load( BundleModel );
		if ( model is not null && !model.IsError )
			renderer.Model = model;
		else
		{
			// no money model (not compiled here): a green brick the same size (the dev box is 50 units, centred)
			renderer.Model = Model.Load( "models/dev/box.vmdl" );
			renderer.Tint = new Color( 0.36f, 0.58f, 0.32f );
			go.LocalScale = new Vector3( 2.8f, 6.2f, 1.6f ) / 50f;
			go.WorldPosition += Vector3.Up * 0.8f;
		}

		_bundles.Add( go );
	}

	void ClearBundles()
	{
		if ( _bundles.Count == 0 ) return;
		foreach ( var go in _bundles )
			if ( go.IsValid() ) go.Destroy();
		_bundles.Clear();
	}

	// ---- death ----

	void UpdateDead( CrimeState.DeadClerk dead )
	{
		if ( !_deadSeen )
		{
			_deadSeen = true;
			_robberySeen = false;
			_wasHurried = false;
			ClearBundles();
			ReleaseHands();
			ApplyPose( Pose.None );
			_step = 0f;
			_body.LocalPosition = Vector3.Zero;

			// a fresh death falls; someone joining later just finds the store closed
			if ( Time.Now - dead.DiedAt < CrimeSystem.ClerkCorpseSeconds )
				MakeCorpse( dead.Push );

			SetUseBox( false );
			SetGone( true );
			return;
		}

		if ( _corpse.IsValid() && Time.Now - dead.DiedAt >= CrimeSystem.ClerkCorpseSeconds )
		{
			_corpse.Destroy();
			_corpse = null;
		}
	}

	/// <summary>Back at work: the body clears away, he stands at the counter again.</summary>
	void Revive()
	{
		_deadSeen = false;
		if ( _corpse.IsValid() ) _corpse.Destroy();
		_corpse = null;
		SetUseBox( true );
		SetGone( false );
	}

	/// <summary>
	/// His ragdoll, on this peer only (Player.CreateRagdoll's recipe): a copy of the body and clothes with model
	/// physics, posed as he stood, thrown by the shot. Not networked; every peer makes its own from the synced death.
	/// </summary>
	void MakeCorpse( Vector3 push )
	{
		if ( _gone || !_body.IsValid() || _body.Model is null || _body.Model.IsError ) return;

		var go = new GameObject( true, $"Clerk body ({ShopId})" );
		go.NetworkMode = NetworkMode.Never;
		go.Flags |= GameObjectFlags.NotSaved;
		go.Tags.Add( "ragdoll" );
		go.WorldTransform = _body.WorldTransform;

		var main = go.Components.Create<SkinnedModelRenderer>();
		main.CopyFrom( _body );
		main.UseAnimGraph = false;

		foreach ( var clothing in _body.GameObject.GetComponentsInChildren<SkinnedModelRenderer>( true ) )
		{
			if ( !clothing.IsValid() || clothing == _body ) continue;

			var piece = new GameObject( true, clothing.GameObject.Name );
			piece.NetworkMode = NetworkMode.Never;
			piece.Parent = go;

			var item = piece.Components.Create<SkinnedModelRenderer>();
			item.CopyFrom( clothing );
			item.BoneMergeTarget = main;
		}

		var physics = go.Components.Create<ModelPhysics>();
		physics.Model = main.Model;
		physics.Renderer = main;
		physics.CopyBonesFrom( _body, true );

		if ( push.Length > 1f )
			RagdollPush.Apply( physics, push, Vector3.Zero );

		_corpse = go;
	}

	/// <summary>The use box on the root: off while he's dead, so it doesn't push his ragdoll or block the counter.</summary>
	void SetUseBox( bool on )
	{
		var box = Components.Get<BoxCollider>();
		if ( box.IsValid() ) box.Enabled = on;
	}

	protected override void OnDestroy()
	{
		ClearBundles();
		if ( _corpse.IsValid() ) _corpse.Destroy();
		_corpse = null;
	}

	// ---- shared ----

	/// <summary>Hides or shows the body (and its clothes); the use box on the root stays, for the "Closed" prompt.</summary>
	void SetGone( bool gone )
	{
		if ( _gone == gone || !_body.IsValid() ) return;
		_gone = gone;
		_body.GameObject.Enabled = !gone;
	}

	/// <summary>One hand above its shoulder, fingers up, thumb toward the head (palm out).</summary>
	void SetHand( string ik, Vector3 shoulder, float length, Vector3 outward, Vector3 thumbSide, Rotation key, Vector3 forward )
	{
		var position = shoulder + Vector3.Up * (length * HandsUp) + outward * (length * HandsOut) + forward * (length * HandsForward);
		var rotation = Basis( Vector3.Up, thumbSide ) * key;

		var parameters = _body.Animation.Parameters;
		parameters.TrySet( $"ik.{ik}", _body.WorldTransform.ToLocal( new Transform( position, rotation ) ) );
		parameters.TrySet( $"ik.{ik}.enabled", true );
	}

	static Rotation Basis( Vector3 forward, Vector3 side ) => Rotation.LookAt( forward, Vector3.Cross( forward, side ) );

	/// <summary>The shoulders, arm lengths and hand frames from the model's bind pose (DownedPose's rig, cut down). Null without the bones.</summary>
	ArmRig GetArms()
	{
		if ( _armsTried ) return _arms;
		_armsTried = true;

		var model = _body.Model;
		if ( model is null || model.IsError ) return null;

		var bones = model.Bones;
		foreach ( var name in new[] { "arm_upper_L", "arm_lower_L", "hand_L", "arm_upper_R", "arm_lower_R", "hand_R",
			"finger_middle_0_L", "finger_index_0_L", "finger_pinky_0_L", "finger_middle_0_R", "finger_index_0_R", "finger_pinky_0_R" } )
		{
			if ( !bones.HasBone( name ) ) return null;
		}

		Vector3 At( string name ) => bones.GetBone( name ).LocalTransform.Position;
		float Length( string side ) => At( $"arm_upper_{side}" ).Distance( At( $"arm_lower_{side}" ) ) + At( $"arm_lower_{side}" ).Distance( At( $"hand_{side}" ) );

		Rotation Key( string side )
		{
			var hand = bones.GetBone( $"hand_{side}" ).LocalTransform;
			var fingers = (At( $"finger_middle_0_{side}" ) - hand.Position).Normal;
			var thumbSide = (At( $"finger_index_0_{side}" ) - At( $"finger_pinky_0_{side}" )).Normal;
			return Basis( fingers, thumbSide ).Inverse * hand.Rotation;
		}

		_arms = new ArmRig
		{
			ShoulderL = At( "arm_upper_L" ),
			ShoulderR = At( "arm_upper_R" ),
			LengthL = Length( "L" ),
			LengthR = Length( "R" ),
			KeyL = Key( "L" ),
			KeyR = Key( "R" ),
		};

		return _arms;
	}
}
