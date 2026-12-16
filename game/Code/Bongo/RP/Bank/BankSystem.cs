using System.IO;
using Sandbox.UI;

/// <summary>
/// bongo.game: banking (docs/banking.md). Cash you carry can be robbed and part of it drops when you die; money
/// in the bank is safe and earns a little interest. Deposits and withdrawals happen only at an ATM or the bank's
/// teller line, never remotely (2026-12-09: "try and enforce realistic role play").
///
/// Every peer: finds the map's ATMs (model atm01; Rockford places 10) and, on Rockford, the six registers of
/// the bank's teller line, by model file name like <see cref="MapDoors"/>, and adds a local
/// <see cref="BankTerminal"/> to each. Same map, same scan, so every peer agrees where they are; the host
/// uses its own list to check that a deposit or withdrawal comes from someone standing at one.
///
/// Host: interest (accrued every minute, paid every <see cref="InterestInterval"/>), the cash drop on death,
/// and <see cref="TakeRobberyCut"/> for the bank robbery to call later. Owner's machine: asks once for its
/// balance after joining.
/// </summary>
public sealed class BankSystem : GameObjectSystem<BankSystem>, Component.IDamageable.IEvents
{
	public const string AtmModel = "atm01";
	public const string RegisterModel = "cashregister01";

	/// <summary>
	/// Rockford's teller line: six cashregister01 at y -3340, x -3668 to -3100, z 80 (read from the map's
	/// scene file, docs/investigations/2026-12-03-rockford-survey.md). Registers outside this box (shops, gas
	/// stations) are left for the register robbery.
	/// </summary>
	internal static readonly BBox RockfordTellerLine = new( new Vector3( -3720f, -3400f, 20f ), new Vector3( -3050f, -3280f, 160f ) );

	/// <summary>How far from a terminal (player origin to prop origin) the host accepts a transaction.</summary>
	public const float UseReach = 200f;

	const float ScanInterval = 5f;
	const float AccrueSeconds = 60f;

