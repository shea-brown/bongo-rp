using Bongo.Vehicles;

/// <summary>
/// A police car's roof light bar and siren.
///
/// The bar is a row of <see cref="SegmentCount"/> segments, red on the left half and blue on the right, each with a
/// glow (<see cref="LampFlare"/>) on its front and back face, flashing in one of several <see cref="LightPattern"/>s;
/// the arrow patterns light it amber, like a traffic advisor. Two point lights, one per side
/// (<see cref="LeftLights"/>, <see cref="RightLights"/>), throw the colour onto the surroundings.
///
/// The driver works it from <see cref="EmergencyLightMenu"/> (hold the headlight key, see <see cref="CarLamps"/>),
/// which asks the host through <see cref="RequestSet"/>. The state is the host's, synced to everyone; each machine
/// flashes the lights and plays the siren itself. The lights keep flashing when the driver gets out, the siren stops.
/// </summary>
[Title( "Emergency Lights" ), Category( "Vehicles" ), Icon( "emergency" )]
public sealed class EmergencyLights : Component
{
	public enum LightPattern
	{
		/// <summary>Left half, then right half.</summary>
		Alternate,
		/// <summary>Each half double-flashes in turn.</summary>
		DoubleFlash,
		/// <summary>Each half flashes four times in turn.</summary>
		QuadFlash,
		/// <summary>The whole bar flashes together.</summary>
		AllFlash,
		/// <summary>Amber, filling towards the car's left.</summary>
		ArrowLeft,
		/// <summary>Amber, filling towards the car's right.</summary>
		ArrowRight,
		/// <summary>Amber, from the middle out to both ends.</summary>
		CentreOut,
	}

	[Property] public FourWheelVehicle Vehicle { get; set; }

	/// <summary>
	/// The driver can work the lights and siren (police and other job cars). Off, the bar stays dark and holding the
	/// headlight key does nothing special.
	/// </summary>
	[Property] public bool IsEmergencyVehicle { get; set; } = true;

	/// <summary>
	/// Point lights on the left (red) side of the bar; they take the colour of whatever is lit on that side.
	/// </summary>
	[Property, Group( "Lights" )] public List<PointLight> LeftLights { get; set; } = [];
	[Property, Group( "Lights" )] public List<PointLight> RightLights { get; set; } = [];
	[Property, Group( "Lights" )] public Color RedColor { get; set; } = new( 1f, 0.04f, 0.02f );
	[Property, Group( "Lights" )] public Color BlueColor { get; set; } = new( 0.05f, 0.2f, 1f );
	[Property, Group( "Lights" )] public Color AmberColor { get; set; } = new( 1f, 0.45f, 0.02f );
	[Property, Group( "Lights" )] public float Brightness { get; set; } = 6f;
	[Property, Group( "Lights" )] public float Range { get; set; } = 400f;

	/// <summary>
	/// Seconds for one full cycle of a pattern, at 1. Bigger is slower.
	/// </summary>
	[Property, Group( "Lights" )] public float PatternSpeed { get; set; } = 1f;

	/// <summary>
	/// Segments along the bar, from the left (+Y) end to the right. 0 for no glows.
	/// </summary>
	[Property, Group( "Bar" )] public int SegmentCount { get; set; } = 8;

	/// <summary>
	/// Half the length of the lit part of the bar, across the car.
	/// </summary>
	[Property, Group( "Bar" )] public float BarHalfWidth { get; set; } = 15f;

	/// <summary>
	/// Where the middle of the bar's front face is, in the car's space; the back face is <see cref="BarDepth"/> behind it.
	/// </summary>
	[Property, Group( "Bar" )] public Vector3 BarFront { get; set; } = new( -4.6f, 0f, 56.6f );
	[Property, Group( "Bar" )] public float BarDepth { get; set; } = 6.3f;

	/// <summary>
	/// How far back the bar's faces sweep per unit out from the middle (a chevron-shaped bar), 0 for a straight one.
	/// </summary>
	[Property, Group( "Bar" )] public float BarSweep { get; set; } = 0.5f;
	/// <summary>
	/// Each segment's glow across, world units, and its additive colour multiplier (well above 1, so it blooms).
	/// </summary>
	[Property, Group( "Bar" )] public float SegmentFlareSize { get; set; } = 20f;
	[Property, Group( "Bar" )] public float SegmentFlareBrightness { get; set; } = 6f;

