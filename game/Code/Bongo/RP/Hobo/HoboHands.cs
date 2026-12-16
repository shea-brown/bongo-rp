/// <summary>
/// bongo.game: the Hobo's right hand (2026-12-14: "there's not even anything in the hand at all. It just kind of
/// spawns from nowhere", and for the cigarette "maybe the arm comes up and like is holding it to the face"). Shared by
/// <see cref="PoopWeapon"/> (the lump in the hand, the throw) and <see cref="CigaretteWeapon"/> (the cigarette between
/// the fingers, the arm up to the mouth on a drag).
///
/// The citizen has no smoking or throwing clip, so the arm is posed by the animgraph's hand IK (<c>ik.hand_right</c>,
/// a target in the body's model space, as <see cref="DownedPose"/> and the robbed clerk do). The hand's frame comes
/// from the model's bind pose (<see cref="ArmRig"/>): which way the fingers point and which way the back of the hand
/// faces, so a target can say "fingers up, palm to the face" without knowing the bone's own axes. Every peer poses
/// its own copy from synced state (the cigarette's <c>Dragging</c>, the poop's <c>Throws</c>); nothing per frame goes
/// over the network.
///
/// When in the frame: the weapons set their IK targets from <see cref="HoboHandsSystem"/>, at the start of
/// <see cref="GameObjectSystem.Stage.UpdateBones"/> (after every OnUpdate, so after the PlayerController has animated
/// the body; before the animation system evaluates the graph), and place their held models in OnPreRender, after the
/// bones have moved.
/// </summary>
public static class HoboHands
{
	public const string HandBone = "hand_R";
	public const string ShoulderBone = "arm_upper_R";
	const string ElbowBone = "arm_lower_R";
	const string IndexKnuckle = "finger_index_0_R";
	const string MiddleKnuckle = "finger_middle_0_R";
	const string PinkyKnuckle = "finger_pinky_0_R";
	const string IndexMiddle = "finger_index_1_R";
	const string MiddleMiddle = "finger_middle_1_R";

	/// <summary>Sandbox's weapon grip bone in the citizen's right hand (weapons' <c>HoldBone</c> is "hold_r").</summary>
	static readonly string[] HoldBones = ["hold_R", "hold_r"];

	/// <summary>Where a cigarette sits between the index and middle fingers: this far from the knuckles to the next joint.</summary>
	const float GripAlongFingers = 0.3f;

	/// <summary>Without the middle finger joints, inches past the knuckles along the fingers instead.</summary>
	const float GripFallbackPastKnuckles = 0.8f;

	/// <summary>An IK target is pulled in to within this share of the arm's length from the shoulder (a straight arm locks).</summary>
	const float MaxReach = 0.95f;

	/// <summary>Seconds the hand stays off IK before its animated pose is trusted as the rest pose again (the graph may blend IK out).</summary>
	public const float RestSettleSeconds = 0.25f;

	// ---- live tuning (replicated so everyone sees the same arm; not saved: bake good values into the defaults) ----

	[ConVar( "bongo.hobo.hand_debug", Help = "Draw the Hobo hand's IK targets (this machine only)." )]
	public static bool DebugDraw { get; set; } = false;

	/// <summary>The citizen's bones the hand is posed by, from its bind pose (model space).</summary>
	public sealed class ArmRig
	{
		/// <summary>Shoulder to elbow to wrist, bind pose.</summary>
		public float Length;

		/// <summary>The hand bone's rotation relative to the frame "X along the fingers, Z out of the back of the hand".</summary>
		public Rotation Key;

		/// <summary>The point between the index and middle fingers, in the hand bone's frame.</summary>
		public Vector3 GripLocal;

		/// <summary>The weapon grip bone, if the model has one.</summary>
		public string HoldBone;
	}

	static readonly Dictionary<Model, ArmRig> Rigs = new();

	/// <summary>The rig for a body's model, or null if it hasn't the bones (logged once per model).</summary>
	public static ArmRig RigFor( SkinnedModelRenderer body )
	{
		var model = body.IsValid() ? body.Model : null;
		if ( model is null || model.IsError ) return null;

		if ( Rigs.TryGetValue( model, out var rig ) ) return rig;

		rig = BuildRig( model );
		Rigs[model] = rig;
		return rig;
	}

