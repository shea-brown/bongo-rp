using System.Text.Json;

/// <summary>
/// bongo.game: the cars a player owns (docs/cars-dealer-and-ownership.md, section 4). Kept across sessions in the
/// player file (<see cref="RpSaveData.Cars"/>, 2026-12-09: "kept"). The host owns the list; the owner's machine
/// gets a snapshot over an owner RPC for the dealer menu, not a [Sync] property (nobody else needs to see it).
/// <see cref="PersonalVehicleSystem"/> does everything that touches the world.
/// </summary>
public sealed partial class PlayerData
{
	// ---- host: the truth ----

	readonly List<OwnedCarRecord> _cars = new();

	/// <summary>Host: this player's cars.</summary>
	public IReadOnlyList<OwnedCarRecord> CarRecords => _cars;

	/// <summary>Host: one of this player's cars by record id.</summary>
	public OwnedCarRecord FindCarRecord( string id ) =>
		string.IsNullOrWhiteSpace( id ) ? null : _cars.FirstOrDefault( x => string.Equals( x.Id, id, StringComparison.OrdinalIgnoreCase ) );

	internal void AddCarRecord( OwnedCarRecord record )
	{
		if ( !Networking.IsHost || record is null ) return;
		_cars.Add( record );
	}

	internal bool RemoveCarRecord( OwnedCarRecord record ) => Networking.IsHost && record is not null && _cars.Remove( record );

	/// <summary>Host: save the file and tell the owner, after any change to a car.</summary>
	internal void CarsChanged()
	{
		SaveRoleplayData();
		PushCars();
	}

	// ---- owner: the last snapshot from the host ----

	readonly List<OwnedCarView> _ownCars = new();

	/// <summary>Owner: the cars as the host last reported them.</summary>
	public IReadOnlyList<OwnedCarView> OwnCars => _ownCars;

	/// <summary>Owner: counts snapshots, so menus know when to redraw.</summary>
	public int OwnCarsVersion { get; private set; }

	/// <summary>Owner: the owned-car limit the host reported.</summary>
	public int OwnCarsMax { get; private set; } = 5;

	/// <summary>Owner: when the next call-in is allowed (local <see cref="RealTimeUntil"/>).</summary>
	public RealTimeUntil OwnCarCallReady { get; private set; }

	[Rpc.Host]
	public void RequestCarsSnapshot()
	{
		if ( Rpc.Caller != Network.Owner ) return;
		PushCars();
	}

	/// <summary>Host: sends the owner a fresh snapshot.</summary>
	internal void PushCars()
	{
		if ( !Networking.IsHost || Network.Owner is null ) return;

		var snapshot = PersonalVehicleSystem.BuildSnapshot( this );
		ReceiveCarsSnapshot( JsonSerializer.Serialize( snapshot ) );
	}

	[Rpc.Owner( NetFlags.HostOnly | NetFlags.Reliable )]
	void ReceiveCarsSnapshot( string json )
	{
		OwnedCarsSnapshot snapshot;
		try
		{
			snapshot = JsonSerializer.Deserialize<OwnedCarsSnapshot>( json );
		}
		catch ( Exception ex )
		{
			Log.Warning( ex, "[Cars] Bad car snapshot." );
			return;
		}

		_ownCars.Clear();
		_ownCars.AddRange( (snapshot?.Cars ?? new()).Where( x => x is not null ) );
		OwnCarsMax = snapshot?.MaxOwned ?? OwnCarsMax;
		OwnCarCallReady = snapshot?.CallCooldown ?? 0;
		OwnCarsVersion++;
	}

	/// <summary>Owner: marks where your car is waiting (WorldMarkers), until you're near it.</summary>
	[Rpc.Owner( NetFlags.HostOnly | NetFlags.Reliable )]
	internal void ShowCarMarker( Vector3 position, string title, string detail ) => PersonalVehicleSystem.ShowLocalMarker( position, title, detail );

	[Rpc.Owner( NetFlags.HostOnly | NetFlags.Reliable )]
	internal void ClearCarMarker() => PersonalVehicleSystem.ClearLocalMarker();

	// ---- save ----

	/// <summary>
	/// Host, from LoadRoleplayData. A file from before cars has no list and starts with none. A car saved while out
	/// (the server stopped, or the owner left) comes back stored, unless it's still standing in the world from a
	/// quick reconnect (PersonalVehicleSystem links it again).
	/// </summary>
	void RestoreCarState( RpSaveData data )
	{
		_cars.Clear();

		foreach ( var saved in data?.Cars ?? [] )
		{
			if ( saved is null || string.IsNullOrWhiteSpace( saved.Id ) || string.IsNullOrWhiteSpace( saved.CarId ) ) continue;
			if ( _cars.Any( x => x.Id == saved.Id ) ) continue;

			var record = saved.Copy();
			if ( record.State == OwnedCarState.Out ) record.State = OwnedCarState.Stored;
			record.Health = Math.Clamp( record.Health, 0f, 1f );
			_cars.Add( record );
		}

		PersonalVehicleSystem.Current?.OnOwnerLoaded( this );
	}

	void WriteCarState( RpSaveData save )
	{
		PersonalVehicleSystem.Current?.WriteLiveValues( this );
		save.Cars = _cars.Select( x => x.Copy() ).ToList();
	}
}
