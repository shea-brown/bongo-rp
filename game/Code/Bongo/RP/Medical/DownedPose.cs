using Sandbox.Movement;

/// <summary>
/// bongo.game: what a crawling downed player looks like (2026-12-09: "really almost quite like the Rust one,
/// where you're kind of crawling, maybe even holding one of your arms over your chest"). The citizen has no crawl or
/// prone clip, so this poses the body from code, on every peer, for every downed player who is crawling
/// (<see cref="DownedMoveMode"/>, <see cref="DownedSystem.Crawl"/> on, not in a seat). <see cref="Pose"/> picks it:
/// <list type="bullet">
/// <item>0: nothing of ours, the crouch walk the controller already plays.</item>
/// <item>1, swim: the animgraph's swim state (<c>b_swim</c>) with the forward stroke held on (<c>move_x</c> 110, its
/// front crawl clip, horizontal) and the playback slowed to the crawl speed, so it strokes slowly and stops when the
/// body does. The body is lowered onto the ground.</item>
/// <item>2, prone: the standing idle tipped forward onto its front about the body's left axis, laid on the ground, and
/// the limbs on the graph's manual IK: the right hand reaches ahead, plants and pulls (it stays put on the ground while
/// the body slides past it, one pull per <see cref="Stride"/> crawled), the knees bend in turn, the body rolls a little
/// with each pull, the head lifts to look ahead.</item>
/// </list>
/// Either way the left hand can hold the chest or the side (<see cref="HurtArm"/>), the face is pained
/// (<c>face_override</c> sad), and the crawling body turns to face where it's going.
///
/// No new sync: everything comes from what every peer already has, the synced <see cref="Player.IsDowned"/>, the
/// player's (interpolated) position and the eye angles. Settings are replicated server convars, so everyone sees the
/// same pose; the host can change them live and the bodies follow within a frame.
///
/// How it fits in the frame, the way Sandbox's own <c>VehicleDriverPoseSystem</c> tilts a driver over the wheel: the
/// PlayerController animates the body in its OnUpdate (parameters, the body's yaw, its duck offset), then this runs at
/// the start of <see cref="GameObjectSystem.Stage.UpdateBones"/>, before the scene's animation system (order 0)
/// evaluates the graph. It overwrites the parameters it needs, moves and turns the body's object (only the rendered
/// body: the movement collider is the player's own and isn't touched) and sets the IK targets in the body's model
/// space. At the start of the next frame it puts the body's transform back to what the controller left, because the
/// controller turns the body from its current rotation and a body on its front has no usable yaw. The hitboxes follow
/// the bones, so a prone body is shot where it lies. The revive and book holds don't trace the body: DownedClient
/// picks a downed player by their position, which this doesn't move.
/// </summary>
public sealed class DownedPose : GameObjectSystem<DownedPose>
{
	public const int PoseCrouch = 0;
	public const int PoseSwim = 1;
	public const int PoseProne = 2;

	/// <summary>Which pose a crawling downed player shows. See the class summary.</summary>
	[Title( "Downed Crawl Pose" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 31 ), Range( 0, 2 ), Step( 1 )]
	[ConVar( "bongo.rp.crawl_pose", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "How a crawling downed player looks: 0 the crouch walk, 1 the swim stroke on the ground, 2 prone with an arm pull (code-built)." )]
	public static int Pose { get; set; } = PoseProne;

	// ---- live tuning (replicated so everyone sees the same body; not saved: bake good values into the defaults) ----

	[ConVar( "bongo.rp.crawl_height", ConVarFlags.Replicated | ConVarFlags.Server, Help = "Crawl pose: inches from the ground to the lowest torso bone (pelvis or spine). Lower lies flatter, too low sinks into the floor." )]
	public static float Height { get; set; } = 8f;

	[ConVar( "bongo.rp.crawl_shift", ConVarFlags.Replicated | ConVarFlags.Server, Help = "Crawl pose: inches the middle of the torso sits ahead (+) or behind (-) of the player's position." )]
	public static float Shift { get; set; } = 0f;

	[ConVar( "bongo.rp.crawl_hurt_arm", ConVarFlags.Replicated | ConVarFlags.Server, Help = "Crawl pose, the left arm: 0 crawls too (pose 2) or swims (pose 1), 1 hand held to the chest, 2 hand pressed to the left side." )]
	public static int HurtArm { get; set; } = 0; // both hands pull (2026-12-10: the hand on the chest looked weird)

