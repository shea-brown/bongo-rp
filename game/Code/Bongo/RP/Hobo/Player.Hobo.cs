using Sandbox.UI;

/// <summary>
/// The Hobo's cough (2026-12-13: "a really nasty like hacking cough"), from /cough, the hold-C wheel's "Cough"
/// slice or now and then after a long drag on the cigarette. Host: job and cooldown
/// (<see cref="HoboExtras.CoughCooldown"/>), then <see cref="HoboFx.HostCough"/> plays it at the hobo for everyone.
/// </summary>
public sealed partial class Player
{
	[Sync( SyncFlags.FromHost )] public float HoboCoughReadyAt { get; private set; }

	/// <summary>Owner: ask to cough. <paramref name="fromCigarette"/>: a drag set it off, so stay quiet if it can't.</summary>
	[Rpc.Host]
	public void RequestCough( bool fromCigarette )
	{
		if ( Rpc.Caller != Network.Owner ) return;

		var why = TryCough();
		if ( why is not null && !fromCigarette && Network.Owner is { } to )
			Notices.SendNotice( to, "block", Color.Orange, why, 3 );
	}

	/// <summary>Host: coughs if this player may, else says why not.</summary>
	internal string TryCough()
	{
		if ( !Networking.IsHost ) return "Only the host decides that.";
		if ( !HoboExtras.IsHobo( PlayerData ) ) return "Only hobos have that cough (/hobo).";
		if ( Health <= 0f || IsDowned ) return "You can't cough right now.";

		if ( Time.Now < HoboCoughReadyAt )
			return $"Catch your breath first ({MathF.Ceiling( HoboCoughReadyAt - Time.Now )} s).";

		HoboCoughReadyAt = Time.Now + MathF.Max( 0f, HoboExtras.CoughCooldown );
		HoboFx.HostCough( this );
		return null;
	}

	/// <summary>Every peer: whether this player could cough now (for the wheel's slice).</summary>
	public bool CanHoboCough => HoboExtras.IsHobo( PlayerData ) && Time.Now >= HoboCoughReadyAt && Health > 0f && !IsDowned;
}
