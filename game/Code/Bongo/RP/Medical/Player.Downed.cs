/// <summary>
/// bongo.game: the downed state of a live body (docs/jobs-medic-downed.md, section 3). On the Player rather than
/// PlayerData because it belongs to this body: a new body after a death or a jail respawn starts clean, and nothing
/// has to remember to clear it. Host writes, everyone reads. Times are <see cref="Time.Now"/> on the host, the clock
/// LawSystem's wanted and jail timers use. DownedSystem runs the rules.
/// </summary>
public sealed partial class Player
{
	/// <summary>
	/// Alive at 1 HP until revived or dead: crawling slowly, crouched (<see cref="DownedMoveMode"/>), or with
	/// <see cref="DownedSystem.Crawl"/> off sitting in a <see cref="DownedChair"/> where they fell.
	/// </summary>
	[Sync( SyncFlags.FromHost )] public bool IsDowned { get; internal set; }

	/// <summary>When they bleed out and die.</summary>
	[Sync( SyncFlags.FromHost )] public float BleedOutAt { get; internal set; }

	/// <summary>The bleed-out time they were given when they went down, for the HUD's draining line.</summary>
	[Sync( SyncFlags.FromHost )] public float BleedOutDuration { get; internal set; }

	/// <summary>When they may give up.</summary>
	[Sync( SyncFlags.FromHost )] public float GiveUpAt { get; internal set; }

	/// <summary>Who put them down, for the HUD. Null for the world.</summary>
	[Sync( SyncFlags.FromHost )] public string DownedByName { get; internal set; }

	/// <summary>When they were last revived: a lethal hit within <see cref="DownedSystem.DownGrace"/> kills outright.</summary>
	[Sync( SyncFlags.FromHost )] public float RevivedAt { get; internal set; } = -100000f;

	/// <summary>Host: when they went down, for the finish-off grace (<see cref="DownedSystem.FinishGrace"/>).</summary>
	internal float DownedAt { get; set; } = -100000f;

	/// <summary>Host: a hit inside the finish-off grace was already logged for this downing (once, not per pellet).</summary>
	internal bool GraceHitLogged { get; set; }

	/// <summary>
	/// Host: how each NPC that was hostile to this body regarded it before it went down. DownedSystem sets them
	/// Neutral toward the downed player and puts these back on a revive.
	/// </summary>
	internal Dictionary<Sandbox.Npcs.BaseNpc, Sandbox.Npcs.Relationship> NpcStancesBeforeDown { get; } = new();

	/// <summary>Host: whoever put them down, for the kill credit when they bleed out.</summary>
	internal GameObject DownedBy { get; set; }

	/// <summary>Host: the chair holding the body.</summary>
	internal DownedChair DownedChair { get; set; }

	/// <summary>Host: what they held when they went down, drawn again on a revive.</summary>
	internal BaseCombatWeapon WeaponBeforeDown { get; set; }

	public float BleedOutSecondsLeft => IsDowned ? MathF.Max( 0f, BleedOutAt - Time.Now ) : 0f;
	public float GiveUpSecondsLeft => IsDowned ? MathF.Max( 0f, GiveUpAt - Time.Now ) : 0f;
	public bool CanGiveUp => IsDowned && Time.Now >= GiveUpAt;

	/// <summary>Owner: held the give-up key long enough.</summary>
	[Rpc.Host]
	public void RequestGiveUp()
	{
		if ( Rpc.Caller != Network.Owner ) return;
		DownedSystem.GiveUp( this );
	}

	/// <summary>Owner: started holding use on a downed player (revive or book). The host picks what it does.</summary>
	[Rpc.Host]
	public void RequestDownedHold( GameObject target )
	{
		if ( Rpc.Caller != Network.Owner || !target.IsValid() ) return;
		DownedSystem.Current?.StartHold( this, target.GetComponent<Player>() );
	}

	/// <summary>Owner: buys a supply from the shop (a first-aid kit).</summary>
	[Rpc.Host]
	public void RequestBuySupply( string id )
	{
		if ( Rpc.Caller != Network.Owner ) return;
		ShopCatalog.TryBuySupply( this, id );
	}

	/// <summary>Owner: let go of use.</summary>
	[Rpc.Host]
	public void RequestDownedHoldStop()
	{
		if ( Rpc.Caller != Network.Owner ) return;
		DownedSystem.Current?.StopHold( this );
	}
}
