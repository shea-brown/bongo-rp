using Sandbox.UI;

/// <summary>
/// bongo.game: a printer's upgrades, its power switch and its place in a rack (docs/jobs-crime-and-trade.md, "Built:
/// printer upgrades and racks"). Upgrades are bought per printer from <c>PrinterPanel</c> (the owner's E), paid in
/// cash, kept until the printer goes. A racked printer has no physics and no collider of its own (the rack's collider
/// takes the use presses and the shots and hands them on), and the host holds it at its slot every frame, so the rack
/// can be moved with the printers in it.
/// </summary>
public sealed partial class MoneyPrinter
{
	[Sync( SyncFlags.FromHost )] public int CoolingLevel { get; set; }
	[Sync( SyncFlags.FromHost )] public int OverclockLevel { get; set; }
	[Sync( SyncFlags.FromHost )] public int CapacityLevel { get; set; }
	[Sync( SyncFlags.FromHost )] public bool Silenced { get; set; }

	/// <summary>Money spent on its upgrades (the police reward counts it).</summary>
	[Sync( SyncFlags.FromHost )] public int UpgradeSpent { get; set; }

	/// <summary>The rack it's in (its GameObject id), or empty.</summary>
	[Sync( SyncFlags.FromHost )] public Guid RackId { get; set; }

	/// <summary>Its slot in that rack, bottom first; -1 when loose.</summary>
	[Sync( SyncFlags.FromHost )] public int RackSlot { get; set; } = -1;

	public bool IsRacked => RackId != Guid.Empty && RackSlot >= 0;

	PrinterRack _rack;

	public PrinterRack CurrentRack
	{
		get
		{
			if ( !IsRacked ) return null;
			if ( _rack.IsValid() && _rack.GameObject.Id == RackId ) return _rack;
			_rack = Scene?.Directory.FindByGuid( RackId )?.GetComponent<PrinterRack>();
			return _rack;
		}
	}

	public int Level( PrinterUpgrade upgrade ) => upgrade switch
	{
		PrinterUpgrade.Cooling => CoolingLevel,
		PrinterUpgrade.Overclock => OverclockLevel,
		PrinterUpgrade.Capacity => CapacityLevel,
		PrinterUpgrade.Silencer => Silenced ? 1 : 0,
		_ => 0,
	};

	/// <summary>"Overclock 2, Cooling 1, Silencer" (empty with none).</summary>
	public string UpgradeSummary()
	{
		var parts = new List<string>();
		if ( OverclockLevel > 0 ) parts.Add( $"Overclock {OverclockLevel}" );
		if ( CoolingLevel > 0 ) parts.Add( $"Cooling {CoolingLevel}" );
		if ( CapacityLevel > 0 ) parts.Add( $"Capacity {CapacityLevel}" );
		if ( Silenced ) parts.Add( "Silencer" );
		if ( IsRacked ) parts.Add( "racked" );
		return string.Join( ", ", parts );
	}

	// ---- host requests (the panel) ----

	bool MayWork( Connection caller, out PlayerData data )
	{
		data = PlayerData.For( caller );
		var player = data.IsValid() ? data.Player : null;
		if ( !player.IsValid() || player.Health <= 0 || player.IsDowned || data.IsJailed || GameObject.IsDestroyed || _destroyedByDamage ) return false;
		if ( player.WorldPosition.Distance( WorldPosition ) > PrinterRules.UseReach + 60f ) return false;

		if ( Owner == caller || GameObject.HasAccess( caller ) ) return true;

		Notices.SendNotice( caller, "block", Color.Orange, "That isn't your printer.", 3 );
		return false;
	}

	[Rpc.Host]
	public void RequestUpgrade( PrinterUpgrade upgrade )
	{
		var caller = Rpc.Caller;
		if ( !MayWork( caller, out var data ) ) return;
		TryUpgrade( data, upgrade, true );
	}

