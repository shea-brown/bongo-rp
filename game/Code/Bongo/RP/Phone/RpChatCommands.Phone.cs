/// <summary>
/// bongo.game phone commands (docs/inventory-and-phone.md, "Built: phone, first slice"), for chat users and for
/// testing; the phone itself (the Phone key, Up arrow) does all of it. /phone, /text, /call, /answer, /hangup, and the
/// admin test command /phonetest, which fakes a second number so one player can test texts, calls and payphones alone.
/// </summary>
public static partial class RpChatCommands
{
	/// <summary>Kept apart from the main list so other branches adding commands merge cleanly.</summary>
	static readonly Command[] PhoneCommands =
	[
		new( "phone", "/phone", "Your phone number. The Phone key (Up arrow) opens your phone.", PhoneInfo, "number" ),
		new( "text", "/text <number or contact> <message>", "Text a phone number or a contact.", TextCommand, "sms" ),
		new( "call", "/call <number or contact>", "Call a phone number or a contact.", CallCommand ),
		new( "answer", "/answer", "Answer the call ringing your phone.", AnswerCommand, "pickup" ),
		new( "hangup", "/hangup", "End or decline a call.", HangUpCommand, "decline" ),
		new( "phonetest", "/phonetest <text [number] <message>|call|ring <payphone>|info>", "Admin: fake a second phone to test the phone alone.", PhoneTest ),
	];

	/// <summary>"555-0142 hello" or "Kim Ortega hello" (a contact, longest name first) into a number and the rest.</summary>
	static bool TryTakeNumber( Context context, out string number, out string rest )
	{
		number = null;
		rest = "";
		var args = context.Arguments;
		if ( args.Length == 0 ) return false;

		if ( PhoneNumbers.Normalize( args[0] ) is { } direct )
		{
			number = direct;
			rest = string.Join( " ", args.Skip( 1 ) );
			return true;
		}

		for ( var length = args.Length; length >= 1; length-- )
		{
			if ( context.Data.PhoneContactNumber( string.Join( " ", args.Take( length ) ) ) is { } saved )
			{
				number = saved;
				rest = string.Join( " ", args.Skip( length ) );
				return true;
			}
		}

		return false;
	}

	static void PhoneInfo( Context context )
	{
		var number = string.IsNullOrEmpty( context.Data.PhoneNumber ) ? "none yet" : context.Data.PhoneNumber;
		context.Reply( $"Your number is {number}. The Phone key (Up arrow by default) opens your phone; payphones (E on a booth) work without one." );
	}

	static void TextCommand( Context context )
	{
		if ( !TryTakeNumber( context, out var number, out var text ) || string.IsNullOrWhiteSpace( text ) )
		{
			context.Reply( "Usage: /text <number or contact> <message>" );
			return;
		}

		PhoneSystem.Current?.SendText( context.Data, number, text );
	}

	static void CallCommand( Context context )
	{
		if ( !TryTakeNumber( context, out var number, out _ ) )
		{
			context.Reply( "Usage: /call <number or contact>" );
			return;
		}

		PhoneSystem.Current?.Dial( context.Data, number );
	}

	static void AnswerCommand( Context context ) => PhoneSystem.Current?.Answer( context.Data );

	static void HangUpCommand( Context context ) => PhoneSystem.Current?.HangUp( context.Data );

	static void PhoneTest( Context context )
	{
		if ( !Permissions.Has( context.Sender, Permissions.Admin ) )
		{
			context.Reply( "Only admins can use /phonetest." );
			return;
		}

		var system = PhoneSystem.Current;
		if ( system is null ) { context.Reply( "The phone system isn't running." ); return; }

		var args = context.Arguments;
		var sub = args.Length > 0 ? args[0].ToLowerInvariant() : "";
		string error;

		switch ( sub )
		{
			case "text":
				// "/phonetest text 555-0187 hi", or "/phonetest text hi" from the test line
				var from = args.Length > 2 ? PhoneNumbers.Normalize( args[1] ) : null;
				var message = string.Join( " ", args.Skip( from is null ? 1 : 2 ) );
				if ( string.IsNullOrWhiteSpace( message ) ) { context.Reply( "Usage: /phonetest text [number] <message>" ); return; }
				system.TestText( context.Data, from ?? PhoneNumbers.TestLine, message );
				return;

			case "call":
				if ( !system.TestCall( context.Data, out error ) ) context.Reply( error );
				else context.Reply( $"The test line ({PhoneNumbers.TestLine}) is calling you. Answer on your phone (Up), or /answer." );
				return;

			case "ring":
				if ( args.Length < 2 || !int.TryParse( args[1], out var booth ) ) { context.Reply( $"Usage: /phonetest ring <1 to {system.Payphones.Count}>" ); return; }
				if ( !system.TestRingBooth( booth - 1, out error ) ) context.Reply( error );
				else context.Reply( $"Payphone {system.PayphoneAt( booth - 1 )?.Number} is ringing for {(int)PhoneSystem.RingSeconds} s. E on it answers." );
				return;

			case "info":
				var player = context.Player;
				var nearest = player.IsValid()
					? system.Payphones.Where( x => x.IsValid() ).OrderBy( x => x.WorldPosition.Distance( player.WorldPosition ) ).FirstOrDefault()
					: null;
				var near = nearest is null ? "" : $" Nearest payphone: #{nearest.Index + 1} {nearest.Number}, {(int)(nearest.WorldPosition.Distance( player.WorldPosition ) * 0.0254f)} m.";
				context.Reply( $"Your number: {context.Data.PhoneNumber}. {system.Describe()}{near} Dial or text {PhoneNumbers.TestLine} (admins only) for an answering, echoing test line." );
				return;

			default:
				context.Reply( "Usage: /phonetest <text [number] <message>|call|ring <payphone>|info>" );
				return;
		}
	}
}
