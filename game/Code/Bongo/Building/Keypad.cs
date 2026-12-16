using Bongo.Building.UI;
using Sandbox.UI;

/// <summary>What a keypad is showing.</summary>
public enum KeypadState
{
	Idle,
	Granted,
	Denied
}

/// <summary>
/// bongo.game: a keypad (docs/base-building.md). Players press E on it and type a code on the keypad panel
/// (<see cref="KeypadPanel"/>); the host checks it. The right code holds the <see cref="Granted"/> signal on
/// for <see cref="GrantedHold"/> seconds (green, a chime), a wrong one holds <see cref="Denied"/> for
/// <see cref="DeniedHold"/> (red, a buzz). Both are Sandbox signal outputs, so they wire to a fading door, a
/// light, a thruster, anything with an input: the Keypad tool's link step (R, R), or Sandbox's wiring in the
/// hold-C menu.
///
/// The code is stored sealed (<see cref="KeypadCodes"/>); only the host can read it, and it tells it only to
/// the owner, those they share props with, and staff. Five wrong codes in a minute lock that player out of
/// that keypad for 30 s. Built in code from cubes (<see cref="Build"/>): there's no keypad model in Sandbox,
/// and new assets need the editor.
/// </summary>
[Title( "#entity.name.keypad" ), Icon( "dialpad" ), Alias( "keypad" )]
[Pip( PipCategory.Control )]
public sealed class Keypad : Component, Component.IPressable
{
	/// <summary>Furthest a player may stand from a keypad and still use it (host check), and where the panel closes.</summary>
	public const float UseReach = 160f;

	/// <summary>The keypad's size: depth (out of the wall), width, height.</summary>
	public static readonly Vector3 Size = new( 1.6f, 7f, 10f );

	[Property, Sync( SyncFlags.FromHost ), Hide, SignalOutput.Bool( Default = true ), Title( "#keypad.signal.granted" )]
	public SignalOutput Granted { get; set; } = new();

	[Property, Sync( SyncFlags.FromHost ), Hide, SignalOutput.Bool, Title( "#keypad.signal.denied" )]
	public SignalOutput Denied { get; set; } = new();

	/// <summary>Seconds the granted signal stays on after the right code.</summary>
	[Property, Sync( SyncFlags.FromHost ), ClientEditable, Range( 0.5f, 30f ), Step( 0.5f ), Title( "#keypad.setting.granted_hold" ), Order( 10 )]
	public float GrantedHold { get; set; } = 3f;

	/// <summary>Seconds the denied signal stays on after a wrong code.</summary>
	[Property, Sync( SyncFlags.FromHost ), ClientEditable, Range( 0.5f, 10f ), Step( 0.5f ), Title( "#keypad.setting.denied_hold" ), Order( 11 )]
	public float DeniedHold { get; set; } = 1f;

	/// <summary>A name shown on the keypad panel ("Front door"), or nothing.</summary>
	[Property, Sync( SyncFlags.FromHost ), ClientEditable, Title( "#keypad.setting.label" ), Order( 12 )]
	public string Label { get; set; } = "";

	/// <summary>The code, sealed by <see cref="KeypadCodes.Seal"/>. Only the host can read it.</summary>
	[Property, Hide]
	public string SealedCode { get; set; }

	/// <summary>Steam ID of whoever placed it.</summary>
	[Property, Sync( SyncFlags.FromHost ), Hide]
	public long OwnerSteamId { get; set; }

	[Sync( SyncFlags.FromHost )]
	public KeypadState State { get; private set; }

	float _grantedUntil;
	float _deniedUntil;
	Player _user;

	ModelRenderer _screen;
	ModelRenderer _led;
	KeypadState _shown = (KeypadState)(-1);

	public string DisplayLabel => string.IsNullOrWhiteSpace( Label ) ? "Keypad" : Label;

	// ---- building ----

