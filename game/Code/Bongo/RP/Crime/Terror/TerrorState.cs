using Sandbox;

/// <summary>
/// bongo.game: host-owned, networked state of the city's terrorist attacks (the <see cref="CrimeState"/> pattern), for
/// the terrorists' HUD line and the wheel: when the next attack may start, and the attack in progress, if any. One
/// attack at a time, city-wide. Times are the host's <see cref="Time.Now"/>. <see cref="TerrorSystem"/> writes it.
/// </summary>
public sealed class TerrorState : Component
{
	/// <summary>When the next attack may start. 0 (or past) means one may start now.</summary>
	[Sync( SyncFlags.FromHost )] public float NextAttackAt { get; set; }

	[Sync( SyncFlags.FromHost )] public bool Active { get; set; }

	/// <summary>The attacker's connection id while <see cref="Active"/>.</summary>
	[Sync( SyncFlags.FromHost )] public Guid AttackerId { get; set; }

	[Sync( SyncFlags.FromHost )] public string AttackerName { get; set; }

	/// <summary>Where it started: a door area's name ("the bank", "near the hospital") or "the city".</summary>
	[Sync( SyncFlags.FromHost )] public string Place { get; set; }

	[Sync( SyncFlags.FromHost )] public float StartedAt { get; set; }
	[Sync( SyncFlags.FromHost )] public float EndsAt { get; set; }

	public static TerrorState Current => Game.ActiveScene?.Get<TerrorState>();

	public float CooldownLeft => MathF.Max( 0f, NextAttackAt - Time.Now );
	public float AttackSecondsLeft => Active ? MathF.Max( 0f, EndsAt - Time.Now ) : 0f;
	public bool IsReady => !Active && CooldownLeft <= 0f;

	public static TerrorState Create( Scene scene )
	{
		var go = scene.CreateObject();
		go.Name = "Terror state";
		var state = go.Components.Create<TerrorState>();
		go.NetworkSpawn( null );
		go.Network.SetOwnerTransfer( OwnerTransfer.Fixed );
		return state;
	}
}
