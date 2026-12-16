using Sandbox.UI;

/// <summary>
/// The roleplay slash commands, run on the host from RoleplaySystem's chat hook: /advert, /ooc, /me,
/// /pm, /dropmoney, /name, /job, /jobs, /vote, /rphelp, one command per job (/police), the law
/// commands (/wanted, /unwanted, /jail, /unjail, in Law/RpChatCommands.Law.cs), the government ones
/// (/g, /911, /respond, in Government/RpChatCommands.Government.cs), staff's /visitor
/// (Visitors/RpChatCommands.Visitor.cs) and /cleanup (Visitors/RpChatCommands.Cleanup.cs). The chat
/// line never reaches the other players; replies go back privately. Superuser owns /admin and the
/// moderation commands, so DarkRP's kick, ban and setadmin are not here; its givemoney and setmoney
/// are Superuser commands in BongoRpModule. Ported from sousou63/DarkRP (MIT).
/// </summary>
public static partial class RpChatCommands
{
	public sealed class Context
	{
		public Connection Sender { get; init; }
		public PlayerData Data { get; init; }
		public Player Player { get; init; }
		public string Name { get; init; }
		public string ArgumentsText { get; init; }
		public string[] Arguments { get; init; }

		public void Reply( string text ) => RpChatCommands.Reply( Sender, text );
	}

	public sealed record Command( string Name, string Usage, string Description, Action<Context> Handler, params string[] Aliases )
	{
		public bool Matches( string name ) =>
			string.Equals( Name, name, StringComparison.OrdinalIgnoreCase )
			|| Aliases.Any( x => string.Equals( x, name, StringComparison.OrdinalIgnoreCase ) );
	}

	public static readonly Command[] Commands =
	[
		new( "advert", "/advert <message>", "Broadcast an advert.", Advert, "ad" ),
		new( "ooc", "/ooc <message>", "Talk out of character.", Ooc, "//" ),
		new( "me", "/me <action>", "Describe a roleplay action.", Me ),
		new( "pm", "/pm <player> <message>", "Send a private message.", PrivateMessage, "msg", "tell", "w" ),
		new( "dropmoney", "/dropmoney <amount>", "Drop money in front of you.", DropMoney, "dropcash" ),
		new( "name", "/name <rp name>", "Change your roleplay name.", SetName, "rpname", "nick" ),
		new( "job", "/job <job>", "Take a job by name.", SetJob ),
		new( "jobs", "/jobs", "List the jobs and their commands.", ListJobs ),
		new( "vote", "/vote <yes|no>", "Vote in the current job vote.", Vote ),
		new( "wanted", "/wanted [player] [reason]", "Government (police, mayor): make a player wanted. Alone: list who's wanted.", Wanted ),
		new( "unwanted", "/unwanted <player>", "Government (police, mayor): clear a player's wanted status.", Unwanted ),
		new( "g", "/g <message>", "Government radio: Mayor, Police Chief and Civil Protection.", GovernmentChat, "radio", "gov" ),
		new( "911", "/911 <what's happening>", "Call police and medics to where you stand. /911 cancel withdraws it.", Call911, "cr" ),
		new( "respond", "/respond [call]", "Police and medics: take a 911 call (the newest without a number).", Respond ),
		new( "jail", "/jail <player> [seconds]", "Admin: send a player to jail.", JailCommand ),
		new( "unjail", "/unjail <player>", "Admin: release a player from jail.", UnjailCommand ),
		new( "visitor", "/visitor [on|off]", "Staff: play as a visitor, to test what visitors can do.", VisitorCommand ),
		new( "givemoney", "/givemoney [amount] [player]", "Staff: give money (10,000 to yourself by default).", GiveMoneyCommand, "money" ),
		new( "cleanup", "/cleanup [player]", "Remove your props. Staff: /cleanup <player> removes theirs.", CleanupCommand ),
		new( "rphelp", "/rphelp", "List the roleplay commands.", Help ),
	];

