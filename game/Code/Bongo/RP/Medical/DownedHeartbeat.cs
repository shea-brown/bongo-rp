/// <summary>
/// bongo.game: what being down feels like, for the local player only (2026-12-10: "if it kind of had like a
/// vignette to it, and maybe even like a heartbeat sound, and kind of have it like pulsating like to the heartbeat";
/// and "it should be a little bit harder to see like what's going on around you ... you're fighting for your life").
/// docs/jobs-medic-downed.md, "Built: heartbeat and vignette".
///
/// While our own player is down, every frame:
/// - a heartbeat in a lub-dub rhythm, 2D, heard only by us. No heartbeat sound ships with the engine or Sandbox, so
///   the thump is synthesised once in code (<see cref="ThumpSound"/>: a muffled low thud, felt more than heard) and
///   played twice per beat, the dub softer and a touch higher.
/// - the camera's post-processing, from our own infinite PostProcessVolume: a dark red <see cref="Vignette"/> closing
///   in, the image drained of colour and dimmed (<see cref="ColorAdjustments"/>), and a soft <see cref="Blur"/>.
///   Vignette and colour run in the engine's single "uber" post pass, so they cost next to nothing; the blur is a
///   mip-level fetch of the frame (one sample a pixel) and can be switched off (<see cref="BlurEnabled"/>).
/// - all of it swells on each beat (<see cref="Pulse"/>), in time with the sound; DownedHud pulses its tint with it.
///
/// It gets worse as the player bleeds out: <see cref="Severity"/> runs from 0 when they go down to 1 at bleed-out, the
/// heart from <see cref="StartBpm"/> to <see cref="EndBpm"/>, and the vignette, the grey and the blur close in. Early on
/// the middle of the screen stays readable, to crawl to cover and see a medic coming. It stops at once on a revive, a
/// give-up or a death (the body is no longer down, or is gone). Nothing is networked: other players see nothing.
/// </summary>
public sealed class DownedHeartbeat : GameObjectSystem<DownedHeartbeat>
{
	[ConVar( "bongo.downed_heartbeat", ConVarFlags.Saved, Help = "Hear your own heartbeat while you're down (this machine only). 0 turns the sound off; the screen effect stays." )]
	public static bool SoundEnabled { get; set; } = true;

	[ConVar( "bongo.downed_heartbeat_volume", ConVarFlags.Saved, Help = "Volume of your heartbeat while you're down, 0 to 1." )]
	public static float SoundVolume { get; set; } = 1f;

	[ConVar( "bongo.downed_blur", ConVarFlags.Saved, Help = "Blur the screen while you're down, more as you bleed out (low-spec: 0 skips the blur pass; the vignette and grey stay)." )]
	public static bool BlurEnabled { get; set; } = true;

	/// <summary>Heart rate when the player goes down, beats a minute.</summary>
	public const float StartBpm = 60f;

	/// <summary>Heart rate at bleed-out.</summary>
	public const float EndBpm = 120f;

	/// <summary>True while our own player is down and the effect runs.</summary>
	public static bool Active { get; private set; }

	/// <summary>0 when we went down, 1 at bleed-out.</summary>
	public static float Severity { get; private set; }

	/// <summary>The current heart rate, beats a minute (0 when not down).</summary>
	public static float Bpm { get; private set; }

	/// <summary>0 to 1: how far the screen has swollen with the current beat (the lub, then the smaller dub).</summary>
	public static float Pulse { get; private set; }

	/// <summary>Beats since this downing began.</summary>
	public static int Beats { get; private set; }

	/// <summary>Real time of the last lub.</summary>
	public static RealTimeSince SinceBeat { get; private set; }

	/// <summary>A heartbeat thump is sounding right now.</summary>
	public static bool SoundPlaying => Current is { } s && (s.IsPlaying( s._lub ) || s.IsPlaying( s._dub ));

	/// <summary>How long the screen takes to close in when we go down.</summary>
	const float FadeInSeconds = 0.5f;

	GameObject _fx;
	Vignette _vignette;
	ColorAdjustments _color;
	Blur _blur;
	ChromaticAberration _chroma;

	// the give-up hold's tunnel (2026-12-10: "as you hold the space to give up i kind of want it to do like a
	// phaser / tunnel effect as you get closer to the end"): DownedClient.GiveUpProgress 0..1, eased
	float _tunnel;
	SoundHandle _phaser;
	PostProcessVolume _volume;

