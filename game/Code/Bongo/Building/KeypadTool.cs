/// <summary>Which keypad output the Keypad tool's link step wires.</summary>
public enum KeypadLinkOutput
{
	[Title( "#keypad.signal.granted" )]
	Granted,
	[Title( "#keypad.signal.denied" )]
	Denied
}

/// <summary>
/// bongo.game: the Keypad tool (docs/base-building.md). Click a wall or prop to put a <see cref="Keypad"/> on it,
/// welded, with the code and hold times set here; click a keypad you own to change its code and settings. Right
/// click a keypad to copy its settings (and its code, if it's yours) into the tool. The link step wires it without
/// Sandbox's wiring view: R on a keypad, then R on a fading door (or anything with an input), and its granted (or
/// denied) output drives that thing's default input. Aiming at a keypad shows its code to its owner, the people
/// they share props with, and staff; anyone else sees stars.
/// </summary>
[Icon( "dialpad" )]
[Title( "#tool.name.keypad" )]
[ClassName( "keypadtool" )]
[Group( "#tool.group.building" )]
public sealed class KeypadTool : ToolMode
{
	/// <summary>1 to 8 digits. Only you see it here; the keypad keeps it sealed.</summary>
	[Property, Title( "#keypad.setting.code" ), Description( "#keypad.setting.code.description" ), Order( 0 )]
	public string Code { get; set; } = "";

	// the same names and types as Keypad's settings, so WriteConfiguration/ApplyConfiguration carry them over

	[Property, Range( 0.5f, 30f ), Step( 0.5f ), Title( "#keypad.setting.granted_hold" ), Description( "#keypad.setting.granted_hold.description" ), Order( 10 )]
	public float GrantedHold { get; set; } = 3f;

	[Property, Range( 0.5f, 10f ), Step( 0.5f ), Title( "#keypad.setting.denied_hold" ), Order( 11 )]
	public float DeniedHold { get; set; } = 1f;

	[Property, Title( "#keypad.setting.label" ), Description( "#keypad.setting.label.description" ), Order( 12 )]
	public string Label { get; set; } = "";

	/// <summary>The output the link step (R, R) wires.</summary>
	[Property, Title( "#keypad.setting.link_output" ), Order( 20 )]
	public KeypadLinkOutput LinkOutput { get; set; } = KeypadLinkOutput.Granted;

	public override string Description => "#tool.hint.keypad.description";

	public override IEnumerable<string> TraceIgnoreTags => IgnoreCollision;
	static readonly string[] IgnoreCollision = ["player", "collision"];

	Keypad _hovered;
	Keypad _linkFrom;
	Keypad _copyFrom;
	SelectionPoint _aim;
	HighlightOutline _outline;
	Guid _askedAbout;
	RealTimeSince _sinceAsked;

	protected override void OnStart()
	{
		base.OnStart();

		// a fresh tool gets a random code rather than an obvious one
		if ( !KeypadCodes.IsValid( Code ) )
			Code = Game.Random.Int( 0, 9999 ).ToString( "0000" );

		RegisterAction( ToolInput.Primary, () => _hovered.IsValid() ? "#tool.hint.keypad.update" : "#tool.hint.keypad.place", OnPrimary );
		RegisterAction( ToolInput.Secondary, () => _hovered.IsValid() ? "#tool.hint.keypad.copy" : null, OnCopy );
		RegisterAction( ToolInput.Reload, LinkHint, OnLink );
	}

	string LinkHint()
	{
		if ( _linkFrom.IsValid() ) return _hovered == _linkFrom ? "#tool.hint.keypad.link_cancel" : "#tool.hint.keypad.link_to";
		return _hovered.IsValid() ? "#tool.hint.keypad.link_pick" : null;
	}

	public override ToolStatus? Status
	{
		get
		{
			if ( _linkFrom.IsValid() )
				return new ToolStatus( $"Linking {_linkFrom.DisplayLabel} ({LinkOutput})", null, "R on a fading door, a light, anything with an input" );

			if ( !_hovered.IsValid() ) return null;

			var code = Keypad.TryGetRevealed( _hovered, out var revealed ) ? revealed is null ? "••••" : revealed.Length == 0 ? "not set" : revealed : "...";
			return new ToolStatus( $"Code: {code}", $"{_hovered.DisplayLabel} · granted {_hovered.GrantedHold:0.#} s" );
		}
	}

