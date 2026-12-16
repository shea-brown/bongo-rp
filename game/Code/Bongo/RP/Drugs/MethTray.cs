using Sandbox.UI;

/// <summary>
/// bongo.game: a tray of poured meth, a real networked prop (docs/crime-launch-plan.md, "Hands-on meth").
/// 2026-12-14: "this is a little too easy ... just having to press E and have it be done for you ... in games in the past
/// ... the trays pop out, you have to grab it with the gravity gun and move it over to this other station", and "the
/// trays that go on the rack are way too small".
///
/// The lab's pour ends with its trays on the table as props (<see cref="Spawn"/>), owned by the cook. Carry one with E
/// (Sandbox's hold-to-carry) or the physgun. Let it go near a free shelf of a lab's cooling rack and it snaps onto the
/// rails (<see cref="MethLab.RackSnap"/>); it cools there in <see cref="MethLab.CoolSeconds"/>, and anywhere else at
/// <see cref="MethLab.TableCool"/> of that speed, keeping its progress either way. Cooled, set it on a lab's table: E (or a
/// melee hit) is a hammer blow, <see cref="MethLab.CrackHits"/> to a sheet; a crowbar or fists on a tray that's only part
/// cooled cracks it early for purity (<see cref="MethLab.EarlyCrackLoss"/>). Shards: E bags its share of the batch.
///
/// Guarded while it's on a rack, on a lab's table, or in its owner's hands: prop protection as for other RP props.
/// Anywhere else it's loose contraband: tagged <see cref="PropProtection.OpenTag"/>, so anyone can carry it or physgun it
/// (and it becomes theirs), or bag its shards. Police E seizes a tray (<see cref="MethLab.TrayBounty"/>), wherever it is.
///
/// E on a tray goes to <see cref="ICarryEvent.OnCarryGrab"/> (it isn't an IPressable, so Sandbox's carry stays the
/// default): for the police, a cooled tray on a table, or shards, the carry is cancelled and the press sent to the host.
/// Everything is the host's; peers draw the tray, sheet, cracks, shards and steam and play the sounds from synced state.
/// </summary>
public sealed class MethTray : Component, ICarryEvent, IPhysgunEvent, Component.IDamageable
{
	/// <summary>A tray: 38 by 30 (to rest across a rack shelf's rails, inside its posts), 2.4 deep. See MethLab.Rack.cs.</summary>
	public static readonly Vector3 Size = new( 38f, 30f, 2.4f );

	const float Mass = 3f;
	const float UseReach = 160f;

	// ---- state (host truth, synced) ----

	/// <summary>0 to 1: how full this tray's sheet is.</summary>
	[Sync( SyncFlags.FromHost )] public float Fill { get; set; }

	/// <summary>0 to 1: how cool the sheet is.</summary>
	[Sync( SyncFlags.FromHost )] public float Cooled { get; set; }

	[Sync( SyncFlags.FromHost )] public float Purity { get; set; } = 1f;

	/// <summary>Bags this tray makes at full purity (its share of the batch's yield, less what was spilled).</summary>
	[Sync( SyncFlags.FromHost )] public float Units { get; set; } = 1f;

	[Sync( SyncFlags.FromHost )] public int Hits { get; set; }
	[Sync( SyncFlags.FromHost )] public int HitsPerSheet { get; set; }

	/// <summary>Smashed into shards: E bags it.</summary>
	[Sync( SyncFlags.FromHost )] public bool Cracked { get; set; }

	[Sync( SyncFlags.FromHost )] public bool OnRack { get; set; }

	/// <summary>Resting level on a lab's table.</summary>
	[Sync( SyncFlags.FromHost )] public bool OnTable { get; set; }

	/// <summary>Not guarded: anyone may take it (<see cref="PropProtection.OpenTag"/>).</summary>
	[Sync( SyncFlags.FromHost )] public bool Loose { get; set; }

	/// <summary>The early-crack purity cost has been taken.</summary>
	[Sync( SyncFlags.FromHost )] public bool CrackedEarly { get; set; }

	public int Bags => Math.Max( 1, (int)MathF.Round( Units * Math.Clamp( Purity, 0.2f, 1f ) ) );

	public bool Cold => Cooled >= 1f;

	public bool ReadyToCrack => !Cracked && Cold && OnTable;

