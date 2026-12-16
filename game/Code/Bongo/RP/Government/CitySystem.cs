using Bongo.RP.UI;
using Sandbox.UI;
using System.Text.Json;

/// <summary>
/// bongo.game: the mayor's city, first slice (docs/jobs-government.md, section 6; "Built: mayor, first slice").
/// Host: who holds office, the laws board (text laws and ordinances), the salary tax and the treasury, the
/// lockdown, the lottery, and what happens when the mayor dies or leaves. Every client: the city HUD
/// (lockdown banner, lottery card). The synced state is on <see cref="CityState"/>.
///
/// The mayor is whoever holds the Mayor job; leaving it any way (job change, disconnect, death after the
/// grace period) resets the laws, the ordinances and the tax (our default for question 3). The treasury
/// stays and is saved to disk. Ordinances and the lockdown are enforced by the arrest baton: police can
/// jail someone caught breaking one, wanted or not (<see cref="TryGetOrdinanceOffence"/>, from
/// LawSystem.TryArrest).
/// </summary>
public sealed partial class CitySystem : GameObjectSystem<CitySystem>, ISceneStartup, Global.IPlayerEvents
{
	public const string MayorJobPath = "bongo/rp/jobs/mayor.jobdef";
	public const string ChiefJobPath = "bongo/rp/jobs/police_chief.jobdef";
	public const string CivilProtectionJobPath = "bongo/rp/jobs/civil_protection.jobdef";
	public const string GangsterJobPath = "bongo/rp/jobs/gangster.jobdef"; // the Red Gangster since gang turf (Gangs/Gang.cs)
	public const string MobBossJobPath = "bongo/rp/jobs/mob_boss.jobdef";

	const string SavePath = "bongo/rp/city.json";

	/// <summary>Keeps the treasury inside an int with room to spare (as the bank).</summary>
	public const int MaxTreasury = 1_000_000_000;

	// ---- settings (server settings, Roleplay section) ----

