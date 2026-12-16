using System.IO;
using Sandbox.UI;

/// <summary>
/// bongo.game: the crime loops' system side (docs/jobs-crime-and-trade.md, "Built: first slice"). First slice:
/// register robbery and police seizing printers.
///
/// Every peer: finds the map's cash registers by model file name (the <see cref="FoodSystem"/> and
/// <see cref="BankSystem"/> pattern) and keeps them in one list, keyed by rounded position so every peer agrees.
/// The bank's teller line is left out (the bank vault is its own heist, later). Plain registers get a local
/// <see cref="RobbableRegister"/>; the taco place's two registers already carry a <see cref="FoodFixture"/>, which
/// does the same hold through <see cref="RobberyHold"/> (tap to order, hold to rob).
///
/// Host: runs the robberies. A Criminal job (Gangster, Thief, Mob Boss; we: crime is for criminal jobs only)
/// either holds use on a register for <see cref="RobSeconds"/>, or (the robbery rework, 2026-12-14) holds the clerk
/// up at gunpoint, GTA style: aiming a gun at him starts it and keeps him filling the bag, a shot near him hurries
/// him, and with no gun on him it stalls, he hits the alarm, and then the robbery fails
/// (Crime/CrimeSystem.Gunpoint.cs). The alarm makes the robber wanted, sends police and medics an alarm call through
/// <see cref="EmergencyCalls.PlaceAlarm"/> (the 911 list, marker and /respond) and warns anyone nearby: at once for
/// the register hold, after <see cref="AlarmDelay"/> (or as soon as the threat lapses) at gunpoint. Letting go,
/// walking off, going down or changing job stops it. A robbed store closes for <see cref="StoreClosedMinutes"/>
/// (Crime/CrimeSystem.Closures.cs). At the end they get cash at once (small
/// loot skips the fence; we: only goods and drugs need one): <see cref="RegisterPay"/> times the robbery's police
/// scale (<see cref="RobPayScale"/>: 1 + 0.5 per officer online, at most 5, so $1,200 to $6,000). Shooting the clerk
/// dead ends it with the bag so far on the floor (Crime/CrimeSystem.Clerk.cs). The taco place's registers have no clerk since 2026-12-10 (player
/// restaurants): they pay only the whole till, the cooks' takings (<see cref="CookStation.RobTill"/>), and can't be
/// robbed while it's empty. Cooldowns: 15 minutes per register, 3 minutes server-wide, 10 minutes per
/// robber, 1 minute on a register whose robbery was stopped (so the alarm can't be spammed).
/// The synced part is in <see cref="CrimeState"/>.
/// </summary>
public sealed partial class CrimeSystem : GameObjectSystem<CrimeSystem>
{
	public const string RegisterModel = "cashregister01";
	public const string CriminalCategory = "Criminal";

	/// <summary>How far from a register a robber may stand (feet to the register's origin).</summary>
	public const float RobReach = 200f;

	/// <summary>Players this close to a robbery get the store alarm notice.</summary>
	public const float WitnessReach = 1500f;

	/// <summary>A shopkeeper this close to a register being robbed puts his hands up.</summary>
	public const float ClerkReach = 400f;

	public const float RegisterCooldown = 15f * 60f;
	public const float ServerCooldown = 3f * 60f;
	public const float RobberCooldown = 10f * 60f;
	public const float StoppedCooldown = 60f;

	/// <summary>
	/// Payout scale per officer online, and its cap, for <see cref="PayoutScale"/> (the drug buyer's prices). Register
	/// robberies have their own since 2026-12-14 (<see cref="RobPayPerOfficer"/>, <see cref="RobPayMaxScale"/>).
	/// </summary>
	public const float ScalePerOfficer = 0.5f;
	public const float MaxScale = 2.5f;

	[Title( "Register Robbery Seconds" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 80 ), Range( 3, 120 ), Step( 1 )]
	[ConVar( "bongo.rp.rob_seconds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds a robbery takes: holding use on a register, or holding the clerk up at gunpoint at the normal pace." )]
	public static float RobSeconds { get; set; } = 20f;

