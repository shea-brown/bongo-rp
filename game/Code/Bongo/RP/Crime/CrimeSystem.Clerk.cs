/// <summary>
/// bongo.game: shooting a shop clerk (docs/jobs-crime-and-trade.md, "Built: clerk"). 2026-12-14, after
/// robbing a gas station: "I accidentally shot the guy, which I think I feel like you should be able to do ... if you
/// shoot them, then like maybe you're just shit out of luck. Or I guess maybe the money drops, you could grab it";
/// and on how much: "not all the cash though ... if the guy was only like forty percent of the way through, then it
/// only drops forty percent."
///
/// Clerks are built from code on every peer and never networked (<see cref="ShopNpc"/>), so a client's bullet can't
/// name one to the host and they have no <see cref="Component.IDamageable"/>. Instead the host checks each shot it
/// hears (the weapon's attack event, the same one hold-ups use, Crime/CrimeSystem.Gunpoint.cs): a gun's aim ray that
/// passes within <see cref="ClerkHitRadius"/> of his body (a vertical line from shins to head), within
/// <see cref="ClerkHitRange"/>, with nothing solid in between, is a hit. <see cref="ClerkHits"/> hits (within
/// <see cref="ClerkHitMemory"/> seconds of each other) kill him. Anyone's gun counts, not just criminals'.
///
/// On his death, host: the synced <see cref="CrimeState.DeadClerks"/> entry (every peer ragdolls its own copy of him,
/// Crime/ShopNpc.Robbery.cs); a robbery at his register ends with the bag so far (its pay times its progress) dropped
/// on the counter as a <see cref="MoneyStack"/> anyone can pick up, and the robbery's cooldowns as if it had
/// finished; outside a robbery he drops <see cref="ClerkKillCash"/> (0: nothing); his store closes like a robbed one;
/// the shooter is wanted for "Killed the clerk at ..."; police and medics get a shots-fired call. He's back when his
/// store reopens (or after <see cref="ClerkRespawnMinutes"/> when no store closes: the supermarket cashier has no
/// register). While his store is closed after a robbery (he's cowering, then gone) shots don't reach him.
/// </summary>
public sealed partial class CrimeSystem
{
	[ConVar( "bongo.rp.clerk_hits", HostTuning, Help = "Shop clerks: how many hits from a gun kill a clerk (1 = one shot)." )]
	public static int ClerkHits { get; set; } = 2;

	[ConVar( "bongo.rp.clerk_hit_radius", HostTuning, Help = "Shop clerks: a shot whose aim passes this close (units) to the clerk's body counts as a hit." )]
	public static float ClerkHitRadius { get; set; } = 13f;

	[ConVar( "bongo.rp.clerk_hit_range", HostTuning, Help = "Shop clerks: the furthest (units) a shot can hit a clerk from." )]
	public static float ClerkHitRange { get; set; } = 4000f;

	[ConVar( "bongo.rp.clerk_hit_memory", HostTuning, Help = "Shop clerks: seconds a hit is remembered; a clerk not hit again within it starts over." )]
	public static float ClerkHitMemory { get; set; } = 60f;

	[ConVar( "bongo.rp.clerk_kill_cash", HostTuning, Help = "Shop clerks: cash dropped when a clerk is killed outside a robbery (0: nothing; in a robbery the bag so far drops)." )]
	public static int ClerkKillCash { get; set; } = 0;

	[ConVar( "bongo.rp.clerk_respawn_minutes", HostTuning, Help = "Shop clerks: minutes until a killed clerk is back when no store closes for him (a clerk without a register, or bongo.rp.store_closed_minutes 0). Otherwise he's back when his store reopens." )]
	public static float ClerkRespawnMinutes { get; set; } = 7f;

	[ConVar( "bongo.rp.clerk_corpse_push", HostTuning, Help = "Shop clerks: how hard (units per second) the killing shot throws his body." )]
	public static float ClerkCorpsePush { get; set; } = 120f;

