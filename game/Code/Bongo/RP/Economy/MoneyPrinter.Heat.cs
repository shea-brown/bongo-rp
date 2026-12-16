using Sandbox.UI;

/// <summary>
/// bongo.game: a printer's heat, fire and the hum (docs/jobs-crime-and-trade.md, "Built: printer upgrades and racks").
/// Host: printing adds heat, the printer sheds a share of its heat each second (more with Cooling and in a rack), a
/// burning rack-mate adds more. At 100% it catches fire and breaks <see cref="PrinterRules.FireSeconds"/> later with
/// its cash. Every peer draws it: smoke from <see cref="PrinterRules.SmokeAt"/> (the engine's smoke template, as
/// MethLabVisual and CarTyreSmoke use), the engine's ignite fire, a money label that warms from white to red, and the
/// printing hum on a loop (the prefab's own sound plays its 80 s file once; with <see cref="PrinterRules.Hum"/> on we
/// switch that off and loop it ourselves, quieter with the Silencer, a little higher with each overclock level).
/// </summary>
public sealed partial class MoneyPrinter
{
	const string SmokePrefab = "templates/gameobject/particles - smoke.prefab";
	const string FirePrefab = "/prefabs/engine/ignite.prefab";
	const string HumSound = "bongo/rp/sounds/printer.sound";

	/// <summary>0 to 100: at 100 it catches fire. Synced in steps of a quarter (host truth is <see cref="_heat"/>).</summary>
	[Sync( SyncFlags.FromHost )] public float Heat { get; set; }

	[Sync( SyncFlags.FromHost )] public bool OnFire { get; set; }

	/// <summary>Seconds left before a burning printer breaks.</summary>
	[Sync( SyncFlags.FromHost )] public float FireLeft { get; set; }

	float _heat;
	bool _smokeWarned;

	/// <summary>Heat gained each second while it prints, with its overclock.</summary>
	public float HeatGain => Math.Max( 0f, PrinterRules.HeatRate ) * (1f + Math.Max( 0f, PrinterRules.OverclockHeat ) / 100f * OverclockLevel);

	/// <summary>How much faster than stock it sheds heat: Cooling levels and the rack's fans.</summary>
	public float CoolScale => 1f + Math.Max( 0f, PrinterRules.CoolingBonus ) / 100f * CoolingLevel
		+ (IsRacked ? Math.Max( 0f, PrinterRules.RackCooling ) / 100f : 0f);

	/// <summary>Where its heat settles while it prints (over 100: it will catch fire).</summary>
	public float SettleHeat => PrinterRules.HeatRate <= 0f ? 0f : HeatGain / MathF.Max( 0.0001f, PrinterRules.CoolRate * CoolScale );

	public bool IsSmoking => OnFire || Heat >= PrinterRules.SmokeAt;

	// ---- host ----

	void UpdateHeat( float dt )
	{
		var gain = IsPrinting ? HeatGain : 0f;

		// a burning printer in the same rack cooks its neighbours
		if ( IsRacked && PrinterRules.RackFireSpread > 0f && CurrentRack is { } rack && rack.Printers.Any( x => x != this && x.OnFire ) )
			gain += PrinterRules.RackFireSpread;

		var loss = Math.Max( 0f, PrinterRules.CoolRate ) * CoolScale * _heat;
		_heat = Math.Clamp( _heat + (gain - loss) * dt, 0f, 100f );

		if ( MathF.Abs( _heat - Heat ) >= 0.25f || (_heat <= 0f && Heat > 0f) || (_heat >= 100f && Heat < 100f) )
			Heat = _heat;

		if ( _heat >= 100f && gain > 0f )
		{
			Ignite();
			return;
		}

		if ( !_smokeWarned && _heat >= PrinterRules.SmokeAt )
		{
			_smokeWarned = true;
			TellOwner( "local_fire_department", Color.Orange, $"Your {Title} is overheating! Switch it off or cool it ({(int)_heat}%)." );
		}
		else if ( _smokeWarned && _heat < PrinterRules.SmokeAt - 10f )
		{
			_smokeWarned = false;
		}
	}

	void TellOwner( string icon, Color color, string text )
	{
		if ( PrinterRules.OverheatNotice && Owner is { } owner )
			Notices.SendNotice( owner, icon, color, text, 5 );
	}

