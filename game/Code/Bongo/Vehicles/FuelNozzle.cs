using Bongo.UI;
using Sandbox.UI;

/// <summary>
/// bongo.game: a pump's nozzle while it's off the hook, the hands-on way to fill up (2026-12-10: "also still
/// wanting the greater roleplay to gas filling"; docs/cars-dealer-and-ownership.md, "Built: hands-on refuelling").
///
/// Pressing a pump (<see cref="FuelPump"/>) asks the host for its nozzle; the host spawns one of these, host-owned and
/// networked, so everyone sees who holds it, the hose from the pump and the nozzle in a hand or in a car's fuel door
/// (<see cref="FuelPort"/>). Holding use at the fuel door pours <see cref="FlowRate"/> units a second, charged as it
/// flows (cash, then bank) at the price the pump showed when you took the nozzle; letting go stops it, a full tank
/// clicks off. Use on the pump again hangs it up. Walking more than <see cref="HoseLength"/> from the pump pulls it
/// out of your hand, back onto the pump; driving off with it in the car snaps the hose. Flow and money are the
/// host's; the hose, nozzle and sounds are drawn on every client.
/// </summary>
[Title( "Fuel Nozzle" ), Category( "Vehicles" ), Icon( "local_gas_station" )]
public sealed class FuelNozzle : Component, Local.IPlayerEvents
{
	/// <summary>Longest the hose stretches, from where it leaves the pump.</summary>
	public const float HoseLength = 350f;

	/// <summary>Units a second into the tank (a Saba's 50 take about six seconds).</summary>
	public const float FlowRate = 8f;

	/// <summary>Eye to fuel door, to put the nozzle in and start pumping.</summary>
	public const float PortReach = 110f;

	/// <summary>Eye to fuel door while it pours: walk further and it stops.</summary>
	public const float FlowReach = 150f;

	/// <summary>Speed (inches a second) of a car with the nozzle in it that snaps the hose.</summary>
	public const float DriveOffSpeed = 60f;

	/// <summary>Seconds a nozzle stays out unused before it goes back on its own: in a hand, and left in a car.</summary>
	const float IdleInHand = 180f;
	const float IdleInCar = 120f;

	/// <summary>
	/// Where the hose leaves a <c>shellpump1</c>, in the pump's local space. The model has no attachments; its
	/// customer face is local -y (the back-to-back pairs at both stations face away from each other), and the only
	/// detail on it below the canopy is at x 14, z -10..-20 (read from its vertices 2026-12-10): the nozzle's
	/// holster, so the hose comes out just above it.
	/// </summary>
	public static readonly Vector3 PumpHoseLocal = new( 14f, -6f, -8f );

	/// <summary>
	/// The bones the nozzle sits on in a third-person hand, first found wins: Sandbox's weapon grip bone (where its
	/// weapons' world models go, Transform.Zero: origin in the grip, x along the barrel, z up), then the hand itself.
	/// The nozzle's own origin is in its handle, where the palm closes, so it sits like a pistol's grip.
	/// </summary>
	static readonly string[] HandBones = ["hold_R", "hold_r", "hand_R"];

	// live tuning of the hand hold (this machine only, not saved: bake good values into the defaults)

	[ConVar( "bongo.cars.nozzle_hold_pitch", Help = "Fuel nozzle in a third-person hand: extra pitch on the grip bone, degrees (this machine, for tuning)." )]
	public static float HoldPitch { get; set; } = 0f;

	[ConVar( "bongo.cars.nozzle_hold_yaw", Help = "Fuel nozzle in a third-person hand: extra yaw on the grip bone, degrees (this machine, for tuning)." )]
	public static float HoldYaw { get; set; } = 0f;

	[ConVar( "bongo.cars.nozzle_hold_roll", Help = "Fuel nozzle in a third-person hand: extra roll on the grip bone, degrees (this machine, for tuning)." )]
	public static float HoldRoll { get; set; } = 0f;

	[ConVar( "bongo.cars.nozzle_hold_x", Help = "Fuel nozzle in a third-person hand: offset along the grip bone's x, inches (this machine, for tuning)." )]
	public static float HoldX { get; set; } = 0f;

	[ConVar( "bongo.cars.nozzle_hold_y", Help = "Fuel nozzle in a third-person hand: offset along the grip bone's y, inches (this machine, for tuning)." )]
	public static float HoldY { get; set; } = 0f;

	[ConVar( "bongo.cars.nozzle_hold_z", Help = "Fuel nozzle in a third-person hand: offset along the grip bone's z, inches (this machine, for tuning)." )]
	public static float HoldZ { get; set; } = 0f;

	[ConVar( "bongo.cars.hose_width", Help = "Thickness of a fuel pump's hose, inches (this machine)." )]
	public static float HoseWidth { get; set; } = 2.2f;

	/// <summary>The pump this came off (pumps are local to each peer, so it's found again by position).</summary>
	[Sync( SyncFlags.FromHost )] public Vector3 PumpPosition { get; set; }

	/// <summary>The player using it: in their hand, or theirs to pay for while it's in a car.</summary>
	[Sync( SyncFlags.FromHost )] public GameObject Holder { get; set; }

	/// <summary>The car it's in, or null while it's in the holder's hand.</summary>
	[Sync( SyncFlags.FromHost )] public GameObject Car { get; set; }

	[Sync( SyncFlags.FromHost )] public bool Flowing { get; set; }

	/// <summary>Stopped because the tank filled.</summary>
	[Sync( SyncFlags.FromHost )] public bool Full { get; set; }