	/// <summary>
	/// The siren loop. None yet: set a cloud sound (an sbox.game sound package) here in the editor.
	/// </summary>
	[Property, Group( "Sound" )] public SoundEvent SirenSound { get; set; }
	[Property, Group( "Sound" )] public SoundEvent SwitchSound { get; set; }

	[Sync( SyncFlags.FromHost )] public bool LightsOn { get; set; }
	[Sync( SyncFlags.FromHost )] public bool SirenOn { get; set; }
	[Sync( SyncFlags.FromHost )] public LightPattern Pattern { get; set; } = LightPattern.DoubleFlash;

	private SoundHandle _siren;
	private readonly List<LampFlare> _frontFlares = [];
	private readonly List<LampFlare> _backFlares = [];
	private float[] _levels = [];
	private Color[] _colors = [];

	/// <summary>
	/// The driver asks the host to change the lights, siren or pattern (from <see cref="EmergencyLightMenu"/>).
	/// </summary>
	[Rpc.Host]
	public void RequestSet( bool lights, bool siren, LightPattern pattern )
	{
		if ( !IsEmergencyVehicle ) return;

		var caller = Player.FindForConnection( Rpc.Caller );
		if ( !caller.IsValid() || caller != Driver ) return;

		// the siren needs the lights
		siren &= lights;
		if ( lights == LightsOn && siren == SirenOn && pattern == Pattern ) return;

		var switched = lights != LightsOn || siren != SirenOn;
		LightsOn = lights;
		SirenOn = siren;
		Pattern = pattern;

		if ( switched )
			PlaySwitchSound();
	}

	/// <summary>
	/// The player in the driver's seat, on any machine.
	/// </summary>
	public Player Driver => Vehicle?.Seat?.GetOccupant()?.GetComponent<Player>();

	[Rpc.Broadcast]
	private void PlaySwitchSound()
	{
		if ( SwitchSound.IsValid() )
			Sound.Play( SwitchSound, WorldPosition );
	}

	protected override void OnStart()
	{
		Vehicle ??= GetComponent<FourWheelVehicle>();
		CreateFlares();
	}

	private void CreateFlares()
	{
		DestroyFlares();

		var count = Math.Max( SegmentCount, 0 );
		_levels = new float[count];
		_colors = new Color[count];

		for ( var i = 0; i < count; i++ )
		{
			var y = SegmentY( i );
			var back = BarSweep * MathF.Abs( y );
			var front = LampFlare.Create( GameObject, $"lightbar_flare_front_{i}", BarFront + new Vector3( 1f - back, y, 0f ), Vector3.Forward, SegmentFlareSize );
			var rear = LampFlare.Create( GameObject, $"lightbar_flare_back_{i}", BarFront + new Vector3( -BarDepth - 1f - back, y, 0f ), Vector3.Backward, SegmentFlareSize );

			if ( front is not null ) { front.SideVisibility = 0.5f; _frontFlares.Add( front ); }
			if ( rear is not null ) { rear.SideVisibility = 0.5f; _backFlares.Add( rear ); }
		}
	}

	private void DestroyFlares()
	{
		foreach ( var flare in _frontFlares ) flare.Destroy();
		foreach ( var flare in _backFlares ) flare.Destroy();
		_frontFlares.Clear();
		_backFlares.Clear();
	}

