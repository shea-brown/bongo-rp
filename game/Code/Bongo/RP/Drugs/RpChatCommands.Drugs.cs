/// <summary>
/// bongo.game drugs (docs/crime-launch-plan.md, "Built: A and B"): /dealer, where the drug buyer is (criminal jobs),
/// and /drugtest for admins to try the loop alone. Chat commands rather than Superuser ones (a faulted Superuser module
/// stops every module after it). A static table: a new command needs a full editor restart (DEVELOPING.md).
/// </summary>
public static partial class RpChatCommands
{
	/// <summary>Kept apart from the main list so other branches adding commands merge cleanly.</summary>
	static readonly Command[] DrugCommands =
	[
		new( "dealer", "/dealer", "Criminal jobs: where the drug buyer is right now (and a marker to him).", DealerCommand, "buyer", "drugbuyer" ),
		new( "drugtest", "/drugtest <job [meth]|give [weed|meth|seeds|jugs|supplies] [n]|list|seize|buyer|move [n]|here|pot|light|grow|water|bed|reservoir|bedgrow [0-1]|lab|cook|fire|temp <n>|step <load|shake|cook|pour|cool|rack|cooled|crack|bag|empty>>", "Admin: test the drug loop on yourself.", DrugTestCommand ),
	];

	static void DealerCommand( Context context )
	{
		var system = DrugBuyerSystem.Current;
		if ( system is null )
		{
			context.Reply( "There's no drug buyer in this scene." );
			return;
		}

		var why = system.Locate( context.Data );
		if ( why is not null )
			context.Reply( why );
	}

