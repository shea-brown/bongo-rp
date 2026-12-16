/// <summary>
/// Draws a <see cref="MethLab"/>'s dressing and effects on this peer, never networked: a beaker on the table (the
/// sbox.game model <see cref="BeakerModel"/> once it loads, nothing until then), a stock gas cylinder beside it, smoke
/// while a batch cooks (the engine's smoke template, as <c>CarTyreSmoke</c> and <c>CarHealth</c> use; thicker and
/// darker the hotter it is, so police can spot a lab), the engine's ignite fire while it burns, and a small status glow
/// (blue cold, green in the band, red hot; <c>bongo.meth.lab_glow 0</c> turns it off).
///
/// The fuller process (MethLab.Process.cs, 2026-12-14): the supplies stand on the table as they're added; the beaker
/// rocks side to side while it's shaken (with a sloshing rattle); trays appear on the table for the pour (drawn as the
/// tray props will be, <see cref="MethTrayView"/>), the beaker tips towards them with a stream into the tray (or past it
/// when spilling, into a puddle), the sheets fill. After the pour the trays are props of their own (<see cref="MethTray"/>).
/// The cooling rack is the lab's own (MethLab.Rack.cs). Sounds (tools/audio/make_meth_sounds.py): the shake; a bubbling
/// loop while cooking, louder and faster as it heats; steam when overheating; the pour. <c>bongo.meth.volume</c> sets their
/// volume on this machine.
/// </summary>
public sealed class MethLabVisual : Component
{
	/// <summary>
	/// sbox.game "Beaker" by polyrats (2026-12-14: summary "ayo, mista white", 3,628 users, no licence field set; a 2.4 MB
	/// package). Not yet seen in game; its size isn't known, so it's fitted to <see cref="BeakerHeight"/>.
	/// </summary>
	public const string BeakerModel = "polyrats.untitled_6";

	/// <summary>Stock: the engine's industrial gas cylinder, stood beside the table (dressing only, no collision).</summary>
	public const string CylinderModel = "models/sbox/industrial/gas_cylinder/gas_cylinder_01a.vmdl";

	/// <summary>Stock pictures of the supplies, as their pocket tiles use (DrugCatalog), stood on the table while loading.</summary>
	static readonly string[] SupplyModels =
	[
		"models/citizen_props/cardboardbox01.vmdl",
		"models/sbox/industrial/petrol_can/petrol_can_01.vmdl",
		CylinderModel,
	];

	static readonly float[] SupplyHeights = [7f, 10f, 11f];

	public const string BubbleSound = "bongo/sounds/meth_bubble.sound";
	public const string SteamSound = "bongo/sounds/meth_steam.sound";
	public const string PourSound = "bongo/sounds/meth_pour.sound";
	public const string SizzleSound = "bongo/sounds/meth_sizzle.sound";
	public const string CrackSound = "bongo/sounds/meth_crack.sound";
	public const string ShatterSound = "bongo/sounds/meth_shatter.sound";
	public const string ShakeSound = "bongo/sounds/meth_shake.sound";

	internal const string SmokePrefab = "templates/gameobject/particles - smoke.prefab";
	internal const float SmokeBrightness = 3f;
	const string FirePrefab = "/prefabs/engine/ignite.prefab";
	const string FlatMaterial = MethTrayView.FlatMaterial;

	const float BeakerHeight = 14f;

	static Color HotTint => MethTrayView.HotTint;

	GameObject _beakerObject;
	ModelRenderer _beaker;
	Model _beakerDrawn;
	GameObject _smoke;
	ParticleEffect _smokeEffect;
	bool _smokeFailed;
	GameObject _fire;
	PointLight _glow;
	BBox _bounds;
	RealTimeSince _sinceCheck = 999f;
	Material _flat;

	Vector3 _beakerTop;

	// the process
	readonly GameObject[] _supplies = new GameObject[3];
	readonly List<MethTrayView.View> _trays = new();
	GameObject _stream;
	GameObject _puddle;
	Vector3 _trayHalf;

