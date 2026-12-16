using Sandbox.UI;

/// <summary>
/// bongo.game: a Weed Grower's water reservoir (docs/crime-launch-plan.md, "Built: grow rooms"), the tank the
/// <see cref="GrowBed"/>s drink from through drip lines. Bought from the M menu (Shop, Drugs) and placed like the
/// other gear: owned, prop protection applies, only the owner moves it, anyone can shoot it apart. Session only.
///
/// Filling: water jugs (<see cref="DrugCatalog.WaterJug"/>, bought in packs in the same shop, legal), poured in with E,
/// <see cref="JugLiters"/> each, up to <see cref="Capacity"/>. Map sinks and taps aren't used (no reliable way to find
/// them on every map).
///
/// Drip lines: E on the reservoir (or Shift+E while carrying jugs) picks up a line; E on each of your beds within
/// <see cref="GrowBed.HoseLength"/> connects it there (E on a bed already on it takes it off); E on the reservoir again
/// puts the line down. The line is dropped by itself after <see cref="LinkSeconds"/> without use. Every bed draws its
/// own hose (<see cref="GrowBedVisual"/>). An officer's E seizes the reservoir (no bounty; the beds are the raid).
/// </summary>
public sealed class WaterReservoir : Component, Component.IPressable, IPhysgunEvent, Component.IDamageable
{
	/// <summary>Stock models, first that loads: Facepunch's blue water drum, then the oil drum, then the plant pot's bucket.</summary>
	public static readonly string[] Models =
	[
		"models/sbox/warehouse/water_drum/water_drum_body.vmdl",
		"models/sbox/warehouse/oil_drums/oil_drum_a.vmdl",
		WeedPot.StockPotModel,
	];

	public const float UseReach = 150f;

	/// <summary>Seconds a picked-up drip line stays in hand without being used.</summary>
	public const float LinkSeconds = 60f;

	// ---- convars (Section "Crime", 190 to 209) ----