	[ConVar( "bongo.rp.crawl_stroke", ConVarFlags.Replicated | ConVarFlags.Server, Help = "Pose 1: the swim stroke's speed against the crawl, 1 matches one stroke to the distance a swimmer covers with it." )]
	public static float Stroke { get; set; } = 1f;

	[ConVar( "bongo.rp.crawl_stride", ConVarFlags.Replicated | ConVarFlags.Server, Help = "Pose 2: inches the body crawls per arm pull (the planted hand stays put while it does)." )]
	public static float Stride { get; set; } = 14f;

	[ConVar( "bongo.rp.crawl_reach", ConVarFlags.Replicated | ConVarFlags.Server, Help = "Pose 2: how far ahead of the shoulder the hand plants, as a fraction of the arm's length." )]
	public static float Reach { get; set; } = 0.8f;

	[ConVar( "bongo.rp.crawl_sway", ConVarFlags.Replicated | ConVarFlags.Server, Help = "Pose 2: degrees the body rolls side to side with each pull." )]
	public static float Sway { get; set; } = 5f;

	[ConVar( "bongo.rp.crawl_legs", ConVarFlags.Replicated | ConVarFlags.Server, Help = "Pose 2: how far the knees bend with the pull, 0 (the legs drag straight) to 1." )]
	public static float Legs { get; set; } = 0.4f;

	[ConVar( "bongo.rp.crawl_head", ConVarFlags.Replicated | ConVarFlags.Server, Help = "Pose 2: degrees the head lifts from facing the ground to look ahead." )]
	public static float HeadLift { get; set; } = 55f;

	[ConVar( "bongo.rp.crawl_chest", ConVarFlags.Replicated | ConVarFlags.Server, Help = "Pose 2: how much the upper body arches up after the head, 0 to 1." )]
	public static float ChestLift { get; set; } = 0.2f;

	[ConVar( "bongo.rp.crawl_face_move", ConVarFlags.Replicated | ConVarFlags.Server, Help = "Crawl pose: the body turns to face where it crawls (off: it faces where the player looks)." )]
	public static bool FaceMove { get; set; } = true;

	[ConVar( "bongo.rp.crawl_face", ConVarFlags.Replicated | ConVarFlags.Server, Help = "Crawl pose: a pained face (the animgraph's face_override sad)." )]
	public static bool SadFace { get; set; } = true;

	[ConVar( "bongo.rp.crawl_eye_height", ConVarFlags.Replicated | ConVarFlags.Server, Help = "Crawl pose 1 and 2: the crawling player's own eye height, inches, which the third person camera hangs off. 0 keeps the crouched eye (28)." )]
	public static float EyeHeight { get; set; } = 0f;

	/// <summary>This machine only: draw the IK targets and where the torso is put.</summary>
	[ConVar( "bongo.rp.crawl_debug", Help = "Draw the crawl pose's IK targets and torso centre (this machine only)." )]
	public static bool DebugDraw { get; set; } = false;

	/// <summary>The pose a crawling downed player shows right now, 0 if it's the plain crouch walk.</summary>
	public static int ActivePose => DownedSystem.Crawl && Pose is PoseSwim or PoseProne ? Pose : PoseCrouch;

	/// <summary>Seconds to go down into the pose, and to come back up out of it on a revive.</summary>
	const float BlendSeconds = 0.35f;

	/// <summary>The swim graph's forward stroke sits at move_x 110 (its swim_n point); below that it blends towards treading water, upright.</summary>
	const float SwimStrokeSpeed = 110f;

	/// <summary>Pose 2: the share of each arm cycle the hand is planted and pulling; the rest it reaches forward again.</summary>
	const float PlantShare = 0.6f;

	/// <summary>Pose 2: inches the reaching hand lifts off the ground on its way forward.</summary>
	const float HandLift = 4f;

	/// <summary>Pose 2: the wrist's height above the ground with the palm flat on it, and the foot's.</summary>
	const float WristHeight = 2.5f;
	const float AnkleHeight = 4f;

	/// <summary>Degrees a second the crawling body turns to face where it's going.</summary>
	const float TurnRate = 160f;

	sealed class State
	{
		public SkinnedModelRenderer Renderer;
		public int Mode;
		public float Amount;
		public bool Begun;

		/// <summary>Our transform is on the body; the controller's comes back at the start of the next frame.</summary>
		public bool Applied;
		public Vector3 UprightPosition;
		public Rotation UprightRotation;