	static ArmRig BuildRig( Model model )
	{
		var bones = model.Bones;
		foreach ( var name in new[] { ShoulderBone, ElbowBone, HandBone, IndexKnuckle, MiddleKnuckle, PinkyKnuckle } )
		{
			if ( !bones.HasBone( name ) )
			{
				Log.Warning( $"[HoboHands] {model.Name} has no {name} bone: the Hobo's hand isn't posed on it." );
				return null;
			}
		}

		Vector3 At( string name ) => bones.GetBone( name ).LocalTransform.Position;

		var hand = bones.GetBone( HandBone ).LocalTransform;
		var fingers = (At( MiddleKnuckle ) - hand.Position).Normal;
		var thumbSide = (At( IndexKnuckle ) - At( PinkyKnuckle )).Normal;
		var back = Vector3.Cross( fingers, thumbSide ).Normal;

		var knuckles = (At( IndexKnuckle ) + At( MiddleKnuckle )) * 0.5f;
		var grip = bones.HasBone( IndexMiddle ) && bones.HasBone( MiddleMiddle )
			? Vector3.Lerp( knuckles, (At( IndexMiddle ) + At( MiddleMiddle )) * 0.5f, GripAlongFingers )
			: knuckles + fingers * GripFallbackPastKnuckles;

		string holdBone = null;
		foreach ( var name in HoldBones )
		{
			if ( bones.HasBone( name ) ) { holdBone = name; break; }
		}

		return new ArmRig
		{
			Length = At( ShoulderBone ).Distance( At( ElbowBone ) ) + At( ElbowBone ).Distance( hand.Position ),
			Key = Basis( fingers, back ).Inverse * hand.Rotation,
			GripLocal = hand.Rotation.Inverse * (grip - hand.Position),
			HoldBone = holdBone,
		};
	}

	/// <summary>The frame "X along <paramref name="fingers"/>, Z out of the back of the hand", <paramref name="back"/> made square to the fingers.</summary>
	public static Rotation Basis( Vector3 fingers, Vector3 back )
	{
		var f = fingers.Normal;
		var b = (back - f * Vector3.Dot( back, f )).Normal;
		if ( b.Length < 0.5f ) b = MathF.Abs( f.z ) < 0.9f ? Vector3.Up : Vector3.Forward;
		return Rotation.LookAt( f, b );
	}

	/// <summary>The body's scale (a scaled citizen has longer arms in world units).</summary>
	public static float ScaleOf( SkinnedModelRenderer body ) => body.IsValid() ? MathF.Max( 0.01f, body.WorldScale.x ) : 1f;

	/// <summary>
	/// The hand bone's world transform that puts the grip point (between the index and middle fingers) at
	/// <paramref name="grip"/> with the fingers along <paramref name="fingers"/> and the back of the hand facing
	/// <paramref name="back"/>.
	/// </summary>
	public static Transform HandForGrip( ArmRig rig, float scale, Vector3 grip, Vector3 fingers, Vector3 back )
	{
		var rotation = Basis( fingers, back ) * rig.Key;
		return new Transform( grip - rotation * (rig.GripLocal * scale), rotation );
	}

	/// <summary>
	/// The grip point of the hand as it's drawn now (after this frame's animation in OnPreRender), its rotation the
	/// frame "X out of the back of the hand, Z along the fingers": a cigarette between the fingers lies along its X.
	/// </summary>
	public static bool TryGrip( SkinnedModelRenderer body, ArmRig rig, out Transform grip )
	{
		grip = default;
		if ( rig is null || !body.IsValid() || !body.TryGetBoneTransform( HandBone, out var hand ) ) return false;

		var basis = hand.Rotation * rig.Key.Inverse;
		var position = hand.Position + hand.Rotation * (rig.GripLocal * ScaleOf( body ));
		grip = new Transform( position, Rotation.LookAt( basis.Up, basis.Forward ) );
		return true;
	}

	/// <summary>Where something held in the fist sits: Sandbox's grip bone, else the grip point.</summary>
	public static bool TryHold( SkinnedModelRenderer body, ArmRig rig, out Transform hold )
	{
		hold = default;
		if ( rig is null || !body.IsValid() ) return false;

		if ( rig.HoldBone is not null && body.TryGetBoneTransform( rig.HoldBone, out hold ) )
			return true;

		return TryGrip( body, rig, out hold );
	}