	// sounds
	SoundHandle _bubble;
	SoundHandle _steam;
	SoundHandle _pour;
	SoundHandle _supplyPour;
	SoundHandle _shake;
	RealTimeUntil _supplyPourStop;
	bool _seen;
	int _lastSupplyPours;
	float _shakePhase;

	protected override void OnStart()
	{
		if ( Application.IsDedicatedServer ) return;

		_flat = Material.Load( FlatMaterial );

		var stock = Model.Load( MethLab.StockLabModel );
		_bounds = stock is { IsError: false } ? stock.Bounds : new BBox( new Vector3( -16, -16, 0 ), new Vector3( 16, 16, 40 ) );

		// the beaker at the table's far end from the trays: a pivot at its foot (it tips about that to pour) and the model
		_beakerObject = MakeChild( "Lab beaker" );
		_beakerTop = MethLab.BeakerSpot;
		_beakerObject.LocalPosition = _beakerTop;
		_beaker = MakeChild( "Lab beaker model", _beakerObject ).Components.Create<ModelRenderer>();
		CloudModels.Preload( [BeakerModel] );

		// a gas cylinder standing beside the table, scaled to about two thirds of its height
		var cylinderModel = Model.Load( CylinderModel );
		if ( cylinderModel is { IsError: false } )
		{
			var cylinder = MakeChild( "Lab gas cylinder" );
			var size = cylinderModel.Bounds.Size;
			var scale = Math.Clamp( _bounds.Size.z * 0.66f / MathF.Max( 1f, size.z ), 0.2f, 2f );
			cylinder.LocalTransform = new Transform(
				new Vector3( _bounds.Center.x, _bounds.Maxs.y + size.y * 0.5f * scale + 2f, _bounds.Mins.z - cylinderModel.Bounds.Mins.z * scale ),
				Rotation.Identity,
				scale );
			cylinder.Components.Create<ModelRenderer>().Model = cylinderModel;
		}

		var glow = MakeChild( "Lab glow" );
		glow.LocalPosition = new Vector3( _bounds.Center.x, _bounds.Center.y, _bounds.Maxs.z + 12f );
		_glow = glow.Components.Create<PointLight>();
		_glow.Radius = 110f;
		_glow.Shadows = false;
		_glow.Enabled = false;

		// the trays are the props' size (38 by 30, to fill a rack shelf: MethLab.Rack.cs)
		_trayHalf = MethTray.Size * 0.5f;
	}

	GameObject MakeChild( string name, GameObject parent = null )
	{
		var go = Scene.CreateObject();
		go.Name = name;
		MakeLocal( go );
		go.SetParent( parent ?? GameObject, false );
		go.LocalTransform = global::Transform.Zero;
		return go;
	}

	/// <summary>A tinted engine cube of this size (centred on its position), a child of <paramref name="parent"/>.</summary>
	GameObject MakeBox( string name, GameObject parent, Vector3 position, Vector3 size, Color tint, Rotation? rotation = null )
	{
		var go = MakeChild( name, parent );
		go.LocalPosition = position;
		go.LocalRotation = rotation ?? Rotation.Identity;
		go.LocalScale = size / Model.Cube.Bounds.Size;
		var renderer = go.Components.Create<ModelRenderer>();
		renderer.Model = Model.Cube;
		renderer.Tint = tint;
		if ( _flat is not null ) renderer.MaterialOverride = _flat;
		return go;
	}

	static void MakeLocal( GameObject go )
	{
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		go.NetworkMode = NetworkMode.Never;
	}

