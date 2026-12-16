/// <summary>
/// bongo.game: holding a store up at gunpoint, GTA style (docs/jobs-crime-and-trade.md, "Built: robbery rework").
/// 2026-12-13: the register hold "isn't very satisfying ... I like the GTA one where you shoot around them to
/// intimidate them while they're getting the cash for you".
///
/// Host only. A criminal with a gun out who keeps it on a shop clerk for <see cref="AimStartSeconds"/> (or fires a
/// shot past him) starts robbing the register beside him, from anywhere within <see cref="GunpointRange"/> with a
/// clear line to him. While the gun stays on him the bag fills at the register pace (<see cref="RobSeconds"/>); a shot
/// within <see cref="ShotRadius"/> of him hurries him (<see cref="ShotBoost"/> times faster for
/// <see cref="ShotBoostSeconds"/>). Take the gun off him and it stalls: after <see cref="AlarmGrace"/> he hits the
/// alarm, after <see cref="StallSeconds"/> the robbery fails. With the gun on him the alarm still goes after
/// <see cref="AlarmDelay"/> (someone saw). Shots reach the host as the weapon's attack event
/// (<see cref="Player"/>'s <see cref="BaseCombatWeapon.IEvents"/>, Crime/Player.Crime.cs); the aim is the weapon's
/// <see cref="BaseCombatWeapon.AimRay"/>, which the host has for every holder. Clerks are <see cref="ShopNpc"/>s, built
/// on every peer including the host (<see cref="FoodSystem.Npcs"/>).
/// </summary>
public sealed partial class CrimeSystem
{
	const ConVarFlags HostTuning = ConVarFlags.Server | ConVarFlags.Saved;

	[ConVar( "bongo.rp.rob_gunpoint_range", HostTuning, Help = "Hold-ups: how far from the clerk (units) a robber can hold him up at gunpoint. Past 1.5 times this the robbery fails." )]
	public static float GunpointRange { get; set; } = 600f;

	[ConVar( "bongo.rp.rob_aim_radius", HostTuning, Help = "Hold-ups: how close to the clerk's chest or head (units, plus a little per distance) the aim must pass to count as threatening him." )]
	public static float AimRadius { get; set; } = 32f;

	[ConVar( "bongo.rp.rob_aim_seconds", HostTuning, Help = "Hold-ups: seconds of aiming at a clerk before the hold-up starts (a passing aim doesn't)." )]
	public static float AimStartSeconds { get; set; } = 0.75f;

	[ConVar( "bongo.rp.rob_shot_radius", HostTuning, Help = "Hold-ups: a shot passing within this many units of the clerk intimidates him (starts a hold-up, or hurries one)." )]
	public static float ShotRadius { get; set; } = 250f;

	[ConVar( "bongo.rp.rob_shot_boost", HostTuning, Help = "Hold-ups: how much faster the clerk fills the bag just after a shot near him (2 = twice as fast)." )]
	public static float ShotBoost { get; set; } = 2f;

	[ConVar( "bongo.rp.rob_shot_seconds", HostTuning, Help = "Hold-ups: seconds a shot near the clerk keeps him hurrying (and counts as threatening him)." )]
	public static float ShotBoostSeconds { get; set; } = 3f;

	[ConVar( "bongo.rp.rob_alarm_delay", HostTuning, Help = "Hold-ups: seconds into a hold-up before the alarm goes off even with the gun on the clerk. 0: at the start, like the register hold." )]
	public static float AlarmDelay { get; set; } = 8f;

	[ConVar( "bongo.rp.rob_alarm_grace", HostTuning, Help = "Hold-ups: seconds without a gun on the clerk before he hits the alarm." )]
	public static float AlarmGrace { get; set; } = 1.5f;

	[ConVar( "bongo.rp.rob_stall_seconds", HostTuning, Help = "Hold-ups: seconds without a gun on the clerk before the robbery fails." )]
	public static float StallSeconds { get; set; } = 10f;

	/// <summary>How often a refused hold-up tells the robber why (the aim scan asks again and again).</summary>
	const float RefuseNoticeSeconds = 8f;

	/// <summary>Chest and head heights on a standing clerk, the points the aim and the line of sight test.</summary>
	const float ChestHeight = 48f, HeadHeight = 64f;

	/// <summary>The aim cone widens this much per unit of distance (about 3 degrees), so a far aim needn't be pixel-perfect.</summary>
	const float AimSlope = 0.05f;

	readonly Dictionary<long, float> _aimSince = new();
	readonly Dictionary<long, float> _refusedAt = new();