	[Title( "Grow Bed: Reservoir Price" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 202 ), Range( 0, 10000 ), Step( 10 )]
	[ConVar( "bongo.weed.reservoir_price", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Price of a water reservoir in the Weed Grower's shop." )]
	public static int ReservoirPrice { get; set; } = 300;

	[Title( "Grow Bed: Reservoir Litres" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 203 ), Range( 10, 5000 ), Step( 10 )]
	[ConVar( "bongo.weed.reservoir_liters", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "How much water a reservoir holds (each plant drinks bongo.weed.drip_liters over its life)." )]
	public static float Capacity { get; set; } = 200f;

	[Title( "Grow Bed: Max Reservoirs" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 204 ), Range( 1, 20 ), Step( 1 )]
	[ConVar( "bongo.weed.max_reservoirs", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Water reservoirs each player may have out." )]
	public static int MaxReservoirs { get; set; } = 2;

	[Title( "Grow Bed: Water Jug Litres" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 205 ), Range( 1, 500 ), Step( 1 )]
	[ConVar( "bongo.weed.jug_liters", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Water in one jug, poured into a reservoir with E." )]
	public static float JugLiters { get; set; } = 25f;

	[Title( "Grow Bed: Water Jug Pack Price" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 206 ), Range( 0, 5000 ), Step( 5 )]
	[ConVar( "bongo.weed.jug_price", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Price of a pack of water jugs in the Weed Grower's shop." )]
	public static int JugPackPrice { get; set; } = 40;

	[Title( "Grow Bed: Water Jugs Per Pack" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 207 ), Range( 1, 20 ), Step( 1 )]
	[ConVar( "bongo.weed.jug_pack", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Water jugs in one pack." )]
	public static int JugsPerPack { get; set; } = 4;

	[Title( "Grow Bed: Reservoir Health" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 208 ), Range( 1, 2000 ), Step( 5 )]
	[ConVar( "bongo.weed.reservoir_health", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Damage a water reservoir takes before it breaks." )]
	public static float ReservoirHealth { get; set; } = 100f;

	// ---- state (host truth, synced) ----

	[Sync( SyncFlags.FromHost )] public float Liters { get; set; }

	/// <summary>The connection id (as text) of the owner holding a drip line from it, or empty.</summary>
	[Sync( SyncFlags.FromHost )] public string LinkingFor { get; set; } = "";

	[Sync( SyncFlags.FromHost )] public float Health { get; set; } = 100f;

	public Connection Owner => GameObject.GetComponent<Ownable>()?.Owner;

	public bool IsBroken => _broken;

	bool _broken;
	RealTimeSince _sinceLinkUsed;

	/// <summary>Where the hoses come out: low on the side of the drum, at its centre line.</summary>
	public Vector3 HosePoint
	{
		get
		{
			var model = GameObject.Components.Get<ModelRenderer>()?.Model;
			if ( model is null || model.IsError ) return WorldPosition + Vector3.Up * 8f;
			var b = model.Bounds;
			return WorldTransform.PointToWorld( new Vector3( b.Center.x, b.Center.y, b.Mins.z + b.Size.z * 0.15f ) );
		}
	}

	/// <summary>Host: the reservoir whose line this connection is holding.</summary>
	public static WaterReservoir LinkingBy( Connection caller )
	{
		if ( caller is null || Game.ActiveScene is null ) return null;
		var id = caller.Id.ToString();
		return Game.ActiveScene.GetAll<WaterReservoir>().FirstOrDefault( x => x.IsValid() && !x._broken && x.LinkingFor == id );
	}

	/// <summary>Host: the line was just used; keep it in hand for another <see cref="LinkSeconds"/>.</summary>
	internal void KeepLinking() => _sinceLinkUsed = 0;

	/// <summary>Beds drinking from this reservoir right now.</summary>
	public int BedsFed
	{
		get
		{
			var id = GameObject.Id.ToString();
			return Scene.GetAll<GrowBed>().Count( x => x.IsValid() && x.ReservoirId == id );
		}
	}

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost || IsProxy ) return;

		// a line held too long is put down by itself
		if ( !string.IsNullOrEmpty( LinkingFor ) && _sinceLinkUsed > LinkSeconds )
			LinkingFor = "";
	}

	// ---- pressing ----

	static Player GetPlayer( IPressable.Event e ) => e.Source.IsValid() ? e.Source.GameObject.Root.GetComponent<Player>() : null;

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e )
	{
		var data = GetPlayer( e )?.PlayerData;
		var level = $"{(int)Liters} / {(int)Capacity} L";

		if ( CitySystem.IsOfficer( data ) )
			return new IPressable.Tooltip( "Seize water reservoir", "gavel", $"{level}, feeding {BedsFed} grow beds. E: seize it" );

		var title = $"Water reservoir: {level}";
		var fed = BedsFed;
		var feeding = fed > 0 ? $"Feeding {fed} grow bed{(fed == 1 ? "" : "s")}. " : "Not connected. ";

		if ( Owner != Connection.Local )
			return new IPressable.Tooltip( title, "water_drop", feeding.TrimEnd() );

		if ( Connection.Local is { } me && LinkingFor == me.Id.ToString() )
			return new IPressable.Tooltip( title, "water_drop", $"{feeding}Holding a drip line: E on your grow beds to connect them. E here: put it down" );

		return new IPressable.Tooltip( title, "water_drop",
			$"{feeding}E: pour in water jugs ({(int)JugLiters} L each), or pick up a drip line if you have none. Shift+E: pick up a drip line" );
	}

	bool IPressable.CanPress( IPressable.Event e ) => GetPlayer( e ) is { } player && !player.IsDowned && player.Health > 0;

	bool IPressable.Press( IPressable.Event e )
	{
		var player = GetPlayer( e );
		if ( player.IsValid() && !player.IsProxy )
			RequestUse( Input.Down( "run" ) );

		return true;
	}

	void Tell( Connection to, string icon, Color color, string text, float seconds = 3f )
	{
		if ( to is not null )
			Notices.SendNotice( to, icon, color, text, seconds );
	}

	[Rpc.Host]
	public void RequestUse( bool lineOnly )
	{
		var caller = Rpc.Caller;
		var data = PlayerData.For( caller );
		var player = data.IsValid() ? data.Player : null;
		if ( !player.IsValid() || player.Health <= 0 || player.IsDowned || GameObject.IsDestroyed || _broken ) return;
		if ( player.WorldPosition.Distance( WorldPosition ) > UseReach ) return;
		if ( data.IsJailed ) return;

		Use( data, caller, lineOnly );
	}

	/// <summary>Host: seize (police), put a held line down, pour jugs, or pick up a line.</summary>
	internal void Use( PlayerData data, Connection caller, bool lineOnly )
	{
		if ( CitySystem.IsOfficer( data ) )
		{
			Seize( data );
			return;
		}

		if ( !GameObject.HasAccess( caller ) ) { Tell( caller, "block", Color.Orange, "That isn't your reservoir." ); return; }

		var id = caller.Id.ToString();
		if ( LinkingFor == id )
		{
			LinkingFor = "";
			Tell( caller, "water_drop", Color.Yellow, $"Drip line put down. This reservoir feeds {BedsFed} bed{(BedsFed == 1 ? "" : "s")}." );
			return;
		}

		var jugs = data.CountInPockets( DrugCatalog.WaterJug );
		var room = Capacity - Liters;
		if ( !lineOnly && jugs > 0 && room >= 1f )
		{
			var pour = Math.Min( jugs, (int)MathF.Ceiling( room / MathF.Max( 1f, JugLiters ) ) );
			pour = data.TakeFromPockets( DrugCatalog.WaterJug, pour );
			Liters = MathF.Min( Capacity, Liters + pour * JugLiters );
			PlayPourSound( WorldPosition );
			Tell( caller, "water_drop", Color.Green, $"Poured in {pour} jug{(pour == 1 ? "" : "s")}: {(int)Liters} / {(int)Capacity} L. Shift+E: pick up a drip line." );
			return;
		}

		if ( !lineOnly && jugs > 0 )
			Tell( caller, "info", Color.Yellow, "It's full." );

		// pick up a line (and drop any other this player was holding)
		foreach ( var other in Scene.GetAll<WaterReservoir>() )
			if ( other.IsValid() && other != this && other.LinkingFor == id ) other.LinkingFor = "";

		LinkingFor = id;
		_sinceLinkUsed = 0;
		Tell( caller, "water_drop", Color.Green, $"Drip line in hand: E on each of your grow beds within {(int)MathF.Round( GrowBed.HoseLength * 0.0254f )} m to connect it. E here to put it down.{(Liters <= 0f ? " It's empty: buy water jugs (M menu, Shop, Drugs) and pour them in." : "")}", 4f );
	}

	void Seize( PlayerData officer )
	{
		_broken = true;
		Log.Info( $"[Drugs] {officer.SteamId} {officer.DisplayName} seized a water reservoir owned by {Owner?.DisplayName}" );
		Tell( officer.Network.Owner, "gavel", Color.Green, "Water reservoir seized.", 3f );
		if ( Owner is { } owner )
			Tell( owner, "warning", Color.Red, "Police seized one of your water reservoirs.", 4f );

		CookStation.PlayBreakEffects( WorldPosition );
		GameObject.Destroy();
	}

	void IPhysgunEvent.OnPhysgunGrab( IPhysgunEvent.GrabEvent e )
	{
		var owner = Owner;
		if ( owner is not null && e.Grabber != owner )
			e.Cancelled = true;
	}

	void IDamageable.OnDamage( in DamageInfo damage )
	{
		if ( !Networking.IsHost || _broken || GameObject.IsDestroyed || damage.Damage <= 0f ) return;

		Health = MathF.Max( 0f, Health - damage.Damage );
		if ( Health > 0f ) return;

		_broken = true;
		if ( Owner is { } owner )
			Tell( owner, "warning", Color.Orange, "One of your water reservoirs was smashed.", 4f );

		CookStation.PlayBreakEffects( WorldPosition );
		GameObject.Destroy();
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void PlayPourSound( Vector3 position )
	{
		if ( Application.IsDedicatedServer ) return;
		Sound.Play( "sounds/ui/ui.spawn.sound", position );
	}

	// ---- spawning and counting ----

	public static int CountOwned( Connection owner )
	{
		if ( owner is null || Game.ActiveScene is null ) return 0;
		return Game.ActiveScene.GetAll<WaterReservoir>().Count( x => x.IsValid() && x.Owner == owner );
	}

	/// <summary>Host: an empty reservoir of the player's on whatever they look at.</summary>
	public static bool TrySpawn( Player owner, float liters = 0f )
	{
		if ( !Networking.IsHost || !owner.IsValid() ) return false;

		GameObject go = null;
		foreach ( var path in Models )
		{
			go = CookStation.SpawnProp( owner, path, Color.White, "Water reservoir" );
			if ( go is not null ) break;
		}
		if ( go is null ) return false;

		var reservoir = go.Components.Create<WaterReservoir>();
		reservoir.Health = ReservoirHealth;
		reservoir.Liters = Math.Clamp( liters, 0f, Capacity );

		go.Enabled = true;
		go.NetworkSpawn();
		return true;
	}
}