	/// <summary>
	/// Host: handles <paramref name="message"/> from <paramref name="sender"/> if it is one of ours.
	/// Returns true when it was, handled or not, so the line is not relayed.
	/// </summary>
	public static bool TryHandle( Connection sender, string message )
	{
		if ( !Networking.IsHost || sender is null )
			return false;

		if ( !TryParse( message, out var name, out var argumentsText ) )
			return false;

		var command = Commands.FirstOrDefault( x => x.Matches( name ) )
			?? MedicalCommands.FirstOrDefault( x => x.Matches( name ) ) // Medical/RpChatCommands.Medical.cs
			?? BankCommands.FirstOrDefault( x => x.Matches( name ) ) // Bank/RpChatCommands.Bank.cs
			?? CityCommands.FirstOrDefault( x => x.Matches( name ) ) // Government/RpChatCommands.City.cs
			?? FoodCommands.FirstOrDefault( x => x.Matches( name ) ) // Food/RpChatCommands.Food.cs
			?? CarCommands.FirstOrDefault( x => x.Matches( name ) ) // Cars/RpChatCommands.Cars.cs
			?? CrimeCommands.FirstOrDefault( x => x.Matches( name ) ) // Crime/RpChatCommands.Crime.cs
			?? TerrorCommands.FirstOrDefault( x => x.Matches( name ) ) // Crime/Terror/RpChatCommands.Terror.cs
			?? GangCommands.FirstOrDefault( x => x.Matches( name ) ) // Gangs/RpChatCommands.Gangs.cs
			?? DrugCommands.FirstOrDefault( x => x.Matches( name ) ) // Drugs/RpChatCommands.Drugs.cs
			?? HoboCommands.FirstOrDefault( x => x.Matches( name ) ) // Hobo/RpChatCommands.Hobo.cs
			?? LicenseCommands.FirstOrDefault( x => x.Matches( name ) ) // Law/RpChatCommands.License.cs
			?? PhoneCommands.FirstOrDefault( x => x.Matches( name ) ) // Phone/RpChatCommands.Phone.cs
			?? MediaCommands.FirstOrDefault( x => x.Matches( name ) ) // Media/RpChatCommands.Media.cs
			?? ShareCommands.FirstOrDefault( x => x.Matches( name ) ) // Media/RpChatCommands.Share.cs
			?? NamePromptCommands.FirstOrDefault( x => x.Matches( name ) ); // Onboarding/RpChatCommands.NamePrompt.cs
		var job = command is null ? JobDefinition.FindByCommand( name ) : null;
		if ( command is null && job is null )
			return false;

		var data = PlayerData.For( sender );
		if ( !data.IsValid() )
			return true;

		var context = new Context
		{
			Sender = sender,
			Data = data,
			Player = data.Player,
			Name = name,
			ArgumentsText = argumentsText,
			Arguments = argumentsText.Split( ' ', StringSplitOptions.RemoveEmptyEntries ),
		};

		if ( command is not null )
			command.Handler( context );
		else
			TakeJob( context, job );

		return true;
	}

	/// <summary>
	/// "/advert hello" into ("advert", "hello"). "//text" is /ooc. A prefix tag that Superuser's chat hook may have
	/// put in front ("[OWNER] /advert ...") is skipped, since listener order isn't ours to choose.
	/// </summary>
	static bool TryParse( string message, out string name, out string argumentsText )
	{
		name = null;
		argumentsText = "";

		var text = message?.Trim();
		if ( string.IsNullOrEmpty( text ) )
			return false;

		if ( text.StartsWith( '[' ) )
		{
			var close = text.IndexOf( "] /", StringComparison.Ordinal );
			if ( close > 0 )
				text = text[(close + 2)..].TrimStart();
		}

		if ( !text.StartsWith( '/' ) || text.Length < 2 )
			return false;

		if ( text.StartsWith( "//" ) )
		{
			name = "//";
			argumentsText = text[2..].Trim();
			return true;
		}

		var body = text[1..].TrimStart();
		var separator = body.IndexOf( ' ' );
		if ( separator < 0 )
		{
			name = body.ToLowerInvariant();
			return name.Length > 0;
		}

		name = body[..separator].ToLowerInvariant();
		argumentsText = body[(separator + 1)..].Trim();
		return true;
	}

	/// <summary>Host: a chat line for everyone.</summary>
	public static void Broadcast( string text )
	{
		if ( !Networking.IsHost || string.IsNullOrWhiteSpace( text ) ) return;
		RpcAddChatLine( text );
	}