	// ---- every peer: who stands behind which register ----

	/// <summary>The shop clerks in this scene (every peer builds the same ones).</summary>
	public static IEnumerable<ShopNpc> Clerks() =>
		FoodSystem.Current?.Npcs.Where( x => x.IsValid() ) ?? Enumerable.Empty<ShopNpc>();

	/// <summary>The register a clerk tends: the nearest robbable one within <see cref="ClerkReach"/> (never the taco place's), or null.</summary>
	public Register RegisterForClerk( ShopNpc clerk )
	{
		if ( !clerk.IsValid() ) return null;

		Register best = null;
		var bestDistance = ClerkReach;
		foreach ( var register in _registers )
		{
			if ( register.IsTaco ) continue;
			var distance = register.Position.Distance( clerk.WorldPosition );
			if ( distance > bestDistance ) continue;
			best = register;
			bestDistance = distance;
		}

		return best;
	}

	/// <summary>The clerk behind a register, or null.</summary>
	public ShopNpc ClerkFor( Register register )
	{
		if ( register is null || register.IsTaco ) return null;
		return Clerks()
			.Where( x => !x.IsDead && x.WorldPosition.Distance( register.Position ) <= ClerkReach )
			.OrderBy( x => x.WorldPosition.Distance( register.Position ) )
			.FirstOrDefault();
	}

	/// <summary>Where a robber has to point: the clerk's chest, or the register when nobody stands at it.</summary>
	static Vector3 ThreatPoint( Robbery robbery ) =>
		robbery.Clerk.IsValid() ? robbery.Clerk.WorldPosition + Vector3.Up * ChestHeight : robbery.Register.Position;

	// ---- host: the aim and the shots ----

	/// <summary>The gun in this player's hands (anything that fires bullets), or null.</summary>
	static BaseCombatWeapon HeldGun( Player player )
	{
		var weapon = player.IsValid() ? player.GetComponent<PlayerInventory>()?.ActiveWeapon : null;
		return weapon is BaseBulletWeapon && weapon.IsValid() ? weapon : null;
	}

	/// <summary>How far a ray passes from a point, and how far along it; false when the point is behind it or past <paramref name="range"/>.</summary>
	static bool RayNear( Ray ray, Vector3 point, float range, out float along, out float miss )
	{
		var to = point - ray.Position;
		along = Vector3.Dot( to, ray.Forward );
		miss = float.MaxValue;
		if ( along <= 0f || along > range ) return false;

		miss = (to - ray.Forward * along).Length;
		return true;
	}

	/// <summary>Nothing solid between the gun and the point, other than the clerk himself.</summary>
	bool ClearLine( Player player, Vector3 from, Vector3 to, GameObject target )
	{
		var trace = Scene.Trace.Ray( from, to )
			.IgnoreGameObjectHierarchy( player.GameObject )
			.WithoutTags( "player", "playercontroller", "trigger", "debris" )
			.Run();

		if ( !trace.Hit ) return true;
		if ( target.IsValid() && trace.GameObject.IsValid() && trace.GameObject.Root == target.Root ) return true;
		return trace.Distance >= from.Distance( to ) - 12f;
	}

	/// <summary>Whether this player's gun points at the clerk (chest or head), within range, with a clear line to him.</summary>
	bool IsAimingAt( Player player, BaseCombatWeapon gun, ShopNpc clerk, float radius, float range )
	{
		if ( gun is null || !clerk.IsValid() ) return false;

		var ray = gun.AimRay;
		foreach ( var height in new[] { ChestHeight, HeadHeight } )
		{
			var point = clerk.WorldPosition + Vector3.Up * height;
			if ( !RayNear( ray, point, range, out var along, out var miss ) ) continue;
			if ( miss > radius + along * AimSlope ) continue;
			if ( ClearLine( player, ray.Position, point, clerk.GameObject ) ) return true;
		}

		return false;
	}

	/// <summary>Whether the robber is still holding the clerk up (a gun on him; on the register when nobody stands at it).</summary>
	bool IsThreatening( Player player, Robbery robbery )
	{
		var gun = HeldGun( player );
		if ( gun is null ) return false;

		// once it's going, a little looser, so a wobbling aim doesn't flicker it
		if ( robbery.Clerk.IsValid() )
			return IsAimingAt( player, gun, robbery.Clerk, AimRadius * 1.5f, GunpointRange * 1.25f );

		return RayNear( gun.AimRay, robbery.Register.Position, GunpointRange * 1.25f, out var along, out var miss )
			&& miss <= AimRadius * 1.5f + along * AimSlope;
	}

