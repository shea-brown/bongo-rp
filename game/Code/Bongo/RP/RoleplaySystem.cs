using Bongo.RP.UI;
using Sandbox.UI;

/// <summary>
/// bongo.game: wires the roleplay layer into Sandbox without touching Facepunch's files. On the host
/// it loads and saves players, pays salaries, hands out job items and clothes, changes jobs and runs
/// the RP chat commands; on every client it creates the RP HUD and menu. Ported from sousou63/DarkRP
/// (MIT), where the same hooks were edits to GameManager, PlayerLoadout and Chat.
/// </summary>
public sealed class RoleplaySystem : GameObjectSystem<RoleplaySystem>, ISceneStartup, Global.IConnectionEvents, Global.IPlayerEvents, IChatEvent
{
	/// <summary>Everyone carries keys, for the doors they own.</summary>
	public const string KeysPrefab = "bongo/rp/weapons/keys.prefab";
	const string FistsPrefab = "weapons/fists/fists.prefab";

	[Title( "Starting Money" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 0 ), Range( 0, 100000 ), Step( 100 )]
	[ConVar( "bongo.rp.startmoney", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Money a player starts with the first time they join." )]
	public static int StartingMoney { get; set; } = 2500;

	[Title( "Salary Interval" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 1 ), Range( 0, 1800 ), Step( 10 )]
	[ConVar( "bongo.rp.salary_interval", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds between salary payments. 0 turns salaries off." )]
	public static float SalaryInterval { get; set; } = 240f;

	RealTimeSince _sinceSalary;

	public RoleplaySystem( Scene scene ) : base( scene )
	{
		Listen( Stage.StartUpdate, 10, Tick, "RoleplaySystem.Tick" );
	}

	void ISceneStartup.OnHostInitialize()
	{
		_sinceSalary = 0;
	}

	void ISceneStartup.OnClientInitialize()
	{
		if ( Application.IsDedicatedServer )
			return;

		// The hold-C wheel in its own screen panel above Sandbox's HUD (z 100): while C is held, Sandbox's context menu
		// (ContextMenuHost, a full-screen panel in the HUD) takes every left click for physgun drags, so at the same
		// z the wheel never got a click (2026-12-14: "c menu clicking still not working"). The wheel's root
		// ignores the mouse; only the open ring and the amount box catch it, so the rest still reaches Sandbox's menu.
		var wheelUi = Scene.CreateObject();
		wheelUi.Name = "Bongo Wheel UI";
		wheelUi.NetworkMode = NetworkMode.Never;
		wheelUi.Components.Create<ScreenPanel>().ZIndex = 150;
		wheelUi.Components.Create<RpContextWheel>();

		// Our own screen panel, so this works whether or not Sandbox's system scene has loaded yet.
		var ui = Scene.CreateObject();
		ui.Name = "Bongo RP UI";
		ui.NetworkMode = NetworkMode.Never;
		ui.Components.Create<ScreenPanel>();
		ui.Components.Create<RpHud>();
		ui.Components.Create<RpMenu>();
		ui.Components.Create<JoinCover>();
		ui.Components.Create<RpHudVisibility>();
		ui.Components.Create<RpWeaponHud>();
		ui.Components.Create<Bongo.Vehicles.VehicleHud>();
		ui.Components.Create<Bongo.Vehicles.FuelPumpHud>(); // the pump display while you hold a nozzle (FuelNozzle)
		ui.Components.Create<RpUseHint>();
		ui.Components.Create<RpScoreboard>();
		ui.Components.Create<Bongo.Vehicles.EmergencyLightMenu>();
		ui.Components.Create<RpInventoryScreen>();
		ui.Components.Create<RpScreenFade>();
		ui.Components.Create<AtmPanel>();
		// Food/ (docs/jobs-cook-and-shops.md): shops, the cook panel, the eating bar and orders
		ui.Components.Create<ShopPanel>();
		ui.Components.Create<CookPanel>();
		ui.Components.Create<FoodHud>();
		ui.Components.Create<MethLabHud>(); // Drugs/ (docs/crime-launch-plan.md, "Built: C"): the meth lab heat gauge
		ui.Components.Create<RobberyHud>(); // Crime/ (docs/jobs-crime-and-trade.md, "Built: robbery rework"): your own robbery's progress
		ui.Components.Create<ShelfPanel>(); // Trade/ (docs/crime-launch-plan.md, "Built: E"): a merchant shelf's panel
		ui.Components.Create<PrinterPanel>(); // Economy/ (docs/jobs-crime-and-trade.md, "Built: printer upgrades and racks"): a printer or rack panel
		ui.Components.Create<RpPhone>(); // Phone/ (docs/inventory-and-phone.md): the phone, payphones and their toasts
		ui.Components.Create<RpNamePrompt>(); // Onboarding/: the first-join RP name screen
	}

	void Global.IConnectionEvents.OnPlayerJoined( PlayerData playerData )
	{
		if ( !Networking.IsHost ) return;

		playerData.LoadRoleplayData();
		playerData.SetJob( JobDefinition.GetDefault() );
		playerData.SetNextPayday( NextPayday );
		JobVoteManager.Ensure( Scene );
	}

	void Global.IConnectionEvents.OnPlayerLeft( PlayerData playerData )
	{
		if ( !Networking.IsHost ) return;

		playerData.SaveRoleplayData();
		RoleplayDoor.ReleaseOwnedBy( playerData.Network.Owner );
	}

	/// <summary>Host, before the starter weapons: everyone gets keys, and the job adds its own gear.</summary>
	void Global.IPlayerEvents.OnPlayerLoadout( PlayerLoadoutEvent e )
	{
		if ( !Networking.IsHost || e.Cancelled ) return;

		e.Items ??= new();

		// before the items go in: room for the roleplay slot (7), or keys fall back into slot 6
		if ( e.Player?.GetComponent<PlayerInventory>() is { } inventory && inventory.MaxSlots < RpInventorySlots.Slots )
			inventory.MaxSlots = RpInventorySlots.Slots;

		AddPrefab( e.Items, KeysPrefab );
		AddPrefab( e.Items, FistsPrefab ); // 2026-12-13: "there's no fist swep? we def need that"

		// Sandbox's player prefab starts everyone with a USP; only jobs that list it keep it (the police). Everyone else
		// buys guns from the gun dealer (2026-12-14: "Only people that should spawn with a gun by default really
		// are the cops. Everybody else has to go through the gun dealer.")
		if ( !JobStartsWith( e.Player?.CurrentJob, StarterPistolPrefab ) && GameObject.GetPrefab( StarterPistolPrefab ) is { } pistol )
			e.Items.Remove( pistol );

		foreach ( var path in e.Player?.CurrentJob?.StartingItems ?? [] )
			AddPrefab( e.Items, path );
	}

	/// <summary>The pistol Sandbox's player prefab hands everyone; kept only by jobs whose StartingItems list it.</summary>
	public const string StarterPistolPrefab = "weapons/usp/usp.prefab";

	public static bool JobStartsWith( JobDefinition job, string prefab ) =>
		job?.StartingItems is { } items && items.Any( x => string.Equals( x, prefab, StringComparison.OrdinalIgnoreCase ) );

	static void AddPrefab( List<GameObject> items, string path )
	{
		if ( string.IsNullOrWhiteSpace( path ) ) return;

		var prefab = GameObject.GetPrefab( path );
		if ( prefab is null )
		{
			Log.Warning( $"[RP] Loadout prefab not found: {path}" );
			return;
		}

		if ( !items.Contains( prefab ) )
			items.Add( prefab );
	}

	void Global.IPlayerEvents.OnPlayerSpawned( Player player )
	{
		if ( !Networking.IsHost ) return;
		_ = DressAfterSpawnAsync( player );
		JobSupplies.Give( player.PlayerData );
	}

	static async Task DressAfterSpawnAsync( Player player )
	{
		// let the body's own dresser finish with the owner's avatar first
		await GameTask.DelaySeconds( 0.5f );
		if ( player.IsValid() )
			await player.ApplyJobClothingAsync();
	}

	/// <summary>Host side of chat: the RP slash commands. Runs before the message is relayed, so a handled one never shows.</summary>
	void IChatEvent.OnChatMessage( ChatMessageEvent e )
	{
		if ( !Networking.IsHost || e is null || e.Suppress || e.Sender is null )
			return;

		if ( RpChatCommands.TryHandle( e.Sender, e.Message ) )
			e.Suppress = true;
	}

	void Tick()
	{
		if ( !Networking.IsHost ) return;

		var interval = SalaryInterval;
		if ( interval <= 0 || _sinceSalary < interval )
			return;

		_sinceSalary = 0;
		PaySalaries();
	}

	/// <summary>Host: the time of the next salary, for PlayerData.NextPaydayTime (the HUD's payday bar).</summary>
	float NextPayday => SalaryInterval <= 0 ? 0f : Time.Now + MathF.Max( 0f, SalaryInterval - _sinceSalary );

	void PaySalaries()
	{
		var next = NextPayday;
		foreach ( var data in Scene.GetAll<PlayerData>() )
		{
			if ( !data.IsValid() || data.Network.Owner is null )
				continue;

			data.SetNextPayday( next );

			// no salary while serving a jail sentence (Law/)
			if ( data.IsJailed )
				continue;

			var salary = data.CurrentJob?.Salary ?? 0;
			if ( salary <= 0 )
				continue;

			// Government/CitySystem: the mayor's salary tax goes to the city treasury
			var tax = CitySystem.TakeSalaryTax( salary );
			salary -= tax;
			if ( salary <= 0 )
				continue;

			// Bank/: a paycheck goes into the bank by default (bongo.rp.bank.salary_to_bank); whatever doesn't fit is cash
			var banked = BankSystem.SalaryToBank ? data.GiveBank( salary ) : 0;
			if ( banked < salary )
				data.GiveMoney( salary - banked );

			var where = banked >= salary ? " to your bank" : "";
			var taxed = tax > 0 ? $" ({MoneyFormatter.Format( tax )} city tax)" : "";
			Notices.SendNotice( data.Network.Owner, "payments", Color.Green, $"Salary: +{MoneyFormatter.Format( salary )}{where}{taxed}", 3 );
		}
	}

	/// <summary>
	/// Host: a player asks for a job. Checks room, the change cooldown and the vote; with <paramref name="force"/>
	/// (admin commands) it skips all three. Returns false with a reason to show them, or an empty reason when a vote
	/// was started instead.
	/// </summary>
	public static bool TryChangeJob( PlayerData data, JobDefinition definition, bool force, out string reason )
	{
		reason = null;

		if ( !Networking.IsHost || !data.IsValid() || definition is null )
		{
			reason = "Invalid job selection.";
			return false;
		}

		if ( string.Equals( data.JobDefinitionPath, definition.ResourcePath, StringComparison.OrdinalIgnoreCase ) )
		{
			reason = $"You are already {definition.Title}.";
			return false;
		}

		if ( !force )
		{
			// Medical/DownedSystem: no swapping jobs (and gear) while down
			if ( data.Player?.IsDowned == true )
			{
				reason = "You can't change jobs while you're down.";
				return false;
			}

			if ( !JobManager.CanJoin( data, definition, out reason ) )
				return false;

			if ( data.TimeSinceJobChange < JobManager.JobChangeCooldownSeconds )
			{
				var remaining = JobManager.JobChangeCooldownSeconds - data.TimeSinceJobChange;
				reason = $"Wait {JobManager.FormatCooldown( remaining )} before changing jobs again.";
				return false;
			}

			if ( definition.RequiresVote )
			{
				var manager = JobVoteManager.Ensure( Game.ActiveScene );
				string voteReason = null;
				if ( manager is null || !manager.TryStartVote( data, definition, out voteReason ) )
				{
					reason = voteReason ?? "Unable to start a job vote.";
					return false;
				}

				data.TimeSinceJobChange = 0;
				if ( data.Network.Owner is not null )
					Notices.SendNotice( data.Network.Owner, "how_to_vote", Color.Cyan, $"Vote started for {definition.Title}.", 3 );

				reason = null;
				return false;
			}
		}

		ApplyJob( data, definition, true );
		return true;
	}

	/// <summary>Host: gives the job, its weapons and its clothes, no questions asked.</summary>
	public static void ApplyJob( PlayerData data, JobDefinition definition, bool notify )
	{
		if ( !Networking.IsHost || !data.IsValid() || definition is null )
			return;

		var previous = data.CurrentJob;
		data.SetJob( definition );
		data.TimeSinceJobChange = 0;

		var player = data.Player;
		if ( player.IsValid() )
		{
			player.ApplyJobItems( previous, definition );
			_ = player.ApplyJobClothingAsync();
		}

		JobSupplies.Give( data );

		if ( notify && data.Network.Owner is not null )
			Notices.SendNotice( data.Network.Owner, "badge", Color.Green, $"You are now {definition.Title}.", 3 );
	}
}