	/// <summary>Host: catches fire now (also /crimetest printer fire).</summary>
	internal void Ignite()
	{
		if ( !Networking.IsHost || OnFire || _destroyedByDamage ) return;

		_heat = 100f;
		Heat = 100f;
		OnFire = true;
		FireLeft = MathF.Max( 1f, PrinterRules.FireSeconds );

		Log.Info( $"[Crime] {Title} owned by {Owner?.DisplayName ?? "nobody"} caught fire at {WorldPosition} ({StoredMoney} in it, overclock {OverclockLevel}, cooling {CoolingLevel}{(IsRacked ? ", racked" : "")})" );
		TellOwner( "local_fire_department", Color.Red, $"Your {Title} caught fire! It's done for." );
	}

	/// <summary>Host: burnt out; the printer and its cash are gone.</summary>
	void BurnOut()
	{
		if ( _destroyedByDamage ) return;
		_destroyedByDamage = true;

		Log.Info( $"[Crime] {Title} owned by {Owner?.DisplayName ?? "nobody"} burnt out at {WorldPosition}, {StoredMoney} lost" );
		StoredMoney = 0;
		PlayDestroyEffects( WorldPosition );
		GameObject.Destroy();
	}

	/// <summary>Host: sets the heat (admin tests). Puts out a fire when set below 100.</summary>
	internal void SetHeat( float heat )
	{
		if ( !Networking.IsHost ) return;

		_heat = Math.Clamp( heat, 0f, 100f );
		Heat = _heat;
		if ( _heat < 100f && OnFire )
		{
			OnFire = false;
			FireLeft = 0f;
		}
		_smokeWarned = _heat >= PrinterRules.SmokeAt;
	}

	// ---- every peer: smoke, fire, label, hum ----

	GameObject _smoke;
	ParticleEffect _smokeEffect;
	bool _smokeFailed;
	GameObject _fire;
	SoundHandle _hum;
	SoundPointComponent _stockSound;
	bool _stockSoundChecked;
	RealTimeSince _sinceEffects = 999f;

	void UpdateEffects()
	{
		if ( Application.IsDedicatedServer ) return;

		// the hum follows the printer every frame; the rest four times a second
		UpdateHum();

		if ( _sinceEffects < 0.25f ) return;
		_sinceEffects = 0;

		// smoke: a wisp from the smoke line, thick and dark near 100% and while it burns
		var smokeAt = Math.Clamp( PrinterRules.SmokeAt, 1f, 99f );
		float rate;
		Color tint;
		if ( OnFire )
		{
			rate = 30f;
			tint = new Color( 0.16f, 0.16f, 0.16f );
		}
		else if ( Heat >= smokeAt )
		{
			var t = Math.Clamp( (Heat - smokeAt) / (100f - smokeAt), 0f, 1f );
			rate = 4f + 18f * t;
			tint = Color.Lerp( new Color( 0.85f, 0.85f, 0.82f ), new Color( 0.3f, 0.3f, 0.3f ), t );
		}
		else
		{
			rate = 0f;
			tint = Color.White;
		}
		SetSmoke( tint, rate );

		if ( OnFire && !_fire.IsValid() )
			_fire = MakeFire();
		else if ( !OnFire && _fire.IsValid() )
		{
			_fire.Destroy();
			_fire = null;
		}

		// the money label warms from white (cool) to orange (smoking) to red (burning)
		var heatColor = OnFire ? new Color( 1f, 0.25f, 0.1f )
			: Heat < 40f ? Color.White
			: Color.Lerp( Color.White, new Color( 1f, 0.45f, 0.15f ), Math.Clamp( (Heat - 40f) / MathF.Max( 1f, smokeAt - 40f ), 0f, 1f ) );
		foreach ( var label in _labels )
		{
			if ( !label.IsValid() ) continue;
			var scope = label.TextScope;
			if ( scope.TextColor == heatColor ) continue;
			scope.TextColor = heatColor;
			label.TextScope = scope;
		}
	}