	/// <summary>Host: a hold-up, telling the robber why not at most every few seconds.</summary>
	bool TryStartGunpoint( PlayerData data, Register register, ShopNpc clerk )
	{
		var quiet = _refusedAt.TryGetValue( data.SteamId, out var at ) && Time.Now - at < RefuseNoticeSeconds;
		var started = TryStart( data, register, clerk, gunpoint: true, quiet );
		if ( !started && !quiet ) _refusedAt[data.SteamId] = Time.Now;
		return started;
	}

	/// <summary>Host, every tick: a criminal who keeps a gun on a clerk long enough holds the store up.</summary>
	void TickGunpointStarts( float delta )
	{
		var clerks = Clerks().ToList();
		if ( clerks.Count == 0 || _registers.Count == 0 )
		{
			_aimSince.Clear();
			return;
		}

		foreach ( var data in Online )
		{
			var id = data.SteamId;
			var player = data.Player;

			if ( !IsCriminal( data ) || IsRobbing( data ) || data.IsJailed || !player.IsValid() || player.Health <= 0 || player.IsDowned )
			{
				_aimSince.Remove( id );
				continue;
			}

			var gun = HeldGun( player );
			ShopNpc target = null;
			if ( gun is not null )
			{
				foreach ( var clerk in clerks )
				{
					if ( clerk.IsDead || clerk.WorldPosition.Distance( player.WorldPosition ) > GunpointRange ) continue;
					if ( ClosedLeftAt( clerk.WorldPosition ) > 0f ) continue; // gone home after the last robbery
					if ( !IsAimingAt( player, gun, clerk, AimRadius, GunpointRange ) ) continue;
					target = clerk;
					break;
				}
			}

			if ( target is null )
			{
				_aimSince.Remove( id );
				continue;
			}

			var aimed = (_aimSince.TryGetValue( id, out var so ) ? so : 0f) + delta;
			if ( aimed < AimStartSeconds )
			{
				_aimSince[id] = aimed;
				continue;
			}

			_aimSince.Remove( id );
			if ( RegisterForClerk( target ) is { } register )
				TryStartGunpoint( data, register, target );
		}
	}

	/// <summary>
	/// Host: this player fired a gun (the weapon's attack event, once per volley). A shot that hits a clerk (anyone's)
	/// hurts him, and enough of them kill him (Crime/CrimeSystem.Clerk.cs). A criminal's shot past a clerk intimidates
	/// him: it hurries a hold-up that's running, or starts one.
	/// </summary>
	public void OnGunfire( Player player, BaseCombatWeapon weapon )
	{
		if ( !Networking.IsHost || weapon is not BaseBulletWeapon || !player.IsValid() ) return;

		// a hit that kills him ends any robbery there; nothing left to intimidate
		if ( CheckClerkHit( player, weapon ) ) return;

		var data = player.PlayerData;
		if ( !IsCriminal( data ) ) return;

		var ray = weapon.AimRay;
		var robbery = _active.Values.FirstOrDefault( x => x.Robber == data );
		if ( robbery is not null )
		{
			if ( RayNear( ray, ThreatPoint( robbery ), GunpointRange * 1.5f, out _, out var miss ) && miss <= ShotRadius )
				robbery.LastShotAt = Time.Now;
			return;
		}

		foreach ( var clerk in Clerks() )
		{
			if ( clerk.IsDead || clerk.WorldPosition.Distance( player.WorldPosition ) > GunpointRange ) continue;
			if ( ClosedLeftAt( clerk.WorldPosition ) > 0f ) continue;
			var chest = clerk.WorldPosition + Vector3.Up * ChestHeight;
			if ( !RayNear( ray, chest, GunpointRange, out _, out var miss ) || miss > ShotRadius ) continue;
			if ( RegisterForClerk( clerk ) is not { } register ) continue;

			// he has to see who's shooting: a stray shot from outside the store doesn't start a hold-up
			if ( !ClearLine( player, player.EyeTransform.Position, chest, clerk.GameObject )
				&& !ClearLine( player, player.EyeTransform.Position, clerk.WorldPosition + Vector3.Up * HeadHeight, clerk.GameObject ) ) continue;

			if ( TryStartGunpoint( data, register, clerk ) && _active.TryGetValue( register.Key, out var started ) )
				started.LastShotAt = Time.Now;
			return;
		}
	}
}
