using System;
using System.Linq;
using Sandbox;

/// <summary>
/// Loads the server's map on a client when the host's MapInstance never arrives.
///
/// With a compiled (vmap) map the host's MapLoader object comes to clients in the
/// network snapshot, its MapInstance carries the Workshop item id, and the client
/// mounts and loads the map itself. With a scene map (emrald.rockford, 2026-12-02)
/// the client got no MapInstance at all: only the map's networked objects came
/// through, the 8,000-odd static ones did not, and the client rendered a void.
/// The client does know the map, though: <see cref="LaunchArguments.Map"/> holds
/// the Workshop item id the host sent. Creating a local MapInstance for it loads
/// the map on the client (verified live: 8,372 objects, the city renders, the
/// player stands on it), and the host keeps its own copy for physics and spawns.
///
/// Clients only. Waits until the join has settled, so a MapLoader that is simply
/// late in the snapshot isn't duplicated: on vmap maps it arrives with the first
/// snapshot and this system never fires.
///
/// Player movement is simulated by the owning client, so a player who spawned
/// before this load existed falls through nothing until the map is there
/// (2026-12-03: "you fall through the world for a few seconds"). From the
/// join until a MapInstance reports loaded, the local player is held where the
/// host spawned them, with no velocity; after <see cref="MaxHoldSeconds"/> it lets
/// go anyway. Once our own map load finishes, the local player is also put on a
/// spawn point, as before.
/// </summary>
public sealed class ClientMapLoader : GameObjectSystem<ClientMapLoader>
{
	const float SettleSeconds = 5f;
	const float MaxHoldSeconds = 120f;

	RealTimeSince _sinceJoined;
	bool _seenJoined;
	bool _done;
	MapInstance _ours;
	bool _respawned;

	bool _holding;
	bool _released;
	Vector3 _holdPosition;
	RealTimeSince _sinceHold;

	/// <summary>Client: the local player is being held while the map loads (JoinCover shows).</summary>
	public bool IsHolding => _holding && !_released;

	public float HoldSeconds => IsHolding ? _sinceHold.Relative : 0f;

	public ClientMapLoader( Scene scene ) : base( scene )
	{
		if ( Application.IsHeadless || Application.IsDedicatedServer || scene.IsEditor )
			return;

		Listen( Stage.StartUpdate, 0, Tick, "ClientMapLoader" );
	}

	void Tick()
	{
		HoldUntilMapLoaded();

		if ( _done )
		{
			if ( _ours is not null && !_respawned && _ours.IsLoaded )
				RespawnLocalPlayer();
			return;
		}

		if ( !Networking.IsActive || Networking.IsHost || !Networking.IsClient )
			return;

		if ( !_seenJoined )
		{
			// Networking is up and we are a client: give the snapshot time to land.
			_seenJoined = true;
			_sinceJoined = 0;
			return;
		}

		if ( _sinceJoined < SettleSeconds )
			return;

		_done = true;

		if ( Scene.GetAllComponents<MapInstance>().Any() )
			return;

		var map = LaunchArguments.Map;
		if ( string.IsNullOrWhiteSpace( map ) )
		{
			Log.Warning( "ClientMapLoader: no MapInstance from the host and no launch map; the world will be empty" );
			return;
		}

		var go = Scene.CreateObject();
		go.Name = "Client MapLoader";
		go.NetworkMode = NetworkMode.Never;

		var instance = go.Components.Create<MapInstance>( false );
		instance.UseMapFromLaunch = false;
		instance.MapName = map;
		instance.EnableCollision = true;
		instance.Enabled = true;

		_ours = instance;
		Log.Info( $"ClientMapLoader: host sent no MapInstance; loading {map} on this client" );
	}

	/// <summary>Client: keep the local player from falling while the map isn't there yet.</summary>
	void HoldUntilMapLoaded()
	{
		if ( _released || !Networking.IsActive || Networking.IsHost )
			return;

		var mapLoaded = Scene.GetAllComponents<MapInstance>().Any( x => x.IsLoaded );
		if ( mapLoaded || (_holding && _sinceHold > MaxHoldSeconds) )
		{
			_released = true;
			if ( _holding )
				Log.Info( mapLoaded
					? $"ClientMapLoader: map loaded, released the local player after {_sinceHold.Relative:0.0}s"
					: $"ClientMapLoader: no map after {MaxHoldSeconds}s, released the local player anyway" );
			return;
		}

		var local = Scene.GetAllComponents<Player>().FirstOrDefault( p => p.IsLocalPlayer );
		if ( local is null )
			return;

		if ( !_holding )
		{
			_holding = true;
			_holdPosition = local.WorldPosition;
			_sinceHold = 0;
		}

		local.WorldPosition = _holdPosition;
		if ( local.Controller?.Body is { } body )
			body.Velocity = Vector3.Zero;
	}

	void RespawnLocalPlayer()
	{
		_respawned = true;

		var spawns = Scene.GetAllComponents<SpawnPoint>().ToArray();
		if ( spawns.Length == 0 )
			return;

		var local = Scene.GetAllComponents<Player>().FirstOrDefault( p => p.IsLocalPlayer );
		if ( local is null )
			return;

		// A player who rejoined mid-sentence was spawned in a jail cell (LawSystem); leave them there.
		if ( local.PlayerData?.IsJailed == true )
			return;

		var spawn = Game.Random.FromArray( spawns );
		local.GameObject.WorldPosition = spawn.WorldPosition + Vector3.Up * 16f;
		Log.Info( $"ClientMapLoader: map loaded, moved the local player to {spawn.GameObject.Name} at {spawn.WorldPosition}" );
	}
}