	[Title( "Register Robbery Pay" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 81 ), Range( 0, 5000 ), Step( 10 )]
	[ConVar( "bongo.rp.rob_pay", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Cash from a register robbery with no police online; each officer online adds bongo.rp.rob_pay_per_officer of it again, up to bongo.rp.rob_pay_max_scale times (1200, +50% per officer, up to x5 = 6000 by default)." )]
	public static int RegisterPay { get; set; } = 1200;

	[Title( "Register Robbery Pay Per Officer" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 81 ), Range( 0, 5 ), Step( 0.1f )]
	[ConVar( "bongo.rp.rob_pay_per_officer", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Register robberies: how much of bongo.rp.rob_pay each officer online adds (0.5 = half again per officer)." )]
	public static float RobPayPerOfficer { get; set; } = 0.5f;

	[Title( "Register Robbery Pay Max Scale" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 81 ), Range( 1, 10 ), Step( 0.5f )]
	[ConVar( "bongo.rp.rob_pay_max_scale", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Register robberies: the most the police can multiply bongo.rp.rob_pay by (5 = up to 6000 at the default pay)." )]
	public static float RobPayMaxScale { get; set; } = 5f;

	/// <summary>Rockford's registers that have a name, for alarms (the map's door areas name the rest when they can).</summary>
	static readonly (Vector3 Position, string Name)[] RockfordPlaces =
	[
		(new Vector3( -14600f, 2624f, 440f ), "the west gas station"),
		(new Vector3( 968f, 3968f, 592f ), "the east gas station"),
		(new Vector3( 780f, 1950f, 580f ), "the taco place"),
	];

	public sealed class Register
	{
		public string Key { get; init; }
		public GameObject GameObject { get; init; }
		public Vector3 Position { get; init; }
		public bool IsTaco { get; init; }
		public string Place { get; set; }

		/// <summary>The door area the register stands in (rockford.rpdoors), or null: the store that closes after a robbery.</summary>
		public DoorArea Area { get; set; }
	}

	const float ScanInterval = 5f;
	const float SlowScanInterval = 30f;
	const float TickInterval = 0.1f;

	readonly List<Register> _registers = new();
	RealTimeSince _sinceScan = ScanInterval;
	RealTimeSince _sinceTick;

	public CrimeSystem( Scene scene ) : base( scene )
	{
		if ( scene.IsEditor )
			return;

		Listen( Stage.StartUpdate, 14, Tick, "CrimeSystem" );
	}

	public IReadOnlyList<Register> Registers => _registers;

	void Tick()
	{
		if ( _sinceScan >= (_registers.Count > 0 ? SlowScanInterval : ScanInterval) )
		{
			_sinceScan = 0;
			Scan();
		}

		if ( Networking.IsHost && _sinceTick >= TickInterval )
		{
			_sinceTick = 0;
			TickRobberies();
		}
	}

	// ---- who's who ----

	/// <summary>Gangster, Thief, Mob Boss: the jobs that may rob (2026-12-09: criminal jobs only).</summary>
	public static bool IsCriminal( PlayerData data ) =>
		data.IsValid() && string.Equals( data.CurrentJob?.Category?.Trim(), CriminalCategory, StringComparison.OrdinalIgnoreCase );

	static IEnumerable<PlayerData> Online => PlayerData.All.Where( x => x.IsValid() && x.Network.Owner is not null );

	/// <summary>Civil Protection and the Police Chief online (the Mayor doesn't count: he has no baton).</summary>
	public static int OfficersOnline() => Game.ActiveScene is null ? 0 : Online.Count( CitySystem.IsOfficer );

	/// <summary>Crimes pay more with police online, so criminals want cops around and a solo robber still earns.</summary>
	public static float PayoutScale() => MathF.Min( MaxScale, 1f + ScalePerOfficer * OfficersOnline() );

	/// <summary>A register robbery's police scale (2026-12-14: "if the police are on, it could scale up to like a couple thousand ... three, four, five, six").</summary>
	public static float RobPayScale() => MathF.Max( 1f, MathF.Min( MathF.Max( 1f, RobPayMaxScale ), 1f + MathF.Max( 0f, RobPayPerOfficer ) * OfficersOnline() ) );

	/// <summary>What a shop register robbery pays right now (the taco place's pays its till instead).</summary>
	public static int RobberyPay() => (int)MathF.Round( RegisterPay * RobPayScale() );

	// ---- the map ----

	public static string RegisterKey( Vector3 position ) =>
		$"reg:{(int)MathF.Round( position.x )},{(int)MathF.Round( position.y )},{(int)MathF.Round( position.z )}";

	static string ModelKey( Model model )
	{
		var path = model?.ResourcePath;
		if ( string.IsNullOrEmpty( path ) ) path = model?.Name;
		if ( string.IsNullOrEmpty( path ) ) return null;

		var name = Path.GetFileNameWithoutExtension( path );
		if ( name.EndsWith( "_c", StringComparison.OrdinalIgnoreCase ) ) name = name[..^2];
		return name;
	}

	bool IsRockford()
	{
		var map = Scene.GetAllComponents<MapInstance>().FirstOrDefault( x => !string.IsNullOrWhiteSpace( x.MapName ) );
		var name = map?.MapName ?? LaunchArguments.Map;
		return MapIdents.IsRockford( name );
	}

	void Scan()
	{
		_registers.RemoveAll( x => !x.GameObject.IsValid() );

		var rockford = IsRockford();
		var added = 0;

		foreach ( var renderer in Scene.GetAllComponents<ModelRenderer>() )
		{
			var go = renderer.GameObject;
			if ( !go.IsValid() || !go.Enabled ) continue;
			if ( !string.Equals( ModelKey( renderer.Model ), RegisterModel, StringComparison.OrdinalIgnoreCase ) ) continue;

			// map props only: a register spawned from the spawn menu isn't a shop's
			if ( !MapProps.IsMapObject( go ) ) continue;
			if ( _registers.Any( x => x.GameObject == go ) ) continue;

			var position = go.WorldPosition;

			// the bank's teller line is the bank's (BankTerminal), and the vault is a heist of its own, later
			if ( rockford && BankSystem.RockfordTellerLine.Contains( position ) ) continue;

			var taco = rockford && FoodSystem.RockfordTacoPlace.Contains( position );
			var register = new Register { Key = RegisterKey( position ), GameObject = go, Position = position, IsTaco = taco };
			register.Area = DoorRules.ForScene( Scene )?.FindArea( position );
			register.Place = PlaceName( register, rockford );
			_registers.Add( register );
			added++;

			// the taco place's registers are pressed through their FoodFixture (tap to order, hold to rob)
			if ( !taco && go.Components.Get<RobbableRegister>() is null )
			{
				var robbable = go.Components.Create<RobbableRegister>();
				robbable.Key = register.Key;
			}
		}

		if ( added > 0 )
			Log.Info( $"Crime: {added} robbable registers found ({_registers.Count} in all, {_registers.Count( x => x.IsTaco )} at the taco place)" );
	}

	string PlaceName( Register register, bool rockford )
	{
		var area = DoorRules.ForScene( Scene )?.FindArea( register.Position )?.Name;
		if ( !string.IsNullOrWhiteSpace( area ) )
			return area;

		if ( rockford )
			foreach ( var (position, name) in RockfordPlaces )
				if ( position.Distance( register.Position ) < 400f )
					return name;

		return "a store";
	}

	public Register FindRegister( string key ) => key is null ? null : _registers.FirstOrDefault( x => x.Key == key );

	/// <summary>The register nearest to <paramref name="position"/> within <paramref name="reach"/>, or null.</summary>
	public Register FindRegisterNear( Vector3 position, float reach )
	{
		Register best = null;
		var bestDistance = reach;
		foreach ( var register in _registers )
		{
			var distance = register.Position.Distance( position );
			if ( distance > bestDistance ) continue;
			best = register;
			bestDistance = distance;
		}

		return best;
	}

	/// <summary>Every peer: whether a register within <paramref name="reach"/> of a point is being robbed (the clerk's cue).</summary>
	public static bool IsRobberyNear( Vector3 position, float reach ) => FindRobberyNear( position, reach ) is not null;

	/// <summary>Every peer: the robbery at a register within <paramref name="reach"/> of a point, or null.</summary>
	public static CrimeState.Robbery FindRobberyNear( Vector3 position, float reach )
	{
		var state = CrimeState.Current;
		var system = Current;
		if ( !state.IsValid() || system is null || state.Robberies.Count == 0 )
			return null;

		foreach ( var robbery in state.AllRobberies() )
			if ( system.FindRegister( robbery.Key ) is { } register && register.Position.Distance( position ) <= reach )
				return robbery;

		return null;
	}

	// ---- host: robberies ----

	sealed class Robbery
	{
		public Register Register;
		public PlayerData Robber;

		/// <summary>Held up at gunpoint (aiming at or shooting near the clerk), not the hold-use register flow.</summary>
		public bool Gunpoint;

		/// <summary>The clerk behind this register, or null (a register with nobody at it).</summary>
		public ShopNpc Clerk;

		public float Progress;
		public float StartedAt;
		public float LastThreatAt;
		public float LastShotAt = -1000f;
		public bool Alarm;
		public bool Threatened;
		public bool Hurried;
	}

	readonly Dictionary<string, Robbery> _active = new();
	readonly Dictionary<long, float> _robberReadyAt = new();
	float _serverReadyAt;
	float _lastRobberyTick = -1f;

	/// <summary>Host: the crime state object, created on first use.</summary>
	CrimeState EnsureState()
	{
		var state = Scene.Get<CrimeState>();
		if ( state.IsValid() || !Networking.IsHost )
			return state;

		return CrimeState.Create( Scene );
	}

	static void Tell( PlayerData data, string icon, Color color, string text, float seconds = 4f )
	{
		if ( data?.Network.Owner is { } to )
			Notices.SendNotice( to, icon, color, text, seconds );
	}

	/// <summary>The restaurant's cook station a taco place register belongs to, or null.</summary>
	static CookStation TacoStation( Register register ) => CookStation.FindRestaurant( register.Position, CookStation.RestaurantReach );

	/// <summary>What's in the taco place's till (synced, so this answers on every peer).</summary>
	static int TacoTill( Register register ) => TacoStation( register )?.TillTotal ?? 0;

	/// <summary>Whether this player is robbing anything right now (host).</summary>
	public bool IsRobbing( PlayerData data ) => data.IsValid() && _active.Values.Any( x => x.Robber == data );

	/// <summary>
	/// Why this player can't rob this register now, or null. <paramref name="gunpoint"/>: held up from across the
	/// counter, so the reach check is the caller's (the clerk within <see cref="GunpointRange"/>), not the register's.
	/// </summary>
	public string WhyCantRob( PlayerData data, Register register, bool gunpoint = false )
	{
		var player = data.IsValid() ? data.Player : null;
		var state = CrimeState.Current;

		if ( !IsCriminal( data ) ) return "Only criminals rob registers (Gangster, Thief, Mob Boss).";
		if ( data.IsJailed ) return "You're in jail.";
		if ( !player.IsValid() || player.Health <= 0 || player.IsDowned ) return "You need to be up for that.";
		if ( register is null ) return "That isn't a register you can rob.";
		if ( !gunpoint && player.WorldPosition.Distance( register.Position ) > RobReach ) return "Get up to the register.";
		if ( _active.Values.Any( x => x.Robber == data ) ) return "You're already robbing a register.";
		if ( _active.ContainsKey( register.Key ) ) return "Someone's already robbing this register.";

		// robbed already: the whole store is shut (Crime/CrimeSystem.Closures.cs), not just this register
		var closed = ClosedLeftAt( register.Position );
		if ( closed > 0f ) return $"{CapitalPlace( register )} is closed after a robbery. Back in {JobManager.FormatCooldown( closed )}.";

		var cooldown = state.IsValid() ? state.CooldownLeft( register.Key ) : 0f;
		if ( cooldown > 0f ) return $"This register was emptied. Back in {JobManager.FormatCooldown( cooldown )}.";

		// the taco place has no clerk and no shop money since 2026-12-10 (player restaurants): only the cooks' takings
		if ( register.IsTaco && TacoTill( register ) <= 0 ) return "The till is empty: nothing to take.";

		if ( Time.Now < _serverReadyAt ) return $"The city's on alert after the last robbery. Try again in {JobManager.FormatCooldown( _serverReadyAt - Time.Now )}.";

		if ( _robberReadyAt.TryGetValue( data.SteamId, out var mine ) && Time.Now < mine )
			return $"You robbed a store not long ago. Lie low for {JobManager.FormatCooldown( mine - Time.Now )}.";

		return null;
	}

	static string CapitalPlace( Register register )
	{
		var place = register.Place ?? "the store";
		return place.Length > 0 ? char.ToUpperInvariant( place[0] ) + place[1..] : place;
	}

	/// <summary>Host: <paramref name="data"/> starts robbing the register <paramref name="key"/> by holding use on it. Tells them why not if they can't.</summary>
	public bool TryStartRobbery( PlayerData data, string key ) => TryStart( data, FindRegister( key ), null, gunpoint: false, quiet: false );

	/// <summary>
	/// Host: start a robbery. The hold-use flow rings the alarm at once, as it always did; a hold-up at gunpoint
	/// starts quiet, and the clerk sets the alarm off when the robber stops threatening him, or after
	/// <see cref="AlarmDelay"/> anyway (Crime/CrimeSystem.Gunpoint.cs). <paramref name="quiet"/>: no refusal notice
	/// (the gunpoint scan asks every tick and throttles its own).
	/// </summary>
	bool TryStart( PlayerData data, Register register, ShopNpc clerk, bool gunpoint, bool quiet )
	{
		if ( !Networking.IsHost || !data.IsValid() ) return false;

		var reason = WhyCantRob( data, register, gunpoint );
		if ( reason is not null )
		{
			if ( !quiet ) Tell( data, "block", Color.Orange, reason, 3f );
			return false;
		}

		var state = EnsureState();
		if ( !state.IsValid() ) return false;

		var robbery = new Robbery
		{
			Register = register,
			Robber = data,
			Gunpoint = gunpoint,
			Clerk = clerk.IsValid() ? clerk : ClerkFor( register ),
			StartedAt = Time.Now,
			LastThreatAt = Time.Now,
			Threatened = true,
		};
		_active[register.Key] = robbery;

		Log.Info( $"[Crime] {data.SteamId} {data.DisplayName} started robbing the register at {register.Place} {register.Key} ({(gunpoint ? "at gunpoint" : "holding use")})" );

		if ( !gunpoint || AlarmDelay <= 0f )
			RaiseAlarm( robbery, byClerk: false );

		if ( gunpoint )
			Tell( data, "payments", Color.Yellow, robbery.Clerk.IsValid()
				? "Hold-up: keep your gun on the clerk while he fills the bag. Shoot near him to hurry him up."
				: "Hold-up: keep your gun on the register.", 5f );
		else
			Tell( data, "payments", Color.Yellow, $"Robbing the register: stay on it for {(int)MathF.Ceiling( MathF.Max( 1f, RobSeconds ) )} s. The alarm is ringing.", 4f );

		SyncRobbery( robbery );
		return true;
	}

	/// <summary>Host: the store alarm. Wanted, police and medics through the 911 list, a warning to anyone close by, the bell.</summary>
	void RaiseAlarm( Robbery robbery, bool byClerk )
	{
		if ( robbery.Alarm ) return;
		robbery.Alarm = true;

		var register = robbery.Register;
		var data = robbery.Robber;

		data.SetWanted( $"Store robbery at {register.Place}" );
		EmergencyCalls.Current?.PlaceAlarm( "Store alarm", $"Robbery in progress at {register.Place}", register.Position );

		foreach ( var other in Online )
		{
			if ( other == data || other.Player is not { } body || !body.IsValid() ) continue;
			if ( body.WorldPosition.Distance( register.Position ) > WitnessReach ) continue;
			Tell( other, "notifications_active", Color.Red, $"Store alarm: someone's robbing the register at {register.Place}!", 5f );
		}

		Log.Info( $"[Crime] alarm at {register.Place} {register.Key} ({(byClerk ? "the clerk, unthreatened" : robbery.Gunpoint ? "the delay ran out" : "at the start")})" );

		if ( robbery.Gunpoint )
			Tell( data, "notifications_active", Color.Red, byClerk
				? "The clerk hit the alarm! Police are on the way."
				: "The alarm's ringing: police are on the way.", 4f );
	}

	/// <summary>Host: the robber let go of the register (or was stopped); the register cools for a minute.</summary>
	public void StopRobbery( PlayerData data, string why ) => StopRobbery( data, why, holdOnly: false );

	/// <summary>Host: as <see cref="StopRobbery(PlayerData, string)"/>; <paramref name="holdOnly"/> leaves a hold-up at gunpoint running (letting go of use doesn't end one).</summary>
	public void StopRobbery( PlayerData data, string why, bool holdOnly )
	{
		if ( !Networking.IsHost || !data.IsValid() ) return;

		var robbery = _active.Values.FirstOrDefault( x => x.Robber == data );
		if ( robbery is null || (holdOnly && robbery.Gunpoint) ) return;

		Cancel( robbery, why );
	}

	void Cancel( Robbery robbery, string why )
	{
		_active.Remove( robbery.Register.Key );

		var state = EnsureState();
		if ( state.IsValid() )
		{
			state.ClearRobbery( robbery.Register.Key );
			state.SetReadyAt( robbery.Register.Key, MathF.Max( Time.Now + StoppedCooldown, Time.Now + state.CooldownLeft( robbery.Register.Key ) ) );
		}

		Log.Info( $"[Crime] robbery at {robbery.Register.Place} stopped: {why}" );
		if ( !string.IsNullOrEmpty( why ) )
			Tell( robbery.Robber, "block", Color.Orange, $"Robbery stopped: {why}", 3f );
	}

	void TickRobberies()
	{
		var delta = _lastRobberyTick < 0f ? TickInterval : Math.Clamp( Time.Now - _lastRobberyTick, 0f, 0.5f );
		_lastRobberyTick = Time.Now;

		TickGunpointStarts( delta );
		TickClosures();

		if ( _active.Count == 0 ) return;

		foreach ( var robbery in _active.Values.ToList() )
		{
			var data = robbery.Robber;
			var player = data.IsValid() ? data.Player : null;

			if ( !data.IsValid() || data.Network.Owner is null ) { Cancel( robbery, null ); continue; }
			if ( data.IsJailed ) { Cancel( robbery, "you were arrested." ); continue; }
			if ( !player.IsValid() || player.Health <= 0 || player.IsDowned ) { Cancel( robbery, "you went down." ); continue; }
			if ( !IsCriminal( data ) ) { Cancel( robbery, "you changed job." ); continue; }

			if ( robbery.Gunpoint )
			{
				if ( player.WorldPosition.Distance( ThreatPoint( robbery ) ) > GunpointRange * 1.5f ) { Cancel( robbery, "you left the store." ); continue; }
			}
			else if ( player.WorldPosition.Distance( robbery.Register.Position ) > RobReach * 1.5f ) { Cancel( robbery, "you left the register." ); continue; }

			// the pace: holding use, or a gun on the clerk, fills the bag at the normal pace; a shot near him (recently)
			// hurries him; nobody threatening him stalls it, and he goes for the alarm, then gives up on you
			var hurried = Time.Now - robbery.LastShotAt < ShotBoostSeconds;
			var threatened = hurried || !robbery.Gunpoint || IsThreatening( player, robbery );

			robbery.Hurried = hurried;
			robbery.Threatened = threatened;

			if ( threatened )
			{
				robbery.LastThreatAt = Time.Now;
				robbery.Progress += delta / MathF.Max( 1f, RobSeconds ) * (hurried ? MathF.Max( 1f, ShotBoost ) : 1f);
			}

			var unthreatened = Time.Now - robbery.LastThreatAt;
			if ( !robbery.Alarm && robbery.Gunpoint )
			{
				if ( unthreatened >= AlarmGrace ) RaiseAlarm( robbery, byClerk: true );
				else if ( Time.Now - robbery.StartedAt >= AlarmDelay ) RaiseAlarm( robbery, byClerk: false );
			}

			if ( robbery.Gunpoint && unthreatened >= MathF.Max( AlarmGrace, StallSeconds ) )
			{
				Cancel( robbery, "you lost control of the clerk. Keep your gun on him." );
				continue;
			}

			if ( robbery.Progress >= 1f )
			{
				Complete( robbery );
				continue;
			}

			SyncRobbery( robbery );
		}
	}

	/// <summary>Host: the synced line for this robbery (progress to the hundredth, so it changes a few times a second, not every tick).</summary>
	void SyncRobbery( Robbery robbery )
	{
		var state = EnsureState();
		if ( !state.IsValid() || robbery.Robber?.Network.Owner is not { } owner ) return;

		var pace = robbery.Hurried ? MathF.Max( 1f, ShotBoost ) : 1f;
		var left = MathF.Ceiling( (1f - robbery.Progress) * MathF.Max( 1f, RobSeconds ) / pace );
		var stalled = robbery.Gunpoint && !robbery.Threatened;

		var flags = (robbery.Alarm ? "a" : "") + (robbery.Gunpoint ? "g" : "") + (robbery.Threatened ? "t" : "")
			+ (robbery.Hurried ? "h" : "") + (stalled ? "s" : "");

		state.SetRobbery( robbery.Register.Key, owner.Id, MathF.Floor( robbery.Progress * 100f ) / 100f, left, flags );
	}

	void Complete( Robbery robbery )
	{
		var register = robbery.Register;
		var data = robbery.Robber;
		_active.Remove( register.Key );

		var state = EnsureState();
		if ( state.IsValid() )
		{
			state.ClearRobbery( register.Key );
			state.SetReadyAt( register.Key, Time.Now + RegisterCooldown );
		}

		_serverReadyAt = Time.Now + ServerCooldown;
		_robberReadyAt[data.SteamId] = Time.Now + RobberCooldown;

		// a shop's register pays the flat sum; the taco place's (no clerk, a player restaurant's point of sale since
		// 2026-12-10) only what the cooks have in the till, so an unwatched register isn't free city money
		var pay = register.IsTaco ? 0 : RobberyPay();

		var till = 0;
		if ( register.IsTaco && TacoStation( register ) is { } station )
		{
			till = station.RobTill();
			if ( till > 0 )
				foreach ( var cook in Online.Where( FoodCatalog.IsCook ) )
					Tell( cook, "warning", Color.Orange, $"The taco place's till was robbed: {MoneyFormatter.Format( till )} gone.", 5f );
		}

		var total = pay + till;
		data.GiveMoney( total );

		// the store shuts for a while (2026-12-13); the taco place is a player's restaurant and stays open
		if ( !register.IsTaco )
			CloseStore( register );

		// a hold-up that finished before the alarm: the clerk calls it in as you leave, so a robbery always makes you wanted
		if ( !robbery.Alarm )
			RaiseAlarm( robbery, byClerk: true );

		Log.Info( $"[Crime] {data.SteamId} {data.DisplayName} robbed the register at {register.Place} {register.Key} for {total} ({pay} register, {till} till, {OfficersOnline()} officers online, {(robbery.Gunpoint ? "at gunpoint" : "holding use")}{(robbery.Alarm ? "" : ", no alarm")})" );
		if ( register.IsTaco )
			Tell( data, "payments", till > 0 ? Color.Green : Color.Orange, till > 0
				? $"Robbed the till: +{MoneyFormatter.Format( till )}. Get out of there!"
				: "Someone emptied the till first: nothing in it. Get out of there!", 5f );
		else
			Tell( data, "payments", Color.Green, $"Robbed: +{MoneyFormatter.Format( total )}. Get out of there!", 5f );
	}

	// ---- host: tests (/crimetest) ----

	/// <summary>Host, for /crimetest: every cooldown gone (registers, server, robbers), every store open again, every shot clerk back.</summary>
	internal void ResetCooldowns()
	{
		_serverReadyAt = 0f;
		_robberReadyAt.Clear();
		_refusedAt.Clear();
		_clerkHits.Clear();
		EnsureState()?.ClearCooldowns();
		EnsureState()?.ClearClosures();
		EnsureState()?.ClearDeadClerks();
	}

	/// <summary>Host, for /crimetest threat: hold up the nearest clerk within reach as if you'd aimed at him (all the real checks).</summary>
	internal bool StartGunpointNear( PlayerData data, float reach, out string why )
	{
		why = null;
		var player = data.IsValid() ? data.Player : null;
		if ( !player.IsValid() ) { why = "You need to be alive for that."; return false; }

		var clerk = Clerks()
			.Where( x => !x.IsDead && x.WorldPosition.Distance( player.WorldPosition ) <= reach )
			.OrderBy( x => x.WorldPosition.Distance( player.WorldPosition ) )
			.FirstOrDefault();
		if ( clerk is null ) { why = $"No shop clerk within {(int)reach}."; return false; }

		var register = RegisterForClerk( clerk );
		if ( register is null ) { why = $"{clerk.DisplayName} has no register to rob."; return false; }

		return TryStart( data, register, clerk, gunpoint: true, quiet: false );
	}

	/// <summary>Host, for /crimetest close: the store at this register closes now, as if it had just been robbed.</summary>
	internal void CloseStoreNow( Register register ) => CloseStore( register );

	/// <summary>Host, for /crimetest skip: this player's robbery ends now, as if the timer ran out.</summary>
	internal bool FinishNow( PlayerData data )
	{
		var robbery = _active.Values.FirstOrDefault( x => x.Robber == data );
		if ( robbery is null ) return false;

		Complete( robbery );
		return true;
	}

	internal string Describe( Vector3 from )
	{
		var state = CrimeState.Current;
		var lines = _registers
			.OrderBy( x => x.Position.Distance( from ) )
			.Select( x =>
			{
				var cooldown = state.IsValid() ? state.CooldownLeft( x.Key ) : 0f;
				var closed = ClosedLeftAt( x.Position );
				var status = _active.TryGetValue( x.Key, out var robbery )
					? $"being robbed ({(robbery.Gunpoint ? "gunpoint" : "hold")}, {(int)(robbery.Progress * 100f)}%{(robbery.Alarm ? ", alarm" : "")})"
					: closed > 0f ? $"store closed {JobManager.FormatCooldown( closed )}"
					: cooldown > 0f ? $"cooling {JobManager.FormatCooldown( cooldown )}" : "ready";
				var clerk = ClerkFor( x );
				return $"{x.Key} {x.Place}{(x.IsTaco ? " (taco till)" : "")}{(clerk.IsValid() ? ", clerk" : "")}: {status}, {(int)x.Position.Distance( from )} away";
			} );

		return string.Join( "; ", lines );
	}

	internal string DescribeCooldowns( PlayerData data )
	{
		var server = _serverReadyAt > Time.Now ? JobManager.FormatCooldown( _serverReadyAt - Time.Now ) : "none";
		var mine = data.IsValid() && _robberReadyAt.TryGetValue( data.SteamId, out var at ) && at > Time.Now ? JobManager.FormatCooldown( at - Time.Now ) : "none";
		return $"server-wide {server}, yours {mine}";
	}
}