	protected override void OnUpdate()
	{
		if ( Application.IsDedicatedServer ) return;

		var lab = GameObject.GetComponent<MethLab>();
		if ( !lab.IsValid() ) return;

		// every frame: what moves smoothly, and the sounds
		UpdateProcess( lab );
		UpdateSounds( lab );

		if ( _sinceCheck < 0.25f ) return;
		_sinceCheck = 0;

		UpdateBeaker();
		UpdateSupplies( lab );

		var state = lab.State;
		var low = MethLab.BandLow;
		var high = MethLab.BandHigh;

		// smoke: a wisp once it's warm, thicker towards the top of the band, dark and heavy when too hot or burning;
		// steam off the trays while they're hot
		var heat = Math.Clamp( (lab.Temperature - MethLab.Ambient) / MathF.Max( 1f, high - MethLab.Ambient ), 0f, 1.5f );
		var at = new Vector3( _bounds.Center.x, _bounds.Center.y, _bounds.Maxs.z + 4f );
		float rate;
		Color tint;
		switch ( state )
		{
			case MethLabState.Burning:
				rate = 40f; tint = new Color( 0.18f, 0.18f, 0.18f ); break;
			case MethLabState.Cooking when lab.TooHot:
				rate = 30f; tint = new Color( 0.45f, 0.45f, 0.42f ); break;
			case MethLabState.Cooking:
				rate = heat < 0.4f ? 0f : 4f + 16f * heat; tint = new Color( 0.95f, 0.95f, 0.85f ); break;
			case MethLabState.Pouring:
				rate = 6f; tint = new Color( 0.97f, 0.97f, 0.95f ); at = TraysCentre( lab ) + Vector3.Up * 3f; break;
			default:
				rate = 0f; tint = Color.White; break;
		}
		SetSmoke( tint, rate, at );

		// fire
		if ( state == MethLabState.Burning && !_fire.IsValid() )
			_fire = MakeFire();
		else if ( state != MethLabState.Burning && _fire.IsValid() )
		{
			_fire.Destroy();
			_fire = null;
		}

		// status glow
		if ( _glow.IsValid() )
		{
			var on = MethLab.Glow && state is not (MethLabState.Empty or MethLabState.Loading);
			_glow.Enabled = on;
			if ( on )
			{
				_glow.LightColor = state switch
				{
					MethLabState.Burning => new Color( 1f, 0.35f, 0.05f ) * 3f,
					MethLabState.Done => new Color( 0.4f, 0.75f, 1f ) * 1.5f,
					MethLabState.Pouring => new Color( 1f, 0.75f, 0.35f ) * 1.3f,
					MethLabState.Mixing => new Color( 0.85f, 0.55f, 1f ) * 1.2f,
					_ when lab.TooHot => new Color( 1f, 0.15f, 0.1f ) * 2f,
					_ when lab.TooCold => new Color( 0.3f, 0.5f, 1f ) * 1.2f,
					_ => new Color( 0.3f, 1f, 0.4f ) * 1.5f,
				};
			}
		}
	}

	void UpdateBeaker()
	{
		if ( !_beaker.IsValid() ) return;

		var model = CloudModels.Get( BeakerModel );
		if ( model is null || model == _beakerDrawn ) return;

		_beakerDrawn = model;
		_beaker.Model = model;

		// fit to a set height, standing on the table top: the model's object is a child of the pivot at the table top,
		// so it's offset only by the model's own centre (a component's LocalTransform is its object's: the stove-top
		// offset was overwritten once, which dropped the beaker inside the lab, 2026-12-14)
		var bounds = model.Bounds;
		var scale = Math.Clamp( BeakerHeight / MathF.Max( 0.5f, bounds.Size.z ), 0.05f, 10f );
		var centre = bounds.Center * scale;
		_beaker.GameObject.LocalTransform = new Transform( new Vector3( -centre.x, -centre.y, -bounds.Mins.z * scale ), Rotation.Identity, scale );
	}

	// ---- the supplies on the table while loading ----

	void UpdateSupplies( MethLab lab )
	{
		for ( var i = 0; i < _supplies.Length; i++ )
		{
			var show = lab.State == MethLabState.Loading && lab.HasSupply( i );
			if ( show && !_supplies[i].IsValid() )
				_supplies[i] = MakeSupply( i );
			else if ( !show && _supplies[i].IsValid() )
			{
				_supplies[i].Destroy();
				_supplies[i] = null;
			}
		}
	}

