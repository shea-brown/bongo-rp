/// <summary>
/// Puts a door leaf's handles back on the leaf, for models that carry them past their own free edge.
///
/// Rockford's <c>models/door02_double.vmdl</c> is one 30-unit leaf of a double door (hinge at x = 0, free
/// edge at x = 30), but its two handle body parts are the ones from <c>door01_left</c>, a 48-unit leaf,
/// and sit where they would on that wider door: x 37.5 to 45.4 (choice 0, the lever) and up to 46.1
/// (choice 1). With two leaves mirrored about the doorway's middle, each leaf's handles land on the other
/// leaf, so the closed pair looks right; the map never opened them. Once a leaf swings, its handles swing
/// out into the air past its edge, and the other leaf's handles stay hanging where it was closed
/// (2026-12-10: "here are the funny doors"; docs/investigations/2026-12-10-door-handles.md).
/// The model has no bones: the handles are separate meshes in their own body part, and the model's
/// collision mesh includes the lever too.
///
/// <see cref="Apply"/>, on the host before the door is network spawned: the leaf's renderer draws the
/// body only; a child, <see cref="ChildName"/>, draws the handle part alone, turned 180 degrees about the
/// free edge, which is exactly where the other leaf's copy of them was drawn; and the leaf's collision
/// becomes a box round the body, so the lever's collision doesn't hang past the edge either. The child
/// and the box go to clients in the door's network snapshot. MapDoors' scan skips anything under a
/// SwingDoor, so the child (a door model on an object with no SwingDoor) isn't taken for a map door.
/// </summary>
public static class DoorLeafHandles
{
	public const string ChildName = "leaf_handles";

	/// <summary>How far a handle mesh may poke past the leaf before it counts as misplaced (a handle's own depth is not).</summary>
	const float Slack = 2f;

	/// <summary>
	/// The body-part masks of a door model whose handle parts lie past its leaf's free edge (+X, the hinge
	/// at the origin), and the leaf's bounds. False for every other model: handles that sit on the leaf
	/// (doormain01_small, door01_left and the rest) are left alone.
	/// </summary>
	public static bool TryGetMisplacedHandles( Model model, out ulong handleMask, out BBox leaf )
	{
		handleMask = 0;
		leaf = default;

		var parts = model?.Parts?.All?.ToList();
		var meshes = model?.MeshInfo?.Meshes;
		if ( parts is null || meshes is null || parts.Count < 2 )
			return false;

		var bodyMask = parts[0].Mask;
		leaf = SwingDoor.LeafBounds( model );

		// the hinge must be on the origin for the 180-degree turn about the free edge to be the right one
		if ( MathF.Abs( leaf.Mins.x ) > Slack || leaf.Size.x < 8f )
			return false;

		var any = false;
		foreach ( var mesh in meshes )
		{
			if ( (mesh.MeshGroupMask & bodyMask) != 0 )
				continue;

			if ( mesh.BoundsMax.x <= leaf.Maxs.x + Slack )
				continue;

			any = true;
		}

		if ( !any )
			return false;

		foreach ( var part in parts.Skip( 1 ) )
			handleMask |= part.Mask;

		return handleMask != 0;
	}

	/// <summary>Host, before NetworkSpawn: move the handles of a <see cref="TryGetMisplacedHandles"/> model onto the leaf. True if it did.</summary>
	public static bool Apply( GameObject door, Model model )
	{
		if ( !TryGetMisplacedHandles( model, out var handleMask, out var leaf ) )
			return false;

		if ( door.Components.Get<ModelRenderer>() is not { } renderer )
			return false;

		// Model resets BodyGroups to the model's default, so this reads the handle choice the leaf showed
		var handles = renderer.BodyGroups & handleMask;
		renderer.BodyGroups &= ~handleMask;

		if ( handles != 0 )
		{
			var child = new GameObject( door, true, ChildName );
			child.LocalTransform = new Transform( new Vector3( leaf.Maxs.x * 2f, 0f, 0f ), Rotation.FromYaw( 180f ) );

			var handleRenderer = child.Components.Create<ModelRenderer>();
			handleRenderer.Model = model;
			handleRenderer.BodyGroups = handles; // after Model, which resets it
			handleRenderer.Tint = renderer.Tint;
			handleRenderer.MaterialGroup = renderer.MaterialGroup;
			handleRenderer.MaterialOverride = renderer.MaterialOverride;
		}

		if ( door.Components.Get<ModelCollider>() is { } collider )
		{
			var box = door.Components.Create<BoxCollider>();
			box.Center = leaf.Center;
			box.Scale = leaf.Size;
			box.Static = collider.Static;
			box.Surface = collider.Surface;

			// off first, in case the destroy only lands after the network snapshot is taken
			collider.Enabled = false;
			collider.Destroy();
		}

		return true;
	}
}
