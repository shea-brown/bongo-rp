using System.Linq;
using System.Threading.Tasks;
using Sandbox;

/// <summary>
/// Pressing Play in the editor loads <see cref="Map"/> (Rockford) instead of the scene's own flatgrass, so we
/// can start a session himself (2026-12-06). Editor play mode only: a server or a client always gets the map
/// it was launched with, and <c>bongo.editor.map ""</c> gives the scene's own map back.
///
/// The scene's MapInstance has UseMapFromLaunch on, and in the editor there's no launch map, so it falls back to
/// its MapName. Before the play scene loads, an empty <see cref="LaunchArguments.Map"/> is filled in, and the
/// MapInstance loads Rockford straight away: the host then spawns on Rockford's spawn points as it would on a
/// server. If the launch map was read before this ran (the MapInstance is loading something else), the map is
/// switched once it's found and the local player respawned on the new map.
/// </summary>
public sealed class EditorStartMap : GameObjectSystem<EditorStartMap>, ISceneLoadingEvents
{
	[ConVar( "bongo.editor.map", ConVarFlags.Saved, Help = "Map editor Play loads (a package ident like emrald.rockford); empty uses the scene's own map." )]
	public static string Map { get; set; } = "emrald.rockford";

	bool _filledLaunchMap;
	bool _checked;
	bool _switched;
	bool _respawned;
	MapInstance _instance;
	RealTimeSince _sinceStart;

	public EditorStartMap( Scene scene ) : base( scene )
	{
		if ( !Application.IsEditor || scene.IsEditor || Application.IsHeadless || Application.IsDedicatedServer )
			return;

		Listen( Stage.StartUpdate, 0, Tick, "EditorStartMap" );
	}

	static bool Wanted( Scene scene ) =>
		Application.IsEditor && !scene.IsEditor && !Networking.IsClient && !string.IsNullOrWhiteSpace( Map );

	void ISceneLoadingEvents.BeforeLoad( Scene scene, SceneLoadOptions options )
	{
		if ( !Wanted( scene ) || !string.IsNullOrWhiteSpace( LaunchArguments.Map ) )
			return;

		LaunchArguments.Map = Map.Trim();
		_filledLaunchMap = true;
		Log.Info( $"EditorStartMap: editor Play loads {LaunchArguments.Map} (bongo.editor.map)" );
	}

	void Tick()
	{
		if ( !_checked )
			CheckMap();

		if ( _instance is null || !_instance.IsValid() || !_instance.IsLoaded )
			return;

		// the launch map was ours: hand LaunchArguments back clean once the map is in
		if ( _filledLaunchMap )
		{
			_filledLaunchMap = false;
			if ( LaunchArguments.Map == Map.Trim() )
				LaunchArguments.Map = null;
		}

		if ( _switched && !_respawned )
		{
			_respawned = true;
			_ = RespawnLocalAsync();
		}
	}

	void CheckMap()
	{
		if ( _sinceStart < 0.2f )
			return;

		_instance = Scene.GetAllComponents<MapInstance>().FirstOrDefault();
		if ( _instance is null )
		{
			if ( _sinceStart > 10f )
				_checked = true; // a scene with no map: nothing to do
			return;
		}

		_checked = true;

		if ( !Wanted( Scene ) || _filledLaunchMap )
			return;

		var map = Map.Trim();
		var loading = _instance.UseMapFromLaunch && !string.IsNullOrWhiteSpace( LaunchArguments.Map ) ? LaunchArguments.Map : _instance.MapName;
		if ( loading == map )
			return;

		// the map was picked before BeforeLoad ran (or it never did): switch now and respawn once it's in
		_instance.UseMapFromLaunch = false;
		_instance.MapName = map;
		_switched = true;
		Log.Info( $"EditorStartMap: switched editor Play from {loading} to {map} (bongo.editor.map)" );
	}

	/// <summary>Host: a fresh body on the new map's spawn points (moving the old one froze the view, DEVELOPING.md).</summary>
	static async Task RespawnLocalAsync()
	{
		var manager = GameManager.Current;
		var data = PlayerData.For( Connection.Local );
		if ( manager is null || !data.IsValid() || !Networking.IsHost )
			return;

		Player.FindLocalPlayer()?.GameObject.Destroy();

		for ( var i = 0; i < 50; i++ )
		{
			await GameTask.DelaySeconds( 0.1f );
			if ( !Player.FindLocalPlayer().IsValid() && manager.SpawnPlayer( data, force: true ).IsValid() )
				return;
		}

		Log.Warning( "EditorStartMap: couldn't respawn the local player on the new map" );
	}
}
