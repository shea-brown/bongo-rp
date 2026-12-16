/// <summary>
/// What the Precision tool does with a click.
/// </summary>
public enum PrecisionMode
{
	/// <summary>Pick a point on one prop, then one on another; the second moves flush against the first.</summary>
	[Title( "#tool.option.precision.align" )]
	Align,

	/// <summary>Move the prop under the crosshair a set distance along an axis.</summary>
	[Title( "#tool.option.precision.push" )]
	Push,

	/// <summary>Turn a prop by dragging rings around it, or by a set angle about an axis.</summary>
	[Title( "#tool.option.precision.rotate" )]
	Rotate
}

/// <summary>
/// The axis a push or rotation works along.
/// </summary>
public enum PrecisionAxis
{
	/// <summary>The normal of the face under the crosshair.</summary>
	[Title( "#tool.option.axis.normal" )]
	Normal,
	[Title( "#tool.option.axis.x" )]
	X,
	[Title( "#tool.option.axis.y" )]
	Y,
	[Title( "#tool.option.axis.z" )]
	Z
}

/// <summary>
/// The angle a rotation turns by, and the step a dragged ring snaps to.
/// </summary>
public enum PrecisionAngle
{
	[Title( "#tool.option.angle.15" )]
	Deg15,
	[Title( "#tool.option.angle.45" )]
	Deg45,
	[Title( "#tool.option.angle.90" )]
	Deg90,
	[Title( "#tool.option.angle.custom" )]
	Custom
}

/// <summary>
/// The point a rotation turns about.
/// </summary>
public enum PrecisionPivot
{
	[Title( "#tool.option.pivot.center" )]
	MassCenter,
	[Title( "#tool.option.pivot.origin" )]
	Origin,
	[Title( "#tool.option.pivot.point" )]
	Point
}

/// <summary>
/// bongo.game: the toolgun's answer to GMod's Precision Tool. Align lines a prop up flush against another by two
/// picked points, Push moves a prop a set distance along an axis, Rotate puts the editor's red, green and blue
/// rings on a prop to drag it round, with Alt snapping to the set angle, and turns it by that angle on demand.
/// Every action leaves the prop frozen; Align can weld instead. The rings are drawn and hit-tested here: the
/// engine's Gizmo.Instance takes no cursor from game code, and Gizmo.Control.Rotate is editor-only.
/// </summary>
[Icon( "straighten" )]
[Title( "#tool.name.precision" )]
[ClassName( "precision" )]
[Group( "#tool.group.building" )]
public sealed class PrecisionTool : ToolMode
{
	[Property, Sync, Title( "#tool.setting.mode" ), Order( 0 )]
	public PrecisionMode Mode { get; set; } = PrecisionMode.Align;

	/// <summary>
	/// Gap left between the two faces, in units. Negative sinks the moved prop into the first one.
	/// </summary>
	[Range( -64f, 64f ), Step( 0.25f ), ShowIf( nameof( Mode ), PrecisionMode.Align )]
	[Property, Sync, Title( "#tool.setting.offset" ), Description( "#tool.setting.precision_offset.description" ), Order( 10 )]
	public float Offset { get; set; } = 0f;

	/// <summary>
	/// Whether the weld from secondary fire is rigid, as on the Weld tool.
	/// </summary>
	[ShowIf( nameof( Mode ), PrecisionMode.Align )]
	[Property, Sync, Title( "#tool.setting.rigid" ), Order( 11 )]
	public bool Rigid { get; set; } = false;

	/// <summary>
	/// The axis to push along, or to turn about when no ring is under the crosshair: the clicked face's
	/// normal, or one of the prop's own axes.
	/// </summary>
	[ShowIf( nameof( Mode ), PrecisionMode.Push ), ShowIf( nameof( Mode ), PrecisionMode.Rotate )]
	[Property, Sync, Title( "#tool.setting.axis" ), Description( "#tool.setting.precision_axis.description" ), Order( 20 )]
	public PrecisionAxis Axis { get; set; } = PrecisionAxis.Normal;

	/// <summary>
	/// Use the world's X, Y and Z instead of the prop's own, for the axes and the rings.
	/// </summary>
	[ShowIf( nameof( Mode ), PrecisionMode.Push ), ShowIf( nameof( Mode ), PrecisionMode.Rotate )]
	[Property, Sync, Title( "#tool.setting.world_axes" ), Order( 21 )]
	public bool WorldAxes { get; set; } = false;

	/// <summary>
	/// How far a push moves the prop, in units.
	/// </summary>
	[Range( 0.25f, 256f ), Step( 0.25f ), ShowIf( nameof( Mode ), PrecisionMode.Push )]
	[Property, Sync, Title( "#tool.setting.distance" ), Order( 30 )]
	public float Distance { get; set; } = 8f;

