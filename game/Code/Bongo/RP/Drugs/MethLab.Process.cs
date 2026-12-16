/// <summary>
/// bongo.game: the meth lab's steps around the cook (docs/crime-launch-plan.md, "Built: C", "The fuller process",
/// "Hands-on meth"). 2026-12-14: "you poured it out onto sheets and you put those sheets into cooling racks and
/// then you had to crack the sheets ... the whole nine yards"; then, after playing it, "this is a little too easy ...
/// just having to press E and have it be done for you ... the trays pop out, you have to grab it with the gravity gun and
/// move it over to this other station. Or ... you had like red phosphorus or something, and ... you had to like kind of
/// shake it".
///
/// - <b>Load:</b> E adds one supply at a time from the pockets, a short pour each (<see cref="LoadSeconds"/>).
/// - <b>Shake:</b> with all three in, hold E and move the mouse side to side to shake the flask (the view holds still).
///   Shaking hard enough (<see cref="ShakeSpeed"/>) fills the mix bar in <see cref="ShakeSeconds"/>; too slow holds it,
///   stopping lets it settle back (<see cref="ShakeDrain"/>). Full, the cook starts.
/// - <b>Cook:</b> the heat game (MethLab.cs).
/// - <b>Pour:</b> hold E to tip the flask. It tips further the longer you hold and settles back when you let go, the flow
///   growing with the tilt; past <see cref="SpillTilt"/> part of it misses the trays (<see cref="SpillLoss"/>).
/// - Then the trays become props (<see cref="MethTray"/>) and the lab is free for the next batch: carry them to the rack,
///   let them cool, set them back on the table, smash them, bag them. That's all MethTray.cs.
///
/// Every step is the host's; peers draw and sound it from the synced state (<see cref="MethLabVisual"/>).
/// </summary>
public sealed partial class MethLab : Local.IPlayerEvents
{
	// ---- convars (Section "Crime", after the lab's own) ----

	[Title( "Meth: Full Process" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 180 )]
	[ConVar( "bongo.meth.full_process", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "After the cook: pour into trays, carry them to the rack to cool, smash them on the table, bag them (1). 0: bag straight from the cook." )]
	public static bool FullProcess { get; set; } = true;

	[Title( "Meth: Supply Pour Seconds" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 181 ), Range( 0, 5 ), Step( 0.1f )]
	[ConVar( "bongo.meth.load_seconds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds each supply takes to pour in (E adds one at a time)." )]
	public static float LoadSeconds { get; set; } = 0.8f;

