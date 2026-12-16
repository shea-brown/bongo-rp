/// <summary>
/// bongo: while the player holds snap, the view is drawn onto the highlighted grid point. The mouse keeps
/// moving a hidden aim across the locked face, and the camera follows whichever point that aim snaps to,
/// so the crosshair really sits where the tool will fire.
/// </summary>
public abstract partial class ToolMode
{
	/// <summary>
	/// How quickly the view closes on the snapped point, per second. High enough to feel like a magnet, low
	/// enough that a jump to the next cell is a short glide rather than a cut.
	/// </summary>
	const float SnapAimSpeed = 25f;

	/// <summary>
	/// The hidden aim while snap is held, driven by the mouse. Null when not snapping.
	/// </summary>
	Angles? _snapAim;

	/// <summary>
	/// The ray the snap grid follows: the hidden aim while snapping, otherwise where the tool points.
	/// </summary>
	protected internal Ray SnapAimRay => _snapAim is { } aim && !InspectCursor.IsOpen
		? new Ray( Player.EyeTransform.Position, aim.Forward )
		: AimRay;

	/// <summary>
	/// Runs from the toolgun's camera hook with this frame's look delta. While snapping, the delta moves the
	/// hidden aim instead, and the view is steered onto the snapped point (or the hidden aim when nothing snaps).
	/// </summary>
	internal void SnapAimCameraMove( Player player, ref Angles delta )
	{
		var controller = player?.Controller;
		if ( !controller.IsValid() || IsProxy || InspectCursor.IsOpen || !UseSnapGrid || AbsorbMouseInput || !Input.Down( "snap" ) )
		{
			_snapAim = null;
			return;
		}

		var current = controller.EyeAngles;
		var aim = (_snapAim ?? current) + delta;
		aim.pitch = aim.pitch.Clamp( -89f, 89f );
		_snapAim = aim;

		var target = _snapSelection.IsValid()
			? Rotation.LookAt( _snapSelection.WorldPosition() - player.EyeTransform.Position ).Angles()
			: aim;

		var remaining = (target - current).Normal;
		delta = remaining * MathF.Min( 1f, Time.Delta * SnapAimSpeed );
	}
}