	/// <summary>
	/// How far a turn goes, and the step a dragged ring snaps to with Alt held.
	/// </summary>
	[ShowIf( nameof( Mode ), PrecisionMode.Rotate )]
	[Property, Sync, Title( "#tool.setting.angle" ), Order( 40 )]
	public PrecisionAngle AnglePreset { get; set; } = PrecisionAngle.Deg15;

	/// <summary>
	/// The angle when the preset is Custom, in degrees.
	/// </summary>
	[Range( 1f, 180f ), Step( 1f ), ShowIf( nameof( AnglePreset ), PrecisionAngle.Custom )]
	[Property, Sync, Title( "#tool.setting.custom_angle" ), Order( 41 )]
	public float CustomAngle { get; set; } = 22.5f;

	/// <summary>
	/// After a set turn, round the prop's heading about the axis to the nearest multiple of the angle, so a
	/// skewed prop squares up on the first press.
	/// </summary>
	[ShowIf( nameof( Mode ), PrecisionMode.Rotate )]
	[Property, Sync, Title( "#tool.setting.snap_angle" ), Description( "#tool.setting.precision_snap_angle.description" ), Order( 42 )]
	public bool SnapAngle { get; set; } = false;

	/// <summary>
	/// The point the prop turns about, where the rings sit.
	/// </summary>
	[ShowIf( nameof( Mode ), PrecisionMode.Rotate )]
	[Property, Sync, Title( "#tool.setting.pivot" ), Order( 43 )]
	public PrecisionPivot Pivot { get; set; } = PrecisionPivot.MassCenter;

	/// <summary>
	/// The angle a rotation turns by, from the preset or the custom value.
	/// </summary>
	public float StepAngle => AnglePreset switch
	{
		PrecisionAngle.Deg15 => 15f,
		PrecisionAngle.Deg45 => 45f,
		PrecisionAngle.Deg90 => 90f,
		_ => CustomAngle
	};

	/// <summary>
	/// Align: the first pick, on the prop that stays put. Default until the player picks one.
	/// </summary>
	SelectionPoint _anchor;

	/// <summary>
	/// Rotate: the prop the rings are on, with the point it was selected by (the Clicked Point pivot).
	/// </summary>
	SelectionPoint _selected;
	float _ringRadius;

	/// <summary>
	/// The ring under the crosshair, and the one being dragged: 0 X (red), 1 Y (green), 2 Z (blue), -1 none.
	/// </summary>
	int _hoverRing = -1;
	int _dragRing = -1;

	// A drag: the ring's axis and pivot when it started, the direction of the first hit from the pivot (the
	// zero of the sweep), the last sampled angle, the sweep so far, and the hidden aim the mouse moves.
	Vector3 _dragAxis;
	Vector3 _dragPivot;
	Vector3 _dragZero;
	float _dragLastAngle;
	float _dragSweep;
	Angles _dragAim;

	/// <summary>
	/// Outlines the anchored or selected prop for the owner, on a local object so nothing is networked.
	/// </summary>
	HighlightOutline _outline;

	const int RingSegments = 64;

	bool HasAnchor => _anchor.IsValid();
	bool HasSelection => _selected.IsValid();
	bool Dragging => _dragRing >= 0;

	/// <summary>
	/// The snap grid helps pick points for Align and Push; in Rotate it would only clutter the rings.
	/// </summary>
	public override bool UseSnapGrid => Mode != PrecisionMode.Rotate;

	/// <summary>
	/// A drag in first person keeps the camera still; the mouse moves the hidden aim across the ring instead.
	/// </summary>
	public override bool AbsorbMouseInput => Dragging && !InspectCursor.IsOpen;

	public override string SnapAction => Mode == PrecisionMode.Rotate ? "#tool.hint.precision.snap_angle" : base.SnapAction;

	public override string Description => Mode switch
	{
		PrecisionMode.Push => "#tool.hint.precision.push.description",
		PrecisionMode.Rotate => "#tool.hint.precision.rotate.description",
		_ => HasAnchor ? "#tool.hint.precision.stage1" : "#tool.hint.precision.stage0"
	};

	protected override void OnStart()
	{
		base.OnStart();

		RegisterAction( ToolInput.Primary, PrimaryHint, OnPrimary );
		RegisterAction( ToolInput.Secondary, SecondaryHint, OnSecondary );
		RegisterAction( ToolInput.Reload, ReloadHint, OnReload );
	}

	string PrimaryHint() => Mode switch
	{
		PrecisionMode.Push => "#tool.hint.precision.push",
		PrecisionMode.Rotate => Dragging ? "#tool.hint.precision.release"
			: _hoverRing >= 0 ? "#tool.hint.precision.drag"
			: "#tool.hint.precision.select",
		_ => HasAnchor ? "#tool.hint.precision.align" : "#tool.hint.precision.source"
	};

	string SecondaryHint() => Mode switch
	{
		PrecisionMode.Push => "#tool.hint.precision.pull",
		PrecisionMode.Rotate => Dragging ? null : "#tool.hint.precision.turn",
		_ => HasAnchor ? "#tool.hint.precision.weld" : null
	};