	public override void OnControl()
	{
		var select = TraceSelect();
		_aim = select;

		var keypad = select.IsValid() ? select.GameObject.Root.GetComponent<Keypad>() : null;
		IsValidState = select.IsValid() && !select.IsPlayer;

		if ( keypad != _hovered || (keypad.IsValid() && !_outline.IsValid()) )
		{
			_hovered = keypad;
			if ( keypad.IsValid() )
			{
				if ( !_outline.IsValid() ) _outline = ObjectHighlight.Create( GameObject );
				_outline.Show( keypad.GameObject, HighlightStyle.Hovered );
			}
			else
			{
				_outline?.Hide();
			}
		}

		// ask the host what code to show: once on hovering, then every second while still aimed at it
		if ( keypad.IsValid() && (_askedAbout != keypad.GameObject.Id || _sinceAsked > 1f) )
		{
			_askedAbout = keypad.GameObject.Id;
			_sinceAsked = 0;
			keypad.RequestCode();
		}

		// a copy waits for the host's answer about the code
		if ( _copyFrom.IsValid() && Keypad.TryGetRevealed( _copyFrom, out var code, 1f ) )
		{
			if ( KeypadCodes.IsValid( code ) )
			{
				Code = code;
				Sandbox.UI.Notices.AddNotice( "dialpad", Color.White, "Copied the keypad's settings and code.", 3f );
			}
			else
			{
				Sandbox.UI.Notices.AddNotice( "dialpad", Color.White, "Copied the keypad's settings. Its code is its owner's.", 3f );
			}

			_copyFrom = null;
			this.SaveCookies();
		}

		base.OnControl();

		if ( _linkFrom.IsValid() )
		{
			var end = select.IsValid() ? select.WorldPosition() : AimRay.Project( 200f );
			DebugOverlay.Line( _linkFrom.WorldPosition, end, Color.Green.WithAlpha( 0.8f ) );
		}
		else if ( select.IsValid() && !keypad.IsValid() && !select.IsPlayer )
		{
			DebugOverlay.Box( new BBox( -Keypad.Size * 0.5f, Keypad.Size * 0.5f ), Color.White.WithAlpha( 0.6f ), transform: Placement( select ) );
		}
	}

	protected override void OnDisabled()
	{
		base.OnDisabled();
		_outline?.Destroy();
		_outline = null;
		_hovered = null;
		_linkFrom = null;
		_copyFrom = null;
	}

	/// <summary>Flat on the surface, its face out along the surface normal, upright on walls.</summary>
	static Transform Placement( SelectionPoint select )
	{
		var surface = select.WorldTransform();
		var normal = surface.Rotation.Forward;
		var rotation = MathF.Abs( normal.z ) > 0.98f ? Rotation.LookAt( normal, Vector3.Forward ) : Rotation.LookAt( normal, Vector3.Up );
		return new Transform( surface.Position + normal * (Keypad.Size.x * 0.5f), rotation );
	}

	void OnPrimary()
	{
		var select = TraceSelect();
		if ( !select.IsValid() || select.IsPlayer ) return;

		var code = KeypadCodes.Digits( Code );
		if ( !_hovered.IsValid() && !KeypadCodes.IsValid( code ) )
		{
			Sandbox.UI.Notices.AddNotice( "dialpad", Color.Red, "Set a code of 1 to 8 digits in the tool's settings first.", 4f );
			return;
		}

		Place( select, Placement( select ), code, WriteConfiguration<Keypad>() );
		ShootEffects( select );
	}

	void OnCopy()
	{
		if ( !_hovered.IsValid() ) return;

		CopyConfiguration( _hovered );
		_copyFrom = _hovered;
		_hovered.RequestCode();
		ShootEffects( _aim );
	}

