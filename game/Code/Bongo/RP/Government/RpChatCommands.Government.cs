/// <summary>
/// bongo.game: the government chat commands (docs/jobs-government.md, sections 4 and 5).
/// /g (/radio, /gov): team chat for every Government job (Mayor, Police Chief, Civil Protection), each
/// line also in the server log. /911 (/cr): a call to police and medics (EmergencyCalls). /respond:
/// a police officer or medic takes a call.
/// </summary>
public static partial class RpChatCommands
{
	public const int MaxGovernmentChatLength = 200;

	static bool IsGovernment( PlayerData data ) => data.IsValid() && data.CurrentJob?.IsGovernment == true;

	/// <summary>Host: a chat line only <paramref name="to"/> see.</summary>
	public static void SendTo( IEnumerable<Connection> to, string text )
	{
		if ( !Networking.IsHost || to is null || string.IsNullOrWhiteSpace( text ) ) return;

		var targets = to.Where( x => x is not null ).Distinct().ToList();
		if ( targets.Count == 0 ) return;

		using ( Rpc.FilterInclude( targets ) )
		{
			RpcAddChatLine( text );
		}
	}

	static void GovernmentChat( Context context )
	{
		if ( !IsGovernment( context.Data ) )
		{
			context.Reply( "Only Government jobs (Mayor, Police Chief, Civil Protection) have the radio." );
			return;
		}

		var text = context.ArgumentsText?.Trim();
		if ( string.IsNullOrWhiteSpace( text ) )
		{
			context.Reply( "Usage: /g <message>" );
			return;
		}

		if ( text.Length > MaxGovernmentChatLength )
			text = text[..MaxGovernmentChatLength];

		var job = context.Data.CurrentJob?.Title ?? context.Data.JobTitle;
		Log.Info( $"[GovChat] {context.Data.SteamId} {context.Data.DisplayName} ({job}): {text}" );

		var to = PlayerData.All
			.Where( x => IsGovernment( x ) && x.Network.Owner is not null )
			.Select( x => x.Network.Owner );

		SendTo( to, $"[Gov] {context.Data.DisplayName} ({job}): {text}" );
	}

	static void Call911( Context context )
	{
		var calls = EmergencyCalls.Current;
		if ( calls is null )
		{
			context.Reply( "911 isn't available right now." );
			return;
		}

		if ( string.Equals( context.ArgumentsText?.Trim(), "cancel", StringComparison.OrdinalIgnoreCase ) )
		{
			if ( !calls.TryCancelOwn( context.Data, out var cancelError ) )
				context.Reply( cancelError );
			return;
		}

		if ( !calls.TryPlace( context.Data, context.ArgumentsText, out var error ) )
			context.Reply( error );
	}

	static void Respond( Context context )
	{
		var calls = EmergencyCalls.Current;
		if ( calls is null )
		{
			context.Reply( "911 isn't available right now." );
			return;
		}

		int? id = null;
		var first = context.Arguments.FirstOrDefault()?.TrimStart( '#' );
		if ( !string.IsNullOrEmpty( first ) )
		{
			if ( !int.TryParse( first, out var parsed ) )
			{
				context.Reply( "Usage: /respond [call number]" );
				return;
			}

			id = parsed;
		}

		if ( !calls.TryRespond( context.Data, id, out var error ) )
			context.Reply( error );
	}
}