	/// <summary>
	/// Host: a new keypad at <paramref name="transform"/> (its forward is out of the surface), not yet enabled or
	/// network spawned. A body, a face, a screen strip, a status light and twelve keys, all cubes; one box collider.
	/// </summary>
	public static Keypad Build( Scene scene, Transform transform, long ownerSteamId )
	{
		var go = scene.CreateObject( false );
		go.Name = "Keypad";
		go.WorldTransform = new Transform( transform.Position, transform.Rotation );
		go.Tags.Add( "removable" );

		var collider = go.Components.Create<BoxCollider>();
		collider.Scale = Size;

		var body = go.Components.Create<Rigidbody>();
		body.MassOverride = 4f;

		var white = Material.Load( "materials/default/white.vmat" );

		Part( go, "Body", Vector3.Zero, Size, new Color( 0.11f, 0.13f, 0.17f ), white );
		Part( go, "Face", new Vector3( Size.x * 0.5f, 0f, 0f ), new Vector3( 0.2f, Size.y - 1f, Size.z - 1f ), new Color( 0.2f, 0.23f, 0.29f ), white );
		Part( go, "Screen", new Vector3( Size.x * 0.5f + 0.15f, 0f, 3.1f ), new Vector3( 0.12f, Size.y - 2f, 1.6f ), ScreenColor( KeypadState.Idle ), white );
		Part( go, "Led", new Vector3( Size.x * 0.5f + 0.2f, 2.6f, 4.35f ), new Vector3( 0.2f, 0.5f, 0.5f ), LedColor( KeypadState.Idle ), white );

		// three columns, four rows: 1-9, then *, 0, #
		for ( var row = 0; row < 4; row++ )
		{
			for ( var col = 0; col < 3; col++ )
			{
				var y = (col - 1) * 1.7f;
				var z = 1.2f - row * 1.55f;
				Part( go, "Key", new Vector3( Size.x * 0.5f + 0.2f, y, z ), new Vector3( 0.25f, 1.25f, 1.1f ), new Color( 0.78f, 0.8f, 0.84f ), white );
			}
		}

		var keypad = go.Components.Create<Keypad>();
		keypad.OwnerSteamId = ownerSteamId;
		return keypad;
	}

	static void Part( GameObject parent, string name, Vector3 position, Vector3 size, Color tint, Material material )
	{
		var part = new GameObject( parent, true, name );
		part.LocalPosition = position;
		part.LocalScale = size / Model.Cube.Bounds.Size;

		var renderer = part.Components.Create<ModelRenderer>();
		renderer.Model = Model.Cube;
		renderer.Tint = tint;
		if ( material is not null ) renderer.MaterialOverride = material;
	}

	static Color ScreenColor( KeypadState state ) => state switch
	{
		KeypadState.Granted => new Color( 0.25f, 0.85f, 0.5f ),
		KeypadState.Denied => new Color( 0.95f, 0.3f, 0.33f ),
		_ => new Color( 0.08f, 0.16f, 0.24f ),
	};

	static Color LedColor( KeypadState state ) => state switch
	{
		KeypadState.Granted => new Color( 0.35f, 1f, 0.55f ),
		KeypadState.Denied => new Color( 1f, 0.25f, 0.25f ),
		_ => new Color( 1f, 0.72f, 0.2f ),
	};

	// ---- every peer: the lights ----

	protected override void OnUpdate()
	{
		if ( _shown == State ) return;

		if ( !_screen.IsValid() || !_led.IsValid() )
		{
			foreach ( var renderer in GameObject.GetComponentsInChildren<ModelRenderer>() )
			{
				if ( renderer.GameObject.Name == "Screen" ) _screen = renderer;
				else if ( renderer.GameObject.Name == "Led" ) _led = renderer;
			}
		}

		_shown = State;
		if ( _screen.IsValid() ) _screen.Tint = ScreenColor( State );
		if ( _led.IsValid() ) _led.Tint = LedColor( State );
	}