		public float PlaybackRateBefore;
		public RealTimeSince SinceBegin;
		public bool HasRoot;

		/// <summary>Where the body's origin goes, from the player's position.</summary>
		public Vector3 Root;
		public float Yaw;
		public Vector3 LastPosition;
		public float Speed;
		public float Phase;
		public float Rate = 1f;
	}

	sealed class Rig
	{
		public BoneCollection.Bone Pelvis, Spine1, Spine2, ShoulderL, ShoulderR, HipL, HipR, AnkleL, AnkleR;
		public float ArmLengthL, ArmLengthR, LegLengthL, LegLengthR;

		/// <summary>Each hand's bind rotation in the frame of its own fingers and thumb side (see <see cref="HandRotation"/>).</summary>
		public Rotation HandKeyL, HandKeyR;

		/// <summary>The ankles' bind rotations in model space: standing feet, which a prone body points at the ground.</summary>
		public Rotation AnkleBindL, AnkleBindR;
	}

	readonly Dictionary<Player, State> _states = new();
	readonly Dictionary<Model, Rig> _rigs = new();
	readonly List<Player> _players = new();
	readonly List<Player> _gone = new();

	public DownedPose( Scene scene ) : base( scene )
	{
		if ( scene.IsEditor )
			return;

		Listen( Stage.StartUpdate, 0, PutBack, "DownedPose.PutBack" );

		// before the animation system (0), after the drivers' pose (-1000), after every OnUpdate
		Listen( Stage.UpdateBones, -900, PoseAll, "DownedPose.Pose" );
	}

	/// <summary>The body as the controller left it, before the controller turns it again.</summary>
	void PutBack()
	{
		foreach ( var state in _states.Values )
		{
			if ( !state.Applied )
				continue;

			state.Applied = false;

			if ( !state.Renderer.IsValid() )
				continue;

			state.Renderer.LocalPosition = state.UprightPosition;
			state.Renderer.LocalRotation = state.UprightRotation;
		}
	}

	static int WantedPose( Player player )
	{
		if ( !player.IsValid() || !player.IsDowned || player.IsSeated )
			return PoseCrouch;

		var controller = player.Controller;
		if ( !controller.IsValid() || controller.Mode is SitMoveMode )
			return PoseCrouch;

		return ActivePose;
	}

	void PoseAll()
	{
		var dt = Time.Delta;

		_players.Clear();
		Scene.GetAll( _players );

		foreach ( var player in _players )
		{
			var wanted = WantedPose( player );
			if ( !_states.TryGetValue( player, out var state ) )
			{
				if ( wanted == PoseCrouch )
					continue;

				state = new State();
				_states[player] = state;
			}

			var renderer = player.Controller.IsValid() ? player.Controller.Renderer : null;

			// a new body, or the pose switched live: start over from upright
			if ( state.Renderer != renderer || (wanted != PoseCrouch && state.Mode != PoseCrouch && wanted != state.Mode) )
			{
				Release( state );
				state.Renderer = renderer;
			}

			if ( wanted != PoseCrouch )
				state.Mode = wanted;

			state.Amount = state.Amount.Approach( wanted != PoseCrouch ? 1f : 0f, dt / BlendSeconds );

			if ( !renderer.IsValid() || (wanted == PoseCrouch && state.Amount <= 0f) || state.Mode == PoseCrouch )
			{
				Release( state );
				if ( wanted == PoseCrouch )
					_states.Remove( player );

				continue;
			}

			Apply( player, state, renderer, dt, wanted != PoseCrouch );
		}

		_gone.Clear();
		foreach ( var (player, state) in _states )
		{
			if ( player.IsValid() )
				continue;

			Release( state );
			_gone.Add( player );
		}

		foreach ( var player in _gone )
			_states.Remove( player );
	}