	public Connection Owner => GameObject.GetComponent<Ownable>()?.Owner;

	/// <summary>Seconds until cold where it is now.</summary>
	public float CoolSecondsLeft
	{
		get
		{
			var speed = OnRack ? 1f : Math.Clamp( MethLab.TableCool, 0f, 1f );
			if ( speed <= 0f ) return float.PositiveInfinity;
			return (1f - Cooled) * MathF.Max( 1f, MethLab.CoolSeconds ) / speed;
		}
	}

	/// <summary>Purity a crack right now would cost (0 once cold).</summary>
	public float EarlyCrackCost => Cold || CrackedEarly ? 0f : (1f - Cooled) * Math.Clamp( MethLab.EarlyCrackLoss, 0f, 1f );

	public bool CanCrackEarly => Cooled >= Math.Clamp( MethLab.EarlyCrackMin, 0f, 1f );

	// host only
	internal MethLab HostLab;
	internal int HostSlot = -1;
	bool _broken;
	bool _toldCold;
	RealTimeSince _sincePlace = 999f;
	RealTimeSince _sinceHit = 999f;
	RealTimeSince _sinceTooHot = 999f;

	// ---- spawning and finding ----

	/// <summary>Host: a tray of this lab's batch at a spot in the lab's space (its base centre), owned by the lab's owner.</summary>
	internal static MethTray Spawn( MethLab lab, Vector3 localSpot, float fill, float units, float purity, float cooled = 0f )
	{
		if ( !Networking.IsHost || !lab.IsValid() ) return null;

		var go = lab.Scene.CreateObject( false );
		go.Name = "Meth tray";
		go.WorldPosition = lab.WorldTransform.PointToWorld( localSpot );
		go.WorldRotation = lab.WorldRotation;
		go.Tags.Add( "removable" );

		var collider = go.Components.Create<BoxCollider>();
		collider.Center = new Vector3( 0f, 0f, Size.z * 0.5f );
		collider.Scale = Size;
		collider.Surface = Surface.FindByName( "metal" );

		var body = go.Components.Create<Rigidbody>();
		body.MassOverride = Mass;

		if ( lab.Owner is { } owner ) Ownable.Set( go, owner );

		var tray = go.Components.Create<MethTray>();
		tray.Fill = Math.Clamp( fill, 0f, 1f );
		tray.Units = MathF.Max( 0.2f, units );
		tray.Purity = Math.Clamp( purity, 0.2f, 1f );
		tray.Cooled = Math.Clamp( cooled, 0f, 1f );

		go.Enabled = true;
		go.NetworkSpawn();
		return tray;
	}

	public static int CountOwned( Connection owner )
	{
		if ( owner is null || Game.ActiveScene is null ) return 0;
		return Game.ActiveScene.GetAll<MethTray>().Count( x => x.IsValid() && x.Owner == owner );
	}

	/// <summary>Host: the trays on this lab's rack or table.</summary>
	internal static List<MethTray> AtLab( MethLab lab ) =>
		Game.ActiveScene is null ? new() : Game.ActiveScene.GetAll<MethTray>().Where( x => x.IsValid() && x.HostLab == lab ).ToList();

	/// <summary>On this peer: the tray the local player carries or looks at, for the HUD.</summary>
	public static MethTray FindLocalFocus()
	{
		var player = Player.FindLocalPlayer();
		if ( !player.IsValid() || Game.ActiveScene is null ) return null;

		if ( player.GetComponent<PlayerCarry>()?.Held?.Root?.GetComponent<MethTray>() is { } carried && carried.IsValid() )
			return carried;

		var eyes = player.EyeTransform;
		var tr = Game.ActiveScene.Trace.Ray( eyes.Position, eyes.Position + eyes.Forward * 180f )
			.IgnoreGameObjectHierarchy( player.GameObject )
			.Run();
		return tr.Hit && tr.GameObject.IsValid() ? tr.GameObject.Root.GetComponent<MethTray>() : null;
	}

