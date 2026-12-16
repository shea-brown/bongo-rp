using Sandbox.UI;

/// <summary>
/// bongo.game: who a car belongs to and whether it's locked (docs/cars-dealer-and-ownership.md, section 7). Added on the
/// host to an owned car before it's network-spawned (<see cref="PersonalVehicleSystem"/>), so it goes out with the
/// spawn; the Saba prefab isn't touched.
///
/// Access is the owner and the players they share their props with in the M menu (<see cref="PropSharingSystem"/>):
/// no key item; staff always. A locked car seats only people with access (<see cref="CarSeats"/> refuses the rest),
/// and as a backstop the host puts anyone else back out of its seats (<see cref="BaseChair.Eject"/> is BaseChair's
/// host broadcast); people already inside when it was locked stay. A dealer car locks itself when the owner gets out
/// and walks <see cref="AutoLockDistance"/> away, so a car is never lost to a forgotten lock.
///
/// Since 2026-12-10 every car has one: a car from the spawn menu gets an unlocked one on the host
/// (<see cref="CarSeatsSystem"/>), owned by whoever spawned it, with no record (<see cref="IsDealerCar"/> false), no
/// auto-lock, and the fuel pumps still serve it for anyone.
/// Lock and unlock with L (<see cref="CarKeys"/>), the keys (left and right click on the car) or /lockcar and /unlockcar.
///
/// Job cars (2026-12-13, <see cref="MotorPoolSystem"/>): a police car from the station garage carries its pool's job list
/// (<see cref="JobAccess"/>). Access is anyone in those jobs, not the taker's prop sharing, and only they (and staff)
/// may sit in the driver's seat even while it's unlocked; an officer can unlock it to give someone a ride in the back.
/// </summary>
[Title( "RP Vehicle" ), Category( "Vehicles" ), Icon( "key" )]
public sealed class RpVehicle : Component
{
	/// <summary>Units the owner must be from their empty car before it locks itself.</summary>
	public const float AutoLockDistance = 300f;

	[Sync( SyncFlags.FromHost )] public long OwnerSteamId { get; set; }
	[Sync( SyncFlags.FromHost )] public string OwnerName { get; set; }

	/// <summary>The owner's <see cref="OwnedCarRecord.Id"/>.</summary>
	[Sync( SyncFlags.FromHost )] public string RecordId { get; set; }

	[Sync( SyncFlags.FromHost )] public string CarId { get; set; }
	[Sync( SyncFlags.FromHost )] public string Plate { get; set; }
	[Sync( SyncFlags.FromHost )] public bool Locked { get; set; }

	/// <summary>The motor pool a job car came from (<see cref="MotorPoolSystem"/>); empty for every other car.</summary>
	[Sync( SyncFlags.FromHost )] public string PoolName { get; set; }

	/// <summary>A job car's jobs: comma-separated job resource names or categories, as on a door; empty means government.</summary>
	[Sync( SyncFlags.FromHost )] public string JobAccess { get; set; }

	public string Title => string.IsNullOrEmpty( CarId ) ? "car" : CarCatalog.TitleOf( CarId );

	/// <summary>A job car from a motor pool: free, not saved, driven only by its jobs.</summary>
	public bool IsJobCar => !string.IsNullOrEmpty( PoolName );

	/// <summary>Who a job car is for, for prompts: "Civil Protection, Police Chief".</summary>
	public string JobLabel => RoleplayDoor.MembersLabelFor( JobAccess );

	/// <summary>Why someone without access can't get in or drive: whose car it is, or which jobs it's for.</summary>
	public string RefusalText => IsJobCar
		? $"This {Title} is for {JobLabel} only."
		: $"Locked. This {Title} belongs to {OwnerName ?? "someone else"}.";

	/// <summary>Bought from the dealer (it has a saved record), rather than a spawn-menu car's lock.</summary>
	public bool IsDealerCar => !string.IsNullOrEmpty( RecordId );

	/// <summary>Host: health to put back once CarHealth has started (it fills itself up on start).</summary>
	internal float PendingHealthFraction { get; set; } = -1f;

	int _ticks;
	bool _ownerWasInside;
	RealTimeSince _sinceRefusal = 10f;
	RealTimeSince _sinceEject = 10f;

	/// <summary>Host: who was sitting inside when it was locked. They ride on; anyone else without access is put out.</summary>
	readonly HashSet<Connection> _insideWhenLocked = new();

	/// <summary>Host: whether this player may drive it and lock or unlock it.</summary>
	public bool HasAccess( Connection connection )
	{
		if ( connection is null ) return false;

		// a job car is the job's: anyone in it, from their job (works while they're dead too); no prop sharing
		if ( IsJobCar ) return RoleplayDoor.IsJobMember( PlayerData.For( connection )?.CurrentJob, JobAccess );

		var steamId = (long)connection.SteamId;
		return steamId == OwnerSteamId || PropSharingSystem.SharesEntitiesWith( OwnerSteamId, steamId );
	}