	void Apply( Player player, State s, SkinnedModelRenderer renderer, float dt, bool down )
	{
		var rig = GetRig( renderer.Model );
		if ( rig is null )
			return;

		// the bones' objects are where the torso and the limbs are read from (the player prefab already has them)
		if ( !renderer.CreateBoneObjects )
			renderer.CreateBoneObjects = true;

		var controller = player.Controller;
		var position = controller.WorldPosition;

		// what the controller made of the body this frame; a body still on its front (someone else moved it) isn't
		// upright, so keep only the yaw we know
		var uprightRotation = renderer.WorldRotation;
		if ( uprightRotation.Up.z < 0.98f )
			uprightRotation = Rotation.FromYaw( s.Yaw );

		var upright = new Transform( renderer.WorldPosition, uprightRotation, renderer.WorldScale );

		if ( !s.Begun )
		{
			s.Begun = true;
			s.SinceBegin = 0;
			s.PlaybackRateBefore = renderer.PlaybackRate;
			s.Yaw = uprightRotation.Angles().yaw;
			s.LastPosition = position;
			s.HasRoot = false;
			s.Phase = 0f;
			s.Speed = 0f;
			s.Rate = 1f;
		}

		s.UprightPosition = renderer.LocalPosition;
		s.UprightRotation = renderer.GameObject.Parent.IsValid() ? renderer.GameObject.Parent.WorldRotation.Inverse * uprightRotation : uprightRotation;

		// how far it crawled since the last frame: on proxies too, the position is synced
		var moved = (position - s.LastPosition).WithZ( 0f );
		s.LastPosition = position;
		if ( moved.Length > 64f )
			moved = Vector3.Zero; // a teleport, not a crawl

		var speed = dt > 0f ? moved.Length / dt : 0f;
		s.Speed = s.Speed.LerpTo( speed, Smooth( dt, 8f ) );

		if ( !FaceMove )
		{
			s.Yaw = uprightRotation.Angles().yaw;
		}
		else if ( down && s.Speed > 6f && moved.Length > 0.01f )
		{
			var want = MathF.Atan2( moved.y, moved.x ).RadianToDegree();
			var step = TurnRate * dt;
			s.Yaw += MathX.DeltaDegrees( s.Yaw, want ).Clamp( -step, step );
		}

		var heading = Rotation.FromYaw( s.Yaw );
		var forward = heading.Forward;
		var left = heading.Left;
		var up = Vector3.Up;
		var groundZ = position.z;
		var prone = s.Mode == PoseProne;

		if ( prone )
		{
			// one arm cycle per Stride / PlantShare: the planted hand then moves back exactly as fast as the body
			// moves forward, so it stays still on the ground
			var cycle = MathF.Max( 1f, Stride ) / PlantShare;
			s.Phase += moved.Dot( forward ) / cycle;
			s.Phase -= MathF.Floor( s.Phase );
		}

		// the whole body: on its front about its left axis (the model faces +x with its head up +z, so pitching it 90
		// puts the face to the ground and the head ahead), rolled a little with each pull
		var full = heading;
		if ( prone )
		{
			var roll = Sway * MathF.Sin( s.Phase * MathF.PI * 2f );
			full = Rotation.FromAxis( forward, roll ) * new Angles( 90f, s.Yaw, 0f ).ToRotation();
		}

		// where that body goes: the lowest torso bone Height above the ground, the torso's middle over the player
		// (Shift ahead). Worked out from the torso's bones in model space as last animated, so it doesn't feed back.
		var root = upright.Position;
		if ( TorsoInModel( renderer, rig, out var lowestBones, out var middleBone ) )
		{
			var turned = new Transform( Vector3.Zero, full, renderer.WorldScale );
			var lowest = float.MaxValue;
			foreach ( var bone in lowestBones )
				lowest = MathF.Min( lowest, turned.PointToWorld( bone ).z );

			var middle = turned.PointToWorld( middleBone );
			var target = position + forward * Shift;
			var want = new Vector3( target.x - middle.x, target.y - middle.y, groundZ + Height - lowest );

			// smoothed relative to the player, so the body keeps up with the crawl and only the pose's own bob is eased
			s.Root = s.HasRoot ? s.Root.LerpTo( want - position, Smooth( dt, 15f ) ) : want - position;
			s.HasRoot = true;
			root = position + s.Root;
		}

		var ease = Ease( s.Amount );
		renderer.WorldRotation = Rotation.Slerp( upright.Rotation, full, ease );
		renderer.WorldPosition = Vector3.Lerp( upright.Position, root, ease );
		s.Applied = true;

		var parameters = renderer.Animation.Parameters;
		if ( prone )
			SetProneParameters( parameters, s, controller );
		else
			SetSwimParameters( parameters, s, renderer, controller, heading, dt );

		parameters.TrySet( "face_override", SadFace && down ? "sad" : "NO_OVERRIDE" );

		// the limbs come off the IK halfway back up, the graph blends them out
		if ( s.Amount < 0.5f )
		{
			ClearIk( renderer );
			return;
		}

		var debug = DebugDraw && !Application.IsDedicatedServer ? Scene.GetSystem<DebugOverlaySystem>() : null;
		if ( prone )
		{
			var right = ReachingHand( renderer, rig, s.Phase, forward, left, groundZ, rightSide: true );
			SetIk( renderer, "hand_right", right, debug, Color.Green );

			var leftHand = HurtArm switch
			{
				1 => ChestHand( renderer, rig, forward, left, up ),
				2 => SideHand( renderer, rig, forward, left, up ),
				_ => ReachingHand( renderer, rig, s.Phase + 0.5f, forward, left, groundZ, rightSide: false ),
			};
			SetIk( renderer, "hand_left", leftHand, debug, Color.Yellow );

			// the knee on the far side from the reaching hand bends as it pulls, the other drags along
			var wave = 0.5f - 0.5f * MathF.Cos( s.Phase * MathF.PI * 2f );
			var legs = Legs.Clamp( 0f, 1f );
			SetIk( renderer, "foot_left", Foot( renderer, rig.HipL, rig.LegLengthL, rig.AnkleBindL, legs * wave, full, forward, groundZ ), debug, Color.Cyan );
			SetIk( renderer, "foot_right", Foot( renderer, rig.HipR, rig.LegLengthR, rig.AnkleBindR, legs * 0.35f * (1f - wave), full, forward, groundZ ), debug, Color.Cyan );
		}
		else
		{
			// swimming: the right arm keeps the stroke, the legs the kick; only the hurt arm is ours
			renderer.Animation.Parameters.TrySet( "ik.hand_right.enabled", false );
			renderer.Animation.Parameters.TrySet( "ik.foot_left.enabled", false );
			renderer.Animation.Parameters.TrySet( "ik.foot_right.enabled", false );

			Transform? leftHand = HurtArm switch
			{
				1 => ChestHand( renderer, rig, forward, left, up ),
				2 => SideHand( renderer, rig, forward, left, up ),
				_ => null,
			};

			if ( leftHand is { } hand )
				SetIk( renderer, "hand_left", hand, debug, Color.Yellow );
			else
				renderer.Animation.Parameters.TrySet( "ik.hand_left.enabled", false );
		}

		if ( debug is not null )
		{
			debug.Sphere( new Sphere( position + forward * Shift + up * Height, 2f ), Color.Red );
			debug.Line( position, position + forward * 24f, Color.Red );
		}
	}

