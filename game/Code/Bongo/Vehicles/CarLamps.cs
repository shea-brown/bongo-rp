using Bongo.Vehicles;

/// <summary>
/// A car's lamps beyond Facepunch's headlight beams: dim red tail lights while the headlights are on, bright red
/// brake lights while the driver brakes, white reverse lights while they reverse, and a visible glow
/// (<see cref="LampFlare"/>) on every lamp, headlights included, so you see the lamp and not only what it lights.
///
/// Also the driver's headlight key (<see cref="HeadlightAction"/>, H): a tap switches the headlights on or off
/// (Facepunch's flashlight key, F, still works too). In an emergency vehicle (<see cref="EmergencyLights"/> with
/// <see cref="EmergencyLights.IsEmergencyVehicle"/>) holding it opens <see cref="EmergencyLightMenu"/> instead,
/// so there the tap counts on release.
///
/// The lamps aren't networked: every machine works them out from what <see cref="FourWheelVehicle"/> and
/// <see cref="VehicleLights"/> already sync from the host. The key is read on the driver's machine and asks the
/// host to switch (<see cref="RequestToggleHeadlights"/>).
/// </summary>
[Title( "Car Lamps" ), Category( "Vehicles" ), Icon( "emoji_objects" )]
public sealed class CarLamps : Component
{
	[Property] public FourWheelVehicle Vehicle { get; set; }

	/// <summary>
	/// The headlights. The tail lights are on whenever they are.
	/// </summary>
	[Property] public VehicleLights Headlights { get; set; }

	/// <summary>
	/// The light bar, if this car has one: holding the headlight key opens its menu.
	/// </summary>
	[Property] public EmergencyLights Emergency { get; set; }

	/// <summary>
	/// How long the bulbs take to come up to brightness or go out, seconds.
	/// </summary>
	[Property] public float WarmUpTime { get; set; } = 0.08f;

	[Property, Group( "Input" )] public string HeadlightAction { get; set; } = "Headlights";

	/// <summary>
	/// How long the key has to be held to open the emergency light menu, seconds.
	/// </summary>
	[Property, Group( "Input" )] public float HoldTime { get; set; } = 0.3f;

	/// <summary>
	/// The red lamps at the back: tail lights and brake lights both.
	/// </summary>
	[Property, Group( "Tail And Brake" )] public List<PointLight> TailLights { get; set; } = [];
	[Property, Group( "Tail And Brake" )] public Color TailColor { get; set; } = new( 1f, 0.06f, 0.03f );
	[Property, Group( "Tail And Brake" )] public float TailBrightness { get; set; } = 0.6f;
	[Property, Group( "Tail And Brake" )] public float TailRange { get; set; } = 48f;
	[Property, Group( "Tail And Brake" )] public float BrakeBrightness { get; set; } = 3f;
	[Property, Group( "Tail And Brake" )] public float BrakeRange { get; set; } = 110f;

	/// <summary>
	/// How hard the driver has to brake to light them, 0 to 1.
	/// </summary>
	[Property, Group( "Tail And Brake" )] public float BrakeThreshold { get; set; } = 0.05f;

	/// <summary>
	/// Holding Space lights the brake lights as well (it brakes, at speed). Only the driver's Space: the handbrake that
	/// holds a stopped car doesn't (at night a stopped car sat in a big red pool).
	/// </summary>
	[Property, Group( "Tail And Brake" )] public bool HandbrakeLightsBrakes { get; set; } = true;

	[Property, Group( "Reverse" )] public List<PointLight> ReverseLights { get; set; } = [];
	[Property, Group( "Reverse" )] public Color ReverseColor { get; set; } = new( 1f, 0.97f, 0.92f );
	[Property, Group( "Reverse" )] public float ReverseBrightness { get; set; } = 2f;
	[Property, Group( "Reverse" )] public float ReverseRange { get; set; } = 140f;

	/// <summary>
	/// Where the headlight glows sit, in the car's space: just in front of the lenses. They face forward.
	/// </summary>
	[Property, Group( "Flares" )] public List<Vector3> HeadlightFlares { get; set; } = [];

	/// <summary>
	/// Tail and brake glows, just behind the red lenses. They face back.
	/// </summary>
	[Property, Group( "Flares" )] public List<Vector3> TailFlares { get; set; } = [];
	[Property, Group( "Flares" )] public List<Vector3> ReverseFlares { get; set; } = [];
	[Property, Group( "Flares" )] public Color HeadlightFlareColor { get; set; } = new( 1f, 0.95f, 0.86f );

	/// <summary>
	/// Across, at the lamp, world units; flares grow with distance past <see cref="LampFlare.GrowDistance"/>.
	/// </summary>
	[Property, Group( "Flares" )] public float HeadlightFlareSize { get; set; } = 32f;