	/// <summary>
	/// Segment <paramref name="i"/>'s middle across the car: the left (+Y) end first.
	/// </summary>
	private float SegmentY( int i ) => BarHalfWidth * (1f - (2f * i + 1f) / Math.Max( SegmentCount, 1 ));

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost ) return;

		// nobody's there to run the siren
		if ( SirenOn && !(Vehicle?.Seat?.IsOccupied ?? false) )
			SirenOn = false;

		if ( !IsEmergencyVehicle && (LightsOn || SirenOn) )
		{
			LightsOn = false;
			SirenOn = false;
		}
	}

	protected override void OnUpdate()
	{
		var on = LightsOn && IsEmergencyVehicle;
		var count = _levels.Length;

		for ( var i = 0; i < count; i++ )
		{
			_levels[i] = on ? SegmentLevel( Pattern, i, count, Time.Now / MathF.Max( PatternSpeed, 0.05f ) ) : 0f;
			_colors[i] = Pattern is LightPattern.ArrowLeft or LightPattern.ArrowRight or LightPattern.CentreOut
				? AmberColor
				: (SegmentY( i ) >= 0 ? RedColor : BlueColor);
		}

		for ( var i = 0; i < _frontFlares.Count && i < count; i++ ) _frontFlares[i].Update( _colors[i], _levels[i] * SegmentFlareBrightness );
		for ( var i = 0; i < _backFlares.Count && i < count; i++ ) _backFlares[i].Update( _colors[i], _levels[i] * SegmentFlareBrightness );

		// each side's point light shows that half of the bar
		UpdateLights( LeftLights, on, 0, count / 2 );
		UpdateLights( RightLights, on, count / 2, count );

		UpdateSiren();
	}

	/// <summary>
	/// How lit segment <paramref name="i"/> of <paramref name="count"/> is (0 or 1) at <paramref name="time"/>,
	/// counted in pattern cycles.
	/// </summary>
	public static float SegmentLevel( LightPattern pattern, int i, int count, float time )
	{
		var left = i < count / 2 || (count % 2 == 1 && i == count / 2);

		switch ( pattern )
		{
			case LightPattern.Alternate:
			{
				var phase = Frac( time * 1.4f );
				return (phase < 0.5f) == left ? 1f : 0f;
			}

			case LightPattern.DoubleFlash:
			{
				var phase = Frac( time * 1.4f );
				if ( (phase < 0.5f) != left ) return 0f;
				var half = Frac( phase * 2f );
				return half < 0.3f || (half >= 0.45f && half < 0.75f) ? 1f : 0f;
			}

			case LightPattern.QuadFlash:
			{
				var phase = Frac( time );
				if ( (phase < 0.5f) != left ) return 0f;
				// four flashes in the half: on for the first part of each quarter
				return Frac( phase * 8f ) < 0.55f ? 1f : 0f;
			}

			case LightPattern.AllFlash:
				return Frac( time * 3f ) < 0.5f ? 1f : 0f;

			case LightPattern.ArrowLeft:
			case LightPattern.ArrowRight:
			case LightPattern.CentreOut:
			{
				// fill one step at a time, hold full for a beat, then dark for a beat
				int order, steps;
				if ( pattern == LightPattern.CentreOut )
				{
					var middle = (count - 1) * 0.5f;
					order = (int)MathF.Floor( MathF.Abs( i - middle ) );
					steps = (count + 1) / 2;
				}
				else
				{
					// the left end is segment 0: a left arrow fills from the right end
					order = pattern == LightPattern.ArrowLeft ? count - 1 - i : i;
					steps = count;
				}

				var step = (int)MathF.Floor( Frac( time * 0.8f ) * (steps + 3) );
				return step < steps + 2 && order <= step ? 1f : 0f;
			}
		}

		return 0f;
	}

	private static float Frac( float x ) => x - MathF.Floor( x );

	private void UpdateLights( List<PointLight> lights, bool on, int from, int to )
	{
		// the side's colour is that of its brightest lit segment
		var level = 0f;
		var color = Color.Black;
		for ( var i = from; i < to && i < _levels.Length; i++ )
		{
			if ( _levels[i] <= level ) continue;
			level = _levels[i];
			color = _colors[i];
		}

		// light ranges are world units; the parent transform only scales their positions
		var scale = MathF.Max( MathF.Abs( Vehicle.IsValid() ? Vehicle.WorldScale.z : WorldScale.z ), 0.001f );

		foreach ( var light in lights )
		{
			if ( !light.IsValid() ) continue;

			light.Enabled = on && level > 0f;
			light.Radius = Range * scale;
			light.LightColor = (color * (Brightness * level)).WithAlpha( 1 );
		}
	}

	private void UpdateSiren()
	{
		if ( SirenOn && SirenSound is not null )
		{
			// start it, or start it again if the sound doesn't loop by itself
			if ( _siren.IsValid() && !_siren.IsStopped ) return;

			_siren = Sound.Play( SirenSound, WorldPosition );
			if ( _siren.IsValid() )
			{
				_siren.Parent = GameObject;
				_siren.FollowParent = true;
			}
		}
		else if ( _siren.IsValid() )
		{
			_siren.Stop( 0.2f );
			_siren = null;
		}
	}

	protected override void OnDestroy()
	{
		_siren?.Stop();
		_siren = null;
		DestroyFlares();
		EmergencyLightMenu.Close( this );
	}
}