	/// <summary>
	/// Pose 2's graph inputs: the standing idle (no walk cycle, not ducked, not swimming) to tip over, the head lifted
	/// to look ahead along the ground and turned towards where the player looks, the chest arched a little after it.
	/// On a body lying on its front, the graph's pitch lifts the face off the ground and its yaw turns it to the side.
	/// </summary>
	static void SetProneParameters( Sandbox.Animation.GraphParameters parameters, State s, PlayerController controller )
	{
		parameters.TrySet( "b_swim", false );
		parameters.TrySet( "b_noclip", false );
		parameters.TrySet( "b_climb", false );
		parameters.TrySet( "b_grounded", true );
		parameters.TrySet( "sit", "not_sitting" );
		parameters.TrySet( "special_movement_states", "none" );
		parameters.TrySet( "duck", 0f );
		parameters.TrySet( "move_x", 0f );
		parameters.TrySet( "move_y", 0f );
		parameters.TrySet( "move_z", 0f );
		parameters.TrySet( "wish_x", 0f );
		parameters.TrySet( "wish_y", 0f );
		parameters.TrySet( "wish_z", 0f );
		parameters.TrySet( "wish_groundspeed", 0f );
		parameters.TrySet( "skid_x", 0f );
		parameters.TrySet( "skid_y", 0f );
		parameters.TrySet( "move_rotationspeed", 0f );
		parameters.TrySet( "holdtype", "none" );

		var look = MathX.DeltaDegrees( s.Yaw, controller.EyeAngles.yaw ).Clamp( -70f, 70f ) * 0.8f;
		parameters.TrySet( "aim_head_pitch", -HeadLift.Clamp( 0f, 90f ) );
		parameters.TrySet( "aim_head_yaw", look );
		parameters.TrySet( "aim_head_weight", 1f );
		parameters.TrySet( "aim_body_pitch", -HeadLift.Clamp( 0f, 90f ) );
		parameters.TrySet( "aim_body_yaw", 0f );
		parameters.TrySet( "aim_body_weight", ChestLift.Clamp( 0f, 1f ) );
	}

