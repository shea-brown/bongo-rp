using Sandbox.UI;

/// <summary>
/// One elevator's state and its rides. Spawned by ElevatorSystem on the host, networked so every client
/// knows where the car is and whether the doors are open (doors and buttons read it). docs/elevators.md.
///
/// With a car (the town hall): the doors close, the host moves the car through its shaft (eased, over
/// <see cref="TravelSeconds"/>), and each rider's own client pins its player to the car floor every frame
/// until arrival (ElevatorCarrySystem), since players simulate their own movement. Anyone left in the
/// source box at the end is still moved there as a fallback. (2026-12-03: the shaft is real, so ride it.)
///
/// Without a car (the police one, no shaft in the map): the doors close, riders' screens fade to black,
/// they are moved to the same spot in the destination box (an owner RPC on Player), and the fade lifts.
/// </summary>
public sealed class ElevatorController : Component
{
	public const float DoorSeconds = 0.8f;
	const float TravelSeconds = 3f;
	const float AutoCloseSeconds = 6f;

	/// <summary>How far outside the car a player still keeps the doors from closing on their own.</summary>
	const float DoorwayMargin = 48f;

	/// <summary>Lift riders a little so they land on the floor rather than in it.</summary>
	const float RiderLift = 2f;

	// Sounds from sbox.game packages (Cloud.SoundEvent registers them, so they ship with the game; the
	// editor needs them installed: sbox-cli install_package). Picked without being heard (2026-12-03): an
	// elevator button, door open and close from one set (exorealms), and a chime for the arrival. Swap an ident to
	// change one. Nothing on sbox.game fits a motor hum (checked again 2026-12-13), so that one is our own file.
	static SoundEvent ButtonSoundEvent => Cloud.SoundEvent( "exorealms.66d09d44dcbf5e0c" );
	static SoundEvent DoorOpenSound => Cloud.SoundEvent( "exorealms.6d9dc87be3716cc2" );
	static SoundEvent DoorCloseSound => Cloud.SoundEvent( "exorealms.1c4e365b78f25368" );
	static SoundEvent DingSound => Cloud.SoundEvent( "minibox.mw_sound_ribbon" );

	/// <summary>
	/// The motor's hum through every ride (2026-12-13: the police ride is silent while the screen is black).
	/// Each client plays it once its file is in (BongoSounds), else the ride stays silent as before.
	/// </summary>
	const string MotorSound = BongoSounds.ElevatorHum;
	const float MotorVolume = 0.8f;

	/// <summary>The hum winds down over the end of the ride, as the car slows, before the ding.</summary>
	const float MotorFadeSeconds = 0.6f;

	/// <summary>The arrival chime was a little loud (2026-12-03), then "way, way too loud and ethereal" at 0.55
	/// (2026-12-13): quiet until a plain elevator ding replaces it (docs/backlog.md).</summary>
	const float DingVolume = 0.15f;

	/// <summary>The button click, as a resource path for the buttons' broadcast.</summary>
	public static string ButtonSound => ButtonSoundEvent?.ResourcePath ?? "bongo/rp/sounds/door_unlock.sound";

	/// <summary>Seconds the screen stays black around a car-less (teleport) ride.</summary>
	public const float FadeSeconds = 0.25f;

	[Property, Sync( SyncFlags.FromHost )] public string ElevatorName { get; set; }
	[Property, Sync( SyncFlags.FromHost )] public DoorAccess Access { get; set; }
	[Property, Sync( SyncFlags.FromHost )] public string AllowedJobs { get; set; }

	/// <summary>Stop names, '|' separated, in order.</summary>
	[Property, Sync( SyncFlags.FromHost )] public string StopNames { get; set; }

	[Sync( SyncFlags.FromHost )] public int CurrentStop { get; set; }
	[Sync( SyncFlags.FromHost )] public bool DoorsOpen { get; set; }
	[Sync( SyncFlags.FromHost )] public bool IsMoving { get; set; }

	/// <summary>The car, if this elevator has one; the riders' clients pin their players to it.</summary>
	[Sync( SyncFlags.FromHost )] public GameObject Car { get; set; }

	/// <summary>True while the car is travelling with riders pinned to it.</summary>
	[Sync( SyncFlags.FromHost )] public bool CarTravelling { get; set; }

	// the car's journey, eased: from, to, start time
	Vector3 _carFrom;
	Vector3 _carTo;
	RealTimeSince _sinceDeparture;

	// host only, set by ElevatorSystem before the network spawn
	List<ElevatorStop> _stops = new();
	List<Vector3> _carPositions = new();
	GameObject _car;
	TimeSince _sinceOpened;

	public int StopCount => _stops.Count > 0 ? _stops.Count : (StopNames ?? "").Split( '|' ).Length;

	public static ElevatorController Find( Scene scene, string name )
	{
		if ( scene is null || string.IsNullOrEmpty( name ) )
			return null;

		return scene.GetAllComponents<ElevatorController>()
			.FirstOrDefault( x => x.IsValid() && string.Equals( x.ElevatorName, name, StringComparison.OrdinalIgnoreCase ) );
	}