	[Title( "Salary Into The Bank" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 40 )]
	[ConVar( "bongo.rp.bank.salary_to_bank", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Salaries are paid into the bank like a paycheck. Off: paid as cash." )]
	public static bool SalaryToBank { get; set; } = true;

	[Title( "Bank Interest %/hour" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 41 ), Range( 0, 5 ), Step( 0.1f )]
	[ConVar( "bongo.rp.bank.interest_rate", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Percent of a bank balance paid as interest per hour played. 0 turns interest off." )]
	public static float InterestRatePerHour { get; set; } = 0.5f;

	[Title( "Bank Interest Cap/hour" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 42 ), Range( 0, 10000 ), Step( 50 )]
	[ConVar( "bongo.rp.bank.interest_cap", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Most interest one player earns per hour, in dollars." )]
	public static int InterestCapPerHour { get; set; } = 250;

	[Title( "Bank Interest Payout Interval" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 43 ), Range( 60, 3600 ), Step( 60 )]
	[ConVar( "bongo.rp.bank.interest_interval", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds between interest payments. Interest accrues every minute online and is paid in one go." )]
	public static float InterestInterval { get; set; } = 600f;

	[Title( "Cash Dropped On Death %" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 44 ), Range( 0, 100 ), Step( 5 )]
	[ConVar( "bongo.rp.death_cash_drop", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Percent of carried cash dropped as a pickup where a player dies. The bank is never touched." )]
	public static int DeathCashDropPercent { get; set; } = 25;

	readonly List<BankTerminal> _terminals = new();
	readonly Dictionary<PlayerData, double> _interestOwed = new();

	RealTimeSince _sinceScan = ScanInterval;
	RealTimeSince _sinceAccrue;
	RealTimeSince _sincePayout;
	RealTimeSince _sinceBalanceRequest = 999f;

	public BankSystem( Scene scene ) : base( scene )
	{
		if ( scene.IsEditor )
			return;

		Listen( Stage.StartUpdate, 0, Tick, "BankSystem" );
	}

	/// <summary>The terminals found so far on this peer.</summary>
	public IReadOnlyList<BankTerminal> Terminals => _terminals;

	void Tick()
	{
		if ( _sinceScan >= ScanInterval )
		{
			_sinceScan = 0;
			Scan();
		}

		if ( Networking.IsHost )
			TickInterest();

		if ( !Application.IsDedicatedServer )
			RequestOwnBalance();
	}

	// ---- terminals ----

	static string ModelKey( Model model )
	{
		var path = model?.ResourcePath;
		if ( string.IsNullOrEmpty( path ) )
			path = model?.Name;
		if ( string.IsNullOrEmpty( path ) )
			return null;

		var name = Path.GetFileNameWithoutExtension( path );
		if ( name.EndsWith( "_c", StringComparison.OrdinalIgnoreCase ) )
			name = name[..^2];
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
		_terminals.RemoveAll( x => !x.IsValid() );

		var rockford = IsRockford();
		int atms = 0, tellers = 0;

		foreach ( var renderer in Scene.GetAllComponents<ModelRenderer>() )
		{
			var go = renderer.GameObject;
			if ( !go.IsValid() || !go.Enabled )
				continue;

			var key = ModelKey( renderer.Model );
			if ( key is null )
				continue;

			BankTerminal.Kinds kind;
			if ( string.Equals( key, AtmModel, StringComparison.OrdinalIgnoreCase ) )
				kind = BankTerminal.Kinds.Atm;
			else if ( rockford && string.Equals( key, RegisterModel, StringComparison.OrdinalIgnoreCase ) && RockfordTellerLine.Contains( go.WorldPosition ) )
				kind = BankTerminal.Kinds.Teller;
			else
				continue;

			// map props only (MapProps): the ATM model spawned from the spawn menu isn't a bank
			if ( go.Components.Get<BankTerminal>() is not null || !MapProps.IsMapObject( go ) )
				continue;

			var terminal = go.Components.Create<BankTerminal>();
			terminal.Kind = kind;
			_terminals.Add( terminal );

			if ( kind == BankTerminal.Kinds.Atm ) atms++;
			else tellers++;
		}

		if ( atms + tellers > 0 )
			Log.Info( $"Bank: {atms} ATMs and {tellers} teller registers found; {_terminals.Count} terminals in all" );
	}

	/// <summary>The closest terminal within <paramref name="reach"/> of <paramref name="position"/>, or null.</summary>
	public BankTerminal FindTerminalNear( Vector3 position, float reach = UseReach )
	{
		BankTerminal best = null;
		var bestDistance = reach;

		foreach ( var terminal in _terminals )
		{
			if ( !terminal.IsValid() ) continue;

			var distance = terminal.WorldPosition.Distance( position );
			if ( distance > bestDistance ) continue;

			best = terminal;
			bestDistance = distance;
		}

		return best;
	}

	/// <summary>Host: a deposit (cash to bank) or withdrawal for a player standing at a terminal.</summary>
	public static bool TryTransact( Player player, bool deposit, int amount )
	{
		if ( !Networking.IsHost || !player.IsValid() || !player.PlayerData.IsValid() ) return false;

		var owner = player.Network.Owner;
		string error;

		if ( player.IsDowned || player.Health <= 0 )
			error = "You can't bank right now.";
		else if ( Current?.FindTerminalNear( player.WorldPosition ) is null )
			error = "You need to be at an ATM or the bank's teller line.";
		else if ( deposit ? player.PlayerData.TryDeposit( amount, out error ) : player.PlayerData.TryWithdraw( amount, out error ) )
			return true;

		if ( owner is not null && !string.IsNullOrEmpty( error ) )
			Notices.SendNotice( owner, "block", Color.Red, error, 3 );

		return false;
	}

	// ---- interest ----

	/// <summary>Host: interest accrues every minute a player is online and is paid every <see cref="InterestInterval"/>.</summary>
	void TickInterest()
	{
		if ( _sinceAccrue >= AccrueSeconds )
		{
			_sinceAccrue = 0;
			Accrue( AccrueSeconds / 3600.0 );
		}

		if ( _sincePayout >= MathF.Max( 60f, InterestInterval ) )
		{
			_sincePayout = 0;
			PayInterest();
		}
	}

	void Accrue( double hours )
	{
		foreach ( var key in _interestOwed.Keys.Where( x => !x.IsValid() || x.Network.Owner is null ).ToList() )
			_interestOwed.Remove( key );

		var rate = Math.Max( 0.0, InterestRatePerHour ) / 100.0;
		var cap = Math.Max( 0, InterestCapPerHour );
		if ( rate <= 0 || cap <= 0 )
			return;

		foreach ( var data in Scene.GetAll<PlayerData>() )
		{
			if ( !data.IsValid() || data.Network.Owner is null || data.BankBalance <= 0 )
				continue;

			var earned = Math.Min( data.BankBalance * rate, cap ) * hours;
			_interestOwed[data] = _interestOwed.GetValueOrDefault( data ) + earned;
		}
	}

	/// <summary>Host: pays the whole dollars owed; the cents carry over to the next payment (lost on leaving).</summary>
	void PayInterest()
	{
		foreach ( var (data, owed) in _interestOwed.ToList() )
		{
			if ( !data.IsValid() || data.Network.Owner is null )
			{
				_interestOwed.Remove( data );
				continue;
			}

			var whole = (int)Math.Floor( owed );
			if ( whole <= 0 )
				continue;

			// no toast: the HUD's bank line shows the new balance and the +amount for a few seconds
			data.GiveBank( whole );
			_interestOwed[data] = owed - whole;
		}
	}

	/// <summary>Host, for /banktest: accrues <paramref name="hours"/> of interest for everyone online and pays it now.</summary>
	internal void PayInterestNow( double hours )
	{
		Accrue( hours );
		PayInterest();
		_sincePayout = 0;
	}

	// ---- death ----

	/// <summary>
	/// Host: a share of the cash the player carried drops where they died, as a normal money pickup. Player.Kill
	/// raises this on the host before the body is destroyed (every death: shot, bled out, gave up, /kill).
	/// </summary>
	void Component.IDamageable.IEvents.OnDied( Component.IDamageable.DeathEvent e )
	{
		if ( !Networking.IsHost || e.Victim?.GetComponent<Player>() is not { } player || !player.IsValid() )
			return;

		var data = player.PlayerData;
		var percent = Math.Clamp( DeathCashDropPercent, 0, 100 );
		if ( !data.IsValid() || percent <= 0 || data.Money <= 0 )
			return;

		var share = (int)Math.Floor( data.Money * (percent / 100.0) );
		if ( share <= 0 )
			return;

		// Somewhere to land: a body that fell out of the world keeps its cash rather than dropping it into the void.
		var from = player.WorldPosition + Vector3.Up * 32f;
		var ground = Scene.Trace.Ray( from, from + Vector3.Down * 2000f )
			.IgnoreGameObjectHierarchy( player.GameObject )
			.WithoutTags( "player", "ragdoll" )
			.Run();

		if ( !ground.Hit )
			return;

		if ( !data.TryTakeMoney( share ) )
			return;

		if ( !MoneyStack.TrySpawnAt( ground.EndPosition + Vector3.Up * 12f, share ) )
		{
			data.GiveMoney( share );
			return;
		}

		if ( data.Network.Owner is not null )
			Notices.SendNotice( data.Network.Owner, "payments", Color.Orange, $"You dropped {MoneyFormatter.Format( share )} where you died. Bank your cash at an ATM.", 5 );
	}

	// ---- the bank robbery's cut ----

	/// <summary>
	/// Host: the hook for the bank robbery (docs/jobs-crime-and-trade.md 5.7; we said yes, 2026-12-09). Takes
	/// <paramref name="fraction"/> of every online player's bank balance, at most <paramref name="maxPerPlayer"/>
	/// each, tells each of them, and returns the total taken. The money is gone from the accounts; the caller
	/// decides what the robbers get (bank robbery loot is plain cash), e.g. add the total to the pallet.
	/// Offline players' balances (in their save files) are not touched: they weren't there to stop it.
	/// </summary>
	public static int TakeRobberyCut( float fraction = 0.01f, int maxPerPlayer = 200 )
	{
		if ( !Networking.IsHost || fraction <= 0f || maxPerPlayer <= 0 )
			return 0;

		var scene = Current?.Scene ?? Game.ActiveScene;
		if ( scene is null )
			return 0;

		var total = 0;
		foreach ( var data in scene.GetAll<PlayerData>().ToList() )
		{
			if ( !data.IsValid() || data.Network.Owner is null || data.BankBalance <= 0 )
				continue;

			var cut = Math.Min( maxPerPlayer, (int)Math.Floor( data.BankBalance * (double)fraction ) );
			if ( cut <= 0 || !data.TryTakeBank( cut ) )
				continue;

			total += cut;
			Notices.SendNotice( data.Network.Owner, "account_balance", Color.Red, $"The bank was robbed: -{MoneyFormatter.Format( cut )} from your savings.", 5 );
		}

		return total;
	}

	// ---- the owner's balance ----

	/// <summary>This machine's player asks the host for its balance until the first one arrives.</summary>
	void RequestOwnBalance()
	{
		if ( _sinceBalanceRequest < 3f )
			return;

		var data = PlayerData.All.FirstOrDefault( x => x.IsValid() && x.IsMe );
		if ( !data.IsValid() || data.LocalBankBalance >= 0 )
			return;

		_sinceBalanceRequest = 0;
		data.RequestBankBalance();
	}
}