	/// <summary>
	/// Pose 1's graph inputs: the swim state with the forward stroke held on, so it lies flat even standing still,
	/// and the playback slowed to the crawl: still when the body is, one stroke per stroke's worth of crawl when
	/// it moves. The first moments play at full speed so the graph gets into the swim state at all.
	/// </summary>
	static void SetSwimParameters( Sandbox.Animation.GraphParameters parameters, State s, SkinnedModelRenderer renderer, PlayerController controller, Rotation heading, float dt )
	{
		parameters.TrySet( "b_swim", true );
		parameters.TrySet( "b_noclip", false );
		parameters.TrySet( "b_climb", false );
		parameters.TrySet( "sit", "not_sitting" );
		parameters.TrySet( "special_movement_states", "none" );
		parameters.TrySet( "duck", 0f );
		parameters.TrySet( "move_x", SwimStrokeSpeed );
		parameters.TrySet( "move_y", 0f );
		parameters.TrySet( "move_z", 0f );
		parameters.TrySet( "wish_x", SwimStrokeSpeed );
		parameters.TrySet( "wish_y", 0f );
		parameters.TrySet( "wish_z", 0f );
		parameters.TrySet( "move_rotationspeed", 0f );
		parameters.TrySet( "holdtype", "none" );

		// the controller aimed from the body's own yaw; ours may face where it crawls
		var aim = (heading.Inverse * controller.EyeAngles.ToRotation()).Angles();
		parameters.TrySet( "aim_head_pitch", aim.pitch.Clamp( -90f, 90f ) );
		parameters.TrySet( "aim_head_yaw", aim.yaw.Clamp( -180f, 180f ) );
		parameters.TrySet( "aim_body_pitch", aim.pitch.Clamp( -90f, 90f ) );
		parameters.TrySet( "aim_body_yaw", aim.yaw.Clamp( -90f, 90f ) );

		var rate = s.SinceBegin < 0.8f ? 1f : (s.Speed / SwimStrokeSpeed * Stroke).Clamp( 0f, 2f );
		s.Rate = s.Rate.LerpTo( rate, Smooth( dt, 6f ) );
		renderer.PlaybackRate = s.Rate;
	}

	/// <summary>
	/// Pose 2's working hand. Planted for <see cref="PlantShare"/> of the cycle, sliding back from Reach ahead of the
	/// shoulder by one Stride while the body moves that far (so it stays put on the ground), then lifted and carried
	/// forward again. Palm down, fingers ahead, thumb to the body.
	/// </summary>
	Transform ReachingHand( SkinnedModelRenderer renderer, Rig rig, float phase, Vector3 forward, Vector3 left, float groundZ, bool rightSide )
	{
		phase -= MathF.Floor( phase );

		var armLength = rightSide ? rig.ArmLengthR : rig.ArmLengthL;
		var stride = MathF.Max( 1f, Stride );
		var reach = Reach.Clamp( 0.2f, 1f ) * armLength;

		float ahead, lift = 0f;
		if ( phase < PlantShare )
		{
			ahead = reach - stride * (phase / PlantShare);
		}
		else
		{
			var t = (phase - PlantShare) / (1f - PlantShare);
			ahead = reach - stride + stride * (t * t * (3f - 2f * t));
			lift = HandLift * MathF.Sin( t * MathF.PI );
		}

		var outward = rightSide ? -left : left;
		var shoulder = BonePosition( renderer, rightSide ? rig.ShoulderR : rig.ShoulderL );
		var position = shoulder.WithZ( groundZ + WristHeight + lift ) + forward * ahead + outward * 3f;

		// an arm can't reach further than it is long
		var fromShoulder = position - shoulder;
		if ( fromShoulder.Length > armLength * 0.97f )
			position = shoulder + fromShoulder.Normal * (armLength * 0.97f);

		var fingers = (forward + outward * 0.2f - Vector3.Up * 0.15f).Normal;
		var thumbSide = rightSide ? left : -left;
		return new Transform( position, HandRotation( fingers, thumbSide, rightSide ? rig.HandKeyR : rig.HandKeyL ) );
	}

