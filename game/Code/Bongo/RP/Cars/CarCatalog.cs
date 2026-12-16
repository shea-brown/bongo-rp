/// <summary>One car the dealer sells (docs/cars-dealer-and-ownership.md, section 12).</summary>
/// <param name="Id">Saved in the player's file; never rename one that's been sold.</param>
/// <param name="TankSize">Fuel units in a full tank (<see cref="VehicleFuel"/>).</param>
/// <param name="Emergency">
/// A police car, ambulance or other emergency vehicle: the civilian dealer doesn't sell it (2026-12-13: "you kind of
/// have to be the job in order to get them"); the job gets it free from a motor pool (<see cref="MotorPoolSystem"/>).
/// </param>
public sealed record CarEntry( string Id, string Title, string Class, string PrefabPath, int Price, float TankSize, int Seats, string Description, bool Emergency = false );

/// <summary>
/// bongo.game: what the car dealer sells. A C# table like <see cref="ShopCatalog"/> rather than a new GameResource
/// (a new resource type needs an editor restart before its files compile, DEVELOPING.md). Changing a price is one line.
///
/// For now the Saba is the only car (the lineup is our pick, docs/cars-dealer-and-ownership.md section 11). It sells
/// at the starter compact's price, 2,000 (2026-12-09: no free starter car, "buy it"), so a new player can buy it
/// from the starting 2,500. The design's table puts the Saba at 25,000 as a sports car; when the real compact arrives,
/// give the Saba that price.
///
/// Since 2026-12-13 the Saba is off the dealer's list: it's the police interceptor (cop livery, light bar), and we
/// wants emergency vehicles job-only. Police take it free from the station garage's motor pool as
/// <c>saba95_police</c>. Sabas already bought stay their owners' (the <c>saba95</c> entry stays for them), and the
/// server setting <see cref="MotorPoolSystem.DealerSellsEmergency"/> puts it back on sale while there's no civilian car.
/// </summary>
public static class CarCatalog
{
	public static readonly CarEntry[] Cars =
	[
		new( "saba95", "Saba V12 '95", "Starter", "vehicles/saba95/saba95.prefab", 2000, 50f, 4,
			"A '95 coupe with a V12 and a police past: the roof bar stays dark for civilians.", Emergency: true ),

		// the motor pool's police car: same prefab, light bar and siren on, never sold (MotorPoolSystem)
		new( "saba95_police", "Saba V12 '95 Interceptor", "Police", "vehicles/saba95/saba95.prefab", 0, 50f, 4,
			"The police interceptor: light bar and siren (hold H).", Emergency: true ),

		// launch cars, 2026-12-14: Daniel Zhabotinsky's Sketchfab set (CC BY 4.0), rigged by tools/blender/rig_car.py.
		// The Murphy is the flagship police car (motor pool), the rest are for sale.

		new( "murphy97sp_police", "Murphy '97 SP Cruiser", "Police", "vehicles/murphy97sp/murphy97sp.prefab", 0, 60f, 2,
			"The flagship police cruiser: light bar and siren (hold H).", Emergency: true ),

		new( "lolita91", "Lolita '91", "Starter", "vehicles/lolita91/lolita91.prefab", 2000, 40f, 2,
			"A small pop-up-headlight coupe. Cheap, light and twitchy." ),

		new( "tozzo98", "Tozzo '98", "Sedan", "vehicles/tozzo98/tozzo98.prefab", 4500, 50f, 2,
			"A plain late-'90s sedan that gets you there." ),

		new( "shvan92custom", "Shvan '92 Custom", "Van", "vehicles/shvan92custom/shvan92custom.prefab", 6000, 70f, 2,
			"A custom van with room in the back." ),

		new( "lightbody90pickup", "Lightbody '90 Pickup", "Utility", "vehicles/lightbody90pickup/lightbody90pickup.prefab", 8000, 70f, 2,
			"A working pickup with a bed." ),

		new( "lightbody90tow", "Lightbody '90 Tow Truck", "Utility", "vehicles/lightbody90tow/lightbody90tow.prefab", 10000, 80f, 2,
			"A tow truck with a flat deck. Slow and heavy." ),

		new( "slater93", "Slater MK1 '93", "4x4", "vehicles/slater93/slater93.prefab", 15000, 80f, 2,
			"A boxy, heavy four-by-four." ),

		new( "duke69", "Duke '69", "Muscle", "vehicles/duke69/duke69.prefab", 15000, 60f, 2,
			"A '69 muscle car: big power, loose rear end." ),

		new( "kiri94rm", "Kiri '94 Racemod", "Sports", "vehicles/kiri94rm/kiri94rm.prefab", 18000, 50f, 2,
			"A race-modded '94 sports car." ),

		new( "jdm99", "JDM Sport '99", "Sports", "vehicles/jdm99/jdm99.prefab", 20000, 50f, 2,
			"A '99 Japanese sports car, the fastest on the lot." ),
	];

	/// <summary>What the civilian dealer sells: no emergency vehicles, unless the server setting allows them.</summary>
	public static IEnumerable<CarEntry> ForSale => Cars.Where( x => !x.Emergency || MotorPoolSystem.DealerSellsEmergency ).Where( x => x.Price > 0 );

	/// <summary>Whether the civilian dealer sells this car now.</summary>
	public static bool IsForSale( CarEntry entry ) => entry is not null && ForSale.Contains( entry );

	public static CarEntry Get( string id ) =>
		string.IsNullOrWhiteSpace( id ) ? null : Cars.FirstOrDefault( x => string.Equals( x.Id, id, StringComparison.OrdinalIgnoreCase ) );

	/// <summary>The title for a saved car id, or the id itself when the catalogue no longer has it.</summary>
	public static string TitleOf( string id ) => Get( id )?.Title ?? id ?? "car";
}
