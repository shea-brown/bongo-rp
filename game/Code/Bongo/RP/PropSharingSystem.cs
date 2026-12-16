/// <summary>
/// bongo.game, host only: turns the M menu's prop sharing choices into Superuser's "props share" and
/// "props unshare" commands, run as the owner through Superuser's public ExecuteCommandAsync, so they
/// go through its permissions (players have admin.props.share by default) and its Activity log.
///
/// Per owner it keeps the players picked by hand plus three rules, "everyone in my job", "Steam
/// friends" and "share with government" (anyone in a government job), and once a second shares
/// with whoever the rules cover now and unshares whoever they no longer cover (a job change, a
/// friend leaving). Players picked by hand stay shared while offline.
/// The state lives here, keyed by Steam ID, for as long as the server runs, the same lifetime as
/// Superuser's own share list, so a rejoining player finds their choices again. It is mirrored onto
/// PlayerData for the owner's menu. Superuser's list can't be read back publicly, so shares made with
/// the chat command aren't seen here.
///
/// GameObjectSystems are created for every scene by the engine, so nothing registers this.
/// </summary>
public sealed class PropSharingSystem : GameObjectSystem<PropSharingSystem>
{
	const float TickSeconds = 1f;
	const float RetrySeconds = 30f;

	/// <summary>Superuser allows 40 requests per 2 s per connection; stay well under it.</summary>
	const int MaxCommandsPerTick = 10;

	sealed class OwnerState
	{
		public readonly HashSet<long> Chosen = new();
		public bool Job;
		public bool Friends;
		public bool Government;
		/// <summary>Also lets the people shared with use the owner's cars and radios. Off by default (2026-12-10).</summary>
		public bool Entities;
		public HashSet<long> ReportedFriends = new();

		/// <summary>Who Superuser has been told to share with, as far as we know.</summary>
		public readonly HashSet<long> Applied = new();

		public bool Busy;
		public TimeUntil RetryAt;
	}

	readonly Dictionary<long, OwnerState> _owners = new();
	RealTimeSince _sinceTick;
	bool _warnedUnsupported;

	public PropSharingSystem( Scene scene ) : base( scene )
	{
		Listen( Stage.StartUpdate, 20, Tick, "PropSharingSystem.Tick" );
	}

	OwnerState For( PlayerData owner )
	{
		if ( !_owners.TryGetValue( owner.SteamId, out var state ) )
			_owners[owner.SteamId] = state = new OwnerState();

		return state;
	}

	/// <summary>
	/// Host: whether <paramref name="ownerSteamId"/> shares their props with <paramref name="otherSteamId"/>
	/// through the M menu, as Superuser was last told. For "play as visitor" (PropProtection), where
	/// Superuser's own answer would also count the tester's staff rights.
	/// </summary>
	public static bool SharesWith( long ownerSteamId, long otherSteamId ) =>
		Current is { } system && system._owners.TryGetValue( ownerSteamId, out var state ) && state.Applied.Contains( otherSteamId );

	/// <summary>
	/// Host: whether <paramref name="otherSteamId"/> may use the owner's cars and radios: they share props
	/// with them and turned on "also share my cars and radios". Prop sharing alone covers props only.
	/// </summary>
	public static bool SharesEntitiesWith( long ownerSteamId, long otherSteamId ) =>
		Current is { } system && system._owners.TryGetValue( ownerSteamId, out var state ) && state.Entities && state.Applied.Contains( otherSteamId );

	/// <summary>Host: picks or unpicks one player by hand.</summary>
	internal void SetChosen( PlayerData owner, long steamId, bool share, int limit )
	{
		if ( !Networking.IsHost || !owner.IsValid() ) return;

		var state = For( owner );
		if ( share && state.Chosen.Count < limit ) state.Chosen.Add( steamId );
		else if ( !share ) state.Chosen.Remove( steamId );

		Changed( owner, state );
	}

	/// <summary>Host: turns the "everyone in my job" rule on or off.</summary>
	internal void SetJob( PlayerData owner, bool share )
	{
		if ( !Networking.IsHost || !owner.IsValid() ) return;

		var state = For( owner );
		state.Job = share;
		Changed( owner, state );
	}

	/// <summary>Host: turns the "share with government" rule on or off (anyone in a government job, following job changes).</summary>
	internal void SetGovernment( PlayerData owner, bool share )
	{
		if ( !Networking.IsHost || !owner.IsValid() ) return;

		var state = For( owner );
		state.Government = share;
		Changed( owner, state );
	}