	string ReloadHint() => Mode switch
	{
		PrecisionMode.Push => "#tool.hint.precision.axis",
		PrecisionMode.Rotate => Dragging ? null : "#tool.hint.precision.turn_back",
		_ => HasAnchor ? "#tool.hint.precision.clear" : null
	};

	protected override void OnDisabled()
	{
		base.OnDisabled();

		ClearAnchor();
		ClearSelection();

		if ( _outline.IsValid() ) _outline.GameObject.Destroy();
		_outline = null;
	}

	public override void OnControl()
	{
		base.OnControl();

		if ( Mode != PrecisionMode.Align ) ClearAnchor();
		if ( Mode != PrecisionMode.Rotate ) ClearSelection();

		var select = Dragging ? default : TraceSelect();

		switch ( Mode )
		{
			case PrecisionMode.Align:
				ControlAlign( select );
				break;

			case PrecisionMode.Push:
				ControlPush( select );
				break;

			default:
				ControlRotate( select );
				break;
		}
	}

	void ControlAlign( SelectionPoint select )
	{
		IsValidState = select.IsValid() && (!HasAnchor || CanAlign( _anchor, select ));

		if ( !HasAnchor )
		{
			_outline?.Hide();
			return;
		}

		var point = _anchor.WorldTransform();
		DebugOverlay.Line( point.Position, point.Position + point.Forward * 8f, Color.White );
		DebugOverlay.Sphere( new Sphere( point.Position, 1f ), Color.White );

		// The map gets the marker only: outlining it would outline the whole level.
		ShowOutline( _anchor.IsWorld ? null : MovingRoot( _anchor ) );

		if ( IsValidState )
			DrawGhost( MovingRoot( select ), GetPlacement( _anchor, select, Offset ) );
	}

	void ControlPush( SelectionPoint select )
	{
		_outline?.Hide();

		IsValidState = CanMove( select );
		if ( !IsValidState ) return;

		var root = MovingRoot( select );
		var axis = AxisDirection( root, select, Axis, WorldAxes );
		var point = select.WorldPosition();

		DebugOverlay.Line( point - axis * 24f, point + axis * 24f, AxisColor( Axis ) );
		DebugOverlay.Sphere( new Sphere( point, 1f ), AxisColor( Axis ) );
		DrawGhost( root, Pushed( root, select, Axis, WorldAxes, Distance ) );
	}

	void ControlRotate( SelectionPoint select )
	{
		if ( Dragging )
		{
			UpdateDrag();
			return;
		}

		_hoverRing = HasSelection ? HitRing( AimRay ) : -1;
		IsValidState = _hoverRing >= 0 || CanMove( select );

		if ( !HasSelection )
		{
			_outline?.Hide();
			return;
		}

		ShowOutline( SelectedRoot );
		DrawRings();
	}

	// ---------------------------------------------------------------------------
	// Actions

	void OnPrimary()
	{
		switch ( Mode )
		{
			case PrecisionMode.Push:
				Nudge( 1f );
				break;

			case PrecisionMode.Rotate:
				if ( HasSelection && _hoverRing >= 0 )
				{
					StartDrag( _hoverRing );
					return;
				}

				var select = TraceSelect();
				if ( CanMove( select ) )
					Select( select );
				else
					ClearSelection();
				break;

			default:
				OnPick( weld: false );
				break;
		}
	}

	void OnSecondary()
	{
		switch ( Mode )
		{
			case PrecisionMode.Push: Nudge( -1f ); break;
			case PrecisionMode.Rotate: Turn( 1f ); break;
			default: OnPick( weld: true ); break;
		}
	}

	void OnReload()
	{
		switch ( Mode )
		{
			case PrecisionMode.Push:
				Axis = Axis switch
				{
					PrecisionAxis.Normal => PrecisionAxis.X,
					PrecisionAxis.X => PrecisionAxis.Y,
					PrecisionAxis.Y => PrecisionAxis.Z,
					_ => PrecisionAxis.Normal
				};
				break;

			case PrecisionMode.Rotate:
				Turn( -1f );
				break;

			default:
				ClearAnchor();
				break;
		}
	}

	/// <summary>
	/// Align: the first press picks the anchor, the second moves the prop under the crosshair onto it,
	/// frozen (primary) or welded (secondary).
	/// </summary>
	void OnPick( bool weld )
	{
		var select = TraceSelect();
		if ( !select.IsValid() ) return;

		if ( !HasAnchor )
		{
			_anchor = select;
			ShootEffects( select );
			return;
		}

		if ( !CanAlign( _anchor, select ) ) return;

		Align( _anchor, select, Offset, weld, Rigid );
		ShootEffects( select );
		ClearAnchor();
	}

	void Nudge( float direction )
	{
		var select = TraceSelect();
		if ( !CanMove( select ) ) return;

		Push( select, Axis, WorldAxes, Distance * direction );
		ShootEffects( select );
	}

