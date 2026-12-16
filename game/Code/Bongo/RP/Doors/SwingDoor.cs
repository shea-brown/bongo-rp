/// <summary>
/// A hinged door that swings open away from whoever uses it. This is the pre-May-2026 Sandbox door
/// component that DarkRP kept when Facepunch replaced theirs with the engine's Sandbox.Mapping.Door;
/// the engine one has no hook for ownership, so it stays here as our own. A RoleplayDoor on the same
/// object decides who may use it. Ported from sousou63/DarkRP (MIT), originally Facepunch's.
///
/// bongo: with a <see cref="SlideOffset"/> the door slides instead of swinging, for the roll-up
/// garages, cell gates and glass panels that were func_door in Garry's Mod (MapDoors sets it). With
/// <see cref="RollsUp"/> or <see cref="Squash"/> it squashes toward one edge instead (<see cref="Squashed"/>,
/// shared with the elevator doors).
///
/// bongo: "away from the player" is measured on the leaf itself (where its free edge goes for each
/// direction) rather than from the model's facing, so mirrored and rotated leaves agree, and the
/// two leaves of a double door open together, both the same way (2026-12-03: "doors always
/// open away from you, at least when it's a double door"). See <see cref="FindPartner"/>.
/// </summary>
public sealed class SwingDoor : Component, Component.IPressable
{
	/// <summary>X is the time between 0-1 and Y is how far open the door is from 0-1.</summary>
	[Property] public Curve AnimationCurve { get; set; } = new Curve( new Curve.Frame( 0f, 0f ), new Curve.Frame( 1f, 1.0f ) );

	[Property, Group( "Sound" )] public SoundEvent OpenSound { get; set; }
	[Property, Group( "Sound" )] public SoundEvent LockedSound { get; set; }
	[Property, Group( "Sound" )] public SoundEvent OpenFinishedSound { get; set; }
	[Property, Group( "Sound" )] public SoundEvent CloseSound { get; set; }
	[Property, Group( "Sound" )] public SoundEvent CloseFinishedSound { get; set; }

	/// <summary>
	/// bongo: a motor's opening and closing sounds, as .sound paths (<see cref="BongoSounds"/>), for the doors MapDoors
	/// motorises: roll-up garages and sliding fence gates. Each client plays one in place of <see cref="OpenSound"/> /
	/// <see cref="CloseSound"/> when its audio file is in the game, else the old sound, and fades it out as the door
	/// stops, since a motor recording runs longer than the door's move. Read on the host only.
	/// </summary>
	[Property, Group( "Sound" )] public string MotorOpenSound { get; set; }

	/// <inheritdoc cref="MotorOpenSound"/>
	[Property, Group( "Sound" )] public string MotorCloseSound { get; set; }

	/// <summary>How long a motor sound runs on after the door stops, then how long it takes to fade.</summary>
	const float MotorSoundTail = 0.25f;
	const float MotorSoundFade = 0.4f;

	SoundHandle _motorSound;

	/// <summary>Optional pivot point, the origin is used without one.</summary>
	[Property] public GameObject Pivot { get; set; }

	[Property, Range( 0.0f, 90.0f )] public float TargetAngle { get; set; } = 90.0f;

	/// <summary>Seconds to open.</summary>
	[Property] public float OpenTime { get; set; } = 0.5f;

	/// <summary>Open away from the person who uses this door, and together with the other leaf of a double door.</summary>
	[Property] public bool OpenAwayFromPlayer { get; set; } = true;

	/// <summary>
	/// When not zero the door slides by this much, in its own local space, instead of swinging:
	/// up for a roll-up garage door, sideways for a cell gate or a glass panel.
	/// </summary>
	[Property, Sync( SyncFlags.FromHost )] public Vector3 SlideOffset { get; set; }

	public bool Slides => !SlideOffset.IsNearlyZero();

	/// <summary>
	/// A roll-up door: instead of moving, it squashes upward toward <see cref="RollTop"/> (the model's top
	/// edge, in its own space), the way a roller door winds into its drum, so it never pokes through the roof
	/// above (2026-12-03). MapDoors sets it for garage doors.
	/// </summary>
	[Property, Sync( SyncFlags.FromHost )] public bool RollsUp { get; set; }

	/// <summary>The model's top edge in its own space, the line a roll-up door winds toward.</summary>
	[Property, Sync( SyncFlags.FromHost )] public float RollTop { get; set; }

	/// <summary>How much of a squashed door's size is left showing when open (a roll-up's drum).</summary>
	public const float RolledFraction = 0.07f;