	GameObject MakeSupply( int index )
	{
		var model = Model.Load( SupplyModels[index] );
		if ( model is not { IsError: false } ) return null;

		var spots = new[]
		{
			new Vector3( _bounds.Center.x - _bounds.Size.x * 0.3f, _bounds.Center.y + _bounds.Size.y * 0.22f, _bounds.Maxs.z ),
			new Vector3( _bounds.Center.x + _bounds.Size.x * 0.3f, _bounds.Center.y + _bounds.Size.y * 0.22f, _bounds.Maxs.z ),
			new Vector3( _bounds.Center.x + _bounds.Size.x * 0.15f, _bounds.Center.y - _bounds.Size.y * 0.2f, _bounds.Maxs.z ),
		};

		var bounds = model.Bounds;
		var scale = Math.Clamp( SupplyHeights[index] / MathF.Max( 0.5f, bounds.Size.z ), 0.05f, 4f );
		var go = MakeChild( "Lab supply" );
		go.LocalTransform = new Transform(
			spots[index] + new Vector3( -bounds.Center.x * scale, -bounds.Center.y * scale, -bounds.Mins.z * scale ),
			Rotation.FromYaw( 20f + index * 35f ),
			scale );
		go.Components.Create<ModelRenderer>().Model = model;
		return go;
	}

	// ---- trays, sheets, the pour ----

	/// <summary>Tray i on the table (its base centre): the same spots the tray props are made at.</summary>
	static Vector3 TableSpot( int index, int count ) => MethLab.TableSpot( index, count );

	Vector3 TraysCentre( MethLab lab )
	{
		var count = Math.Max( 1, lab.TrayTotal );
		var sum = Vector3.Zero;
		for ( var i = 0; i < count; i++ )
			sum += TableSpot( i, count );
		return sum / count;
	}

	/// <summary>Where a spill lands: on the table between the beaker and the trays.</summary>
	Vector3 PuddleSpot
	{
		get
		{
			var trays = TableSpot( 0, 1 );
			return new Vector3( (trays.x + _trayHalf.x + _beakerTop.x) * 0.5f, _bounds.Center.y + _bounds.Size.y * 0.12f, _bounds.Maxs.z + 0.05f );
		}
	}