	void OnLink()
	{
		var select = TraceSelect();

		if ( !_linkFrom.IsValid() )
		{
			if ( !_hovered.IsValid() ) return;
			_linkFrom = _hovered;
			ShootEffects( select );
			return;
		}

		if ( !select.IsValid() || _hovered == _linkFrom || select.IsWorld || select.IsPlayer )
		{
			_linkFrom = null;
			return;
		}

		var source = _linkFrom;
		_linkFrom = null;

		var outputId = LinkOutput == KeypadLinkOutput.Denied ? nameof( Keypad.Denied ) : nameof( Keypad.Granted );
		var output = SignalSystem.GetOutputs( source ).FirstOrDefault( x => string.Equals( x.Id, outputId, StringComparison.OrdinalIgnoreCase ) );
		var input = FindInput( select.GameObject.Root, output );

		if ( output is null || input is null )
		{
			Sandbox.UI.Notices.AddNotice( "link_off", Color.Red, "Nothing to wire there: aim at a fading door, a light or anything with an input.", 4f );
			return;
		}

		SignalSystem.CreateLink( output, input );
		ShootEffects( select );
	}

	/// <summary>The input the link step wires into: a fading door's, else the first default input on the object, else the first one that fits.</summary>
	static SignalInputDescription FindInput( GameObject root, SignalOutputDescription output )
	{
		if ( !root.IsValid() || output is null ) return null;

		var door = root.GetComponent<FadingDoor>();
		if ( door.IsValid() )
		{
			var open = SignalSystem.GetInputs( door ).FirstOrDefault( x => x.IsDefault );
			if ( open is not null ) return open;
		}

		var inputs = root.GetComponentsInChildren<Component>()
			.SelectMany( SignalSystem.GetInputs )
			.Where( x => x.ComponentType is null && SignalSystem.AreCompatible( output, x ) )
			.ToList();

		return inputs.FirstOrDefault( x => x.IsDefault ) ?? inputs.FirstOrDefault();
	}

	// ---- host ----

	[Rpc.Host( NetFlags.OwnerOnly )]
	void Place( SelectionPoint point, Transform transform, string code, string configuration )
	{
		if ( !point.IsValid() || !CanTarget( point ) || point.IsPlayer ) return;

		var caller = Rpc.Caller;
		var existing = point.GameObject.Root.GetComponent<Keypad>();
		if ( existing.IsValid() )
		{
			if ( !CanTarget( existing.GameObject ) || !FireToolAction( ToolInput.Primary, updatingExisting: true ) ) return;

			ApplyConfiguration( existing, configuration );
			var changedCode = existing.SetCode( code );
			existing.GameObject.Network.Refresh();
			BaseBuilding.Tell( caller, "dialpad", Color.White, changedCode ? "Keypad updated, with the new code." : "Keypad updated." );
			FirePostToolAction( ToolInput.Primary );
			return;
		}

		if ( !KeypadCodes.IsValid( code ) ) return;

		// placed where the player clicked, not anywhere they say
		if ( transform.Position.Distance( point.WorldPosition() ) > 16f ) return;

		if ( !FireToolAction( ToolInput.Primary ) ) return;

		var keypad = Keypad.Build( Scene, transform, (long)caller.SteamId );
		var go = keypad.GameObject;
		ApplyConfiguration( keypad, configuration );
		keypad.SetCode( code );

		if ( !point.IsWorld )
		{
			// welded to the prop, as Sandbox's button is
			var joint = go.AddComponent<FixedJoint>();
			joint.Attachment = Joint.AttachmentMode.LocalFrames;
			joint.LocalFrame2 = point.GetWeldFrame( transform );
			joint.LocalFrame1 = new Transform();
			joint.AngularFrequency = 0;
			joint.LinearFrequency = 0;
			joint.Body = point.GameObject;
			joint.EnableCollision = false;
		}
		else
		{
			// on the map: frozen where it is
			go.GetComponent<Rigidbody>().MotionEnabled = false;
		}

		Ownable.Set( go, caller );
		go.Enabled = true;
		go.NetworkSpawn( true, null );
		Track( go );

		var undo = Player.Undo.Create();
		undo.Name = "Keypad";
		undo.Icon = "dialpad";
		undo.Add( go );

		BaseBuilding.Tell( caller, "dialpad", Color.Green, $"Keypad placed, code {code}. R on it, then R on a fading door, to link them.", 5f );
		FirePostToolAction( ToolInput.Primary );
	}
}
