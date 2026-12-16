/// <summary>
/// bongo.game: one barrier arm (<see cref="BarrierGates"/>). Host: lifts it while a member of its jobs is within
/// <see cref="Radius"/> (on foot or driving), and lowers it once none has been near for <see cref="HoldOpen"/> seconds
/// and nothing is standing under it. Every peer: swings the arm to match <see cref="IsOpen"/> (the transform isn't
/// streamed, so each peer's collider is where its picture is) and hides the map's own static copy.
///
/// The swing: the arm's long axis is the longer side of its model's bounds; it pivots about the model's origin when
/// that is at one end of the arm (Rockford's pdarm: origin on the post), else about the end nearer the origin; it
/// turns about the level axis across the arm, whichever way lifts the far end. All of that is worked out from the
/// model on each peer and logged once on the host (<see cref="Describe"/>).
/// </summary>
public sealed class BarrierGate : Component
{
	[Property, Sync( SyncFlags.FromHost )] public string GateName { get; set; }

	/// <summary>The map prop this replaced: its model file name and position, for clients to hide their copy.</summary>
	[Property, Sync( SyncFlags.FromHost )] public string SourceModel { get; set; }
	[Property, Sync( SyncFlags.FromHost )] public Vector3 SourcePosition { get; set; }

	/// <summary>The lowered arm's transform (the map prop's).</summary>
	[Property, Sync( SyncFlags.FromHost )] public Vector3 ClosedPosition { get; set; }
	[Property, Sync( SyncFlags.FromHost )] public Rotation ClosedRotation { get; set; } = Rotation.Identity;

	[Property, Sync( SyncFlags.FromHost )] public DoorAccess Access { get; set; } = DoorAccess.Jobs;
	[Property, Sync( SyncFlags.FromHost )] public string AllowedJobs { get; set; }
	[Property, Sync( SyncFlags.FromHost )] public float Radius { get; set; } = 500f;

	[Sync( SyncFlags.FromHost )] public bool IsOpen { get; set; }

	/// <summary>How far the arm lifts, in degrees.</summary>
	public const float OpenAngle = 82f;

	/// <summary>Seconds to lift or lower all the way.</summary>
	public const float SwingTime = 1.4f;

	/// <summary>Seconds the arm stays up after the last member has left.</summary>
	public const float HoldOpen = 2f;

	/// <summary>How far above or below the arm a member still counts as near.</summary>
	const float NearHeight = 220f;

	const float CheckInterval = 0.2f;

	float _open;
	float _applied = -1f;
	bool _motorRunning;
	SoundHandle _motorSound;
	const float MotorFade = 0.25f;
	bool _hidden;
	int _hideTries;
	RealTimeSince _sinceHideTry = 99f;
	RealTimeSince _sinceCheck;
	RealTimeSince _sinceMemberNear = 99f;

	// the swing, from the model (every peer works it out the same)
	bool _geometry;
	Vector3 _pivot;
	Vector3 _axis;
	Vector3 _centre;
	BBox _closedBounds;
	float _length;
	bool _pivotAtOrigin;

	protected override void OnStart()
	{
		BuildGeometry();
	}

	/// <summary>Works out the pivot, the axis and the lowered arm's middle from the model's bounds.</summary>
	void BuildGeometry()
	{
		var model = GetComponent<ModelRenderer>()?.Model;
		if ( model is null || model.IsError ) return;

		var closed = new Transform( ClosedPosition, ClosedRotation );
		var bounds = model.Bounds;
		var alongY = bounds.Size.y >= bounds.Size.x;

		var lo = alongY ? bounds.Mins.y : bounds.Mins.x;
		var hi = alongY ? bounds.Maxs.y : bounds.Maxs.x;
		_length = hi - lo;
		if ( _length < 1f ) return;

		var centre = bounds.Center;

		// pivot: the origin when it's at one end of the arm (on the hinge), else the end nearer it
		_pivotAtOrigin = MathF.Abs( lo ) <= _length * 0.25f || MathF.Abs( hi ) <= _length * 0.25f;
		var pivotAlong = _pivotAtOrigin ? 0f : (MathF.Abs( lo ) <= MathF.Abs( hi ) ? lo : hi);
		var farAlong = MathF.Abs( lo - pivotAlong ) > MathF.Abs( hi - pivotAlong ) ? lo : hi;

		var pivotLocal = _pivotAtOrigin ? Vector3.Zero : (alongY ? new Vector3( centre.x, pivotAlong, centre.z ) : new Vector3( pivotAlong, centre.y, centre.z ));
		var farLocal = alongY ? new Vector3( centre.x, farAlong, centre.z ) : new Vector3( farAlong, centre.y, centre.z );

		_pivot = closed.PointToWorld( pivotLocal );
		_axis = ClosedRotation * (alongY ? Vector3.Forward : Vector3.Left);

		// whichever way round lifts the far end
		var far = closed.PointToWorld( farLocal );
		var lifted = _pivot + Rotation.FromAxis( _axis, OpenAngle ) * (far - _pivot);
		if ( lifted.z < far.z ) _axis = -_axis;

		_centre = closed.PointToWorld( centre );
		_closedBounds = bounds.Transform( closed );
		_geometry = true;
	}

