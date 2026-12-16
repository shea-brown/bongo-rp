using SboxSuperuser;
using System.Threading;
using System.Threading.Tasks;

namespace BongoWorld;

/// <summary>
/// The admin side of the day and night cycle (<see cref="DayNight"/>), as a Superuser module so changes go
/// through its permissions and audit log: set the time, pause the clock, change the length of a day. Run as
/// "/admin time set 21" in chat, "admin time.set 21" in the console, or from the World window in the admin
/// menu (P). The host can also use the plain console command <c>bongo_time</c>.
/// </summary>
[AdminModule]
public sealed class BongoWorldModule : IAdminModule
{
	public const string ModuleId = "bongo.daynight";

	public ModuleDescriptor Descriptor { get; } = new( ModuleId, "Time of day", 1 )
	{
		Version = "1.0.0",
		Author = "bongo.game",
		Website = "https://github.com/shea-brown/bongo-game"
	};

	public Task StartAsync( IModuleRegistration registration, CancellationToken cancellation )
	{
		cancellation.ThrowIfCancellationRequested();

		registration.RegisterPermission( new PermissionDescriptor( DayNight.TimePermission, "Set the time of day, pause it and change the day length" ) );
		registration.DiscoverCommands();

		registration.AddDocumentation( "Time of day", """
			# Time of day

			The day and night cycle runs on the server; everyone sees the same time. A whole day lasts
			`bongo.daynight.length` real minutes (48 by default), the night `bongo.daynight.night_ratio`
			of the day. The sun rises at 06:00 and sets at 20:00.

			```text
			admin time.set <hour>        0 to 24, like 21 or 21.5
			admin time.pause <on|off>
			admin time.length <minutes>
			```

			All three need `bongo.daynight.time`.
			""" );

		registration.AddMenuWindow( "World", window => window
			.Text( "Time of day. Everything here is logged in Activity." )
			.CommandForm( "time.set" )
			.CommandForm( "time.pause" )
			.CommandForm( "time.length" ) );

		return Task.CompletedTask;
	}

	public Task StopAsync( CancellationToken cancellation ) => Task.CompletedTask;

	[AdminCommand( Name = "time.set", Description = "Set the time of day", Permission = DayNight.TimePermission, ModuleId = ModuleId )]
	// A number, not a string: Superuser refuses SafeValue audit on free text (CommandMetadata.Validate), and that
	// refusal at startup faulted this module and stopped every module after it from starting (2026-12-03).
	[AdminArgument( "hour", Description = "Hour, 0 to 24: 21 or 21.5", Minimum = 0, Maximum = 24, Audit = CommandArgumentAudit.SafeValue )]
	public static CommandResult SetTime( CommandContext context, float hour )
	{
		DayNight.SetHour( hour );
		return new CommandResult( CommandStatus.Success, $"Time set to {DayNight.FormatHour( hour )}." );
	}

	[AdminCommand( Name = "time.pause", Description = "Stop or restart the clock", Permission = DayNight.TimePermission, ModuleId = ModuleId )]
	[AdminArgument( "paused", Description = "On to stop the clock, off to let it run", Audit = CommandArgumentAudit.SafeValue )]
	public static CommandResult PauseTime( CommandContext context, bool paused )
	{
		if ( DayNight.Paused == paused )
			return new CommandResult( CommandStatus.NoChange, paused ? "The clock is already stopped." : "The clock is already running." );

		DayNight.Paused = paused;
		return new CommandResult( CommandStatus.Success, paused ? $"Clock stopped at {DayNight.FormatHour( DayNight.Hour )}." : "Clock running." );
	}

	[AdminCommand( Name = "time.length", Description = "Set how many real minutes a whole day and night lasts", Permission = DayNight.TimePermission, ModuleId = ModuleId )]
	[AdminArgument( "minutes", Description = "Real minutes per day", Minimum = 2, Maximum = 480, Audit = CommandArgumentAudit.SafeValue )]
	public static CommandResult SetLength( CommandContext context, int minutes )
	{
		DayNight.DayLengthMinutes = minutes;
		return new CommandResult( CommandStatus.Success, $"A day now lasts {minutes} minutes." );
	}
}
