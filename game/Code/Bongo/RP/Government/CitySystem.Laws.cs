using Sandbox.UI;

/// <summary>
/// bongo.game: the laws board (docs/jobs-government.md, 6.1). Three default laws that are always in force,
/// the mayor's ordinances (switches the game enforces through the arrest baton) and up to
/// <see cref="MaxTextLaws"/> free-text laws that police enforce by hand. A new text law is in force
/// <see cref="LawGraceSeconds"/> after it's posted (the "announce before enforcing" server rule, by timer).
/// </summary>
public sealed partial class CitySystem
{
	/// <summary>Host: the mayor posts a text law.</summary>
	public bool TryAddLaw( PlayerData by, string text, out string error )
	{
		error = null;
		var state = EnsureState();

		if ( !IsMayor( by ) || !state.IsValid() )
		{
			error = "Only the mayor makes laws.";
			return false;
		}

		text = CleanText( text, MaxLawLength );
		if ( text.Length < MinLawLength )
		{
			error = "Usage: /law add <text>";
			return false;
		}

		var laws = CityState.ParseLaws( state.LawsBlob );
		if ( laws.Count >= MaxTextLaws )
		{
			error = $"The board holds {MaxTextLaws} laws. Remove one first (/law remove <number>).";
			return false;
		}

		laws.Add( new CityState.TextLaw( text, Time.Now ) );
		state.LawsBlob = CityState.WriteLaws( laws );

		var number = DefaultLaws.Length + ActiveOrdinanceCount( state ) + laws.Count;
		Log.Info( $"[City] {by.SteamId} {by.DisplayName} added law: {text}" );
		RpChatCommands.Broadcast( $"[City] Law {number}, from Mayor {by.DisplayName}, in force in {(int)LawGraceSeconds} s: {text}" );
		return true;
	}

	/// <summary>
	/// Host: the mayor repeals a text law. <paramref name="number"/> is the law's number on the board (as
	/// /laws and the Laws tab show it); default laws and ordinances can't be removed this way.
	/// </summary>
	public bool TryRemoveLaw( PlayerData by, int number, out string error )
	{
		error = null;
		var state = EnsureState();

		if ( !IsMayor( by ) || !state.IsValid() )
		{
			error = "Only the mayor repeals laws.";
			return false;
		}

		var laws = CityState.ParseLaws( state.LawsBlob );
		var first = DefaultLaws.Length + ActiveOrdinanceCount( state ) + 1;
		var index = number - first;

		if ( number >= 1 && number < first )
		{
			error = number <= DefaultLaws.Length
				? $"Law {number} is a default law and can't be repealed."
				: $"Law {number} is an ordinance. Switch it off with /ordinance.";
			return false;
		}

		if ( index < 0 || index >= laws.Count )
		{
			error = laws.Count == 0 ? "There are no laws of yours to repeal." : $"Pick a law from {first} to {first + laws.Count - 1}.";
			return false;
		}

		var removed = laws[index];
		laws.RemoveAt( index );
		state.LawsBlob = laws.Count == 0 ? null : CityState.WriteLaws( laws );

		Log.Info( $"[City] {by.SteamId} {by.DisplayName} repealed law: {removed.Text}" );
		RpChatCommands.Broadcast( $"[City] Mayor {by.DisplayName} repealed a law: {removed.Text}" );
		return true;
	}

	/// <summary>Host: the mayor repeals every text law of his.</summary>
	public bool TryClearLaws( PlayerData by, out string error )
	{
		error = null;
		var state = EnsureState();

		if ( !IsMayor( by ) || !state.IsValid() )
		{
			error = "Only the mayor repeals laws.";
			return false;
		}

		if ( string.IsNullOrEmpty( state.LawsBlob ) )
		{
			error = "There are no laws of yours to repeal.";
			return false;
		}

		state.LawsBlob = null;
		Log.Info( $"[City] {by.SteamId} {by.DisplayName} repealed every text law." );
		RpChatCommands.Broadcast( $"[City] Mayor {by.DisplayName} repealed all of the city's own laws. The default laws stand." );
		return true;
	}

	/// <summary>
	/// Host: the mayor switches an ordinance on or off. Each one can change at most once per
	/// <see cref="OrdinanceCooldownSeconds"/>, so a law can't be flipped to trap someone.
	/// </summary>
	public bool TrySetOrdinance( PlayerData by, CityOrdinance ordinance, bool on, out string error )
	{
		error = null;
		var state = EnsureState();
		var info = FindOrdinance( ordinance );

		if ( !IsMayor( by ) || !state.IsValid() )
		{
			error = "Only the mayor sets ordinances.";
			return false;
		}

		if ( info is null )
		{
			error = $"Ordinances: {string.Join( ", ", OrdinanceList.Select( x => x.Key ) )}.";
			return false;
		}

		if ( state.HasOrdinance( ordinance ) == on )
		{
			error = $"{info.Title} is already {(on ? "in force" : "off")}.";
			return false;
		}

		if ( _nextOrdinanceChange.TryGetValue( ordinance, out var next ) && Time.Now < next )
		{
			error = $"You can change {info.Title} again in {JobManager.FormatCooldown( next - Time.Now )}.";
			return false;
		}

		state.Ordinances = on ? state.Ordinances | (int)ordinance : state.Ordinances & ~(int)ordinance;
		_nextOrdinanceChange[ordinance] = Time.Now + OrdinanceCooldownSeconds;

		Log.Info( $"[City] {by.SteamId} {by.DisplayName} turned {info.Key} {(on ? "on" : "off")}." );
		RpChatCommands.Broadcast( on
			? $"[City] Mayor {by.DisplayName} passed an ordinance. {info.LawText}"
			: $"[City] Mayor {by.DisplayName} lifted the ordinance: {info.Title}." );
		return true;
	}

	static int ActiveOrdinanceCount( CityState state ) => OrdinanceList.Count( x => state.HasOrdinance( x.Ordinance ) );

	/// <summary>One numbered line of the laws board.</summary>
	public sealed record BoardLine( int Number, string Text, string Kind, float SecondsUntilInForce );

	/// <summary>The whole board, numbered: default laws, then ordinances in force, then the mayor's text laws.</summary>
	public static List<BoardLine> GetBoard( CityState state )
	{
		var lines = new List<BoardLine>();
		var number = 1;

		foreach ( var law in DefaultLaws )
			lines.Add( new BoardLine( number++, law, "default", 0f ) );

		if ( !state.IsValid() )
			return lines;

		foreach ( var ordinance in OrdinanceList.Where( x => state.HasOrdinance( x.Ordinance ) ) )
			lines.Add( new BoardLine( number++, ordinance.LawText, "ordinance", 0f ) );

		foreach ( var law in state.TextLaws )
			lines.Add( new BoardLine( number++, law.Text, "text", law.SecondsUntilInForce ) );

		return lines;
	}

	/// <summary>One line of plain text: no line breaks or tabs (they'd break the synced list), trimmed and capped.</summary>
	internal static string CleanText( string text, int maxLength )
	{
		if ( string.IsNullOrWhiteSpace( text ) )
			return "";

		var chars = text.Select( c => char.IsControl( c ) ? ' ' : c ).ToArray();
		var clean = string.Join( " ", new string( chars ).Split( ' ', StringSplitOptions.RemoveEmptyEntries ) );
		return clean.Length > maxLength ? clean[..maxLength].TrimEnd() : clean;
	}
}