	Player _player;
	float _phase;
	float _sinceLub = 99f;
	float _dubAt = -1f;
	float _sinceDub = 99f;
	float _active;
	SoundHandle _lub;
	SoundHandle _dub;

	public DownedHeartbeat( Scene scene ) : base( scene )
	{
		if ( scene.IsEditor )
			return;

		Listen( Stage.StartUpdate, 14, Tick, "DownedHeartbeat" );
	}

	void Tick()
	{
		if ( Application.IsDedicatedServer )
			return;

		var player = Player.FindLocalPlayer();
		// a downed body that dies keeps IsDowned until it's destroyed a moment later (Player.Kill): off at once anyway
		var down = player.IsValid() && player.IsDowned && player.Health > 0f;

		if ( !down || player != _player )
			Stop();

		if ( !down )
			return;

		if ( !Active )
			Begin( player );

		var duration = player.BleedOutDuration;
		Severity = duration <= 0f ? 0f : Math.Clamp( 1f - player.BleedOutSecondsLeft / duration, 0f, 1f );
		Bpm = MathX.Lerp( StartBpm, EndBpm, Severity );

		var dt = Time.Delta;
		_active = MathF.Min( 1f, _active + dt / FadeInSeconds );
		_sinceLub += dt;
		_sinceDub += dt;

		// the lub on each beat, the dub a moment after (closer together as the heart races)
		_phase += dt * Bpm / 60f;
		if ( _phase >= 1f )
		{
			_phase -= MathF.Floor( _phase );
			Lub();
		}

		if ( _dubAt >= 0f && _sinceLub >= _dubAt )
		{
			_dubAt = -1f;
			Dub();
		}

		Pulse = Math.Clamp( Swell( _sinceLub ) + 0.55f * Swell( _sinceDub ), 0f, 1f );
		UpdateTunnel();
		UpdateScreen();
	}

	void Begin( Player player )
	{
		_player = player;
		Active = true;
		Beats = 0;
		_active = 0f;
		_phase = 0.6f; // first beat a moment after going down, not on the same frame as the hit
		_sinceLub = _sinceDub = 99f;
		_dubAt = -1f;
	}

	/// <summary>Everything off at once: revive, give-up, death, or the body changed.</summary>
	void Stop()
	{
		if ( Active )
		{
			_lub?.Stop( 0.05f );
			_dub?.Stop( 0.05f );
		}

		_lub = null;
		_dub = null;
		_phaser?.Stop( 0.05f );
		_phaser = null;
		_tunnel = 0f;
		_player = null;
		Active = false;
		Severity = 0f;
		Bpm = 0f;
		Pulse = 0f;
		_active = 0f;

		if ( _fx.IsValid() && _fx.Enabled )
			_fx.Enabled = false;
	}

	/// <summary>The screen's swell after a thump, seconds since it: a quick rise, then easing away.</summary>
	static float Swell( float t )
	{
		if ( t < 0f || t > 1.2f ) return 0f;
		const float rise = 0.06f;
		return t < rise ? t / rise : MathF.Exp( -(t - rise) / 0.2f );
	}

	void Lub()
	{
		Beats++;
		SinceBeat = 0;
		_sinceLub = 0f;
		_dubAt = MathX.Lerp( 0.3f, 0.2f, Severity );
		_lub = Thump( 1f, 1f );
	}

	void Dub()
	{
		_sinceDub = 0f;
		_dub = Thump( 0.62f, 1.14f );
	}

	SoundHandle Thump( float volume, float pitch )
	{
		if ( !SoundEnabled || SoundVolume <= 0f )
			return null;

		var sound = ThumpSound();
		if ( sound is null )
			return null;

		var handle = Sound.Play( sound );
		if ( handle is null )
			return null;

		// louder and a little harder as it goes on
		handle.Volume = volume * Math.Clamp( SoundVolume, 0f, 1f ) * MathX.Lerp( 0.7f, 1f, Severity );
		handle.Pitch = pitch * MathX.Lerp( 1f, 1.06f, Severity );
		handle.ListenLocal = true;
		handle.SpacialBlend = 0f;
		return handle;
	}

	bool IsPlaying( SoundHandle handle ) => handle is not null && handle.IsValid() && !handle.IsStopped;