	/// <summary>Host: turns "also share my cars and radios" on or off.</summary>
	internal void SetEntities( PlayerData owner, bool share )
	{
		if ( !Networking.IsHost || !owner.IsValid() ) return;

		var state = For( owner );
		state.Entities = share;
		Changed( owner, state );
	}

	/// <summary>Host: turns the Steam friends rule on or off, with the friends the owner's client reported.</summary>
	internal void SetFriends( PlayerData owner, bool share, HashSet<long> friends )
	{
		if ( !Networking.IsHost || !owner.IsValid() ) return;

		var state = For( owner );
		state.Friends = share;
		state.ReportedFriends = friends ?? new HashSet<long>();
		Changed( owner, state );
	}

	void Changed( PlayerData owner, OwnerState state )
	{
		Mirror( owner, state );

		// A choice made by hand is worth retrying at once, and applying on the next tick.
		state.RetryAt = 0;
		_sinceTick = TickSeconds;
	}

	static void Mirror( PlayerData owner, OwnerState state )
	{
		owner.SetPropSharing( string.Join( ",", state.Chosen.OrderBy( x => x ) ), state.Job, state.Friends, state.Government, state.Entities );
	}

	void Tick()
	{
		if ( !Networking.IsHost || _owners.Count == 0 || _sinceTick < TickSeconds ) return;
		_sinceTick = 0;

		var online = PlayerData.All.Where( x => x.IsValid() && x.Network.Owner is not null ).ToList();
		foreach ( var owner in online )
		{
			if ( !_owners.TryGetValue( owner.SteamId, out var state ) )
				continue;

			// A rejoining player gets a fresh PlayerData; give it their choices back.
			Mirror( owner, state );

			if ( state.Busy || state.RetryAt > 0f )
				continue;

			var desired = Desired( owner, state, online );
			var changes = desired.Where( id => !state.Applied.Contains( id ) ).Select( id => (Id: id, Share: true) )
				.Concat( state.Applied.Where( id => !desired.Contains( id ) ).Select( id => (Id: id, Share: false) ) )
				.Take( MaxCommandsPerTick )
				.ToList();

			if ( changes.Count == 0 )
				continue;

			state.Busy = true;
			_ = ApplyAsync( owner.Network.Owner, state, changes );
		}
	}

	static HashSet<long> Desired( PlayerData owner, OwnerState state, List<PlayerData> online )
	{
		var desired = new HashSet<long>( state.Chosen );

		if ( state.Job )
		{
			foreach ( var other in online )
			{
				if ( other != owner && string.Equals( other.JobDefinitionPath, owner.JobDefinitionPath, StringComparison.OrdinalIgnoreCase ) )
					desired.Add( other.SteamId );
			}
		}

		if ( state.Government )
		{
			foreach ( var other in online )
			{
				if ( CitySystem.IsGovernment( other ) )
					desired.Add( other.SteamId );
			}
		}

		if ( state.Friends )
		{
			foreach ( var other in online )
			{
				if ( state.ReportedFriends.Contains( other.SteamId ) )
					desired.Add( other.SteamId );
			}
		}

		desired.Remove( owner.SteamId );
		desired.Remove( 0 );
		return desired;
	}

	async Task ApplyAsync( Connection caller, OwnerState state, List<(long Id, bool Share)> changes )
	{
		try
		{
			foreach ( var (id, share) in changes )
			{
				var request = new SboxSuperuser.CommandRequest( share ? "props.share" : "props.unshare", new[] { id.ToString() }, Guid.NewGuid() );
				var result = await SboxSuperuser.Superuser.ExecuteCommandAsync( caller, request, SboxSuperuser.CommandOrigin.Console );

				if ( result.Status is SboxSuperuser.CommandStatus.Success or SboxSuperuser.CommandStatus.NoChange )
				{
					if ( share ) state.Applied.Add( id );
					else state.Applied.Remove( id );
					continue;
				}

				state.RetryAt = RetrySeconds;

				// Unsupported: Superuser isn't running (a listen server without its editor testing switch).
				// Nothing is protected then anyway, so say it once rather than every 30 seconds.
				if ( result.Status != SboxSuperuser.CommandStatus.Unsupported || !_warnedUnsupported )
					Log.Warning( $"PropSharingSystem: {request.Command} {id} for {caller?.DisplayName}: {result.Status}, {result.Message}" );

				if ( result.Status == SboxSuperuser.CommandStatus.Unsupported )
					_warnedUnsupported = true;

				break;
			}
		}
		catch ( Exception e )
		{
			state.RetryAt = RetrySeconds;
			Log.Warning( $"PropSharingSystem: sharing failed for {caller?.DisplayName}: {e.Message}" );
		}
		finally
		{
			state.Busy = false;
		}
	}
}
