/// <summary>How a fading door answers its trigger.</summary>
public enum FadingDoorMode
{
	/// <summary>Opens while the trigger is on, then stays open for the open time.</summary>
	[Title( "#fadingdoor.option.timed" )]
	Timed,

	/// <summary>Each trigger flips it: open, then closed.</summary>
	[Title( "#fadingdoor.option.toggle" )]
	Toggle
}

/// <summary>What an open fading door looks like.</summary>
public enum FadingDoorLook
{
	/// <summary>A see-through dissolve (about a quarter left).</summary>
	[Title( "#fadingdoor.option.ghost" )]
	Ghost,

	/// <summary>Barely there.</summary>
	[Title( "#fadingdoor.option.faint" )]
	Faint,

	/// <summary>Gone while open.</summary>
	[Title( "#fadingdoor.option.hidden" )]
	Hidden
}

/// <summary>
/// bongo.game: a fading door (docs/base-building.md). Put on a prop or building block by the Fading Door tool.
/// When triggered it lets everything through, players, bullets and cars (its colliders off on every machine,
/// from the host's synced <see cref="IsOpen"/>), and fades to a see-through dissolve (the prop's tint alpha,
/// set on the host like the Colour tool does, so it reaches everyone and Sandbox's opaque fade does the rest).
/// It closes again after the open time, but never on a player or a car standing in it: it waits until they've
/// left.
///
/// Triggers: its "Open" signal input (a keypad, Sandbox's button, anything wired with the Keypad tool's link
/// step or the hold-C wiring), E from its owner and those they share props with (if <see cref="OwnerCanUse"/>),
/// and E from staff on any fading door (the staff override). While open it's frozen in place, so an unfrozen
/// prop doesn't fall through the floor with no collision.
/// </summary>
// No [Pip]: in the hold-C overlay a fading door's pip looks like any prop's, so raiders can't spot doors at a glance.
[Title( "#entity.name.fading_door" ), Icon( "door_sliding" )]
public sealed class FadingDoor : Component, Component.IPressable
{
	[Title( "Fading Door Limit" ), Group( "Gameplay" ), ServerSettings.Section( "Visitors" ), Order( 60 ), Range( -1, 256 ), Step( 1 )]
	[ConVar( "bongo.limit.fading_doors", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Fading doors each player may have (staff aren't limited). -1 = unlimited. Keypads count as entities (bongo.visitor.limit.entities)." )]
	public static int MaxPerPlayer { get; set; } = 10;

	/// <summary>How long a signal pulse counts as held: a few physics ticks, so one wire going quiet for a tick doesn't flicker it.</summary>
	const float HoldGrace = 0.1f;

	/// <summary>The shortest a door opens for from E.</summary>
	const float MinUseOpenTime = 2f;

	[Property, Sync( SyncFlags.FromHost ), ClientEditable, Title( "#fadingdoor.setting.mode" ), Order( 0 )]
	public FadingDoorMode Mode { get; set; } = FadingDoorMode.Timed;

	/// <summary>Timed: seconds it stays open after the trigger lets go.</summary>
	[Property, Sync( SyncFlags.FromHost ), ClientEditable, Range( 0f, 60f ), Step( 0.5f ), ShowIf( nameof( Mode ), FadingDoorMode.Timed )]
	[Title( "#fadingdoor.setting.open_time" ), Order( 1 )]
	public float OpenTime { get; set; } = 4f;

	/// <summary>Starts open; the trigger closes it.</summary>
	[Property, Sync( SyncFlags.FromHost ), ClientEditable, Title( "#fadingdoor.setting.reversed" ), Order( 2 )]
	public bool Reversed { get; set; }

	[Property, Sync( SyncFlags.FromHost ), ClientEditable, Title( "#fadingdoor.setting.look" ), Order( 3 )]
	public FadingDoorLook Look { get; set; } = FadingDoorLook.Ghost;

	/// <summary>Its owner and the people they share props with can open it with E.</summary>
	[Property, Sync( SyncFlags.FromHost ), ClientEditable, Title( "#fadingdoor.setting.owner_use" ), Order( 4 )]
	public bool OwnerCanUse { get; set; } = true;

	/// <summary>Steam ID of the prop's owner when it was made a door.</summary>
	[Property, Sync( SyncFlags.FromHost ), Hide]
	public long OwnerSteamId { get; set; }

	/// <summary>The prop's own alpha while closed, put back when it closes.</summary>
	[Property, Hide]
	public float ClosedAlpha { get; set; } = 1f;

	/// <summary>It was unfrozen when it opened; it's frozen while open and unfrozen again when it closes.</summary>
	[Property, Hide]
	public bool UnfreezeOnClose { get; set; }

	/// <summary>Whether it's open now: no collision, faded.</summary>
	[Sync( SyncFlags.FromHost )]
	public bool IsOpen { get; private set; }

	float _heldUntil;
	bool _wasHeld;
	float _openUntil;
	bool _toggled;

	/// <summary>Colliders this machine turned off, to turn back on (and only those).</summary>
	readonly List<Collider> _disabled = new();
	bool _appliedOpen;

	public static float LookAlpha( FadingDoorLook look ) => look switch
	{
		FadingDoorLook.Faint => 0.08f,
		FadingDoorLook.Hidden => 0f,
		_ => 0.25f,
	};

	// ---- triggers ----

	/// <summary>The signal input: open while on (timed), or flip on each press (toggle).</summary>
	[SignalInput.Bool( Id = "Open", Default = true ), Title( "#fadingdoor.signal.open" )]
	public void OpenSignal( bool on )
	{
		if ( !Networking.IsHost || !on ) return;
		_heldUntil = Time.Now + HoldGrace;
	}

	/// <summary>Host: one press, as from E or the tool's test: opens it (for at least a couple of seconds), or flips a toggle door.</summary>
	public void Trigger()
	{
		if ( !Networking.IsHost ) return;

		if ( Mode == FadingDoorMode.Toggle )
			_toggled = !_toggled;
		else
			_openUntil = Time.Now + MathF.Max( OpenTime, MinUseOpenTime );
	}

	/// <summary>Host: settings changed (the tool updated it); a door no longer in toggle mode forgets its toggle.</summary>
	public void SettingsChanged()
	{
		if ( Mode != FadingDoorMode.Toggle ) _toggled = false;
	}

	protected override void OnStart()
	{
		if ( !Networking.IsHost ) return;

		// a pasted or loaded door starts closed: its saved tint may be the faded one
		if ( !IsOpen )
		{
			ApplyLook( false );
			if ( UnfreezeOnClose ) ApplyMotion( false );
		}
	}

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost ) return;

		var now = Time.Now;
		var held = now < _heldUntil;
		if ( held && !_wasHeld && Mode == FadingDoorMode.Toggle ) _toggled = !_toggled;
		_wasHeld = held;

		if ( held && Mode == FadingDoorMode.Timed ) _openUntil = MathF.Max( _openUntil, now + OpenTime );

		var active = Mode == FadingDoorMode.Toggle ? _toggled : held || now < _openUntil;
		var open = Reversed ? !active : active;
		if ( open == IsOpen ) return;

		// never close on someone: stay open until they've moved out
		if ( !open && IsBlocked() ) return;

		SetOpen( open );
	}

	protected override void OnUpdate()
	{
		if ( _appliedOpen != IsOpen ) ApplyCollision( IsOpen );
	}

	protected override void OnDestroy()
	{
		// put back any collision this machine took away; the host restores the look in Remove
		ApplyCollision( false );
	}

	// ---- host: open and close ----

	void SetOpen( bool open )
	{
		if ( open )
			ClosedAlpha = CurrentAlpha();

		IsOpen = open;
		ApplyCollision( open );
		ApplyMotion( open );
		ApplyLook( open );
	}

	/// <summary>Host: take the door off its prop, closed and solid as it was.</summary>
	public void Remove()
	{
		if ( !Networking.IsHost ) return;

		if ( IsOpen )
		{
			IsOpen = false;
			ApplyCollision( false );
			ApplyMotion( false );
		}

		ApplyLook( false );

		var root = GameObject;
		Destroy();
		if ( root.Network.Active ) root.Network.Refresh();
	}

	/// <summary>Host: remember the prop's own alpha (a Colour tool see-through stays see-through), before it first opens.</summary>
	public void CaptureLook()
	{
		if ( !IsOpen ) ClosedAlpha = CurrentAlpha();
	}

	float CurrentAlpha()
	{
		foreach ( var renderer in Renderers() )
		{
			var prop = renderer.GetComponent<Prop>();
			return prop.IsValid() ? prop.Tint.a : renderer.Tint.a;
		}

		return 1f;
	}

	IEnumerable<ModelRenderer> Renderers()
	{
		foreach ( var renderer in GameObject.GetComponentsInChildren<ModelRenderer>( true ) )
		{
			if ( renderer.GameObject.FindPlayer().IsValid() ) continue;
			yield return renderer;
		}
	}

	/// <summary>Host: fade the prop, or bring it back, through its tint as the Colour tool does, so everyone sees it.</summary>
	void ApplyLook( bool open )
	{
		var alpha = open ? ClosedAlpha * LookAlpha( Look ) : ClosedAlpha;
		var changed = false;

		foreach ( var renderer in Renderers() )
		{
			var prop = renderer.GetComponent<Prop>();
			if ( prop.IsValid() )
			{
				if ( prop.Tint.a.AlmostEqual( alpha ) ) continue;
				prop.Tint = prop.Tint.WithAlpha( alpha );
			}
			else
			{
				if ( renderer.Tint.a.AlmostEqual( alpha ) ) continue;
				renderer.Tint = renderer.Tint.WithAlpha( alpha );
			}

			changed = true;
		}

		if ( changed && GameObject.Network.Active ) GameObject.Network.Refresh();
	}

	/// <summary>Host: an open door is frozen where it is; one that was moving is let go again when it closes.</summary>
	void ApplyMotion( bool open )
	{
		var body = GameObject.GetComponent<Rigidbody>();
		if ( !body.IsValid() ) return;

		if ( open )
		{
			if ( !body.MotionEnabled ) return;
			UnfreezeOnClose = true;
			body.MotionEnabled = false;
		}
		else if ( UnfreezeOnClose )
		{
			UnfreezeOnClose = false;
			body.MotionEnabled = true;
		}
	}

	/// <summary>Every machine: colliders off while open. Players move on their own machine, so it can't be the host's alone.</summary>
	void ApplyCollision( bool open )
	{
		_appliedOpen = open;

		if ( open )
		{
			if ( _disabled.Count > 0 ) return;

			foreach ( var collider in GameObject.GetComponentsInChildren<Collider>() )
			{
				if ( collider.GameObject.FindPlayer().IsValid() ) continue;
				collider.Enabled = false;
				_disabled.Add( collider );
			}
		}
		else
		{
			foreach ( var collider in _disabled )
			{
				if ( collider.IsValid() ) collider.Enabled = true;
			}

			_disabled.Clear();
		}
	}

	/// <summary>
	/// Host: a player (alive or downed) or a car inside the door's box, so closing now would trap them. Tested in
	/// the door's own space, so a long diagonal door doesn't block everything near its bounding box.
	/// </summary>
	bool IsBlocked()
	{
		var bounds = GameObject.GetLocalBounds();
		if ( bounds.Size.Length < 0.01f ) return false;

		var transform = WorldTransform;
		var world = bounds.Transform( transform );
		var scale = transform.Scale;
		var minScale = MathF.Max( 0.01f, MathF.Min( MathF.Abs( scale.x ), MathF.Min( MathF.Abs( scale.y ), MathF.Abs( scale.z ) ) ) );

		foreach ( var player in Scene.GetAll<Player>() )
		{
			if ( !player.IsValid() || player.Health <= 0 ) continue;

			var controller = player.Controller;
			var radius = controller.IsValid() ? controller.BodyRadius : 16f;
			var height = controller.IsValid() ? controller.CurrentHeight : 72f;
			var feet = player.WorldPosition;

			var box = new BBox( feet - new Vector3( radius, radius, 0f ), feet + new Vector3( radius, radius, height ) );
			if ( !box.Overlaps( world ) ) continue;

			var grown = bounds.Grow( radius / minScale );
			for ( var i = 0; i <= 4; i++ )
			{
				var point = feet + Vector3.Up * (height * i / 4f);
				if ( grown.Contains( transform.PointToLocal( point ) ) ) return true;
			}
		}

		foreach ( var vehicle in Scene.GetAll<FourWheelVehicle>() )
		{
			if ( !vehicle.IsValid() ) continue;

			var car = vehicle.GameObject.GetBounds();
			if ( !car.Overlaps( world ) ) continue;

			var center = car.Center;
			var extent = car.Size * 0.35f;
			for ( var x = -1; x <= 1; x++ )
			for ( var y = -1; y <= 1; y++ )
			for ( var z = -1; z <= 1; z++ )
			{
				var point = center + new Vector3( extent.x * x, extent.y * y, extent.z * z );
				if ( bounds.Contains( transform.PointToLocal( point ) ) ) return true;
			}
		}

		return false;
	}

	// ---- E: the owner, their friends, and staff ----

	static Player Presser( IPressable.Event e ) => e.Source.IsValid() ? e.Source.GameObject.Root.GetComponent<Player>() : null;

	bool LocalIsOwnerOrFriend => OwnerCanUse && BaseBuilding.LocalIsOwnerOrFriend( OwnerSteamId, includeStaff: false );

	bool LocalMayUse => LocalIsOwnerOrFriend || Staff.LocalIsStaff;

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e )
	{
		var title = Mode == FadingDoorMode.Toggle && IsOpen != Reversed ? "Close" : "Open";
		return new IPressable.Tooltip( title, "door_sliding", LocalIsOwnerOrFriend ? "Fading door" : "Fading door (staff override)" );
	}