	static void DrugTestCommand( Context context )
	{
		if ( !Permissions.Has( context.Sender, Permissions.Admin ) )
		{
			context.Reply( "Only admins can use /drugtest." );
			return;
		}

		var args = context.Arguments;
		var sub = args.Length > 0 ? args[0].ToLowerInvariant() : "";
		var data = context.Data;
		var player = context.Player;
		var system = DrugBuyerSystem.Current;
		var state = DrugBuyerState.Current;

		if ( (sub is "here" or "pot" or "light" or "grow" or "water" or "bed" or "reservoir" or "bedgrow" or "lab" or "cook" or "fire" or "temp" or "step") && !player.IsValid() )
		{
			context.Reply( "You need to be alive for that." );
			return;
		}

		switch ( sub )
		{
			// /drugtest job [meth]: become a Weed Grower (or a Meth Cook) now, no cooldown or vote
			case "job":
			{
				var meth = args.Length > 1 && args[1].ToLowerInvariant() is "meth" or "methcook" or "cook";
				var path = meth ? DrugCatalog.MethCookJobPath : DrugCatalog.WeedGrowerJobPath;
				var job = JobDefinition.Get( path ) ?? JobDefinition.Find( meth ? "Meth Cook" : "Weed Grower" );
				if ( job is null )
				{
					context.Reply( $"No {path} loaded (a new .jobdef needs the editor to compile it, or a publish)." );
					return;
				}

				if ( !RoleplaySystem.TryChangeJob( data, job, true, out var reason ) && !string.IsNullOrEmpty( reason ) )
					context.Reply( reason );
				else
					context.Reply( $"You're a {job.Title} ({job.Category}). Criminal: {CrimeSystem.IsCriminal( data )}." );
				return;
			}

			// /drugtest give [weed|meth|seeds|supplies] [n]: items into your pockets, free
			case "give":
			{
				var what = args.Length > 1 ? args[1].ToLowerInvariant() : "weed";
				if ( what is "supplies" or "supply" or "pseudo" or "chemicals" or "gas" )
				{
					var each = args.Length > 2 && int.TryParse( args[2], out var m ) ? Math.Clamp( m, 1, 50 ) : 1;
					var ids = what switch
					{
						"pseudo" => new[] { DrugCatalog.Pseudoephedrine },
						"chemicals" => new[] { DrugCatalog.LabChemicals },
						"gas" => new[] { DrugCatalog.GasCanister },
						_ => DrugCatalog.MethSupplies,
					};
					var missed = ids.Sum( x => data.AddToPockets( x, each ) );
					context.Reply( $"Gave {each} of {string.Join( ", ", ids.Select( ItemCatalog.TitleOf ) )}{(missed > 0 ? $" ({missed} didn't fit)" : "")}." );
					return;
				}

				var id = what switch
				{
					"meth" => DrugCatalog.Meth,
					"seed" or "seeds" => DrugCatalog.WeedSeed,
					"jug" or "jugs" or "water" => DrugCatalog.WaterJug,
					_ => DrugCatalog.Weed,
				};
				var count = args.Length > 2 && int.TryParse( args[2], out var n ) ? Math.Clamp( n, 1, 500 ) : 10;
				var left = Contraband.Give( data, id, count );
				context.Reply( $"Gave {count - left} {ItemCatalog.TitleOf( id )}{(left > 0 ? $" ({left} didn't fit)" : "")}." );
				return;
			}

			case "list":
				context.Reply( $"Your contraband: {Contraband.Summary( Contraband.Of( data ) )}." );
				return;

			case "seize":
			{
				var taken = Contraband.Seize( data, null, "/drugtest" );
				context.Reply( taken.Count == 0 ? "You had no contraband." : $"Seized {Contraband.Summary( taken )} (street value {MoneyFormatter.Format( taken.Sum( x => x.StreetValue ) )})." );
				return;
			}

			case "buyer":
				context.Reply( state.IsValid() && state.HasSpot
					? $"Buyer at spot {state.Spot} ({state.Place}) {state.Position}, moves in {JobManager.FormatCooldown( MathF.Max( 0f, state.MovesAt - Time.Now ) )}. Weed {DrugCatalog.BuyerPrice( DrugCatalog.Weed )}, meth {DrugCatalog.BuyerPrice( DrugCatalog.Meth )}, tip chance {DrugBuyerSystem.TipChance:0.##}, police near him: {DrugBuyerSystem.PoliceNear( state.Position )}."
					: "No drug buyer on this map (no spots in the map rules, and not Rockford)." );
				return;

			// /drugtest move [n]: the buyer to spot n, or another random one
			case "move":
			{
				var index = args.Length > 1 && int.TryParse( args[1], out var i ) ? i : -1;
				if ( system is null || !state.IsValid() || !system.Move( state, index ) )
				{
					context.Reply( "No spots to move him to." );
					return;
				}

				context.Reply( $"Buyer moved to spot {state.Spot}: {state.Place}. /dealer shows him." );
				return;
			}

			// /drugtest here: the buyer stands in front of you until his next move
			case "here":
			{
				if ( !state.IsValid() )
				{
					context.Reply( "No drug buyer state yet (no spots on this map)." );
					return;
				}

				var forward = player.EyeTransform.Forward.WithZ( 0 ).Normal;
				state.Position = player.WorldPosition + forward * 90f;
				state.Yaw = Rotation.LookAt( -forward ).Angles().yaw;
				state.Place = "right here (/drugtest)";
				state.Moves++;
				context.Reply( "The buyer is in front of you until his next move." );
				return;
			}

			case "pot":
				context.Reply( WeedPot.TrySpawn( player ) ? "A pot of yours in front of you (free)." : "Couldn't place a pot here." );
				return;

			case "light":
				context.Reply( GrowLight.TrySpawn( player ) ? "A grow light of yours in front of you (free)." : "Couldn't place a light here." );
				return;

			// /drugtest grow: the nearest planted pot jumps to ripe
			case "grow":
			case "water":
			{
				var pot = Game.ActiveScene.GetAll<WeedPot>()
					.Where( x => x.IsValid() && x.WorldPosition.Distance( player.WorldPosition ) < 400f )
					.OrderBy( x => x.WorldPosition.Distance( player.WorldPosition ) )
					.FirstOrDefault();

				if ( !pot.IsValid() )
				{
					context.Reply( "No pot within 400 units." );
					return;
				}

				if ( sub == "water" )
				{
					pot.Water = 1f;
					context.Reply( "Watered the nearest pot." );
					return;
				}

				if ( !pot.Planted )
				{
					context.Reply( "The nearest pot is empty: plant a seed first (E with seeds, as a Weed Grower)." );
					return;
				}

				pot.Growth = 1f;
				context.Reply( "The nearest plant is ripe. E to harvest." );
				return;
			}

			// grow rooms (docs/crime-launch-plan.md, "Built: grow rooms")
			case "bed":
				context.Reply( GrowBed.TrySpawn( player )
					? $"A {Math.Clamp( GrowBed.BedCols, 1, 9 )}x{Math.Clamp( GrowBed.BedRows, 1, 9 )} grow bed of yours in front of you (free). /drugtest reservoir, then E on it and E on the bed; /drugtest bedgrow plants and ripens it."
					: "Couldn't place a grow bed here." );
				return;

			case "reservoir":
				context.Reply( WaterReservoir.TrySpawn( player, WaterReservoir.Capacity )
					? $"A full water reservoir of yours in front of you (free, {(int)WaterReservoir.Capacity} L). E on it picks up a drip line; E on a bed connects it."
					: "Couldn't place a reservoir here." );
				return;

			// /drugtest bedgrow [0-1]: the nearest grow bed, every site planted, jumps to that growth (default ripe)
			case "bedgrow":
			{
				var bed = Game.ActiveScene.GetAll<GrowBed>()
					.Where( x => x.IsValid() && x.DistanceTo( player.WorldPosition ) < 400f )
					.OrderBy( x => x.DistanceTo( player.WorldPosition ) )
					.FirstOrDefault();

				if ( !bed.IsValid() )
				{
					context.Reply( "No grow bed within 400 units." );
					return;
				}

				var growth = args.Length > 1 && float.TryParse( args[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var gv ) ? Math.Clamp( gv, 0f, 1f ) : 1f;
				bed.SetPlantedGrowth( growth, plantEmpty: true );
				context.Reply( $"The nearest grow bed: all {bed.SiteCount} sites planted at {(int)(growth * 100f)}%{(growth >= 1f ? ", ripe. E to harvest" : "")}." );
				return;
			}

			case "lab":
				context.Reply( MethLab.TrySpawn( player ) ? "A meth lab of yours in front of you (free). /drugtest give supplies, then E on it." : "Couldn't place a lab here." );
				return;

			// /drugtest cook | fire | temp <n> | step <s>: the nearest lab's batch jumps to almost done, catches fire, is set
			// to a temperature, or starts a step of the process (the steps before it done cleanly)
			case "cook":
			case "fire":
			case "temp":
			case "step":
			{
				var lab = Game.ActiveScene.GetAll<MethLab>()
					.Where( x => x.IsValid() && x.WorldPosition.Distance( player.WorldPosition ) < 400f )
					.OrderBy( x => x.WorldPosition.Distance( player.WorldPosition ) )
					.FirstOrDefault();

				if ( !lab.IsValid() )
				{
					context.Reply( "No meth lab within 400 units." );
					return;
				}

				if ( sub == "step" )
				{
					var name = args.Length > 1 ? args[1].ToLowerInvariant() : "";
					var done = lab.DebugStep( name );
					if ( done is null )
					{
						context.Reply( $"Usage: /drugtest step <{MethLab.DebugSteps}>. Tray steps: cool (hot trays on the table), rack (on the rack, 90% cool), cooled (on the rack, cold), crack (cold on the table), bag (shards)." );
						return;
					}

					context.Reply( $"The nearest lab: {done}" );
					return;
				}

				if ( sub == "temp" )
				{
					var degrees = args.Length > 1 && float.TryParse( args[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var t ) ? t : (MethLab.BandLow + MethLab.BandHigh) * 0.5f;
					lab.Temperature = Math.Clamp( degrees, MethLab.Ambient, 999f );
					context.Reply( $"The nearest lab is at {(int)lab.Temperature}° (band {(int)MethLab.BandLow}-{(int)MethLab.BandHigh}°)." );
					return;
				}

				if ( !lab.Cooking )
				{
					context.Reply( "The nearest lab isn't cooking: load a batch first (E with supplies, as a Meth Cook; /drugtest give supplies, or /drugtest step cook)." );
					return;
				}

				if ( sub == "fire" )
				{
					lab.Danger = 0.99f;
					lab.Temperature = MathF.Max( lab.Temperature, MethLab.BandHigh + 30f );
					context.Reply( $"The nearest lab is about to catch fire, then explode {MethLab.FuseSeconds:0.#} s later. Stand back." );
					return;
				}

				lab.Progress = MathF.Max( lab.Progress, 0.95f );
				lab.Temperature = (MethLab.BandLow + MethLab.BandHigh) * 0.5f;
				context.Reply( "The nearest batch is at 95% and in the band: a few more seconds of heat finishes it." );
				return;
			}

			default:
				context.Reply( "Usage: /drugtest <job [meth]|give [weed|meth|seeds|jugs|supplies] [n]|list|seize|buyer|move [n]|here|pot|light|grow|water|bed|reservoir|bedgrow [0-1]|lab|cook|fire|temp <n>|step <load|shake|cook|pour|cool|rack|cooled|crack|bag|empty>>" );
				return;
		}
	}
}
