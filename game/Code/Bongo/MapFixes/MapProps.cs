using Sandbox;

/// <summary>
/// Whether an object is part of the loaded map rather than something a player spawned (an ATM, a till, a gas pump
/// or a phone booth from the spawn menu is not the map's).
///
/// The map's objects sit under a <see cref="MapInstance"/> on clients, the editor host and the dedicated server (the
/// server's is named by the Workshop id, 3840731227; on revision 465976 its car dealers, fuel pumps and gun licence
/// clerk were all found this way, devbox log 2026-12-16). With no MapInstance in the scene at all, anything a player
/// didn't spawn counts as the map's: every spawn path (props, entities, mounts, dupes) tags the object
/// <c>removable</c> and gives it an <see cref="Ownable"/>.
/// </summary>
public static class MapProps
{
	static Scene _checkedScene;
	static float _checkedAt = -1f;
	static bool _sceneHasMap;

	public static bool IsMapObject( GameObject go )
	{
		if ( !go.IsValid() )
			return false;

		if ( go.GetComponentInParent<MapInstance>( true ) is not null )
			return true;

		if ( SceneHasMapInstance( go.Scene ) )
			return false;

		var root = go.Root;
		if ( root.Tags.Has( "removable" ) )
			return false;

		return go.GetComponentInParent<Ownable>( true ) is null && root.Components.Get<Ownable>( FindMode.EverythingInSelfAndDescendants ) is null;
	}

	/// <summary>Asked once a frame per scene: the scans call <see cref="IsMapObject"/> for thousands of renderers.</summary>
	static bool SceneHasMapInstance( Scene scene )
	{
		if ( scene is null )
			return false;

		if ( scene != _checkedScene || _checkedAt != Time.Now )
		{
			_checkedScene = scene;
			_checkedAt = Time.Now;
			_sceneHasMap = scene.GetAllComponents<MapInstance>().Any();
		}

		return _sceneHasMap;
	}
}
