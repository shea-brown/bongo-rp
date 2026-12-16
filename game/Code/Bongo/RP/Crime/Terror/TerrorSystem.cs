using Bongo.RP.UI;
using Sandbox.UI;

/// <summary>
/// bongo.game: the Terrorist job's attacks (docs/jobs-crime-and-trade.md, "Built: Terrorist"). No "advert terror" rule
/// (2026-12-13: "I want to enforce as much as possible in the game itself rather than babysit"): the game says
/// when an attack is allowed and makes it loud.
///
/// One attack at a time, city-wide, and the next may start <see cref="CooldownMinutes"/> after the last one ended. A
/// Terrorist starts it on purpose (<c>/attack</c>, or "Start attack" on the hold-C wheel). Starting it: everyone gets
/// "Terrorist attack in progress at (place)" (the map's door areas name the place), the terrorist is wanted for it,
/// police get a 911 alarm at the spot, and with <see cref="AutoLockdown"/> the city goes into lockdown for the attack
/// (<see cref="CitySystem.StartAutoLockdown"/>). It ends when the terrorist goes down, dies, is jailed, leaves the job or
/// the server, or after <see cref="AttackMinutes"/>; the lockdown lifts and the cooldown starts. The officer who downs,
/// kills or jails the terrorist during the attack gets <see cref="Bounty"/>.
///
/// Outside an attack a terrorist is a criminal like the others (murder is murder). During one, the game's automatic
/// wanted reasons (murder of a downed player, the mayor's killer...) add nothing: they're already wanted for the attack
/// (<see cref="AbsorbsWanted"/>, from <see cref="PlayerData.SetWanted(string, PlayerData, float, out string)"/>).
///
/// Host: the rules, on a 0.25 s tick. Every client: the terrorists' HUD line (<see cref="TerrorHud"/>). Synced state:
/// <see cref="TerrorState"/>.
/// </summary>
public sealed class TerrorSystem : GameObjectSystem<TerrorSystem>, ISceneStartup, Global.IPlayerEvents
{
	public const string JobPath = "bongo/rp/jobs/terrorist.jobdef";

	/// <summary>Outside every door area, the nearest one within this distance names the place ("near the bank").</summary>
	const float NearAreaReach = 3000f;

	// ---- settings (server settings, Crime section) ----

