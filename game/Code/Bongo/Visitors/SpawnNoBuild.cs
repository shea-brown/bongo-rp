using Sandbox.UI;

namespace Sandbox;

/// <summary>
/// No spawning props, entities or dupes in the spawn area (2026-12-14: "we probably need to make it to where
/// people can't spawn stuff in spawn"). The area is the box round the map's <see cref="SpawnPoint"/>s grown by
/// <see cref="Margin"/> on every side; staff (<see cref="Staff.IsStaff"/>) are exempt. Host only.
/// </summary>
public sealed class SpawnNoBuild : GameObjectSystem<SpawnNoBuild>, Global.ISpawnEvents
{
	[ConVar( "bongo.spawn_nobuild_margin", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Inches round the spawn points where players can't spawn things (0 turns it off). Staff are exempt." )]
	public static float Margin { get; set; } = 600f;

	BBox? _area;
	int _points = -1;

	public SpawnNoBuild( Scene scene ) : base( scene ) { }

	/// <summary>The no-build box, or null with no spawn points (rebuilt when the number of spawn points changes, e.g. after a map load).</summary>
	public BBox? Area
	{
		get
		{
			var points = Scene.GetAllComponents<SpawnPoint>().ToList();
			if ( points.Count != _points )
			{
				_points = points.Count;
				_area = null;
				foreach ( var p in points )
					_area = _area is { } box ? box.AddPoint( p.WorldPosition ) : new BBox( p.WorldPosition, p.WorldPosition );
			}

			if ( _area is not { } area || Margin <= 0f ) return null;
			return new BBox( area.Mins - new Vector3( Margin, Margin, 64f ), area.Maxs + new Vector3( Margin, Margin, 400f ) );
		}
	}

	public static bool Contains( Scene scene, Vector3 position ) =>
		scene?.GetSystem<SpawnNoBuild>()?.Area is { } area && area.Contains( position );

	void Global.ISpawnEvents.OnSpawn( Global.ISpawnEvents.SpawnData e )
	{
		if ( !Networking.IsHost || e.Cancelled || e.Player is null ) return;
		if ( !Contains( Scene, e.Transform.Position ) || Staff.IsStaff( e.Player ) ) return;

		e.Cancelled = true;
		Notices.SendNotice( e.Player, "block", Color.Red, "You can't spawn things at spawn. Head out into the city first.", 3 );
	}
}
