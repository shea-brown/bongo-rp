/// <summary>
/// bongo.game: the gang and turf chat commands (Gangs/GangSystem.cs): /gangster, /gang, /turf and the admin test
/// /turftest. Chat commands rather than Superuser ones (a faulted Superuser module stops every module after it).
/// </summary>
public static partial class RpChatCommands
{
	/// <summary>Kept apart from the main list so other branches adding commands merge cleanly.</summary>
	static readonly Command[] GangCommands =
	[
		new( "gangster", "/gangster", "Join a street gang: the one with fewer members (or /red, /blue).", GangsterCommand ),
		new( "gang", "/gang [red|blue]", "Your gang and its turf. The Mob Boss: /gang red or /gang blue picks the gang he leads.", GangCommand ),
		new( "turf", "/turf [add <name>|remove [point]|reload]", "List the capture points and mark them on your screen. Staff: add one where you stand, remove the nearest, reload the file.", TurfCommand ),
		new( "turftest", "/turftest <job red|blue|owner <red|blue|none> [point]|fill [percent] [red|blue] [point]|income|reset|info>", "Admin: test gang turf.", TurfTestCommand ),
	];

	static void GangsterCommand( Context context )
	{
		var job = Gangs.JobForAlias( "gangster" );
		if ( job is null )
		{
			context.Reply( "The gang jobs aren't loaded (gangster.jobdef / blue_gangster.jobdef not compiled yet?)." );
			return;
		}

		TakeJob( context, job );
	}

	static void GangCommand( Context context )
	{
		var system = GangSystem.Current;
		var data = context.Data;
		var choice = context.Arguments.FirstOrDefault();

		if ( !string.IsNullOrEmpty( choice ) )
		{
			if ( system is null ) { context.Reply( "No gang system in this scene." ); return; }
			if ( !Gangs.TryParse( choice, out var wanted ) || wanted == Gang.None ) { context.Reply( "Usage: /gang red or /gang blue (the Mob Boss)." ); return; }

			var error = system.SetBossGang( data, wanted, false );
			context.Reply( error ?? $"You lead the {Gangs.NameOf( wanted )} gang now." );
			return;
		}

		var gang = Gangs.GangOf( data );
		if ( gang == Gang.None )
		{
			context.Reply( "You're not in a gang. /red or /blue to join one (or /gangster for the smaller); the Mob Boss leads either." );
			return;
		}

		var held = GangSystem.States.Where( x => x.OwnerGang == gang ).Select( x => x.Title ).ToList();
		var members = Gangs.Members( gang ).Select( x => Gangs.IsMobBoss( x ) ? $"{x.DisplayName} (boss)" : x.DisplayName );
		context.Reply( $"[Turf] You're in the {Gangs.NameOf( gang )} gang: {string.Join( ", ", members )}." );
		context.Reply( held.Count == 0
			? "[Turf] Your gang holds no turf. /turf shows the capture points."
			: $"[Turf] Your gang holds {held.Count} of {GangSystem.States.Count()}: {string.Join( ", ", held )}." );
	}

	static void TurfCommand( Context context )
	{
		var system = GangSystem.Current;
		if ( system is null ) { context.Reply( "No gang system in this scene." ); return; }

		var sub = context.Arguments.FirstOrDefault()?.ToLowerInvariant() ?? "";
		var position = context.Player.IsValid() ? context.Player.WorldPosition : Vector3.Zero;

		if ( (sub is "add" or "remove" or "reload") && !Staff.IsStaff( context.Sender ) )
		{
			context.Reply( "Only staff can change the capture points." );
			return;
		}

		switch ( sub )
		{
			case "":
			case "list":
			{
				var lines = system.List( position ).ToList();
				if ( lines.Count == 0 )
				{
					context.Reply( "There are no capture points on this map." );
					return;
				}

				foreach ( var line in lines )
					context.Reply( $"[Turf] {line}" );

				system.MarkAll( context.Sender );
				return;
			}

			// /turf add <name>: a point where you stand, written to the data file
			case "add":
			{
				if ( !context.Player.IsValid() ) { context.Reply( "You need a body for that." ); return; }
				if ( system.MapName is null ) { context.Reply( "No map loaded yet." ); return; }

				var name = string.Join( ' ', context.Arguments.Skip( 1 ) ).Trim();
				if ( name.Length == 0 ) { context.Reply( "Usage: /turf add <name>, e.g. /turf add the car park behind the bank" ); return; }

				var slug = new string( name.ToLowerInvariant().Select( c => char.IsLetterOrDigit( c ) ? c : '-' ).ToArray() ).Trim( '-' );
				var id = $"{TurfPoints.MapKey( system.MapName )?.Split( '.' ).Last()}-{slug}";
				var spot = new TurfSpot
				{
					Id = id,
					Name = name,
					Position = [MathF.Round( position.x ), MathF.Round( position.y ), MathF.Round( position.z )],
				};

				if ( !TurfPoints.AddToFile( system.MapName, spot, out var error ) )
				{
					context.Reply( $"Couldn't save it: {error}" );
					return;
				}

				var count = system.Rebuild( keepOwners: true );
				Log.Info( $"[Turf] {context.Data.SteamId} {context.Data.DisplayName} added {id} at {spot.WorldPosition}." );
				context.Reply( $"Added \"{name}\" ({id}) at {spot.WorldPosition}, radius {GangSystem.DefaultRadius:0}. {count} points now; saved to {TurfPoints.DataPath}." );
				return;
			}

			// /turf remove [point]: the nearest point (or one by id or name) off this map
			case "remove":
			{
				if ( system.MapName is null ) { context.Reply( "No map loaded yet." ); return; }

				var query = string.Join( ' ', context.Arguments.Skip( 1 ) ).Trim();
				var id = system.IdNear( query, position );
				if ( id is null )
				{
					context.Reply( query.Length > 0 ? $"No capture point \"{query}\"." : $"No capture point within {GangSystem.CommandReach / 39.37f:0} m. /turf remove <id or name>." );
					return;
				}

				var wasDefault = system.IsDefaultPoint( id );
				if ( !TurfPoints.RemoveFromFile( system.MapName, id, out var error ) )
				{
					context.Reply( $"Couldn't save it: {error}" );
					return;
				}

				var count = system.Rebuild( keepOwners: true );
				Log.Info( $"[Turf] {context.Data.SteamId} {context.Data.DisplayName} removed {id}." );
				context.Reply( $"Removed {id}{(wasDefault ? " (a code default: hidden by an entry in the file)" : "")}. {count} points now." );
				return;
			}

			case "reload":
			{
				var count = system.Rebuild( keepOwners: true );
				TurfPoints.ReadFile( out var error );
				context.Reply( error is null ? $"Reloaded: {count} capture points." : $"Reloaded with the defaults only ({count} points): {TurfPoints.DataPath} has an error: {error}" );
				return;
			}

			default:
				context.Reply( "Usage: /turf (list and mark the points). Staff: /turf add <name>, /turf remove [point], /turf reload." );
				return;
		}
	}

