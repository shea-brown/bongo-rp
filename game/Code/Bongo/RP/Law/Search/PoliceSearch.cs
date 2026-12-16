using Bongo.RP.UI;
using Sandbox.UI;

/// <summary>
/// bongo.game: police search (docs/crime-launch-plan.md, slice D, "Built: D"). 2026-12-13: "a search tool on a
/// person shows their weapons and whether they hold a license (and illegal items like drugs)".
///
/// An officer (Civil Protection or the Police Chief) searches someone two ways: holds attack with the search tool
/// (<see cref="SearchToolWeapon"/>, in their loadout) on a player in reach for <see cref="SearchSeconds"/>, or holds use
/// on a downed player who isn't wanted (<see cref="DownedSystem"/>; a wanted one is booked instead). The target is told
/// when it starts and when it's done. The officer gets a panel (<see cref="SearchPanel"/>): the target's weapons (hotbar
/// and pockets), whether they hold a gun license and for how long (<see cref="GunLicenseOffice"/>), and their
/// contraband: pocket items flagged contraband, illegal money printers they own, and whatever other systems add through
/// <see cref="SearchHooks"/> (drugs). Two buttons: seize the firearms they carry without a license, seize the
/// contraband. Seizing destroys it and, with <see cref="WantedOnSeize"/>, makes the target wanted if they weren't (the
/// arrest bounty then rewards the officer, so a seizure pays nothing itself). Government jobs need no license.
///
/// Host: every check (job, reach, the hold's timing, a search before a seizure). Every client: the panel.
/// </summary>
public sealed class PoliceSearch : GameObjectSystem<PoliceSearch>, ISceneStartup
{
	// ---- settings ----

	[Title( "Search Time" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 95 ), Range( 0.5f, 15 ), Step( 0.5f )]
	[ConVar( "bongo.rp.search.seconds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds an officer holds the search tool (or use, on a downed player) to search someone." )]
	public static float SearchSeconds { get; set; } = 3f;

	[Title( "Search Reach" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 96 ), Range( 60, 300 ), Step( 10 )]
	[ConVar( "bongo.rp.search.reach", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "How far the search tool reaches, from the officer's eyes." )]
	public static float Reach { get; set; } = 120f;