	/// <summary>Host, before the network spawn.</summary>
	internal void SetupHost( IEnumerable<ElevatorStop> stops, IEnumerable<Vector3> carPositions, GameObject car, int startStop )
	{
		_stops = stops.ToList();
		_carPositions = carPositions?.ToList() ?? new();
		_car = car;
		Car = car;
		CurrentStop = startStop;
		DoorsOpen = false;
		IsMoving = false;
		StopNames = string.Join( "|", _stops.Select( ( x, i ) => string.IsNullOrWhiteSpace( x.Name ) ? $"Floor {i + 1}" : x.Name.Replace( "|", "/" ) ) );
	}

	public string StopName( int index )
	{
		var names = (StopNames ?? "").Split( '|' );
		return index >= 0 && index < names.Length ? names[index] : $"Floor {index + 1}";
	}

	public int NextStop( int stop ) => StopCount <= 0 ? 0 : (stop + 1) % StopCount;

	/// <summary>Whether this player may call and send the elevator.</summary>
	public bool CanUse( Player player )
	{
		if ( !player.IsValid() )
			return false;

		return Access switch
		{
			DoorAccess.Government => player.IsGovernment,
			DoorAccess.Jobs => RoleplayDoor.IsJobMember( player, AllowedJobs ),
			_ => true,
		};
	}

	/// <summary>"Police" for "Police only".</summary>
	public string OwnerLabel
	{
		get
		{
			if ( !string.IsNullOrWhiteSpace( ElevatorName ) )
				return ElevatorName;

			return Access == DoorAccess.Jobs ? RoleplayDoor.MembersLabelFor( AllowedJobs ) : "Government";
		}
	}

	public IPressable.Tooltip? TooltipFor( ElevatorButton button, Player player )
	{
		if ( !button.IsValid() )
			return null;

		if ( IsMoving )
			return new IPressable.Tooltip( "Elevator moving", "elevator", "Please wait" );

		var stop = button.StopIndex < 0 ? CurrentStop : button.StopIndex;
		var here = stop == CurrentStop;

		if ( !CanUse( player ) )
			return new IPressable.Tooltip( $"{OwnerLabel} only", "lock", button.IsInside && here ? "Press to open the doors" : null );

		if ( button.IsInside && here )
			return new IPressable.Tooltip( $"Go to {StopName( NextStop( stop ) )}", "elevator", null );

		var description = !here ? $"Brings it to {StopName( stop )}" : DoorsOpen ? "It's here" : "Opens the doors";
		return new IPressable.Tooltip( "Call elevator", "elevator", description );
	}

	// Host side

	/// <summary>Host, from ElevatorButton.RequestPress once reach is checked.</summary>
	internal void HandlePress( ElevatorButton button, Player player )
	{
		if ( !Networking.IsHost || IsMoving || !button.IsValid() || _stops.Count < 2 )
			return;

		var stop = button.StopIndex < 0 ? CurrentStop : button.StopIndex;
		var here = stop == CurrentStop;

		if ( !CanUse( player ) )
		{
			// never trap anyone in a car: anyone inside can open the doors where it stands
			if ( button.IsInside && here )
				OpenDoors();

			if ( player.Network.Owner is { } owner )
				Notices.SendNotice( owner, "lock", Color.Red, $"{OwnerLabel} only.", 3 );
			return;
		}

		if ( button.IsInside && here )
		{
			_ = RideAsync( NextStop( stop ) );
			return;
		}

		if ( here )
		{
			OpenDoors();
			return;
		}

		_ = RideAsync( stop );
	}

	void OpenDoors()
	{
		_sinceOpened = 0;
		if ( DoorsOpen )
			return;

		DoorsOpen = true;
		PlaySoundAtStop( DoorOpenSound, CurrentStop );
	}

	void CloseDoors()
	{
		if ( !DoorsOpen )
			return;

		DoorsOpen = false;
		PlaySoundAtStop( DoorCloseSound, CurrentStop );
	}