	static void TurfTestCommand( Context context )
	{
		if ( !Staff.IsStaff( context.Sender ) )
		{
			context.Reply( "Only staff can use /turftest." );
			return;
		}

		var system = GangSystem.Current;
		if ( system is null ) { context.Reply( "No gang system in this scene." ); return; }

		var data = context.Data;
		var args = context.Arguments;
		var sub = args.Length > 0 ? args[0].ToLowerInvariant() : "";
		var position = context.Player.IsValid() ? context.Player.WorldPosition : Vector3.Zero;

		switch ( sub )
		{
			// /turftest job red|blue: become that gang's gangster now, no cooldown or slot check
			case "job":
			{
				var gang = args.Length > 1 && Gangs.TryParse( args[1], out var parsed ) && parsed != Gang.None ? parsed : Gangs.Smaller( data );
				var job = JobDefinition.Get( Gangs.JobPathOf( gang ) );
				if ( job is null ) { context.Reply( $"The {Gangs.NameOf( gang )} Gangster job isn't loaded (jobdef not compiled yet?)." ); return; }

				if ( !RoleplaySystem.TryChangeJob( data, job, true, out var reason ) && !string.IsNullOrEmpty( reason ) )
					context.Reply( reason );
				else
					context.Reply( $"You're a {job.Title}. /turftest fill 95 at a point, then stand in its ring to finish the capture." );
				return;
			}

			// /turftest owner <red|blue|none> [point]: set the nearest point's (or a named one's) owner
			case "owner":
			{
				if ( args.Length < 2 || !Gangs.TryParse( args[1], out var gang ) ) { context.Reply( "Usage: /turftest owner <red|blue|none> [point]" ); return; }

				var name = system.SetOwner( string.Join( ' ', args.Skip( 2 ) ), position, gang );
				context.Reply( name is null ? $"No capture point within {GangSystem.CommandReach / 39.37f:0} m (or by that name)." : $"{name} now belongs to {Gangs.TheGang( gang )}." );
				return;
			}

			// /turftest fill [percent] [red|blue] [point]: a capture bar at that much (default: your gang, 90%)
			case "fill":
			{
				var percent = 90f;
				var gang = Gangs.GangOf( data );
				var rest = new List<string>();

				foreach ( var arg in args.Skip( 1 ) )
				{
					if ( float.TryParse( arg.TrimEnd( '%' ), out var value ) ) percent = value;
					else if ( Gangs.TryParse( arg, out var parsed ) && parsed != Gang.None ) gang = parsed;
					else rest.Add( arg );
				}

				if ( gang == Gang.None ) { context.Reply( "You're not in a gang: /turftest job red, or name one: /turftest fill 90 blue." ); return; }

				var result = system.Fill( string.Join( ' ', rest ), position, gang, percent / 100f );
				context.Reply( result ?? $"No capture point within {GangSystem.CommandReach / 39.37f:0} m (or by that name)." );
				return;
			}

			case "income":
				system.PayIncomeNow();
				context.Reply( "Turf income paid to every gang member online (per point held)." );
				return;

			case "reset":
				system.ResetAll();
				context.Reply( "Every capture point is neutral again." );
				return;

			case "info":
				context.Reply( system.Describe() );
				return;

			default:
				context.Reply( "Usage: /turftest <job red|blue|owner <red|blue|none> [point]|fill [percent] [red|blue] [point]|income|reset|info>" );
				return;
		}
	}
}
