using Sandbox.UI;

/// <summary>
/// bongo.game: what everyone can see of the city (docs/jobs-government.md, section 6): the mayor's text laws
/// and ordinances, the salary tax, the treasury, the lockdown and the lottery. One per scene, host-owned and
/// networked, created on first use by <see cref="CitySystem"/> (like JobVoteManager). The host writes,
/// everyone reads. The Laws tab and the chat commands ask for changes through the host RPCs at the bottom,
/// which go through the same checks as the commands (<see cref="CitySystem"/>).
/// </summary>
public sealed class CityState : Component
{
	/// <summary>Money in the city's account: salary tax and the lottery's cut. Saved to bongo/rp/city.json.</summary>
	[Sync( SyncFlags.FromHost )] public int Treasury { get; internal set; }

	/// <summary>Percent of every salary that goes to the treasury, 0 without a mayor.</summary>
	[Sync( SyncFlags.FromHost )] public int TaxPercent { get; internal set; }

	/// <summary>The ordinances in force (<see cref="CityOrdinance"/> flags).</summary>
	[Sync( SyncFlags.FromHost )] public int Ordinances { get; internal set; }

	/// <summary>The mayor's text laws, one per line, each "posted time TAB text". Read <see cref="TextLaws"/>.</summary>
	[Sync( SyncFlags.FromHost )] public string LawsBlob { get; internal set; }

	[Sync( SyncFlags.FromHost )] public CityLockdownPhase LockdownPhase { get; internal set; }

	/// <summary>Host <see cref="Time.Now"/> when the current lockdown phase ends.</summary>
	[Sync( SyncFlags.FromHost )] public float LockdownPhaseEnds { get; internal set; }
	[Sync( SyncFlags.FromHost )] public string LockdownReason { get; internal set; }

	/// <summary>Display name of whoever called the lockdown.</summary>
	[Sync( SyncFlags.FromHost )] public string LockdownBy { get; internal set; }

	[Sync( SyncFlags.FromHost )] public bool LotteryActive { get; internal set; }
	[Sync( SyncFlags.FromHost )] public int LotteryFee { get; internal set; }
	[Sync( SyncFlags.FromHost )] public float LotteryEnds { get; internal set; }
	[Sync( SyncFlags.FromHost )] public int LotteryTickets { get; internal set; }

	/// <summary>Display name of the mayor running the lottery.</summary>
	[Sync( SyncFlags.FromHost )] public string LotteryBy { get; internal set; }

	/// <summary>Connection ids of everyone holding a ticket, comma separated, so each client knows if it has one.</summary>
	[Sync( SyncFlags.FromHost )] public string LotteryEntrantIds { get; internal set; }

	/// <summary>Host <see cref="Time.Now"/> before which the tax / a lockdown / a lottery can't be started again.</summary>
	[Sync( SyncFlags.FromHost )] public float NextTaxChange { get; internal set; }
	[Sync( SyncFlags.FromHost )] public float NextLockdown { get; internal set; }
	[Sync( SyncFlags.FromHost )] public float NextLottery { get; internal set; }

	public static CityState Current => Game.ActiveScene?.Get<CityState>();

	public bool HasOrdinance( CityOrdinance ordinance ) => (Ordinances & (int)ordinance) != 0;

	public float LockdownSecondsLeft => LockdownPhase == CityLockdownPhase.None ? 0f : MathF.Max( 0f, LockdownPhaseEnds - Time.Now );

	public float LotterySecondsLeft => LotteryActive ? MathF.Max( 0f, LotteryEnds - Time.Now ) : 0f;

	public int LotteryPot => LotteryFee * LotteryTickets;

	public bool HasLotteryTicket( Connection connection )
	{
		if ( connection is null || string.IsNullOrEmpty( LotteryEntrantIds ) ) return false;
		return LotteryEntrantIds.Contains( connection.Id.ToString(), StringComparison.OrdinalIgnoreCase );
	}

	/// <summary>A mayor's text law. It's in force <see cref="CitySystem.LawGraceSeconds"/> after it was posted.</summary>
	public sealed record TextLaw( string Text, float PostedAt )
	{
		public float InForceAt => PostedAt + CitySystem.LawGraceSeconds;
		public float SecondsUntilInForce => MathF.Max( 0f, InForceAt - Time.Now );
	}

	string _parsedBlob;
	List<TextLaw> _parsed = new();