	[Title( "Meth: Trays" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 182 ), Range( 1, 2 ), Step( 1 )]
	[ConVar( "bongo.meth.trays", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Trays a batch is poured into (1 or 2; each a sheet to cool and crack, sized to fill a rack shelf)." )]
	public static int TrayCount { get; set; } = 2;

	[Title( "Meth: Pour Seconds" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 183 ), Range( 1, 30 ), Step( 0.5f )]
	[ConVar( "bongo.meth.pour_seconds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds to pour a whole batch with the flask held just under the spill line." )]
	public static float PourSeconds { get; set; } = 5f;

	[Title( "Meth: Pour Tip Seconds" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 184 ), Range( 0.1f, 5 ), Step( 0.05f )]
	[ConVar( "bongo.meth.pour_tip_seconds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds of holding E to tip the flask all the way (it settles back in 60% of that)." )]
	public static float PourTipSeconds { get; set; } = 1.1f;

	[Title( "Meth: Spill Line" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 185 ), Range( 0.4f, 0.98f ), Step( 0.01f )]
	[ConVar( "bongo.meth.spill_tilt", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "How far the flask tips (0 to 1) before it spills; it starts to pour at 0.25." )]
	public static float SpillTilt { get; set; } = 0.75f;

	[Title( "Meth: Spill Loss" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 186 ), Range( 0, 3 ), Step( 0.05f )]
	[ConVar( "bongo.meth.spill_loss", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Bags lost for what's spilled: 1 loses the spilled share of the batch, 0 makes spilling free." )]
	public static float SpillLoss { get; set; } = 1f;

	[Title( "Meth: Cool Seconds" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 187 ), Range( 1, 300 ), Step( 1 )]
	[ConVar( "bongo.meth.cool_seconds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds a tray takes to cool on a rack shelf." )]
	public static float CoolSeconds { get; set; } = 30f;

	[Title( "Meth: Off-Rack Cooling" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 188 ), Range( 0, 1 ), Step( 0.05f )]
	[ConVar( "bongo.meth.table_cool", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "How fast a tray cools off the rack (on the table, carried, on the floor), against the rack (0: only the rack cools them)." )]
	public static float TableCool { get; set; } = 0.25f;

	[Title( "Meth: Early Crack Loss" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 189 ), Range( 0, 1 ), Step( 0.01f )]
	[ConVar( "bongo.meth.early_crack_loss", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Purity lost cracking a tray warm (a crowbar or fists on it): this much straight off the pour, less as it cools (0.3: half cooled loses 15%)." )]
	public static float EarlyCrackLoss { get; set; } = 0.3f;

	[Title( "Meth: Early Crack From" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 190 ), Range( 0, 1 ), Step( 0.05f )]
	[ConVar( "bongo.meth.early_crack_min", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "How cool a tray must be (0 to 1) before it can be cracked early at all." )]
	public static float EarlyCrackMin { get; set; } = 0.35f;

	[Title( "Meth: Hits Per Sheet" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 191 ), Range( 1, 10 ), Step( 1 )]
	[ConVar( "bongo.meth.crack_hits", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Blows (E, or a crowbar or fists) to smash one cooled tray on a lab table into shards." )]
	public static int CrackHits { get; set; } = 3;

	[Title( "Meth: Shake Seconds" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 192 ), Range( 0, 30 ), Step( 0.5f )]
	[ConVar( "bongo.meth.shake_seconds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds of hard enough shaking (hold E, mouse side to side) to mix a loaded batch before the cook. 0: no shake step." )]
	public static float ShakeSeconds { get; set; } = 4f;

	[Title( "Meth: Shake Speed" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 193 ), Range( 10, 1000 ), Step( 5 )]
	[ConVar( "bongo.meth.shake_speed", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "How hard the shake must be: degrees of side-to-side mouse movement a second (as the view would have turned). Half of it holds the mix; less lets it settle." )]
	public static float ShakeSpeed { get; set; } = 100f;

	[Title( "Meth: Shake Settle" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 194 ), Range( 0, 1 ), Step( 0.01f )]
	[ConVar( "bongo.meth.shake_drain", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Share of the mix lost each second while the shaking is too slow or stopped." )]
	public static float ShakeDrain { get; set; } = 0.15f;

	[Title( "Meth: Rack Snap" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 195 ), Range( 0, 100 ), Step( 1 )]
	[ConVar( "bongo.meth.rack_snap", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "A tray let go within this many units of a free rack shelf snaps onto it. 0: never." )]
	public static float RackSnap { get; set; } = 45f; // 24 until 2026-12-14: a second tray couldn't get close enough past the first ("why can only one go in?")

	[Title( "Meth: Max Trays" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 196 ), Range( 1, 30 ), Step( 1 )]
	[ConVar( "bongo.meth.max_trays", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Meth trays a player may have out; a new batch is refused while it would go over." )]
	public static int MaxTrays { get; set; } = 6;

	[Title( "Meth: Tray Bounty" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 197 ), Range( 0, 5000 ), Step( 5 )]
	[ConVar( "bongo.meth.tray_bounty", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "What an officer gets for each meth tray seized (E on it, or with its lab)." )]
	public static int TrayBounty { get; set; } = 50;

	/// <summary>This machine only: the lab's sounds (bubbling, steam, the pour, cracking), 0 to 1.</summary>
	[ConVar( "bongo.meth.volume", ConVarFlags.Saved, Help = "Volume of the meth labs' sounds on this machine, 0 to 1." )]
	public static float SoundVolume { get; set; } = 1f;

	/// <summary>The flask starts to pour at this tilt.</summary>
	public const float PourStart = 0.25f;

	public static float SpillAt => Math.Clamp( SpillTilt, PourStart + 0.1f, 0.98f );

	/// <summary>Share of the batch poured a second at this tilt: none below <see cref="PourStart"/>, a full batch in
	/// <see cref="PourSeconds"/> at the spill line, faster past it.</summary>
	public static float PourFlow( float tilt ) =>
		tilt <= PourStart ? 0f : (tilt - PourStart) / MathF.Max( 0.05f, SpillAt - PourStart ) / MathF.Max( 0.5f, PourSeconds );

	/// <summary>Share of the flow that misses the trays at this tilt: none up to the line, 60% tipped right over.</summary>
	public static float SpillShare( float tilt ) =>
		tilt <= SpillAt ? 0f : Math.Clamp( (tilt - SpillAt) / MathF.Max( 0.02f, 1f - SpillAt ), 0f, 1f ) * 0.6f;

	public static int Trays => Math.Clamp( TrayCount, 1, 2 );

	// ---- state (host truth, synced) ----

	/// <summary>Which of <see cref="DrugCatalog.MethSupplies"/> are in, as bits (1, 2, 4).</summary>
	[Sync( SyncFlags.FromHost )] public int Supplies { get; set; }

	/// <summary>Counts every supply poured in (peers play the pour on a change).</summary>
	[Sync( SyncFlags.FromHost )] public int SupplyPours { get; set; }

	/// <summary>0 to 1: the shake's mix bar.</summary>
	[Sync( SyncFlags.FromHost )] public float Mix { get; set; }

	/// <summary>How hard it's being shaken, against <see cref="ShakeSpeed"/> (1: enough), for everyone's flask and sound.</summary>
	[Sync( SyncFlags.FromHost )] public float ShakeLevel { get; set; }

	/// <summary>0 to 1: how far the flask is tipped.</summary>
	[Sync( SyncFlags.FromHost )] public float Tilt { get; set; }

	/// <summary>0 to 1: the batch out of the flask, spilled or not.</summary>
	[Sync( SyncFlags.FromHost )] public float Poured { get; set; }

	/// <summary>0 to 1: the batch that missed the trays.</summary>
	[Sync( SyncFlags.FromHost )] public float Spilled { get; set; }

	/// <summary>Trays in this batch (<see cref="TrayCount"/> when the pour started).</summary>
	[Sync( SyncFlags.FromHost )] public int TrayTotal { get; set; }

	public int SupplyCount => (Supplies & 1) + ((Supplies >> 1) & 1) + ((Supplies >> 2) & 1);

	public bool HasSupply( int index ) => (Supplies & (1 << index)) != 0;

	/// <summary>The first supply not yet in, or -1.</summary>
	public int NextSupply
	{
		get
		{
			for ( var i = 0; i < DrugCatalog.MethSupplies.Length; i++ )
				if ( !HasSupply( i ) ) return i;
			return -1;
		}
	}

	/// <summary>Bags this batch makes as things stand: the yield times purity, less the spilled share.</summary>
	public int ComputeYield()
	{
		var kept = Math.Clamp( 1f - Spilled * MathF.Max( 0f, SpillLoss ), 0f, 1f );
		return Math.Max( 1, (int)MathF.Round( Math.Max( 1, Yield ) * Math.Clamp( Purity, 0.2f, 1f ) * kept ) );
	}

	// host only
	RealTimeSince _sinceSupply = 999f;
	float _shakeSpeed;

	void ResetProcess()
	{
		Supplies = 0;
		Mix = 0f;
		ShakeLevel = 0f;
		_shakeSpeed = 0f;
		Tilt = 0f;
		Poured = 0f;
		Spilled = 0f;
		TrayTotal = 0;
	}

	// ---- host: ticking ----

	void UpdateProcess( float dt, bool holding )
	{
		switch ( Stage )
		{
			// the third supply has finished pouring in: shake it (or straight to the cook)
			case MethLabState.Loading when SupplyCount >= DrugCatalog.MethSupplies.Length && _sinceSupply >= MathF.Max( 0f, LoadSeconds ):
				if ( ShakeSeconds > 0f ) StartMixing();
				else StartCook();
				break;

			case MethLabState.Mixing:
				UpdateMix( dt, holding );
				break;

			case MethLabState.Pouring:
				UpdatePour( dt, holding );
				break;
		}
	}

	void StartMixing()
	{
		Stage = MethLabState.Mixing;
		Mix = 0f;
		ShakeLevel = 0f;
		if ( Owner is { } owner )
			Tell( owner, "science", Color.Green, "All in. Hold E and move the mouse side to side to shake it up.", 4f );
	}

	void UpdateMix( float dt, bool holding )
	{
		var level = holding ? Math.Clamp( _shakeSpeed / MathF.Max( 10f, ShakeSpeed ), 0f, 3f ) : 0f;
		ShakeLevel = ShakeLevel.LerpTo( level, MathF.Min( 1f, dt * 8f ) );

		if ( level >= 1f ) Mix += dt / MathF.Max( 0.5f, ShakeSeconds );
		else if ( level < 0.5f ) Mix -= dt * Math.Clamp( ShakeDrain, 0f, 1f );
		Mix = Math.Clamp( Mix, 0f, 1f );

		if ( Mix < 1f ) return;

		ShakeLevel = 0f;
		_holder = null;
		StartCook();
	}

	void UpdatePour( float dt, bool holding )
	{
		var tip = MathF.Max( 0.1f, PourTipSeconds );
		Tilt = holding ? MathF.Min( 1f, Tilt + dt / tip ) : MathF.Max( 0f, Tilt - dt / (tip * 0.6f) );

		var flow = MathF.Min( PourFlow( Tilt ) * dt, 1f - Poured );
		if ( flow > 0f )
		{
			Poured += flow;
			Spilled += flow * SpillShare( Tilt );
		}

		if ( Poured < 0.999f ) return;

		Poured = 1f;
		Tilt = 0f;
		_holder = null;
		BatchYield = ComputeYield();

		var spilled = (int)MathF.Round( Spilled * 100f );
		var count = SpawnTrays();
		Log.Info( $"[Drugs] A meth batch owned by {Owner?.DisplayName} was poured into {count} trays ({spilled}% spilled, {BatchYield} bags)" );
		if ( Owner is { } owner )
			Tell( owner, "science", spilled > 0 ? Color.Yellow : Color.Green,
				$"{(spilled > 0 ? $"Poured, {spilled}% spilled" : "A clean pour")}. Carry the trays to the rack (E or the physgun) to cool them.", 5f );

		// the batch is in the trays now: the lab is free for the next one
		ResetBatch();
	}

	/// <summary>Host: the poured batch becomes tray props on the table, each with its share of the bags.</summary>
	int SpawnTrays()
	{
		var count = Math.Max( 1, TrayTotal );
		var kept = Math.Clamp( Poured - Spilled, 0f, 1f );
		var units = Math.Max( 1, Yield ) * Math.Clamp( 1f - Spilled * MathF.Max( 0f, SpillLoss ), 0f, 1f );

		var fills = new float[count];
		var sum = 0f;
		for ( var i = 0; i < count; i++ )
		{
			fills[i] = Math.Clamp( kept * count - i, 0f, 1f );
			if ( fills[i] < 0.02f ) fills[i] = 0f;
			sum += fills[i];
		}

		// all spilled: one thin tray still comes out (a batch always makes at least a bag)
		if ( sum <= 0f ) { fills[0] = 0.05f; sum = 0.05f; }

		var made = 0;
		for ( var i = 0; i < count; i++ )
		{
			if ( fills[i] <= 0f ) continue;
			if ( MethTray.Spawn( this, TableSpot( i, count ), fills[i], units * fills[i] / sum, Purity ) is not null ) made++;
		}
		return made;
	}

	void StartPouring()
	{
		Stage = MethLabState.Pouring;
		TrayTotal = Trays;
		Tilt = 0f;
		Poured = 0f;
		Spilled = 0f;
	}

	// ---- host: presses ----

	/// <summary>E on an empty or loading lab: the next supply the presser has goes in.</summary>
	void AddSupply( PlayerData data, Connection caller )
	{
		// still pouring the last one in, or all three in and the shake about to start
		if ( Stage == MethLabState.Loading && _sinceSupply < MathF.Max( 0f, LoadSeconds ) ) return;
		if ( SupplyCount >= DrugCatalog.MethSupplies.Length ) return;

		// trays pile up if they're never cracked: a cap on what one player has out
		if ( Stage == MethLabState.Empty && FullProcess )
		{
			var out_ = MethTray.CountOwned( caller );
			var max = Math.Max( 1, MaxTrays );
			if ( out_ + Trays > max )
			{
				Tell( caller, "block", Color.Orange, $"You have {out_} meth trays out (at most {max}). Crack and bag them first.", 4f );
				return;
			}
		}

		var need = Math.Max( 1, SuppliesPerBatch );
		var supplies = DrugCatalog.MethSupplies;
		var pick = -1;
		var missing = new List<string>();
		for ( var i = 0; i < supplies.Length; i++ )
		{
			if ( HasSupply( i ) ) continue;
			if ( pick < 0 && data.CountInPockets( supplies[i] ) >= need ) pick = i;
			else missing.Add( ItemCatalog.TitleOf( supplies[i] ) );
		}

		if ( pick < 0 )
		{
			Tell( caller, "block", Color.Orange, $"You need {need} {CookStation.JoinAnd( missing )}. Buy them in the M menu (Shop, Drugs).", 4f );
			return;
		}

		if ( Stage == MethLabState.Empty )
		{
			ResetBatch();
			Stage = MethLabState.Loading;
		}

		data.TakeFromPockets( supplies[pick], need );
		Supplies |= 1 << pick;
		SupplyPours++;
		_sinceSupply = 0;

		if ( SupplyCount >= supplies.Length )
			Log.Info( $"[Drugs] {data.SteamId} {data.DisplayName} loaded a meth batch" );
	}

	/// <summary>Host: mixed (or loaded, with no shake step); the heat game starts (<see cref="UpdateProcess"/>).</summary>
	void StartCook()
	{
		Stage = MethLabState.Cooking;
		_sinceSmell = 0;
		if ( Owner is { } owner )
			Tell( owner, "science", Color.Green, $"Mixed. Hold E to heat it and keep it at {(int)BandLow}-{(int)BandHigh}°. Too hot and it burns.", 5f );
	}

	/// <summary>The presser shakes the flask this hard (degrees a second of side-to-side mouse). Re-sent while held; stops after 0.6 s.</summary>
	[Rpc.Host]
	public void RequestShake( float speed )
	{
		var caller = Rpc.Caller;
		if ( caller is null || _broken || GameObject.IsDestroyed || Stage != MethLabState.Mixing ) return;

		var data = PlayerData.For( caller );
		var player = data.IsValid() ? data.Player : null;
		if ( !player.IsValid() || player.Health <= 0 || player.IsDowned || data.IsJailed ) return;
		if ( player.WorldPosition.Distance( WorldPosition ) > UseReach + 50f ) return;
		if ( CitySystem.IsOfficer( data ) || !DrugCatalog.IsMethCook( data ) || !GameObject.HasAccess( caller ) ) return;

		_holder = caller;
		_holdFor = 0.6f;
		_shakeSpeed = Math.Clamp( speed, 0f, 5000f );
	}

	// ---- the presser's machine: the shake ----

	/// <summary>Side-to-side strokes of the mouse while shaking: when each ended and how far it went (degrees).</summary>
	readonly List<(float At, float Degrees)> _strokes = new();
	int _shakeDirection;
	float _shakeTravel;
	RealTimeSince _sinceShakeSent;

	/// <summary>On the presser's machine: how hard they're shaking right now (degrees a second), for the HUD.</summary>
	public static float LocalShakeSpeed { get; private set; }

	/// <summary>The lab the local player is shaking, if any.</summary>
	public static MethLab LocalShaking { get; private set; }

	const float StrokeWindow = 0.6f;

	float MeasureShake()
	{
		var now = RealTime.Now;
		_strokes.RemoveAll( x => now - x.At > StrokeWindow );
		var sum = 0f;
		foreach ( var stroke in _strokes ) sum += stroke.Degrees;
		return sum / StrokeWindow;
	}

	/// <summary>While shaking, the mouse moves the flask, not the view: side-to-side strokes are measured and the turn dropped.</summary>
	void Local.IPlayerEvents.OnCameraMove( ref Angles angles )
	{
		if ( !_holding || Stage != MethLabState.Mixing ) return;

		var yaw = angles.yaw;
		if ( MathF.Abs( yaw ) > 0.01f )
		{
			var direction = MathF.Sign( yaw );
			if ( direction != _shakeDirection )
			{
				// a turn back: the stroke that ended counts if it was more than a twitch
				if ( _shakeDirection != 0 && _shakeTravel >= 1.5f ) _strokes.Add( (RealTime.Now, _shakeTravel) );
				_shakeDirection = direction;
				_shakeTravel = 0f;
			}
			_shakeTravel += MathF.Abs( yaw );
		}

		angles = default;
	}

	/// <summary>Presser's machine, each frame of the hold while mixing: measure and tell the host.</summary>
	void PressingShake()
	{
		LocalShaking = this;
		LocalShakeSpeed = MeasureShake();
		if ( _sinceShakeSent < 0.15f ) return;
		_sinceShakeSent = 0;
		RequestShake( LocalShakeSpeed );
	}

	void StopShake()
	{
		_strokes.Clear();
		_shakeDirection = 0;
		_shakeTravel = 0f;
		if ( LocalShaking == this )
		{
			LocalShaking = null;
			LocalShakeSpeed = 0f;
		}
	}

	// ---- the presser's machine ----

	/// <summary>The use prompt while the gauge shows: just what E does now.</summary>
	string ShortPrompt( PlayerData data )
	{
		switch ( State )
		{
			case MethLabState.Empty:
			case MethLabState.Loading:
				var next = NextSupply;
				return next < 0 ? "E: add supplies" : $"E: add {ItemCatalog.TitleOf( DrugCatalog.MethSupplies[next] ).ToLowerInvariant()}";
			case MethLabState.Mixing: return "Hold E: shake";
			case MethLabState.Cooking: return "Hold E: heat";
			case MethLabState.Pouring: return "Hold E: pour";
			case MethLabState.Done: return "E: bag it";
			default: return "Meth lab";
		}
	}

	/// <summary>On the owner's machine: how many of an item the last pocket snapshot holds (for the HUD's checklist).</summary>
	public static int OwnCount( PlayerData data, string id )
	{
		if ( !data.IsValid() ) return 0;
		var count = 0;
		for ( var slot = 0; slot < PlayerData.PocketSlots; slot++ )
		{
			var pocket = data.GetOwnPocket( slot );
			if ( pocket is not null && string.Equals( pocket.Id, id, StringComparison.OrdinalIgnoreCase ) ) count += pocket.Count;
		}
		return count;
	}

	// ---- /drugtest ----

	public const string DebugSteps = "load|shake|cook|pour|cool|rack|cooled|crack|bag|empty";

	/// <summary>
	/// Host, /drugtest step: puts this lab (and its trays) at the start of a step, the steps before it done cleanly.
	/// Returns what happened, or null for an unknown step. The tray steps clear this lab's trays first and make new ones:
	/// cool (hot, on the table), rack (on the rack, 90% cool), cooled (on the rack, cold), crack (cold, on the table:
	/// E smashes), bag (shards on the table).
	/// </summary>
	internal string DebugStep( string name )
	{
		var purity = Loaded ? Purity : 1f;
		var spilled = Loaded ? Spilled : 0f;
		var middle = (BandLow + BandHigh) * 0.5f;

		void Clear()
		{
			OnFire = false;
			foreach ( var tray in Scene.GetAll<MethTray>().Where( x => x.IsValid() && (x.HostLab == this || x.WorldPosition.Distance( WorldPosition ) < 200f) ).ToList() )
				tray.Remove();
			ResetBatch();
			Purity = purity;
		}

		switch ( name )
		{
			case "empty" or "reset":
				Clear();
				Purity = 1f;
				Temperature = Ambient;
				return "Empty (its trays cleared).";

			case "load" or "loading":
				Clear();
				Stage = MethLabState.Loading;
				Supplies = 1;
				SupplyPours++;
				return "Loading: one supply in.";

			case "shake" or "mix" or "mixing":
				Clear();
				Supplies = 7;
				StartMixing();
				return "Mixing: hold E on it and move the mouse side to side.";

			case "cook" or "cooking":
				Clear();
				Supplies = 7;
				Temperature = middle;
				Stage = MethLabState.Cooking;
				_sinceSmell = 0;
				return "Cooking, in the band.";

			case "pour" or "pouring":
				Clear();
				Supplies = 7;
				Temperature = middle;
				Progress = 1f;
				if ( !FullProcess ) { Stage = MethLabState.Done; BatchYield = ComputeYield(); return $"Done ({BatchYield} bags): bongo.meth.full_process is 0."; }
				StartPouring();
				return "Pouring: hold E to tip the flask.";

			case "cool" or "cooling" or "rack" or "cooled" or "crack" or "cracking" or "smash" or "bag" or "done":
			{
				Clear();
				Spilled = spilled;
				if ( !FullProcess )
				{
					Supplies = 7;
					Progress = 1f;
					Stage = MethLabState.Done;
					BatchYield = ComputeYield();
					return $"Done ({BatchYield} bags): bongo.meth.full_process is 0.";
				}

				var onRack = name is "rack" or "cooled";
				var cooled = name switch { "cool" or "cooling" => 0f, "rack" => 0.9f, _ => 1f };
				var count = Trays;
				var units = Math.Max( 1, Yield ) * Math.Clamp( 1f - Spilled * MathF.Max( 0f, SpillLoss ), 0f, 1f ) / count;
				var slots = RackSlots;
				for ( var i = 0; i < count; i++ )
				{
					var spot = onRack && i < slots.Count ? slots[i + Math.Min( 1, slots.Count - count )].Position : TableSpot( i, count );
					var tray = MethTray.Spawn( this, spot, 1f, units, Purity, cooled );
					if ( tray is not null && name is "bag" or "done" )
					{
						tray.HitsPerSheet = Math.Clamp( CrackHits, 1, 10 );
						tray.Hits = tray.HitsPerSheet;
						tray.Cracked = true;
					}
				}

				return name switch
				{
					"cool" or "cooling" => $"{count} hot trays on the table: carry them to the rack.",
					"rack" => $"{count} trays on the rack, 90% cool.",
					"cooled" => $"{count} cold trays on the rack: carry them to the table.",
					"crack" or "cracking" or "smash" => $"{count} cold trays on the table: E (or a crowbar) smashes them.",
					_ => $"{count} trays of shards on the table: E bags them.",
				};
			}
		}

		return null;
	}
}