	[Title( "Terror: Minutes Between Attacks" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 200 ), Range( 1, 120 ), Step( 1 )]
	[ConVar( "bongo.terror.cooldown_minutes", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Minutes after a terrorist attack ends before the next one may start (city-wide)." )]
	public static float CooldownMinutes { get; set; } = 18f;

	[Title( "Terror: Attack Minutes" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 201 ), Range( 1, 30 ), Step( 0.5f )]
	[ConVar( "bongo.terror.attack_minutes", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Longest a terrorist attack lasts, if the terrorist isn't stopped first." )]
	public static float AttackMinutes { get; set; } = 5f;

	[Title( "Terror: Automatic Lockdown" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 202 )]
	[ConVar( "bongo.terror.auto_lockdown", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "A terrorist attack puts the city in lockdown until it ends (unless a lockdown is already on)." )]
	public static bool AutoLockdown { get; set; } = true;

	[Title( "Terror: Police Bounty" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 203 ), Range( 0, 20000 ), Step( 50 )]
	[ConVar( "bongo.terror.bounty", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Paid to the officer who takes down, kills or jails the terrorist during an attack." )]
	public static int Bounty { get; set; } = 500;

	[Title( "Terror: Police Needed" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 204 ), Range( 0, 10 ), Step( 1 )]
	[ConVar( "bongo.terror.min_police", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Civil Protection officers (or the Police Chief) who must be online for an attack to start." )]
	public static int MinPolice { get; set; } = 1;

	[Title( "Terror: Most Slots" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 205 ), Range( 1, 10 ), Step( 1 )]
	[ConVar( "bongo.terror.max_slots", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Most players who can be Terrorist at once, however many are online." )]
	public static int MaxSlots { get; set; } = 2;

	[Title( "Terror: Players Per Slot" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 206 ), Range( 1, 100 ), Step( 1 )]
	[ConVar( "bongo.terror.players_per_slot", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "One Terrorist slot, plus one more per this many players online (up to the most slots)." )]
	public static int PlayersPerSlot { get; set; } = 16;

	// ---- host state ----

	PlayerData _attacker;
	bool _ownLockdown;
	bool _readyAnnounced;
	RealTimeSince _sinceTick;

	public TerrorSystem( Scene scene ) : base( scene )
	{
		if ( scene.IsEditor )
			return;

		Listen( Stage.StartUpdate, 15, Tick, "TerrorSystem" );
	}

	void ISceneStartup.OnClientInitialize()
	{
		if ( Application.IsDedicatedServer )
			return;

		// Its own screen panel, like LawSystem's.
		var ui = Scene.CreateObject();
		ui.Name = "Bongo Terror UI";
		ui.NetworkMode = NetworkMode.Never;
		ui.Components.Create<ScreenPanel>();
		ui.Components.Create<TerrorHud>();
	}

	// ---- who's who (every peer) ----

	public static bool IsTerroristJob( JobDefinition definition ) =>
		definition is not null && string.Equals( definition.ResourcePath, JobPath, StringComparison.OrdinalIgnoreCase );

	public static bool IsTerrorist( PlayerData data ) =>
		data.IsValid() && string.Equals( data.JobDefinitionPath, JobPath, StringComparison.OrdinalIgnoreCase );

	/// <summary>Whether <paramref name="data"/> is the terrorist whose attack is under way. Every peer.</summary>
	public static bool IsAttacking( PlayerData data )
	{
		var state = TerrorState.Current;
		return state.IsValid() && state.Active && data.IsValid() && data.Network.Owner is { } owner && owner.Id == state.AttackerId;
	}

	/// <summary>
	/// Host, from <see cref="PlayerData.SetWanted(string, PlayerData, float, out string)"/>: during their attack the
	/// terrorist is already wanted for it, so a game system's own wanted (no officer behind it) changes nothing.
	/// </summary>
	public static bool AbsorbsWanted( PlayerData data, PlayerData setBy ) =>
		!setBy.IsValid() && data.IsValid() && data.IsWanted && IsAttacking( data );

	/// <summary>
	/// The Terrorist job's slots for <paramref name="online"/> players: one, plus one per <see cref="PlayersPerSlot"/>,
	/// at most <see cref="MaxSlots"/>. From <see cref="JobManager.EffectiveMaxPlayers(JobDefinition, int)"/>.
	/// </summary>
	public static int Slots( int online ) => Math.Clamp( 1 + Math.Max( 0, online ) / Math.Max( 1, PlayersPerSlot ), 1, Math.Max( 1, MaxSlots ) );

	static IEnumerable<PlayerData> Online => PlayerData.All.Where( x => x.IsValid() && x.Network.Owner is not null );

	/// <summary>Why <paramref name="data"/> can't start an attack now, or null. Every peer (the wheel asks too).</summary>
	public static string WhyCantAttack( PlayerData data, bool force = false )
	{
		var player = data.IsValid() ? data.Player : null;
		var state = TerrorState.Current;

		if ( !IsTerrorist( data ) ) return "Only the Terrorist can start an attack (/terrorist).";
		if ( data.IsJailed ) return "You're in jail.";
		if ( !player.IsValid() || player.Health <= 0 || player.IsDowned ) return "You need to be up for that.";

		if ( state.IsValid() && state.Active )
			return IsAttacking( data ) ? $"Your attack is under way: {JobManager.FormatCooldown( state.AttackSecondsLeft )} left." : "Another attack is already under way.";

		if ( force ) return null;

		if ( state.IsValid() && state.CooldownLeft > 0f )
			return $"The city's still on alert. Next attack in {JobManager.FormatCooldown( state.CooldownLeft )}.";

		var police = CrimeSystem.OfficersOnline();
		if ( police < MinPolice )
			return MinPolice == 1 ? "No police online: an attack needs at least one officer to stop it." : $"An attack needs {MinPolice} police online ({police} now).";

		return null;
	}

	// ---- host ----

	TerrorState EnsureState()
	{
		var state = Scene.Get<TerrorState>();
		if ( state.IsValid() || !Networking.IsHost )
			return state;

		return TerrorState.Create( Scene );
	}

	static void Tell( PlayerData data, string icon, Color color, string text, float seconds = 4f )
	{
		if ( data?.Network.Owner is { } to )
			Notices.SendNotice( to, icon, color, text, seconds );
	}

	/// <summary>A door area's name for <paramref name="position"/>, "near" the closest one, or "the city".</summary>
	string PlaceName( Vector3 position )
	{
		var rules = DoorRules.ForScene( Scene );
		var area = rules?.FindArea( position );
		if ( !string.IsNullOrWhiteSpace( area?.Name ) )
			return area.Name.Trim();

		var near = rules?.Areas?
			.Where( x => x is not null && !string.IsNullOrWhiteSpace( x.Name ) )
			.OrderBy( x => x.Center.Distance( position ) )
			.FirstOrDefault();

		return near is not null && near.Center.Distance( position ) <= NearAreaReach ? $"near {near.Name.Trim()}" : "the city";
	}

	/// <summary>
	/// Host: <paramref name="data"/> starts an attack where they stand. <paramref name="force"/> (/attacktest start)
	/// skips the cooldown and the police needed. False with the reason to show them.
	/// </summary>
	public bool TryStartAttack( PlayerData data, bool force, out string error )
	{
		error = null;
		if ( !Networking.IsHost ) return false;

		var state = EnsureState();
		error = state.IsValid() ? WhyCantAttack( data, force ) : "No terror state in this scene.";
		if ( error is not null ) return false;

		var position = data.Player.WorldPosition;
		var place = PlaceName( position );
		var duration = MathF.Max( 30f, AttackMinutes * 60f );

		// wanted before the attack is marked, so this one isn't absorbed; it outlasts the attack by the usual wanted time
		data.SetWanted( $"Terrorist attack at {place}", null, duration + LawSystem.WantedTime );

		_attacker = data;
		_readyAnnounced = false;
		state.Active = true;
		state.AttackerId = data.Network.Owner.Id;
		state.AttackerName = data.DisplayName;
		state.Place = place;
		state.StartedAt = Time.Now;
		state.EndsAt = Time.Now + duration;

		Log.Info( $"[Terror] {data.SteamId} {data.DisplayName} started an attack at {place} {position} ({duration:0} s, {CrimeSystem.OfficersOnline()} officers online{(force ? ", forced" : "")})" );

		EmergencyCalls.Current?.PlaceAlarm( "Terror alert", $"Terrorist attack in progress at {place}", position );

		RpChatCommands.Broadcast( $"[Alert] Terrorist attack in progress at {place}! Get indoors and stay away. Police are responding." );
		foreach ( var other in Online )
			if ( other != data )
				Tell( other, "warning", Color.Red, $"Terrorist attack at {place}!", 8f );

		_ownLockdown = AutoLockdown && CitySystem.Current is { } city && city.StartAutoLockdown( "the city's terror alert", $"Terrorist attack at {place}", state.EndsAt );

		Tell( data, "dangerous", Color.Red, $"Your attack has started: {JobManager.FormatCooldown( duration )}. You're wanted and the police are coming.", 6f );
		return true;
	}

	/// <summary>Host: the attack is over. <paramref name="by"/> is whoever stopped the terrorist, for the bounty, or null.</summary>
	void EndAttack( string why, PlayerData by )
	{
		var state = EnsureState();
		if ( !state.IsValid() || !state.Active ) return;

		var attacker = _attacker;
		var place = state.Place ?? "the city";

		state.Active = false;
		state.AttackerId = default;
		state.AttackerName = null;
		state.EndsAt = 0f;
		state.NextAttackAt = Time.Now + MathF.Max( 0f, CooldownMinutes * 60f );
		_attacker = null;

		Log.Info( $"[Terror] The attack at {place} is over: {why}{(by.IsValid() ? $" (by {by.SteamId} {by.DisplayName})" : "")}." );
		RpChatCommands.Broadcast( $"[Alert] The terrorist attack at {place} is over: {why}." );

		// the officer who stopped it
		if ( Bounty > 0 && by.IsValid() && by != attacker && LawSystem.IsPolice( by ) )
		{
			by.GiveMoney( Bounty );
			Tell( by, "payments", Color.Green, $"Terror bounty: +{MoneyFormatter.Format( Bounty )}", 5f );
			RpChatCommands.Broadcast( $"[Police] {by.DisplayName} stopped the terrorist." );
		}

		if ( _ownLockdown )
		{
			_ownLockdown = false;
			CitySystem.Current?.EndAutoLockdown( "[City] The terrorist threat is over: the lockdown is lifted." );
		}

		Tell( attacker, "dangerous", Color.Orange, $"Your attack is over. The next one can start in {JobManager.FormatCooldown( CooldownMinutes * 60f )}.", 5f );
	}

	void Tick()
	{
		if ( !Networking.IsHost || _sinceTick < 0.25f )
			return;

		_sinceTick = 0;

		var state = EnsureState();
		if ( !state.IsValid() )
			return;

		if ( !state.Active )
		{
			AnnounceReady( state );
			return;
		}

		var data = _attacker;
		if ( !data.IsValid() || data.Network.Owner is null ) { EndAttack( "the terrorist is gone", null ); return; }
		if ( data.IsJailed ) { EndAttack( "the terrorist was arrested", null ); return; }
		if ( !IsTerrorist( data ) ) { EndAttack( "the terrorist gave up", null ); return; }

		var player = data.Player;
		if ( !player.IsValid() ) { EndAttack( "the terrorist was killed", null ); return; }
		if ( player.IsDowned ) { EndAttack( "the terrorist was taken down", PlayerOf( player.DownedBy ) ); return; }

		if ( Time.Now >= state.EndsAt )
			EndAttack( "time's up, but the attacker is still wanted", null );
	}

	/// <summary>Host: once per window, tell the terrorists online an attack may start.</summary>
	void AnnounceReady( TerrorState state )
	{
		if ( state.CooldownLeft > 0f )
		{
			_readyAnnounced = false;
			return;
		}

		if ( _readyAnnounced || CrimeSystem.OfficersOnline() < MinPolice ) return;

		var terrorists = Online.Where( IsTerrorist ).ToList();
		if ( terrorists.Count == 0 ) return;

		_readyAnnounced = true;
		foreach ( var terrorist in terrorists )
			Tell( terrorist, "dangerous", Color.Orange, "An attack is possible now: /attack, or hold C and pick Start attack.", 6f );
	}

	static PlayerData PlayerOf( GameObject instigator )
	{
		var player = instigator.IsValid() ? instigator.GetComponentInParent<Player>() : null;
		return player.IsValid() ? player.PlayerData : null;
	}

	/// <summary>Host: killed outright (overkill, the downed grace after a revive, or bled out after going down: then it's already over).</summary>
	void Global.IPlayerEvents.OnPlayerDied( Player player, PlayerDiedParams args )
	{
		if ( !Networking.IsHost || !player.IsValid() || _attacker is null || player.PlayerData != _attacker )
			return;

		EndAttack( "the terrorist was killed", PlayerOf( args.Instigator ) );
	}

	/// <summary>Host, from <see cref="LawSystem.Jail"/>: arrested (baton or booked while down) during the attack.</summary>
	public void OnJailed( PlayerData data, PlayerData by )
	{
		if ( !Networking.IsHost || _attacker is null || data != _attacker )
			return;

		EndAttack( "the terrorist was arrested", by );
	}

	// ---- the wheel (every client) ----

	/// <summary>The hold-C wheel's "Start attack", for a Terrorist; null for everyone else.</summary>
	public static RpContextWheel.WheelItem WheelItem( Player local )
	{
		var data = local.IsValid() ? local.PlayerData : null;
		if ( !IsTerrorist( data ) )
			return null;

		var why = WhyCantAttack( data );
		return new RpContextWheel.WheelItem
		{
			Title = "Start attack",
			Icon = "dangerous",
			Hint = why ?? "You'll be wanted, the police alerted and the city locked down",
			Enabled = why is null,
			OnPick = () => local.RequestStartAttack(),
		};
	}

	// ---- tests (/attacktest) ----

	/// <summary>Host: the next attack may start now.</summary>
	internal void MakeReady()
	{
		var state = EnsureState();
		if ( state.IsValid() ) state.NextAttackAt = 0f;
		_readyAnnounced = false;
	}

	/// <summary>Host: ends the attack under way, if any.</summary>
	internal bool StopAttack( string why )
	{
		var state = EnsureState();
		if ( !state.IsValid() || !state.Active ) return false;

		EndAttack( why, null );
		return true;
	}

	internal string Describe()
	{
		var state = EnsureState();
		var status = !state.IsValid() ? "no state"
			: state.Active ? $"attack by {state.AttackerName} at {state.Place}, {JobManager.FormatCooldown( state.AttackSecondsLeft )} left"
			: state.CooldownLeft > 0f ? $"next attack in {JobManager.FormatCooldown( state.CooldownLeft )}"
			: "an attack may start now";

		var terrorists = string.Join( ", ", Online.Where( IsTerrorist ).Select( x => x.DisplayName ) );
		var slots = Slots( JobManager.CountOnline() );
		return $"{status}. Terrorists: {(terrorists.Length > 0 ? terrorists : "none")} ({slots} slot{(slots == 1 ? "" : "s")}). Officers online {CrimeSystem.OfficersOnline()}/{MinPolice} needed; every {CooldownMinutes:0.#} min, attack {AttackMinutes:0.#} min, auto lockdown {AutoLockdown}{(_ownLockdown ? " (on now)" : "")}, bounty {MoneyFormatter.Format( Bounty )}.";
	}
}