	[Title( "Search Cooldown" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 97 ), Range( 0, 600 ), Step( 5 )]
	[ConVar( "bongo.rp.search.cooldown", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds before the same officer can search the same player again." )]
	public static float Cooldown { get; set; } = 15f;

	[Title( "Search Seize Window" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 98 ), Range( 10, 600 ), Step( 10 )]
	[ConVar( "bongo.rp.search.seize_window", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds after a search that the officer can still seize what it found." )]
	public static float SeizeWindow { get; set; } = 120f;

	[Title( "Wanted On Seizure" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 99 )]
	[ConVar( "bongo.rp.search.wanted_on_seize", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seizing an unlicensed gun or contraband makes its owner wanted, if they weren't already." )]
	public static bool WantedOnSeize { get; set; } = true;

	/// <summary>Host slack over the client's reach (lag, body size).</summary>
	const float HostSlack = 100f;

	/// <summary>How far the officer may have walked from the target when pressing a seize button.</summary>
	static float SeizeReach => Reach + 180f;

	public const string Icon = "content_paste_search";

	// ---- host state ----

	sealed class Frisk
	{
		public Guid Target;
		public RealTimeSince Since;
	}

	/// <summary>Host: a frisk in progress per officer (PlayerData id).</summary>
	readonly Dictionary<Guid, Frisk> _frisks = new();

	/// <summary>Host: the last completed search per officer: who, and when (seizures need one).</summary>
	readonly Dictionary<Guid, Frisk> _searches = new();

	/// <summary>Host: last search per officer and target, for the cooldown.</summary>
	readonly Dictionary<(Guid Officer, Guid Target), RealTimeSince> _recent = new();

	public PoliceSearch( Scene scene ) : base( scene )
	{
	}

	void ISceneStartup.OnClientInitialize()
	{
		if ( Application.IsDedicatedServer ) return;

		var ui = Scene.CreateObject();
		ui.Name = "Bongo Police Search UI";
		ui.NetworkMode = NetworkMode.Never;
		ui.Components.Create<ScreenPanel>();
		ui.Components.Create<SearchPanel>();
	}

	// ---- rules, every peer ----

	/// <summary>Who may search: Civil Protection and the Police Chief (the Mayor is Government but not an officer).</summary>
	public static bool CanSearch( PlayerData data ) => CitySystem.IsOfficer( data );

	/// <summary>A weapon that needs a license: a gun, a launcher or a grenade.</summary>
	public static bool IsFirearm( BaseCombatWeapon weapon ) => weapon is BaseBulletWeapon || weapon is RpgWeapon || weapon is HandGrenadeWeapon;

	static readonly Dictionary<string, bool> FirearmPrefabs = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>Whether a weapon prefab (a pocket item id) is a firearm, read from the prefab once.</summary>
	public static bool IsFirearm( string prefabPath )
	{
		if ( string.IsNullOrWhiteSpace( prefabPath ) || !prefabPath.EndsWith( ".prefab", StringComparison.OrdinalIgnoreCase ) ) return false;
		if ( FirearmPrefabs.TryGetValue( prefabPath, out var known ) ) return known;

		var firearm = false;
		try
		{
			firearm = IsFirearm( GameObject.GetPrefab( prefabPath )?.GetComponent<BaseCombatWeapon>( true ) );
		}
		catch
		{
			// a prefab missing on this build: not a known firearm
		}

		FirearmPrefabs[prefabPath] = firearm;
		return firearm;
	}

	/// <summary>Hotbar things that aren't worth listing: keys, fists, the Sandbox tools, the officer's own kit.</summary>
	static bool IsListed( BaseCombatWeapon weapon ) =>
		weapon.IsValid() && weapon is not KeysWeapon && weapon is not FistsWeapon && weapon is not ScreenWeapon
		&& weapon is not CameraWeapon && weapon is not SearchToolWeapon;

	static void Tell( PlayerData data, string icon, Color color, string text, float seconds = 4f )
	{
		if ( data.IsValid() && data.Network.Owner is not null )
			Notices.SendNotice( data.Network.Owner, icon, color, text, seconds );
	}

	// ---- host: the frisk with the search tool ----

	string FriskBlocker( PlayerData officer, Player target )
	{
		var body = officer.IsValid() ? officer.Player : null;
		if ( !CanSearch( officer ) ) return "Only police can search people.";
		if ( !body.IsValid() || body.Health <= 0 || body.IsDowned ) return "You need to be up for that.";
		if ( !target.IsValid() || target == body || target.Health <= 0 || !target.PlayerData.IsValid() ) return "Nobody to search.";
		if ( body.WorldPosition.Distance( target.WorldPosition ) > Reach + HostSlack ) return "Get closer.";
		return null;
	}

	/// <summary>Host, from the search tool: <paramref name="officer"/> started frisking <paramref name="target"/>.</summary>
	internal void BeginFrisk( PlayerData officer, Player target )
	{
		if ( !Networking.IsHost ) return;

		var blocker = FriskBlocker( officer, target );
		if ( blocker is not null )
		{
			Tell( officer, "block", Color.Orange, blocker, 3f );
			return;
		}

		var data = target.PlayerData;
		if ( _recent.TryGetValue( (officer.GameObject.Id, data.GameObject.Id), out var since ) && since < Cooldown )
		{
			Tell( officer, "schedule", Color.Yellow, $"You searched {data.DisplayName} a moment ago. Again in {MathF.Ceiling( Cooldown - since ):0} s.", 3f );
			return;
		}

		_frisks[officer.GameObject.Id] = new Frisk { Target = data.GameObject.Id, Since = 0 };
		Tell( data, Icon, Color.Yellow, $"{officer.DisplayName} is searching you.", 3f );
	}

	/// <summary>Host, from the search tool: the frisk ran its time on the officer's screen.</summary>
	internal void FinishFrisk( PlayerData officer, Player target )
	{
		if ( !Networking.IsHost || !officer.IsValid() ) return;

		if ( !_frisks.Remove( officer.GameObject.Id, out var frisk ) || !target.IsValid() || target.PlayerData?.GameObject.Id != frisk.Target )
			return;

		// the host saw it start; allow a little for the trip back from the client
		if ( frisk.Since < SearchSeconds - 0.4f )
			return;

		var blocker = FriskBlocker( officer, target );
		if ( blocker is not null )
		{
			Tell( officer, "block", Color.Orange, blocker, 3f );
			return;
		}

		Run( officer, target.PlayerData );
	}

	/// <summary>Host, from the search tool: let go early, or looked away.</summary>
	internal void CancelFrisk( PlayerData officer )
	{
		if ( officer.IsValid() ) _frisks.Remove( officer.GameObject.Id );
	}

	// ---- host: the search itself ----

	/// <summary>
	/// Host: <paramref name="officer"/> has searched <paramref name="target"/> (the tool's frisk or the downed hold ran its
	/// time, or an admin's /searchtest). Sends the officer the report and tells the target.
	/// </summary>
	public void Run( PlayerData officer, PlayerData target )
	{
		if ( !Networking.IsHost || !officer.IsValid() || !target.IsValid() ) return;

		var report = BuildReport( target );
		_searches[officer.GameObject.Id] = new Frisk { Target = target.GameObject.Id, Since = 0 };
		_recent[(officer.GameObject.Id, target.GameObject.Id)] = 0;

		officer.SendSearchReport( report );

		if ( target != officer )
			Tell( target, Icon, Color.Yellow, $"You were searched by {officer.DisplayName}.", 5f );

		Log.Info( $"[Law] {officer.SteamId} {officer.DisplayName} searched {target.SteamId} {target.DisplayName}: "
			+ $"{report.Weapons.Count} weapons ({report.IllegalWeaponCount} unlicensed), license {(report.Licensed ? "valid" : "none")}, "
			+ $"contraband [{string.Join( ", ", report.Contraband.Select( x => $"{x.Count}x {x.Title} ({x.Source})" ) )}]" );
	}

	/// <summary>Host: what <paramref name="target"/> carries, as the officer will see it.</summary>
	public static SearchReport BuildReport( PlayerData target )
	{
		var report = new SearchReport
		{
			TargetId = target.GameObject.Id,
			TargetName = target.DisplayName,
			TargetJob = target.JobTitle,
			TargetWanted = target.IsWanted,
			LicenseRequired = !GunLicenseOffice.IsExempt( target ),
			Licensed = target.HasGunLicense,
			LicenseSecondsLeft = target.GunLicenseSecondsLeft,
			MadeAt = Time.Now,
		};

		var carryLegal = !report.LicenseRequired || report.Licensed;

		// the hotbar
		var body = target.Player;
		var inventory = body.IsValid() ? body.GetComponent<PlayerInventory>() : null;
		if ( inventory.IsValid() )
		{
			foreach ( var weapon in inventory.Weapons )
			{
				if ( !IsListed( weapon ) ) continue;

				var firearm = IsFirearm( weapon );
				var issued = InventoryRules.IsStock( body, weapon );
				report.Weapons.Add( new SearchWeaponLine
				{
					Title = ItemCatalog.NameOf( weapon ),
					Where = weapon == inventory.ActiveWeapon ? "In hand" : "Hotbar",
					Firearm = firearm,
					Issued = issued,
					Illegal = firearm && !issued && !carryLegal,
				} );
			}
		}

		// the pockets: weapons, and items flagged contraband (stolen goods)
		var pocketContraband = new Dictionary<string, SearchFinding>( StringComparer.OrdinalIgnoreCase );
		foreach ( var pocket in target.PocketsForSearch() )
		{
			if ( ItemCatalog.IsWeapon( pocket.Id ) )
			{
				var firearm = IsFirearm( pocket.Id );
				report.Weapons.Add( new SearchWeaponLine
				{
					Title = ItemCatalog.TitleOf( pocket.Id ),
					Where = "Pockets",
					Firearm = firearm,
					Illegal = firearm && !carryLegal,
				} );
				continue;
			}

			if ( !pocket.Contraband ) continue;

			if ( pocketContraband.TryGetValue( pocket.Id, out var known ) )
				known.Count += Math.Max( 1, pocket.Count );
			else
				pocketContraband[pocket.Id] = new SearchFinding { Key = pocket.Id, Title = ItemCatalog.TitleOf( pocket.Id ), Count = Math.Max( 1, pocket.Count ), Source = "pockets" };
		}

		// other systems (drugs): their line wins over a flagged pocket item with the same key
		var hooked = SearchHooks.FindAll( target );
		foreach ( var finding in hooked )
			if ( !string.IsNullOrWhiteSpace( finding.Key ) ) pocketContraband.Remove( finding.Key );

		report.Contraband.AddRange( pocketContraband.Values );
		report.Contraband.AddRange( hooked );

		// printers they own, while printers are illegal: found here, seized where they stand
		var owner = target.Network.Owner;
		var printers = owner is null || CrimeSystem.PrintersLegal || LawSystem.IsPolice( target ) ? 0 : MoneyPrinter.CountOwned( owner );
		if ( printers > 0 )
		{
			report.Contraband.Add( new SearchFinding
			{
				Key = "printers",
				Title = printers == 1 ? "Money printer (owns one)" : $"Money printers (owns {printers})",
				Count = printers,
				Note = "Not on them: find it and hold use on it to seize it.",
				Seizable = false,
				Source = "printers",
			} );
		}

		report.Weapons = report.Weapons
			.OrderByDescending( x => x.Illegal )
			.ThenByDescending( x => x.Firearm )
			.ThenBy( x => x.Title )
			.ToList();

		return report;
	}

	// ---- host: seizing ----

	public enum SeizeKind
	{
		Weapons = 0,
		Contraband = 1,
	}

	/// <summary>Host, from the panel's buttons: <paramref name="officer"/> seizes from the player they last searched.</summary>
	internal void Seize( PlayerData officer, PlayerData target, SeizeKind kind )
	{
		if ( !Networking.IsHost || !officer.IsValid() || !target.IsValid() ) return;

		string reason = null;
		var officerBody = officer.Player;
		var targetBody = target.Player;
		var testingSelf = officer == target;

		if ( !CanSearch( officer ) && !testingSelf ) reason = "Only police can seize.";
		else if ( !_searches.TryGetValue( officer.GameObject.Id, out var search ) || search.Target != target.GameObject.Id || search.Since > SeizeWindow )
			reason = $"Search {target.DisplayName} first.";
		else if ( !officerBody.IsValid() || officerBody.Health <= 0 || officerBody.IsDowned ) reason = "You need to be up for that.";
		else if ( !testingSelf && (!targetBody.IsValid() || officerBody.WorldPosition.Distance( targetBody.WorldPosition ) > SeizeReach) )
			reason = $"{target.DisplayName} is too far away.";

		if ( reason is not null )
		{
			Tell( officer, "block", Color.Orange, reason, 3f );
			return;
		}

		var before = BuildReport( target );
		int taken;
		string crime;
		string what;

		if ( kind == SeizeKind.Weapons )
		{
			taken = SeizeWeapons( target, before );
			crime = "Unlicensed firearm";
			what = taken == 1 ? "1 unlicensed gun" : $"{taken} unlicensed guns";
		}
		else
		{
			taken = target.RemovePocketsCount( x => x.Contraband ) + SearchHooks.SeizeAll( target, officer );
			crime = before.Contraband.FirstOrDefault( x => x.Seizable && !string.IsNullOrWhiteSpace( x.Crime ) )?.Crime ?? "Carrying contraband";
			what = taken == 1 ? "1 item of contraband" : $"{taken} items of contraband";
		}

		string outcome;
		if ( taken <= 0 )
		{
			outcome = kind == SeizeKind.Weapons ? "No unlicensed guns to seize." : "No contraband to seize.";
		}
		else
		{
			outcome = $"Seized {what}.";

			if ( WantedOnSeize && !testingSelf && !target.IsWanted && !LawSystem.IsPolice( target ) && target.SetWanted( crime, officer ) )
				outcome += $" {target.DisplayName} is now wanted.";

			Tell( target, Icon, Color.Red, $"{officer.DisplayName} seized {what} from you.", 5f );
			Log.Info( $"[Law] {officer.SteamId} {officer.DisplayName} seized {what} from {target.SteamId} {target.DisplayName}." );
		}

		var after = BuildReport( target );
		after.Outcome = outcome;
		officer.SendSearchReport( after );
	}

	/// <summary>Host: takes away every firearm the report marked as carried without a license. Returns how many went.</summary>
	static int SeizeWeapons( PlayerData target, SearchReport report )
	{
		if ( report.IllegalWeaponCount == 0 ) return 0;

		var carryLegal = !report.LicenseRequired || report.Licensed;
		if ( carryLegal ) return 0;

		var taken = 0;
		var body = target.Player;
		var inventory = body.IsValid() ? body.GetComponent<PlayerInventory>() : null;
		if ( inventory.IsValid() )
		{
			foreach ( var weapon in inventory.Weapons.ToList() )
			{
				if ( !IsListed( weapon ) || !IsFirearm( weapon ) || InventoryRules.IsStock( body, weapon ) ) continue;

				// the engine removes and destroys it; the remove event can refuse, which leaves it on the hotbar
				inventory.Remove( weapon );
				if ( !inventory.Weapons.Contains( weapon ) ) taken++;
			}
		}

		taken += target.RemovePocketsCount( x => ItemCatalog.IsWeapon( x.Id ) && IsFirearm( x.Id ) );
		return taken;
	}
}