	/// <summary>
	/// A set turn: about the hovered ring's axis, else the Axis setting; of the selected prop, else the one
	/// under the crosshair.
	/// </summary>
	void Turn( float direction )
	{
		if ( Dragging ) return;

		var target = HasSelection ? _selected : TraceSelect();
		if ( !CanMove( target ) ) return;

		var axis = _hoverRing switch
		{
			0 => PrecisionAxis.X,
			1 => PrecisionAxis.Y,
			2 => PrecisionAxis.Z,
			_ => Axis
		};

		Spin( target, axis, WorldAxes, StepAngle * direction, SnapAngle, StepAngle, Pivot );
		ShootEffects( target );
	}

	void ClearAnchor()
	{
		_anchor = default;
	}

	void Select( SelectionPoint select )
	{
		_selected = select;
		_hoverRing = -1;

		// Rings a little outside the prop. GetBounds is slow, so only here.
		var bounds = SelectedRoot.GetBounds();
		_ringRadius = MathF.Max( 12f, bounds.Size.Length * 0.4f );

		ShootEffects( select );
	}

	void ClearSelection()
	{
		_selected = default;
		_hoverRing = -1;
		_dragRing = -1;
	}

	// ---------------------------------------------------------------------------
	// Rings

	GameObject SelectedRoot => MovingRoot( _selected );

	Vector3 RingAxis( int ring )
	{
		var local = ring switch
		{
			0 => Vector3.Forward,
			1 => Vector3.Left,
			_ => Vector3.Up
		};

		return WorldAxes ? local : SelectedRoot.WorldRotation * local;
	}

	Vector3 RingPivot => PivotPoint( SelectedRoot, _selected, Pivot );

	static Color RingColor( int ring, bool lit ) => ring switch
	{
		0 => lit ? new Color( 1f, 0.45f, 0.45f ) : Color.Red,
		1 => lit ? new Color( 0.45f, 1f, 0.45f ) : Color.Green,
		_ => lit ? new Color( 0.5f, 0.6f, 1f ) : new Color( 0.2f, 0.4f, 1f )
	};

	/// <summary>
	/// The point on the ring about <paramref name="axis"/> at <paramref name="degrees"/> from <paramref name="zero"/>.
	/// </summary>
	static Vector3 OnRing( Vector3 pivot, Vector3 axis, Vector3 zero, float radius, float degrees )
	{
		return pivot + Rotation.FromAxis( axis, degrees ) * zero * radius;
	}

	/// <summary>
	/// The ring nearest the ray, within a tenth of the radius, or -1. Measured as the ray's distance to points
	/// along each ring, which stays well behaved when a ring is seen edge on.
	/// </summary>
	int HitRing( Ray ray )
	{
		var pivot = RingPivot;
		var tolerance = MathF.Max( 2f, _ringRadius * 0.1f );
		var best = -1;
		var bestDistance = float.MaxValue;

		for ( var ring = 0; ring < 3; ring++ )
		{
			var axis = RingAxis( ring );
			var zero = ProjectAcross( MostPerpendicular( axis, Rotation.Identity ), axis );

			for ( var i = 0; i < RingSegments; i++ )
			{
				var point = OnRing( pivot, axis, zero, _ringRadius, 360f * i / RingSegments );
				var toPoint = point - ray.Position;
				var along = Vector3.Dot( toPoint, ray.Forward );
				if ( along <= 0f ) continue;

				var distance = (toPoint - ray.Forward * along).Length;
				if ( distance < bestDistance )
				{
					bestDistance = distance;
					best = ring;
				}
			}
		}

		return bestDistance <= tolerance ? best : -1;
	}

	void DrawRings()
	{
		var pivot = RingPivot;

		for ( var ring = 0; ring < 3; ring++ )
		{
			var lit = ring == _hoverRing || ring == _dragRing;
			DrawRing( pivot, RingAxis( ring ), _ringRadius, RingColor( ring, lit ) );
			if ( lit )
			{
				DrawRing( pivot, RingAxis( ring ), _ringRadius + 0.6f, RingColor( ring, lit ) );
				DrawRing( pivot, RingAxis( ring ), _ringRadius - 0.6f, RingColor( ring, lit ) );
			}
		}

		DebugOverlay.Sphere( new Sphere( pivot, 1f ), Color.White );
	}

	void DrawRing( Vector3 pivot, Vector3 axis, float radius, Color color )
	{
		var zero = ProjectAcross( MostPerpendicular( axis, Rotation.Identity ), axis );
		var points = new Vector3[RingSegments + 1];
		for ( var i = 0; i <= RingSegments; i++ )
			points[i] = OnRing( pivot, axis, zero, radius, 360f * i / RingSegments );

		DebugOverlay.Line( points, color );
	}

	// ---------------------------------------------------------------------------
	// Dragging a ring

