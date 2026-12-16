using Bongo.RP.UI;
using Sandbox.UI;

/// <summary>
/// bongo.game: the law loop (docs/rp-gameplay-design.md, "Law: wanted, arrest, jail"). A player is made
/// wanted (by /wanted from a Government job, or by any loop calling PlayerData.SetWanted), police hit
/// them with the arrest baton, they serve their time in a cell on the map, and the officer is paid.
/// Wanted expires on its own, so the loop works with no police online.
///
/// Host: expires wanted, releases prisoners, puts a jailed player's respawn in a cell, and keeps
/// weapons and the spawn menu away from them. Every client: creates the law HUD (LawHud).
/// Cells come from the map's DoorRules (JailCells).
/// </summary>
public sealed class LawSystem : GameObjectSystem<LawSystem>, ISceneStartup, Global.IPlayerEvents, Global.ISpawnEvents
{
	public const int MaxReasonLength = 80;

	/// <summary>How far from a cell point a prisoner still counts as in that cell, when picking the emptiest one.</summary>
	const float CellRadius = 96f;

	[Title( "Wanted Time" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 10 ), Range( 30, 1800 ), Step( 10 )]
	[ConVar( "bongo.rp.wanted_time", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds a player stays wanted before it expires on its own." )]
	public static float WantedTime { get; set; } = 300f;

	[Title( "Jail Time" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 11 ), Range( 10, 1200 ), Step( 10 )]
	[ConVar( "bongo.rp.jail_time", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds an arrested player spends in jail." )]
	public static float JailTime { get; set; } = 120f;

	[Title( "Arrest Bounty" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 12 ), Range( 0, 10000 ), Step( 10 )]
	[ConVar( "bongo.rp.arrest_bounty", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Money the officer gets for arresting a wanted player." )]
	public static int ArrestBounty { get; set; } = 150;

	[Title( "Crew Exempt From Law" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 13 )]
	[ConVar( "bongo.rp.crew_exempt", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Admins can't be made wanted or arrested." )]
	public static bool CrewExempt { get; set; } = false;

	RealTimeSince _sinceCheck;
	int _nextCell;

	public LawSystem( Scene scene ) : base( scene )
	{
		Listen( Stage.StartUpdate, 11, Tick, "LawSystem.Tick" );
	}

	void ISceneStartup.OnClientInitialize()
	{
		if ( Application.IsDedicatedServer )
			return;

		// Its own screen panel, like RoleplaySystem's, so nothing in RoleplaySystem has to change.
		var ui = Scene.CreateObject();
		ui.Name = "Bongo Law UI";
		ui.NetworkMode = NetworkMode.Never;
		ui.Components.Create<ScreenPanel>();
		ui.Components.Create<LawHud>();
	}

	/// <summary>Police for the law loop: any Government job (Civil Protection, Police Chief, Mayor).</summary>
	public static bool IsPolice( PlayerData data ) => data.IsValid() && data.CurrentJob?.IsGovernment == true;

	/// <summary>With <see cref="CrewExempt"/> on, admins are outside the law.</summary>
	public static bool IsExempt( PlayerData data )
	{
		if ( !CrewExempt || !data.IsValid() || data.Network.Owner is null )
			return false;

		return Permissions.Has( data.Network.Owner, Permissions.Admin );
	}

	static IEnumerable<PlayerData> Online => PlayerData.All.Where( x => x.IsValid() && x.Network.Owner is not null );

	void Tick()
	{
		if ( !Networking.IsHost || _sinceCheck < 0.25f )
			return;

		_sinceCheck = 0;

		foreach ( var data in Scene.GetAll<PlayerData>().ToList() )
		{
			if ( !data.IsValid() )
				continue;

			if ( data.IsWanted && data.WantedSecondsLeft <= 0f )
				data.ClearWanted();

			if ( data.IsJailed && data.JailSecondsLeft <= 0f )
				Release( data, null );
		}
	}

	/// <summary>
	/// Host, from the arrest baton: <paramref name="officer"/> hit <paramref name="target"/>. A wanted
	/// target goes to jail and the officer gets the bounty; anyone else just gets a message, so a baton
	/// is no use for griefing.
	/// </summary>
	public static bool TryArrest( Player officer, Player target )
	{
		if ( !Networking.IsHost || !officer.IsValid() || !target.IsValid() || officer == target )
			return false;

		var officerData = officer.PlayerData;
		var data = target.PlayerData;
		if ( !officerData.IsValid() || !data.IsValid() )
			return false;

		var officerConnection = officerData.Network.Owner;

		if ( !IsPolice( officerData ) )
		{
			Notices.SendNotice( officerConnection, "block", Color.Red, "Only police can arrest.", 3 );
			return false;
		}

		if ( data.IsJailed )
		{
			Notices.SendNotice( officerConnection, "info", Color.Yellow, $"{data.DisplayName} is already in jail.", 3 );
			return false;
		}

		// Government/CitySystem: caught breaking the lockdown or an ordinance is an arrest without a wanted
		string ordinanceOffence = null;
		if ( !data.IsWanted && !CitySystem.TryGetOrdinanceOffence( data, out ordinanceOffence ) )
		{
			Notices.SendNotice( officerConnection, "info", Color.Yellow, $"{data.DisplayName} isn't wanted. /wanted them first.", 3 );
			if ( data.Network.Owner is not null )
				Notices.SendNotice( data.Network.Owner, "local_police", Color.Yellow, $"{officerData.DisplayName} poked you with a baton.", 3 );
			return false;
		}

		if ( IsExempt( data ) )
		{
			Notices.SendNotice( officerConnection, "block", Color.Red, $"{data.DisplayName} is exempt from arrest.", 3 );
			return false;
		}

		var reason = data.IsWanted ? data.WantedReason : ordinanceOffence;
		Jail( data, data.IsWanted ? JailTime : CitySystem.OrdinanceJailTime, officerData );

		// no bounty for an ordinance arrest, or a gang ban would pay per gangster
		var bounty = ordinanceOffence is null ? ArrestBounty : 0;
		if ( bounty > 0 )
		{
			officerData.GiveMoney( bounty );
			Notices.SendNotice( officerConnection, "payments", Color.Green, $"Arrest bounty: +{MoneyFormatter.Format( bounty )}", 4 );
		}

		RpChatCommands.Broadcast( string.IsNullOrWhiteSpace( reason )
			? $"[Police] {data.DisplayName} was arrested by {officerData.DisplayName}."
			: $"[Police] {data.DisplayName} was arrested by {officerData.DisplayName} ({reason})." );

		return true;
	}

	/// <summary>
	/// Host: sends a player to jail for <paramref name="seconds"/>, clearing wanted, and respawns them in
	/// a cell without weapons. <paramref name="by"/> is the officer or admin, or null.
	/// </summary>
	public static void Jail( PlayerData data, float seconds, PlayerData by )
	{
		if ( !Networking.IsHost || !data.IsValid() )
			return;

		data.ClearWanted( notify: false );
		data.SetJailed( seconds );

		// Crime/Terror: jailed during their attack ends it (and pays the officer the terror bounty)
		TerrorSystem.Current?.OnJailed( data, by );

		// Drugs/Contraband.cs: drugs and stolen goods are taken on arrest (docs/inventory-and-phone.md, "Death, arrest, leaving")
		if ( Contraband.SeizeOnArrest )
			Contraband.Seize( data, by, "arrest" );

		var time = JobManager.FormatCooldown( seconds );
		if ( data.Network.Owner is not null )
			Notices.SendNotice( data.Network.Owner, "gavel", Color.Red, by.IsValid() ? $"Arrested by {by.DisplayName}: {time} in jail." : $"Jailed for {time}.", 5 );

		_ = MoveToJailAsync( data );
	}

	/// <summary>Host: ends a sentence early or on time and puts the player back on a spawn point with their gear.</summary>
	public static void Release( PlayerData data, PlayerData by )
	{
		if ( !Networking.IsHost || !data.IsValid() || !data.IsJailed )
			return;

		data.ClearJailed();

		var owner = data.Network.Owner;
		if ( owner is null )
			return;

		Notices.SendNotice( owner, "lock_open", Color.Green, by.IsValid() ? $"Released by {by.DisplayName}." : "You've served your time.", 4 );

		// A forced respawn skips OnPlayerRespawning, so they land on an ordinary spawn point, and the
		// fresh body gets the normal loadout (keys and job gear) back. Not GameManager.Respawn: it
		// destroys and spawns in one frame, the destroy lands next frame, and SpawnPlayer then refuses
		// because the old body is still there (2026-12-03: released players were left with no body).
		_ = RespawnFreeAsync( data );
	}

	/// <summary>Host: a fresh body on an ordinary spawn point, retrying until the old one is gone.</summary>
	static async Task RespawnFreeAsync( PlayerData data )
	{
		var manager = GameManager.Current;
		if ( manager is null || !data.IsValid() )
			return;

		var old = data.Player;
		if ( old.IsValid() )
			old.GameObject.Destroy();

		for ( var attempt = 0; attempt < 10; attempt++ )
		{
			if ( !data.IsValid() || data.IsJailed )
				return;

			// wait for the old body to be gone; a body that isn't the old one means someone else respawned them
			var current = data.Player;
			if ( current.IsValid() && current != old )
				return;

			if ( !current.IsValid() && manager.SpawnPlayer( data, force: true ).IsValid() )
				return;

			await GameTask.DelaySeconds( 0.1f );
		}

		Log.Warning( $"[Law] Couldn't respawn {data.DisplayName} after release." );
	}

	/// <summary>
	/// Host: swaps the live body for a new one in a cell. A respawn rather than a teleport because the
	/// owning client simulates its player's movement (so the host can't just set the position), and the
	/// new body comes without the weapons. A dead player is left alone: their respawn lands in jail.
	/// </summary>
	static async Task MoveToJailAsync( PlayerData data )
	{
		var player = data.Player;
		var manager = GameManager.Current;
		if ( !player.IsValid() || manager is null )
			return;

		player.GameObject.Destroy();

		// Destroy lands at the start of the next frame, and SpawnPlayer refuses while the old body is
		// still there, so try now and then a few times after.
		for ( var attempt = 0; attempt < 10; attempt++ )
		{
			if ( !data.IsValid() || !data.IsJailed )
				return;

			if ( manager.SpawnPlayer( data ).IsValid() )
				return;

			await GameTask.DelaySeconds( 0.1f );
		}

		Log.Warning( $"[Law] Couldn't respawn {data.DisplayName} in jail." );
	}

	/// <summary>Host: a free cell on this map, facing into the cell block. False when the map has no jail.</summary>
	bool TryGetCell( out Transform cell )
	{
		cell = default;

		var cells = DoorRules.ForScene( Scene )?.JailCells;
		if ( cells is null || cells.Count == 0 )
			return false;

		var prisoners = Online
			.Where( x => x.IsJailed )
			.Select( x => x.Player )
			.Where( x => x.IsValid() )
			.Select( x => x.WorldPosition )
			.ToList();

		var start = _nextCell++;
		var best = -1;
		var bestCount = int.MaxValue;
		for ( var i = 0; i < cells.Count; i++ )
		{
			var index = (start + i) % cells.Count;
			var count = prisoners.Count( x => x.Distance( cells[index] ) < CellRadius );
			if ( count < bestCount )
			{
				best = index;
				bestCount = count;
			}
		}

		var position = cells[best];
		var middle = cells.Aggregate( Vector3.Zero, ( sum, x ) => sum + x ) / cells.Count;
		var facing = (middle - position).WithZ( 0 );
		var rotation = facing.Length < 1f ? Rotation.Identity : Rotation.LookAt( facing.Normal, Vector3.Up );

		cell = new Transform( position, rotation );
		return true;
	}

	void Global.IPlayerEvents.OnPlayerRespawning( PlayerRespawnEvent e )
	{
		if ( !Networking.IsHost || e.Cancelled || !e.PlayerData.IsValid() || !e.PlayerData.IsJailed )
			return;

		if ( TryGetCell( out var cell ) )
			e.SpawnLocation = cell;
	}

	/// <summary>Jailed players spawn with nothing, keys included. RoleplaySystem skips a cancelled loadout.</summary>
	void Global.IPlayerEvents.OnPlayerLoadout( PlayerLoadoutEvent e )
	{
		if ( !Networking.IsHost || e.Player?.PlayerData?.IsJailed != true )
			return;

		e.Cancelled = true;
	}

	/// <summary>No picking up weapons in jail: covers a dropped gun, the spawn menu, a saved hotbar and a job change.</summary>
	void Global.IPlayerEvents.OnPlayerPickup( PlayerPickupEvent e )
	{
		if ( !Networking.IsHost || e.Cancelled || e.Player?.PlayerData?.IsJailed != true )
			return;

		e.Cancelled = true;
	}

	/// <summary>Holstering is fine; drawing anything isn't. Runs on the client too, so the hotbar agrees.</summary>
	void Global.IPlayerEvents.OnPlayerSwitchWeapon( PlayerSwitchWeaponEvent e )
	{
		if ( e.Cancelled || e.To is null || e.Player?.PlayerData?.IsJailed != true )
			return;

		e.Cancelled = true;
	}

	void Global.ISpawnEvents.OnSpawn( Global.ISpawnEvents.SpawnData e )
	{
		if ( !Networking.IsHost || e.Cancelled || e.Player is null )
			return;

		if ( PlayerData.For( e.Player )?.IsJailed != true )
			return;

		e.Cancelled = true;
		Notices.SendNotice( e.Player, "block", Color.Red, "You can't spawn things in jail.", 3 );
	}

	/// <summary>Host, from PlayerData.SetWanted: tells the player and the police.</summary>
	internal static void NotifyWanted( PlayerData data, PlayerData setBy, bool refreshed )
	{
		if ( !Networking.IsHost || !data.IsValid() )
			return;

		var by = setBy.IsValid() ? $" by {setBy.DisplayName}" : "";
		var time = JobManager.FormatCooldown( data.WantedDuration );

		if ( data.Network.Owner is not null )
			Notices.SendNotice( data.Network.Owner, "local_police", Color.Red, $"You are wanted{by}: {data.WantedReason} ({time})", 5 );

		foreach ( var police in Online.Where( IsPolice ) )
		{
			if ( police == data )
				continue;

			Notices.SendNotice( police.Network.Owner, "local_police", Color.Orange,
				refreshed ? $"{data.DisplayName} is still wanted{by}: {data.WantedReason}" : $"{data.DisplayName} is wanted{by}: {data.WantedReason}", 5 );
		}
	}

	/// <summary>Host, from PlayerData.ClearWanted.</summary>
	internal static void NotifyUnwanted( PlayerData data, PlayerData clearedBy )
	{
		if ( !Networking.IsHost || !data.IsValid() )
			return;

		var how = clearedBy.IsValid() ? $"cleared by {clearedBy.DisplayName}" : "it expired";

		if ( data.Network.Owner is not null )
			Notices.SendNotice( data.Network.Owner, "check", Color.Green, $"You're no longer wanted ({how}).", 4 );

		foreach ( var police in Online.Where( IsPolice ) )
		{
			if ( police == data )
				continue;

			Notices.SendNotice( police.Network.Owner, "check", Color.Cyan, $"{data.DisplayName} is no longer wanted ({how}).", 3 );
		}
	}
}