	// ---- the screen ----

	/// <summary>The give-up hold: the tunnel follows the hold (eased in), and the phaser sweep plays while it's held.</summary>
	void UpdateTunnel()
	{
		var hold = Math.Clamp( DownedClient.GiveUpProgress, 0f, 1f );
		_tunnel = hold * hold * (3f - 2f * hold);

		var holding = hold > 0.02f && Input.Down( "jump" );
		if ( holding && !IsPlaying( _phaser ) && SoundEnabled && SoundVolume > 0f )
		{
			var sound = PhaserSound();
			_phaser = sound is null ? null : Sound.Play( sound );
			if ( _phaser is not null )
			{
				_phaser.ListenLocal = true;
				_phaser.SpacialBlend = 0f;
			}
		}

		if ( IsPlaying( _phaser ) )
		{
			if ( !holding )
			{
				_phaser.Stop( 0.15f );
				_phaser = null;
			}
			else
			{
				_phaser.Volume = Math.Clamp( SoundVolume, 0f, 1f ) * MathX.Lerp( 0.25f, 0.8f, _tunnel );
			}
		}
	}

	void UpdateScreen()
	{
		if ( !EnsureEffects() )
			return;

		if ( !_fx.Enabled )
			_fx.Enabled = true;

		var s = Severity;
		var p = Pulse;

		// eased so the first minute stays readable and the last stretch closes in fast
		var close = s * s * (3f - 2f * s);

		_volume.BlendWeight = _active;

		// darker and closer in than the first pass (2026-12-10: "a little bit more dramatic. A little bit more
		// opaque"). The engine multiplies the edge by this colour, so a darker red leaves less of the picture.
		_vignette.Color = new Color( 0.12f, 0.004f, 0.016f, 1f );
		_vignette.Intensity = MathX.Lerp( 1.0f, 2.1f, close ) + p * MathX.Lerp( 0.18f, 0.32f, close );
		_vignette.Smoothness = MathX.Lerp( 0.85f, 0.55f, close );

		// giving up: the vignette closes to a hard-edged tunnel, almost black, the colours split apart
		var t = _tunnel;
		if ( t > 0f )
		{
			_vignette.Intensity += t * 2.6f;
			_vignette.Smoothness = MathX.Lerp( _vignette.Smoothness, 0.12f, t );
			_vignette.Color = Color.Lerp( _vignette.Color, new Color( 0.02f, 0f, 0.005f, 1f ), t );
		}

		_chroma.Enabled = t > 0.001f;
		_chroma.Scale = t;
		_chroma.Offset = new Vector3( 6f, 2f, 4f ) * (1f + 3f * t);
		_vignette.Roundness = 1f;
		_vignette.Center = new Vector2( 0.5f, 0.5f );

		_color.Saturation = MathX.Lerp( 0.6f, 0.12f, close );
		_color.Brightness = MathX.Lerp( 0.9f, 0.6f, close ) - p * 0.07f - _tunnel * 0.25f;
		_color.Contrast = MathX.Lerp( 1f, 1.08f, close );

		var blur = BlurEnabled ? MathX.Lerp( 0.03f, 0.2f, close ) + p * MathX.Lerp( 0.03f, 0.07f, close ) + _tunnel * 0.25f : 0f;
		_blur.Enabled = blur > 0.001f;
		_blur.Size = blur;
	}

	/// <summary>Our own volume, made once: infinite, above the map's and Sandbox's menu volume, never networked.</summary>
	bool EnsureEffects()
	{
		if ( _fx.IsValid() && _volume.IsValid() && _vignette.IsValid() && _color.IsValid() && _blur.IsValid() && _chroma.IsValid() )
			return true;

		if ( _fx.IsValid() )
			_fx.Destroy();

		_fx = Scene.CreateObject( false );
		_fx.Name = "Bongo Downed Screen";
		_fx.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved | GameObjectFlags.Hidden;
		_fx.NetworkMode = NetworkMode.Never;

		_volume = _fx.AddComponent<PostProcessVolume>();
		_volume.SceneVolume = new Sandbox.Volumes.SceneVolume { Type = Sandbox.Volumes.SceneVolume.VolumeTypes.Infinite };
		_volume.Priority = int.MaxValue;
		_volume.BlendWeight = 0f;

		_vignette = _fx.AddComponent<Vignette>();
		_color = _fx.AddComponent<ColorAdjustments>();
		_blur = _fx.AddComponent<Blur>();
		_chroma = _fx.AddComponent<ChromaticAberration>();
		_chroma.Enabled = false;
		return true;
	}