	/// <summary>For the log: what the swing was worked out to be.</summary>
	public string Describe()
	{
		if ( !_geometry ) BuildGeometry();
		if ( !_geometry ) return "no model bounds yet";

		return $"arm {_length:0} long, pivot {_pivot:0} ({(_pivotAtOrigin ? "model origin" : "arm end")}), axis {_axis:0.00}, middle {_centre:0}, opens for {(Access == DoorAccess.Jobs ? AllowedJobs : Access.ToString())} within {Radius:0}";
	}

	Transform TransformAt( float open )
	{
		var closed = new Transform( ClosedPosition, ClosedRotation );
		if ( !_geometry || open <= 0f ) return closed;

		// ease in and out
		var eased = open * open * (3f - 2f * open);
		var turn = Rotation.FromAxis( _axis, OpenAngle * eased );
		return new Transform( _pivot + turn * (ClosedPosition - _pivot), turn * ClosedRotation );
	}

	protected override void OnFixedUpdate()
	{
		if ( !_geometry )
		{
			BuildGeometry();
			if ( !_geometry ) return;
		}

		HideSource();

		if ( Networking.IsHost ) UpdateHost();

		var target = IsOpen ? 1f : 0f;
		UpdateMotorSound( MathF.Abs( _open - target ) > 0.0001f );
		_open = _open.Approach( target, Time.Delta / SwingTime );

		if ( MathF.Abs( _open - _applied ) < 0.0001f ) return;

		_applied = _open;
		WorldTransform = TransformAt( _open );
	}

	// ---- every peer but a dedicated server: the motor's whirr while the arm moves ----

	/// <summary>
	/// A little motor whirr while the arm rises or falls (2026-12-13), started when it starts moving and faded
	/// when it stops, at the post. Silent, as before, until bongo/sounds/barrier_motor's file is in (BongoSounds).
	/// </summary>
	void UpdateMotorSound( bool moving )
	{
		if ( Application.IsDedicatedServer || moving == _motorRunning ) return;
		_motorRunning = moving;

		if ( moving )
		{
			var sound = BongoSounds.Get( BongoSounds.BarrierMotor );
			if ( sound is not null ) _motorSound = Sound.Play( sound, _pivot );
			return;
		}

		if ( _motorSound.IsValid() && !_motorSound.IsStopped ) _motorSound.Stop( MotorFade );
		_motorSound = null;
	}

	protected override void OnDestroy()
	{
		if ( _motorSound.IsValid() && !_motorSound.IsStopped ) _motorSound.Stop( MotorFade );
	}

	// ---- host: who's near ----

	void UpdateHost()
	{
		if ( _sinceCheck < CheckInterval ) return;
		_sinceCheck = 0;

		if ( MemberNear() ) _sinceMemberNear = 0;

		if ( _sinceMemberNear < HoldOpen )
		{
			IsOpen = true;
			return;
		}

		// never drop it onto a car or a person
		if ( IsOpen && !SomethingUnder() )
			IsOpen = false;
	}

	public bool CanOpen( Player player )
	{
		if ( !player.IsValid() || player.Health <= 0 ) return false;

		return Access switch
		{
			DoorAccess.Public or DoorAccess.Purchasable or DoorAccess.Shop => true,
			DoorAccess.Government => player.IsGovernment,
			_ => RoleplayDoor.IsJobMember( player, AllowedJobs ),
		};
	}

	bool MemberNear()
	{
		foreach ( var player in Scene.GetAllComponents<Player>() )
		{
			if ( !CanOpen( player ) ) continue;

			// a seated player rides along with the car, so this covers driving up too
			var delta = player.WorldPosition - _centre;
			if ( MathF.Abs( delta.z ) > NearHeight ) continue;
			if ( delta.WithZ( 0 ).Length <= Radius ) return true;
		}

		return false;
	}

	/// <summary>A car, a person or a loose prop in the lowered arm's space.</summary>
	bool SomethingUnder()
	{
		var space = new BBox( _closedBounds.Mins - new Vector3( 16f, 16f, 60f ), _closedBounds.Maxs + new Vector3( 16f, 16f, 24f ) );

		foreach ( var go in Scene.FindInPhysics( space ) )
		{
			if ( !go.IsValid() || go.Tags.Has( "trigger" ) ) continue;
			if ( go.Root == GameObject.Root ) continue;

			var root = go.Root;
			if ( root.GetComponent<Player>() is not null || root.GetComponent<Rigidbody>() is not null
				|| root.GetComponent<FourWheelVehicle>() is not null || root.GetComponentInChildren<Sandbox.Npcs.BaseNpc>() is not null )
				return true;
		}

		return false;
	}

	// ---- every peer: hide the map's copy ----

	/// <summary>
	/// Every second until the map's copy is found and hidden (a client may not have the map streamed in yet), then
	/// every 10 s in case the map is loaded again (the editor's map switch) and the copy is back.
	/// </summary>
	void HideSource()
	{
		if ( _sinceHideTry < (_hidden ? 10f : 1f) ) return;
		if ( !_hidden && _hideTries > 120 ) return;
		_sinceHideTry = 0;
		_hideTries++;

		if ( string.IsNullOrWhiteSpace( SourceModel ) ) return;

		var source = BarrierGates.FindSource( Scene, SourceModel, SourcePosition, 8f );
		if ( source is null )
		{
			// the host hid its own when it built this
			if ( Networking.IsHost ) _hidden = true;
			return;
		}

		source.GameObject.Enabled = false;
		_hidden = true;
	}
}