	/// <summary>
	/// Where the player is pointing during a drag: the real cursor in the context menu, otherwise the hidden
	/// aim the mouse moves while the camera holds still.
	/// </summary>
	Ray DragRay => InspectCursor.IsOpen ? InspectCursor.Ray : new Ray( Player.EyeTransform.Position, _dragAim.Forward );

	/// <summary>
	/// The sweep as shown and applied: snapped to the angle step while snap is held.
	/// </summary>
	float ShownSweep => Input.Down( "snap" ) ? MathF.Round( _dragSweep / StepAngle ) * StepAngle : _dragSweep;

	void StartDrag( int ring )
	{
		_dragAxis = RingAxis( ring );
		_dragPivot = RingPivot;
		_dragAim = Player.Controller.IsValid() ? Player.Controller.EyeAngles : Player.EyeTransform.Rotation.Angles();

		// The first hit on the ring's plane is the zero of the sweep.
		if ( !new Plane( _dragPivot, _dragAxis ).TryTrace( DragRay, out var hit, twosided: true, maxDistance: ToolTraceDistance ) )
			return;

		var zero = ProjectAcross( hit - _dragPivot, _dragAxis );
		if ( zero.IsNearlyZero() ) return;

		_dragZero = zero;
		_dragLastAngle = 0f;
		_dragSweep = 0f;
		_dragRing = ring;
	}

	void UpdateDrag()
	{
		if ( !HasSelection )
		{
			ClearSelection();
			return;
		}

		if ( !InspectCursor.IsOpen )
			_dragAim += Toolgun.ToolLook;

		// Sweep accumulates frame to frame, so a drag can go past a half turn.
		if ( new Plane( _dragPivot, _dragAxis ).TryTrace( DragRay, out var hit, twosided: true, maxDistance: ToolTraceDistance ) )
		{
			var heading = ProjectAcross( hit - _dragPivot, _dragAxis );
			if ( !heading.IsNearlyZero() )
			{
				var angle = SignedAngle( _dragZero, heading, _dragAxis );
				_dragSweep += NormalizeAngle( angle - _dragLastAngle );
				_dragLastAngle = angle;
			}
		}

		var sweep = ShownSweep;
		var root = SelectedRoot;
		var turn = Rotation.FromAxis( _dragAxis, sweep );
		var tx = root.WorldTransform;
		tx.Rotation = turn * tx.Rotation;
		tx.Position = _dragPivot + turn * (tx.Position - _dragPivot);

		ShowOutline( root );
		DrawRings();
		DrawSweep( sweep );
		DrawGhost( root, tx );
		IsValidState = true;

		if ( Input.Down( "attack1" ) ) return;

		// Released: apply the turn.
		if ( MathF.Abs( sweep ) > 0.01f )
			RotateAbout( root, _dragAxis, sweep, _dragPivot );

		ShootEffects( _selected );
		_dragRing = -1;
		_hoverRing = -1;
	}

	/// <summary>
	/// A fan from the zero of the sweep to where it is now, on the dragged ring.
	/// </summary>
	void DrawSweep( float sweep )
	{
		var color = RingColor( _dragRing, true ).WithAlpha( 0.6f );
		var steps = Math.Max( 1, (int)MathF.Ceiling( MathF.Abs( sweep ) / 5f ) );

		for ( var i = 0; i <= steps; i++ )
		{
			var degrees = sweep * i / steps;
			DebugOverlay.Line( _dragPivot, OnRing( _dragPivot, _dragAxis, _dragZero, _ringRadius * 0.9f, degrees ), color );
		}

		DebugOverlay.Line( _dragPivot, OnRing( _dragPivot, _dragAxis, _dragZero, _ringRadius * 1.1f, 0f ), Color.White );
		DebugOverlay.Line( _dragPivot, OnRing( _dragPivot, _dragAxis, _dragZero, _ringRadius * 1.1f, sweep ), Color.White );
	}

	/// <summary>
	/// The angle from <paramref name="from"/> to <paramref name="to"/> about <paramref name="axis"/>, -180 to 180.
	/// </summary>
	static float SignedAngle( Vector3 from, Vector3 to, Vector3 axis )
	{
		return MathF.Atan2( Vector3.Dot( Vector3.Cross( from, to ), axis ), Vector3.Dot( from, to ) ).RadianToDegree();
	}

	static float NormalizeAngle( float degrees )
	{
		degrees %= 360f;
		if ( degrees > 180f ) degrees -= 360f;
		if ( degrees < -180f ) degrees += 360f;
		return degrees;
	}

	// ---------------------------------------------------------------------------
	// Geometry, shared by the preview on the client and the RPCs on the host

	/// <summary>
	/// The object that moves for a pick: the networked root, as the Weld tool moves it.
	/// </summary>
	static GameObject MovingRoot( SelectionPoint point ) => point.GameObject.Network.RootGameObject ?? point.GameObject;