	// ---- host: the outputs ----

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost ) return;

		var now = Time.Now;
		var granted = now < _grantedUntil;
		var denied = now < _deniedUntil;

		// state providers emit every tick, like Sandbox's button
		Granted.Emit( this, granted, _user.IsValid() ? _user : null );
		Denied.Emit( this, denied, _user.IsValid() ? _user : null );

		var state = granted ? KeypadState.Granted : denied ? KeypadState.Denied : KeypadState.Idle;
		if ( State != state ) State = state;
	}

	protected override void OnDisabled()
	{
		if ( !Networking.IsHost ) return;

		_grantedUntil = 0f;
		_deniedUntil = 0f;
		Granted.Emit( this, false );
		Denied.Emit( this, false );
	}

	/// <summary>Host: set the code. False if it isn't 1 to 8 digits.</summary>
	public bool SetCode( string code )
	{
		if ( !Networking.IsHost || !KeypadCodes.IsValid( code ) ) return false;

		SealedCode = KeypadCodes.Seal( code );
		return SealedCode is not null;
	}

	/// <summary>Host: whether the keypad has a code this server can read.</summary>
	public bool HasCode => KeypadCodes.Unseal( SealedCode ) is not null;

	// ---- using it ----

	static Player Presser( IPressable.Event e ) => e.Source.IsValid() ? e.Source.GameObject.Root.GetComponent<Player>() : null;

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e ) =>
		new IPressable.Tooltip( "Use keypad", "dialpad", string.IsNullOrWhiteSpace( Label ) ? null : Label );

	bool IPressable.CanPress( IPressable.Event e ) => Presser( e ) is { } player && player.Health > 0 && !player.IsDowned;

	bool IPressable.Press( IPressable.Event e )
	{
		var player = Presser( e );
		if ( player.IsValid() && !player.IsProxy )
			KeypadPanel.Current?.Open( this );

		return true;
	}

	/// <summary>The panel's Enter: try a code. The answer comes back to the panel.</summary>
	[Rpc.Host]
	public void SubmitCode( string attempt )
	{
		var caller = Rpc.Caller;
		if ( caller is null || !Enabled ) return;

		var player = Player.FindForConnection( caller );
		if ( !player.IsValid() || player.Health <= 0 || player.IsDowned ) return;
		if ( player.WorldPosition.Distance( WorldPosition ) > UseReach + 40f ) return;

		if ( !KeypadCodes.MayTry( caller, this, out var wait ) )
		{
			if ( wait > 0f ) Answer( caller, KeypadAnswer.Locked, wait );
			return;
		}

		var code = KeypadCodes.Unseal( SealedCode );
		if ( code is null )
		{
			Answer( caller, KeypadAnswer.NoCode, 0f );
			return;
		}

		var right = KeypadCodes.Digits( attempt ) == code;
		var lockout = KeypadCodes.Record( caller, this, right );
		_user = player;

		if ( right )
		{
			_grantedUntil = Time.Now + GrantedHold;
		}
		else
		{
			// a wrong code doesn't cut short a door that's already open
			_deniedUntil = Time.Now + DeniedHold;
		}

		PlayResult( right );
		Answer( caller, right ? KeypadAnswer.Granted : lockout > 0f ? KeypadAnswer.Locked : KeypadAnswer.Denied, lockout );
	}

	void Answer( Connection caller, KeypadAnswer answer, float wait )
	{
		using ( Rpc.FilterInclude( caller ) )
		{
			RpcAnswer( answer, wait );
		}
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void RpcAnswer( KeypadAnswer answer, float wait )
	{
		KeypadPanel.Current?.OnAnswer( this, answer, wait );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void PlayResult( bool granted )
	{
		Sound.Play( granted ? "sounds/ui/ui.spawn.sound" : "sounds/ui/ui.undo.sound", WorldPosition );
	}

	// ---- showing the code to its owner ----

	static readonly Dictionary<Guid, (string Code, RealTimeSince Age)> _revealed = new();

	/// <summary>
	/// Client: what the host last told us about this keypad's code: the digits for its owner, friends they
	/// share with and staff; null (shown as stars) for anyone else. False while we haven't asked or heard.
	/// </summary>
	public static bool TryGetRevealed( Keypad keypad, out string code, float maxAge = 2f )
	{
		code = null;
		if ( !keypad.IsValid() || !_revealed.TryGetValue( keypad.GameObject.Id, out var entry ) || entry.Age > maxAge ) return false;

		code = entry.Code;
		return true;
	}

	/// <summary>Ask the host for the code; the answer lands in <see cref="TryGetRevealed"/>.</summary>
	[Rpc.Host]
	public void RequestCode()
	{
		var caller = Rpc.Caller;
		if ( caller is null ) return;

		var allowed = BaseBuilding.IsOwnerOrFriend( OwnerSteamId, caller );
		var code = allowed ? KeypadCodes.Unseal( SealedCode ) ?? "" : "";
		using ( Rpc.FilterInclude( caller ) )
		{
			RpcRevealCode( allowed, code );
		}
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void RpcRevealCode( bool allowed, string code )
	{
		if ( _revealed.Count > 256 ) _revealed.Clear();
		_revealed[GameObject.Id] = (allowed ? code ?? "" : null, 0);
	}
}

/// <summary>The host's answer to a code typed on the keypad panel.</summary>
public enum KeypadAnswer
{
	Granted,
	Denied,
	Locked,
	NoCode
}