	/// <summary>Host: buys the next level of <paramref name="upgrade"/> for <paramref name="data"/> (free when <paramref name="charge"/> is off, for admins).</summary>
	internal bool TryUpgrade( PlayerData data, PrinterUpgrade upgrade, bool charge )
	{
		if ( !Networking.IsHost || !data.IsValid() ) return false;
		var to = data.Network.Owner;

		if ( OnFire )
		{
			Notices.SendNotice( to, "local_fire_department", Color.Red, "It's on fire.", 3 );
			return false;
		}

		var level = Level( upgrade );
		var max = PrinterRules.MaxLevel( upgrade );
		if ( level >= max )
		{
			Notices.SendNotice( to, "block", Color.Orange, max == 0 ? $"{PrinterRules.TitleOf( upgrade )} isn't sold." : $"{PrinterRules.TitleOf( upgrade )} is already at its top level.", 3 );
			return false;
		}

		var price = charge ? PrinterRules.PriceOf( upgrade, level + 1 ) : 0;
		if ( price > 0 && !data.TryTakeMoney( price ) )
		{
			Notices.SendNotice( to, "block", Color.Red, $"You need {MoneyFormatter.Format( price )} cash.", 3 );
			return false;
		}

		switch ( upgrade )
		{
			case PrinterUpgrade.Cooling: CoolingLevel++; break;
			case PrinterUpgrade.Overclock: OverclockLevel++; break;
			case PrinterUpgrade.Capacity: CapacityLevel++; break;
			case PrinterUpgrade.Silencer: Silenced = true; break;
		}

		UpgradeSpent += price;
		Log.Info( $"[Crime] {data.SteamId} {data.DisplayName} bought {PrinterRules.TitleOf( upgrade )} {level + 1} for {Title} ({price})" );
		Notices.SendNotice( to, PrinterRules.IconOf( upgrade ), Color.Green, price > 0
			? $"{PrinterRules.TitleOf( upgrade )} {(max > 1 ? $"level {level + 1} " : "")}fitted for {MoneyFormatter.Format( price )}."
			: $"{PrinterRules.TitleOf( upgrade )} {(max > 1 ? $"level {level + 1} " : "")}fitted.", 3 );
		PlayCollectEffects();
		return true;
	}

	[Rpc.Host]
	public void RequestPower( bool on )
	{
		if ( !MayWork( Rpc.Caller, out _ ) || OnFire ) return;
		Paused = !on;
	}

	[Rpc.Host]
	public void RequestCollect()
	{
		var caller = Rpc.Caller;
		if ( !MayWork( caller, out var data ) ) return;
		GiveTo( data.Player );
	}

	/// <summary>The owner puts it in their rack nearby.</summary>
	[Rpc.Host]
	public void RequestRackIn()
	{
		var caller = Rpc.Caller;
		if ( !MayWork( caller, out _ ) || IsRacked ) return;

		if ( OnFire )
		{
			Notices.SendNotice( caller, "local_fire_department", Color.Red, "Not while it's on fire.", 3 );
			return;
		}

		var rack = PrinterRack.FindFor( Owner ?? caller, WorldPosition, PrinterRules.RackReach, needsSpace: true );
		if ( !rack.IsValid() )
		{
			Notices.SendNotice( caller, "block", Color.Orange, "No rack of yours with a free slot nearby. Buy one in the M menu (Shop, Printers).", 4 );
			return;
		}

		rack.TryAdd( this );
	}

	[Rpc.Host]
	public void RequestRackOut()
	{
		if ( !MayWork( Rpc.Caller, out _ ) || !IsRacked ) return;
		LeaveRack();
	}

	// ---- racking (host) ----

	/// <summary>Host: into <paramref name="rack"/>'s slot <paramref name="slot"/>.</summary>
	internal void EnterRack( PrinterRack rack, int slot )
	{
		if ( !Networking.IsHost || !rack.IsValid() ) return;

		_rack = rack;
		RackId = rack.GameObject.Id;
		RackSlot = slot;
		ApplyRackedPhysics();
		FollowRack();
	}

	/// <summary>Host: out of its rack, set down in front of it with physics again.</summary>
	internal void LeaveRack()
	{
		if ( !Networking.IsHost ) return;

		var rack = CurrentRack;
		var slot = RackSlot;
		RackId = Guid.Empty;
		RackSlot = -1;
		_rack = null;
		ApplyRackedPhysics();

		if ( rack.IsValid() && !rack.GameObject.IsDestroyed )
		{
			var placed = rack.OutTransform( slot );
			WorldPosition = placed.Position;
			WorldRotation = placed.Rotation;
		}

		if ( GameObject.GetComponent<Rigidbody>() is { } body && body.IsValid() )
			body.Velocity = Vector3.Zero;
	}

	/// <summary>Host: held at its slot (the rack may be moving).</summary>
	void FollowRack()
	{
		var rack = CurrentRack;
		if ( !rack.IsValid() ) return;

		var target = rack.SlotWorldTransform( RackSlot );
		var rotation = WorldRotation;
		if ( WorldPosition.DistanceSquared( target.Position ) > 0.0004f
			|| Vector3.Dot( rotation.Forward, target.Rotation.Forward ) < 0.99999f
			|| Vector3.Dot( rotation.Up, target.Rotation.Up ) < 0.99999f )
		{
			WorldPosition = target.Position;
			WorldRotation = target.Rotation;
		}
	}

	bool? _physicsRacked;

	/// <summary>Every peer: a racked printer has no collider or body of its own (the rack's takes presses and shots).</summary>
	void ApplyRackedPhysics()
	{
		var racked = IsRacked;
		if ( _physicsRacked == racked ) return;
		_physicsRacked = racked;

		foreach ( var collider in GameObject.GetComponents<Collider>( true ) )
			collider.Enabled = !racked;

		if ( GameObject.GetComponent<Rigidbody>( true ) is { } body && body.IsValid() )
			body.Enabled = !racked;
	}
}