	/// <summary>
	/// The anchor may be anything, the map included; the target must be a prop that is not part of the anchor.
	/// </summary>
	static bool CanAlign( SelectionPoint anchor, SelectionPoint target )
	{
		if ( !anchor.IsValid() || !target.IsValid() ) return false;
		if ( target.IsWorld ) return false;

		return MovingRoot( anchor ) != MovingRoot( target );
	}

	/// <summary>
	/// Push and Rotate act on props only, never the map.
	/// </summary>
	static bool CanMove( SelectionPoint target ) => target.IsValid() && !target.IsWorld;

	/// <summary>
	/// Where the target's root goes so its picked point sits on the anchor's, normals opposed, pushed out
	/// along the anchor's normal by <paramref name="offset"/>. The target face is turned 180° about the
	/// anchor face's up, so a prop set against a wall keeps its up and stays upright. Not
	/// <see cref="ToolMode.GetEasyModePlacement"/>: that applies its flip in the target point's frame, which
	/// only opposes the normals when the point's rotation is pitch alone.
	/// </summary>
	static Transform GetPlacement( SelectionPoint anchor, SelectionPoint target, float offset )
	{
		var moving = MovingRoot( target );
		var face = anchor.WorldTransform();

		var rotation = face.Rotation * Rotation.From( new Angles( 0, 180, 0 ) ) * target.LocalTransform.Rotation.Inverse;
		var position = face.Position + face.Forward * offset - rotation * (target.LocalTransform.Position * moving.WorldScale);

		return new Transform( position, rotation, moving.WorldScale );
	}

	/// <summary>
	/// The world direction of <paramref name="axis"/> for this pick: the clicked face's normal, or an axis of
	/// the prop (or of the world, with <paramref name="worldAxes"/>).
	/// </summary>
	static Vector3 AxisDirection( GameObject root, SelectionPoint point, PrecisionAxis axis, bool worldAxes )
	{
		if ( axis == PrecisionAxis.Normal ) return point.WorldTransform().Forward;

		var local = axis switch
		{
			PrecisionAxis.X => Vector3.Forward,
			PrecisionAxis.Y => Vector3.Left,
			_ => Vector3.Up
		};

		return worldAxes ? local : root.WorldRotation * local;
	}

	static Vector3 PivotPoint( GameObject root, SelectionPoint point, PrecisionPivot pivot )
	{
		switch ( pivot )
		{
			case PrecisionPivot.Point:
				return point.WorldPosition();

			case PrecisionPivot.Origin:
				return root.WorldPosition;

			default:
				// Rigidbody.MassCenter reads as zero whatever the state (checked 2026-11-30); the physics body's is right.
				var body = root.GetComponent<Rigidbody>( true )?.PhysicsBody;
				return body.IsValid() ? body.MassCenter : root.WorldPosition;
		}
	}

	static Transform Pushed( GameObject root, SelectionPoint point, PrecisionAxis axis, bool worldAxes, float distance )
	{
		var tx = root.WorldTransform;
		tx.Position += AxisDirection( root, point, axis, worldAxes ) * distance;
		return tx;
	}

	/// <summary>
	/// The root turned by <paramref name="degrees"/> about the axis through the pivot. With <paramref name="snap"/>,
	/// the prop's heading about that axis is then rounded to a multiple of <paramref name="step"/>, measured
	/// from the world axis nearest the plane of rotation, so a skewed prop squares up.
	/// </summary>
	static Transform Rotated( GameObject root, SelectionPoint point, PrecisionAxis axis, bool worldAxes, float degrees, bool snap, float step, PrecisionPivot pivot )
	{
		var tx = root.WorldTransform;
		var direction = AxisDirection( root, point, axis, worldAxes );
		var center = PivotPoint( root, point, pivot );

		var turn = Rotation.FromAxis( direction, degrees );
		var rotation = turn * tx.Rotation;

		if ( snap && step > 0.01f )
		{
			// The heading: the prop axis most across the rotation axis, against the world axis most across it.
			var reference = ProjectAcross( MostPerpendicular( direction, Rotation.Identity ), direction );
			var heading = ProjectAcross( rotation * MostPerpendicular( direction, rotation.Inverse ), direction );
			var current = SignedAngle( reference, heading, direction );
			var snapped = MathF.Round( current / step ) * step;
			var correction = Rotation.FromAxis( direction, snapped - current );

			turn = correction * turn;
			rotation = correction * rotation;
		}

		tx.Rotation = rotation;
		tx.Position = center + turn * (tx.Position - center);
		return tx;
	}

	/// <summary>
	/// Of the three axes of a frame (pass the inverse of an object's rotation for its local axes, identity for
	/// the world's), the one most perpendicular to <paramref name="direction"/>, as a unit vector in that frame.
	/// </summary>
	static Vector3 MostPerpendicular( Vector3 direction, Rotation frameInverse )
	{
		var local = frameInverse * direction;
		var x = MathF.Abs( local.x );
		var y = MathF.Abs( local.y );
		var z = MathF.Abs( local.z );

		if ( x <= y && x <= z ) return Vector3.Forward;
		if ( y <= z ) return Vector3.Left;
		return Vector3.Up;
	}

