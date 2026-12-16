using Sandbox;

/// <summary>
/// bongo.game: one capture point's synced state (the <see cref="TerrorState"/> pattern, one networked object per
/// point). <see cref="GangSystem"/> owns the rules on the host and writes these; every client draws the flag, the ring
/// and the HUD from them. Lost states (a map cleanup) are re-created by the host from its own copy.
/// </summary>
public sealed class TurfPointState : Component
{
	[Sync( SyncFlags.FromHost )] public string PointId { get; set; }

	/// <summary>"the cinema parking lot".</summary>
	[Sync( SyncFlags.FromHost )] public string Title { get; set; }

	/// <summary>Order on the HUD.</summary>
	[Sync( SyncFlags.FromHost )] public int Index { get; set; }

	/// <summary>The ground at the flag.</summary>
	[Sync( SyncFlags.FromHost )] public Vector3 Position { get; set; }

	[Sync( SyncFlags.FromHost )] public float Radius { get; set; }

	/// <summary>A <see cref="Gang"/>: who holds it.</summary>
	[Sync( SyncFlags.FromHost )] public int Owner { get; set; }

	/// <summary>A <see cref="Gang"/>: who is filling the capture bar (never the owner), or 0.</summary>
	[Sync( SyncFlags.FromHost )] public int Capturer { get; set; }

	/// <summary>The capture bar, 0 to 1, for <see cref="Capturer"/>.</summary>
	[Sync( SyncFlags.FromHost )] public float Progress { get; set; }

	/// <summary>Both gangs have someone alive in the zone: the bar is paused.</summary>
	[Sync( SyncFlags.FromHost )] public bool Contested { get; set; }

	public Gang OwnerGang => (Gang)Owner;
	public Gang CapturerGang => (Gang)Capturer;

	/// <summary>Someone's bar is on it (filling, paused or draining).</summary>
	public bool UnderAttack => Capturer != 0 && Progress > 0f;

	/// <summary>Inside the zone: horizontal distance within the radius, and within <paramref name="height"/> up or down.</summary>
	public bool Contains( Vector3 point, float height ) =>
		MathF.Abs( point.z - Position.z ) <= height && point.WithZ( 0 ).Distance( Position.WithZ( 0 ) ) <= Radius;

	public static TurfPointState Create( Scene scene, string id )
	{
		var go = scene.CreateObject();
		go.Name = $"Turf point ({id})";
		go.Flags |= GameObjectFlags.NotSaved;
		var state = go.Components.Create<TurfPointState>();
		state.PointId = id;
		go.NetworkSpawn( null );
		go.Network.SetOwnerTransfer( OwnerTransfer.Fixed );
		return state;
	}
}