	/// <summary>A local axis a door squashes along when it opens. <see cref="RollsUp"/> is Z toward the top.</summary>
	public enum SquashAxis
	{
		None,
		X,
		Y,
		Z,
	}

	/// <summary>
	/// The general form of <see cref="RollsUp"/>: squash along this local axis toward <see cref="SquashEdge"/>
	/// instead of moving. The elevator doors squash sideways toward their outer edge (ElevatorDoor), so they
	/// never poke through the shaft walls. RollsUp, when set, wins: it is Z toward <see cref="RollTop"/>.
	/// </summary>
	[Property, Sync( SyncFlags.FromHost )] public SquashAxis Squash { get; set; }

	/// <summary>The edge that stays put, as a coordinate on <see cref="Squash"/>'s axis in the model's own space (a bound's min or max).</summary>
	[Property, Sync( SyncFlags.FromHost )] public float SquashEdge { get; set; }

	/// <summary>
	/// <paramref name="closed"/> squashed by <paramref name="amount"/> (0 closed, 1 fully open) along a local
	/// axis toward <paramref name="edge"/>: a point at coordinate c on that axis goes to edge + (c - edge) * k,
	/// with k shrinking to <see cref="RolledFraction"/>, so the edge stays where it is.
	/// </summary>
	public static Transform Squashed( Transform closed, SquashAxis axis, float edge, float amount )
	{
		if ( axis == SquashAxis.None )
			return closed;

		var k = 1f - amount * (1f - RolledFraction);
		var unit = axis switch
		{
			SquashAxis.X => new Vector3( 1f, 0f, 0f ),
			SquashAxis.Y => new Vector3( 0f, 1f, 0f ),
			_ => new Vector3( 0f, 0f, 1f ),
		};

		var axisScale = axis switch
		{
			SquashAxis.X => closed.Scale.x,
			SquashAxis.Y => closed.Scale.y,
			_ => closed.Scale.z,
		};

		var factor = new Vector3( 1f, 1f, 1f ) - unit * (1f - k);
		var shift = closed.Rotation * (unit * (edge * (1f - k) * axisScale));
		return closed.WithScale( closed.Scale * factor ).WithPosition( closed.Position + shift );
	}

	public enum DoorState
	{
		Open,
		Opening,
		Closing,
		Closed
	}

	Transform _startTransform;
	Vector3 _pivotPosition;

	// the closed door in world space, for measuring which way it swings and for finding its partner leaf
	bool _started;
	Transform _closedWorld;
	Vector3 _hingeWorld;

	/// <summary>Swing by minus <see cref="TargetAngle"/>. Chosen by the host, synced so every peer animates the same way.</summary>
	[Sync( SyncFlags.FromHost )] bool ReverseDirection { get; set; }

	[Property, Sync( SyncFlags.FromHost )] public bool IsLocked { get; set; }

	[Sync( SyncFlags.FromHost )] TimeSince LastUse { get; set; }
	[Sync( SyncFlags.FromHost )] DoorState _state { get; set; } = DoorState.Closed;

	[Property, Group( "Events" )] public Action<DoorState> OnStateChanged { get; set; }

	public DoorState State
	{
		get => _state;
		private set
		{
			if ( _state == value )
				return;

			_state = value;
			OnStateChanged?.Invoke( value );

			if ( !Networking.IsHost )
				return;

			if ( value == DoorState.Open && OpenFinishedSound is not null )
				PlaySound( OpenFinishedSound );
			else if ( value == DoorState.Closed && CloseFinishedSound is not null )
				PlaySound( CloseFinishedSound );
		}
	}

	RoleplayDoor Roleplay => GameObject.GetComponent<RoleplayDoor>();

	protected override void OnStart()
	{
		_startTransform = Transform.Local;
		_pivotPosition = Pivot.IsValid() ? Pivot.WorldPosition : _startTransform.Position;

		_closedWorld = WorldTransform;
		_hingeWorld = Pivot.IsValid() ? Pivot.WorldPosition : WorldPosition;
		_started = true;
		_sinceStarted = 0;
	}

	/// <summary>A hinged door, not a sliding, roll-up or squashing one.</summary>
	bool Swings => !Slides && !RollsUp && Squash == SquashAxis.None;