	// ---- host: ticking ----

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost || IsProxy || _broken || GameObject.IsDestroyed ) return;

		if ( _sincePlace > 0.1f )
		{
			_sincePlace = 0;
			UpdatePlacement();
		}

		if ( Cracked || Cold ) return;

		var speed = OnRack ? 1f : Math.Clamp( MethLab.TableCool, 0f, 1f );
		Cooled = MathF.Min( 1f, Cooled + Time.Delta * speed / MathF.Max( 1f, MethLab.CoolSeconds ) );

		if ( Cold && !_toldCold )
		{
			_toldCold = true;
			Tell( Owner, "ac_unit", Color.Green, "A meth tray has cooled. Set it on the lab table and press E to smash it.", 4f );
		}
	}

	/// <summary>Who's holding it (E-carry or physgun), or null.</summary>
	Player HeldBy()
	{
		var carry = Scene.GetAll<PlayerCarry>().FirstOrDefault( x => x.IsValid() && x.Held.IsValid() && x.Held.Root == GameObject );
		if ( carry is not null ) return carry.Player;
		return Scene.GetAll<Physgun>().FirstOrDefault( x => x.IsValid() && x.IsGrabbing( GameObject ) )?.Owner;
	}

	/// <summary>Host: whether it rests on a rack shelf or a lab's table, and whether it's guarded.</summary>
	void UpdatePlacement()
	{
		MethLab lab = null;
		var slot = -1;
		var onTable = false;
		var holder = HeldBy();

		if ( holder is null )
		{
			foreach ( var candidate in Scene.GetAll<MethLab>() )
			{
				if ( !candidate.IsValid() || candidate.WorldPosition.Distance( WorldPosition ) > 160f ) continue;

				var up = candidate.WorldRotation.Inverse * WorldRotation.Up;
				if ( up.z < 0.9f ) continue;

				var local = candidate.WorldTransform.PointToLocal( WorldPosition );
				var slots = MethLab.RackSlots;
				for ( var i = 0; i < slots.Count; i++ )
				{
					var d = local - slots[i].Position;
					if ( MathF.Abs( d.x ) <= 5f && MathF.Abs( d.y ) <= 4f && MathF.Abs( d.z ) <= 2.5f )
					{
						lab = candidate;
						slot = i;
						break;
					}
				}
				if ( lab is not null ) break;

				var table = MethLab.TableBox;
				if ( local.x >= table.Mins.x && local.x <= table.Maxs.x && local.y >= table.Mins.y && local.y <= table.Maxs.y
					&& local.z >= table.Maxs.z - 2f && local.z <= table.Maxs.z + 3f )
				{
					lab = candidate;
					onTable = true;
					break;
				}
			}
		}

		HostLab = lab;
		HostSlot = slot;
		if ( OnRack != (slot >= 0) ) OnRack = slot >= 0;
		if ( OnTable != onTable ) OnTable = onTable;

		var owner = Owner;
		var guarded = OnRack || OnTable || (owner is not null && holder is not null && holder.Network.Owner == owner);
		var loose = !guarded;
		if ( Loose != loose ) Loose = loose;
		if ( loose ) GameObject.Tags.Add( PropProtection.OpenTag );
		else GameObject.Tags.Remove( PropProtection.OpenTag );
	}

	/// <summary>Host: let go near a free rack shelf, it snaps onto the rails (racks of labs its owner may use).</summary>
	void TrySnap()
	{
		if ( !Networking.IsHost || Cracked || _broken || !MethLab.HasRack ) return;

		var owner = Owner;
		var centre = WorldPosition + WorldRotation.Up * (Size.z * 0.5f);
		var reach = MathF.Max( 0f, MethLab.RackSnap );
		var others = Scene.GetAll<MethTray>().Where( x => x.IsValid() && x != this && x.HostSlot >= 0 ).ToList();

		MethLab bestLab = null;
		Transform best = default;
		var bestDistance = reach;

		foreach ( var lab in Scene.GetAll<MethLab>() )
		{
			if ( !lab.IsValid() || lab.WorldPosition.Distance( WorldPosition ) > 250f ) continue;
			if ( owner is not null && !PropProtection.CanTouch( owner, lab.GameObject ) ) continue;

			var slots = MethLab.RackSlots;
			for ( var i = 0; i < slots.Count; i++ )
			{
				if ( others.Any( x => x.HostLab == lab && x.HostSlot == i ) ) continue;

				var world = lab.WorldTransform.ToWorld( slots[i] );
				var distance = (world.Position + world.Rotation.Up * (Size.z * 0.5f)).Distance( centre );
				if ( distance >= bestDistance ) continue;

				bestDistance = distance;
				best = world;
				bestLab = lab;
			}
		}

		if ( bestLab is null ) return;

		WorldPosition = best.Position;
		WorldRotation = best.Rotation;
		if ( GameObject.GetComponent<Rigidbody>() is { } body )
		{
			body.Velocity = Vector3.Zero;
			body.AngularVelocity = Vector3.Zero;
		}

		_sincePlace = 999f;
		UpdatePlacement();
	}

	/// <summary>
	/// On the carrier's own machine: carried (E) close to a lab's rack, the tray lets go of itself and the host's drop
	/// snaps it onto the nearest free shelf (2026-12-14: "they should just snap into place whenever they get close
	/// enough ... have it pull it out of your hand").
	/// </summary>
	void AutoRack()
	{
		if ( Cracked || !MethLab.HasRack ) return;
		if ( Player.FindLocalPlayer() is not { } me || me.GetComponent<PlayerCarry>() is not { } carry ) return;
		if ( carry.IsProxy || carry.Held != GameObject ) return;
		if ( _sinceAutoRack < 0.5f ) return;

		var reach = MathF.Max( 0f, MethLab.RackSnap ) * AutoRackShare;
		var centre = WorldPosition + WorldRotation.Up * (Size.z * 0.5f);
		foreach ( var lab in Scene.GetAll<MethLab>() )
		{
			if ( !lab.IsValid() || lab.WorldPosition.Distance( WorldPosition ) > 250f ) continue;
			foreach ( var slot in MethLab.RackSlots )
			{
				var world = lab.WorldTransform.ToWorld( slot );
				if ( (world.Position + world.Rotation.Up * (Size.z * 0.5f)).Distance( centre ) > reach ) continue;

				_sinceAutoRack = 0;
				carry.Drop();
				return;
			}
		}
	}

	/// <summary>How close a carried tray must come, as a share of <see cref="MethLab.RackSnap"/>, before it lets go.</summary>
	const float AutoRackShare = 0.6f;
	RealTimeSince _sinceAutoRack = 999f;

	void ICarryEvent.OnCarryDrop( Player player, bool thrown )
	{
		if ( !thrown ) TrySnap();
	}

	void IPhysgunEvent.OnPhysgunDrop() => TrySnap();

	void ICarryEvent.OnCarryPickup( Player player )
	{
		if ( Networking.IsHost && player.IsValid() ) TakeIfLoose( player.Network.Owner );
	}

	void IPhysgunEvent.OnPhysgunGrab( IPhysgunEvent.GrabEvent e )
	{
		if ( Networking.IsHost && !e.Cancelled ) TakeIfLoose( e.Grabber );
	}

	/// <summary>Host: someone picked up a loose tray that wasn't theirs: it's theirs now.</summary>
	void TakeIfLoose( Connection taker )
	{
		var owner = Owner;
		if ( !Loose || taker is null || taker == owner ) return;

		Ownable.Set( GameObject, taker );
		Log.Info( $"[Drugs] {taker.DisplayName} took a meth tray owned by {owner?.DisplayName}" );
		Tell( owner, "warning", Color.Orange, "Someone took one of your meth trays.", 4f );
	}

	// ---- E on a tray ----

	enum TrayAction { None, Seize, Crack, Bag }

	TrayAction ActionFor( PlayerData data )
	{
		if ( !data.IsValid() ) return TrayAction.None;
		if ( CitySystem.IsOfficer( data ) ) return TrayAction.Seize;
		if ( Cracked ) return TrayAction.Bag;
		if ( ReadyToCrack && DrugCatalog.IsMethCook( data ) ) return TrayAction.Crack;
		return TrayAction.None;
	}

	void ICarryEvent.OnCarryGrab( PlayerCarryEvent e )
	{
		var player = e.Player;
		if ( !player.IsValid() || ActionFor( player.PlayerData ) == TrayAction.None ) return;

		// not a carry: the press is ours. On the presser's machine send it; on the host re-checking a remote carry, just refuse.
		e.Cancelled = true;
		if ( !player.IsProxy ) RequestUse();
	}

	[Rpc.Host]
	public void RequestUse()
	{
		var caller = Rpc.Caller;
		var data = PlayerData.For( caller );
		var player = data.IsValid() ? data.Player : null;
		if ( !player.IsValid() || player.Health <= 0 || player.IsDowned || data.IsJailed || _broken || GameObject.IsDestroyed ) return;
		if ( player.WorldPosition.Distance( WorldPosition ) > UseReach ) return;

		switch ( ActionFor( data ) )
		{
			case TrayAction.Seize:
				Seize( data );
				return;

			case TrayAction.Bag:
				Bag( data, caller );
				return;

			case TrayAction.Crack:
				if ( !PropProtection.CanTouch( caller, GameObject ) ) return; // it says whose it is
				Hit( caller );
				return;
		}
	}

	/// <summary>Host: one hammer blow; the last of a sheet breaks it into shards.</summary>
	void Hit( Connection by )
	{
		if ( Cracked || _sinceHit < 0.12f ) return;
		_sinceHit = 0;

		if ( HitsPerSheet <= 0 ) HitsPerSheet = Math.Clamp( MethLab.CrackHits, 1, 10 );
		Hits++;
		if ( Hits < HitsPerSheet ) return;

		Cracked = true;
		Log.Info( $"[Drugs] A meth tray owned by {Owner?.DisplayName} was cracked: {Bags} bags, purity {Purity:P0}" );
		Tell( by, "science", Color.Green, $"Shards: {Bags} bags ({(int)MathF.Round( Purity * 100f )}% pure). E on the tray to bag them.", 4f );
	}

	void Bag( PlayerData data, Connection caller )
	{
		var mine = PropProtection.CanTouch( caller, GameObject );
		if ( !mine && !(MethLab.StealBatch && CrimeSystem.IsCriminal( data )) )
			return; // prop protection told them whose it is

		var count = Bags;
		if ( !Contraband.CanGive( data, DrugCatalog.Meth, count ) )
		{
			Tell( caller, "block", Color.Orange, "Your pockets are full." );
			return;
		}

		Contraband.Give( data, DrugCatalog.Meth, count );
		_broken = true;

		var owner = Owner;
		var stealing = owner is not null && owner != caller;
		Log.Info( $"[Drugs] {data.SteamId} {data.DisplayName} bagged {count} meth from a tray{(stealing ? $" owned by {owner.DisplayName}" : "")}" );
		Tell( caller, "science", Color.Green, $"Bagged {count} meth (pockets, I). Sell it to the drug buyer: /dealer.", 4f );
		if ( stealing )
			Tell( owner, "warning", Color.Orange, "Someone bagged one of your meth trays.", 4f );

		GameObject.Destroy();
	}

	void Seize( PlayerData officer )
	{
		_broken = true;
		var bounty = Math.Max( 0, MethLab.TrayBounty );
		if ( bounty > 0 ) officer.GiveMoney( bounty );

		Log.Info( $"[Drugs] {officer.SteamId} {officer.DisplayName} seized a meth tray owned by {Owner?.DisplayName} (bounty {bounty})" );
		Tell( officer.Network.Owner, "gavel", Color.Green, bounty > 0 ? $"Meth tray seized: +{MoneyFormatter.Format( bounty )}." : "Meth tray seized.", 3f );
		Tell( Owner, "warning", Color.Red, "Police seized one of your meth trays.", 4f );

		CookStation.PlayBreakEffects( WorldPosition );
		GameObject.Destroy();
	}

	/// <summary>Host: gone without a seizure notice or bounty (the lab was seized with it, /drugtest).</summary>
	internal void Remove()
	{
		_broken = true;
		GameObject.Destroy();
	}

	/// <summary>A crowbar or fists on a tray resting on a lab's table: a hammer blow (cracking it early if it's only part cooled).</summary>
	void IDamageable.OnDamage( in DamageInfo damage )
	{
		if ( !Networking.IsHost || _broken || Cracked || !OnTable ) return;
		if ( damage.Tags is null || !damage.Tags.Has( DamageTags.Melee ) ) return;

		var player = damage.Attacker.IsValid() ? damage.Attacker.FindPlayer() : null;
		var by = player?.Network.Owner;
		var data = player?.PlayerData;
		if ( by is null || !data.IsValid() || !DrugCatalog.IsMethCook( data ) || !PropProtection.CanTouch( by, GameObject ) ) return;

		if ( !Cold )
		{
			if ( !CanCrackEarly )
			{
				if ( _sinceTooHot > 2f )
				{
					_sinceTooHot = 0;
					Tell( by, "ac_unit", Color.Orange, $"Still too hot to crack. About {(int)MathF.Ceiling( CoolSecondsLeft )} s to go (faster on the rack).", 3f );
				}
				return;
			}

			if ( !CrackedEarly )
			{
				var cost = EarlyCrackCost;
				Purity = MathF.Max( 0.2f, Purity - cost );
				CrackedEarly = true;
				Tell( by, "science", Color.Yellow, $"Cracked it warm: -{(int)MathF.Round( cost * 100f )}% purity.", 3f );
			}
		}

		Hit( by );
	}

	static void Tell( Connection to, string icon, Color color, string text, float seconds = 3f )
	{
		if ( to is not null ) Notices.SendNotice( to, icon, color, text, seconds );
	}

	// ---- every peer: looks and sounds ----

	MethTrayView.View _view;
	Material _flat;
	GameObject _smoke;
	ParticleEffect _smokeEffect;
	bool _smokeFailed;
	SoundHandle _steam;
	bool _seen;
	bool _lastOnRack;
	int _lastHits;

	protected override void OnStart()
	{
		if ( Application.IsDedicatedServer ) return;
		_flat = Material.Load( MethTrayView.FlatMaterial );
		_view = MethTrayView.Build( GameObject, "Tray view", _flat );
	}

	protected override void OnUpdate()
	{
		AutoRack();

		if ( Application.IsDedicatedServer || _view is null ) return;

		var colour = Color.Lerp( MethTrayView.HotTint, MethTrayView.CrystalTint, Cooled );
		var hps = Math.Max( 1, HitsPerSheet > 0 ? HitsPerSheet : MethLab.CrackHits );
		MethTrayView.Apply( _view, Fill, colour, Cracked ? hps : Hits, hps, Cracked, GameObject.Id.GetHashCode(), _flat );

		var volume = Math.Clamp( MethLab.SoundVolume, 0f, 1f );
		var centre = WorldPosition + WorldRotation.Up * 2f;

		// steam off a hot sheet
		var hot = !Cracked && Cooled < 0.8f;
		SetSmoke( hot ? 3f + 10f * (1f - Cooled / 0.8f) : 0f );
		var steam = !Cracked && Cooled < 0.7f ? 0.6f * (1f - Cooled / 0.7f) : 0f;
		MethLabVisual.Loop( ref _steam, MethLabVisual.SteamSound, steam > 0.01f && volume > 0f, centre, volume * steam, 1f );

		if ( !_seen )
		{
			_seen = true;
			_lastOnRack = OnRack;
			_lastHits = Hits;
			return;
		}

		if ( OnRack != _lastOnRack )
		{
			if ( OnRack && !Cracked )
				MethLabVisual.OneShot( MethLabVisual.SizzleSound, centre, volume * (1f - 0.7f * Cooled) );
			_lastOnRack = OnRack;
		}

		if ( Hits != _lastHits )
		{
			if ( Hits > _lastHits && Hits - _lastHits <= 2 )
				MethLabVisual.OneShot( Hits >= hps ? MethLabVisual.ShatterSound : MethLabVisual.CrackSound, centre, volume );
			_lastHits = Hits;
		}
	}

	void SetSmoke( float rate )
	{
		if ( _smokeFailed || (rate <= 0f && !_smoke.IsValid()) ) return;

		if ( !_smoke.IsValid() )
		{
			_smoke = GameObject.Clone( MethLabVisual.SmokePrefab, new CloneConfig { Parent = GameObject, Transform = new Transform( Vector3.Up * 3f ), StartEnabled = false } );
			_smokeEffect = _smoke.IsValid() ? _smoke.GetComponentInChildren<ParticleEffect>( true ) : null;
			if ( !_smokeEffect.IsValid() )
			{
				_smoke?.Destroy();
				_smoke = null;
				_smokeFailed = true;
				return;
			}

			_smoke.Name = "Tray steam";
			_smoke.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
			_smoke.NetworkMode = NetworkMode.Never;
			_smokeEffect.MaxParticles = 16; // the 970-class player spec: several trays may steam at once
			_smokeEffect.Lifetime = new ParticleFloat( 2f, 3.5f );
			_smokeEffect.Brightness = MethLabVisual.SmokeBrightness;
			_smokeEffect.Tint = new Color( 0.97f, 0.97f, 0.97f );
			foreach ( var renderer in _smoke.GetComponentsInChildren<ParticleSpriteRenderer>( true ) ) renderer.Shadows = false;
			foreach ( var sphere in _smoke.GetComponentsInChildren<ParticleSphereEmitter>( true ) ) sphere.Radius = 10f;
			_smoke.Enabled = true;
		}

		foreach ( var emitter in _smoke.GetComponentsInChildren<ParticleEmitter>( true ) )
		{
			emitter.Rate = rate;
			emitter.Enabled = rate > 0f;
		}
	}

	void StopSounds()
	{
		if ( _steam is not null && _steam.IsValid() && !_steam.IsStopped ) _steam.Stop( 0.2f );
		_steam = null;
	}

	protected override void OnDisabled()
	{
		StopSounds();
		base.OnDisabled();
	}

	protected override void OnDestroy()
	{
		StopSounds();
		base.OnDestroy();
	}
}