	/// <summary>Units poured since it came off the pump, in tenths.</summary>
	[Sync( SyncFlags.FromHost )] public float Dispensed { get; set; }

	/// <summary>Dollars a unit, fixed when it came off the pump.</summary>
	[Sync( SyncFlags.FromHost )] public int Price { get; set; }

	/// <summary>Dollars taken so far.</summary>
	[Sync( SyncFlags.FromHost )] public int Charged { get; set; }

	public bool InHand => !Car.IsValid();

	/// <summary>What the pump's display reads: dollars for what's gone in, rounded up.</summary>
	public int ShownCost => Math.Max( Charged, (int)MathF.Ceiling( Dispensed * Price - 0.001f ) );

	public Player HolderPlayer => Holder.IsValid() ? Holder.GetComponent<Player>() : null;

	public bool IsLocalHolder => Holder.IsValid() && Player.FindLocalPlayer() is { } local && local.GameObject == Holder;

	// ---- finding them

	/// <summary>The nozzle off the pump at <paramref name="pumpPosition"/>, if it's out.</summary>
	public static FuelNozzle ForPump( Scene scene, Vector3 pumpPosition ) =>
		scene?.GetAllComponents<FuelNozzle>().FirstOrDefault( x => x.IsValid() && !x._ended && x.PumpPosition.Distance( pumpPosition ) < 4f );

	/// <summary>The nozzle <paramref name="player"/> is using, if any.</summary>
	public static FuelNozzle HeldBy( Scene scene, GameObject player ) =>
		player.IsValid() ? scene?.GetAllComponents<FuelNozzle>().FirstOrDefault( x => x.IsValid() && !x._ended && x.Holder == player ) : null;

	/// <summary>The nozzle the local player is using, if any.</summary>
	public static FuelNozzle LocalHeld => Player.FindLocalPlayer() is { } local ? HeldBy( local.Scene, local.GameObject ) : null;

	FuelPump _pump;

	/// <summary>This peer's pump it came off.</summary>
	public FuelPump Pump
	{
		get
		{
			if ( _pump.IsValid() ) return _pump;
			var nearest = FuelPumps.Current?.Nearest( PumpPosition );
			_pump = nearest.IsValid() && nearest.WorldPosition.Distance( PumpPosition ) < 4f ? nearest : null;
			return _pump;
		}
	}

	/// <summary>Where the hose leaves the pump.</summary>
	public Vector3 HoseStart => Pump.IsValid() ? HoseStartOf( Pump ) : PumpPosition;

	public static Vector3 HoseStartOf( FuelPump pump ) => pump.WorldTransform.PointToWorld( PumpHoseLocal );

	static Vector3 Eye( Player player ) =>
		player.Controller.IsValid() ? player.EyeTransform.Position : player.WorldPosition + Vector3.Up * 64f;

	// ---- host

	bool _ended;
	float _poured;
	TimeSince _sinceActive;
	TimeSince _sinceCharge;

	/// <summary>Host: the order nozzles came off their pumps, so of two for one pump or one player the older stays.</summary>
	int _serial;
	static int _nextSerial;

	/// <summary>Seconds between the host's checks for a second nozzle on the same pump or in the same hand.</summary>
	const float DuplicateCheckInterval = 1f;
	TimeSince _sinceDuplicateCheck;

	/// <summary>Host: a nozzle off <paramref name="pump"/> for <paramref name="player"/>.</summary>
	public static FuelNozzle Create( FuelPump pump, Player player )
	{
		if ( !Networking.IsHost || !pump.IsValid() || !player.IsValid() ) return null;

		var go = pump.Scene.CreateObject();
		go.Name = "Fuel nozzle";
		go.Flags |= GameObjectFlags.NotSaved;
		go.WorldPosition = pump.WorldPosition;

		var nozzle = go.Components.Create<FuelNozzle>();
		nozzle.PumpPosition = pump.WorldPosition;
		nozzle.Holder = player.GameObject;
		nozzle.Price = Math.Max( 0, VehicleFuel.PricePerUnit );
		nozzle._pump = pump;
		nozzle._sinceActive = 0;
		nozzle._serial = ++_nextSerial;

		go.NetworkSpawn();
		nozzle.Cue( CueTake );
		return nozzle;
	}

	/// <summary>Host: the holder put it in a car's fuel door and holds use (on), or let go (off).</summary>
	public void RequestFlow( GameObject car, bool on )
	{
		if ( !Networking.IsHost || _ended ) return;

		if ( !on )
		{
			StopFlow();
			return;
		}

		var player = HolderPlayer;
		var connection = player?.Network.Owner;
		if ( !player.IsValid() ) return;

		car = car.IsValid() ? car.Root : null;
		var tank = car?.GetComponent<VehicleFuel>();
		if ( !tank.IsValid() ) return;

		if ( !FuelPumps.MayFuel( tank, connection ) )
		{
			Notices.SendNotice( connection, "block", Color.Red, "That's not your car to fill.", 3 );
			return;
		}

		var port = FuelPort.WorldPosition( car );
		if ( Eye( player ).Distance( port ) > PortReach + 30f ) return;

		if ( port.Distance( HoseStart ) > HoseLength )
		{
			Notices.SendNotice( connection, "local_gas_station", Color.Red, "The hose doesn't reach. Park closer to the pump.", 3 );
			return;
		}

		if ( Speed( car ) > DriveOffSpeed ) return;

		if ( Car != car )
		{
			Car = car;
			Full = false;
			Cue( CueInsert );
		}

		_sinceActive = 0;

		if ( tank.Capacity - tank.Exact < 0.05f )
		{
			if ( !Full ) Cue( CueFull );
			Full = true;
			Flowing = false;
			Notices.SendNotice( connection, "local_gas_station", Color.White, "The tank's already full.", 3 );
			return;
		}

		if ( Price > 0 && player.PlayerData is { } data && Funds( data ) - Owed() < Price * 0.1f )
		{
			Notices.SendNotice( connection, "block", Color.Red, $"Fuel is {MoneyFormatter.Format( Price )} a unit; you can't afford any more.", 3 );
			return;
		}

		Full = false;
		Flowing = true;
	}

