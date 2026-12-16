/// <summary>
/// On every object ElevatorSystem spawns in place of a map prop (car, doors, buttons): where the
/// static prop was and which model it had, so each client can hide its own static copy.
/// </summary>
public sealed class ElevatorPart : Component
{
	[Property, Sync( SyncFlags.FromHost )] public string ElevatorName { get; set; }

	/// <summary>World position of the static prop this replaces, when it was replaced.</summary>
	[Property, Sync( SyncFlags.FromHost )] public Vector3 SourcePosition { get; set; }

	/// <summary>Model file name of the static prop, without extension.</summary>
	[Property, Sync( SyncFlags.FromHost )] public string SourceModel { get; set; }
}

/// <summary>
/// An elevator door leaf. Players can't open it; it is open while its elevator's doors are open at its
/// stop (or always with them, for a door that rides on the car). Opening squashes the leaf toward its
/// outer edge with SwingDoor's squash (2026-12-03: a sliding leaf would poke through the shaft
/// walls), leaving a sliver like a rolled-up garage door. Animates on every peer from the elevator's
/// synced state, the way SwingDoor animates on every peer.
/// </summary>
public sealed class ElevatorDoor : Component
{
	[Property, Sync( SyncFlags.FromHost )] public string ElevatorName { get; set; }

	/// <summary>The stop whose landing this door is at, or -1 for a door on the car.</summary>
	[Property, Sync( SyncFlags.FromHost )] public int StopIndex { get; set; } = -1;

	/// <summary>The local axis the leaf squashes along: its wide one.</summary>
	[Property, Sync( SyncFlags.FromHost )] public SwingDoor.SquashAxis Squash { get; set; } = SwingDoor.SquashAxis.X;

	/// <summary>The edge that stays put, in the model's own space: the bound's min or max on that axis.</summary>
	[Property, Sync( SyncFlags.FromHost )] public float SquashEdge { get; set; }

	/// <summary>The closed position and scale, in the parent's space (world for a landing door, the car for a car door).</summary>
	[Property, Sync( SyncFlags.FromHost )] public Vector3 ClosedLocalPosition { get; set; }
	[Property, Sync( SyncFlags.FromHost )] public Vector3 ClosedLocalScale { get; set; } = new( 1f, 1f, 1f );

	/// <summary>Seconds to open or close.</summary>
	[Property] public float OpenTime { get; set; } = ElevatorController.DoorSeconds;

	ElevatorController _elevator;
	float _fraction;

	public bool ShouldBeOpen
	{
		get
		{
			if ( !_elevator.IsValid() )
				_elevator = ElevatorController.Find( Scene, ElevatorName );

			return _elevator.IsValid() && _elevator.DoorsOpen && (StopIndex < 0 || StopIndex == _elevator.CurrentStop);
		}
	}

	protected override void OnFixedUpdate()
	{
		var target = ShouldBeOpen ? 1f : 0f;
		if ( _fraction == target )
			return;

		var step = Time.Delta / MathF.Max( OpenTime, 0.05f );
		_fraction = target > _fraction ? MathF.Min( _fraction + step, target ) : MathF.Max( _fraction - step, target );

		// ease in and out
		var eased = _fraction * _fraction * (3f - 2f * _fraction);
		var closed = new Transform( ClosedLocalPosition, GameObject.LocalRotation, ClosedLocalScale );
		GameObject.LocalTransform = SwingDoor.Squashed( closed, Squash, SquashEdge, eased );
	}
}

/// <summary>
/// A call or car button. Outside a car it calls the elevator to its stop (or opens the doors when the
/// car is already there); inside it sends the car to the next stop. Only members of a restricted
/// elevator can use it, except that anyone inside can open the doors to get out.
/// </summary>
public sealed class ElevatorButton : Component, Component.IPressable
{
	const float ReachDistance = 160f;

	[Property, Sync( SyncFlags.FromHost )] public string ElevatorName { get; set; }

	/// <summary>The stop this button is at, or -1 for a button on the car (it is wherever the car is).</summary>
	[Property, Sync( SyncFlags.FromHost )] public int StopIndex { get; set; } = -1;

	/// <summary>Inside the car: sends it on. Outside: calls it.</summary>
	[Property, Sync( SyncFlags.FromHost )] public bool IsInside { get; set; }

	ElevatorController _elevator;

	public ElevatorController Elevator
	{
		get
		{
			if ( !_elevator.IsValid() )
				_elevator = ElevatorController.Find( Scene, ElevatorName );

			return _elevator;
		}
	}

	static Player GetPlayer( IPressable.Event e ) => e.Source.IsValid() ? e.Source.GameObject.Root.GetComponent<Player>() : null;

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e ) => Elevator?.TooltipFor( this, GetPlayer( e ) );

	bool IPressable.CanPress( IPressable.Event e ) => Elevator.IsValid() && !Elevator.IsMoving;

	bool IPressable.Press( IPressable.Event e )
	{
		RequestPress();
		return true;
	}

	[Rpc.Host]
	void RequestPress()
	{
		var player = Player.FindForConnection( Rpc.Caller );
		var elevator = Elevator;
		if ( !player.IsValid() || !elevator.IsValid() )
			return;

		if ( player.WorldPosition.Distance( WorldPosition ) > ReachDistance
			&& player.EyeTransform.Position.Distance( WorldPosition ) > ReachDistance )
			return;

		elevator.PlaySound( ElevatorController.ButtonSound, WorldPosition );
		elevator.HandlePress( this, player );
	}
}