	// what every peer shows (Crime/ShopNpc.Robbery.cs): replicated, so clients draw what the server is set to

	const ConVarFlags ClerkVisual = ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.Saved;

	[ConVar( "bongo.rp.clerk_corpse_seconds", ClerkVisual, Help = "Shop clerks: seconds a killed clerk's body lies there before it's cleared (he's back when his store reopens)." )]
	public static float ClerkCorpseSeconds { get; set; } = 45f;

	[ConVar( "bongo.rp.clerk_hands_up_seconds", ClerkVisual, Help = "Hold-ups: seconds the clerk keeps his hands up when first threatened before he starts emptying the till." )]
	public static float ClerkHandsUpSeconds { get; set; } = 1.5f;

	[ConVar( "bongo.rp.clerk_flinch_seconds", ClerkVisual, Help = "Hold-ups: seconds the clerk cowers when a shot first hurries him, before he goes back to the till (faster)." )]
	public static float ClerkFlinchSeconds { get; set; } = 0.6f;

	[ConVar( "bongo.rp.clerk_till_cycle", ClerkVisual, Help = "Hold-ups: seconds per handful of cash from the drawer to the counter at the normal pace (a hurried clerk is bongo.rp.rob_shot_boost times faster)." )]
	public static float ClerkTillCycle { get; set; } = 1.4f;

	[ConVar( "bongo.rp.clerk_till_step", ClerkVisual, Help = "Hold-ups: how far (units) the clerk steps toward the register to reach the drawer. Tune if his hands fall short or he clips the counter." )]
	public static float ClerkTillStep { get; set; } = 10f;

	[ConVar( "bongo.rp.clerk_bundles", ClerkVisual, Help = "Hold-ups: cash bundles stacked on the counter when the bag is full (they appear as it fills). 0: none." )]
	public static int ClerkBundles { get; set; } = 10;

	/// <summary>The clerk's body, as a vertical line from shins to the top of the head (feet are hidden by the counter anyway).</summary>
	const float BodyLow = 12f, BodyHigh = 68f, BodyStep = 4f;

	readonly Dictionary<string, (int Count, float LastAt)> _clerkHits = new();

	// ---- every peer ----

	/// <summary>A clerk's key in <see cref="CrimeState.DeadClerks"/>: his rounded map x and y (his height comes from a floor trace on each peer, so it's left out).</summary>
	public static string ClerkKey( ShopNpc clerk ) =>
		clerk.IsValid() ? $"clerk:{(int)MathF.Round( clerk.WorldPosition.x )},{(int)MathF.Round( clerk.WorldPosition.y )}" : null;

	/// <summary>Every peer: this clerk's death, or null while he's alive.</summary>
	public static CrimeState.DeadClerk DeadClerkFor( ShopNpc clerk )
	{
		var state = CrimeState.Current;
		if ( !state.IsValid() || state.DeadClerks.Count == 0 || !clerk.IsValid() ) return null;
		return state.GetDeadClerk( ClerkKey( clerk ) );
	}

	// ---- host ----

	/// <summary>How close a ray passes to the clerk's body line, and the nearest point on it; false when he's behind it or out of range.</summary>
	static bool RayNearBody( Ray ray, ShopNpc clerk, float range, out float miss, out Vector3 point )
	{
		miss = float.MaxValue;
		point = default;
		var found = false;

		for ( var height = BodyLow; height <= BodyHigh; height += BodyStep )
		{
			var at = clerk.WorldPosition + Vector3.Up * height;
			if ( !RayNear( ray, at, range, out _, out var m ) || m >= miss ) continue;
			miss = m;
			point = at;
			found = true;
		}

		return found;
	}