	static Vector3 ProjectAcross( Vector3 v, Vector3 direction ) => (v - direction * Vector3.Dot( v, direction )).Normal;

	static Color AxisColor( PrecisionAxis axis ) => axis switch
	{
		PrecisionAxis.X => Color.Red,
		PrecisionAxis.Y => Color.Green,
		PrecisionAxis.Z => Color.Blue,
		_ => Color.White
	};

	// ---------------------------------------------------------------------------
	// Host

	[Rpc.Host( NetFlags.OwnerOnly )]
	void Align( SelectionPoint anchor, SelectionPoint target, float offset, bool weld, bool rigid )
	{
		if ( !CanTarget( anchor ) || !CanTarget( target ) ) return;

		// A weld counts towards the visitor constraint limit and the spawn rate (PropLimits); its input is shared
		// with moves and spins, so it asks here rather than through the tool action event
		if ( weld && !PropLimits.AllowsWeld( Rpc.Caller ) ) return;

		var input = weld ? ToolInput.Secondary : ToolInput.Primary;
		if ( !FireToolAction( input ) ) return;

		if ( !CanAlign( anchor, target ) )
		{
			Log.Warning( "Tried to align an invalid pair" );
			return;
		}

		// Placement is part of this RPC, independent of the client's current input state.
		var moving = MovingRoot( target );
		moving.WorldTransform = GetPlacement( anchor, target, offset );

		var body = Settle( moving );

		if ( weld )
		{
			CreateWeld( anchor, target, rigid );
			CheckContraptionStats( target.GameObject );
		}
		else
		{
			Freeze( moving, body );
		}

		FirePostToolAction( input );
	}

	[Rpc.Host( NetFlags.OwnerOnly )]
	void Push( SelectionPoint target, PrecisionAxis axis, bool worldAxes, float distance )
	{
		if ( !CanTarget( target ) ) return;

		var input = distance >= 0 ? ToolInput.Primary : ToolInput.Secondary;
		if ( !FireToolAction( input ) ) return;
		if ( !CanMove( target ) ) return;

		var moving = MovingRoot( target );
		moving.WorldTransform = Pushed( moving, target, axis, worldAxes, distance );
		Freeze( moving, Settle( moving ) );

		FirePostToolAction( input );
	}

	[Rpc.Host( NetFlags.OwnerOnly )]
	void Spin( SelectionPoint target, PrecisionAxis axis, bool worldAxes, float degrees, bool snap, float step, PrecisionPivot pivot )
	{
		if ( !CanTarget( target ) ) return;

		var input = degrees >= 0 ? ToolInput.Secondary : ToolInput.Reload;
		if ( !FireToolAction( input ) ) return;
		if ( !CanMove( target ) ) return;

		var moving = MovingRoot( target );
		moving.WorldTransform = Rotated( moving, target, axis, worldAxes, degrees, snap, step, pivot );
		Freeze( moving, Settle( moving ) );

		FirePostToolAction( input );
	}

	/// <summary>
	/// A dragged ring, released: turn <paramref name="root"/> by <paramref name="degrees"/> about the axis through the pivot.
	/// </summary>
	[Rpc.Host( NetFlags.OwnerOnly )]
	void RotateAbout( GameObject root, Vector3 axis, float degrees, Vector3 pivot )
	{
		if ( !CanTarget( root ) ) return;
		if ( !FireToolAction( ToolInput.Primary ) ) return;
		if ( !root.IsValid() || IsWorldObject( root ) ) return;

		var turn = Rotation.FromAxis( axis.Normal, degrees );
		var tx = root.WorldTransform;
		tx.Rotation = turn * tx.Rotation;
		tx.Position = pivot + turn * (tx.Position - pivot);
		root.WorldTransform = tx;
		Freeze( root, Settle( root ) );

		FirePostToolAction( ToolInput.Primary );
	}

	/// <summary>
	/// Stop the moved prop dead so it doesn't carry its old velocity into the new place.
	/// </summary>
	static Rigidbody Settle( GameObject moving )
	{
		var body = moving.GetComponent<Rigidbody>( true );
		if ( !body.IsValid() ) return null;

		body.Velocity = Vector3.Zero;
		body.AngularVelocity = Vector3.Zero;
		return body;
	}

	/// <summary>
	/// Freeze the prop where it now is. The physgun's effect plays only when it was free, so repeated nudges
	/// of an already frozen prop stay quiet.
	/// </summary>
	void Freeze( GameObject moving, Rigidbody body )
	{
		if ( !body.IsValid() || !body.MotionEnabled ) return;

		body.MotionEnabled = false;
		PlayFreezeEffect( moving );
	}

