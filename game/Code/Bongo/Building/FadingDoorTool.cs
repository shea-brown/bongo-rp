/// <summary>
/// bongo.game: the Fading Door tool (docs/base-building.md). Click a prop or building block you own to make it a
/// <see cref="FadingDoor"/> with the settings here (click a door again to update it), right click to make it an
/// ordinary prop again, R to test it. Wire it to a keypad with the Keypad tool's link step, or to anything with
/// Sandbox's hold-C wiring (its "Open" input).
/// </summary>
[Icon( "door_sliding" )]
[Title( "#tool.name.fading_door" )]
[ClassName( "fadingdoor" )]
[Group( "#tool.group.building" )]
public sealed class FadingDoorTool : ToolMode
{
	// the same names and types as FadingDoor's settings, so WriteConfiguration/ApplyConfiguration carry them over

	[Property, Title( "#fadingdoor.setting.mode" ), Order( 0 )]
	public FadingDoorMode Mode { get; set; } = FadingDoorMode.Timed;

	[Property, Range( 0f, 60f ), Step( 0.5f ), ShowIf( nameof( Mode ), FadingDoorMode.Timed )]
	[Title( "#fadingdoor.setting.open_time" ), Description( "#fadingdoor.setting.open_time.description" ), Order( 1 )]
	public float OpenTime { get; set; } = 4f;

	[Property, Title( "#fadingdoor.setting.reversed" ), Description( "#fadingdoor.setting.reversed.description" ), Order( 2 )]
	public bool Reversed { get; set; }

	[Property, Title( "#fadingdoor.setting.look" ), Order( 3 )]
	public FadingDoorLook Look { get; set; } = FadingDoorLook.Ghost;

	[Property, Title( "#fadingdoor.setting.owner_use" ), Description( "#fadingdoor.setting.owner_use.description" ), Order( 4 )]
	public bool OwnerCanUse { get; set; } = true;

	public override string Description => "#tool.hint.fading_door.description";

	FadingDoor _hovered;
	HighlightOutline _outline;

	protected override void OnStart()
	{
		base.OnStart();

		RegisterAction( ToolInput.Primary, () => _hovered.IsValid() ? "#tool.hint.fading_door.update" : "#tool.hint.fading_door.make", OnMake );
		RegisterAction( ToolInput.Secondary, () => _hovered.IsValid() ? "#tool.hint.fading_door.remove" : null, OnRemove );
		RegisterAction( ToolInput.Reload, () => _hovered.IsValid() ? "#tool.hint.fading_door.test" : null, OnTest );
	}

	public override ToolStatus? Status
	{
		get
		{
			if ( !_hovered.IsValid() ) return null;

			var mode = _hovered.Mode == FadingDoorMode.Toggle ? "Toggle" : $"Timed, {_hovered.OpenTime:0.#} s";
			var state = _hovered.IsOpen ? "Open" : "Closed";
			return new ToolStatus( $"Fading door: {state}", _hovered.Reversed ? $"{mode}, reversed" : mode );
		}
	}

	public override void OnControl()
	{
		var select = TraceSelect();
		var root = select.IsValid() ? select.GameObject.Root : null;
		var door = root.IsValid() ? root.GetComponent<FadingDoor>() : null;

		// someone else's door looks like any prop here, so the tool can't be used to find them
		if ( door.IsValid() && !BaseBuilding.LocalIsOwnerOrFriend( door.OwnerSteamId ) ) door = null;

		IsValidState = select.IsValid() && CanBeDoor( root );

		if ( door != _hovered || (door.IsValid() && !_outline.IsValid()) )
		{
			_hovered = door;
			if ( door.IsValid() )
			{
				if ( !_outline.IsValid() ) _outline = ObjectHighlight.Create( GameObject );
				_outline.Show( door.GameObject, HighlightStyle.Hovered );
			}
			else
			{
				_outline?.Hide();
			}
		}

		base.OnControl();
	}

