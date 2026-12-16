using Sandbox.UI;

/// <summary>
/// bongo.game: the mayor's lottery (docs/jobs-government.md, 6.3). The mayor sets a ticket price
/// (<see cref="MinLotteryFee"/> to <see cref="MaxLotteryFee"/>); for <see cref="LotteryDurationSeconds"/>
/// everyone else can buy one ticket, from cash, with [ on the HUD card or /lottery join. One ticket wins
/// the pot less the city's cut (<see cref="LotteryCutPercent"/>, our default 10%), paid as cash; the cut
/// goes to the treasury. The mayor can't enter his own lottery.
/// </summary>
public sealed partial class CitySystem
{
	/// <summary>Host: the ticket holders, by connection id, with the name they bought under.</summary>
	readonly Dictionary<Guid, string> _lotteryEntrants = new();

	public bool TryStartLottery( PlayerData by, int fee, out string error )
	{
		error = null;
		var state = EnsureState();

		if ( !IsMayor( by ) || !state.IsValid() )
		{
			error = "Only the mayor runs a lottery.";
			return false;
		}

		if ( state.LotteryActive )
		{
			error = "A lottery is already running.";
			return false;
		}

		if ( fee < MinLotteryFee || fee > MaxLotteryFee )
		{
			error = $"Usage: /lottery <ticket price>, {MoneyFormatter.Format( MinLotteryFee )} to {MoneyFormatter.Format( MaxLotteryFee )}.";
			return false;
		}

		if ( Time.Now < state.NextLottery )
		{
			error = $"The next lottery can start in {JobManager.FormatCooldown( state.NextLottery - Time.Now )}.";
			return false;
		}

		var others = Online.Count( x => x != by );
		if ( others < LotteryMinPlayers )
		{
			error = $"A lottery needs at least {LotteryMinPlayers} other players online.";
			return false;
		}

		_lotteryEntrants.Clear();
		state.LotteryActive = true;
		state.LotteryFee = fee;
		state.LotteryEnds = Time.Now + LotteryDurationSeconds;
		state.LotteryTickets = 0;
		state.LotteryBy = by.DisplayName;
		state.LotteryEntrantIds = null;
		state.NextLottery = Time.Now + LotteryCooldownSeconds;

		Log.Info( $"[City] {by.SteamId} {by.DisplayName} started a lottery at {fee}." );
		RpChatCommands.Broadcast( $"[City] Mayor {by.DisplayName} started a lottery: {MoneyFormatter.Format( fee )} a ticket, drawn in {(int)LotteryDurationSeconds} s. Press [ or /lottery join to buy one." );
		return true;
	}

	public bool TryJoinLottery( PlayerData by, out string error )
	{
		error = null;
		var state = EnsureState();
		var connection = by.IsValid() ? by.Network.Owner : null;

		if ( !state.IsValid() || !state.LotteryActive || connection is null )
		{
			error = "There's no lottery running.";
			return false;
		}

		if ( IsMayor( by ) )
		{
			error = "The mayor can't enter his own lottery.";
			return false;
		}

		if ( _lotteryEntrants.ContainsKey( connection.Id ) )
		{
			error = "You already have a ticket.";
			return false;
		}

		if ( !by.TryTakeMoney( state.LotteryFee ) )
		{
			error = $"A ticket costs {MoneyFormatter.Format( state.LotteryFee )} in cash.";
			return false;
		}

		_lotteryEntrants[connection.Id] = by.DisplayName;
		state.LotteryTickets = _lotteryEntrants.Count;
		state.LotteryEntrantIds = string.Join( ",", _lotteryEntrants.Keys );

		Log.Info( $"[City] {by.SteamId} {by.DisplayName} bought a lottery ticket." );
		Notices.SendNotice( connection, "confirmation_number", Color.Green, $"Lottery ticket: -{MoneyFormatter.Format( state.LotteryFee )}. Pot {MoneyFormatter.Format( state.LotteryPot )}.", 4 );
		return true;
	}

	void TickLottery( CityState state )
	{
		if ( !state.LotteryActive || Time.Now < state.LotteryEnds )
			return;

		var pot = state.LotteryPot;
		var tickets = state.LotteryTickets;

		// only tickets whose holder is still here can win; the rest stay in the pot
		var candidates = _lotteryEntrants.Keys
			.Select( id => PlayerData.For( Connection.Find( id ) ) )
			.Where( x => x.IsValid() )
			.ToArray();

		_lotteryEntrants.Clear();
		state.LotteryActive = false;
		state.LotteryEnds = 0f;
		state.LotteryTickets = 0;
		state.LotteryEntrantIds = null;

		if ( tickets == 0 )
		{
			RpChatCommands.Broadcast( "[City] Lottery: no tickets were sold." );
			return;
		}

		if ( candidates.Length == 0 )
		{
			AddToTreasury( pot );
			Log.Info( $"[City] Lottery: nobody left to win; {pot} to the treasury." );
			RpChatCommands.Broadcast( $"[City] Lottery: every ticket holder left, so the {MoneyFormatter.Format( pot )} pot goes to the city." );
			return;
		}

		var cut = (int)Math.Floor( pot * (Math.Clamp( LotteryCutPercent, 0, 100 ) / 100.0) );
		var prize = pot - cut;
		var winner = Game.Random.FromArray( candidates );

		if ( cut > 0 )
			AddToTreasury( cut );

		if ( prize > 0 )
			winner.GiveMoney( prize );

		Log.Info( $"[City] Lottery: {winner.SteamId} {winner.DisplayName} won {prize} ({tickets} tickets, {cut} to the treasury)." );
		RpChatCommands.Broadcast( $"[City] Lottery: {winner.DisplayName} won {MoneyFormatter.Format( prize )} ({tickets} {(tickets == 1 ? "ticket" : "tickets")})." );

		if ( winner.Network.Owner is not null )
			Notices.SendNotice( winner.Network.Owner, "celebration", Color.Green, $"You won the lottery: +{MoneyFormatter.Format( prize )}", 6 );
	}
}
