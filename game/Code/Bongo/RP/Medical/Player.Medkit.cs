/// <summary>bongo.game: the medkit's door to the host (<see cref="MedkitSystem"/>). The host checks job, weapon, reach and timing itself.</summary>
public sealed partial class Player
{
	/// <summary>When this medic's medkit is ready again after a full heal (<see cref="MedkitSystem.Cooldown"/>). Host's <see cref="Time.Now"/>.</summary>
	[Sync( SyncFlags.FromHost )] public float MedkitReadyAt { get; internal set; }

	/// <summary>
	/// Owner, a medic holding the medkit: heal <paramref name="target"/> (a player's body), or themselves when
	/// <paramref name="self"/>. Sent again every half second while held; the host ends a heal that stops hearing it.
	/// </summary>
	[Rpc.Host]
	public void RequestMedkitHeal( GameObject target, bool self )
	{
		if ( Rpc.Caller != Network.Owner ) return;
		var patient = self ? this : target.IsValid() ? target.GetComponent<Player>() : null;
		if ( !self && !patient.IsValid() ) return;
		MedkitSystem.Current?.Request( this, patient, self );
	}

	/// <summary>Owner: let go of the medkit, or looked away.</summary>
	[Rpc.Host]
	public void RequestMedkitStop()
	{
		if ( Rpc.Caller != Network.Owner ) return;
		MedkitSystem.Current?.Stop( this );
	}
}