	bool IPressable.CanPress( IPressable.Event e ) => Presser( e ) is { } player && player.Health > 0 && !player.IsDowned && LocalMayUse;

	bool IPressable.Press( IPressable.Event e )
	{
		var player = Presser( e );
		if ( player.IsValid() && !player.IsProxy )
			RequestUse();

		return true;
	}

	[Rpc.Host]
	void RequestUse()
	{
		var caller = Rpc.Caller;
		if ( caller is null ) return;

		var player = Player.FindForConnection( caller );
		if ( !player.IsValid() || player.Health <= 0 || player.IsDowned ) return;

		// near it: within reach of its surface, however big the prop
		var eye = player.EyeTransform.Position;
		if ( GameObject.GetBounds().ClosestPoint( eye ).Distance( eye ) > 200f ) return;

		var staff = Staff.IsStaff( caller );
		if ( !staff && !(OwnerCanUse && BaseBuilding.IsOwnerOrFriend( OwnerSteamId, caller )) ) return;

		Trigger();

		if ( staff && (long)caller.SteamId != OwnerSteamId && !PropSharingSystem.SharesWith( OwnerSteamId, (long)caller.SteamId ) )
			Log.Info( $"[FadingDoor] staff override: {caller.DisplayName} opened a fading door of {OwnerSteamId} at {WorldPosition}" );
	}

	// ---- limits ----

	/// <summary>Host: how many fading doors this owner has.</summary>
	public static int CountFor( Scene scene, long ownerSteamId ) =>
		scene.GetAll<FadingDoor>().Count( x => x.IsValid() && x.OwnerSteamId == ownerSteamId );

	/// <summary>Host: whether <paramref name="caller"/> may make one more fading door for <paramref name="ownerSteamId"/>. Tells them when not.</summary>
	public static bool CheckLimit( Scene scene, Connection caller, long ownerSteamId )
	{
		if ( caller is null || Staff.IsStaff( caller ) || MaxPerPlayer < 0 ) return true;

		var count = CountFor( scene, ownerSteamId );
		if ( count < MaxPerPlayer ) return true;

		BaseBuilding.Tell( caller, "block", Color.Red, $"Fading door limit reached ({count}/{MaxPerPlayer})." );
		return false;
	}
}