	void UpdateProcess( MethLab lab )
	{
		var state = lab.State;
		var showTrays = state == MethLabState.Pouring && lab.TrayTotal > 0;

		if ( !showTrays )
		{
			ClearTrays();
			SetBeakerTilt( state == MethLabState.Mixing ? ShakeTilt( lab ) : 0f, Vector3.Left );
			return;
		}

		var count = Math.Max( 1, lab.TrayTotal );
		if ( _trays.Count != count )
		{
			ClearTrays();
			for ( var i = 0; i < count; i++ )
			{
				var view = MethTrayView.Build( GameObject, $"Lab tray {i + 1}", _flat );
				view.Root.LocalPosition = TableSpot( i, count );
				_trays.Add( view );
			}
		}

		// the sheets: each tray fills in turn with what made it in
		var kept = Math.Clamp( lab.Poured - lab.Spilled, 0f, 1f );
		for ( var i = 0; i < count; i++ )
			MethTrayView.Apply( _trays[i], Math.Clamp( kept * count - i, 0f, 1f ), HotTint, 0, 1, false, 0, _flat );

		// the pour: the beaker tips towards the tray it's filling, a stream runs into it (or past it, spilling)
		var target = Math.Clamp( (int)(kept * count), 0, count - 1 );
		var trayTop = TableSpot( target, count ) + new Vector3( _trayHalf.x * 0.5f, 0f, 1.5f );
		var towards = (trayTop - _beakerTop).WithZ( 0f );
		towards = towards.Length > 0.1f ? towards.Normal : Vector3.Backward;

		SetBeakerTilt( lab.Tilt, towards );

		var flow = MethLab.PourFlow( lab.Tilt ) * MathF.Max( 0.5f, MethLab.PourSeconds );
		if ( flow > 0.01f )
		{
			var spill = MethLab.SpillShare( lab.Tilt ) / 0.6f;
			var lip = _beakerTop + Vector3.Up * (BeakerHeight * (1f - 0.35f * lab.Tilt)) + towards * (3f + 5f * lab.Tilt);
			var end = Vector3.Lerp( trayTop, PuddleSpot, spill * 0.8f );
			var width = 0.35f + 0.5f * Math.Clamp( flow, 0f, 1.5f );
			if ( !_stream.IsValid() ) _stream = MakeBox( "Lab pour", GameObject, Vector3.Zero, Vector3.One, HotTint );
			var along = end - lip;
			_stream.Enabled = true;
			_stream.LocalPosition = lip + along * 0.5f;
			_stream.LocalRotation = Rotation.LookAt( along.Normal );
			_stream.LocalScale = new Vector3( along.Length, width, width ) / Model.Cube.Bounds.Size;
		}
		else if ( _stream.IsValid() )
			_stream.Enabled = false;

		// the spill on the table
		if ( lab.Spilled > 0.005f )
		{
			var size = MathF.Sqrt( lab.Spilled ) * 16f + 2f;
			if ( !_puddle.IsValid() ) _puddle = MakeBox( "Lab spill", GameObject, PuddleSpot, Vector3.One, HotTint );
			_puddle.LocalPosition = PuddleSpot + Vector3.Up * 0.05f;
			_puddle.LocalScale = new Vector3( size, size * 0.75f, 0.12f ) / Model.Cube.Bounds.Size;
		}
		else if ( _puddle.IsValid() )
		{
			_puddle.Destroy();
			_puddle = null;
		}
	}

	/// <summary>The beaker rocking side to side while it's shaken: harder shaking, wider and faster.</summary>
	float ShakeTilt( MethLab lab )
	{
		var level = lab.ShakeLevel;
		if ( MethLab.LocalShaking == lab ) level = Math.Clamp( MethLab.LocalShakeSpeed / MathF.Max( 10f, MethLab.ShakeSpeed ), 0f, 3f );
		if ( level < 0.02f ) return 0f;

		_shakePhase += Time.Delta * (10f + 8f * MathF.Min( level, 2f ));
		return MathF.Sin( _shakePhase ) * 0.12f * MathF.Min( level, 1.5f );
	}

	void SetBeakerTilt( float tilt, Vector3 towards )
	{
		if ( !_beakerObject.IsValid() ) return;

		// tipping about the beaker's foot, the top towards the tray (up x towards is the axis that does that); negative
		// tips the other way (the shake)
		_beakerObject.LocalRotation = MathF.Abs( tilt ) > 0.001f ? Rotation.FromAxis( Vector3.Cross( Vector3.Up, towards ).Normal, tilt * 105f ) : Rotation.Identity;
	}

	void ClearTrays()
	{
		foreach ( var tray in _trays )
			if ( tray.Root.IsValid() ) tray.Root.Destroy();
		_trays.Clear();

		if ( _stream.IsValid() ) _stream.Destroy();
		_stream = null;
		if ( _puddle.IsValid() ) _puddle.Destroy();
		_puddle = null;
	}

	// ---- sounds ----

	static float Volume => Math.Clamp( MethLab.SoundVolume, 0f, 1f );