/// <summary>
/// Draws a meth tray from tinted engine cubes, on this peer only (never networked): a shallow steel pan, the sheet in it,
/// a crack line per hammer blow, shards once it breaks. Used by the tray props (<see cref="MethTray"/>) and by the lab
/// while it pours (<see cref="MethLabVisual"/>), so the two look the same when one becomes the other.
/// </summary>
public static class MethTrayView
{
	public const string FlatMaterial = "materials/default/white.vmat";

	public static readonly Color TrayTint = new( 0.42f, 0.44f, 0.47f );
	public static readonly Color HotTint = new( 0.96f, 0.86f, 0.62f );
	public static readonly Color CrystalTint = new( 0.6f, 0.82f, 1f );
	static readonly Color CrackTint = new( 0.16f, 0.24f, 0.34f );

	const float Rim = 0.6f;
	const float BaseThickness = 0.4f;

	public sealed class View
	{
		public GameObject Root;
		public GameObject Sheet;
		public readonly List<GameObject> Cracks = new();
		public GameObject Shards;
	}

	static Vector3 Half => MethTray.Size * 0.5f;

	public static GameObject Child( string name, GameObject parent )
	{
		var go = parent.Scene.CreateObject();
		go.Name = name;
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		go.NetworkMode = NetworkMode.Never;
		go.SetParent( parent, false );
		go.LocalTransform = global::Transform.Zero;
		return go;
	}