	/// <summary>The left hand held under the chest, across it towards the right, palm on it (the chest faces the ground).</summary>
	Transform ChestHand( SkinnedModelRenderer renderer, Rig rig, Vector3 forward, Vector3 left, Vector3 up )
	{
		var chest = BonePosition( renderer, rig.Spine2 );
		var position = chest - up * 4f + left * 3f - forward * 2f;
		return new Transform( position, HandRotation( -left, forward, rig.HandKeyL ) );
	}

	/// <summary>The left hand pressed to the left side of the ribs, fingers curling down under the body, palm in.</summary>
	Transform SideHand( SkinnedModelRenderer renderer, Rig rig, Vector3 forward, Vector3 left, Vector3 up )
	{
		var side = BonePosition( renderer, rig.Spine1 );
		var position = side + left * 9f + up * 2f;
		var fingers = (-up * 0.8f - left * 0.25f + forward * 0.2f).Normal;
		return new Transform( position, HandRotation( fingers, forward, rig.HandKeyL ) );
	}

	/// <summary>
	/// A foot behind its hip with the leg near straight, or with <paramref name="bend"/> (0 to 1) pulled in and lifted:
	/// the knee then bends towards the ground (the standing pose's knees point the way the face does) and the foot comes
	/// up behind. The foot keeps its standing rotation turned with the body, toes to the ground.
	/// </summary>
	Transform Foot( SkinnedModelRenderer renderer, BoneCollection.Bone hip, float legLength, Rotation ankleBind, float bend, Rotation body, Vector3 forward, float groundZ )
	{
		var hipPosition = BonePosition( renderer, hip );
		var position = hipPosition.WithZ( groundZ + AnkleHeight + legLength * 0.6f * bend ) - forward * (legLength * (0.95f - 0.45f * bend));
		return new Transform( position, body * ankleBind );
	}

	/// <summary>
	/// A hand's world rotation from where its fingers should point and which way its thumb side faces. The bind pose
	/// gives the same two directions for the hand bone (to the middle finger's knuckle, and from the pinky's knuckle to
	/// the index's), so this doesn't need to know how the hand bone's own axes run.
	/// </summary>
	static Rotation HandRotation( Vector3 fingers, Vector3 thumbSide, Rotation key ) => Basis( fingers, thumbSide ) * key;

	static Rotation Basis( Vector3 forward, Vector3 side ) => Rotation.LookAt( forward, Vector3.Cross( forward, side ) );

	static void SetIk( SkinnedModelRenderer renderer, string ik, Transform world, DebugOverlaySystem debug, Color color )
	{
		renderer.Animation.Parameters.TrySet( $"ik.{ik}", renderer.WorldTransform.ToLocal( world ) );
		renderer.Animation.Parameters.TrySet( $"ik.{ik}.enabled", true );

		if ( debug is not null )
		{
			debug.Sphere( new Sphere( world.Position, 1.5f ), color );
			debug.Line( world.Position, world.Position + world.Rotation.Forward * 5f, color );
		}
	}

	static void ClearIk( SkinnedModelRenderer renderer )
	{
		var parameters = renderer.Animation.Parameters;
		parameters.TrySet( "ik.hand_left.enabled", false );
		parameters.TrySet( "ik.hand_right.enabled", false );
		parameters.TrySet( "ik.foot_left.enabled", false );
		parameters.TrySet( "ik.foot_right.enabled", false );
	}

	/// <summary>Everything we changed on the body back, for the controller to carry on with.</summary>
	static void Release( State s )
	{
		var renderer = s.Renderer;
		if ( renderer.IsValid() && s.Begun )
		{
			if ( s.Applied )
			{
				renderer.LocalPosition = s.UprightPosition;
				renderer.LocalRotation = s.UprightRotation;
			}

			ClearIk( renderer );
			renderer.Animation.Parameters.TrySet( "face_override", "NO_OVERRIDE" );
			renderer.Animation.Parameters.TrySet( "b_swim", false );
			renderer.PlaybackRate = s.PlaybackRateBefore;
		}

		s.Begun = false;
		s.Applied = false;
		s.Amount = 0f;
		s.Mode = PoseCrouch;
		s.HasRoot = false;
	}

