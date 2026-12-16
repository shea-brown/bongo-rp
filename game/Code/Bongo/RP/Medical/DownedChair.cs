using Sandbox.Movement;

/// <summary>
/// bongo.game: the invisible seat a downed player sits in where they fell (docs/jobs-medic-downed.md, "The body").
/// The engine's chair already does what downed needs: SitMoveMode freezes the player, turns their movement body and
/// collider off (their hitboxes stay on the posed model, so they can still be shot), holsters through
/// PlayerInventory's seat rule, and asks the chair for the pose. Sandbox's seated camera orbits it in third person.
///
/// Host spawns it (networked) and seats the player with BaseChair.Sit, the same broadcast EnterChair sends to the
/// player's owner (EnterChair itself is private and only accepts the player's own client). A revive is
/// BaseChair.Eject; an empty chair removes itself.
///
/// The pose: the citizen animgraph has no prone or crawl pose (checked 2026-12-09: no such parameter or clip under
/// addons/citizen), so this uses the ground sit (`sitting_ground_03`, BaseChair's Ground) and can lean the whole
/// chair back. Both are server settings (<see cref="DownedSystem.DownedPose"/>, <see cref="DownedSystem.LieBack"/>)
/// so the pose can be tried live in the editor.
/// </summary>
[Title( "Downed Chair" ), Category( "Roleplay" ), Icon( "airline_seat_flat" )]
public sealed class DownedChair : BaseChair
{
	/// <summary>Which BaseChair pose to hold, from the host's setting.</summary>
	[Sync( SyncFlags.FromHost )] public AnimatorSitPose Pose { get; set; } = AnimatorSitPose.Ground;

	/// <summary>Degrees the chair leans back, host-set. The root transform is synced, so this only matters to the host.</summary>
	[Sync( SyncFlags.FromHost )] public float LieBack { get; set; }

	/// <summary>Which way the body faces.</summary>
	[Sync( SyncFlags.FromHost )] public float Yaw { get; set; }

	RealTimeSince _sinceSpawned;
	RealTimeSince _sinceOccupied;
	float _appliedLieBack = float.NaN;
	float _appliedYaw = float.NaN;

	protected override void OnAwake()
	{
		base.OnAwake();
		TooltipTitle = "";
		TooltipDescription = "";
		_sinceSpawned = 0;
		_sinceOccupied = 0;
	}

	// Only DownedSystem puts anyone in (BaseChair.Sit skips this check), and nobody walks out.
	public override bool CanEnter( PlayerController player ) => false;
	public override bool CanLeave( PlayerController player ) => false;

	public override void UpdatePlayerAnimator( PlayerController controller, SkinnedModelRenderer renderer )
	{
		SitPose = Pose;
		base.UpdatePlayerAnimator( controller, renderer );
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();
		if ( IsProxy ) return;

		// host: the lean follows the setting, so it can be tuned live (nose up leans the body onto its back)
		if ( LieBack != _appliedLieBack || Yaw != _appliedYaw )
		{
			_appliedLieBack = LieBack;
			_appliedYaw = Yaw;
			WorldRotation = Rotation.From( -LieBack, Yaw, 0f );
		}

		// an empty chair goes: after a revive, a death, a jail respawn or a disconnect. A new one waits for the
		// owner's client to sit down first.
		if ( IsOccupied )
			_sinceOccupied = 0;
		else if ( _sinceSpawned > 5f && _sinceOccupied > 1f )
			GameObject.Destroy();
	}
}
