using Sandbox.UI;

namespace Bongo.UI;

/// <summary>
/// One point in the world drawn on this client's screen by <see cref="WorldMarkerPanel"/>: an icon, a
/// short title, an optional detail line and the distance. Off screen it sits on the screen edge with an
/// arrow pointing the way. Client-only: each system decides who sees what and adds markers on the
/// clients that should see them (911 calls do it from a host RPC filtered to responders).
/// </summary>
public sealed class WorldMarker
{
	/// <summary>Unique per marker, with the owner's prefix: "911:3", "car:mine".</summary>
	public string Key { get; init; }

	public Vector3 Position { get; set; }

	/// <summary>Material icon name.</summary>
	public string Icon { get; set; } = "place";

	/// <summary>Bold, beside the distance: "911 #3".</summary>
	public string Title { get; set; }

	/// <summary>Smaller second line, or null: "Joe: shots at the gas station".</summary>
	public string Detail { get; set; }

	public Color Color { get; set; } = Color.White;

	/// <summary>Drawn faded: someone else has it in hand.</summary>
	public bool Dim { get; set; }

	public bool ShowDistance { get; set; } = true;
}

/// <summary>
/// bongo: the client's world markers, and the screen panel that draws them (created here on every
/// client, so nothing else has to). A general piece: 911 calls are its first user; a "your car is here"
/// marker, medic callouts, the mayor marker or patrol points are a <see cref="Set"/> each
/// (docs/jobs-government.md, "Markers"). Per scene, so editor play restarts start empty.
/// </summary>
public sealed class WorldMarkers : GameObjectSystem<WorldMarkers>, ISceneStartup
{
	readonly Dictionary<string, WorldMarker> _markers = new( StringComparer.Ordinal );

	/// <summary>Bumps on every add, change or removal, for the panel's redraw check.</summary>
	public int Revision { get; private set; }

	public IReadOnlyCollection<WorldMarker> All => _markers.Values;

	public WorldMarkers( Scene scene ) : base( scene )
	{
	}

	void ISceneStartup.OnClientInitialize()
	{
		if ( Application.IsDedicatedServer )
			return;

		var ui = Scene.CreateObject();
		ui.Name = "Bongo World Markers";
		ui.NetworkMode = NetworkMode.Never;
		ui.Components.Create<ScreenPanel>();
		ui.Components.Create<WorldMarkerPanel>();
	}

	/// <summary>Adds the marker, or replaces the one with the same key.</summary>
	public void Set( WorldMarker marker )
	{
		if ( marker is null || string.IsNullOrEmpty( marker.Key ) )
			return;

		_markers[marker.Key] = marker;
		Revision++;
	}

	public bool Remove( string key )
	{
		if ( string.IsNullOrEmpty( key ) || !_markers.Remove( key ) )
			return false;

		Revision++;
		return true;
	}

	/// <summary>Removes every marker whose key starts with <paramref name="prefix"/> ("911:").</summary>
	public int RemovePrefix( string prefix )
	{
		var keys = _markers.Keys.Where( x => x.StartsWith( prefix, StringComparison.Ordinal ) ).ToList();
		foreach ( var key in keys )
			_markers.Remove( key );

		if ( keys.Count > 0 )
			Revision++;

		return keys.Count;
	}
}