	/// <summary>
	/// The closed leaf in world space: its hinge, its model's centre, and the way the centre first
	/// moves when the door swings by a positive angle. Measured on the leaf, so it holds for any model
	/// facing and for leaves the map mirrored with a negative scale. False without a model, or when
	/// the pivot is in the middle of the leaf.
	/// </summary>
	bool TryGetLeaf( out Vector3 hinge, out Vector3 centre, out Vector3 swing )
	{
		hinge = _hingeWorld;
		centre = default;
		swing = default;

		if ( !_started || !Swings )
			return false;

		var model = GameObject.GetComponent<ModelRenderer>()?.Model;
		if ( model is null )
			return false;

		centre = _closedWorld.PointToWorld( LeafBounds( model ).Center );

		var arm = (centre - hinge).WithZ( 0f );
		if ( arm.Length < 4f )
			return false;

		// the same rotation OnFixedUpdate swings by: a quarter turn of the hinge-to-centre arm
		swing = (Rotation.FromYaw( 90f ) * arm).WithZ( 0f ).Normal;
		return true;
	}

	/// <summary>
	/// The leaf itself in the model's own space: the meshes of its first body part ("Body"), leaving out
	/// handle body parts. Rockford's door02_double carries its handles 7 to 15 units past its own free edge
	/// (DoorLeafHandles), so its whole-model bounds are half as wide again as the leaf and put the centre,
	/// and the free edge measured from it, in the wrong place: its two leaves never paired.
	/// The model's bounds when it has no body parts or meshes to read.
	/// </summary>
	public static BBox LeafBounds( Model model )
	{
		var body = model?.Parts?.All?.FirstOrDefault();
		var meshes = model?.MeshInfo?.Meshes;
		if ( body is null || meshes is null )
			return model?.Bounds ?? default;

		BBox? bounds = null;
		foreach ( var mesh in meshes )
		{
			if ( (mesh.MeshGroupMask & body.Mask) == 0 )
				continue;

			var box = new BBox( mesh.BoundsMin, mesh.BoundsMax );
			bounds = bounds is { } b ? b.AddBBox( box ) : box;
		}

		return bounds ?? model.Bounds;
	}

	/// <summary>The way this leaf's free edge moves as it opens, in world space, or zero when it can't be measured.</summary>
	Vector3 SwingWay => TryGetLeaf( out _, out _, out var swing ) ? (ReverseDirection ? -swing : swing) : Vector3.Zero;

	/// <summary>Host: swing so the free edge moves along <paramref name="way"/>.</summary>
	void SetSwingWay( Vector3 way )
	{
		if ( !way.IsNearlyZero() && TryGetLeaf( out _, out _, out var swing ) )
			ReverseDirection = Vector3.Dot( swing, way ) < 0f;
	}

	/// <summary>Host: swing away from <paramref name="presser"/>; returns the way the free edge moves (zero if unmeasured).</summary>
	Vector3 SwingAwayFrom( GameObject presser )
	{
		if ( TryGetLeaf( out _, out var centre, out var swing ) )
		{
			ReverseDirection = Vector3.Dot( swing, presser.WorldPosition - centre ) > 0f;
			return ReverseDirection ? -swing : swing;
		}

		// no model to measure: the original rule, by the door's facing
		var doorToPlayer = (presser.WorldPosition - _pivotPosition).Normal;
		var doorForward = Transform.Local.Rotation.Forward;
		ReverseDirection = Vector3.Dot( doorToPlayer, doorForward ) > 0;
		return Vector3.Zero;
	}

	/// <summary>How far apart two leaves' free edges (and their heights) may be to count as one double door.</summary>
	const float PairGap = 16f;

	/// <summary>
	/// The other leaf of a double door, or null. Found by the host (<see cref="FindPartner"/>) a moment
	/// after the door starts and synced, so clients can show a pair's price. Both leaves point at each other.
	/// </summary>
	[Sync( SyncFlags.FromHost )] public SwingDoor Partner { get; private set; }

	/// <summary>The partner leaf if it is still there and enabled.</summary>
	public SwingDoor ActivePartner => Partner.IsValid() && Partner.Active ? Partner : null;

	/// <summary>Seconds after start the host looks for a partner leaf, again later in case MapDoors spawned it in a later scan.</summary>
	static readonly float[] PairSearchTimes = { 1f, 5f, 20f };
	RealTimeSince _sinceStarted;
	int _pairSearches;

	/// <summary>Host, every fixed update until paired or out of tries.</summary>
	void PairUp()
	{
		if ( Partner.IsValid() || _pairSearches >= PairSearchTimes.Length || _sinceStarted < PairSearchTimes[_pairSearches] )
			return;

		_pairSearches++;

		if ( FindPartner() is not { } found )
			return;

		Partner = found;
		if ( !found.Partner.IsValid() )
			found.Partner = this;
	}

