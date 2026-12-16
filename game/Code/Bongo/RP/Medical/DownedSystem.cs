using Bongo.RP.UI;
using Sandbox.Movement;
using Sandbox.UI;

/// <summary>
/// bongo.game: downed and revive, first slice (docs/jobs-medic-downed.md, build steps 1, 3 and 5 in part).
/// A hit that would kill puts the player down instead: alive at 1 HP, crawling slowly and crouched
/// (<see cref="DownedMoveMode"/>; with <see cref="Crawl"/> off, sitting in a <see cref="DownedChair"/> where they
/// fell), weapons holstered, NPCs no longer hostile to them. They bleed out after <see cref="BleedOutTime"/>, may give
/// up after <see cref="GiveUpTime"/> (<see cref="GiveUpTimeNoMedic"/> with no medic on), and after
/// <see cref="FinishGrace"/> any further damage finishes them (the finisher becomes wanted for murder when the
/// victim wasn't wanted). A Medic revives in 4 s at 50 HP; anyone with a first-aid kit in 8 s at 20 HP, using the
/// kit; police book a downed wanted player into jail in 4 s.
///
/// Host: the rules, the timers and the holds. Every client: creates the HUD (DownedHud). The client's input (hold
/// use, hold jump) is <see cref="DownedClient"/>.
///
/// Built on Player.OnDamage's own hook: at under 1 HP it raises IDamageable.IEvents.OnDying, and a cancelled death
/// leaves the player at 1 HP. No Facepunch file is changed.
/// </summary>
public sealed class DownedSystem : GameObjectSystem<DownedSystem>, ISceneStartup, Component.IDamageable.IEvents, Global.IPlayerEvents, Global.ISpawnEvents
{
	public const string MedicJobPath = "bongo/rp/jobs/medic.jobdef";

	public const float MedkitSeconds = 4f;
	public const float MedkitHealth = 50f;
	public const float FirstAidKitSeconds = 8f;
	public const float FirstAidKitHealth = 20f;
	public const float BookSeconds = 4f;

	/// <summary>
	/// Seconds the downed player holds jump to give up: 5 since 2026-12-10, so the tunnel and phaser have time to build
	/// ("the phaser is good i think we should make it play out a bit longer", then "make it 5"). Was 2.
	/// </summary>
	public const float GiveUpHoldSeconds = 5f;

	/// <summary>How far a helper may be from the body, host side (client reach is shorter, plus lag).</summary>
	const float MaxHoldDistance = 170f;

	/// <summary>How far a crawling target may move during a revive or book hold before it cancels.</summary>
	const float HoldMoveSlack = 48f;

	// Tags on the host's own kills, so OnDying lets them through.
	internal const string BleedOutTag = "bongo_bleedout";
	internal const string GiveUpTag = "bongo_giveup";