	public bool IsOwnedBy( Connection connection ) => connection is not null && (long)connection.SteamId == OwnerSteamId;

	/// <summary>Host: may this player lock, unlock and get into it while locked? Access, or staff.</summary>
	public bool CanUnlock( Connection connection ) => HasAccess( connection ) || Staff.IsStaff( connection );

	/// <summary>
	/// Host: may this player sit in the driver's seat? Anyone may, but a job car only takes its jobs and staff, locked or
	/// not (2026-12-13: emergency vehicles are job-only).
	/// </summary>
	public bool MayDrive( Connection connection ) => !IsJobCar || CanUnlock( connection );

	/// <summary>Every peer: may the local player drive this, as far as this peer knows (staff aren't known here).</summary>
	public bool LocalMayDrive => !IsJobCar || RoleplayDoor.IsJobMember( Player.FindLocalPlayer(), JobAccess );

	/// <summary>The car someone is looking at with a weapon out (the keys), within reach.</summary>
	public static RpVehicle FindLooked( BaseSandboxWeapon weapon, float distance )
	{
		var trace = weapon.Scene.Trace.Ray( weapon.AimRay, distance )
			.IgnoreGameObjectHierarchy( weapon.AimIgnoreRoot )
			.WithoutTags( "player" )
			.Run();

		return trace.Hit && trace.GameObject.IsValid() ? trace.GameObject.Root.GetComponent<RpVehicle>() : null;
	}

	/// <summary>Owner (or anyone they share with) asks the host to lock or unlock.</summary>
	[Rpc.Host]
	public void RequestSetLocked( bool locked )
	{
		var caller = Rpc.Caller;
		if ( caller is null ) return;

		var player = Player.FindForConnection( caller );
		if ( !player.IsValid() || player.WorldPosition.Distance( WorldPosition ) > 400f ) return;

		if ( !CanUnlock( caller ) )
		{
			Notices.SendNotice( caller, "lock", Color.Red, IsJobCar ? RefusalText : OwnerSteamId == 0 ? $"This {Title} has no owner to lock it." : $"This {Title} belongs to {OwnerName ?? "someone else"}.", 3 );
			return;
		}

		SetLocked( locked, caller );
	}

	/// <summary>Host: lock or unlock, with a notice to <paramref name="who"/> if given.</summary>
	public void SetLocked( bool locked, Connection who = null )
	{
		if ( !Networking.IsHost ) return;

		var wasLocked = Locked;
		Locked = locked;
		PlayChirp( locked );

		if ( who is not null )
			Notices.SendNotice( who, locked ? "lock" : "lock_open", Color.White, locked ? $"{Upper( Title )} locked." : $"{Upper( Title )} unlocked.", 2 );

		// locking with people inside keeps them inside (the owner locking up with a friend in the back)
		if ( !locked ) _insideWhenLocked.Clear();
		else if ( !wasLocked )
		{
			_insideWhenLocked.Clear();
			foreach ( var connection in OccupantConnections() )
				_insideWhenLocked.Add( connection );
		}

		if ( locked ) EjectStrangers();
	}

	static string Upper( string text ) => string.IsNullOrEmpty( text ) ? text : char.ToUpperInvariant( text[0] ) + text[1..];

	/// <summary>
	/// Everyone hears it: the door lock's click, then the alarm's chirp: a two-tone "whoop whoop" to lock and one
	/// chirp to unlock (2026-12-13), from our own files (BongoSounds). Until a file is in, the horn chirps
	/// instead, once to lock and twice to unlock: the car's own horn (VehicleSounds), cut short.
	/// </summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	void PlayChirp( bool locked )
	{
		if ( Application.IsDedicatedServer ) return;

		Sound.Play( locked ? "bongo/rp/sounds/door_lock.sound" : "bongo/rp/sounds/door_unlock.sound", WorldPosition );

		var chirp = BongoSounds.Get( locked ? BongoSounds.CarLockChirp : BongoSounds.CarUnlockChirp );
		if ( chirp is not null ) _ = AlarmChirpAsync( chirp );
		else _ = ChirpAsync( locked ? 1 : 2 );
	}

	async Task AlarmChirpAsync( SoundEvent chirp )
	{
		// just after the lock's click, as a fob does it
		await GameTask.DelaySeconds( 0.05f );
		if ( this.IsValid() ) Sound.Play( chirp, WorldPosition );
	}