	/// <summary>
	/// The physgun's freeze effect on the moved prop, everywhere; the outline flash only for the owner.
	/// </summary>
	[Rpc.Broadcast]
	void PlayFreezeEffect( GameObject target )
	{
		FreezeEffect.Play( target, true, IsProxy ? null : [target] );
	}

	/// <summary>
	/// The same fixed joint the Weld tool makes, between the picked points.
	/// </summary>
	void CreateWeld( SelectionPoint anchor, SelectionPoint target, bool rigid )
	{
		var go1 = new GameObject( false, "weld" );
		go1.Parent = target.GameObject;
		go1.LocalTransform = target.LocalTransform;
		go1.LocalRotation = Rotation.Identity;

		var go2 = new GameObject( false, "weld" );
		go2.Parent = anchor.GameObject;
		go2.LocalTransform = anchor.LocalTransform;
		go2.LocalRotation = Rotation.Identity;

		var cleanup = go1.AddComponent<ConstraintCleanup>();
		cleanup.Attachment = go2;

		var joint = go1.AddComponent<FixedJoint>();
		joint.Attachment = Joint.AttachmentMode.Auto;
		joint.Body = go2;
		joint.EnableCollision = true;
		joint.AngularFrequency = rigid ? 0 : 10;
		joint.LinearFrequency = rigid ? 0 : 10;

		go2.NetworkSpawn();
		go1.NetworkSpawn();

		Track( go1, go2 );

		var undo = Player.Undo.Create();
		undo.Name = "#tool.name.precision";
		undo.Add( go1, go2 );

		Player.PlayerData?.AddStat( "tool.weld.create" );
	}

	// ---------------------------------------------------------------------------
	// Preview and readouts

	/// <summary>
	/// Outline <paramref name="target"/> in the selection style the physgun and inspector use, or nothing.
	/// </summary>
	void ShowOutline( GameObject target )
	{
		if ( IsProxy ) return;

		if ( !target.IsValid() )
		{
			_outline?.Hide();
			return;
		}

		if ( !_outline.IsValid() )
		{
			var host = new GameObject( true, "precision highlight" );
			host.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			_outline = ObjectHighlight.Create( host );
		}

		_outline.Show( ObjectHighlight.GetTarget( target ), HighlightStyle.Selected );
	}

	/// <summary>
	/// A ghost of <paramref name="moving"/>, and whatever is constrained to it, at <paramref name="placement"/>.
	/// The same preview Easy Weld draws.
	/// </summary>
	void DrawGhost( GameObject moving, Transform placement )
	{
		var builder = new LinkedGameObjectBuilder();
		builder.AddConnected( moving );

		foreach ( var obj in builder.Objects )
		{
			var previewTransform = obj == moving
				? placement
				: placement.ToWorld( moving.WorldTransform.ToLocal( obj.WorldTransform ) );

			DebugOverlay.GameObject( obj, transform: previewTransform, color: Color.White.WithAlpha( 0.3f ) );
		}
	}

	ToolStatus? _status;
	(PrecisionMode, int, bool, float, bool, string) _statusKey;

	/// <summary>
	/// Under the hints: the axis and the step in Push and Rotate, and the sweep while a ring is dragged.
	/// </summary>
	public override ToolStatus? Status
	{
		get
		{
			if ( Mode == PrecisionMode.Align ) return null;

			var axis = Mode == PrecisionMode.Rotate && (Dragging || _hoverRing >= 0) ? (Dragging ? _dragRing : _hoverRing) + 1 : -(int)Axis - 1;
			var value = Dragging ? MathF.Round( ShownSweep, 1 ) : Mode == PrecisionMode.Push ? Distance : StepAngle;
			var snapping = Mode == PrecisionMode.Rotate && (Dragging ? Input.Down( "snap" ) : SnapAngle);
			var key = (Mode, axis, WorldAxes, value, snapping, Game.Language.SelectedCode);
			if ( _status is null || key != _statusKey )
			{
				_statusKey = key;

				var axisName = axis > 0 ? (PrecisionAxis)axis : Axis;
				var axisText = LocalizedText.Resolve( TypeLibrary.GetEnumDescription( typeof( PrecisionAxis ) )?.GetEntry( axisName ).Title ?? axisName.ToString() );
				if ( axisName != PrecisionAxis.Normal && WorldAxes )
					axisText += " " + Game.Language.GetPhrase( "tool.status.precision.world" );

				var amount = Mode == PrecisionMode.Push
					? Game.Language.GetPhrase( "tool.status.precision.units", new() { { "distance", value.ToString( "0.##" ) } } )
					: Game.Language.GetPhrase( "tool.status.precision.degrees", new() { { "angle", value.ToString( "0.#" ) } } );

				var hint = Dragging
					? Game.Language.GetPhrase( snapping ? "tool.status.precision.snapping" : "tool.status.precision.dragging" )
					: snapping ? Game.Language.GetPhrase( "tool.status.precision.snapping" ) : null;

				_status = new ToolStatus( axisText, amount, hint );
			}

			return _status;
		}
	}
}
