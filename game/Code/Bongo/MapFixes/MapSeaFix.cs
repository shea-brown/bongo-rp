using System.Linq;
using Sandbox;

/// <summary>
/// bongo.game: switches off the "Sea" the map loader builds on Rockford (2026-12-13, s&box 26.12.11): an endless water
/// plane at z 192 with a swim volume and underwater effects, above Rockford's streets (about z 0 to 60), so the whole
/// city was flooded and players drowned ("yo i just spawned in and the map is flooded"). It appeared after an editor
/// restart that evening and isn't ours; Rockford's own water was its "Water Network" (Red Snail's Water Tool 2), already
/// off in MapObjectFixes because its code no longer loads. Runs on every peer, the host and a dedicated server included,
/// since the swim volume is gameplay, not just looks. Rockford only; other maps keep their sea.
/// </summary>
public sealed class MapSeaFix : GameObjectSystem<MapSeaFix>
{
	/// <summary>
	/// Rockford, by package ident and by Workshop item id. Clients load scene maps by the id the host sent
	/// (ClientMapLoader: <see cref="LaunchArguments.Map"/> is "3840731227"), so matching only the ident missed every
	/// client on the dedicated server (2026-12-15, revision 465941: "still water").
	/// </summary>
	static readonly string[] Maps = { "emrald.rockford", "3840731227" };

	RealTimeSince _sinceCheck;
	bool _foundOnce;
	bool _loggedMiss;

	public MapSeaFix( Scene scene ) : base( scene )
	{
		if ( scene.IsEditor ) return;
		Listen( Stage.StartUpdate, 0, Tick, "MapSeaFix" );
	}

	static bool IsFloodedMap( string name )
	{
		if ( string.IsNullOrWhiteSpace( name ) ) return false;
		// "emrald.rockford#123" style versioned idents count too
		var bare = name.Split( '#' )[0].Trim();
		return Maps.Contains( bare, System.StringComparer.OrdinalIgnoreCase );
	}

	void Tick()
	{
		// the loader can add it after IsLoaded: keep looking, twice a second until the first one, then every 5 s
		if ( _sinceCheck < ( _foundOnce ? 5f : 0.5f ) ) return;
		_sinceCheck = 0;

		var maps = Scene.GetAllComponents<MapInstance>().ToList();
		string mapName;

		if ( maps.Count > 0 )
		{
			// editor host and clients: a MapInstance holds the map
			var map = maps.FirstOrDefault( x => x.IsLoaded && IsFloodedMap( x.MapName ) );
			if ( map is null ) return;
			mapName = map.MapName;
		}
		else
		{
			// dedicated server: the scene map is loaded without a MapInstance, so go by the launch map
			if ( !IsFloodedMap( LaunchArguments.Map ) ) return;
			mapName = LaunchArguments.Map;
		}

		// anywhere in the scene: under the MapInstance on clients, wherever the server's load puts it
		var seas = Scene.GetAllObjects( true ).Where( x => x.Name == "Sea" && x.Enabled ).ToList();
		foreach ( var sea in seas )
		{
			sea.Enabled = false;
			_foundOnce = true;
			Log.Info( $"MapSeaFix: switched off the loader's Sea on {mapName} (it floods the streets)" );
		}

		if ( seas.Count == 0 && !_foundOnce && !_loggedMiss && _sinceStart > 60f )
		{
			_loggedMiss = true;
			Log.Info( $"MapSeaFix: {mapName} loaded but no Sea found after 60 s ({maps.Count} MapInstance(s))" );
		}
	}

	RealTimeSince _sinceStart = 0;
}