	protected override void OnDisabled()
	{
		base.OnDisabled();
		_outline?.Destroy();
		_outline = null;
		_hovered = null;
	}

	/// <summary>A prop or building block, not the map, a player, a car or a keypad.</summary>
	static bool CanBeDoor( GameObject root )
	{
		if ( !root.IsValid() || IsWorldObject( root ) || root.Tags.Has( "player" ) || root.FindPlayer().IsValid() ) return false;
		if ( root.GetComponent<FourWheelVehicle>().IsValid() || root.GetComponent<Keypad>().IsValid() ) return false;
		if ( !root.GetComponent<Prop>().IsValid() && !root.GetComponent<BuilderProp>().IsValid() ) return false;
		return root.GetComponentInChildren<Collider>().IsValid();
	}

	void OnMake()
	{
		var select = TraceSelect();
		if ( !select.IsValid() || !CanBeDoor( select.GameObject.Root ) ) return;

		MakeDoor( select.GameObject, WriteConfiguration<FadingDoor>() );
		ShootEffects( select );
	}

	void OnRemove()
	{
		var select = TraceSelect();
		if ( !_hovered.IsValid() || !select.IsValid() ) return;

		RemoveDoor( select.GameObject );
		ShootEffects( select );
	}

	void OnTest()
	{
		var select = TraceSelect();
		if ( !_hovered.IsValid() || !select.IsValid() ) return;

		TestDoor( select.GameObject );
		ShootEffects( select );
	}

	// ---- host ----

	[Rpc.Host( NetFlags.OwnerOnly )]
	void MakeDoor( GameObject target, string configuration )
	{
		if ( !target.IsValid() || !CanTarget( target ) ) return;

		var root = target.Root;
		if ( !CanBeDoor( root ) ) return;

		var caller = Rpc.Caller;
		var existing = root.GetComponent<FadingDoor>();
		if ( existing.IsValid() )
		{
			if ( !FireToolAction( ToolInput.Primary, updatingExisting: true ) ) return;

			ApplyConfiguration( existing, configuration );
			existing.SettingsChanged();
			root.Network.Refresh();
			BaseBuilding.Tell( caller, "door_sliding", Color.White, "Fading door updated." );
			FirePostToolAction( ToolInput.Primary );
			return;
		}

		var owner = PropProtection.OwnerOf( root ) ?? (long)caller.SteamId;
		if ( !FadingDoor.CheckLimit( Scene, caller, owner ) ) return;
		if ( !FireToolAction( ToolInput.Primary ) ) return;

		var door = root.Components.Create<FadingDoor>();
		door.OwnerSteamId = owner;
		door.CaptureLook();
		ApplyConfiguration( door, configuration );
		root.Network.Refresh();

		BaseBuilding.Tell( caller, "door_sliding", Color.Green, "Fading door made. Link a keypad to it with the Keypad tool (R on the keypad, then R here), or press E on it.", 5f );
		FirePostToolAction( ToolInput.Primary );
	}

	[Rpc.Host( NetFlags.OwnerOnly )]
	void RemoveDoor( GameObject target )
	{
		if ( !target.IsValid() || !CanTarget( target ) ) return;

		var door = target.Root.GetComponent<FadingDoor>();
		if ( !door.IsValid() ) return;
		if ( !FireToolAction( ToolInput.Secondary ) ) return;

		door.Remove();
		BaseBuilding.Tell( Rpc.Caller, "door_sliding", Color.White, "It's an ordinary prop again." );
		FirePostToolAction( ToolInput.Secondary );
	}

	[Rpc.Host( NetFlags.OwnerOnly )]
	void TestDoor( GameObject target )
	{
		if ( !target.IsValid() || !CanTarget( target ) ) return;

		var door = target.Root.GetComponent<FadingDoor>();
		if ( !door.IsValid() ) return;
		if ( !FireToolAction( ToolInput.Reload ) ) return;

		door.Trigger();
		FirePostToolAction( ToolInput.Reload );
	}
}
