/// <summary>
/// bongo.game: a robbed store closes for a while (docs/jobs-crime-and-trade.md, "Built: robbery rework").
/// 2026-12-13: "after a store is robbed it should be closed for 5-10 minutes ... can't buy anything from them, maybe
/// the door is locked and the NPC goes away".
///
/// The host marks the robbed register's store closed for <see cref="StoreClosedMinutes"/> in the synced
/// <see cref="CrimeState.ClosedUntil"/>; it reopens by itself. The store is the register's door area from the map's
/// door rules (rockford.rpdoors: "Gas Station (east)", "Gas Station (west)"), or the ground within
/// <see cref="ClerkReach"/> of it when no area covers it. While it's closed, on every peer: its clerk cowers, then goes
/// away (<see cref="ClerkLeaveSeconds"/>; Crime/ShopNpc.Robbery.cs) leaving a "Closed" prompt; nothing in it sells
/// (<see cref="FoodSystem.TryBuy"/>, the drinks machines too); none of its registers can be robbed. With
/// <see cref="LockShopDoors"/> on, its shop doors keep people out but let anyone inside out (no one is locked in with
/// the police on the way), and the host swings them shut <see cref="DoorCloseSeconds"/> after someone opens them.
/// The taco place is a player's restaurant: robbing its till doesn't close it.
/// </summary>
public sealed partial class CrimeSystem
{
	[Title( "Store Closed After Robbery (minutes)" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 82 ), Range( 0, 30 ), Step( 1 )]
	[ConVar( "bongo.rp.store_closed_minutes", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Minutes a robbed store stays closed: its clerk leaves, nothing sells, its doors keep people out. 0: it stays open." )]
	public static float StoreClosedMinutes { get; set; } = 7f;

	[ConVar( "bongo.rp.store_lock_doors", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.Saved, Help = "1 (default): a closed store's shop doors keep people out (anyone inside can still leave). 0: the doors stay public." )]
	public static bool LockShopDoors { get; set; } = true;

	[ConVar( "bongo.rp.store_door_close", ConVarFlags.Server | ConVarFlags.Saved, Help = "Seconds a closed store's door may stand open before it swings shut by itself." )]
	public static float DoorCloseSeconds { get; set; } = 5f;

	[ConVar( "bongo.rp.rob_clerk_leave", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.Saved, Help = "Seconds a robbed store's clerk cowers before he leaves until it reopens." )]
	public static float ClerkLeaveSeconds { get; set; } = 6f;

	const float ClosureTickInterval = 1f;

	readonly Dictionary<RoleplayDoor, float> _doorOpenSince = new();
	RealTimeSince _sinceClosureTick;

	// ---- every peer ----

	/// <summary>Whether a position is in the store a register belongs to: its door area, else near the register.</summary>
	static bool InStore( Register register, Vector3 position ) =>
		register.Area is { } area ? area.Contains( position ) : register.Position.Distance( position ) <= ClerkReach;

	/// <summary>Every peer: seconds until the store around this position opens again, 0 when there's no closed store here.</summary>
	public float ClosedLeftAt( Vector3 position )
	{
		var state = CrimeState.Current;
		if ( !state.IsValid() || state.ClosedUntil.Count == 0 ) return 0f;

		var best = 0f;
		foreach ( var key in state.ClosedUntil.Keys.ToList() )
		{
			var left = state.ClosedLeft( key );
			if ( left <= best ) continue;
			if ( FindRegister( key ) is { } register && InStore( register, position ) )
				best = left;
		}

		return best;
	}

	/// <summary>Every peer: seconds until a shop door's store opens again (0: open), and the closed store's area.</summary>
	public float ClosedLeftForDoor( RoleplayDoor door, out DoorArea area )
	{
		area = null;
		var state = CrimeState.Current;
		if ( !door.IsValid() || !door.IsShop || string.IsNullOrWhiteSpace( door.AreaName ) || !state.IsValid() || state.ClosedUntil.Count == 0 )
			return 0f;

		var best = 0f;
		foreach ( var key in state.ClosedUntil.Keys.ToList() )
		{
			var left = state.ClosedLeft( key );
			if ( left <= best ) continue;
			if ( FindRegister( key ) is not { Area: { } storeArea } ) continue;
			if ( !string.Equals( storeArea.Name, door.AreaName, StringComparison.OrdinalIgnoreCase ) ) continue;
			best = left;
			area = storeArea;
		}

		return best;
	}

	/// <summary>
	/// Every peer: whether a closed store's door keeps this player out, and the seconds until it opens again. Anyone
	/// on the store's side of the door (the side its area's centre is on) may still open it, so the robber and any
	/// customers can always get out.
	/// </summary>
	public static bool ShopDoorClosedFor( RoleplayDoor door, Player player, out float left )
	{
		left = 0f;
		if ( !LockShopDoors || Current is not { } system || !player.IsValid() ) return false;

		var closed = system.ClosedLeftForDoor( door, out var area );
		if ( closed <= 0f || area is null ) return false;

		var inward = (area.Center - door.WorldPosition).WithZ( 0f );
		var toPlayer = (player.WorldPosition - door.WorldPosition).WithZ( 0f );
		if ( Vector3.Dot( inward, toPlayer ) > 0f ) return false; // inside: let them out

		left = closed;
		return true;
	}

	// ---- host ----

	/// <summary>Host: the store at this register closes for <see cref="StoreClosedMinutes"/>.</summary>
	void CloseStore( Register register )
	{
		if ( !Networking.IsHost || register is null || register.IsTaco || StoreClosedMinutes <= 0f ) return;

		var state = EnsureState();
		if ( !state.IsValid() ) return;

		state.SetClosedUntil( register.Key, Time.Now + StoreClosedMinutes * 60f );
		Log.Info( $"[Crime] {register.Place} {register.Key} closed for {StoreClosedMinutes:0.#} min after the robbery" );
	}

	/// <summary>Host, about once a second: clears closures that ran out, and swings a closed store's open doors shut.</summary>
	void TickClosures()
	{
		if ( _sinceClosureTick < ClosureTickInterval ) return;
		_sinceClosureTick = 0;

		TickDeadClerks(); // Crime/CrimeSystem.Clerk.cs: shot clerks whose time is up stand up again

		var state = CrimeState.Current;
		if ( !state.IsValid() || state.ClosedUntil.Count == 0 )
		{
			_doorOpenSince.Clear();
			return;
		}

		foreach ( var key in state.ClosedUntil.Keys.ToList() )
		{
			if ( state.ClosedLeft( key ) > 0f ) continue;
			state.SetClosedUntil( key, 0f );
			Log.Info( $"[Crime] {FindRegister( key )?.Place ?? key} open again" );
		}

		if ( !LockShopDoors || state.ClosedUntil.Count == 0 )
		{
			_doorOpenSince.Clear();
			return;
		}

		foreach ( var door in Scene.GetAllComponents<RoleplayDoor>() )
		{
			if ( !door.IsValid() || !door.IsShop || !door.Door.IsValid() ) continue;

			if ( ClosedLeftForDoor( door, out _ ) <= 0f || door.Door.State != SwingDoor.DoorState.Open )
			{
				_doorOpenSince.Remove( door );
				continue;
			}

			if ( !_doorOpenSince.TryGetValue( door, out var since ) )
			{
				_doorOpenSince[door] = Time.Now;
				continue;
			}

			if ( Time.Now - since < DoorCloseSeconds ) continue;

			door.Door.CloseFromServer();
			_doorOpenSince.Remove( door );
		}

		foreach ( var gone in _doorOpenSince.Keys.Where( x => !x.IsValid() ).ToList() )
			_doorOpenSince.Remove( gone );
	}
}