	// ---- the sound ----

	static SoundEvent _thump;
	// renamed from _phaserSound with the falling version (2026-12-14) so a hot reload builds the new one
	static SoundEvent _phaserSoundFalling;

	/// <summary>
	/// The give-up sweep, made in code: the hold plus 0.4 s (the hold is <see cref="DownedSystem.GiveUpHoldSeconds"/>) of noise through
	/// a sweeping comb filter (a phaser/flanger: the noise plus itself delayed by 0.4 ms growing to 6 ms, so its notches fall),
	/// low-passed, under a falling Shepard tone (octave-spaced sines all gliding down, faded in at the top and out at the
	/// bottom, so it seems to sink forever), swelling in. 16-bit mono. Rose until 2026-12-14 ("I kind of intended
	/// for it to be descending rather than ascending, or maybe it could even be like a shepherd's tone").
	/// </summary>
	static SoundEvent PhaserSound()
	{
		if ( _phaserSoundFalling is not null ) return _phaserSoundFalling;

		const int rate = 44100;
		const float seconds = DownedSystem.GiveUpHoldSeconds + 0.4f;
		var count = (int)(rate * seconds);
		var random = new Random( 4242 );

		var noise = new float[count];
		float n1 = 0f;
		var notePole = 1f - MathF.Exp( -2f * MathF.PI * 2500f / rate );
		for ( var i = 0; i < count; i++ )
		{
			n1 += notePole * ((float)random.NextDouble() * 2f - 1f - n1);
			noise[i] = n1;
		}

		var samples = new float[count];
		var peak = 0.0001f;
		var shepardPhase = new double[ShepardVoices];
		float y1 = 0f, y2 = 0f;
		var lowPole = 1f - MathF.Exp( -2f * MathF.PI * 1800f / rate );
		for ( var i = 0; i < count; i++ )
		{
			var t = i / (float)count;
			var delay = MathX.Lerp( 0.0004f, 0.006f, t ) * rate;
			var j = i - delay;
			var k = (int)j;
			var delayed = k >= 0 && k + 1 < count ? MathX.Lerp( noise[k], noise[k + 1], j - k ) : 0f;
			var comb = 0.5f * (noise[i] + delayed);

			// Shepard tone: ShepardVoices octaves from 40 Hz up, sliding down one octave every ShepardOctaveSeconds,
			// each voice loudest mid-range and silent at both ends, wrapping from the bottom back to the top
			var tone = 0f;
			var slide = i / (float)rate / ShepardOctaveSeconds;
			for ( var v = 0; v < ShepardVoices; v++ )
			{
				var pos = (v - slide) % ShepardVoices;
				if ( pos < 0f ) pos += ShepardVoices;
				var f = 40f * MathF.Pow( 2f, pos );
				shepardPhase[v] += 2.0 * Math.PI * f / rate;
				var bell = MathF.Exp( -MathF.Pow( (pos - ShepardVoices * 0.5f) / (ShepardVoices * 0.22f), 2f ) );
				tone += MathF.Sin( (float)shepardPhase[v] ) * bell;
			}
			tone *= 0.35f;

			var x = (comb * MathX.Lerp( 0.6f, 1f, t ) + tone) * MathX.Lerp( 0.15f, 1f, t );
			y1 += lowPole * (x - y1);
			y2 += lowPole * (y1 - y2);
			samples[i] = y2;
			peak = MathF.Max( peak, MathF.Abs( y2 ) );
		}

		var bytes = new byte[count * 2];
		var gain = 0.85f / peak;
		for ( var i = 0; i < count; i++ )
		{
			var edge = Math.Clamp( MathF.Min( i, count - i ) / (rate * 0.03f), 0f, 1f );
			var v = (short)Math.Clamp( samples[i] * gain * edge * short.MaxValue, short.MinValue, short.MaxValue );
			bytes[i * 2] = (byte)(v & 0xff);
			bytes[i * 2 + 1] = (byte)((v >> 8) & 0xff);
		}

		var file = SoundFile.FromPcm( "bongo/downed_giveup_falling_5s.pcm", bytes, new SoundFile.PcmOptions { Rate = rate, Channels = 1, Bits = 16 } );
		if ( file is null ) return null;

		_phaserSoundFalling = new SoundEvent
		{
			Sounds = new List<SoundFile> { file },
			UI = true,
			Volume = 1f,
			Pitch = 1f,
			DistanceAttenuation = false,
			OcclusionEnabled = false,
		};
		return _phaserSoundFalling;
	}