	/// <summary>
	/// Host: the other leaf of a double door, or null. Two hinged doors pair when their leaves point
	/// at each other from opposite hinges (hinge-to-centre arms within about 25 degrees of opposite),
	/// sit at the same height, and their free edges (hinge plus twice the arm) meet within
	/// <see cref="PairGap"/>.
	/// </summary>
	SwingDoor FindPartner()
	{
		if ( !TryGetLeaf( out var hinge, out var centre, out _ ) )
			return null;

		var arm = (centre - hinge).WithZ( 0f );
		var edge = hinge + arm * 2f;
		var reach = arm.Length * 4f + PairGap;

		SwingDoor best = null;
		var bestGap = PairGap;

		foreach ( var other in Scene.GetAllComponents<SwingDoor>() )
		{
			if ( other == this || !other.IsValid() || !other.Active || !other.OpenAwayFromPlayer )
				continue;

			// cheap cut before touching the other door's model: its hinge must be within two leaf widths
			if ( (other._hingeWorld - hinge).WithZ( 0f ).Length > reach )
				continue;

			if ( other.Partner.IsValid() && other.Partner != this )
				continue;

			if ( !other.TryGetLeaf( out var otherHinge, out var otherCentre, out _ ) )
				continue;

			if ( MathF.Abs( otherCentre.z - centre.z ) > PairGap )
				continue;

			var otherArm = (otherCentre - otherHinge).WithZ( 0f );
			if ( Vector3.Dot( arm.Normal, otherArm.Normal ) > -0.9f )
				continue;

			var gap = (otherHinge + otherArm * 2f - edge).WithZ( 0f ).Length;
			if ( gap < bestGap )
			{
				best = other;
				bestGap = gap;
			}
		}

		return best;
	}

	/// <summary>Host: whether this leaf may open along with its partner for <paramref name="presser"/>, under its own lock and ownership.</summary>
	bool MayFollow( GameObject presser )
	{
		if ( Roleplay is not { } roleplay )
			return !IsLocked;

		var player = presser.IsValid() ? presser.Root.GetComponent<Player>() : null;
		return player.IsValid() ? roleplay.CanUseDoor( player ) : !IsLocked && !roleplay.IsRestricted;
	}