	void StopFlow()
	{
		if ( !Flowing ) return;
		Flowing = false;
		_sinceActive = 0;
		Charge( final: false );
	}

	/// <summary>
	/// Host: another nozzle that came off earlier is out for this pump or in this holder's hands. TakeNozzle never
	/// makes one (it hangs the old one up first), so this is only a guard against two requests crossing.
	/// </summary>
	bool IsDuplicate()
	{
		foreach ( var other in Scene.GetAllComponents<FuelNozzle>() )
		{
			if ( other == this || !other.IsValid() || other._ended || other._serial >= _serial ) continue;
			if ( other.PumpPosition.Distance( PumpPosition ) < 4f || (Holder.IsValid() && other.Holder == Holder) ) return true;
		}

		return false;
	}

	static float Speed( GameObject car ) => car.GetComponent<Rigidbody>() is { } body ? body.Velocity.Length : 0f;

	static long Funds( PlayerData data ) => (long)Math.Max( 0, data.Money ) + Math.Max( 0, data.BankBalance );

	/// <summary>Dollars poured but not yet taken (may be fractional).</summary>
	float Owed() => _poured * Price - Charged;

	/// <summary>Host: takes the whole dollars owed (all of it, rounded up, when <paramref name="final"/>).</summary>
	void Charge( bool final )
	{
		if ( Price <= 0 || HolderPlayer?.PlayerData is not { } data ) return;

		var total = _poured * Price;
		var due = (final ? (int)MathF.Ceiling( total - 0.001f ) : (int)MathF.Floor( total )) - Charged;
		if ( due <= 0 ) return;

		// they were checked for it as it poured; if the money's gone since, take what's there
		due = (int)Math.Min( due, Funds( data ) );
		if ( due > 0 && PersonalVehicleSystem.TryPay( data, due, bankFirst: false ) )
			Charged += due;
	}

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost || _ended ) return;

		var player = HolderPlayer;
		if ( !player.IsValid() || player.Health <= 0 || player.IsDowned || player.Network.Owner is null )
		{
			End( CueHangUp, null );
			return;
		}

		if ( !Pump.IsValid() )
		{
			End( CueHangUp, null );
			return;
		}

		if ( _sinceDuplicateCheck > DuplicateCheckInterval )
		{
			_sinceDuplicateCheck = 0;
			if ( IsDuplicate() )
			{
				Log.Warning( $"[Cars] A second fuel nozzle for the same pump or player went back (pump at {PumpPosition})." );
				End( CueHangUp, null );
				return;
			}
		}

		if ( InHand )
		{
			if ( player.IsSeated )
			{
				End( CueHangUp, "You hung the nozzle back up." );
				return;
			}

			if ( (player.WorldPosition + Vector3.Up * 40f).Distance( HoseStart ) > HoseLength )
			{
				End( CueHangUp, "You walked too far: the hose pulled the nozzle out of your hand, back onto the pump." );
				return;
			}

			if ( _sinceActive > IdleInHand )
				End( CueHangUp, "The nozzle went back on the pump." );

			return;
		}

		var tank = Car.GetComponent<VehicleFuel>();
		if ( !tank.IsValid() )
		{
			End( CueHangUp, null );
			return;
		}

		var port = FuelPort.WorldPosition( Car );
		if ( Speed( Car ) > DriveOffSpeed || port.Distance( HoseStart ) > HoseLength + 30f )
		{
			End( CueSnap, "You drove off with the nozzle in: the hose snapped back to the pump." );
			return;
		}

		if ( !Flowing )
		{
			if ( _sinceActive > IdleInCar )
				End( CueHangUp, "The nozzle went back on the pump." );

			return;
		}

		_sinceActive = 0;

		if ( player.IsSeated || Eye( player ).Distance( port ) > FlowReach )
		{
			StopFlow();
			return;
		}

		Pour( player, tank );
	}

	void Pour( Player player, VehicleFuel tank )
	{
		var connection = player.Network.Owner;
		var space = tank.Capacity - tank.Exact;
		if ( space < 0.05f )
		{
			TankFull( connection );
			return;
		}

		var units = MathF.Min( FlowRate * Time.Delta, space );

		if ( Price > 0 )
		{
			if ( player.PlayerData is not { } data )
			{
				StopFlow();
				return;
			}

			// never pour what they can't pay for: cap it at what's left after what they already owe
			var affordable = (Funds( data ) - Owed()) / Price;
			if ( affordable < units ) units = MathF.Max( 0f, affordable );
			if ( units < 0.001f )
			{
				StopFlow();
				Notices.SendNotice( connection, "block", Color.Red, "You're out of money: the pump stopped.", 4 );
				return;
			}
		}

		tank.AddFuel( units );
		_poured += units;

		var shown = MathF.Round( _poured, 1 );
		if ( shown != Dispensed ) Dispensed = shown;

		// charged as it flows, once a second (each payment saves the player's money)
		if ( _sinceCharge > 1f )
		{
			_sinceCharge = 0;
			Charge( final: false );
		}

		if ( tank.Capacity - tank.Exact < 0.05f )
			TankFull( connection );
	}

	void TankFull( Connection connection )
	{
		Flowing = false;
		Full = true;
		_sinceActive = 0;
		Charge( final: true );
		Cue( CueFull );
		Notices.SendNotice( connection, "local_gas_station", Color.White, "Full. Press use on the pump to hang up.", 4 );
	}

	/// <summary>Host: back on the pump (the player hung it up).</summary>
	public void HangUp() => End( CueHangUp, null, receipt: true );

	/// <summary>Host: back on the pump without a word (they took another).</summary>
	public void Discard() => End( CueHangUp, null );

	void End( int cue, string message, bool receipt = true )
	{
		if ( _ended || !Networking.IsHost ) return;
		_ended = true;
		Flowing = false;

		Charge( final: true );

		var connection = HolderPlayer?.Network.Owner ?? Holder?.Network.Owner;
		if ( connection is not null )
		{
			var paid = receipt && _poured >= 0.05f ? $"{_poured:0.#} units for {MoneyFormatter.Format( Charged )}." : null;
			var text = message is null ? paid is null ? null : $"Fuel: {paid}" : paid is null ? message : $"{message} {paid}";
			if ( text is not null )
				Notices.SendNotice( connection, cue == CueSnap ? "warning" : "local_gas_station", cue == CueSnap ? new Color( 1f, 0.71f, 0.28f ) : Color.White, text, 5 );
		}

		Cue( cue );
		GameObject.Destroy();
	}

	// ---- sounds and moments, every peer

	const int CueTake = 0;
	const int CueInsert = 1;
	const int CueFull = 2;
	const int CueHangUp = 3;
	const int CueSnap = 4;

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void Cue( int cue )
	{
		if ( Application.IsDedicatedServer ) return;

		switch ( cue )
		{
			case CueTake:
				PlayAt( "weapons/rpg/sounds/rpg_reload_handle.sound", HoseStart, 0.5f, 1.1f );
				break;
			case CueInsert:
				PlayAt( "weapons/rpg/sounds/rpg_reload_missile_insert_01.sound", NozzleTransform().Position, 0.5f, 1.2f );
				break;
			case CueFull:
				PlayAt( "sounds/dry_fire.sound", NozzleTransform().Position, 0.7f, 0.8f );
				break;
			case CueHangUp:
				PlayAt( "weapons/rpg/sounds/rpg_reload_venturi_slide_end.sound", HoseStart, 0.5f, 1f );
				break;
			case CueSnap:
				PlayAt( "entities/balloon/sounds/balloon_pop.sound", NozzleTransform().Position, 0.8f, 0.6f );
				PlayAt( "weapons/rpg/sounds/rpg_reload_venturi_slide_end.sound", HoseStart, 0.5f, 1f );
				if ( _hose.IsValid() && _hose.VectorPoints is { Count: >= 2 } )
					RopeGib.Spawn( Scene, _hose, _hose.VectorPoints[0], _hose.VectorPoints[^1] );
				break;
		}
	}

	static void PlayAt( string sound, Vector3 position, float volume, float pitch )
	{
		var handle = Sound.Play( sound, position );
		if ( !handle.IsValid() ) return;

		handle.Volume = volume;
		handle.Pitch = pitch;
		handle.Distance = 900f;
	}

	// ---- the holder's own machine: input, the use prompt, the fuel door marker

	const string MarkerKey = "fuel:port";
	const float MarkerRange = 450f;

	/// <summary>The fuel door the local holder is at (within <see cref="PortReach"/> and looked towards).</summary>
	GameObject _target;
	bool _sentFlow;
	GameObject _sentCar;
	TimeSince _sinceHeld;
	bool _holstered;
	bool _hangUpAsked;
	WorldMarker _marker;

	static Component.IPressable.Tooltip? _localHint;
	static bool _hideUseHint;

	/// <summary>
	/// What the use prompt (RpUseHint) shows for the local player: while they hold a nozzle the prompt is ours (use
	/// on a car door doesn't get you in while it's in your hand), otherwise <paramref name="normal"/>.
	/// </summary>
	public static Component.IPressable.Tooltip? UseHintFor( Component.IPressable.Tooltip? normal )
	{
		var nozzle = LocalHeld;
		if ( nozzle is null || !nozzle.IsValid() ) return normal;
		if ( _localHint is { } hint ) return hint;
		return _hideUseHint ? null : normal;
	}

	void Local.IPlayerEvents.OnMove( ref bool allowMovement )
	{
		if ( _ended || !IsLocalHolder ) return;

		var player = Player.FindLocalPlayer();
		if ( !player.IsValid() || !player.Controller.IsValid() ) return;

		_localHint = null;
		_hideUseHint = false;

		if ( player.IsSeated ) return;

		// looking at a pump: let use through, it hangs this up (or takes that pump's nozzle)
		var hovered = player.Controller.Hovered;
		if ( hovered.IsValid() && hovered.GetComponent<FuelPump>() is not null )
		{
			SendFlow( null, false );
			return;
		}

		var eye = player.EyeTransform;
		_target = FindPort( eye, Car );

		var down = Input.Down( "use" ) || (InHand && Input.Down( "attack1" ));

		if ( _target.IsValid() )
		{
			// at the fuel door, use is ours (and the seat behind it doesn't get it)
			Input.Clear( "use" );
			if ( InHand ) Input.Clear( "attack1" );

			SendFlow( _target, down );

			_localHint = Flowing && Car == _target
				? new Component.IPressable.Tooltip( "Pumping", "local_gas_station", "Let go to stop" )
				: Full && Car == _target
					? new Component.IPressable.Tooltip( "Tank full", "local_gas_station", "Use the pump to hang up" )
					: new Component.IPressable.Tooltip( "Refuel", "local_gas_station", Price > 0 ? $"Hold to pump, {MoneyFormatter.Format( Price )} a unit" : "Hold to pump" );
			return;
		}

		SendFlow( null, false );

		// nozzle in hand: use is the nozzle's, so it doesn't open doors or pick things up
		if ( InHand )
		{
			Input.Clear( "use" );
			Input.Clear( "attack1" );
			_hideUseHint = true;
		}
	}

	void SendFlow( GameObject car, bool on )
	{
		if ( !on ) car = null;
		if ( _sentFlow == on && _sentCar == car ) return;

		// letting go of one car and pressing at another is one message: the newest wins
		_sentFlow = on;
		_sentCar = car;
		Player.FindLocalPlayer()?.RequestNozzleFlow( car, on );
	}

	/// <summary>The nearest fuel door within reach of the eye and roughly looked at; the car it's in first.</summary>
	GameObject FindPort( Transform eye, GameObject preferred )
	{
		GameObject best = null;
		var bestScore = float.MaxValue;

		foreach ( var tank in Scene.GetAllComponents<VehicleFuel>() )
		{
			if ( !tank.IsValid() ) continue;

			var car = tank.GameObject;
			var port = FuelPort.WorldPosition( car );
			var distance = eye.Position.Distance( port );
			if ( distance > PortReach ) continue;

			var toward = Vector3.Dot( eye.Forward, (port - eye.Position).Normal );
			if ( toward < 0.35f && distance > 45f ) continue;

			var score = distance - (car == preferred ? 30f : 0f);
			if ( score < bestScore )
			{
				best = car;
				bestScore = score;
			}
		}

		return best;
	}

	protected override void OnUpdate()
	{
		if ( Application.IsDedicatedServer ) return;

		if ( !IsLocalHolder || _ended )
		{
			ClearLocal();
			return;
		}

		var player = Player.FindLocalPlayer();
		var inventory = player?.GetComponent<PlayerInventory>();

		// both hands on the nozzle: put the weapon away when it comes off the pump; taking one out hangs it up
		if ( InHand && inventory.IsValid() )
		{
			if ( !_holstered )
			{
				_holstered = true;
				_sinceHeld = 0;
				if ( inventory.ActiveWeapon.IsValid() ) inventory.SwitchWeapon( null, true );
			}
			else if ( _sinceHeld > 1.5f && inventory.ActiveWeapon.IsValid() && !_hangUpAsked )
			{
				_hangUpAsked = true;
				player.RequestHangUpNozzle();
			}
		}

		UpdateMarker( player );
	}

	void UpdateMarker( Player player )
	{
		var markers = WorldMarkers.Current;
		if ( markers is null ) return;

		// in a hand, the nearest car's fuel door within a few metres; once it's in, that door
		GameObject car = Car.IsValid() ? Car : null;
		if ( car is null && player.IsValid() )
		{
			var bestDistance = MarkerRange;
			foreach ( var tank in Scene.GetAllComponents<VehicleFuel>() )
			{
				if ( !tank.IsValid() ) continue;
				var distance = tank.WorldPosition.Distance( player.WorldPosition );
				if ( distance < bestDistance )
				{
					bestDistance = distance;
					car = tank.GameObject;
				}
			}
		}

		if ( car is null || car == _target )
		{
			// at the door the use prompt says it; no pin on top of it
			RemoveMarker();
			return;
		}

		var owned = car.GetComponent<RpVehicle>();
		var local = Connection.Local is { } me ? (long)me.SteamId : 0L;
		var theirs = owned.IsValid() && owned.OwnerSteamId != 0 && owned.OwnerSteamId != local;

		if ( _marker is null || _marker.Dim != theirs )
		{
			_marker = new WorldMarker
			{
				Key = MarkerKey,
				Icon = "local_gas_station",
				Title = "Fuel door",
				Detail = theirs ? "Someone else's car" : null,
				Dim = theirs,
				ShowDistance = false,
				Color = new Color( 1f, 0.71f, 0.28f ),
			};
			_marker.Position = FuelPort.WorldPosition( car );
			markers.Set( _marker );
		}

		_marker.Position = FuelPort.WorldPosition( car );
	}

	void RemoveMarker()
	{
		if ( _marker is null ) return;
		_marker = null;
		WorldMarkers.Current?.Remove( MarkerKey );
	}

	void ClearLocal()
	{
		RemoveMarker();
		_holstered = false;
		_hangUpAsked = false;
	}

	// ---- what everyone sees: the hose, the nozzle, the pump running

	/// <summary>
	/// This peer's drawing of the hose and nozzle: one never-networked root at the world origin (the tubes' points are
	/// world positions), made on the first frame this nozzle draws and only ever one at a time (see
	/// <see cref="FuelNozzleVisual"/>, which removes any drawing its nozzle no longer owns: the ghost nozzle).
	/// </summary>
	GameObject _visual;
	LineRenderer _hose;
	readonly List<LineRenderer> _parts = new();
	SoundHandle _hum;
	SoundHandle _pour;
	float _groundZ = float.NaN;

	/// <summary>Points along the hose, before the line's own spline smooths it.</summary>
	const int HosePoints = 24;

	/// <summary>The hose line's spline smoothing between its points.</summary>
	const int HoseSpline = 3;

	/// <summary>How far the hose drops straight down out of the pump before it hangs free.</summary>
	const float HosePumpDrop = 8f;

	/// <summary>How far the hose runs straight on out of the nozzle's handle before it hangs free.</summary>
	const float HoseNozzleLead = 6f;

	/// <summary>The shortest span the sag is worked out for: ends close together still hang a loop.</summary>
	const float HoseMinSpan = 24f;

	/// <summary>The deepest the hose hangs below the straight line between its ends (it lies on the ground before that).</summary>
	const float HoseMaxSag = 140f;

	/// <summary>Sides on every tube (hose and nozzle parts).</summary>
	const int TubeSides = 10;

	static readonly Color HoseColor = new( 0.05f, 0.05f, 0.055f );
	static readonly Color RubberBlack = new( 0.06f, 0.06f, 0.065f );
	static readonly Color GuardBlack = new( 0.11f, 0.11f, 0.12f );
	static readonly Color Aluminium = new( 0.6f, 0.62f, 0.65f );
	static readonly Color Steel = new( 0.8f, 0.82f, 0.85f );

	/// <summary>The fuel grade's band on the handle (regular is yellow at most US stations).</summary>
	static readonly Color GradeColor = new( 0.95f, 0.72f, 0.1f );

	// The nozzle, in its own space: x the spout's way, z up, origin in the handle where the palm closes (inches).
	// An automatic pistol-grip nozzle: a rubber-booted handle sloping back and down to the hose swivel, an aluminium
	// head over the hand, a steel spout curving down, the lever under the handle and the guard looped round it.

	/// <summary>The handle's ends: the hose swivel (back, low) and where it meets the head (front, high).</summary>
	static readonly Vector3 HandleBack = new( -4.5f, 0f, -3.5f );
	static readonly Vector3 HandleFront = new( 1.5f, 0f, 1.2f );

	/// <summary>The spout's tip, and how deep it goes into a fuel door.</summary>
	static readonly Vector3 SpoutTipLocal = new( 13.2f, 0f, -1.3f );
	const float SpoutInsertDepth = 3f;

	/// <summary>Where the hose leaves the swivel, in the nozzle's space.</summary>
	static readonly Vector3 HoseAttachLocal = new( -5.6f, 0f, -4.36f );

	/// <summary>Nose down in a fuel door, degrees: the spout's own bend does the rest.</summary>
	const float InCarPitch = 8f;

	/// <summary>One tube of the nozzle: points in the nozzle's space, a width at each end, rounded ends or open.</summary>
	sealed class NozzlePart
	{
		public string Name;
		public Color Tint;
		public float WidthStart;
		public float WidthEnd;
		public bool Rounded;
		public Vector3[] Points;
	}

	static readonly NozzlePart[] Parts =
	[
		// the handle's rubber boot, where the hand goes
		new() { Name = "handle", Tint = RubberBlack, WidthStart = 2.1f, WidthEnd = 1.9f, Rounded = true, Points = [HandleBack, HandleFront] },
		// the grade band and the swivel collar at the hose end
		new() { Name = "grade band", Tint = GradeColor, WidthStart = 2.25f, WidthEnd = 2.25f, Points = [new( -4.3f, 0f, -3.34f ), new( -3.3f, 0f, -2.55f )] },
		new() { Name = "swivel", Tint = Steel, WidthStart = 2.3f, WidthEnd = 2.1f, Points = [new( -4.45f, 0f, -3.46f ), new( -5.25f, 0f, -4.08f )] },
		// the cast head over the hand, narrowing to the spout
		new() { Name = "head", Tint = Aluminium, WidthStart = 2.3f, WidthEnd = 1.5f, Rounded = true, Points = [new( 1.0f, 0f, 0.9f ), new( 3.5f, 0f, 1.5f ), new( 6.2f, 0f, 1.5f )] },
		new() { Name = "spout collar", Tint = RubberBlack, WidthStart = 1.3f, WidthEnd = 1.2f, Points = [new( 5.9f, 0f, 1.5f ), new( 7.0f, 0f, 1.5f )] },
		// the spout, bending down to the tip
		new() { Name = "spout", Tint = Steel, WidthStart = 0.9f, WidthEnd = 0.8f, Points = [new( 6.5f, 0f, 1.5f ), new( 8.5f, 0f, 1.45f ), new( 10.3f, 0f, 1.0f ), new( 11.8f, 0f, 0.1f ), SpoutTipLocal] },
		// the lever under the handle, hinged at the head
		new() { Name = "lever", Tint = Aluminium, WidthStart = 0.6f, WidthEnd = 0.5f, Rounded = true, Points = [new( 5.0f, 0f, 0.5f ), new( 2.6f, 0f, -0.6f ), new( 0.0f, 0f, -1.7f )] },
		// the guard, looped from the head round the lever back to the handle
		new() { Name = "guard", Tint = GuardBlack, WidthStart = 0.5f, WidthEnd = 0.5f, Rounded = true, Points = [new( 5.9f, 0f, 0.7f ), new( 5.6f, 0f, -1.2f ), new( 4.0f, 0f, -2.8f ), new( 1.2f, 0f, -3.6f ), new( -1.3f, 0f, -3.1f ), new( -2.3f, 0f, -2.1f )] },
	];

	/// <summary>True while <paramref name="visual"/> is this nozzle's current drawing (<see cref="FuelNozzleVisual"/> asks).</summary>
	internal bool OwnsVisual( GameObject visual ) => !_ended && visual.IsValid() && visual == _visual;

	protected override void OnDisabled() => TearDownVisual();

	protected override void OnDestroy()
	{
		TearDownVisual();

		if ( IsLocalHolder || _marker is not null )
		{
			RemoveMarker();
			_localHint = null;
			_hideUseHint = false;
		}
	}

	void TearDownVisual()
	{
		_hum?.Stop( 0.2f );
		_hum = null;
		_pour?.Stop( 0.2f );
		_pour = null;

		if ( _visual.IsValid() ) _visual.Destroy();
		_visual = null;
		_hose = null;
		_parts.Clear();
	}

	/// <summary>
	/// Draws the hose and nozzle afresh, removing any drawing this nozzle had first. Called only from OnPreRender, when
	/// there's none (first frame, or a map cleanup took it). It used to be built in OnStart too, with no check: a
	/// nozzle is created mid-frame (from the take RPC on the host, from a network snapshot on clients), so OnPreRender
	/// can draw it before OnStart runs, and OnStart then drew a second one over the field, leaving the first frozen
	/// where it was drawn (the ghost nozzle, 2026-12-13).
	/// </summary>
	void BuildVisual()
	{
		TearDownVisual();

		_visual = Scene.CreateObject();
		_visual.Name = "Fuel hose and nozzle (local)";
		_visual.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		_visual.NetworkMode = NetworkMode.Never;
		_visual.Tags.Add( "debris", "clientside" );
		_visual.WorldPosition = Vector3.Zero;
		_visual.WorldRotation = Rotation.Identity;
		_visual.Components.Create<FuelNozzleVisual>().Owner = this;

		_hose = MakeTube( "hose", HoseColor, HoseWidth, HoseWidth, false );
		_hose.SplineInterpolation = HoseSpline;

		foreach ( var part in Parts )
			_parts.Add( MakeTube( part.Name, part.Tint, part.WidthStart, part.WidthEnd, part.Rounded ) );
	}

	LineRenderer MakeTube( string name, Color tint, float widthStart, float widthEnd, bool rounded )
	{
		var go = new GameObject( _visual, true, name );
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		go.NetworkMode = NetworkMode.Never;
		go.LocalPosition = Vector3.Zero;
		go.LocalRotation = Rotation.Identity;

		var line = go.AddComponent<LineRenderer>();
		line.UseVectorPoints = true;
		line.VectorPoints = new List<Vector3>();
		line.Face = SceneLineObject.FaceMode.Cylinder;
		line.CylinderSegments = TubeSides;
		line.Width = new Curve( new Curve.Frame( 0f, widthStart ), new Curve.Frame( 1f, widthEnd ) );
		line.Color = tint;
		line.Lighting = true;
		line.Opaque = true;
		line.CastShadows = false;
		line.StartCap = rounded ? SceneLineObject.CapStyle.Rounded : SceneLineObject.CapStyle.None;
		line.EndCap = line.StartCap;
		// no material override: with materials/default/white.vmat a line ignores its Color and draws white (the nozzle
		// came out as one white tube, 2026-12-14)
		return line;
	}

	/// <summary>Where the nozzle is: in the fuel door, in the holder's hand, or held in view in first person.</summary>
	Transform NozzleTransform()
	{
		if ( Car.IsValid() )
		{
			// level with the car, nosed down a little, the spout's tip just inside the fuel door
			var inward = -FuelPort.WorldOutward( Car );
			var rotation = Rotation.LookAt( inward, Car.WorldRotation.Up ) * Rotation.FromPitch( InCarPitch );
			var tipDirection = rotation * (SpoutTipLocal - new Vector3( 11.8f, 0f, 0.1f )).Normal;
			var tip = FuelPort.WorldPosition( Car ) + tipDirection * SpoutInsertDepth;
			return new Transform( tip - rotation * SpoutTipLocal, rotation );
		}

		var player = HolderPlayer;
		if ( player.IsValid() && player.Controller.IsValid() )
		{
			// our own view in first person: the body's hand is out of sight, so hold it in front of the camera
			if ( !player.IsProxy && !player.Controller.ThirdPerson )
			{
				var eye = player.EyeTransform;
				var rotation = eye.Rotation * Rotation.FromPitch( 12f ) * Rotation.FromYaw( 8f );
				var position = eye.Position + eye.Rotation.Forward * 18f + eye.Rotation.Right * 8f + eye.Rotation.Down * 10f;
				return new Transform( position, rotation );
			}

			var renderer = player.Controller.Renderer;
			if ( renderer.IsValid() )
			{
				foreach ( var bone in HandBones )
				{
					if ( !renderer.TryGetBoneTransform( bone, out var hand ) ) continue;

					var rotation = hand.Rotation * Rotation.From( HoldPitch, HoldYaw, HoldRoll );
					return new Transform( hand.Position + hand.Rotation * new Vector3( HoldX, HoldY, HoldZ ), rotation );
				}
			}

			return new Transform( player.WorldPosition + Vector3.Up * 40f + player.WorldRotation.Forward * 12f, player.WorldRotation );
		}

		return new Transform( HoseStart, Pump.IsValid() ? Pump.WorldRotation : Rotation.Identity );
	}

	protected override void OnPreRender()
	{
		if ( Application.IsDedicatedServer || _ended ) return;

		// first frame, or a map cleanup cleared local leftovers like ours: draw it (again)
		if ( !_visual.IsValid() || !_hose.IsValid() || _parts.Count != Parts.Length || _parts.Any( x => !x.IsValid() ) )
			BuildVisual();

		// in a hand: the right arm holds it out (Player puts the hold type back to none every update with no weapon
		// out, so it's set here, late, each frame, as the car's horn hand does)
		if ( InHand && HolderPlayer?.Controller?.Renderer is { } body && body.IsValid() )
		{
			body.Animation.Parameters.TrySet( "holdtype", "holditem" );
			body.Animation.Parameters.TrySet( "holdtype_handedness", 1 );
		}

		var nozzle = NozzleTransform();
		for ( var i = 0; i < Parts.Length; i++ )
		{
			var points = new List<Vector3>( Parts[i].Points.Length );
			foreach ( var local in Parts[i].Points )
				points.Add( nozzle.PointToWorld( local ) );
			_parts[i].VectorPoints = points;
		}

		var lead = nozzle.Rotation * (HandleBack - HandleFront).Normal;
		DrawHose( HoseStart, nozzle.PointToWorld( HoseAttachLocal ), lead );
		UpdateSound( nozzle.PointToWorld( SpoutTipLocal ) );
	}

	readonly List<Vector3> _points = new();
	float _hoseWidthShown;

	/// <summary>
	/// The hose from the pump to the nozzle: straight down out of the pump, straight on out of the handle along
	/// <paramref name="lead"/>, and between them a hang as deep as a hose of <see cref="HoseLength"/> has slack for
	/// (a parabola whose length is the hose's), lying on the ground where it would go under it. At full stretch it's
	/// taut; further and the host has already pulled the nozzle back.
	/// </summary>
	void DrawHose( Vector3 from, Vector3 to, Vector3 lead )
	{
		if ( float.IsNaN( _groundZ ) )
		{
			var renderer = Pump?.GameObject.GetComponent<ModelRenderer>();
			_groundZ = renderer.IsValid() ? renderer.Bounds.Mins.z : from.z - 60f;
		}

		if ( MathF.Abs( _hoseWidthShown - HoseWidth ) > 0.01f )
		{
			_hoseWidthShown = HoseWidth;
			_hose.Width = HoseWidth;
		}

		var start = from + Vector3.Down * HosePumpDrop;
		var end = to + lead * HoseNozzleLead;

		// a shallow parabola of span d and sag s is about d + 8s²/3d long: the sag that uses up the hose's slack
		var span = start.Distance( end );
		var free = HoseLength - HosePumpDrop - HoseNozzleLead;
		var sag = span >= free ? 0f : MathF.Sqrt( 3f * MathF.Max( span, HoseMinSpan ) * (free - span) / 8f );
		sag = MathF.Min( sag, HoseMaxSag );

		var floor = MathF.Min( _groundZ, MathF.Min( from.z, to.z ) ) + HoseWidth * 0.5f;

		_points.Clear();
		_points.Add( from );
		for ( var i = 0; i < HosePoints; i++ )
		{
			var t = i / (float)(HosePoints - 1);
			var point = Vector3.Lerp( start, end, t ) + Vector3.Down * (sag * 4f * t * (1f - t));
			if ( point.z < floor ) point = point.WithZ( floor );
			_points.Add( point );
		}
		_points.Add( to );

		_hose.VectorPoints = new List<Vector3>( _points );
	}

	static SoundEvent _pourSound;
	static bool _pourFailed;

	/// <summary>The engine's water loop as a 3D sound event (it has no event of its own), for the fuel running.</summary>
	static SoundEvent PourSound()
	{
		if ( _pourSound is not null || _pourFailed ) return _pourSound;

		var file = SoundFile.Load( "sounds/water/water-movement-loop.vsnd" );
		if ( file is null )
		{
			_pourFailed = true;
			return null;
		}

		_pourSound = new SoundEvent
		{
			Sounds = new List<SoundFile> { file },
			UI = false,
			DistanceAttenuation = true,
			Distance = 700f,
			FalloffMode = SoundFalloffMode.Physical,
			MinDistance = 40f,
			OcclusionEnabled = true,
		};
		return _pourSound;
	}

	void UpdateSound( Vector3 at )
	{
		if ( !Flowing )
		{
			_hum?.Stop( 0.15f );
			_hum = null;
			_pour?.Stop( 0.15f );
			_pour = null;
			return;
		}

		// the pump's motor at the pump, the fuel running at the car; both replayed when they end
		if ( _hum is null || _hum.IsStopped )
		{
			_hum = Sound.Play( "entities/thruster/sounds/thruster_loop_default.sound", HoseStart );
			if ( _hum.IsValid() )
			{
				_hum.Volume = 0.22f;
				_hum.Pitch = 1.7f;
				_hum.Distance = 700f;
			}
		}

		if ( (_pour is null || _pour.IsStopped) && PourSound() is { } pour )
		{
			_pour = Sound.Play( pour, at );
			if ( _pour.IsValid() ) _pour.Volume = 0.35f;
		}

		if ( _pour.IsValid() ) _pour.Position = at;
	}
}

/// <summary>
/// bongo.game: marks a <see cref="FuelNozzle"/>'s local drawing (hose and nozzle) and removes it the frame it stops
/// being that nozzle's current one: the nozzle went, or drew itself again. A drawing nothing updates any more is the
/// ghost nozzle we saw (2026-12-13: "a ghost one in the air", a second nozzle and hose hanging by the car); this
/// catches it whatever path leaves one, on every peer (the drawings are local, so a host sweep couldn't).
/// </summary>
public sealed class FuelNozzleVisual : Component
{
	public FuelNozzle Owner { get; set; }

	protected override void OnUpdate()
	{
		if ( Owner.IsValid() && Owner.OwnsVisual( GameObject ) ) return;
		GameObject.Destroy();
	}
}
