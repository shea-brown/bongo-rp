namespace Sandbox;

/// <summary>
/// Hides a seated player's legs while they're in a car: the thighs (and everything below, clothes included, since they
/// follow the bones) are shrunk to nothing with a bone override. 2026-12-14: "my legs are sticking out of the bottom
/// of the truck ... cut the legs off at the bottom of the torso". Overrides stay until cleared, so a body that's no longer
/// in a car gets <c>ClearBoneOverrides</c>. Every client, for every player.
/// </summary>
public sealed class CarLegs : GameObjectSystem<CarLegs>
{
	[ConVar( "bongo.car_hide_legs", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Hide players' legs while they sit in a car (they poke through the floor of some models)." )]
	public static bool HideLegs { get; set; } = true;

	static readonly string[] Thighs = ["leg_upper_L", "leg_upper_R"];

	readonly HashSet<SkinnedModelRenderer> _hidden = new();

	public CarLegs( Scene scene ) : base( scene )
	{
		if ( scene.IsEditor || Application.IsDedicatedServer )
			return;

		// after the animation (0) has posed the body for this frame
		Listen( Stage.UpdateBones, 100, Update, "CarLegs" );
	}

	void Update()
	{
		var want = new HashSet<SkinnedModelRenderer>();
		if ( HideLegs )
		{
			foreach ( var player in Scene.GetAll<Player>() )
			{
				if ( !player.IsValid() || !player.IsSeated ) continue;
				if ( player.GameObject.Components.GetInAncestors<FourWheelVehicle>() is null ) continue;
				var body = HoboHands.BodyOf( player );
				if ( body.IsValid() ) want.Add( body );
			}
		}

		foreach ( var body in want )
		{
			if ( _hidden.Contains( body ) ) continue;
			// the clothes are their own models that copy the body's bones and ignore its overrides (trousers and shoes
			// still poked through the floor), so each one gets the same overrides
			var any = false;
			foreach ( var part in Parts( body ) )
				any |= Hide( part );
			if ( any ) _hidden.Add( body );
		}

		foreach ( var body in _hidden.ToList() )
		{
			if ( want.Contains( body ) ) continue;
			_hidden.Remove( body );
			if ( !body.IsValid() ) continue;
			foreach ( var part in Parts( body ) )
				if ( part.SceneModel is { } model && model.IsValid() )
					model.ClearBoneOverrides();
		}
	}

	/// <summary>The body and every skinned model under it (clothing, hair).</summary>
	static IEnumerable<SkinnedModelRenderer> Parts( SkinnedModelRenderer body ) =>
		body.GameObject.GetComponentsInChildren<SkinnedModelRenderer>( true ).Prepend( body ).Distinct();

	static bool IsUnder( BoneCollection.Bone bone, BoneCollection.Bone ancestor )
	{
		for ( var parent = bone.Parent; parent is not null; parent = parent.Parent )
			if ( parent == ancestor ) return true;
		return false;
	}

	static bool Hide( SkinnedModelRenderer body )
	{
		var model = body.SceneModel;
		var bones = body.Model?.Bones;
		if ( model is null || !model.IsValid() || bones is null ) return false;

		// an override sets that one bone's final transform and leaves its children where the animation put them, so every
		// bone under the thigh (knee, shin, ankle, twist helpers) is collapsed onto the hip too; otherwise the shins and
		// shoes still poke through the floor (2026-12-15, seen under all ten cars)
		var any = false;
		foreach ( var name in Thighs )
		{
			if ( !bones.HasBone( name ) ) continue;
			var thigh = bones.GetBone( name );
			// the override is in model space (relative to the renderer), not the bone's parent space: a parent-space
			// transform dropped the collapsed legs at the model's origin, a dark spike under every car (2026-12-15)
			var hip = body.WorldTransform.ToLocal( model.GetBoneWorldTransform( thigh.Index ) );
			hip.Scale = 0.01f;

			foreach ( var bone in bones.AllBones )
			{
				if ( bone != thigh && !IsUnder( bone, thigh ) ) continue;
				model.SetBoneOverride( bone.Index, in hip );
			}

			any = true;
		}

		return any;
	}
}
