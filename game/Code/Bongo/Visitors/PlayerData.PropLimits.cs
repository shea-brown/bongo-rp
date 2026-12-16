/// <summary>
/// bongo.game: how many things a player has out, for the spawn menu readout (<see cref="Bongo.Visitors.PropLimitHud"/>).
/// Written by the host (<see cref="PropLimits"/>) once a second and after each spawn; the limits themselves are
/// replicated settings, so clients read those directly.
/// </summary>
public sealed partial class PlayerData
{
	[Sync( SyncFlags.FromHost )] public int OwnedProps { get; internal set; }
	[Sync( SyncFlags.FromHost )] public int OwnedBlocks { get; internal set; }
	[Sync( SyncFlags.FromHost )] public int OwnedConstraints { get; internal set; }
	[Sync( SyncFlags.FromHost )] public int OwnedBalloons { get; internal set; }
	[Sync( SyncFlags.FromHost )] public int OwnedLights { get; internal set; }
	[Sync( SyncFlags.FromHost )] public int OwnedEntities { get; internal set; }

	/// <summary>Host: set the counts, touching only the ones that changed.</summary>
	internal void SetPropCounts( int props, int blocks, int constraints, int balloons, int lights, int entities )
	{
		if ( OwnedProps != props ) OwnedProps = props;
		if ( OwnedBlocks != blocks ) OwnedBlocks = blocks;
		if ( OwnedConstraints != constraints ) OwnedConstraints = constraints;
		if ( OwnedBalloons != balloons ) OwnedBalloons = balloons;
		if ( OwnedLights != lights ) OwnedLights = lights;
		if ( OwnedEntities != entities ) OwnedEntities = entities;
	}
}
