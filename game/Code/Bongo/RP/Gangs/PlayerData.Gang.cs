/// <summary>
/// bongo.game: the Mob Boss's gang (Gangs/Gang.cs). Gangsters get their gang from their job; the boss picks one
/// (<c>/gang red|blue</c>), or is given the smaller gang when he takes the job. 0 for everyone else. Host writes.
/// </summary>
public sealed partial class PlayerData
{
	/// <summary>A <see cref="Gang"/> as an int: 0 none, 1 Red, 2 Blue. Only counts while this player is the Mob Boss.</summary>
	[Sync( SyncFlags.FromHost )] public int BossGang { get; internal set; }

	/// <summary>Host: when the boss was given or last switched gangs (<see cref="Time.Now"/>), for <c>bongo.turf.boss_choice_seconds</c>.</summary>
	internal float BossGangChangedAt { get; set; } = -1e6f;

	/// <summary>Host: the boss has used his one switch since taking the job.</summary>
	internal bool BossGangSwitched { get; set; }
}