	[Title( "Downed State" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 20 )]
	[ConVar( "bongo.rp.downed", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Lethal damage puts players down (alive at 1 HP, revivable) instead of killing them." )]
	public static bool Enabled { get; set; } = true;

	[Title( "Bleed-out Time" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 21 ), Range( 30, 600 ), Step( 10 )]
	[ConVar( "bongo.rp.bleedout_time", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds a downed player lasts before they die." )]
	public static float BleedOutTime { get; set; } = 180f;

	[Title( "Give Up After" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 22 ), Range( 0, 300 ), Step( 5 )]
	[ConVar( "bongo.rp.giveup_time", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds before a downed player may give up, with a medic on duty." )]
	public static float GiveUpTime { get; set; } = 60f;

	[Title( "Give Up After (No Medic)" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 23 ), Range( 0, 300 ), Step( 5 )]
	[ConVar( "bongo.rp.giveup_time_nomedic", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds before a downed player may give up, with no medic on duty." )]
	public static float GiveUpTimeNoMedic { get; set; } = 30f;

	[Title( "Overkill" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 24 ), Range( 0, 1000 ), Step( 10 )]
	[ConVar( "bongo.rp.down_overkill", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "A hit that leaves a player below minus this much health kills outright (rockets, car explosions)." )]
	public static float DownOverkill { get; set; } = 100f;

	/// <summary>
	/// Seconds after going down in which no damage can finish the player off (2026-12-09: an NPC's next round
	/// 0.1 s later, or the rest of a shotgun blast, finished him the moment he went down). After it, a finishing blow
	/// works as before. Not the same as <see cref="DownGrace"/>, which is about a second downing after a revive.
	/// </summary>
	[Title( "Finish-off Grace" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 25 ), Range( 0, 10 ), Step( 0.5f )]
	[ConVar( "bongo.rp.finish_grace", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds after going down in which damage is ignored, so the rest of a burst or a shotgun blast can't finish the player." )]
	public static float FinishGrace { get; set; } = 1.5f; // 2, then 1.5 (2026-12-15: "a hair shorter")

	[Title( "Second Down Grace" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 26 ), Range( 0, 900 ), Step( 10 )]
	[ConVar( "bongo.rp.down_grace", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds after a revive in which a lethal hit kills instead of downing." )]
	public static float DownGrace { get; set; } = 180f;

	/// <summary>
	/// We (2026-12-09): "more of a kind of crawl". On: a downed player moves slowly, crouched
	/// (<see cref="DownedMoveMode"/>). Off: the first slice's <see cref="DownedChair"/>, sitting still where they fell.
	/// </summary>
	[Title( "Downed Crawl" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 27 )]
	[ConVar( "bongo.rp.downed_crawl", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Downed players crawl slowly (crouched) instead of sitting still where they fell." )]
	public static bool Crawl { get; set; } = true;

	/// <summary>Crawl speed as a fraction of the player's walk speed (275: 0.17 is about 47 units a second; 2026-12-09, tuned live: 0.15 "a hair too slow", 0.3 and 0.2 too fast).</summary>
	[Title( "Downed Crawl Speed" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 28 ), Range( 0, 1 ), Step( 0.05f )]
	[ConVar( "bongo.rp.downed_crawl_speed", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Downed crawl speed as a fraction of walk speed." )]
	public static float CrawlSpeed { get; set; } = 0.17f;

	/// <summary>The pose, as BaseChair's AnimatorSitPose number: 6 is Ground (sitting_ground_03), 5 Kneeling, 7 GroundCrossed.</summary>
	[Title( "Downed Pose" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 29 ), Range( 0, 7 ), Step( 1 )]
	[ConVar( "bongo.rp.downed_pose", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Downed body pose, BaseChair.AnimatorSitPose: 4 KneelingOpen, 5 Kneeling, 6 Ground, 7 GroundCrossed." )]
	public static int DownedPose { get; set; } = (int)BaseChair.AnimatorSitPose.Ground;

	/// <summary>Degrees the downed body leans back: 0 sits up, 60 to 90 lies back on the ground (design doc candidate 1).</summary>
	[Title( "Downed Lean Back" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 30 ), Range( 0, 90 ), Step( 5 )]
	[ConVar( "bongo.rp.downed_lieback", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Degrees the downed body leans back from sitting. 0 sits up." )]
	public static float LieBack { get; set; } = 0f;

	public enum HoldAction
	{
		None,

		/// <summary>A Medic: 4 s, back at 50 HP.</summary>
		Medkit,

		/// <summary>Anyone with a kit: 8 s, back at 20 HP, the kit is used.</summary>
		FirstAidKit,

		/// <summary>Police on a wanted player: 4 s, then jail.</summary>
		Book,

		/// <summary>Nothing to help with: the hint says where to get a kit.</summary>
		NeedKit,

		/// <summary>An officer on a downed player who isn't wanted: <see cref="PoliceSearch.SearchSeconds"/>, then the search panel (Law/Search).</summary>
		Search,
	}

	sealed class Hold
	{
		public Player Target;
		public HoldAction Action;
		public float Seconds;
		public RealTimeSince Since;

		/// <summary>Where the target was when the hold started: they can crawl, and moving away cancels it.</summary>
		public Vector3 TargetStart;
	}

	readonly Dictionary<Player, Hold> _holds = new();
	RealTimeSince _sinceCheck;

	public DownedSystem( Scene scene ) : base( scene )
	{
		Listen( Stage.StartUpdate, 12, Tick, "DownedSystem.Tick" );
	}

	void ISceneStartup.OnClientInitialize()
	{
		if ( Application.IsDedicatedServer )
			return;

		// Its own screen panel, like LawSystem's.
		var ui = Scene.CreateObject();
		ui.Name = "Bongo Downed UI";
		ui.NetworkMode = NetworkMode.Never;
		ui.Components.Create<ScreenPanel>();
		ui.Components.Create<DownedHud>();
		ui.Components.Create<DownedHudRules>();
	}

	// ---- who's who ----

	public static bool IsMedic( PlayerData data )
	{
		if ( !data.IsValid() ) return false;

		return string.Equals( data.JobDefinitionPath, MedicJobPath, StringComparison.OrdinalIgnoreCase )
			|| string.Equals( data.CurrentJob?.Title, "Medic", StringComparison.OrdinalIgnoreCase );
	}

	/// <summary>Medics on duty, not counting <paramref name="except"/>.</summary>
	public static int MedicsOnline( PlayerData except = null ) =>
		PlayerData.All.Count( x => x.IsValid() && x != except && x.Network.Owner is not null && IsMedic( x ) );

	/// <summary>What holding use on <paramref name="target"/> does for <paramref name="helper"/>. Same answer on host and client.</summary>
	public static HoldAction GetAction( PlayerData helper, Player target )
	{
		if ( !helper.IsValid() || !target.IsValid() || !target.IsDowned || target.PlayerData == helper )
			return HoldAction.None;

		var data = target.PlayerData;
		if ( LawSystem.IsPolice( helper ) && data.IsValid() && data.IsWanted && !data.IsJailed )
			return HoldAction.Book;

		// bongo law: an officer searches a downed player who isn't wanted (seizing can make them wanted, then it's Book)
		if ( PoliceSearch.CanSearch( helper ) && data.IsValid() && !data.IsJailed )
			return HoldAction.Search;

		if ( IsMedic( helper ) )
			return HoldAction.Medkit;

		return helper.FirstAidKits > 0 ? HoldAction.FirstAidKit : HoldAction.NeedKit;
	}

	public static float SecondsFor( HoldAction action ) => action switch
	{
		HoldAction.Medkit => MedkitSeconds,
		HoldAction.FirstAidKit => FirstAidKitSeconds,
		HoldAction.Book => BookSeconds,
		HoldAction.Search => PoliceSearch.SearchSeconds,
		_ => 0f,
	};

	// ---- going down ----

	/// <summary>Superuser's slay (PlayerControllerActions.Kill tags its damage this way): an admin kill always lands.</summary>
	const string SlayTag = "superuser.slay";

	/// <summary>Host: inside the finish-off grace, which damage still goes through.</summary>
	static bool PassesGrace( Player player, DamageInfo damage )
	{
		if ( damage is null )
			return false;

		// ours (bleed-out, give-up) and an admin slay
		if ( damage.Tags.Contains( BleedOutTag ) || damage.Tags.Contains( GiveUpTag ) || damage.Tags.Contains( SlayTag ) )
			return true;

		// the die key: OnDying decides it (allowed only once they may give up)
		return damage.Damage >= float.MaxValue && damage.Attacker == player.GameObject;
	}

	public static bool InFinishGrace( Player player ) =>
		player.IsValid() && player.IsDowned && Time.Now - player.DownedAt < FinishGrace;

	/// <summary>
	/// Host: the finish-off grace. Every hit on a downed player in the first <see cref="FinishGrace"/> seconds is
	/// cancelled here, before Player.OnDamage takes any health, whatever the weapon: each OnDamage call of a
	/// volley (a shotgun's head and body pellets arrive as separate calls in the same frame, BaseCombatWeapon's
	/// MultiDamage), each round of a burst. Player has no OnTraceAttack of its own, so OnDamage is the only path.
	/// </summary>
	void Component.IDamageable.IEvents.OnDamaging( Component.IDamageable.DamageEvent e )
	{
		if ( !Networking.IsHost || e.Cancelled || !e.Victim.IsValid() )
			return;

		var player = e.Victim.GetComponent<Player>();
		if ( !InFinishGrace( player ) || PassesGrace( player, e.DamageInfo ) )
			return;

		e.Cancelled = true;
		LogGraceHit( player, e.Instigator );
	}

	static void LogGraceHit( Player player, GameObject instigator )
	{
		if ( player.GraceHitLogged )
			return;

		player.GraceHitLogged = true;
		var by = NameOf( instigator, player ) ?? instigator?.Name ?? "the world";
		Log.Info( $"[Downed] {player.RpName}: hit by {by} ignored, {Time.Now - player.DownedAt:0.00} s after going down (finish-off grace {FinishGrace:0.#} s; logged once per downing)." );
	}

	void Component.IDamageable.IEvents.OnDying( Component.IDamageable.DyingEvent e )
	{
		if ( !Networking.IsHost || e.Cancelled || !e.Victim.IsValid() )
			return;

		var player = e.Victim.GetComponent<Player>();
		if ( !player.IsValid() || !player.PlayerData.IsValid() )
			return;

		var damage = e.DamageInfo;
		var ours = damage is not null && (damage.Tags.Contains( BleedOutTag ) || damage.Tags.Contains( GiveUpTag ));

		// the die key (Player.KillSelf): float.MaxValue from the player themselves
		var selfKill = !ours && damage is not null && damage.Damage >= float.MaxValue && damage.Attacker == player.GameObject;

		if ( player.IsDowned )
		{
			if ( ours )
				return;

			if ( selfKill )
			{
				if ( player.CanGiveUp )
				{
					Log.Info( $"[Downed] {player.RpName} gave up (die key)." );
					return;
				}

				e.Cancelled = true;
				Notify( player, "timer", Color.Yellow, $"You can give up in {Clock( player.GiveUpSecondsLeft )}." );
				return;
			}

			// OnDamaging already cancels these; this catches a listener that un-cancelled one. At most 1 HP left.
			if ( InFinishGrace( player ) && !PassesGrace( player, damage ) )
			{
				e.Cancelled = true;
				LogGraceHit( player, e.Instigator );
				return;
			}

			Finished( player, e.Instigator );
			return;
		}

		if ( ours || selfKill || !Enabled )
			return;

		// Health is already down by the hit here
		if ( player.Health < -DownOverkill )
			return;

		if ( Time.Now - player.RevivedAt < DownGrace )
			return;

		if ( !player.Controller.IsValid() || player.Controller.Mode is MoveModeSwim )
			return;

		e.Cancelled = true;
		Down( player, e.Instigator );
	}

	/// <summary>
	/// Host: puts a living player down where they are. <paramref name="bleedSeconds"/> of 0 uses
	/// <see cref="BleedOutTime"/>. From OnDying, and from /down for testing.
	/// </summary>
	public static bool Down( Player player, GameObject attacker, float bleedSeconds = 0f )
	{
		if ( !Networking.IsHost || !player.IsValid() || player.IsDowned || !player.Controller.IsValid() || !player.PlayerData.IsValid() )
			return false;

		var now = Time.Now;
		var bleed = bleedSeconds > 0f ? bleedSeconds : BleedOutTime;
		var medics = MedicsOnline( player.PlayerData );
		var giveUp = medics > 0 ? GiveUpTime : GiveUpTimeNoMedic;

		// staff can give up at once (2026-12-15: "staff should be able to skip being downed")
		var staff = Staff.IsStaff( player.Network.Owner );
		if ( staff )
			giveUp = 0f;

		player.IsDowned = true;
		player.Health = 1f;
		player.DownedAt = now;
		player.GraceHitLogged = false;
		player.BleedOutDuration = bleed;
		player.BleedOutAt = now + bleed;
		player.GiveUpAt = now + MathF.Min( giveUp, bleed );
		player.DownedBy = attacker;
		player.DownedByName = NameOf( attacker, player );

		var inventory = player.GetComponent<PlayerInventory>();
		if ( inventory.IsValid() )
		{
			player.WeaponBeforeDown = inventory.ActiveWeapon;
			inventory.ForceHolster();
		}

		// Where the body goes: here, or beside the car they were sitting in (BaseChair's exit point; a seat with
		// none gives its own position).
		var position = player.WorldPosition;
		var seat = player.GetComponentInParent<BaseChair>();
		if ( seat.IsValid() )
			position = seat.FindBestExitPoint();

		if ( Crawl )
		{
			// Crawling: the owner's DownedMoveMode takes over once IsDowned arrives. Out of a seat first (a car):
			// Eject is BaseChair's host-only broadcast, and the owner stands up at the exit point.
			if ( seat.IsValid() )
				seat.Eject( player.Controller );
		}
		else
		{
			SpawnChair( player, position );
		}

		// NPCs stop shooting at them (2026-12-09)
		IgnoreByNpcs( player );

		var name = player.PlayerData.DisplayName;
		Notify( player, "personal_injury", Color.Red, staff
			? "You're down. Staff: hold jump to give up now."
			: medics > 0
			? $"You're down. {medics} medic{(medics == 1 ? "" : "s")} on duty. Give up in {Clock( giveUp )}."
			: $"You're down. No medic on duty. Give up in {Clock( giveUp )}." );

		// the life alert: every medic on duty hears about it
		foreach ( var medic in PlayerData.All.Where( x => x.IsValid() && x != player.PlayerData && x.Network.Owner is not null && IsMedic( x ) ) )
		{
			var metres = medic.Player.IsValid() ? (int)(medic.Player.WorldPosition.Distance( position ) * 0.0254f) : -1;
			var where = metres >= 0 ? $", {metres} m away" : "";
			Notices.SendNotice( medic.Network.Owner, "medical_services", Color.Orange, $"{name} is down{where}.", 6 );
		}

		Log.Info( $"[Downed] {name} down (by {player.DownedByName ?? "the world"}), bleeds out in {bleed:0} s." );
		return true;
	}

	/// <summary>Host, crawl off: the first slice's body, sitting still in a <see cref="DownedChair"/> on the floor at <paramref name="position"/>.</summary>
	static void SpawnChair( Player player, Vector3 position )
	{
		var floor = player.Scene.Trace.Ray( position + Vector3.Up * 32f, position + Vector3.Down * 256f )
			.IgnoreGameObjectHierarchy( player.GameObject.Root )
			.WithoutTags( "player", "ragdoll", "playercontroller", "trigger" )
			.Run();

		if ( floor.Hit )
			position = floor.EndPosition;

		var yaw = player.EyeTransform.Rotation.Angles().yaw;

		var go = new GameObject( true, $"Downed {player.RpName}" );
		go.Flags |= GameObjectFlags.NotSaved;
		go.WorldPosition = position;
		go.WorldRotation = Rotation.From( -LieBack, yaw, 0f );

		var chair = go.AddComponent<DownedChair>();
		chair.Pose = (BaseChair.AnimatorSitPose)Math.Clamp( DownedPose, 0, 7 );
		chair.LieBack = LieBack;
		chair.Yaw = yaw;
		go.NetworkSpawn();

		player.DownedChair = chair;
		_ = SeatAsync( player, chair );
	}

	// ---- NPCs leave downed players alone ----

	/// <summary>
	/// Host: every NPC hostile to this downed player regards them as Neutral instead, through the engine's own
	/// per-entity override (BaseNpc.SetRelationship( GameObject, ... ), which wins over the faction default and over
	/// the "you shot me" override BaseCombatNpc.OnDamaged sets). The NPC's senses then stop listing them as a
	/// visible hostile at the next scan (every 0.1 s): FireWeaponTask only fires while its target is in
	/// VisibleHostiles, CombatEngageSchedule ends 0.75 s after it drops out, and FindBestTarget never picks them.
	/// The old stance is kept for <see cref="RestoreNpcs"/>. Called on going down and from the tick, for NPCs that
	/// turned up since. NPCs sense the PlayerController's GameObject, which is the Player's.
	/// </summary>
	static void IgnoreByNpcs( Player player )
	{
		var npcs = player.Scene.GetSystem<Sandbox.Npcs.NpcSystem>()?.Npcs;
		if ( npcs is null )
			return;

		var target = player.GameObject;
		foreach ( var npc in npcs )
		{
			if ( !npc.IsValid() || player.NpcStancesBeforeDown.ContainsKey( npc ) )
				continue;

			var stance = npc.GetRelationship( target );
			if ( stance.Disposition != Sandbox.Npcs.Disposition.Hostile )
				continue;

			player.NpcStancesBeforeDown[npc] = stance;
			npc.SetRelationship( target, Sandbox.Npcs.Disposition.Neutral );
		}
	}

	/// <summary>
	/// Host, on a revive: the NPCs we calmed go back to how they saw this player. The override is cleared; if the
	/// faction default then differs from the old stance (it was an override, say from being shot), it's set again.
	/// </summary>
	static void RestoreNpcs( Player player )
	{
		var target = player.GameObject;
		foreach ( var (npc, stance) in player.NpcStancesBeforeDown )
		{
			if ( !npc.IsValid() )
				continue;

			npc.ClearRelationship( target );
			if ( npc.GetRelationship( target ) != stance )
				npc.SetRelationship( target, stance.Disposition, stance.Priority );
		}

		player.NpcStancesBeforeDown.Clear();
	}

	/// <summary>
	/// Host: sits the player in their chair. BaseChair.Sit is a host-only broadcast that runs on whoever it's sent
	/// to; EnterChair sends it to the player's owner, so do the same. Retried until the owner's parent change comes
	/// back, in case the chair's spawn hadn't arrived yet.
	/// </summary>
	static async Task SeatAsync( Player player, DownedChair chair )
	{
		for ( var attempt = 0; attempt < 6; attempt++ )
		{
			await GameTask.DelaySeconds( attempt == 0 ? 0.05f : 0.5f );

			if ( !player.IsValid() || !chair.IsValid() || !player.IsDowned || player.DownedChair != chair )
				return;

			if ( player.GameObject.Parent == chair.GameObject )
				return;

			var owner = player.Network.Owner;
			if ( owner is null || !player.Controller.IsValid() )
				return;

			using ( Rpc.FilterInclude( owner ) )
			{
				chair.Sit( player.Controller );
			}
		}

		if ( player.IsValid() && chair.IsValid() && player.GameObject.Parent != chair.GameObject )
			Log.Warning( $"[Downed] {player.RpName} never sat in their downed chair." );
	}

	/// <summary>Host: a downed player was hit again and is about to die.</summary>
	static void Finished( Player victim, GameObject instigator )
	{
		var finisher = instigator.IsValid() ? instigator.GetComponentInParent<Player>() : null;
		var victimData = victim.PlayerData;

		Log.Info( $"[Downed] {victimData.DisplayName} finished off by {(finisher.IsValid() ? finisher.RpName : instigator?.Name ?? "the world")}." );

		// We (2026-12-09): a downed player can be finished off, and the shooter is wanted for murder
		if ( !finisher.IsValid() || finisher == victim || !finisher.PlayerData.IsValid() || victimData.IsWanted )
			return;

		if ( !finisher.PlayerData.SetWanted( $"Murder of {victimData.DisplayName}", null, 0f, out var error ) )
			Log.Info( $"[Downed] {finisher.RpName} not made wanted: {error}" );
	}

	// ---- getting up or dying ----

	/// <summary>Host: back on their feet at <paramref name="health"/>, with everything they had. <paramref name="by"/> may be null (admin).</summary>
	public static bool Revive( Player player, Player by, float health )
	{
		if ( !Networking.IsHost || !player.IsValid() || !player.IsDowned )
			return false;

		player.IsDowned = false;
		player.RevivedAt = Time.Now;
		player.DownedBy = null;
		player.DownedByName = null;
		RestoreNpcs( player );
		player.Health = Math.Clamp( health, 1f, MathF.Max( 1f, player.MaxHealth ) );

		var chair = player.DownedChair.IsValid() ? player.DownedChair : player.GetComponentInParent<DownedChair>();
		player.DownedChair = null;

		// Eject is a host-only broadcast: every peer unparents, the owner stands up at the chair's spot.
		// The chair removes itself once it's empty.
		if ( chair.IsValid() && player.Controller.IsValid() )
			chair.Eject( player.Controller );

		var weapon = player.WeaponBeforeDown;
		player.WeaponBeforeDown = null;
		_ = RedrawAsync( player, weapon );

		Current?.ForgetHolds( player );

		var byName = by.IsValid() ? by.PlayerData?.DisplayName ?? by.RpName : null;
		Notify( player, "healing", Color.Green, byName is null ? $"You're back up ({player.Health:0} HP)." : $"Revived by {byName} ({player.Health:0} HP)." );
		if ( by.IsValid() && by != player )
			Notify( by, "healing", Color.Green, $"You revived {player.PlayerData?.DisplayName ?? player.RpName}." );

		Log.Info( $"[Downed] {player.RpName} revived by {byName ?? "admin"} at {player.Health:0} HP." );
		return true;
	}

	/// <summary>
	/// Host: draws what they held when they went down, once the seat has let go (PlayerInventory refuses to switch
	/// while seat-holstered).
	/// </summary>
	static async Task RedrawAsync( Player player, BaseCombatWeapon weapon )
	{
		if ( !weapon.IsValid() )
			return;

		for ( var attempt = 0; attempt < 30; attempt++ )
		{
			await GameTask.DelaySeconds( 0.1f );

			if ( !player.IsValid() || player.IsDowned || !weapon.IsValid() )
				return;

			var inventory = player.GetComponent<PlayerInventory>();
			if ( !inventory.IsValid() || !inventory.Weapons.Contains( weapon ) )
				return;

			if ( player.GetComponentInParent<ISitTarget>( false ) is not null || inventory.IsSeatHolstered )
				continue;

			if ( !inventory.ActiveWeapon.IsValid() )
				inventory.SwitchWeapon( weapon );

			return;
		}
	}

	/// <summary>Host: a downed player gives up (held jump, the die key or /giveup). Normal death and respawn.</summary>
	public static bool GiveUp( Player player )
	{
		if ( !Networking.IsHost || !player.IsValid() || !player.IsDowned )
			return false;

		if ( !player.CanGiveUp )
		{
			Notify( player, "timer", Color.Yellow, $"You can give up in {Clock( player.GiveUpSecondsLeft )}." );
			return false;
		}

		Log.Info( $"[Downed] {player.RpName} gave up." );
		Kill( player, GiveUpTag, player.GameObject );
		return true;
	}

	/// <summary>Host: out of time. The kill counts for whoever put them down, when that can hurt them.</summary>
	static void BleedOut( Player player )
	{
		Log.Info( $"[Downed] {player.RpName} bled out." );
		Notify( player, "personal_injury", Color.Red, "You bled out." );

		var by = player.DownedBy;
		var byPlayer = by.IsValid() ? by.GetComponentInParent<Player>() : null;

		// with PvP off, Player.OnDamage refuses damage blamed on another player, so the bleed-out would never land
		if ( !by.IsValid() || (byPlayer.IsValid() && byPlayer != player && !ServerSettings.AllowPvp) )
			by = player.GameObject;

		Kill( player, BleedOutTag, by );

		// still standing (god mode, a damage listener): try again as their own death
		if ( player.IsValid() && player.IsDowned && by != player.GameObject && player.Health >= 1f )
			Kill( player, BleedOutTag, player.GameObject );
	}

	/// <summary>Host: a death through Player.OnDamage, tagged so OnDying lets it through.</summary>
	static void Kill( Player player, string tag, GameObject attacker )
	{
		var damage = new DamageInfo( float.MaxValue, attacker.IsValid() ? attacker : player.GameObject, null );
		damage.Tags.Add( tag );
		player.OnDamage( damage );
	}

	// ---- holds: revive and book ----

	/// <summary>Host: <paramref name="helper"/> started holding use on <paramref name="target"/>.</summary>
	internal void StartHold( Player helper, Player target )
	{
		if ( !Networking.IsHost || !helper.IsValid() || !target.IsValid() || helper == target || helper.IsDowned )
			return;

		if ( helper.WorldPosition.Distance( target.WorldPosition ) > MaxHoldDistance )
			return;

		var action = GetAction( helper.PlayerData, target );
		if ( action == HoldAction.NeedKit )
		{
			Notify( helper, "medical_services", Color.Yellow, "You need a first-aid kit: M menu, Shop, Supplies." );
			return;
		}

		if ( action == HoldAction.None )
			return;

		_holds[helper] = new Hold { Target = target, Action = action, Seconds = SecondsFor( action ), Since = 0, TargetStart = target.WorldPosition };
	}

	internal void StopHold( Player helper )
	{
		if ( helper is not null )
			_holds.Remove( helper );
	}

	/// <summary>Host: drops every hold by or on this player.</summary>
	void ForgetHolds( Player player )
	{
		foreach ( var key in _holds.Where( x => x.Key == player || x.Value.Target == player ).Select( x => x.Key ).ToList() )
			_holds.Remove( key );
	}

	void TickHolds()
	{
		if ( _holds.Count == 0 )
			return;

		foreach ( var (helper, hold) in _holds.ToList() )
		{
			var target = hold.Target;
			if ( !helper.IsValid() || helper.IsDowned || !target.IsValid() || !target.IsDowned
				|| helper.WorldPosition.Distance( target.WorldPosition ) > MaxHoldDistance )
			{
				_holds.Remove( helper );
				continue;
			}

			// the target crawled off mid-hold (the client also drops the hold once they leave its reach and aim)
			if ( target.WorldPosition.Distance( hold.TargetStart ) > HoldMoveSlack )
			{
				_holds.Remove( helper );
				Notify( helper, "block", Color.Yellow, $"{target.PlayerData?.DisplayName ?? target.RpName} moved away." );
				continue;
			}

			if ( hold.Since < hold.Seconds )
				continue;

			_holds.Remove( helper );
			Complete( helper, target, hold.Action );
		}
	}

	static void Complete( Player helper, Player target, HoldAction action )
	{
		switch ( action )
		{
			case HoldAction.Book:
				// the same as a live arrest with the baton: jail respawns them in a cell, which ends the downed state
				LawSystem.TryArrest( helper, target );
				break;

			case HoldAction.Search:
				PoliceSearch.Current?.Run( helper.PlayerData, target.PlayerData );
				break;

			case HoldAction.Medkit:
				Revive( target, helper, MedkitHealth );
				break;

			case HoldAction.FirstAidKit:
				if ( !helper.PlayerData.IsValid() || !helper.PlayerData.TryUseFirstAidKit() )
				{
					Notify( helper, "block", Color.Red, "You're out of first-aid kits." );
					return;
				}

				Revive( target, helper, FirstAidKitHealth );
				break;
		}
	}

	// ---- tick ----

	void Tick()
	{
		if ( !Networking.IsHost )
			return;

		TickHolds();

		if ( _sinceCheck < 0.25f )
			return;

		_sinceCheck = 0;

		var lieBack = LieBack;
		var pose = (BaseChair.AnimatorSitPose)Math.Clamp( DownedPose, 0, 7 );

		foreach ( var player in Scene.GetAll<Player>().ToList() )
		{
			if ( !player.IsValid() || !player.IsDowned )
				continue;

			// the settings apply to bodies already down, so the pose can be tuned live
			if ( player.DownedChair.IsValid() )
			{
				player.DownedChair.LieBack = lieBack;
				player.DownedChair.Pose = pose;
			}

			// NPCs that turned up (or were spawned) since they went down
			IgnoreByNpcs( player );

			// a seat they were ejected from may hand their weapon back (PlayerInventory.Seat); nothing is drawn while down
			var inventory = player.GetComponent<PlayerInventory>();
			if ( inventory.IsValid() && inventory.ActiveWeapon.IsValid() )
			{
				player.WeaponBeforeDown ??= inventory.ActiveWeapon;
				inventory.ForceHolster();
			}

			if ( Time.Now >= player.BleedOutAt )
				BleedOut( player );
		}
	}

	// ---- what a downed player can't do (the same hooks LawSystem uses for jail) ----

	/// <summary>Holstering is fine; drawing anything isn't. Runs on the client too, so the hotbar agrees.</summary>
	void Global.IPlayerEvents.OnPlayerSwitchWeapon( PlayerSwitchWeaponEvent e )
	{
		if ( e.Cancelled || e.To is null || e.Player?.IsDowned != true )
			return;

		e.Cancelled = true;
	}

	void Global.IPlayerEvents.OnPlayerPickup( PlayerPickupEvent e )
	{
		if ( !Networking.IsHost || e.Cancelled || e.Player?.IsDowned != true )
			return;

		e.Cancelled = true;
	}

	/// <summary>No picking things up with your hands (E) while down, now they can crawl to them. Owner and host both ask.</summary>
	void Global.IPlayerEvents.OnPlayerCarry( PlayerCarryEvent e )
	{
		if ( e.Cancelled || e.Player?.IsDowned != true )
			return;

		e.Cancelled = true;
	}

	void Global.IPlayerEvents.OnPlayerDied( Player player, PlayerDiedParams args )
	{
		if ( !Networking.IsHost || !player.IsValid() )
			return;

		// kits go with the body, like bought weapons
		player.PlayerData?.ClearFirstAidKits();
		player.NpcStancesBeforeDown.Clear();
		ForgetHolds( player );
	}

	void Global.ISpawnEvents.OnSpawn( Global.ISpawnEvents.SpawnData e )
	{
		if ( !Networking.IsHost || e.Cancelled || e.Player is null )
			return;

		if ( PlayerData.For( e.Player )?.Player?.IsDowned != true )
			return;

		e.Cancelled = true;
		Notices.SendNotice( e.Player, "block", Color.Red, "You can't spawn things while down.", 3 );
	}

	// ---- helpers ----

	static string NameOf( GameObject attacker, Player victim )
	{
		if ( !attacker.IsValid() || attacker == victim.GameObject )
			return null;

		var player = attacker.GetComponentInParent<Player>();
		if ( player.IsValid() )
			return player.PlayerData?.DisplayName ?? player.RpName;

		return attacker.GetComponentInParent<Sandbox.Npcs.BaseNpc>()?.DisplayName ?? null;
	}

	static void Notify( Player player, string icon, Color color, string text )
	{
		var owner = player?.Network?.Owner;
		if ( owner is not null )
			Notices.SendNotice( owner, icon, color, text, 4 );
	}

	/// <summary>"4:12", "0:09".</summary>
	public static string Clock( float seconds )
	{
		var whole = Math.Max( 0, (int)MathF.Ceiling( seconds ) );
		return $"{whole / 60}:{whole % 60:00}";
	}
}