	void UpdateHum()
	{
		if ( !_stockSoundChecked )
		{
			_stockSoundChecked = true;
			_stockSound = GameObject.GetComponent<SoundPointComponent>( true );
		}

		// our loop replaces the prefab's one-off hum while the convar is on
		if ( _stockSound.IsValid() && _stockSound.Enabled == PrinterRules.Hum )
			_stockSound.Enabled = !PrinterRules.Hum;

		var volume = Silenced ? Math.Clamp( PrinterRules.SilencedVolume, 0f, 1f ) : 1f;
		var want = PrinterRules.Hum && IsPrinting && volume > 0.001f;

		if ( !want )
		{
			StopHum();
			return;
		}

		if ( _hum is null || _hum.IsStopped )
		{
			_hum = Sound.Play( HumSound, WorldPosition );
			if ( _hum is null ) return;
		}

		_hum.Position = WorldPosition;
		_hum.Volume = volume;
		_hum.Pitch = 1f + 0.06f * OverclockLevel;
	}

	void StopHum()
	{
		if ( _hum is not null && !_hum.IsStopped )
			_hum.Stop( 0.3f );
		_hum = null;
	}

	protected override void OnDestroy()
	{
		StopHum();
		base.OnDestroy();
	}

	protected override void OnDisabled()
	{
		StopHum();
		base.OnDisabled();
	}

	static void MakeLocal( GameObject go )
	{
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		go.NetworkMode = NetworkMode.Never;
	}

	void SetSmoke( Color tint, float rate )
	{
		if ( rate <= 0 && !_smoke.IsValid() ) return;
		if ( _smokeFailed ) return;

		if ( !_smoke.IsValid() )
		{
			_smoke = GameObject.Clone( SmokePrefab, new CloneConfig { Parent = GameObject, Transform = new Transform( Vector3.Up * 6f ), StartEnabled = false } );
			_smokeEffect = _smoke.IsValid() ? _smoke.GetComponentInChildren<ParticleEffect>( true ) : null;
			if ( !_smokeEffect.IsValid() )
			{
				_smoke?.Destroy();
				_smoke = null;
				_smokeFailed = true;
				Log.Warning( $"MoneyPrinter: couldn't load {SmokePrefab}, no printer smoke" );
				return;
			}

			_smoke.Name = "Printer smoke";
			MakeLocal( _smoke );

			// a cap for slow machines (the 970-class player spec)
			_smokeEffect.MaxParticles = 30;
			_smokeEffect.Lifetime = new ParticleFloat( 2.5f, 4f );

			foreach ( var renderer in _smoke.GetComponentsInChildren<ParticleSpriteRenderer>( true ) )
				renderer.Shadows = false;

			foreach ( var sphere in _smoke.GetComponentsInChildren<ParticleSphereEmitter>( true ) )
				sphere.Radius = 8f;

			_smoke.Enabled = true;
		}

		_smokeEffect.Tint = tint;
		foreach ( var emitter in _smoke.GetComponentsInChildren<ParticleEmitter>( true ) )
		{
			emitter.Rate = rate;
			emitter.Enabled = rate > 0;
		}
	}

	/// <summary>The engine's ignite fire on the printer, without its FireDamage (the printer is the loss) and capped.</summary>
	GameObject MakeFire()
	{
		var fire = GameObject.Clone( FirePrefab, new CloneConfig { Parent = GameObject, Transform = global::Transform.Zero, StartEnabled = false } );
		if ( !fire.IsValid() )
		{
			Log.Warning( $"MoneyPrinter: couldn't load {FirePrefab}, no fire" );
			return null;
		}

		fire.Name = "Printer fire";
		MakeLocal( fire );

		foreach ( var damage in fire.GetComponentsInChildren<FireDamage>( true ).ToList() )
			damage.Destroy();

		foreach ( var model in fire.GetComponentsInChildren<ParticleModelEmitter>( true ) )
			model.Target = GameObject;

		foreach ( var effect in fire.GetComponentsInChildren<ParticleEffect>( true ) )
			effect.MaxParticles = Math.Min( effect.MaxParticles, 50 );

		foreach ( var lights in fire.GetComponentsInChildren<ParticleLightRenderer>( true ) )
			lights.MaximumLights = Math.Min( lights.MaximumLights, 1 );

		fire.Enabled = true;
		return fire;
	}
}
