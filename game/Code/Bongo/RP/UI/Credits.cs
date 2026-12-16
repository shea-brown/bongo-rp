namespace Bongo.RP.UI;

/// <summary>
/// The credits shown in the M menu's Credits tab (RpMenu.razor). The same list as CREDITS.md at the repo root and
/// docs/steam-credits.txt: when a third-party asset, cloud package, library or service is added, add it to all three
/// (DEVELOPING.md, Conventions). Lives in code so it ships with the compiled package (assets need the editor to compile).
/// A static table: restart the editor after merging a change to it (DEVELOPING.md, "Static data survives code reloads").
/// </summary>
public static class Credits
{
	/// <param name="Title">What it is.</param>
	/// <param name="Author">Who made it.</param>
	/// <param name="License">Its licence, or "licence unconfirmed".</param>
	/// <param name="UsedFor">Where it shows up in bongo.game.</param>
	/// <param name="Link">Where it comes from, without the scheme.</param>
	public sealed record Entry( string Title, string Author, string License, string UsedFor, string Link );

	public sealed record Group( string Name, Entry[] Entries );

	public const string Intro = "bongo.game is built on other people's work. Thank you to everyone below.";

	public const string Footer = "Something missing or wrong? Tell staff in game and we'll fix it.";

	public static readonly Group[] Groups =
	[
		new( "Base game and libraries",
		[
			new( "s&box", "Facepunch Studios", "s&box platform terms", "The engine the game runs on", "sbox.game" ),
			new( "Sandbox", "Facepunch Studios", "MIT", "The base game: building, tools, weapons, cars, UI, and its models, sounds and fonts. Its Envato audio is licensed to Facepunch only", "sbox.game/facepunch/sandbox" ),
			new( "DarkRP for s&box", "sousou63 and contributors", "MIT", "The roleplay layer's design: jobs, doors and keys, money, money printers (their models and printer sound)", "github.com/sousou63/DarkRP" ),
			new( "Superuser", "Zeljko Vranjes", "MIT", "Admin commands, ranks and the admin menu", "github.com/zeljkovranjes/sbox-superuser" ),
			new( "sbox-imgui", "ducc and chrisspieler, forked by Zeljko Vranjes; after Dear ImGui by Omar Cornut", "MIT", "Superuser's admin menu widgets", "github.com/zeljkovranjes/sbox-imgui" ),
			new( "Grass Tool", "K3rhos (Red Snail)", "MIT", "Grass on the map", "github.com/K3rhos/GrassTool" ),
			new( "BIMP (Bimp Media Player)", "Claw256 / Rexami Gameworks", "MIT", "TV and radio playback and link resolving", "github.com/Claw256/sbox-bimp" ),
		] ),

		new( "Map",
		[
			new( "Rockford", "Emrald", "sbox.game package, licence unconfirmed", "The city. A reimport of the Garry's Mod roleplay map rp_rockford_v2b by Statua", "sbox.game/emrald/rockford" ),
		] ),

		new( "Models",
		[
			new( "Saba V12 '95 Interceptor", "Daniel Zhabotinsky", "CC BY 4.0", "The Saba police car. Rigged, re-materialled and fitted with lights for bongo.game", "sketchfab.com/3d-models/none-63aa215521334cef9c4d8c4c391252ad" ),
			new( "Murphy '97 SP Cruiser", "Daniel Zhabotinsky", "CC BY 4.0", "The flagship police car. Rigged and re-materialled for bongo.game", "sketchfab.com/3d-models/none-27ac1eed14824ed29eb8c22812a05351" ),
			new( "Lolita '91", "Daniel Zhabotinsky", "CC BY 4.0", "A car at the dealer. Rigged and re-materialled for bongo.game", "sketchfab.com/3d-models/none-128691a403ec4dd5af28c2e7c9037a3a" ),
			new( "Tozzo '98", "Daniel Zhabotinsky", "CC BY 4.0", "A car at the dealer. Rigged and re-materialled for bongo.game", "sketchfab.com/3d-models/none-d43bb748da364af2b3f0a9348365f0fb" ),
			new( "Shvan '92 Custom", "Daniel Zhabotinsky", "CC BY 4.0", "A car at the dealer. Rigged and re-materialled for bongo.game", "sketchfab.com/3d-models/none-46ebb084bed64843b8311d87fb0459d4" ),
			new( "Lightbody '90 Pickup", "Daniel Zhabotinsky", "CC BY 4.0", "A car at the dealer. Rigged and re-materialled for bongo.game", "sketchfab.com/3d-models/none-3b3ac59245c44872b06ad85673be9643" ),
			new( "Lightbody '90 Tow Truck", "Daniel Zhabotinsky", "CC BY 4.0", "A car at the dealer. Rigged and re-materialled for bongo.game", "sketchfab.com/3d-models/none-5cba208001c64e8ea164f89e4dde91e7" ),
			new( "Slater MK1 '93", "Daniel Zhabotinsky", "CC BY 4.0", "A car at the dealer. Rigged and re-materialled for bongo.game", "sketchfab.com/3d-models/none-8b0db2a59de243dab175090e3c9c98a7" ),
			new( "Duke '69", "Daniel Zhabotinsky", "CC BY 4.0", "A car at the dealer. Rigged and re-materialled for bongo.game", "sketchfab.com/3d-models/none-46fed79f600c4fc69e060991f9e3e4f9" ),
			new( "Kiri '94 Racemod", "Daniel Zhabotinsky", "CC BY 4.0", "A car at the dealer. Rigged and re-materialled for bongo.game", "sketchfab.com/3d-models/none-64d5d6f074a84717ac6d764f35c95285" ),
			new( "JDM Sport '99", "Daniel Zhabotinsky", "CC BY 4.0", "A car at the dealer. Rigged and re-materialled for bongo.game", "sketchfab.com/3d-models/none-6dd4ae19c454414d9eed2bc524515d78" ),
			new( "Radio", "frogpond", "sbox.game package, licence unconfirmed", "Radios", "sbox.game/frogpond/radio" ),
			new( "Flat screen TV (stand and wall)", "Baik", "sbox.game package, licence unconfirmed", "Flat screen TVs", "sbox.game/baik/flatscreen_tv" ),
			new( "Weed pots (empty, small, medium, big)", "KeepItDev", "sbox.game package, licence unconfirmed", "Weed growing", "sbox.game/keepitdev/weedsmall" ),
			new( "Beaker", "polyrats", "sbox.game package, licence unconfirmed", "The meth lab's beaker", "sbox.game/polyrats/untitled_6" ),
			new( "Burger", "gex", "sbox.game package, licence unconfirmed", "Burgers", "sbox.game/gex/burger" ),
			new( "Taco", "giosassets", "sbox.game package, licence unconfirmed", "Tacos", "sbox.game/giosassets/taco" ),
			new( "French fries", "Small Box Studio", "sbox.game package, licence unconfirmed", "Fries", "sbox.game/smallboxstudio/frenchfries02" ),
			new( "Police Baton", "3dmodelscc0 (Free CC0 Melee Weapons Pack), uploaded by titanovsky", "CC0", "The police arrest baton", "sbox.game/titanovsky/policebaton" ),
		] ),

		new( "Sounds and music",
		[
			new( "Elevator button and doors", "exorealms", "sbox.game package, licence unconfirmed", "Elevators", "sbox.game/exorealms" ),
			new( "Ribbon chime", "minibox", "sbox.game package, licence unconfirmed", "The elevator arrival chime", "sbox.game/minibox/mw_sound_ribbon" ),
			new( "Male coughs (13 takes)", "Nox Sound Design, via Open Sound", "CC0", "The Hobo's coughing fit", "sbox.game/opensound" ),
			new( "Garage door open and close", "freesoundjon01", "CC0", "Garage doors", "freesound.org/s/202666" ),
			new( "Elevator; ambience", "TylerAM", "CC0", "The elevator motor hum", "freesound.org/s/389661" ),
			new( "Car Lock", "hz37", "CC0", "Car lock and unlock chirps", "freesound.org/s/396448" ),
			new( "Metal barrier opening, power window raised", "BigSoundBank", "CC0", "Sliding gates and parking barriers", "bigsoundbank.com" ),
			new( "Door lock sounds", "From DarkRP for s&box (recording's origin not stated)", "licence unconfirmed", "Locking and unlocking doors", "github.com/sousou63/DarkRP" ),
			new( "Radio stations: SomaFM Groove Salad, Secret Agent and Lush", "SomaFM", "Streamed live, not included in the game", "The default radio stations", "somafm.com" ),
			new( "Radio station: REYFM Lofi", "REYFM", "Streamed live, not included in the game", "The default radio stations", "reyfm.de" ),
			new( "Radio station: Smooth Chill", "Global", "Streamed live, not included in the game", "The default radio stations", "smoothradio.com" ),
			new( "Sirens, alarms, food, Hobo, medkit, meth lab and turf sounds", "bongo.game", "Our own (synthesised)", "Throughout the game", "" ),
		] ),

		new( "Fonts",
		[
			new( "Poppins", "Indian Type Foundry", "SIL Open Font License 1.1", "The menus and HUD (ships with s&box)", "fonts.google.com/specimen/Poppins" ),
			new( "Inter", "Rasmus Andersson", "SIL Open Font License 1.1", "Sandbox's menus (ships with s&box)", "rsms.me/inter" ),
			new( "Material Symbols", "Google", "Apache 2.0", "Icons (ships with s&box)", "fonts.google.com/icons" ),
			new( "Inconsolata", "Raph Levien", "SIL Open Font License 1.1", "HUD numbers and text screens (ships with Sandbox)", "levien.com/type/myfonts/inconsolata.html" ),
			new( "AT01", "GrapeSoda (author unconfirmed)", "licence unconfirmed", "The pixel font on the toolgun screen and text screens (ships with Sandbox)", "grapesoda.itch.io" ),
		] ),

		new( "Services",
		[
			new( "Radio Browser", "The Radio Browser community", "Free public directory, data licence unconfirmed", "The radio's station search", "radio-browser.info" ),
			new( "sbox.game", "Facepunch Studios", "s&box platform terms", "Hosts the game and the cloud models and sounds above", "sbox.game" ),
			new( "YouTube, Twitch, Kick and other media sites", "Their owners", "Played from the site, not included in the game", "Links players put on TVs and radios", "" ),
			new( "Half-Life 2 content", "Valve", "Only for players who own Half-Life 2", "Sandbox's spawn menu shows it through s&box's mount system; nothing is shipped", "store.steampowered.com/app/220" ),
		] ),
	];
}