	void UpdateSounds( MethLab lab )
	{
		var state = lab.State;
		var position = WorldTransform.PointToWorld( new Vector3( _bounds.Center.x, _bounds.Center.y, _bounds.Maxs.z + 6f ) );
		var volume = Volume;

		// bubbling while it cooks: from a simmer as it warms to a rolling boil at the top of the band and past it
		var heat = Math.Clamp( (lab.Temperature - MethLab.Ambient) / MathF.Max( 1f, MethLab.BandHigh - MethLab.Ambient ), 0f, 1.3f );
		var bubbling = (state == MethLabState.Cooking && heat > 0.25f) || state == MethLabState.Burning;
		Loop( ref _bubble, BubbleSound, bubbling && volume > 0f, position,
			volume * (state == MethLabState.Burning ? 1f : 0.2f + 0.8f * Math.Clamp( (heat - 0.25f) / 0.75f, 0f, 1f )),
			state == MethLabState.Burning ? 1.3f : 0.8f + 0.35f * heat );

		// the shake: a sloshing rattle, louder and quicker the harder it's shaken
		var shake = state == MethLabState.Mixing ? Math.Clamp( lab.ShakeLevel, 0f, 2f ) : 0f;
		if ( state == MethLabState.Mixing && MethLab.LocalShaking == lab ) shake = Math.Clamp( MethLab.LocalShakeSpeed / MathF.Max( 10f, MethLab.ShakeSpeed ), 0f, 2f );
		Loop( ref _shake, ShakeSound, shake > 0.05f && volume > 0f, position, volume * Math.Clamp( 0.3f + 0.6f * shake, 0f, 1f ), 0.85f + 0.2f * MathF.Min( shake, 1.5f ) );

		// steam: overheating (louder as the danger fills), the pour
		var steam = 0f;
		if ( state == MethLabState.Cooking && lab.TooHot ) steam = 0.45f + 0.55f * lab.Danger;
		else if ( state == MethLabState.Pouring ) steam = 0.3f;
		var trays = _trays.Count > 0 ? WorldTransform.PointToWorld( TraysCentre( lab ) ) : position;
		Loop( ref _steam, SteamSound, steam > 0.01f && volume > 0f, state == MethLabState.Cooking ? position : trays, volume * steam, 1f );

		// the pour, with the flow
		var flow = state == MethLabState.Pouring ? MethLab.PourFlow( lab.Tilt ) * MathF.Max( 0.5f, MethLab.PourSeconds ) : 0f;
		Loop( ref _pour, PourSound, flow > 0.01f && volume > 0f, trays, volume * (0.45f + 0.4f * Math.Clamp( flow, 0f, 1.3f )), 0.9f + 0.15f * Math.Clamp( flow, 0f, 1.3f ) );

		// one-shots from what changed (not on the first look, so joining doesn't replay the past)
		if ( !_seen )
		{
			_seen = true;
			_lastSupplyPours = lab.SupplyPours;
			return;
		}

		if ( lab.SupplyPours != _lastSupplyPours )
		{
			if ( lab.SupplyPours > _lastSupplyPours && lab.SupplyPours - _lastSupplyPours <= 2 && volume > 0f && BongoSounds.Get( PourSound ) is { } pour )
			{
				_supplyPour?.Stop( 0.1f );
				_supplyPour = Sound.Play( pour, position );
				if ( _supplyPour is not null ) _supplyPour.Volume = volume * 0.7f;
				_supplyPourStop = MathF.Max( 0.3f, MethLab.LoadSeconds );
			}
			_lastSupplyPours = lab.SupplyPours;
		}

		if ( _supplyPour is not null && _supplyPourStop <= 0f )
		{
			_supplyPour.Stop( 0.15f );
			_supplyPour = null;
		}
	}

	internal static void OneShot( string path, Vector3 position, float volume )
	{
		if ( volume <= 0.001f || BongoSounds.Get( path ) is not { } sound ) return;
		var handle = Sound.Play( sound, position );
		if ( handle is not null ) handle.Volume = volume;
	}

