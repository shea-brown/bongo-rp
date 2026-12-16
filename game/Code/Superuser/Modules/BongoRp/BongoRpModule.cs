using SboxSuperuser;
using System.Threading;
using System.Threading.Tasks;

namespace BongoRp;

/// <summary>
/// The admin side of the roleplay layer, as a Superuser module so every action goes through its
/// permissions and audit log: give or set a player's money, and put a player in a job without the
/// vote or cooldown. DarkRP gated these on its own admin ranks; here they're permission keys an owner
/// grants to a group. Run as "/admin rp money give Bob 500" in chat, "admin rp.money.give Bob 500" in
/// the console, or from the Roleplay window in the admin menu (P).
/// </summary>
[AdminModule]
public sealed class BongoRpModule : IAdminModule
{
	public const string ModuleId = "bongo.rp";
	public const string GiveMoneyPermission = "bongo.rp.money.give";
	public const string SetMoneyPermission = "bongo.rp.money.set";
	public const string SetJobPermission = "bongo.rp.job.set";

	public ModuleDescriptor Descriptor { get; } = new( ModuleId, "Roleplay money and jobs", 1 )
	{
		Version = "1.0.0",
		Author = "bongo.game",
		Website = "https://github.com/shea-brown/bongo-game"
	};

	public Task StartAsync( IModuleRegistration registration, CancellationToken cancellation )
	{
		cancellation.ThrowIfCancellationRequested();

		registration.RegisterPermission( new PermissionDescriptor( GiveMoneyPermission, "Give a player roleplay money" ) );
		registration.RegisterPermission( new PermissionDescriptor( SetMoneyPermission, "Set a player's roleplay money" ) );
		registration.RegisterPermission( new PermissionDescriptor( SetJobPermission, "Put a player in a job, skipping the vote and cooldown" ) );
		registration.DiscoverCommands();

		registration.AddDocumentation( "Roleplay admin", """
			# Roleplay admin

			The roleplay layer (jobs, money, doors) is in the game itself; these commands are the
			parts an admin needs. Players use the F4 menu and the chat commands (`/rphelp`).

			```text
			admin rp.money.give <player> <amount>
			admin rp.money.set <player> <amount>
			admin rp.job.set <player> <job>
			```

			A job is named by its title ("Police Chief"), its chat command ("chief") or its resource
			path. Each command has its own permission: `bongo.rp.money.give`, `bongo.rp.money.set`
			and `bongo.rp.job.set`.
			""" );

		registration.AddMenuWindow( "Roleplay", window => window
			.Text( "Money and jobs. Everything here is logged in Activity." )
			.CommandForm( "rp.money.give" )
			.CommandForm( "rp.money.set" )
			.CommandForm( "rp.job.set" ) );

		return Task.CompletedTask;
	}

	public Task StopAsync( CancellationToken cancellation ) => Task.CompletedTask;

	[AdminCommand( Name = "rp.money.give", Description = "Give a player roleplay money", Permission = GiveMoneyPermission, ModuleId = ModuleId )]
	[AdminArgument( "target", Description = "Online player", TargetPolicy = CommandTargetPolicy.OnlinePlayer )]
	[AdminArgument( "amount", Description = "Dollars to add", Minimum = 1, Maximum = 10000000, Audit = CommandArgumentAudit.SafeValue )]
	public static CommandResult GiveMoney( CommandContext context, PlayerReference target, int amount )
	{
		if ( !TryFindPlayer( target, out var data, out var failure ) )
			return failure;

		data.GiveMoney( amount );
		return new CommandResult( CommandStatus.Success, $"Gave {MoneyFormatter.Format( amount )} to {data.DisplayName}, now {MoneyFormatter.Format( data.Money )}." );
	}

	[AdminCommand( Name = "rp.money.set", Description = "Set a player's roleplay money", Permission = SetMoneyPermission, ModuleId = ModuleId )]
	[AdminArgument( "target", Description = "Online player", TargetPolicy = CommandTargetPolicy.OnlinePlayer )]
	[AdminArgument( "amount", Description = "New balance", Minimum = 0, Maximum = 10000000, Audit = CommandArgumentAudit.SafeValue )]
	public static CommandResult SetMoney( CommandContext context, PlayerReference target, int amount )
	{
		if ( !TryFindPlayer( target, out var data, out var failure ) )
			return failure;

		data.SetMoney( amount );
		return new CommandResult( CommandStatus.Success, $"{data.DisplayName} now has {MoneyFormatter.Format( data.Money )}." );
	}

	[AdminCommand( Name = "rp.job.set", Description = "Put a player in a job, skipping the vote and cooldown", Permission = SetJobPermission, ModuleId = ModuleId )]
	[AdminArgument( "target", Description = "Online player", TargetPolicy = CommandTargetPolicy.OnlinePlayer )]
	[AdminArgument( "job", Description = "Job title, command or path", IsRemainder = true )]
	public static CommandResult SetJob( CommandContext context, PlayerReference target, string job )
	{
		if ( !TryFindPlayer( target, out var data, out var failure ) )
			return failure;

		var definition = JobDefinition.Find( job );
		if ( definition is null )
			return new CommandResult( CommandStatus.NotFound, $"No job matches '{job}'. Jobs: {string.Join( ", ", JobDefinition.GetAll().Select( x => x.Title ) )}." );

		if ( !RoleplaySystem.TryChangeJob( data, definition, true, out var reason ) )
			return new CommandResult( CommandStatus.NoChange, reason ?? "Nothing changed." );

		return new CommandResult( CommandStatus.Success, $"{data.DisplayName} is now {definition.Title}." );
	}

	static bool TryFindPlayer( PlayerReference target, out PlayerData data, out CommandResult failure )
	{
		data = null;
		failure = null;

		var connection = Connection.All.FirstOrDefault( x => x.SteamId.ToString() == target?.SteamId );
		data = connection is null ? null : PlayerData.For( connection );

		if ( data.IsValid() )
			return true;

		failure = new CommandResult( CommandStatus.NotFound, "That player is not online." );
		return false;
	}
}