	public static GameObject Box( string name, GameObject parent, Vector3 position, Vector3 size, Color tint, Material flat, Rotation? rotation = null )
	{
		var go = Child( name, parent );
		go.LocalPosition = position;
		go.LocalRotation = rotation ?? Rotation.Identity;
		go.LocalScale = size / Model.Cube.Bounds.Size;
		var renderer = go.Components.Create<ModelRenderer>();
		renderer.Model = Model.Cube;
		renderer.Tint = tint;
		if ( flat is not null ) renderer.MaterialOverride = flat;
		return go;
	}

	/// <summary>A tray under <paramref name="parent"/>, its base centre at the parent's origin.</summary>
	public static View Build( GameObject parent, string name, Material flat )
	{
		var view = new View { Root = Child( name, parent ) };
		var size = MethTray.Size;
		var half = Half;

		Box( "Tray base", view.Root, new Vector3( 0f, 0f, BaseThickness * 0.5f ), new Vector3( size.x, size.y, BaseThickness ), TrayTint, flat );
		Box( "Tray rim", view.Root, new Vector3( 0f, half.y - Rim * 0.5f, size.z * 0.5f ), new Vector3( size.x, Rim, size.z ), TrayTint, flat );
		Box( "Tray rim", view.Root, new Vector3( 0f, -half.y + Rim * 0.5f, size.z * 0.5f ), new Vector3( size.x, Rim, size.z ), TrayTint, flat );
		Box( "Tray rim", view.Root, new Vector3( half.x - Rim * 0.5f, 0f, size.z * 0.5f ), new Vector3( Rim, size.y, size.z ), TrayTint, flat );
		Box( "Tray rim", view.Root, new Vector3( -half.x + Rim * 0.5f, 0f, size.z * 0.5f ), new Vector3( Rim, size.y, size.z ), TrayTint, flat );

		view.Sheet = Box( "Tray sheet", view.Root, new Vector3( 0f, 0f, BaseThickness + 0.2f ), new Vector3( size.x - 2f, size.y - 2f, 0.3f ), HotTint, flat );
		view.Sheet.Enabled = false;
		return view;
	}