	/// <summary>Keeps a looping sound going (restarted when it ends), following the lab, or stops it.</summary>
	internal static void Loop( ref SoundHandle handle, string path, bool want, Vector3 position, float volume, float pitch )
	{
		if ( !want )
		{
			if ( handle is not null && handle.IsValid() && !handle.IsStopped ) handle.Stop( 0.3f );
			handle = null;
			return;
		}

		if ( handle is null || !handle.IsValid() || handle.IsStopped )
		{
			if ( BongoSounds.Get( path ) is not { } sound ) return;
			handle = Sound.Play( sound, position );
			if ( handle is null ) return;
		}

		handle.Position = position;
		handle.Volume = volume;
		handle.Pitch = pitch;
	}

	void StopSounds()
	{
		foreach ( var handle in new[] { _bubble, _steam, _pour, _supplyPour, _shake } )
			if ( handle is not null && handle.IsValid() && !handle.IsStopped ) handle.Stop( 0.2f );
		_bubble = _steam = _pour = _supplyPour = _shake = null;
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

	// ---- smoke and fire ----

	void SetSmoke( Color tint, float rate, Vector3 at )
	{
		if ( rate <= 0 && !_smoke.IsValid() ) return;
		if ( _smokeFailed ) return;

		if ( !_smoke.IsValid() )
		{
			_smoke = GameObject.Clone( SmokePrefab, new CloneConfig { Parent = GameObject, Transform = new Transform( at ), StartEnabled = false } );
			_smokeEffect = _smoke.IsValid() ? _smoke.GetComponentInChildren<ParticleEffect>( true ) : null;
			if ( !_smokeEffect.IsValid() )
			{
				_smoke?.Destroy();
				_smoke = null;
				_smokeFailed = true;
				Log.Warning( $"MethLab: couldn't load {SmokePrefab}, no lab smoke" );
				return;
			}

			_smoke.Name = "Lab smoke";
			MakeLocal( _smoke );

			// a cap for slow machines (the 970-class player spec)
			_smokeEffect.MaxParticles = 40;
			_smokeEffect.Lifetime = new ParticleFloat( 3f, 5f );
			// the template's sprite is dark and unlit, so a pale tint alone still drew a black cloud over the table
			// (seen 2026-12-14); brighter, so steam reads pale and burning reads mid grey
			_smokeEffect.Brightness = SmokeBrightness;

			foreach ( var renderer in _smoke.GetComponentsInChildren<ParticleSpriteRenderer>( true ) )
				renderer.Shadows = false;

			foreach ( var sphere in _smoke.GetComponentsInChildren<ParticleSphereEmitter>( true ) )
				sphere.Radius = 6f;

			_smoke.Enabled = true;
		}

		_smoke.LocalPosition = at;
		_smokeEffect.Tint = tint;
		foreach ( var emitter in _smoke.GetComponentsInChildren<ParticleEmitter>( true ) )
		{
			emitter.Rate = rate;
			emitter.Enabled = rate > 0;
		}
	}

	/// <summary>The engine's ignite fire over the lab, without its FireDamage (the explosion is the damage) and capped.</summary>
	GameObject MakeFire()
	{
		var fire = GameObject.Clone( FirePrefab, new CloneConfig { Parent = GameObject, Transform = global::Transform.Zero, StartEnabled = false } );
		if ( !fire.IsValid() )
		{
			Log.Warning( $"MethLab: couldn't load {FirePrefab}, no fire" );
			return null;
		}

		fire.Name = "Lab fire";
		MakeLocal( fire );

		foreach ( var damage in fire.GetComponentsInChildren<FireDamage>( true ).ToList() )
			damage.Destroy();

		foreach ( var model in fire.GetComponentsInChildren<ParticleModelEmitter>( true ) )
			model.Target = GameObject;

		foreach ( var effect in fire.GetComponentsInChildren<ParticleEffect>( true ) )
			effect.MaxParticles = Math.Min( effect.MaxParticles, 60 );

		foreach ( var lights in fire.GetComponentsInChildren<ParticleLightRenderer>( true ) )
			lights.MaximumLights = Math.Min( lights.MaximumLights, 2 );

		fire.Enabled = true;
		return fire;
	}
}