	/// <summary>Host: a chat line only <paramref name="to"/> sees.</summary>
	public static void Reply( Connection to, string text )
	{
		if ( !Networking.IsHost || to is null || string.IsNullOrWhiteSpace( text ) ) return;

		using ( Rpc.FilterInclude( to ) )
		{
			RpcAddChatLine( text );
		}
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void RpcAddChatLine( string text )
	{
		Sandbox.Platform.Chat.AddText( text );
	}

	static bool TryFindPlayer( string query, out PlayerData found, out string error )
	{
		found = null;
		error = null;

		if ( string.IsNullOrWhiteSpace( query ) )
		{
			error = "Enter a player name or Steam ID.";
			return false;
		}

		var players = PlayerData.All.Where( x => x.IsValid() && x.Network.Owner is not null ).ToArray();

		if ( long.TryParse( query, out var steamId ) )
		{
			found = players.FirstOrDefault( x => x.SteamId == steamId );
			if ( found.IsValid() )
				return true;
		}

		found = players.FirstOrDefault( x => string.Equals( x.DisplayName, query, StringComparison.OrdinalIgnoreCase ) )
			?? players.FirstOrDefault( x => string.Equals( x.Network.Owner.DisplayName, query, StringComparison.OrdinalIgnoreCase ) );
		if ( found.IsValid() )
			return true;

		var matches = players
			.Where( x => x.DisplayName.Contains( query, StringComparison.OrdinalIgnoreCase )
				|| x.Network.Owner.DisplayName.Contains( query, StringComparison.OrdinalIgnoreCase ) )
			.Take( 5 )
			.ToArray();

		if ( matches.Length == 1 )
		{
			found = matches[0];
			return true;
		}

		error = matches.Length == 0
			? "Player not found."
			: $"Several players match: {string.Join( ", ", matches.Select( x => x.DisplayName ) )}.";
		return false;
	}

	/// <summary>"Bob Smith hello there" with a player named Bob Smith: the longest name that matches wins.</summary>
	static bool TryFindPlayerAndRest( Context context, out PlayerData target, out string rest )
	{
		target = null;
		rest = "";
		var error = "Enter a target player.";

		for ( var length = context.Arguments.Length; length >= 1; length-- )
		{
			var query = string.Join( " ", context.Arguments.Take( length ) );
			if ( TryFindPlayer( query, out target, out var playerError ) )
			{
				rest = string.Join( " ", context.Arguments.Skip( length ) );
				return true;
			}

			if ( length == 1 )
				error = playerError;
		}

		context.Reply( error );
		return false;
	}

	static void Advert( Context context )
	{
		if ( string.IsNullOrWhiteSpace( context.ArgumentsText ) )
		{
			context.Reply( "Usage: /advert <message>" );
			return;
		}

		Broadcast( $"[Advert] {context.Data.DisplayName}: {context.ArgumentsText}" );
	}

	static void Ooc( Context context )
	{
		if ( string.IsNullOrWhiteSpace( context.ArgumentsText ) )
		{
			context.Reply( "Usage: /ooc <message>" );
			return;
		}

		Broadcast( $"[OOC] {context.Sender.DisplayName}: {context.ArgumentsText}" );
	}

	static void Me( Context context )
	{
		if ( string.IsNullOrWhiteSpace( context.ArgumentsText ) )
		{
			context.Reply( "Usage: /me <action>" );
			return;
		}

		Broadcast( $"* {context.Data.DisplayName} {context.ArgumentsText}" );
	}

	static void PrivateMessage( Context context )
	{
		if ( !TryFindPlayerAndRest( context, out var target, out var text ) )
			return;

		if ( string.IsNullOrWhiteSpace( text ) )
		{
			context.Reply( "Usage: /pm <player> <message>" );
			return;
		}

		context.Reply( $"[PM to {target.DisplayName}] {text}" );
		if ( target.Network.Owner != context.Sender )
			Reply( target.Network.Owner, $"[PM from {context.Data.DisplayName}] {text}" );
	}

	static void DropMoney( Context context )
	{
		if ( context.Arguments.Length < 1 || !int.TryParse( context.Arguments[0], out var amount ) || amount <= 0 )
		{
			context.Reply( "Usage: /dropmoney <amount>" );
			return;
		}

		if ( !context.Player.IsValid() )
		{
			context.Reply( "You need to be alive to drop money." );
			return;
		}

		context.Player.TryDropMoney( amount );
	}

	static void SetName( Context context )
	{
		if ( string.IsNullOrWhiteSpace( context.ArgumentsText ) )
		{
			context.Reply( "Usage: /name <rp name>" );
			return;
		}

		if ( context.Data.TrySetRoleplayName( context.ArgumentsText, out var error ) )
			Notices.SendNotice( context.Sender, "person", Color.Green, $"RP name updated to {context.Data.RoleplayName}.", 3 );
		else
			context.Reply( error );
	}

	static void SetJob( Context context )
	{
		var job = JobDefinition.Find( context.ArgumentsText );
		if ( job is null )
		{
			context.Reply( "Usage: /job <job>. /jobs lists them." );
			return;
		}

		TakeJob( context, job );
	}

	static void TakeJob( Context context, JobDefinition job )
	{
		if ( !RoleplaySystem.TryChangeJob( context.Data, job, false, out var reason ) && !string.IsNullOrEmpty( reason ) )
			context.Reply( reason );
	}

	static void ListJobs( Context context )
	{
		foreach ( var job in JobDefinition.GetAll() )
		{
			var command = string.IsNullOrWhiteSpace( job.Command ) ? "" : $" {job.Command}";
			var vote = job.RequiresVote ? ", vote" : "";
			context.Reply( $"{job.Title}{command}: {MoneyFormatter.Format( job.Salary )} salary, {JobManager.FormatSlots( job )}{vote}" );
		}
	}

	static void Vote( Context context )
	{
		var manager = JobVoteManager.Current;
		if ( !manager.IsValid() || !manager.IsVoteActive )
		{
			context.Reply( "There is no job vote right now." );
			return;
		}

		var choice = context.Arguments.FirstOrDefault()?.ToLowerInvariant();
		if ( choice is "yes" or "y" )
			manager.CastVote( context.Sender, true );
		else if ( choice is "no" or "n" )
			manager.CastVote( context.Sender, false );
		else
			context.Reply( "Usage: /vote <yes|no>" );
	}

	static void Help( Context context )
	{
		foreach ( var command in Commands )
			context.Reply( $"{command.Usage}: {command.Description}" );

		foreach ( var command in MedicalCommands )
			context.Reply( $"{command.Usage}: {command.Description}" );

		foreach ( var command in CityCommands.Where( x => x.Name != "citytest" ) )
			context.Reply( $"{command.Usage}: {command.Description}" );

		context.Reply( $"{FoodCommands[0].Usage}: {FoodCommands[0].Description}" ); // Food/: /eat (not the admin test)

		foreach ( var command in CarCommands.Where( x => x.Name != "cartest" ) )
			context.Reply( $"{command.Usage}: {command.Description}" );

		foreach ( var command in DrugCommands.Where( x => x.Name != "drugtest" ) )
			context.Reply( $"{command.Usage}: {command.Description}" );

		foreach ( var command in HoboCommands.Where( x => x.Name != "hobotest" ) )
			context.Reply( $"{command.Usage}: {command.Description}" );

		context.Reply( $"{TerrorCommands[0].Usage}: {TerrorCommands[0].Description}" ); // Crime/Terror/: /attack (not the admin test)

		foreach ( var command in GangCommands.Where( x => x.Name != "turftest" ) ) // Gangs/
			context.Reply( $"{command.Usage}: {command.Description}" );

		foreach ( var command in PhoneCommands.Where( x => x.Name != "phonetest" ) )
			context.Reply( $"{command.Usage}: {command.Description}" );

		foreach ( var command in MediaCommands.Where( x => x.Name is not ("mediatest" or "ambientradio") ) )
			context.Reply( $"{command.Usage}: {command.Description}" );

		foreach ( var command in LicenseCommands.Where( x => x.Name != "searchtest" ) )
			context.Reply( $"{command.Usage}: {command.Description}" );

		context.Reply( "Each job has its own command too, see /jobs. Admin: /admin rp money give, /admin rp money set, /admin rp job set." );
	}
}
