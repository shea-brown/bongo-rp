using Bongo.RP.UI;
using Sandbox.UI;

/// <summary>
/// Prints money into itself until it's full; use collects it. Anyone can shoot it to pieces; the owner isn't
/// told (2026-12-03: you find out when you come back), admins see it in the log. Police hold use on it to
/// seize it while printers are illegal (Crime/CrimeSystem.Printers.cs). Bought from the roleplay menu shop.
/// Ported from sousou63/DarkRP (MIT).
///
/// bongo (2026-12-14, docs/jobs-crime-and-trade.md, "Built: printer upgrades and racks"): the owner's E opens
/// <see cref="PrinterPanel"/> (collect, power, upgrades, rack); anyone else's E still collects. Printing makes heat
/// (MoneyPrinter.Heat.cs: smoke, then fire, then it breaks with its cash); the upgrades and racks are
/// MoneyPrinter.Upgrades.cs and <see cref="PrinterRack"/>. Every number is a convar in <see cref="PrinterRules"/>.
/// </summary>
public sealed partial class MoneyPrinter : Component, Component.IPressable, IPhysgunEvent, Component.IDamageable
{
	const string DestroyEffectPrefabPath = "entities/particles/fx_sparks.prefab";

	List<TextRenderer> _labels = new();
	ModelRenderer _baseRenderer;
	ModelRenderer _fanRenderer;
	GameObject _fanObject;
	float _printProgress;
	bool _destroyedByDamage;

	[Property, Group( "Damage" ), Range( 1, 500 ), Sync( SyncFlags.FromHost )]
	public float Health { get; set; } = 100.0f;

	[Property, Group( "Damage" ), Range( 1, 500 )]
	public float MaxHealth { get; set; } = 100.0f;

	[Property, Sync( SyncFlags.FromHost ), Change( nameof( OnDefinitionPathChanged ) )]
	public string DefinitionPath { get; set; }

	[Property, Sync( SyncFlags.FromHost ), Change( nameof( OnStoredMoneyChanged ) )]
	public int StoredMoney { get; set; }

	/// <summary>Switched off by its owner from the panel: doesn't print, only cools.</summary>
	[Sync( SyncFlags.FromHost )] public bool Paused { get; set; }

	MoneyPrinterDefinition Definition => MoneyPrinterDefinition.Get( DefinitionPath );

	/// <summary>The tier's shop price (0 without a definition).</summary>
	public int Price => Definition?.Price ?? 0;

	/// <summary>What it's worth to the police: its price plus every upgrade bought for it.</summary>
	public int Value => Price + Math.Max( 0, UpgradeSpent );

	public string Title => Definition?.Title ?? "Printer";

	public Connection Owner => GameObject.GetComponent<Ownable>()?.Owner;

	/// <summary>This machine's player owns it (opens the panel rather than collecting).</summary>
	public bool IsMineLocal => Owner is { } owner && owner == Connection.Local;

	// ---- what it prints (every peer) ----

	/// <summary>Money each print adds: <see cref="PrinterRules.PrintAmount"/>, or the tier's own when that's 0.</summary>
	public int PrintAmount => PrinterRules.PrintAmount > 0 ? PrinterRules.PrintAmount : Math.Max( 1, Definition?.MoneyPerTick ?? 1 );

	/// <summary>How much it holds before it stops, with its Capacity upgrade.</summary>
	public int MaxStored
	{
		get
		{
			var baseCap = PrinterRules.Capacity > 0 ? PrinterRules.Capacity : Math.Max( 1, Definition?.MaxStoredMoney ?? 1 );
			return Math.Max( 1, (int)MathF.Round( baseCap * (1f + Math.Max( 0f, PrinterRules.CapacityBonus ) / 100f * CapacityLevel) ) );
		}
	}

	/// <summary>Print speed against the tier's own: overclock and the rack bonus.</summary>
	public float SpeedScale => 1f + Math.Max( 0f, PrinterRules.OverclockSpeed ) / 100f * OverclockLevel
		+ (IsRacked ? Math.Max( 0f, PrinterRules.RackPrintBonus ) / 100f : 0f);

	/// <summary>Seconds between prints right now.</summary>
	public float Interval => MathF.Max( 0.5f, (Definition?.Interval ?? 20f) / MathF.Max( 0.1f, SpeedScale ) );

	public bool IsFull => StoredMoney >= MaxStored;

	/// <summary>Printing right now: on, not burning, not full.</summary>
	public bool IsPrinting => Definition is not null && !Paused && !OnFire && !IsFull;