	/// <summary>
	/// Host, from <see cref="OnGunfire"/>: whether this shot hit a clerk, counting it; true when it killed him. The
	/// nearest clerk the ray hits counts, if nothing solid stands between the gun and him.
	/// </summary>
	bool CheckClerkHit( Player player, BaseCombatWeapon weapon )
	{
		if ( ClerkHits <= 0 ) return false;

		var ray = weapon.AimRay;
		ShopNpc hit = null;
		var hitPoint = Vector3.Zero;
		var nearest = float.MaxValue;

		foreach ( var clerk in Clerks() )
		{
			if ( clerk.IsDead || ClosedLeftAt( clerk.WorldPosition ) > 0f ) continue;
			if ( !RayNearBody( ray, clerk, ClerkHitRange, out var miss, out var point ) || miss > ClerkHitRadius ) continue;

			var distance = ray.Position.Distance( point );
			if ( distance >= nearest ) continue;
			if ( !ClearLine( player, ray.Position, point, clerk.GameObject ) ) continue;

			hit = clerk;
			hitPoint = point;
			nearest = distance;
		}

		if ( hit is null ) return false;

		var key = ClerkKey( hit );
		var count = _clerkHits.TryGetValue( key, out var was ) && Time.Now - was.LastAt <= ClerkHitMemory ? was.Count + 1 : 1;
		_clerkHits[key] = (count, Time.Now);

		Log.Info( $"[Crime] {player.PlayerData?.DisplayName ?? player.GameObject.Name} hit {hit.DisplayName} at {PlaceFor( hit )} ({count}/{ClerkHits})" );
		if ( count < ClerkHits ) return false;

		var push = (hitPoint - ray.Position).WithZ( 0f ).Normal * MathF.Max( 0f, ClerkCorpsePush );
		KillClerk( hit, player.PlayerData, push );
		return true;
	}

	/// <summary>Where a clerk works, for wanted reasons and alarms: his register's place, else his door area, else "a store".</summary>
	string PlaceFor( ShopNpc clerk )
	{
		if ( RegisterForClerk( clerk ) is { } register ) return register.Place ?? "a store";
		var area = DoorRules.ForScene( Scene )?.FindArea( clerk.WorldPosition )?.Name;
		return string.IsNullOrWhiteSpace( area ) ? "a store" : area;
	}