	bool IPressable.CanPress( IPressable.Event e )
	{
		if ( Roleplay is { } roleplay )
			return roleplay.CanPress( e );

		return State is DoorState.Open or DoorState.Closed;
	}

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e )
	{
		if ( Roleplay is { } roleplay )
			return roleplay.GetTooltip( e );

		if ( IsLocked )
			return new IPressable.Tooltip( "Locked", "lock", "" );

		return new IPressable.Tooltip( State == DoorState.Open ? "Close" : "Open", "door_front", "" );
	}

	bool IPressable.Press( IPressable.Event e )
	{
		if ( Roleplay is { } roleplay )
			return roleplay.Press( e );

		Toggle( e.Source.GameObject );
		return true;
	}

	bool IPressable.Pressing( IPressable.Event e ) => Roleplay is not { } roleplay || roleplay.Pressing( e );

	void IPressable.Release( IPressable.Event e ) => Roleplay?.Release( e );

	[Rpc.Host]
	public void Open( GameObject presser ) => OpenFromServer( presser );

	public void OpenFromServer( GameObject presser )
	{
		if ( !Networking.IsHost )
			return;

		if ( State is DoorState.Open or DoorState.Opening )
			return;

		if ( IsLocked )
		{
			if ( LockedSound is not null )
				PlaySound( LockedSound );
			return;
		}

		if ( !OpenAwayFromPlayer )
		{
			StartOpening();
			return;
		}

		// A double door's leaves open the same way: away from the presser, or the way the other leaf
		// already went if it's open. The other leaf follows only if its own lock and owner allow.
		var partner = ActivePartner;
		var partnerOpen = partner.IsValid() && partner.State is DoorState.Open or DoorState.Opening;
		Vector3 way;

		if ( partnerOpen && !partner.SwingWay.IsNearlyZero() )
		{
			way = partner.SwingWay;
			SetSwingWay( way );
		}
		else
		{
			way = presser.IsValid() ? SwingAwayFrom( presser ) : SwingWay;
		}

		StartOpening();

		if ( partner.IsValid() && partner.State == DoorState.Closed && !way.IsNearlyZero() && partner.MayFollow( presser ) )
		{
			partner.SetSwingWay( way );
			partner.StartOpening();
		}
	}

	void StartOpening()
	{
		LastUse = 0;
		State = DoorState.Opening;

		if ( !string.IsNullOrEmpty( MotorOpenSound ) )
			PlayMotorSound( OpenSound, MotorOpenSound, OpenTime );
		else if ( OpenSound is not null )
			PlaySound( OpenSound );
	}

	[Rpc.Host]
	public void Close() => CloseFromServer();

	public void CloseFromServer()
	{
		if ( !StartClosing() )
			return;

		// a double door closes together; closing never needs the other leaf's lock or owner
		if ( OpenAwayFromPlayer && ActivePartner is { } partner )
			partner.StartClosing();
	}

	bool StartClosing()
	{
		if ( !Networking.IsHost )
			return false;

		if ( State is DoorState.Closed or DoorState.Closing )
			return false;

		LastUse = 0;
		State = DoorState.Closing;

		if ( !string.IsNullOrEmpty( MotorCloseSound ) )
			PlayMotorSound( CloseSound, MotorCloseSound, OpenTime );
		else if ( CloseSound is not null )
			PlaySound( CloseSound );

		return true;
	}

	/// <summary>Plain doors toggle from anyone; a RoleplayDoor goes through RoleplayDoor.RequestToggle instead.</summary>
	[Rpc.Host]
	public void Toggle( GameObject presser )
	{
		if ( Roleplay is not null )
			return;

		ToggleFromServer( presser );
	}

	public void ToggleFromServer( GameObject presser )
	{
		if ( !Networking.IsHost )
			return;

		if ( State is DoorState.Closed )
			OpenFromServer( presser );
		else if ( State is DoorState.Open )
			CloseFromServer();
	}

	[Rpc.Broadcast]
	void PlaySound( SoundEvent sound )
	{
		if ( Application.IsDedicatedServer || sound is null )
			return;

		Sound.Play( sound, WorldPosition );
	}

	/// <summary>bongo: the motor's sound if this client has its file (<see cref="BongoSounds"/>), cut as the door stops; else the old one.</summary>
	[Rpc.Broadcast]
	void PlayMotorSound( SoundEvent fallback, string motor, float seconds )
	{
		if ( Application.IsDedicatedServer )
			return;

		var sound = BongoSounds.Get( motor );
		if ( sound is null )
		{
			if ( fallback is not null )
				Sound.Play( fallback, WorldPosition );
			return;
		}

		// turned round mid-move: the new direction's sound takes over
		if ( _motorSound.IsValid() && !_motorSound.IsStopped )
			_motorSound.Stop( 0.1f );

		_motorSound = Sound.Play( sound, WorldPosition );
		if ( _motorSound.IsValid() )
			_ = FadeMotorSoundAsync( _motorSound, seconds + MotorSoundTail );
	}

	static async Task FadeMotorSoundAsync( SoundHandle handle, float seconds )
	{
		await GameTask.DelaySeconds( seconds );

		if ( handle.IsValid() && !handle.IsStopped )
			handle.Stop( MotorSoundFade );
	}

	protected override void OnFixedUpdate()
	{
		if ( Networking.IsHost && OpenAwayFromPlayer )
			PairUp();

		if ( State != DoorState.Opening && State != DoorState.Closing )
			return;

		var time = LastUse.Relative.Remap( 0.0f, OpenTime, 0.0f, 1.0f );
		var curve = AnimationCurve.Evaluate( time );

		if ( State == DoorState.Closing ) curve = 1.0f - curve;

		if ( RollsUp )
		{
			// squash toward the top edge: a point at height z goes to top - (top - z) * k
			Transform.Local = Squashed( _startTransform, SquashAxis.Z, RollTop, curve );
		}
		else if ( Squash != SquashAxis.None )
		{
			Transform.Local = Squashed( _startTransform, Squash, SquashEdge, curve );
		}
		else if ( Slides )
		{
			Transform.Local = _startTransform.WithPosition( _startTransform.Position + _startTransform.Rotation * (SlideOffset * curve) );
		}
		else
		{
			var targetAngle = TargetAngle;
			if ( ReverseDirection ) targetAngle *= -1.0f;

			Transform.Local = _startTransform.RotateAround( _pivotPosition, Rotation.FromYaw( curve * targetAngle ) );
		}

		if ( time < 1f ) return;

		if ( Networking.IsHost )
			State = State == DoorState.Opening ? DoorState.Open : DoorState.Closed;
	}
}