	/// <summary>Money a minute while it prints.</summary>
	public float PerMinute => PrintAmount * 60f / Interval;

	// bongo crime: an officer's hold to seize it, on the officer's own machine (the host checks again)
	bool _seizeHolding;
	bool _seizeSent;
	RealTimeSince _seizeSince;

	static Player GetPlayer( IPressable.Event e ) => e.Source.IsValid() ? e.Source.GameObject.Root.GetComponent<Player>() : null;

	static bool IsSeizer( Player player ) => player.IsValid() && !player.IsDowned && CrimeSystem.CanSeizePrinters( player.PlayerData );

	float SeizeProgress => _seizeHolding ? Math.Clamp( _seizeSince / CrimeSystem.SeizeHoldSeconds, 0f, 1f ) : 0f;

	/// <summary>"$340 of $1,500, heat 62% (warm). Overclock 2, Cooling 1", for tooltips and the panel.</summary>
	public string StatusLine()
	{
		var stored = StoredMoney > 0 ? MoneyFormatter.Format( StoredMoney ) : "Empty";
		var state = OnFire ? "ON FIRE" : Paused ? "switched off" : IsFull ? "full" : $"heat {(int)Heat}% ({PrinterRules.HeatWord( Heat, OnFire )})";
		var upgrades = UpgradeSummary();
		return $"{stored} of {MoneyFormatter.Format( MaxStored )}, {state}{(upgrades.Length > 0 ? $". {upgrades}" : "")}";
	}

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e )
	{
		if ( Definition is not { } definition )
			return null;

		if ( OnFire )
			return new IPressable.Tooltip( "Printer ON FIRE", "local_fire_department", $"{definition.Title} burns out in {(int)MathF.Ceiling( FireLeft )} s, with its cash." );

		var stored = StoredMoney > 0 ? MoneyFormatter.Format( StoredMoney ) : "Empty";
		if ( IsSeizer( GetPlayer( e ) ) )
		{
			return new IPressable.Tooltip( "Seize printer", "local_police", _seizeHolding
				? $"{RobberyHold.ProgressBar( SeizeProgress )} {definition.Title}: {stored}"
				: $"Hold to seize. {definition.Title}: {stored}, goes to the city" );
		}

		if ( IsMineLocal )
			return new IPressable.Tooltip( "Your printer", "print", $"{definition.Title}: {StatusLine()}. E: open" );

		return new IPressable.Tooltip( "Collect", "$", $"{definition.Title}: {StatusLine()}, {HealthPercent:0}%" );
	}

	bool IPressable.CanPress( IPressable.Event e ) => !OnFire && (StoredMoney > 0 || IsMineLocal || IsSeizer( GetPlayer( e ) ));

	void IPhysgunEvent.OnPhysgunGrab( IPhysgunEvent.GrabEvent e )
	{
		// only the owner moves it
		var owner = GameObject.GetComponent<Ownable>()?.Owner;
		if ( owner is not null && e.Grabber != owner )
			e.Cancelled = true;
	}

	bool IPressable.Press( IPressable.Event e )
	{
		_seizeHolding = false;
		_seizeSent = false;

		if ( IsSeizer( GetPlayer( e ) ) )
		{
			_seizeHolding = true;
			_seizeSince = 0;
			return true;
		}

		// bongo: the owner gets the panel (collect, upgrades, power, rack)
		if ( IsMineLocal && PrinterPanel.Current is { } panel )
		{
			panel.OpenPrinter( this );
			return true;
		}

		CollectMoney( e.Source.GameObject );
		return true;
	}

	bool IPressable.Pressing( IPressable.Event e )
	{
		if ( _seizeHolding && !_seizeSent && _seizeSince >= CrimeSystem.SeizeHoldSeconds )
		{
			_seizeSent = true;
			GetPlayer( e )?.RequestSeizePrinter( GameObject );
		}

		return _seizeHolding;
	}

	void IPressable.Release( IPressable.Event e )
	{
		_seizeHolding = false;
		_seizeSent = false;
	}

	/// <summary>Host, from CrimeSystem.TrySeizePrinter: the printer is taken apart, its cash with it.</summary>
	internal bool Seize()
	{
		if ( !Networking.IsHost || _destroyedByDamage || GameObject.IsDestroyed )
			return false;

		_destroyedByDamage = true;
		StoredMoney = 0;
		PlayDestroyEffects( WorldPosition );
		GameObject.Destroy();
		return true;
	}

	protected override void OnStart()
	{
		CacheComponents();
		ApplyDefinition();
		RefreshLabels();
		_printProgress = 0;
		_heat = Heat;
	}

	protected override void OnUpdate()
	{
		ApplyRackedPhysics();

		if ( Networking.IsHost && IsRacked )
			FollowRack();

		if ( Definition is null )
			return;

		UpdateEffects();

		if ( !_fanObject.IsValid() )
			return;

		// the fan runs while it prints, faster when overclocked
		if ( IsPrinting )
			_fanObject.LocalRotation *= Rotation.FromAxis( Vector3.Left, -900.0f * SpeedScale * Time.Delta );
	}

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost || _destroyedByDamage || GameObject.IsDestroyed || Definition is not { } definition )
			return;

		var dt = Time.Delta;
		if ( dt <= 0f ) return;

		if ( IsRacked && !CurrentRack.IsValid() )
			LeaveRack();

		if ( OnFire )
		{
			FireLeft = MathF.Max( 0f, FireLeft - dt );
			if ( FireLeft <= 0f )
				BurnOut();
			return;
		}

		if ( IsPrinting )
		{
			_printProgress += dt / Interval;
			if ( _printProgress >= 1f )
			{
				_printProgress = 0f;
				StoredMoney = Math.Min( MaxStored, StoredMoney + PrintAmount );
			}
		}

		UpdateHeat( dt );
	}

	void OnDefinitionPathChanged( string oldPath, string newPath )
	{
		ApplyDefinition();
		RefreshLabels();
	}

	void OnStoredMoneyChanged( int oldAmount, int newAmount ) => RefreshLabels();

	[Rpc.Host]
	void CollectMoney( GameObject presserObject )
	{
		if ( StoredMoney <= 0 || !presserObject.IsValid() || OnFire )
			return;

		var player = presserObject.Root.GetComponent<Player>();
		if ( !player.IsValid() || !player.PlayerData.IsValid() )
			return;

		// bongo: only the presser themselves, from close by
		if ( Rpc.Caller is { } caller && player.Network.Owner != caller )
			return;

		GiveTo( player );
	}

	/// <summary>Host: the presser (E) or the owner (the panel, MoneyPrinter.Upgrades.cs) takes the cash in it.</summary>
	void GiveTo( Player player )
	{
		if ( !Networking.IsHost || StoredMoney <= 0 || OnFire || !player.IsValid() || !player.PlayerData.IsValid() )
			return;
		if ( player.WorldPosition.Distance( WorldPosition ) > PrinterRules.UseReach + 50f )
			return;

		var collected = StoredMoney;
		StoredMoney = 0;
		player.PlayerData.GiveMoney( collected );

		if ( player.Network.Owner is { } owner )
			Notices.SendNotice( owner, "$", Color.Green, $"Collected {MoneyFormatter.Format( collected )} from the printer.", 3 );

		if ( player.Network.Owner != Owner )
			Log.Info( $"[Crime] {player.PlayerData.SteamId} {player.RpName} took {collected} from {Title} owned by {Owner?.DisplayName ?? "nobody"}" );

		PlayCollectEffects();
	}

	/// <summary>Host: hands the cash in it to <paramref name="data"/> (the rack's Collect all). Returns how much.</summary>
	internal int TakeAll( PlayerData data )
	{
		if ( !Networking.IsHost || !data.IsValid() || StoredMoney <= 0 || OnFire ) return 0;

		var collected = StoredMoney;
		StoredMoney = 0;
		data.GiveMoney( collected );
		return collected;
	}

	void IDamageable.OnDamage( in DamageInfo damage )
	{
		if ( !Networking.IsHost || _destroyedByDamage || GameObject.IsDestroyed || damage.Damage <= 0.0f )
			return;

		Health = MathF.Max( 0.0f, Health - damage.Damage );
		if ( Health > 0.0f )
			return;

		DestroyFromDamage( damage );
	}

	/// <summary>Host: damage that hit its rack where this printer sits.</summary>
	internal void TakeDamage( in DamageInfo damage ) => ((IDamageable)this).OnDamage( damage );

	void DestroyFromDamage( in DamageInfo damage )
	{
		_destroyedByDamage = true;

		var ownerConnection = GameObject.GetComponent<Ownable>()?.Owner;
		var attacker = damage.Attacker?.Root.GetComponent<Player>();

		// bongo crime: no notice to the owner (2026-12-03); the full line for admins
		var attackerText = attacker.IsValid() ? $"{(long)(attacker.Network.Owner?.SteamId ?? default)} {attacker.RpName}" : "something";
		Log.Info( $"[Crime] {Title} at {WorldPosition} owned by {ownerConnection?.DisplayName ?? "nobody"} destroyed by {attackerText}, {StoredMoney} in it" );

		if ( attacker.IsValid() && attacker.Network.Owner is not null && attacker.Network.Owner != ownerConnection )
			Notices.SendNotice( attacker.Network.Owner, "warning", Color.Green, "Printer destroyed.", 2 );

		PlayDestroyEffects( WorldPosition );
		GameObject.Destroy();
	}

	[Rpc.Broadcast]
	void PlayCollectEffects()
	{
		if ( Application.IsDedicatedServer )
			return;

		Sound.Play( "sounds/ui/ui.spawn.sound", WorldPosition );
	}

	[Rpc.Broadcast]
	static async void PlayDestroyEffects( Vector3 position )
	{
		if ( Application.IsDedicatedServer )
			return;

		Sound.Play( "sounds/ui/ui.undo.sound", position );

		var effectPrefab = GameObject.GetPrefab( DestroyEffectPrefabPath );
		if ( effectPrefab is null )
			return;

		var effect = effectPrefab.Clone( new CloneConfig { Transform = new Transform( position, Rotation.Identity ), StartEnabled = true } );
		effect.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		await GameTask.DelaySeconds( 2.0f );
		effect?.Destroy();
	}

	void CacheComponents()
	{
		_baseRenderer = GameObject.GetComponent<ModelRenderer>();
		_fanObject = GameObject.Children.FirstOrDefault( x => x.Name == "fan" );
		_fanRenderer = _fanObject?.GetComponent<ModelRenderer>();
		_labels = GameObject.GetComponentsInChildren<TextRenderer>( true ).Where( x => x.IsValid() ).ToList();
	}

	void ApplyDefinition()
	{
		if ( Definition is not { } definition )
			return;

		if ( _baseRenderer.IsValid() ) _baseRenderer.Tint = definition.Tint;
		if ( _fanRenderer.IsValid() ) _fanRenderer.Tint = definition.Tint;
	}

	float HealthPercent => MaxHealth <= 0.0f ? 0.0f : (Health / MaxHealth * 100.0f).Clamp( 0.0f, 100.0f );

	void RefreshLabels()
	{
		if ( _labels.Count == 0 )
			CacheComponents();

		var text = $"${MoneyFormatter.FormatCompact( StoredMoney )}";
		foreach ( var label in _labels )
		{
			if ( !label.IsValid() ) continue;

			var scope = label.TextScope;
			if ( scope.Text == text ) continue;

			scope.Text = text;
			label.TextScope = scope;
		}
	}

	public static int CountOwned( Connection owner )
	{
		if ( owner is null || Game.ActiveScene is null )
			return 0;

		return Game.ActiveScene.GetAllComponents<MoneyPrinter>()
			.Count( x => x.IsValid() && x.GameObject.GetComponent<Ownable>()?.Owner == owner );
	}

	/// <summary>Host: places a printer of this tier on whatever the player is looking at.</summary>
	public static bool TrySpawn( Player owner, MoneyPrinterDefinition definition )
	{
		if ( !Networking.IsHost || !owner.IsValid() || definition?.Prefab is null )
			return false;

		var eyes = owner.EyeTransform;
		var trace = Game.SceneTrace.Ray( eyes.Position, eyes.Position + eyes.Forward * 200.0f )
			.IgnoreGameObjectHierarchy( owner.GameObject )
			.WithoutTags( "player" )
			.Run();

		var up = trace.Normal.Length.AlmostEqual( 0.0f ) ? Vector3.Up : trace.Normal;
		var forward = Vector3.Cross( Vector3.Cross( up, -eyes.Forward ).Normal, up ).Normal;
		if ( forward.Length.AlmostEqual( 0.0f ) )
			forward = owner.WorldRotation.Forward.WithZ( 0 ).Normal;

		var spawnTransform = new Transform( trace.EndPosition + up * 12.0f, Rotation.LookAt( forward, up ) );

		var dropped = GameObject.Clone( definition.Prefab.ResourcePath, new CloneConfig { Transform = spawnTransform, StartEnabled = false } );

		var printer = dropped.GetComponent<MoneyPrinter>( true );
		if ( !printer.IsValid() )
		{
			dropped.Destroy();
			return false;
		}

		printer.DefinitionPath = definition.ResourcePath;
		printer.StoredMoney = 0;
		printer.Health = printer.MaxHealth;
		printer.RackSlot = -1;

		dropped.Tags.Add( "removable" );
		Ownable.Set( dropped, owner.Network.Owner );
		dropped.Enabled = true;
		dropped.NetworkSpawn();

		return true;
	}
}
