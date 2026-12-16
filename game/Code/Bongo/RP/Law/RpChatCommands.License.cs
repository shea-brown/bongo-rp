/// <summary>
/// bongo.game: gun license and police search commands (Law/License/GunLicenseOffice.cs, Law/Search/PoliceSearch.cs).
/// /license shows your own; the Police Chief and the Mayor /revokelicense; admins test alone with /license give and
/// /searchtest. Chat commands rather than Superuser ones (a faulted Superuser module stops every module after it).
/// </summary>
public static partial class RpChatCommands
{
	/// <summary>Kept apart from the main list so other branches adding commands merge cleanly.</summary>
	static readonly Command[] LicenseCommands =
	[
		new( "license", "/license", "Your gun license and the time left on it (buy one from the clerk at the town hall counter).", LicenseCommand, "gunlicense" ),
		new( "revokelicense", "/revokelicense <player> [reason]", "Police Chief or Mayor: take away a player's gun license.", RevokeLicenseCommand, "revoke" ),
		new( "searchtest", "/searchtest [player]", "Admin: search yourself (or a player, from anywhere) to see the police search panel.", SearchTestCommand ),
	];

	static void LicenseCommand( Context context )
	{
		var args = context.Arguments;
		var sub = args.Length > 0 ? args[0].ToLowerInvariant() : "";

		if ( sub is "give" or "clear" )
		{
			if ( !IsAdmin( context ) )
			{
				context.Reply( "Only admins can give or clear licenses. Buy one from the clerk at the town hall counter." );
				return;
			}

			var target = context.Data;
			if ( args.Length > 1 && !TryFindPlayer( string.Join( " ", args.Skip( 1 ) ), out target, out var error ) )
			{
				context.Reply( error );
				return;
			}

			if ( sub == "give" )
			{
				target.GrantGunLicense( GunLicenseOffice.LicenseSeconds );
				context.Reply( $"{target.DisplayName} has a gun license for {GunLicenseOffice.Clock( GunLicenseOffice.LicenseSeconds )}." );
			}
			else
			{
				target.ClearGunLicense();
				context.Reply( $"{target.DisplayName} has no gun license now." );
			}

			return;
		}

		var data = context.Data;
		if ( GunLicenseOffice.IsExempt( data ) )
		{
			context.Reply( "Your job's weapons are issued: you don't need a gun license." );
			return;
		}

		var office = GunLicenseOffice.Current?.Spot is null ? " (this map has no licensing clerk)" : " at the town hall counter";
		context.Reply( data.HasGunLicense
			? $"Gun license: valid for {GunLicenseOffice.Clock( data.GunLicenseSecondsLeft )}. Renew it{office}."
			: $"No gun license. The clerk{office} sells one for {MoneyFormatter.Format( GunLicenseOffice.Fee )}, valid {GunLicenseOffice.Minutes:0} minutes." );
	}

	static void RevokeLicenseCommand( Context context )
	{
		if ( !GunLicenseOffice.CanRevoke( context.Data ) && !IsAdmin( context ) )
		{
			context.Reply( "Only the Police Chief or the Mayor can revoke gun licenses." );
			return;
		}

		if ( context.Arguments.Length == 0 )
		{
			context.Reply( "Usage: /revokelicense <player> [reason]" );
			return;
		}

		if ( !TryFindPlayerAndRest( context, out var target, out var reason ) )
			return;

		var office = GunLicenseOffice.Current;
		if ( office is null )
		{
			context.Reply( "No licensing in this scene." );
			return;
		}

		if ( !office.Revoke( target, context.Data, reason, out var error ) )
		{
			context.Reply( error );
			return;
		}

		context.Reply( $"{target.DisplayName}'s gun license is revoked." );
	}

	static void SearchTestCommand( Context context )
	{
		if ( !IsAdmin( context ) )
		{
			context.Reply( "Only admins can use /searchtest." );
			return;
		}

		var target = context.Data;
		if ( context.Arguments.Length > 0 && !TryFindPlayer( context.ArgumentsText, out target, out var error ) )
		{
			context.Reply( error );
			return;
		}

		var search = PoliceSearch.Current;
		if ( search is null )
		{
			context.Reply( "No police search in this scene." );
			return;
		}

		search.Run( context.Data, target );
	}
}