	/// <summary>
	/// Additive colour multiplier: well above 1, so the lamp outshines what's round it and blooms.
	/// </summary>
	[Property, Group( "Flares" )] public float HeadlightFlareBrightness { get; set; } = 4f;

	/// <summary>
	/// The high beam glows this much brighter (and somewhat bigger), and adds a horizontal streak.
	/// </summary>
	[Property, Group( "Flares" )] public float HighBeamFlareBoost { get; set; } = 1.5f;
	[Property, Group( "Flares" )] public float TailFlareSize { get; set; } = 14f;
	[Property, Group( "Flares" )] public float TailFlareBrightness { get; set; } = 1.5f;
	[Property, Group( "Flares" )] public float BrakeFlareBrightness { get; set; } = 5f;

	/// <summary>
	/// The brake glow is this much bigger than the tail glow.
	/// </summary>
	[Property, Group( "Flares" )] public float BrakeFlareGrow { get; set; } = 1.35f;
	[Property, Group( "Flares" )] public float ReverseFlareSize { get; set; } = 14f;
	[Property, Group( "Flares" )] public float ReverseFlareBrightness { get; set; } = 3.5f;

	private float _headLevel;
	private float _highLevel;
	private float _tailLevel;
	private float _brakeLevel;
	private float _reverseLevel;

	private readonly List<LampFlare> _headFlares = [];
	private readonly List<LampFlare> _streakFlares = [];
	private readonly List<LampFlare> _tailFlares = [];
	private readonly List<LampFlare> _reverseFlares = [];

	private bool _keyDown;
	private bool _wasLocalDriver;
	private bool _menuOpened;
	private RealTimeSince _keyPressed;

	/// <summary>
	/// The tail lights are on.
	/// </summary>
	public bool TailOn => Headlights.IsValid() && Headlights.Mode != VehicleLights.HeadlightMode.Off;

	/// <summary>
	/// The driver's braking (or has the handbrake on, with <see cref="HandbrakeLightsBrakes"/>).
	/// </summary>
	public bool Braking => Vehicle.IsValid() && Vehicle.IsEngineOn
		&& (Vehicle.BrakeInput > BrakeThreshold || (HandbrakeLightsBrakes && Vehicle.HandbrakeHeld));

	public bool ReverseOn => Vehicle.IsValid() && Vehicle.IsEngineOn && Vehicle.Reversing;

	/// <summary>
	/// Holding the headlight key opens the emergency light menu here.
	/// </summary>
	public bool HasLightMenu => Emergency.IsValid() && Emergency.IsEmergencyVehicle;

	protected override void OnStart()
	{
		Vehicle ??= GetComponent<FourWheelVehicle>();
		Headlights ??= GetComponent<VehicleLights>();
		Emergency ??= GetComponent<EmergencyLights>();

		CreateFlares();
	}

	protected override void OnDestroy()
	{
		DestroyFlares();

		if ( _menuOpened )
			EmergencyLightMenu.Close( Emergency );
	}

	private void CreateFlares()
	{
		DestroyFlares();

		var n = 0;
		foreach ( var position in HeadlightFlares )
		{
			Add( _headFlares, LampFlare.Create( GameObject, $"headlight_flare_{n}", position, Vector3.Forward, HeadlightFlareSize ) );
			var streak = LampFlare.Create( GameObject, $"highbeam_streak_{n++}", position + Vector3.Forward * 0.5f, Vector3.Forward, HeadlightFlareSize * 2.5f, LampFlare.StreakTexturePath );
			if ( streak is not null ) streak.SideVisibility = 0.1f;
			Add( _streakFlares, streak );
		}

		n = 0;
		foreach ( var position in TailFlares )
			Add( _tailFlares, LampFlare.Create( GameObject, $"tail_flare_{n++}", position, Vector3.Backward, TailFlareSize ) );

		n = 0;
		foreach ( var position in ReverseFlares )
			Add( _reverseFlares, LampFlare.Create( GameObject, $"reverse_flare_{n++}", position, Vector3.Backward, ReverseFlareSize ) );

		static void Add( List<LampFlare> list, LampFlare flare )
		{
			if ( flare is not null ) list.Add( flare );
		}
	}

	private void DestroyFlares()
	{
		foreach ( var list in new[] { _headFlares, _streakFlares, _tailFlares, _reverseFlares } )
		{
			foreach ( var flare in list ) flare.Destroy();
			list.Clear();
		}
	}

