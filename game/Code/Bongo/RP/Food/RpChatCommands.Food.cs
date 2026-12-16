/// <summary>
/// /eat (or /consume) for everyone, and /foodtest for admins to try food, shops and cooking without a map or a cook
/// (docs/jobs-cook-and-shops.md, "Built: first slice"). Chat commands rather than Superuser ones (a faulted
/// Superuser module stops every module after it).
/// </summary>
public static partial class RpChatCommands
{
	/// <summary>Kept apart from the main list so other branches adding commands merge cleanly.</summary>
	static readonly Command[] FoodCommands =
	[
		new( "eat", "/eat or /consume", "Eat or drink whatever in your pockets best fits your missing health.", EatCommand, "consume" ),
		new( "foodtest", "/foodtest <give|hurt|reset|regen|crates|cart|npc|npcs|warmer|order|till>", "Admin: test food, shops and cooking.", FoodTestCommand ),
	];

	static void EatCommand( Context context ) => context.Data.EatBest();

	static void FoodTestCommand( Context context )
	{
		if ( !Permissions.Has( context.Sender, Permissions.Admin ) )
		{
			context.Reply( "Only admins can use /foodtest." );
			return;
		}

		var args = context.Arguments;
		var sub = args.Length > 0 ? args[0].ToLowerInvariant() : "";
		var player = context.Player;
		var data = context.Data;

		if ( sub is not ("npcs" or "") && !player.IsValid() )
		{
			context.Reply( "You need to be alive for that." );
			return;
		}

		switch ( sub )
		{
			// /foodtest give burger_perfect 3
			case "give":
			{
				var name = args.Length > 1 ? args[1] : "";
				var id = name.Contains( '/' ) ? name : $"bongo/food/{name}";
				var count = args.Length > 2 && int.TryParse( args[2], out var n ) ? Math.Clamp( n, 1, 50 ) : 1;
				if ( !FoodCatalog.IsFood( id ) )
				{
					context.Reply( $"Food: {string.Join( ", ", FoodCatalog.All.Select( x => x.Id.Replace( "bongo/food/", "" ) ).OrderBy( x => x ) )}" );
					return;
				}

				var left = data.AddToPockets( id, count );
				context.Reply( $"Gave {count - left} x {FoodCatalog.Get( id ).Title}{(left > 0 ? $" ({left} didn't fit)" : "")}." );
				return;
			}

			case "hurt":
			{
				var to = args.Length > 1 && int.TryParse( args[1], out var hp ) ? Math.Clamp( hp, 2, 100 ) : 40;
				player.Health = to;
				context.Reply( $"Health set to {to}." );
				return;
			}

			// "full" is the old name, from when food had fullness
			case "reset" or "full":
				data.ResetFood();
				context.Reply( "Stopped eating; healing still to come cleared." );
				return;

			case "crates":
				foreach ( var supply in FoodCatalog.Supplies )
					SupplyCrate.TrySpawn( player, supply );
				context.Reply( "One crate of each supply in front of you (not charged)." );
				return;

			case "cart":
				context.Reply( CookStation.TrySpawnCart( player ) ? $"A {FoodCatalog.StationTitle.ToLowerInvariant()} in front of you (not charged)." : "Couldn't place one here." );
				return;

			// /foodtest npc gas_station: a shopkeeper where you stand, facing where you look (on everyone in the game now)
			case "npc":
			{
				var shop = args.Length > 1 ? args[1] : "gas_station";
				// the taco place has no clerk (player restaurants): only shops that sell something
				if ( FoodCatalog.Shop( shop ) is not { Offers.Length: > 0 } )
				{
					context.Reply( $"Shops: {string.Join( ", ", FoodCatalog.Shops.Where( x => x.Offers.Length > 0 ).Select( x => x.Id ) )}" );
					return;
				}

				var yaw = player.EyeTransform.Rotation.Angles().yaw;
				FoodSystem.BuildTestNpc( shop, player.WorldPosition, yaw );
				context.Reply( $"Shopkeeper for {shop} at ({player.WorldPosition.x:0}, {player.WorldPosition.y:0}, {player.WorldPosition.z:0}), yaw {yaw:0}." );
				return;
			}

			case "npcs":
				if ( args.Length > 1 && args[1].Equals( "clear", StringComparison.OrdinalIgnoreCase ) )
				{
					FoodSystem.ClearNpcs();
					context.Reply( "Shopkeepers removed (they come back on the next map load)." );
					return;
				}

				var npcs = FoodSystem.Current?.Npcs.Where( x => x.IsValid() ).ToList() ?? new();
				context.Reply( npcs.Count == 0
					? "No shopkeepers."
					: string.Join( "; ", npcs.Select( x => $"{x.ShopId} ({x.WorldPosition.x:0}, {x.WorldPosition.y:0}, {x.WorldPosition.z:0}) yaw {x.WorldRotation.Angles().yaw:0}" ) ) );
				return;

			// /foodtest warmer burger 2: dishes in the nearest station's warmer, as if you cooked them
			case "warmer":
			{
				var station = CookStation.FindNear( player.WorldPosition, 2000f );
				var name = args.Length > 1 ? args[1] : "burger";
				var id = name.Contains( '/' ) ? name : $"bongo/food/{name}";
				var count = args.Length > 2 && int.TryParse( args[2], out var n ) ? Math.Clamp( n, 1, CookStation.WarmerSize ) : 1;
				if ( !station.IsValid() || !FoodCatalog.IsFood( id ) )
				{
					context.Reply( station.IsValid() ? "Unknown dish." : "No cook station within 2000 units." );
					return;
				}

				for ( var i = 0; i < count; i++ ) station.AddToWarmer( id, data.SteamId );
				context.Reply( $"Warmer: {station.WarmerText}" );
				return;
			}

			case "order":
			{
				var station = CookStation.FindNear( player.WorldPosition, 2000f );
				if ( !station.IsValid() )
				{
					context.Reply( "No cook station within 2000 units." );
					return;
				}

				station.PostOrder();
				context.Reply( $"Orders: {station.OrdersText}" );
				return;
			}

			case "till":
			{
				var station = CookStation.FindNear( player.WorldPosition, 2000f );
				context.Reply( station.IsValid() ? $"Till: {MoneyFormatter.Format( station.TillTotal )} ({station.TillText}); warmer: {station.WarmerText}; {(station.OnShift ? "open (a cook on shift)" : "closed")}" : "No cook station within 2000 units." );
				return;
			}

			// /foodtest regen: the slow regeneration of a burger, without eating one
			case "regen":
			{
				var burger = FoodCatalog.Get( FoodCatalog.Burger );
				data.StartRegenForTest( burger );
				context.Reply( $"Nourished: +{burger.RegenHeal} over {FoodCatalog.DurationText( burger.RegenSeconds )}." );
				return;
			}

			default:
				context.Reply( "Usage: /foodtest <give <item> [n]|hurt [hp]|reset|regen|crates|cart|npc <shop>|npcs [clear]|warmer <dish> [n]|order|till>" );
				return;
		}
	}
}