	/// <summary>
	/// The torso bones (pelvis, spine_1, spine_2) in the body's model space as last animated, and the middle of the
	/// torso (between pelvis and chest).
	/// </summary>
	bool TorsoInModel( SkinnedModelRenderer renderer, Rig rig, out Vector3[] lowest, out Vector3 middle )
	{
		var body = renderer.WorldTransform;
		var pelvis = body.PointToLocal( BonePosition( renderer, rig.Pelvis ) );
		var spine1 = body.PointToLocal( BonePosition( renderer, rig.Spine1 ) );
		var spine2 = body.PointToLocal( BonePosition( renderer, rig.Spine2 ) );

		_torso[0] = pelvis;
		_torso[1] = spine1;
		_torso[2] = spine2;
		lowest = _torso;
		middle = (pelvis + spine2) * 0.5f;

		return !pelvis.IsNaN && !spine2.IsNaN;
	}

	readonly Vector3[] _torso = new Vector3[3];

	/// <summary>A bone's world position: its object's (which follows the body's transform as soon as we move it), else the last animated pose.</summary>
	static Vector3 BonePosition( SkinnedModelRenderer renderer, BoneCollection.Bone bone )
	{
		var go = renderer.GetBoneObject( bone );
		if ( go.IsValid() )
			return go.WorldPosition;

		return renderer.TryGetBoneTransform( bone, out var tx ) ? tx.Position : renderer.WorldPosition;
	}

	Rig GetRig( Model model )
	{
		if ( model is null || model.IsError )
			return null;

		if ( _rigs.TryGetValue( model, out var rig ) )
			return rig;

		rig = BuildRig( model );
		_rigs[model] = rig;
		return rig;
	}

	/// <summary>The citizen's bones we pose by, and the arm and leg lengths and hand frames from its bind pose. Null for a model without them.</summary>
	static Rig BuildRig( Model model )
	{
		var bones = model.Bones;
		var needed = new[]
		{
			"pelvis", "spine_1", "spine_2",
			"arm_upper_L", "arm_lower_L", "hand_L", "arm_upper_R", "arm_lower_R", "hand_R",
			"leg_upper_L", "leg_lower_L", "ankle_L", "leg_upper_R", "leg_lower_R", "ankle_R",
			"finger_middle_0_L", "finger_index_0_L", "finger_pinky_0_L",
			"finger_middle_0_R", "finger_index_0_R", "finger_pinky_0_R",
		};

		foreach ( var name in needed )
		{
			if ( !bones.HasBone( name ) )
			{
				Log.Warning( $"[DownedPose] {model.Name} has no {name} bone: no crawl pose for it." );
				return null;
			}
		}

		Vector3 At( string name ) => bones.GetBone( name ).LocalTransform.Position;
		float Length( string a, string b, string c ) => At( a ).Distance( At( b ) ) + At( b ).Distance( At( c ) );

		Rotation HandKey( string side )
		{
			var hand = bones.GetBone( $"hand_{side}" ).LocalTransform;
			var fingers = (At( $"finger_middle_0_{side}" ) - hand.Position).Normal;
			var thumbSide = (At( $"finger_index_0_{side}" ) - At( $"finger_pinky_0_{side}" )).Normal;
			return Basis( fingers, thumbSide ).Inverse * hand.Rotation;
		}

		return new Rig
		{
			Pelvis = bones.GetBone( "pelvis" ),
			Spine1 = bones.GetBone( "spine_1" ),
			Spine2 = bones.GetBone( "spine_2" ),
			ShoulderL = bones.GetBone( "arm_upper_L" ),
			ShoulderR = bones.GetBone( "arm_upper_R" ),
			HipL = bones.GetBone( "leg_upper_L" ),
			HipR = bones.GetBone( "leg_upper_R" ),
			AnkleL = bones.GetBone( "ankle_L" ),
			AnkleR = bones.GetBone( "ankle_R" ),
			ArmLengthL = Length( "arm_upper_L", "arm_lower_L", "hand_L" ),
			ArmLengthR = Length( "arm_upper_R", "arm_lower_R", "hand_R" ),
			LegLengthL = Length( "leg_upper_L", "leg_lower_L", "ankle_L" ),
			LegLengthR = Length( "leg_upper_R", "leg_lower_R", "ankle_R" ),
			HandKeyL = HandKey( "L" ),
			HandKeyR = HandKey( "R" ),
			AnkleBindL = bones.GetBone( "ankle_L" ).LocalTransform.Rotation,
			AnkleBindR = bones.GetBone( "ankle_R" ).LocalTransform.Rotation,
		};
	}

	static float Smooth( float dt, float rate ) => 1f - MathF.Exp( -rate * dt );

	static float Ease( float t ) => t * t * (3f - 2f * t);
}
