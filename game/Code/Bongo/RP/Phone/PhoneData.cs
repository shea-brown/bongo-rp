/// <summary>
/// bongo.game phone (docs/inventory-and-phone.md, "Phone design" and "Built: phone, first slice"): the saved part,
/// one optional field of the player file (<see cref="RpSaveData.Phone"/>). Older files have none and read as null:
/// the player gets a new number and no contacts. Texts and the call list are per session (our default answer 15:
/// "wipe each session"), so they're not here.
/// </summary>
public sealed class RpPhoneSave
{
	/// <summary>"555-0142". Kept for good once given (<see cref="PhoneNumbers"/>).</summary>
	public string Number { get; set; }

	public List<PhoneContact> Contacts { get; set; }
}

/// <summary>A saved name for a number. Saved in <see cref="RpPhoneSave"/> and sent to the owner as JSON.</summary>
public sealed class PhoneContact
{
	public string Name { get; set; }
	public string Number { get; set; }

	public PhoneContact Copy() => new() { Name = Name, Number = Number };
}

/// <summary>One text or typed call line, as the owner's phone keeps it for the session.</summary>
public sealed class PhoneMessage
{
	public bool Mine { get; init; }
	public string Text { get; init; }

	/// <summary>The game clock ("21:14") when it arrived, or empty off a map without the clock.</summary>
	public string Clock { get; init; }
}

/// <summary>Owner: the texts with one number this session.</summary>
public sealed class PhoneThread
{
	public string Number { get; init; }
	public bool IsPayphone { get; init; }
	public List<PhoneMessage> Messages { get; } = new();
	public int Unread { get; set; }
	public float LastAt { get; set; }
}

public enum PhoneRecentKind { Outgoing, Incoming, Missed }

/// <summary>Owner: one line of the session's call list.</summary>
public sealed class PhoneRecent
{
	public string Number { get; init; }
	public bool IsPayphone { get; init; }
	public PhoneRecentKind Kind { get; init; }
	public string Clock { get; init; }
}

/// <summary>Where a call is, as the owner's phone sees it.</summary>
public enum PhoneCallState
{
	None = 0,

	/// <summary>You dialled; it's ringing at the other end.</summary>
	Dialling = 1,

	/// <summary>Someone is calling you.</summary>
	Ringing = 2,

	/// <summary>Connected.</summary>
	Active = 3,
}

/// <summary>
/// Number helpers. Numbers are "555-" and four digits. Players get 555-0200 to 555-9999 (<see cref="PhoneSystem"/>
/// picks one at random, unique among every number ever given out); payphones have 555-0101 upwards, in a fixed order
/// from where the booths stand; 555-0000 is the admins' test line (/phonetest); 911 is emergency services.
/// </summary>
public static class PhoneNumbers
{
	public const string Emergency = "911";
	public const string TestLine = "555-0000";
	public const int PayphoneBase = 100;
	public const int FirstPlayerNumber = 200;

	/// <summary>"5550142", "555 0142", "0142" and "555-0142" all read as "555-0142"; "911" stays "911". Null if it's neither.</summary>
	public static string Normalize( string text )
	{
		if ( string.IsNullOrWhiteSpace( text ) ) return null;

		var digits = new string( text.Where( char.IsDigit ).ToArray() );
		if ( digits == "911" ) return Emergency;
		if ( digits.Length == 7 && digits.StartsWith( "555" ) ) return $"555-{digits[3..]}";
		if ( digits.Length == 4 ) return $"555-{digits}";
		return null;
	}

	public static string Format( int suffix ) => $"555-{Math.Clamp( suffix, 0, 9999 ):0000}";

	/// <summary>The four digits after "555-", or -1.</summary>
	public static int Suffix( string number ) =>
		number is { Length: 8 } && number.StartsWith( "555-" ) && int.TryParse( number[4..], out var n ) ? n : -1;

	public static bool IsPayphone( string number )
	{
		var n = Suffix( number );
		return n > PayphoneBase && n < FirstPlayerNumber;
	}

	/// <summary>Two letters for an avatar: "Kim Ortega" is KO, "555-0142" is 42.</summary>
	public static string Initials( string label )
	{
		if ( string.IsNullOrWhiteSpace( label ) ) return "?";
		if ( char.IsDigit( label[^1] ) ) return label.Length >= 2 ? label[^2..] : label;

		var words = label.Split( ' ', StringSplitOptions.RemoveEmptyEntries );
		return words.Length >= 2
			? $"{char.ToUpperInvariant( words[0][0] )}{char.ToUpperInvariant( words[^1][0] )}"
			: label[..Math.Min( 2, label.Length )].ToUpperInvariant();
	}
}