	async Task RideAsync( int target )
	{
		if ( !Networking.IsHost || IsMoving || target == CurrentStop || target < 0 || target >= _stops.Count )
			return;

		IsMoving = true;

		try
		{
			var from = CurrentStop;

			if ( DoorsOpen )
			{
				CloseDoors();
				await GameTask.DelaySeconds( DoorSeconds );
			}

			var source = _stops[from];
			var destination = _stops[target];

			// Where each rider would land if not carried, worked out before anything moves.
			var riders = PlayersIn( source, 0f )
				.Select( x => (Player: x, To: destination.Center + (x.WorldPosition - source.Center) + Vector3.Up * RiderLift) )
				.ToList();

			var carRide = _car.IsValid() && target < _carPositions.Count;

			// with a car the hum rides along with it; without one it hums at the source stop, where the riders
			// stand while their screens are black, and fades before they're moved
			PlayMotor( MotorSound, source.Center, carRide ? _car : null, TravelSeconds );

			if ( carRide )
			{
				// a real ride: riders' clients pin themselves to the car while the host moves it
				foreach ( var (player, _) in riders )
				{
					if ( player.IsValid() )
						player.ElevatorCarry( _car );
				}

				_carFrom = _car.WorldPosition;
				_carTo = _carPositions[target];
				_sinceDeparture = 0;
				CarTravelling = true;

				await GameTask.DelaySeconds( TravelSeconds );

				if ( !this.IsValid() )
					return;

				_car.WorldPosition = _carTo;
				CarTravelling = false;
				CurrentStop = target;

				// let the final position reach the clients, then catch anyone the carry missed
				await GameTask.DelaySeconds( 0.2f );

				if ( !this.IsValid() )
					return;

				foreach ( var (player, to) in riders )
				{
					if ( player.IsValid() && source.Contains( player.WorldPosition, 0f ) )
						player.ElevatorTeleport( to );
				}
			}
			else
			{
				// no shaft to ride (police): fade riders out, move them, fade back in
				foreach ( var (player, _) in riders )
				{
					if ( player.IsValid() )
						player.ElevatorFade( TravelSeconds + FadeSeconds );
				}

				await GameTask.DelaySeconds( TravelSeconds );

				if ( !this.IsValid() )
					return;

				CurrentStop = target;

				foreach ( var (player, to) in riders )
				{
					if ( player.IsValid() )
						player.ElevatorTeleport( to );
				}

				await GameTask.DelaySeconds( 0.2f );
			}

			if ( !this.IsValid() )
				return;

			PlaySoundAtStop( DingSound, target, DingVolume );
			OpenDoors();
		}
		finally
		{
			IsMoving = false;
		}
	}

	IEnumerable<Player> PlayersIn( ElevatorStop stop, float margin )
	{
		return Scene.GetAllComponents<Player>()
			.Where( x => x.IsValid() && !x.IsSeated && stop.Contains( x.WorldPosition, margin ) )
			.ToList();
	}

	/// <summary>
	/// Host: move the car along its shaft, eased at both ends. Called once per rendered frame from
	/// ElevatorCarrySystem at the start of the update, before the riders are pinned and before the camera
	/// is placed; moving it on physics ticks instead made the ride judder (2026-12-03).
	/// </summary>
	internal void HostStepCar()
	{
		if ( !Networking.IsHost || !CarTravelling || !_car.IsValid() )
			return;

		var t = Math.Clamp( _sinceDeparture.Relative / TravelSeconds, 0f, 1f );
		var eased = t * t * (3f - 2f * t);
		_car.WorldPosition = Vector3.Lerp( _carFrom, _carTo, eased );
	}

	protected override void OnUpdate()
	{
		if ( !Networking.IsHost || !DoorsOpen || IsMoving || _sinceOpened < AutoCloseSeconds )
			return;

		if ( CurrentStop < 0 || CurrentStop >= _stops.Count )
			return;

		// close on their own once nobody is in or by the car
		if ( PlayersIn( _stops[CurrentStop], DoorwayMargin ).Any() )
		{
			_sinceOpened = AutoCloseSeconds - 1f;
			return;
		}

		CloseDoors();
	}

	void PlaySoundAtStop( SoundEvent sound, int stop, float volume = 1f )
	{
		if ( sound is null || stop < 0 || stop >= _stops.Count )
			return;

		PlaySound( sound.ResourcePath, _stops[stop].Center, volume );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	public void PlaySound( string sound, Vector3 position, float volume = 1f )
	{
		if ( Application.IsDedicatedServer || string.IsNullOrEmpty( sound ) )
			return;

		var handle = Sound.Play( sound, position );
		if ( handle.IsValid() && volume < 1f )
			handle.Volume *= volume;
	}

	/// <summary>The motor hum for <paramref name="seconds"/>, following <paramref name="follow"/> (the car) if given.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	public void PlayMotor( string sound, Vector3 position, GameObject follow, float seconds )
	{
		if ( Application.IsDedicatedServer )
			return;

		var motor = BongoSounds.Get( sound );
		if ( motor is null )
			return;

		var handle = Sound.Play( motor, follow.IsValid() ? follow.WorldPosition : position );
		if ( !handle.IsValid() )
			return;

		handle.Volume *= MotorVolume;

		if ( follow.IsValid() )
		{
			handle.Parent = follow;
			handle.FollowParent = true;
		}

		_ = StopMotorAsync( handle, seconds );
	}

	static async Task StopMotorAsync( SoundHandle handle, float seconds )
	{
		await GameTask.DelaySeconds( MathF.Max( seconds - MotorFadeSeconds, 0f ) );

		if ( handle.IsValid() && !handle.IsStopped )
			handle.Stop( MotorFadeSeconds );
	}
}