	/// <summary>
	/// Host: the clerk dies. Ends a robbery at his register (the bag so far drops on the counter), closes his store,
	/// makes <paramref name="killer"/> wanted, calls it in. <paramref name="push"/> throws his ragdoll on every peer.
	/// </summary>
	public void KillClerk( ShopNpc clerk, PlayerData killer, Vector3 push )
	{
		if ( !Networking.IsHost || !clerk.IsValid() || clerk.IsDead ) return;

		var state = EnsureState();
		if ( !state.IsValid() ) return;

		var key = ClerkKey( clerk );
		_clerkHits.Remove( key );

		var register = RegisterForClerk( clerk );
		var place = PlaceFor( clerk );

		// the robbery at his register is over: the bag so far spills on the counter ("if the guy was only like
		// forty percent of the way through, then it only drops forty percent"), and it cools as a finished one would
		var robbery = _active.Values.FirstOrDefault( x => x.Clerk == clerk || (register is not null && x.Register == register) );
		var cash = 0;
		if ( robbery is not null )
		{
			cash = robbery.Register.IsTaco ? 0 : (int)MathF.Floor( RobberyPay() * Math.Clamp( robbery.Progress, 0f, 1f ) );
			_active.Remove( robbery.Register.Key );
			state.ClearRobbery( robbery.Register.Key );
			state.SetReadyAt( robbery.Register.Key, Time.Now + RegisterCooldown );
			_serverReadyAt = Time.Now + ServerCooldown;
			if ( robbery.Robber.IsValid() )
				_robberReadyAt[robbery.Robber.SteamId] = Time.Now + RobberCooldown;

			if ( robbery.Robber != killer )
				Tell( robbery.Robber, "block", Color.Orange, "Robbery over: someone shot the clerk.", 4f );
		}
		else
		{
			cash = Math.Max( 0, ClerkKillCash );
		}

		// his store shuts as a robbed one does; he's back when it opens (or after his own timer when none closes)
		var backAt = Time.Now + MathF.Max( 0.1f, ClerkRespawnMinutes ) * 60f;
		if ( register is not null && !register.IsTaco && StoreClosedMinutes > 0f )
		{
			CloseStore( register );
			backAt = Time.Now + MathF.Max( state.ClosedLeft( register.Key ), 1f );
		}

		state.SetDeadClerk( key, Time.Now, backAt, push );

		if ( cash > 0 )
		{
			// where the clerk was stacking the bag (ShopNpc.BundleSpot: beside the register, to his right), not inside the register
			var at = clerk.WorldPosition + clerk.WorldRotation.Forward * 24f + Vector3.Up * 40f;
			if ( register is not null )
			{
				var toClerk = (clerk.WorldPosition - register.Position).WithZ( 0f );
				toClerk = toClerk.Length < 1f ? -clerk.WorldRotation.Forward : toClerk.Normal;
				at = register.Position + toClerk * 5f - clerk.WorldRotation.Left * 16f + Vector3.Up * 6f;
			}

			if ( !MoneyStack.TrySpawnAt( at, cash ) )
				Log.Warning( $"[Crime] couldn't drop the clerk's {cash} at {place}" );
		}

		if ( killer.IsValid() )
		{
			killer.SetWanted( $"Killed the clerk at {place}" );
			Tell( killer, "warning", Color.Red, cash > 0
				? $"You killed the clerk. {MoneyFormatter.Format( cash )} spilled on the counter: grab it and go!"
				: robbery is not null ? "You killed the clerk before he'd bagged anything. Nothing to take." : "You killed the clerk.", 5f );
		}

		EmergencyCalls.Current?.PlaceAlarm( "Shots fired", $"The clerk at {place} has been shot", clerk.WorldPosition );

		foreach ( var other in Online )
		{
			if ( other == killer || other.Player is not { } body || !body.IsValid() ) continue;
			if ( body.WorldPosition.Distance( clerk.WorldPosition ) > WitnessReach ) continue;
			Tell( other, "warning", Color.Red, $"Shots fired: the clerk at {place} is down!", 5f );
		}

		Log.Info( $"[Crime] {killer?.SteamId} {killer?.DisplayName ?? "nobody"} killed {clerk.DisplayName} at {place} ({(robbery is not null ? $"robbery at {(int)(robbery.Progress * 100f)}%" : "no robbery")}, {cash} dropped, back in {JobManager.FormatCooldown( backAt - Time.Now )})" );
	}

	/// <summary>Host, about once a second: clerks whose time is up stand up again.</summary>
	void TickDeadClerks()
	{
		var state = CrimeState.Current;
		if ( !state.IsValid() || state.DeadClerks.Count == 0 ) return;

		foreach ( var key in state.DeadClerks.Keys.ToList() )
		{
			if ( state.GetDeadClerk( key ) is not null ) continue;
			state.ClearDeadClerk( key );
			_clerkHits.Remove( key );
			Log.Info( $"[Crime] {key} back at work" );
		}
	}

	/// <summary>Host, for /crimetest killclerk: the nearest living clerk within reach dies as if this player shot him.</summary>
	internal bool KillClerkNear( PlayerData data, float reach, out string why )
	{
		why = null;
		var player = data.IsValid() ? data.Player : null;
		if ( !player.IsValid() ) { why = "You need to be alive for that."; return false; }

		var clerk = Clerks()
			.Where( x => !x.IsDead && x.WorldPosition.Distance( player.WorldPosition ) <= reach )
			.OrderBy( x => x.WorldPosition.Distance( player.WorldPosition ) )
			.FirstOrDefault();
		if ( clerk is null ) { why = $"No living shop clerk within {(int)reach}."; return false; }

		var push = (clerk.WorldPosition - player.WorldPosition).WithZ( 0f ).Normal * MathF.Max( 0f, ClerkCorpsePush );
		KillClerk( clerk, data, push );
		return true;
	}
}