	/// <summary>The text laws, in order (law 1 first).</summary>
	public IReadOnlyList<TextLaw> TextLaws
	{
		get
		{
			if ( _parsedBlob == LawsBlob )
				return _parsed;

			_parsedBlob = LawsBlob;
			_parsed = ParseLaws( LawsBlob );
			return _parsed;
		}
	}

	internal static List<TextLaw> ParseLaws( string blob )
	{
		var list = new List<TextLaw>();
		if ( string.IsNullOrEmpty( blob ) ) return list;

		foreach ( var line in blob.Split( '\n', StringSplitOptions.RemoveEmptyEntries ) )
		{
			var tab = line.IndexOf( '\t' );
			if ( tab <= 0 ) continue;

			if ( !float.TryParse( line[..tab], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var posted ) )
				continue;

			list.Add( new TextLaw( line[(tab + 1)..], posted ) );
		}

		return list;
	}

	internal static string WriteLaws( IEnumerable<TextLaw> laws ) => string.Join( "\n", laws.Select( x =>
		$"{x.PostedAt.ToString( "R", System.Globalization.CultureInfo.InvariantCulture )}\t{x.Text}" ) );

	// ---- requests from the Laws tab (host); the same checks as the chat commands ----

	delegate bool CityRequest( CitySystem system, PlayerData by, out string error );

	/// <summary>Host: runs a request for the caller and shows them the refusal, if any.</summary>
	static void Handle( CityRequest request )
	{
		var system = CitySystem.Current;
		var caller = Rpc.Caller;
		if ( system is null || caller is null )
			return;

		if ( !request( system, PlayerData.For( caller ), out var error ) && !string.IsNullOrWhiteSpace( error ) )
			Notices.SendNotice( caller, "block", Color.Red, error, 4 );
	}

	[Rpc.Host]
	public void RequestAddLaw( string text )
	{
		Handle( ( CitySystem s, PlayerData by, out string e ) => s.TryAddLaw( by, text, out e ) );
	}

	[Rpc.Host]
	public void RequestRemoveLaw( int number )
	{
		Handle( ( CitySystem s, PlayerData by, out string e ) => s.TryRemoveLaw( by, number, out e ) );
	}

	[Rpc.Host]
	public void RequestSetOrdinance( int ordinance, bool on )
	{
		Handle( ( CitySystem s, PlayerData by, out string e ) => s.TrySetOrdinance( by, (CityOrdinance)ordinance, on, out e ) );
	}

	[Rpc.Host]
	public void RequestSetTax( int percent )
	{
		Handle( ( CitySystem s, PlayerData by, out string e ) => s.TrySetTax( by, percent, out e ) );
	}

	[Rpc.Host]
	public void RequestLockdown( string reason )
	{
		Handle( ( CitySystem s, PlayerData by, out string e ) => s.TryStartLockdown( by, reason, out e ) );
	}

	[Rpc.Host]
	public void RequestEndLockdown()
	{
		Handle( ( CitySystem s, PlayerData by, out string e ) => s.TryEndLockdown( by, out e ) );
	}

	[Rpc.Host]
	public void RequestStartLottery( int fee )
	{
		Handle( ( CitySystem s, PlayerData by, out string e ) => s.TryStartLottery( by, fee, out e ) );
	}

	[Rpc.Host]
	public void RequestJoinLottery()
	{
		Handle( ( CitySystem s, PlayerData by, out string e ) => s.TryJoinLottery( by, out e ) );
	}
}

public enum CityLockdownPhase
{
	None,

	/// <summary>Announced: everyone has <see cref="CitySystem.LockdownWarningSeconds"/> to get indoors.</summary>
	Warning,

	/// <summary>In force: police may arrest anyone outdoors who isn't Government.</summary>
	Active,
}

/// <summary>
/// The mayor's switches (docs/jobs-government.md, 6.1). Each one is enforced by the game: while it's on, the
/// arrest baton jails a player who breaks it, wanted or not (our default for question 8: only when caught).
/// </summary>
[Flags]
public enum CityOrdinance
{
	None = 0,

	/// <summary>Lockdown rules every night, 22:00 to 05:00 game time.</summary>
	NightCurfew = 1,

	/// <summary>Being a Gangster or the Mob Boss is a crime.</summary>
	GangBan = 2,

	/// <summary>Anyone but Government caught with a heavy weapon out (not a pistol) can be arrested.</summary>
	HeavyWeapons = 4,

	/// <summary>Money printers are legal: police can't seize them (Crime/CrimeSystem.Printers.cs). Default law 3 still bans drugs.</summary>
	PrintersLegal = 8,
}