	/// <summary>Shows the sheet at a fill and colour, <paramref name="blows"/> crack lines, or shards when broken.</summary>
	public static void Apply( View view, float fill, Color colour, int blows, int hitsPerSheet, bool broken, int seed, Material flat )
	{
		if ( view?.Root is not { } root || !root.IsValid() ) return;
		var half = Half;
		var hps = Math.Max( 1, hitsPerSheet );

		if ( view.Sheet.IsValid() )
		{
			var visible = fill > 0.01f && !broken;
			view.Sheet.Enabled = visible;
			if ( visible )
			{
				var thick = 0.2f + 1.1f * Math.Clamp( fill, 0f, 1f );
				view.Sheet.LocalPosition = new Vector3( 0f, 0f, BaseThickness + thick * 0.5f );
				view.Sheet.LocalScale = new Vector3( (half.x - Rim) * 2f, (half.y - Rim) * 2f, thick ) / Model.Cube.Bounds.Size;
				var renderer = view.Sheet.GetComponent<ModelRenderer>();
				if ( renderer.IsValid() && renderer.Tint != colour ) renderer.Tint = colour;
			}
		}

		// a crack line per blow
		var lines = broken ? 0 : Math.Clamp( blows, 0, hps - 1 );
		while ( view.Cracks.Count < lines )
		{
			var random = new System.Random( seed ^ ((view.Cracks.Count + 1) * 104729) );
			var yaw = (float)random.NextDouble() * 180f;
			var offset = new Vector3( ((float)random.NextDouble() - 0.5f) * half.x, ((float)random.NextDouble() - 0.5f) * half.y, 0f );
			var length = MathF.Min( half.x, half.y ) * (1.4f + (float)random.NextDouble() * 0.6f);
			view.Cracks.Add( Box( "Sheet crack", root, offset + Vector3.Up * (BaseThickness + 1.4f), new Vector3( length, 0.35f, 0.15f ), CrackTint, flat, Rotation.FromYaw( yaw ) ) );
		}
		while ( view.Cracks.Count > lines )
		{
			var last = view.Cracks[^1];
			if ( last.IsValid() ) last.Destroy();
			view.Cracks.RemoveAt( view.Cracks.Count - 1 );
		}

		if ( broken && !view.Shards.IsValid() )
			view.Shards = MakeShards( root, fill, seed, flat );
		else if ( !broken && view.Shards.IsValid() )
		{
			view.Shards.Destroy();
			view.Shards = null;
		}
	}

	static GameObject MakeShards( GameObject parent, float fill, int seed, Material flat )
	{
		var root = Child( "Sheet shards", parent );
		var random = new System.Random( seed ^ 99 );
		var half = Half;
		var count = fill < 0.3f ? 6 : 14;
		for ( var k = 0; k < count; k++ )
		{
			var size = new Vector3( 2.5f + (float)random.NextDouble() * 3.5f, 2f + (float)random.NextDouble() * 2.5f, 0.5f + (float)random.NextDouble() * 0.5f );
			var position = new Vector3(
				((float)random.NextDouble() - 0.5f) * (half.x * 2f - 6f),
				((float)random.NextDouble() - 0.5f) * (half.y * 2f - 6f),
				BaseThickness + size.z * 0.5f + (float)random.NextDouble() * 0.3f );
			var rotation = Rotation.From( ((float)random.NextDouble() - 0.5f) * 30f, (float)random.NextDouble() * 360f, ((float)random.NextDouble() - 0.5f) * 30f );
			var shade = 0.88f + (float)random.NextDouble() * 0.12f;
			Box( "Shard", root, position, size, new Color( CrystalTint.r * shade, CrystalTint.g * shade, CrystalTint.b ), flat, rotation );
		}
		return root;
	}
}