	[Title( "Max Salary Tax" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 40 ), Range( 0, 15 ), Step( 1 )]
	[ConVar( "bongo.rp.city.max_tax", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Highest salary tax the mayor may set, in percent." )]
	public static int MaxTaxPercent { get => Math.Clamp( _maxTax, 0, 15 ); set => _maxTax = value; } // 2026-12-10: 25% would be abused; 2026-12-13: 15 is a hard cap (a saved 25 still showed)
	static int _maxTax = 15;

	[Title( "Mayor Grace Period" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 41 ), Range( 0, 1800 ), Step( 10 )]
	[ConVar( "bongo.rp.city.mayor_grace", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds after taking office during which the mayor keeps the job if he dies." )]
	public static float MayorGraceSeconds { get; set; } = 120f;

	[Title( "Mayor Lockout" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 42 ), Range( 0, 3600 ), Step( 30 )]
	[ConVar( "bongo.rp.city.mayor_lockout", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds a mayor who was killed must wait before running for mayor again." )]
	public static float MayorLockoutSeconds { get; set; } = 600f;

	[Title( "Lottery City Cut" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 43 ), Range( 0, 100 ), Step( 1 )]
	[ConVar( "bongo.rp.city.lottery_cut", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Percent of the lottery pot that goes to the city treasury." )]
	public static int LotteryCutPercent { get; set; } = 10;

	[Title( "Lottery Minimum Players" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 44 ), Range( 0, 20 ), Step( 1 )]
	[ConVar( "bongo.rp.city.lottery_min_players", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Players besides the mayor who must be online to start a lottery." )]
	public static int LotteryMinPlayers { get; set; } = 2;

	[Title( "Lockdown Needs Police" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 45 )]
	[ConVar( "bongo.rp.city.lockdown_needs_police", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "A lockdown needs a Civil Protection officer or the Police Chief online to enforce it." )]
	public static bool LockdownNeedsPolice { get; set; } = true;

	[Title( "Ordinance Jail Time" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 46 ), Range( 10, 600 ), Step( 10 )]
	[ConVar( "bongo.rp.city.ordinance_jail_time", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds in jail for breaking an ordinance or the lockdown (caught by police, not wanted)." )]
	public static float OrdinanceJailTime { get; set; } = 60f;

	// ---- fixed numbers (docs/jobs-government.md, "Numbers in one place") ----

	public const int MaxTextLaws = 6;
	public const int MaxLawLength = 80;
	public const int MinLawLength = 3;
	public const float LawGraceSeconds = 60f;
	public const float OrdinanceCooldownSeconds = 120f;
	public const float TaxCooldownSeconds = 300f;
	public const float LockdownWarningSeconds = 30f;
	public const float LockdownActiveSeconds = 180f;
	public const float LockdownCooldownSeconds = 600f;
	public const int MinLockdownReason = 3;
	public const int MaxLockdownReason = 80;
	public const int MinLotteryFee = 50;
	public const int MaxLotteryFee = 10000; // 2026-12-10: RP economies inflate, up to 10,000 is typical
	public const float LotteryDurationSeconds = 60f;
	public const float LotteryCooldownSeconds = 600f;
	public const float CurfewStartHour = 22f;
	public const float CurfewEndHour = 5f;

	/// <summary>How far up a roof may be and still count as indoors (MapAmbience's figure).</summary>
	const float CeilingDistance = 700f;

	/// <summary>The default laws: always in force, can't be removed (docs/jobs-government.md, 6.1).</summary>
	public static readonly string[] DefaultLaws =
	[
		"Don't attack or kill people, except in self-defence.",
		"Don't steal or break in.",
		"Money printers and drugs are illegal.",
	];

	public sealed record OrdinanceInfo( CityOrdinance Ordinance, string Key, string Title, string LawText );

	/// <summary>The ordinances, in the order the Laws tab lists them. <see cref="OrdinanceInfo.Key"/> is the /ordinance name.</summary>
	public static readonly OrdinanceInfo[] OrdinanceList =
	[
		new( CityOrdinance.NightCurfew, "curfew", "Night curfew", "Night curfew: stay indoors from 22:00 to 05:00. Police arrest anyone caught outside." ),
		new( CityOrdinance.GangBan, "gangban", "Gang ban", "Gangs are banned: Gangsters and the Mob Boss can be arrested on sight." ),
		new( CityOrdinance.HeavyWeapons, "heavyweapons", "Heavy weapons ban", "Heavy weapons are banned: police arrest anyone caught with a rifle, shotgun, SMG or launcher out. Pistols are allowed." ),
		new( CityOrdinance.PrintersLegal, "printers", "Legal printers", "Money printers are legal (this overrides law 3 for printers): police may not seize them." ),
	];

	public static OrdinanceInfo FindOrdinance( CityOrdinance ordinance ) => OrdinanceList.FirstOrDefault( x => x.Ordinance == ordinance );

	public static OrdinanceInfo FindOrdinance( string key ) => OrdinanceList.FirstOrDefault( x =>
		string.Equals( x.Key, key, StringComparison.OrdinalIgnoreCase )
		|| string.Equals( x.Title.Replace( " ", "" ), key?.Replace( " ", "" ), StringComparison.OrdinalIgnoreCase ) );

	// ---- host state that isn't synced ----

	PlayerData _mayor;
	string _mayorName;
	long _mayorSteamId;
	float _mayorSince;
	PlayerData _pendingDemotion;
	readonly Dictionary<long, float> _mayorLockoutUntil = new();
	readonly Dictionary<CityOrdinance, float> _nextOrdinanceChange = new();
	RealTimeSince _sinceTick;
	bool _treasuryDirty;
	RealTimeSince _sinceSave;
	bool _loaded;

	public CitySystem( Scene scene ) : base( scene )
	{
		Listen( Stage.StartUpdate, 13, Tick, "CitySystem.Tick" );
	}

	void ISceneStartup.OnClientInitialize()
	{
		if ( Application.IsDedicatedServer )
			return;

		// Its own screen panel, like LawSystem's, so nothing in RoleplaySystem has to change.
		var ui = Scene.CreateObject();
		ui.Name = "Bongo City UI";
		ui.NetworkMode = NetworkMode.Never;
		ui.Components.Create<ScreenPanel>();
		ui.Components.Create<CityHud>();
	}

	// ---- who's who ----

	static bool HasJob( PlayerData data, string path ) => data.IsValid() && string.Equals( data.JobDefinitionPath, path, StringComparison.OrdinalIgnoreCase );

	public static bool IsMayor( PlayerData data ) => HasJob( data, MayorJobPath );
	public static bool IsChief( PlayerData data ) => HasJob( data, ChiefJobPath );

	/// <summary>Civil Protection or the Police Chief: the ones who can enforce a lockdown (the mayor has no baton).</summary>
	public static bool IsOfficer( PlayerData data ) => HasJob( data, CivilProtectionJobPath ) || IsChief( data );

	public static bool IsGovernment( PlayerData data ) => data.IsValid() && data.CurrentJob?.IsGovernment == true;

	static IEnumerable<PlayerData> Online => PlayerData.All.Where( x => x.IsValid() && x.Network.Owner is not null );

	/// <summary>The mayor in office, or null. Works on every peer.</summary>
	public static PlayerData CurrentMayor => Game.ActiveScene is null ? null : Online.FirstOrDefault( IsMayor );

	/// <summary>The mayor, or the Police Chief standing in when there's no mayor (lockdowns).</summary>
	public static bool CanCallLockdown( PlayerData data ) => IsMayor( data ) || (IsChief( data ) && CurrentMayor is null);

	// ---- host: the state object ----

	/// <summary>Host: the scene's city state, created (and the treasury loaded) on first use.</summary>
	public CityState EnsureState()
	{
		var existing = Scene.Get<CityState>();
		if ( existing.IsValid() || !Networking.IsHost )
			return existing;

		var go = Scene.CreateObject();
		go.Name = "City State";
		var state = go.Components.Create<CityState>();
		go.NetworkSpawn( null );
		go.Network.SetOwnerTransfer( OwnerTransfer.Fixed );

		if ( !_loaded )
		{
			_loaded = true;
			state.Treasury = LoadTreasury();
		}

		return state;
	}

	void Tick()
	{
		if ( !Networking.IsHost || _sinceTick < 0.25f )
			return;

		_sinceTick = 0;

		var state = EnsureState();
		if ( !state.IsValid() )
			return;

		TrackOffice( state );
		TickLockdown( state );
		TickLottery( state );

		if ( _treasuryDirty && _sinceSave > 2f )
			SaveTreasury( state );
	}

	// ---- holding office ----

	void TrackOffice( CityState state )
	{
		if ( _pendingDemotion.IsValid() )
		{
			var demoted = _pendingDemotion;
			_pendingDemotion = null;

			if ( IsMayor( demoted ) )
			{
				RoleplaySystem.ApplyJob( demoted, JobDefinition.GetDefault(), false );
				if ( demoted.Network.Owner is not null )
					Notices.SendNotice( demoted.Network.Owner, "gavel", Color.Orange, $"You lost the office of Mayor. You can run again in {JobManager.FormatCooldown( MayorLockoutSeconds )}.", 6 );
			}
		}

		var mayor = CurrentMayor;
		if ( mayor == _mayor && (mayor is null || mayor.IsValid()) )
			return;

		if ( _mayor is not null )
			LeaveOffice( state );

		if ( mayor.IsValid() )
			TakeOffice( state, mayor );
	}

	void TakeOffice( CityState state, PlayerData mayor )
	{
		_mayor = mayor;
		_mayorName = mayor.DisplayName;
		_mayorSteamId = mayor.SteamId;
		_mayorSince = Time.Now;
		_nextOrdinanceChange.Clear();
		state.NextTaxChange = 0f;

		Log.Info( $"[City] {mayor.SteamId} {mayor.DisplayName} took office as mayor." );

		if ( mayor.Network.Owner is not null )
		{
			RpChatCommands.Reply( mayor.Network.Owner, "[City] You're the mayor. The Laws tab of the M menu has your desk: laws, ordinances, tax, lockdown and the lottery. In chat: /laws, /law add, /ordinance, /tax, /lockdown, /lottery." );
			if ( MayorGraceSeconds > 0f )
				RpChatCommands.Reply( mayor.Network.Owner, $"[City] If you die you lose the office, except in your first {JobManager.FormatCooldown( MayorGraceSeconds )}. The police are there to protect you." );
		}
	}

	/// <summary>Host: the mayor left the job (any way). The laws, ordinances and tax go back to the defaults.</summary>
	void LeaveOffice( CityState state )
	{
		var name = _mayorName ?? "The mayor";
		var hadSomething = state.Ordinances != 0 || state.TaxPercent != 0 || !string.IsNullOrEmpty( state.LawsBlob );

		Log.Info( $"[City] {_mayorSteamId} {name} left office." );

		_mayor = null;
		_mayorName = null;
		_mayorSteamId = 0;
		_nextOrdinanceChange.Clear();

		state.Ordinances = 0;
		state.LawsBlob = null;
		state.TaxPercent = 0;
		state.NextTaxChange = 0f;

		RpChatCommands.Broadcast( hadSomething
			? $"[City] {name} is no longer mayor. The city's laws and tax are back to the defaults."
			: $"[City] {name} is no longer mayor." );
	}

	/// <summary>Host, from JobManager.CanJoin: a mayor who was killed can't run again for a while.</summary>
	public static bool CanTakeJob( PlayerData player, JobDefinition definition, out string reason )
	{
		reason = null;

		var system = Current;
		if ( system is null || !player.IsValid() || definition is null )
			return true;

		if ( !string.Equals( definition.ResourcePath, MayorJobPath, StringComparison.OrdinalIgnoreCase ) )
			return true;

		if ( system._mayorLockoutUntil.TryGetValue( player.SteamId, out var until ) && Time.Now < until )
		{
			reason = $"You were killed in office. You can run for mayor again in {JobManager.FormatCooldown( until - Time.Now )}.";
			return false;
		}

		return true;
	}

	/// <summary>
	/// Host: the mayor died. After the grace period he loses the job (2026-12-10: yes, after a
	/// 2-minute grace) and can't run again for <see cref="MayorLockoutSeconds"/>. Whoever killed him is
	/// wanted either way. Only a real death counts; being downed doesn't.
	/// </summary>
	void Global.IPlayerEvents.OnPlayerDied( Player player, PlayerDiedParams args )
	{
		if ( !Networking.IsHost || !player.IsValid() )
			return;

		var data = player.PlayerData;
		if ( !IsMayor( data ) )
			return;

		var killer = args.Instigator.IsValid() ? args.Instigator.GetComponentInParent<Player>() : null;
		var killerData = killer.IsValid() && killer != player ? killer.PlayerData : null;

		Log.Info( $"[City] Mayor {data.SteamId} {data.DisplayName} died{(killerData.IsValid() ? $", killed by {killerData.SteamId} {killerData.DisplayName}" : "")}." );

		if ( killerData.IsValid() && !killerData.IsJailed )
			killerData.SetWanted( "Killed the mayor" );

		var inOffice = data == _mayor ? Time.Now - _mayorSince : float.MaxValue;
		if ( inOffice < MayorGraceSeconds )
		{
			if ( data.Network.Owner is not null )
				Notices.SendNotice( data.Network.Owner, "shield", Color.Yellow, $"You died in your first {JobManager.FormatCooldown( MayorGraceSeconds )} in office: you're still mayor.", 5 );
			return;
		}

		_mayorLockoutUntil[data.SteamId] = Time.Now + MayorLockoutSeconds;
		_pendingDemotion = data; // next tick, once the body is gone
		RpChatCommands.Broadcast( $"[City] Mayor {data.DisplayName} has been killed." );
	}

	// ---- tax and treasury ----

	/// <summary>
	/// Host, from RoleplaySystem.PaySalaries: the city's share of one salary. Adds it to the treasury and
	/// returns it; the caller pays the rest.
	/// </summary>
	public static int TakeSalaryTax( int salary )
	{
		var system = Current;
		if ( !Networking.IsHost || system is null || salary <= 0 )
			return 0;

		var state = system.EnsureState();
		if ( !state.IsValid() || state.TaxPercent <= 0 )
			return 0;

		var tax = (int)Math.Floor( salary * (Math.Clamp( state.TaxPercent, 0, 100 ) / 100.0) );
		if ( tax <= 0 )
			return 0;

		system.AddToTreasury( tax );
		return tax;
	}

	/// <summary>Host: money into the city's account (tax, the lottery's cut). Returns what fitted.</summary>
	public int AddToTreasury( int amount )
	{
		var state = EnsureState();
		if ( !Networking.IsHost || !state.IsValid() || amount <= 0 )
			return 0;

		var added = (int)Math.Min( amount, (long)MaxTreasury - state.Treasury );
		if ( added <= 0 )
			return 0;

		state.Treasury += added;
		_treasuryDirty = true;
		return added;
	}

	/// <summary>
	/// Host: money out of the city's account (the Medic's heal pay, MedkitSystem). Takes what the treasury holds, up to
	/// <paramref name="amount"/>, and returns what it took (0 with no city state or an empty treasury).
	/// </summary>
	public int TakeFromTreasury( int amount )
	{
		var state = EnsureState();
		if ( !Networking.IsHost || !state.IsValid() || amount <= 0 )
			return 0;

		var taken = Math.Min( amount, state.Treasury );
		if ( taken <= 0 )
			return 0;

		state.Treasury -= taken;
		_treasuryDirty = true;
		return taken;
	}

	public bool TrySetTax( PlayerData by, int percent, out string error )
	{
		error = null;
		var state = EnsureState();

		if ( !IsMayor( by ) || !state.IsValid() )
		{
			error = "Only the mayor sets the tax.";
			return false;
		}

		var max = Math.Clamp( MaxTaxPercent, 0, 100 );
		if ( percent < 0 || percent > max )
		{
			error = $"The tax can be 0 to {max}%.";
			return false;
		}

		if ( percent == state.TaxPercent )
		{
			error = $"The tax is already {percent}%.";
			return false;
		}

		if ( Time.Now < state.NextTaxChange )
		{
			error = $"You can change the tax again in {JobManager.FormatCooldown( state.NextTaxChange - Time.Now )}.";
			return false;
		}

		state.TaxPercent = percent;
		state.NextTaxChange = Time.Now + TaxCooldownSeconds;

		Log.Info( $"[City] {by.SteamId} {by.DisplayName} set the salary tax to {percent}%." );
		RpChatCommands.Broadcast( percent == 0
			? $"[City] Mayor {by.DisplayName} abolished the salary tax."
			: $"[City] Mayor {by.DisplayName} set the salary tax to {percent}%." );
		return true;
	}

	sealed class CitySave
	{
		public int Version { get; set; } = 1;
		public int Treasury { get; set; }
		public DateTime SavedAtUtc { get; set; } = DateTime.UtcNow;
	}

	static int LoadTreasury()
	{
		try
		{
			if ( !FileSystem.Data.FileExists( SavePath ) )
				return 0;

			var save = JsonSerializer.Deserialize<CitySave>( FileSystem.Data.ReadAllText( SavePath ) );
			return Math.Clamp( save?.Treasury ?? 0, 0, MaxTreasury );
		}
		catch ( Exception ex )
		{
			Log.Warning( ex, $"[City] Failed to read '{SavePath}'." );
			return 0;
		}
	}

	void SaveTreasury( CityState state )
	{
		_treasuryDirty = false;
		_sinceSave = 0;

		try
		{
			if ( !FileSystem.Data.DirectoryExists( "bongo/rp" ) )
				FileSystem.Data.CreateDirectory( "bongo/rp" );

			var json = JsonSerializer.Serialize( new CitySave { Treasury = state.Treasury }, new JsonSerializerOptions { WriteIndented = true } );
			FileSystem.Data.WriteAllText( SavePath, json );
		}
		catch ( Exception ex )
		{
			Log.Warning( ex, $"[City] Failed to save '{SavePath}'." );
		}
	}

	// ---- indoors and outdoors ----

	/// <summary>
	/// Outdoors: nothing overhead within <see cref="CeilingDistance"/> of the eyes (MapAmbience's trace). A car
	/// roof doesn't count (our default for question 8: cars are outdoors), so a seated player's seat and
	/// vehicle are ignored. Works on every peer: the host decides arrests, the client shows the player.
	/// </summary>
	public static bool IsOutdoors( Player player )
	{
		if ( !player.IsValid() || player.Scene is null )
			return false;

		var from = player.WorldPosition + Vector3.Up * 64f;
		var trace = player.Scene.Trace.Ray( from, from + Vector3.Up * CeilingDistance )
			.IgnoreGameObjectHierarchy( player.GameObject.Root )
			.WithoutTags( "player", "trigger", "ragdoll" );

		return !trace.Run().Hit;
	}

	/// <summary>Night curfew hours (22:00 to 05:00 game time), when the day/night clock runs.</summary>
	public static bool IsCurfewHour => DayNight.HasClock && (DayNight.Hour >= CurfewStartHour || DayNight.Hour < CurfewEndHour);

	/// <summary>Right now, non-Government players must be indoors: a lockdown in force, or curfew hours with the ordinance on.</summary>
	public static bool IsStayIndoorsTime( CityState state ) => state.IsValid()
		&& (state.LockdownPhase == CityLockdownPhase.Active || (state.HasOrdinance( CityOrdinance.NightCurfew ) && IsCurfewHour));

	/// <summary>A rifle, shotgun, SMG, sniper or launcher in hand; pistols don't count (the doc's heavy-weapon ordinance, without the licence yet).</summary>
	static bool IsHeavyWeaponDrawn( Player player )
	{
		var weapon = player.GetComponent<PlayerInventory>()?.ActiveWeapon;
		if ( !weapon.IsValid() || weapon is UspWeapon || weapon is Colt1911Weapon || weapon is RevolverWeapon )
			return false;

		return weapon is BaseBulletWeapon || weapon is RpgWeapon;
	}

	/// <summary>
	/// Host, from LawSystem.TryArrest: is <paramref name="data"/> breaking an ordinance or the lockdown right now,
	/// so an officer who catches them can jail them without a wanted? Government jobs are exempt.
	/// </summary>
	public static bool TryGetOrdinanceOffence( PlayerData data, out string reason )
	{
		reason = null;

		var state = CityState.Current;
		var player = data.IsValid() ? data.Player : null;
		if ( !state.IsValid() || !player.IsValid() || IsGovernment( data ) )
			return false;

		if ( IsStayIndoorsTime( state ) && IsOutdoors( player ) )
		{
			reason = state.LockdownPhase == CityLockdownPhase.Active ? "Breaking the lockdown" : "Breaking the night curfew";
			return true;
		}

		if ( state.HasOrdinance( CityOrdinance.GangBan ) && (HasJob( data, GangsterJobPath ) || HasJob( data, Gangs.BlueJobPath ) || HasJob( data, MobBossJobPath )) )
		{
			reason = "Gang membership";
			return true;
		}

		if ( state.HasOrdinance( CityOrdinance.HeavyWeapons ) && IsHeavyWeaponDrawn( player ) )
		{
			reason = "Carrying a heavy weapon";
			return true;
		}

		return false;
	}

	/// <summary>Host, for /citytest: clears every cooldown and the mayor lockouts.</summary>
	internal void ResetCooldowns()
	{
		var state = EnsureState();
		_nextOrdinanceChange.Clear();
		_mayorLockoutUntil.Clear();
		if ( !state.IsValid() ) return;

		state.NextTaxChange = 0f;
		state.NextLockdown = 0f;
		state.NextLottery = 0f;
	}

	/// <summary>Host, for /citytest: pretends the mayor took office long ago, so the grace period is over.</summary>
	internal void EndGracePeriod() => _mayorSince = -99999f;
}