	async Task ChirpAsync( int chirps )
	{
		var horn = GetComponent<VehicleSounds>()?.HornSound;

		for ( var i = 0; i < chirps; i++ )
		{
			await GameTask.DelaySeconds( i == 0 ? 0.05f : 0.12f );
			if ( !this.IsValid() ) return;

			var sound = horn is not null ? Sound.Play( horn, WorldPosition ) : Sound.Play( "sounds/vehicles/buggy/horn.sound", WorldPosition );
			if ( !sound.IsValid() ) continue;

			sound.Volume = 0.5f;
			sound.Pitch = 1.15f;

			await GameTask.DelaySeconds( 0.08f );
			if ( sound.IsValid() ) sound.Stop( 0.03f );
		}
	}

	/// <summary>Who's sitting in it, by connection.</summary>
	List<Connection> OccupantConnections()
	{
		var list = new List<Connection>();
		foreach ( var seat in GetComponentsInChildren<BaseChair>( true ) )
		{
			var occupant = seat.GetOccupant();
			if ( !occupant.IsValid() ) continue;

			var connection = occupant.GetComponent<Player>()?.Network.Owner ?? occupant.Network.Owner;
			if ( connection is not null ) list.Add( connection );
		}

		return list;
	}

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost ) return;

		_ticks++;

		// CarHealth fills itself up when it starts; put the stored health back after that
		if ( PendingHealthFraction >= 0f && _ticks >= 3 )
		{
			if ( GetComponent<CarHealth>() is { } health && health.IsValid() )
			{
				var fraction = Math.Clamp( PendingHealthFraction, 0f, 1f );
				health.Health = MathF.Max( 1f, health.MaxHealth * fraction );
			}

			PendingHealthFraction = -1f;
		}

		if ( Locked || IsJobCar ) EjectStrangers();

		UpdateAutoLock();
	}

	/// <summary>
	/// Host: anyone in a seat without access goes back out while the car is locked, unless they were inside when it
	/// was locked; and a job car's driver's seat holds only its jobs (someone who changed job at the wheel). A
	/// backstop: <see cref="CarSeats"/> doesn't seat them in the first place.
	/// </summary>
	void EjectStrangers()
	{
		// Eject is a broadcast that lands a moment later; don't send one every tick until it does
		if ( _sinceEject < 0.5f ) return;

		// someone let in before the lock who has since got out needs access to get back in
		if ( _insideWhenLocked.Count > 0 )
			_insideWhenLocked.IntersectWith( OccupantConnections() );

		var driverSeat = GetComponent<FourWheelVehicle>()?.Seat;

		foreach ( var seat in GetComponentsInChildren<BaseChair>( true ) )
		{
			var occupant = seat.GetOccupant();
			if ( !occupant.IsValid() ) continue;

			var connection = occupant.GetComponent<Player>()?.Network.Owner ?? occupant.Network.Owner;
			var isDriver = seat == driverSeat || seat is CarSeat { IsDriverSeat: true };
			var mayRide = !Locked || CanUnlock( connection ) || (connection is not null && _insideWhenLocked.Contains( connection ));
			if ( mayRide && (!isDriver || MayDrive( connection )) ) continue;

			seat.Eject( occupant );
			_sinceEject = 0;

			if ( connection is not null && _sinceRefusal > 1f )
			{
				_sinceRefusal = 0;
				Notices.SendNotice( connection, "lock", Color.Red, RefusalText, 3 );
			}
		}
	}

	void UpdateAutoLock()
	{
		if ( Locked || !IsDealerCar || _ticks % 10 != 0 ) return;

		var occupied = false;
		var ownerInside = false;
		foreach ( var seat in GetComponentsInChildren<BaseChair>( true ) )
		{
			var occupant = seat.GetOccupant();
			if ( !occupant.IsValid() ) continue;

			occupied = true;
			var connection = occupant.GetComponent<Player>()?.Network.Owner ?? occupant.Network.Owner;
			if ( IsOwnedBy( connection ) ) ownerInside = true;
		}

		if ( ownerInside ) _ownerWasInside = true;
		if ( occupied || !_ownerWasInside ) return;

		// the owner got out at some point and nobody's inside: lock once they've walked off
		var owner = Connection.All.FirstOrDefault( x => (long)x.SteamId == OwnerSteamId );
		var ownerPlayer = owner is null ? null : Player.FindForConnection( owner );
		if ( ownerPlayer.IsValid() && ownerPlayer.WorldPosition.Distance( WorldPosition ) < AutoLockDistance ) return;

		_ownerWasInside = false;
		SetLocked( true );
		if ( owner is not null )
			Notices.SendNotice( owner, "lock", Color.White, $"Your {Title} locked itself.", 2 );
	}
}