	const int ShepardVoices = 6;
	const float ShepardOctaveSeconds = 2.2f;

	/// <summary>
	/// One heartbeat thump, made in code (no heartbeat ships with the engine or Sandbox, and we add no assets): 0.4 s of
	/// 16-bit mono PCM. A muffled thud heard through the chest, not a kick drum (2026-12-10: the first one was
	/// "too thumpy ... sounds like a synthetic kick drum", he wanted it "muffled"): a 56 Hz sine with only a slight
	/// droop, an 18 ms attack and a 75 ms decay, under a body of noise low-passed at 110 Hz; then the whole beat through
	/// a 220 Hz low-pass. No pitch sweep, no click, no saturation: those made the kick. About 60% of it sits below
	/// 60 Hz and 40% at 60 to 120 Hz, nothing above, so small speakers still hear the top of it.
	/// </summary>
	static SoundEvent ThumpSound()
	{
		if ( _thump is not null ) return _thump;

		const int rate = 44100;
		const float seconds = 0.4f;
		var count = (int)(rate * seconds);

		var random = new Random( 1977 );
		var noisePole = 1f - MathF.Exp( -2f * MathF.PI * 110f / rate );
		var mufflePole = 1f - MathF.Exp( -2f * MathF.PI * 220f / rate );

		var tone = new float[count];
		var thud = new float[count];
		var thudPeak = 0.0001f;
		var phase = 0.0;
		float n1 = 0f, n2 = 0f;

		for ( var i = 0; i < count; i++ )
		{
			var t = i / (float)rate;
			var freq = 56f + 6f * MathF.Exp( -t / 0.04f );
			phase += 2.0 * Math.PI * freq / rate;
			tone[i] = MathF.Sin( (float)phase ) * (1f - MathF.Exp( -t / 0.018f )) * MathF.Exp( -t / 0.075f );

			// two-pole low-passed noise: the dull body of the beat
			n1 += noisePole * ((float)random.NextDouble() * 2f - 1f - n1);
			n2 += noisePole * (n1 - n2);
			thud[i] = n2 * (1f - MathF.Exp( -t / 0.010f )) * MathF.Exp( -t / 0.05f );
			thudPeak = MathF.Max( thudPeak, MathF.Abs( thud[i] ) );
		}

		var samples = new float[count];
		var peak = 0.0001f;
		float y1 = 0f, y2 = 0f;
		for ( var i = 0; i < count; i++ )
		{
			var x = 0.8f * tone[i] + 0.5f * thud[i] / thudPeak;

			// two-pole low-pass over the lot: the muffling
			y1 += mufflePole * (x - y1);
			y2 += mufflePole * (y1 - y2);
			samples[i] = y2;
			peak = MathF.Max( peak, MathF.Abs( y2 ) );
		}

		var bytes = new byte[count * 2];
		var gain = 0.92f / peak;
		for ( var i = 0; i < count; i++ )
		{
			// a short fade at the end so the tail never clicks
			var tail = Math.Clamp( (count - i) / (rate * 0.02f), 0f, 1f );
			var v = (short)Math.Clamp( samples[i] * gain * tail * short.MaxValue, short.MinValue, short.MaxValue );
			bytes[i * 2] = (byte)(v & 0xff);
			bytes[i * 2 + 1] = (byte)((v >> 8) & 0xff);
		}

		var file = SoundFile.FromPcm( "bongo/downed_heartbeat_v2.pcm", bytes, new SoundFile.PcmOptions { Rate = rate, Channels = 1, Bits = 16 } );
		if ( file is null ) return null;

		_thump = new SoundEvent
		{
			Sounds = new List<SoundFile> { file },
			UI = true,
			Volume = 1f,
			Pitch = 1f,
			DistanceAttenuation = false,
			OcclusionEnabled = false,
		};
		return _thump;
	}
}
