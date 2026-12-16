using Sandbox;

/// <summary>
/// The host's time of day, synced to every client. One per scene, made and run by <see cref="DayNight"/> on the
/// host; clients only read it. The host pushes its hour once a second (<see cref="Stamp"/> counts the pushes) with
/// the rates it runs at, and each client carries the hour forward from the last push on its own, so the sun moves
/// every frame without a value sent every frame.
/// </summary>
public sealed class DayNightClock : Component
{
	/// <summary>The host's hour (0 to 24) at its last push.</summary>
	[Sync( SyncFlags.FromHost )] public float SyncedHour { get; set; }

	/// <summary>Game hours per second of game time while the sun is up.</summary>
	[Sync( SyncFlags.FromHost )] public float DayRate { get; set; }

	/// <summary>Game hours per second of game time while the sun is down.</summary>
	[Sync( SyncFlags.FromHost )] public float NightRate { get; set; }

	[Sync( SyncFlags.FromHost )] public bool Paused { get; set; }

	/// <summary>Bumps on every push, so a client knows to start again from <see cref="SyncedHour"/>.</summary>
	[Sync( SyncFlags.FromHost )] public int Stamp { get; set; }

	/// <summary>Host: a new networked clock in <paramref name="scene"/>.</summary>
	internal static DayNightClock Create( Scene scene )
	{
		var go = scene.CreateObject();
		go.Name = "Day Night Clock";
		var clock = go.Components.Create<DayNightClock>();
		go.NetworkSpawn();
		return clock;
	}
}