	protected override void OnUpdate()
	{
		UpdateKey();

		var rate = Time.Delta / MathF.Max( WarmUpTime, 0.001f );
		var mode = Headlights.IsValid() ? Headlights.Mode : VehicleLights.HeadlightMode.Off;
		_headLevel = _headLevel.Approach( mode != VehicleLights.HeadlightMode.Off ? 1 : 0, rate );
		_highLevel = _highLevel.Approach( mode == VehicleLights.HeadlightMode.High ? 1 : 0, rate );
		_tailLevel = _tailLevel.Approach( TailOn ? 1 : 0, rate );
		_brakeLevel = _brakeLevel.Approach( Braking ? 1 : 0, rate );
		_reverseLevel = _reverseLevel.Approach( ReverseOn ? 1 : 0, rate );

		// the brake lamp is the tail lamp turned up
		var brightness = MathF.Max( TailBrightness * _tailLevel, BrakeBrightness * _brakeLevel );
		var range = _brakeLevel > 0 ? TailRange.LerpTo( BrakeRange, _brakeLevel ) : TailRange;
		UpdateLights( TailLights, TailColor, brightness, range );
		UpdateLights( ReverseLights, ReverseColor, ReverseBrightness * _reverseLevel, ReverseRange );

		var boost = 1f + (HighBeamFlareBoost - 1f) * _highLevel;
		var headSize = 1f + (HighBeamFlareBoost - 1f) * 0.6f * _highLevel;
		foreach ( var flare in _headFlares ) flare.Update( HeadlightFlareColor, HeadlightFlareBrightness * boost * _headLevel, headSize );
		foreach ( var flare in _streakFlares ) flare.Update( HeadlightFlareColor, HeadlightFlareBrightness * 0.6f * _highLevel );

		// the brake glow is the tail glow turned up
		var tail = MathF.Max( TailFlareBrightness * _tailLevel, BrakeFlareBrightness * _brakeLevel );
		var tailSize = 1f + (BrakeFlareGrow - 1f) * _brakeLevel;
		foreach ( var flare in _tailFlares ) flare.Update( TailColor, tail, tailSize );
		foreach ( var flare in _reverseFlares ) flare.Update( ReverseColor, ReverseFlareBrightness * _reverseLevel );
	}

	private void UpdateLights( List<PointLight> lights, Color color, float brightness, float range )
	{
		// light ranges are world units; the parent transform only scales their positions
		var scale = MathF.Max( MathF.Abs( Vehicle.IsValid() ? Vehicle.WorldScale.z : WorldScale.z ), 0.001f );

		foreach ( var light in lights )
		{
			if ( !light.IsValid() ) continue;

			light.Enabled = brightness > 0;
			light.Radius = range * scale;
			light.LightColor = (color * brightness).WithAlpha( 1 );
		}
	}

	/// <summary>
	/// The player in the driver's seat, on any machine.
	/// </summary>
	public Player Driver => Vehicle?.Seat?.GetOccupant()?.GetComponent<Player>();

	/// <summary>
	/// The headlight key, on the driver's own machine. A tap switches the headlights; with a light menu, holding
	/// opens it until the key is let go, and the tap counts on release.
	/// </summary>
	private void UpdateKey()
	{
		var driver = Driver;
		var localDriver = driver.IsValid() && driver.IsLocalPlayer;
		var down = localDriver && !string.IsNullOrEmpty( HeadlightAction ) && Input.Down( HeadlightAction );
		var menu = HasLightMenu;

		// the first time this session they take the wheel, say what H does
		if ( localDriver != _wasLocalDriver )
		{
			if ( localDriver ) EmergencyLightMenu.ShowFirstTimeHint( this );
			else EmergencyLightMenu.DismissHint( this );
			_wasLocalDriver = localDriver;
		}

		if ( down && !_keyDown )
		{
			_keyPressed = 0;
			EmergencyLightMenu.DismissHint( this );
			if ( !menu ) RequestToggleHeadlights();
		}

		if ( down && menu && !_menuOpened && _keyPressed >= HoldTime )
		{
			_menuOpened = true;
			EmergencyLightMenu.Open( Emergency );
		}

		if ( !down && _keyDown )
		{
			if ( _menuOpened ) EmergencyLightMenu.Close( Emergency );
			else if ( menu ) RequestToggleHeadlights();
			_menuOpened = false;
		}

		_keyDown = down;
	}

	/// <summary>
	/// The driver asks the host to switch the headlights on (low beam) or off.
	/// </summary>
	[Rpc.Host]
	public void RequestToggleHeadlights()
	{
		if ( !Headlights.IsValid() ) return;

		var caller = Player.FindForConnection( Rpc.Caller );
		var driver = Driver;
		if ( !caller.IsValid() || caller != driver ) return;

		var on = Headlights.Mode == VehicleLights.HeadlightMode.Off;
		Headlights.Mode = on ? VehicleLights.HeadlightMode.Low : VehicleLights.HeadlightMode.Off;
		PlayHeadlightSound( on );
	}

	[Rpc.Broadcast]
	private void PlayHeadlightSound( bool on )
	{
		if ( !Headlights.IsValid() ) return;

		var sound = on ? Headlights.SwitchOnSound : Headlights.SwitchOffSound;
		if ( sound.IsValid() )
			Sound.Play( sound, WorldPosition );
	}
}
