using Sandbox;

/// <summary>
/// Host-owned, networked: which of the map's street fixtures (<see cref="WorldReact"/>) are knocked down right now,
/// for every peer and late joiners. A key is the fixture's model and rounded position, built the same way on every
/// peer; a value is <see cref="Knocked"/>, <see cref="Spraying"/> (a hydrant still throwing water) or
/// <see cref="Burst"/> (a bench or bin hit hard enough to burst: clients play the debris once). A fixture that isn't
/// listed is standing.
/// </summary>
public sealed class WorldReactState : Component
{
	public const int Knocked = 1;
	public const int Spraying = 2;
	public const int Burst = 3;

	[Sync( SyncFlags.FromHost )] public NetDictionary<string, int> Fixtures { get; set; } = new();

	/// <summary>Bumped by the host on every change, so peers look again only when something happened.</summary>
	[Sync( SyncFlags.FromHost )] public int Version { get; set; }

	public static WorldReactState Create( Scene scene )
	{
		var go = scene.CreateObject();
		go.Name = "World react state";
		var state = go.Components.Create<WorldReactState>();
		go.NetworkSpawn();
		return state;
	}

	/// <summary>Host: set a fixture's state (0 stands it back up).</summary>
	public void Set( string key, int value )
	{
		if ( !Networking.IsHost || string.IsNullOrEmpty( key ) )
			return;

		Fixtures.TryGetValue( key, out var current );
		if ( current == value )
			return;

		if ( value == 0 )
			Fixtures.Remove( key );
		else
			Fixtures[key] = value;

		Version++;
	}

	public int Get( string key ) => key is not null && Fixtures.TryGetValue( key, out var value ) ? value : 0;
}