	/// <summary>The shoulder as last animated (the hand's IK doesn't move it).</summary>
	public static Vector3 Shoulder( SkinnedModelRenderer body )
	{
		if ( body.IsValid() && body.TryGetBoneTransform( ShoulderBone, out var shoulder ) )
			return shoulder.Position;
		return body.IsValid() ? body.WorldPosition + Vector3.Up * 56f * ScaleOf( body ) : Vector3.Zero;
	}

	/// <summary>The hand's animated transform now (last frame's pose, read before this frame's animation).</summary>
	public static bool TryHand( SkinnedModelRenderer body, out Transform hand )
	{
		hand = default;
		return body.IsValid() && body.TryGetBoneTransform( HandBone, out hand );
	}

	/// <summary>Pulls a hand target in to within reach of the shoulder.</summary>
	public static Transform WithinReach( SkinnedModelRenderer body, ArmRig rig, Transform hand )
	{
		var shoulder = Shoulder( body );
		var reach = rig.Length * ScaleOf( body ) * MaxReach;
		var to = hand.Position - shoulder;
		if ( to.Length > reach )
			hand.Position = shoulder + to.Normal * reach;
		return hand;
	}

	/// <summary>Puts the right hand on IK at <paramref name="world"/> for this frame's evaluation.</summary>
	public static void SetHand( SkinnedModelRenderer body, Transform world )
	{
		if ( !body.IsValid() ) return;

		var parameters = body.Animation.Parameters;
		parameters.TrySet( "ik.hand_right", body.WorldTransform.ToLocal( world ) );
		parameters.TrySet( "ik.hand_right.enabled", true );

		if ( DebugDraw && !Application.IsDedicatedServer && body.Scene?.GetSystem<DebugOverlaySystem>() is { } debug )
		{
			debug.Sphere( new Sphere( world.Position, 1.2f ), Color.Green );
			debug.Line( world.Position, world.Position + world.Rotation.Forward * 4f, Color.Green );
		}
	}

	/// <summary>Gives the right hand back to the animation.</summary>
	public static void ReleaseHand( SkinnedModelRenderer body )
	{
		if ( body.IsValid() )
			body.Animation.Parameters.TrySet( "ik.hand_right.enabled", false );
	}

	public static Transform Lerp( Transform a, Transform b, float t ) =>
		new( Vector3.Lerp( a.Position, b.Position, t ), Rotation.Slerp( a.Rotation, b.Rotation, t ), Vector3.Lerp( a.Scale, b.Scale, t ) );

	public static float Ease( float t )
	{
		t = Math.Clamp( t, 0f, 1f );
		return t * t * (3f - 2f * t);
	}

	/// <summary>A view-space point: <paramref name="offset"/> is forward, right, down from the eye.</summary>
	public static Vector3 InView( Transform eye, Vector3 offset ) =>
		eye.Position + eye.Rotation.Forward * offset.x + eye.Rotation.Right * offset.y + eye.Rotation.Down * offset.z;

	/// <summary>The body the player's animated with, if any.</summary>
	public static SkinnedModelRenderer BodyOf( Player player ) =>
		player.IsValid() && player.Controller.IsValid() ? player.Controller.Renderer : null;

	/// <summary>Whether the arm is ours to pose: not downed (DownedPose has the hands), not seated (a car has them), alive.</summary>
	public static bool CanPoseArm( Player player ) =>
		player.IsValid() && !player.IsDowned && player.Health > 0f && player.GetComponentInParent<Sandbox.Movement.ISitTarget>( false ) is null;

	/// <summary>Whether the local player is looking out of their own eyes (their body isn't drawn).</summary>
	public static bool IsFirstPerson( Player player ) =>
		player.IsValid() && !player.IsProxy && player.Controller.IsValid() && !player.Controller.ThirdPerson;
}

/// <summary>Poses the Hobo's held-item arms on every peer, after the bodies are animated and before the graph runs (<see cref="HoboHands"/>).</summary>
public sealed class HoboHandsSystem : GameObjectSystem<HoboHandsSystem>
{
	public HoboHandsSystem( Scene scene ) : base( scene )
	{
		if ( scene.IsEditor || Application.IsDedicatedServer )
			return;

		// before the animation system (0), after the drivers' pose (-1000) and the downed pose (-900)
		Listen( Stage.UpdateBones, -800, PoseAll, "HoboHands.Pose" );
	}

	void PoseAll()
	{
		foreach ( var cigarette in Scene.GetAll<CigaretteWeapon>() )
			cigarette.PoseBody();
		foreach ( var poop in Scene.GetAll<PoopWeapon>() )
			poop.PoseBody();
	}
}
