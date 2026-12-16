using Bongo.RP.UI;
using Sandbox.UI;

/// <summary>
/// bongo.game: the Hobo's effects on every peer (<see cref="HoboExtras"/>). The host decides (a throw, a hit, a cough)
/// and broadcasts; every machine then flies its own copy of the poop (<see cref="PoopLump"/>, never networked: same
/// start, same speed, same arc), plays the squelch, lays the brown stain (an engine <see cref="Decal"/>, placed once,
/// as <see cref="CarTyreMarks"/> does) and, on the victim's machine only, smears the screen
/// (<see cref="PoopSmear"/>, in its own screen panel so nothing else needs to know about it). The cigarette's spit
/// (<see cref="HoboProjectile.Spit"/>) takes the same path: a small pale glob, a high little splat, a pale wet stain
/// and a brief pale smear.
/// </summary>
public sealed class HoboFx : GameObjectSystem<HoboFx>, ISceneStartup
{
	sealed class Stain
	{
		public GameObject Object;
		public float Born;
		public float Life;
	}

	/// <summary>Oldest first. Poop and spit stains share it (and the limit) but last different times.</summary>
	readonly List<Stain> _stains = new();

	static int _nextLumpId = 1;
	static DecalDefinition _stainDefinition;
	static DecalDefinition _spitStainDefinition;

	/// <summary>How opaque each kind of stain is drawn (spit is wet and see-through).</summary>
	const float PoopStainAlpha = 0.92f;
	const float SpitStainAlpha = 0.6f;

	/// <summary>A stain's size varies by this share either way.</summary>
	const float StainSizeJitter = 0.15f;

	public HoboFx( Scene scene ) : base( scene )
	{
		if ( Application.IsHeadless || Application.IsDedicatedServer )
			return;

		Listen( Stage.FinishUpdate, 0, ExpireStains, "HoboFx.Stains" );
	}

	void ISceneStartup.OnClientInitialize()
	{
		if ( Application.IsDedicatedServer || Scene.IsEditor ) return;

		// above the HUD and the RP UI (z 100, 150 for the wheel), below menus that take the mouse
		var ui = Scene.CreateObject();
		ui.Name = "Bongo Hobo FX UI";
		ui.NetworkMode = NetworkMode.Never;
		ui.Components.Create<ScreenPanel>().ZIndex = 140;
		ui.Components.Create<PoopSmear>();
	}

	// ---- host ----

	/// <summary>Host: throws a poop from <paramref name="start"/> at <paramref name="velocity"/> on every machine.</summary>
	public static void HostThrow( Player thrower, Vector3 start, Vector3 velocity )
	{
		if ( !Networking.IsHost || !thrower.IsValid() ) return;

		var id = _nextLumpId++;
		RpcSpawnLump( id, (int)HoboProjectile.Poop, start, velocity, HoboExtras.PoopGravity, HoboExtras.PoopLifetime, thrower.GameObject );
	}

	/// <summary>Host: <paramref name="spitter"/> spits from <paramref name="start"/> at <paramref name="velocity"/> on every machine.</summary>
	public static void HostSpit( Player spitter, Vector3 start, Vector3 velocity )
	{
		if ( !Networking.IsHost || !spitter.IsValid() ) return;
		RpcSpawnLump( _nextLumpId++, (int)HoboProjectile.Spit, start, velocity, HoboExtras.SpitGravity, HoboExtras.SpitLifetime, spitter.GameObject );
	}

	/// <summary>Host, /hobotest: a poop (or spit) with no thrower (it can hit anyone).</summary>
	internal static void HostThrowFrom( Vector3 start, Vector3 velocity, HoboProjectile kind = HoboProjectile.Poop )
	{
		if ( !Networking.IsHost ) return;
		var spit = kind == HoboProjectile.Spit;
		RpcSpawnLump( _nextLumpId++, (int)kind, start, velocity, spit ? HoboExtras.SpitGravity : HoboExtras.PoopGravity,
			spit ? HoboExtras.SpitLifetime : HoboExtras.PoopLifetime, null );
	}

	/// <summary>Host, /hobotest: only the screen smear, on <paramref name="to"/>'s machine.</summary>
	internal static void HostSmear( Connection to, float seconds )
	{
		if ( !Networking.IsHost || to is null ) return;
		using ( Rpc.FilterInclude( to ) )
			RpcSmear( seconds );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void RpcSmear( float seconds )
	{
		if ( !Application.IsDedicatedServer )
			PoopSmear.Flash( seconds );
	}

	/// <summary>Host: a poop (or spit) has landed. <paramref name="victim"/> is the player it hit (null: the world).</summary>
	internal static void HostSplat( int lumpId, HoboProjectile kind, Vector3 position, Vector3 normal, Player victim, Player thrower, bool stain )
	{
		if ( !Networking.IsHost ) return;

		var spit = kind == HoboProjectile.Spit;
		var victimId = victim.IsValid() && victim.Network.Owner is { } owner ? owner.Id : Guid.Empty;
		RpcSplat( lumpId, (int)kind, position, normal, victimId, stain && !victim.IsValid(), spit ? HoboExtras.SpitSmearSeconds : HoboExtras.PoopSmearSeconds );

		if ( !victim.IsValid() ) return;

		var who = thrower.IsValid() ? thrower.RpName : "A hobo";

		// spit stays light: one short notice to the one it landed on
		if ( spit )
		{
			if ( victim.Network.Owner is { } wet )
				Notices.SendNotice( wet, "water_drop", new Color( 0.7f, 0.75f, 0.45f ), $"{who} spat on you.", 2 );
			return;
		}

		if ( victim.Network.Owner is { } to )
			Notices.SendNotice( to, "sentiment_very_dissatisfied", new Color( 0.55f, 0.36f, 0.15f ), $"{who} threw poop at you.", 3 );
		if ( thrower.IsValid() && thrower.Network.Owner is { } from )
			Notices.SendNotice( from, "sports_baseball", new Color( 0.55f, 0.36f, 0.15f ), $"Direct hit on {victim.RpName}.", 2 );
	}

	/// <summary>Host: <paramref name="cougher"/> coughs, heard by everyone near them.</summary>
	public static void HostCough( Player cougher )
	{
		if ( !Networking.IsHost || !cougher.IsValid() ) return;
		RpcCough( cougher.GameObject, Game.Random.Int( 0, 1000 ) );
	}

	// ---- every peer ----

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void RpcSpawnLump( int id, int kind, Vector3 start, Vector3 velocity, float gravity, float lifetime, GameObject thrower )
	{
		var scene = Game.ActiveScene;
		if ( scene is null ) return;

		var projectile = (HoboProjectile)kind;

		// the spit's "ptoo" is already in the hawk sound
		if ( !Application.IsDedicatedServer && projectile == HoboProjectile.Poop )
			Sound.Play( HoboExtras.ThrowSound, start );

		var go = scene.CreateObject( false );
		go.Name = projectile == HoboProjectile.Spit ? "spit" : "poop";
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		go.NetworkMode = NetworkMode.Never;
		go.WorldPosition = start;

		var lump = go.Components.Create<PoopLump>();
		lump.Launch( id, projectile, velocity, gravity, lifetime, thrower );
		go.Enabled = true;
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void RpcSplat( int lumpId, int kind, Vector3 position, Vector3 normal, Guid victimId, bool stain, float smearSeconds )
	{
		PoopLump.Remove( lumpId );

		if ( Application.IsDedicatedServer ) return;

		var spit = (HoboProjectile)kind == HoboProjectile.Spit;

		var squelch = Sound.Play( HoboExtras.SquelchSound, position );
		if ( spit && squelch.IsValid() )
		{
			squelch.Pitch = HoboExtras.SpitSplatPitch;
			squelch.Volume = HoboExtras.SpitSplatVolume;
		}

		// the sad trombone is for a poop to the face
		if ( victimId != Guid.Empty && !spit )
			Sound.Play( HoboExtras.WompSound, position );

		if ( stain )
			Current?.AddStain( position, normal, spit );

		if ( victimId != Guid.Empty && Connection.Local is { } me && me.Id == victimId && smearSeconds > 0f )
			PoopSmear.Flash( smearSeconds, spit );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void RpcCough( GameObject cougherObject, int seed )
	{
		if ( Application.IsDedicatedServer || !cougherObject.IsValid() ) return;

		var player = cougherObject.GetComponent<Player>();
		if ( !player.IsValid() ) return;

		var random = new Random( seed );
		var recorded = PickCough( random );
		SoundHandle handle;
		if ( recorded is not null )
		{
			handle = Sound.PlayFile( recorded );
			if ( handle.IsValid() ) handle.Position = HoboExtras.MouthOf( player ).Position;
		}
		else
			handle = Sound.Play( HoboExtras.CoughSound, HoboExtras.MouthOf( player ).Position );
		if ( handle.IsValid() )
		{
			handle.Parent = cougherObject;
			handle.FollowParent = true;
		}

		if ( !player.IsProxy )
			_ = recorded is not null && handle.IsValid() ? ShakeWithAsync( handle, random ) : ShakeAsync( random );
	}

	/// <summary>
	/// The cougher's own view jolts on each cough of the fit. The times follow tools/audio/make_hobo_sounds.py's
	/// <c>COUGH_ONSETS</c> (every take starts its coughs at the same moments).
	/// </summary>
	/// <summary>Seconds into hobo_cough_*.wav when each cough starts (make_hobo_sounds.py, <c>COUGH_ONSETS</c>).</summary>
	static readonly float[] CoughOnsets = [0.26f, 0.52f, 0.71f, 1.36f, 1.63f];

	// ---- recorded coughs ----
	//
	// 2026-12-14: "the cough sounds, they're so bad ... Can we not find any online?" Real male coughs from
	// Facepunch's Open Sound library (Nox Sound Design, CC0) replace the synthesized ones; the old
	// bongo/sounds/hobo_cough.sound stays as the fallback if none loads. Cloud.SoundEvent registers each package so it
	// ships with the game.

	// These packages are bare sound files, not sound events, so Cloud.SoundEvent gives nothing for them (2026-12-14:
	// the list came back empty and the synthesized cough played). Cloud.Asset registers each one (it ships with the
	// game) and gives its .vsnd path, played with Sound.PlayFile.
	static SoundFile[] _coughs;

	static SoundFile[] Coughs => _coughs ??= new[]
	{
		Cloud.Asset( "opensound.voicemalev1coughmultiplemono01" ),
		Cloud.Asset( "opensound.voicemalev1coughmultiplemono02" ),
		Cloud.Asset( "opensound.voicemalev1coughmultiplemono03" ),
		Cloud.Asset( "opensound.voicemalev1coughmultiplemono04" ),
		Cloud.Asset( "opensound.voicemalev1coughmultiplemono05" ),
		Cloud.Asset( "opensound.voicemalev2coughmultiplemono01" ),
		Cloud.Asset( "opensound.voicemalev2coughmultiplemono02" ),
		Cloud.Asset( "opensound.voicemalev2coughmultiplemono03" ),
		Cloud.Asset( "opensound.voicemalev2coughmultiplemono04" ),
		Cloud.Asset( "opensound.voicemalev2coughmultiplemono05" ),
		Cloud.Asset( "opensound.voicemalev1coughmultipleimportantmono01" ),
		Cloud.Asset( "opensound.voicemalev1coughmultipleimportantmono02" ),
		Cloud.Asset( "opensound.voicemalev1coughmultipleimportantmono03" ),
	}.Where( x => !string.IsNullOrWhiteSpace( x ) ).Select( SoundFile.Load ).Where( x => x is not null && x.IsValid ).ToArray();

	/// <summary>A random recorded cough, or null if none loaded (then the synthesized one plays).</summary>
	static SoundFile PickCough( Random random )
	{
		if ( !HoboExtras.RecordedCoughs ) return null;
		var all = Coughs;
		return all.Length == 0 ? null : all[random.Next( all.Length )];
	}

	/// <summary>The cougher's view jolts on each cough of a recording: on every rise of the playing sound's loudness.</summary>
	static async Task ShakeWithAsync( SoundHandle handle, Random random )
	{
		var amount = HoboExtras.CoughShake;
		if ( amount <= 0f ) return;

		// relative to the recording's own peak so far (they peak near 0.25, not 1)
		var loud = false;
		var sinceHack = 999f;
		var peak = 0.06f;
		for ( var waited = 0f; waited < 6f && handle.IsValid() && !handle.IsStopped; waited += Time.Delta )
		{
			var level = handle.Amplitude;
			peak = MathF.Max( peak, level );
			sinceHack += Time.Delta;
			if ( !loud && level > peak * 0.55f && sinceHack > 0.15f )
			{
				loud = true;
				sinceHack = 0f;
				var camera = Game.ActiveScene?.Camera;
				if ( camera is null ) return;
				camera.AddShake( amount * (0.8f + 0.4f * random.Float()), 22f, 0.22f );
			}
			else if ( loud && level < peak * 0.25f )
				loud = false;

			await GameTask.Yield();
		}
	}

	static async Task ShakeAsync( Random random )
	{
		var amount = HoboExtras.CoughShake;
		if ( amount <= 0f ) return;

		float[] hacks = CoughOnsets;
		var waited = 0f;
		foreach ( var at in hacks )
		{
			if ( at > waited )
			{
				await GameTask.DelaySeconds( at - waited );
				waited = at;
			}

			var camera = Game.ActiveScene?.Camera;
			if ( camera is null ) return;
			camera.AddShake( amount * (0.8f + 0.4f * random.Float()), 22f, 0.22f );
		}
	}

	// ---- stains ----

	void AddStain( Vector3 position, Vector3 normal, bool spit )
	{
		var seconds = spit ? HoboExtras.SpitStainSeconds : HoboExtras.PoopStainSeconds;
		var max = HoboExtras.PoopStainMax;
		if ( seconds <= 0f || max <= 0 ) return;

		var definition = spit ? GetSpitStainDefinition() : GetStainDefinition();
		if ( definition is null ) return;

		var go = Scene.CreateObject( false );
		go.Name = spit ? "spit stain" : "poop stain";
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		go.NetworkMode = NetworkMode.Never;
		go.WorldPosition = position + normal * 2f;
		go.WorldRotation = Rotation.LookAt( -normal );

		var decal = go.Components.Create<Decal>();
		decal.Decals = [definition];
		decal.Depth = 8f;
		decal.Transient = true;
		// Size is the real size in inches, the definition being 1 x 1 (DEVELOPING.md, "Decal.Size multiplies"); the default
		// random spin is right for a splat
		var size = (spit ? HoboExtras.SpitStainSize : HoboExtras.PoopStainSize) * (1f - StainSizeJitter + 2f * StainSizeJitter * Game.Random.Float());
		decal.Size = new Vector2( size, size );
		decal.ColorTint = Color.White.WithAlpha( spit ? SpitStainAlpha : PoopStainAlpha );
		go.Enabled = true;

		_stains.Add( new Stain { Object = go, Born = Time.Now, Life = seconds } );
		while ( _stains.Count > max )
		{
			_stains[0].Object?.Destroy();
			_stains.RemoveAt( 0 );
		}
	}

	void ExpireStains()
	{
		if ( _stains.Count == 0 ) return;

		var now = Time.Now;
		for ( var i = _stains.Count - 1; i >= 0; i-- )
		{
			var stain = _stains[i];
			if ( now - stain.Born <= stain.Life && stain.Object.IsValid() ) continue;
			stain.Object?.Destroy();
			_stains.RemoveAt( i );
		}
	}

	/// <summary>One decal for every stain: a lumpy brown splat made here, darker in the middle, with flecks around it.</summary>
	static DecalDefinition GetStainDefinition()
	{
		if ( _stainDefinition is not null ) return _stainDefinition;

		var texture = PoopTextures.Splat( 128, 11, flecks: 14, drips: 0 );
		if ( texture is null ) return null;

		_stainDefinition = new DecalDefinition
		{
			ColorTexture = texture,
			Width = 1,
			Height = 1,
		};

		return _stainDefinition;
	}

	/// <summary>The spit's stain: a small pale wet splat with a few droplets, see-through.</summary>
	static DecalDefinition GetSpitStainDefinition()
	{
		if ( _spitStainDefinition is not null ) return _spitStainDefinition;

		var texture = PoopTextures.Splat( 64, 23, flecks: 8, drips: 0, PoopTextures.SpitPalette );
		if ( texture is null ) return null;

		_spitStainDefinition = new DecalDefinition
		{
			ColorTexture = texture,
			Width = 1,
			Height = 1,
		};

		return _spitStainDefinition;
	}
}

/// <summary>Brown splat textures made in code (the stain decal and the screen smear), so there's no asset to compile.</summary>
public static class PoopTextures
{
	/// <summary>A splat's colours (0-255): where it's thick, where it's thin, and how opaque it is at most.</summary>
	public readonly struct Palette
	{
		public readonly Vector3 Thick;
		public readonly Vector3 Thin;
		public readonly float Opacity;

		public Palette( Vector3 thick, Vector3 thin, float opacity )
		{
			Thick = thick;
			Thin = thin;
			Opacity = opacity;
		}
	}

	/// <summary>Poop: dark brown in the middle, mid brown at the edges.</summary>
	public static readonly Palette PoopPalette = new( new Vector3( 60f, 38f, 14f ), new Vector3( 100f, 64f, 24f ), 1f );

	/// <summary>Spit: pale yellow-green, lighter at the edges, see-through.</summary>
	public static readonly Palette SpitPalette = new( new Vector3( 196f, 204f, 140f ), new Vector3( 226f, 230f, 192f ), 0.7f );

	/// <summary>
	/// A square splat: <paramref name="blobs"/> overlapping soft circles round the middle (darker towards the centre,
	/// a little mottled), <paramref name="flecks"/> small spots thrown round it and <paramref name="drips"/> runs
	/// hanging down from it. Alpha is the shape; colour varies between dark and mid brown.
	/// </summary>
	public static Texture Splat( int size, int seed, int flecks, int drips ) => Splat( size, seed, flecks, drips, PoopPalette );

	/// <inheritdoc cref="Splat(int, int, int, int)"/>
	public static Texture Splat( int size, int seed, int flecks, int drips, Palette palette )
	{
		var random = new Random( seed );
		var field = new float[size * size];

		void Circle( float cx, float cy, float r, float weight )
		{
			var x0 = Math.Max( 0, (int)(cx - r - 1) );
			var x1 = Math.Min( size - 1, (int)(cx + r + 1) );
			var y0 = Math.Max( 0, (int)(cy - r - 1) );
			var y1 = Math.Min( size - 1, (int)(cy + r + 1) );
			for ( var y = y0; y <= y1; y++ )
			{
				for ( var x = x0; x <= x1; x++ )
				{
					var d = MathF.Sqrt( (x - cx) * (x - cx) + (y - cy) * (y - cy) ) / r;
					if ( d >= 1f ) continue;
					field[y * size + x] += weight * (1f - d * d) * (1f - d * d);
				}
			}
		}

		var c = size * 0.5f;
		Circle( c, c, size * 0.26f, 1.4f );
		for ( var i = 0; i < 9; i++ )
		{
			var angle = random.Float() * MathF.PI * 2f;
			var reach = size * (0.08f + 0.16f * random.Float());
			Circle( c + MathF.Cos( angle ) * reach, c + MathF.Sin( angle ) * reach, size * (0.08f + 0.1f * random.Float()), 1.1f );
		}

		for ( var i = 0; i < flecks; i++ )
		{
			var angle = random.Float() * MathF.PI * 2f;
			var reach = size * (0.3f + 0.16f * random.Float());
			Circle( c + MathF.Cos( angle ) * reach, c + MathF.Sin( angle ) * reach, size * (0.012f + 0.025f * random.Float()), 1.6f );
		}

		for ( var i = 0; i < drips; i++ )
		{
			// a run down from the lower half of the splat: a chain of shrinking circles ending in a drop
			var x = c + (random.Float() - 0.5f) * size * 0.45f;
			var y = c + size * 0.1f;
			var length = size * (0.15f + 0.25f * random.Float());
			var width = size * (0.025f + 0.02f * random.Float());
			for ( var t = 0f; t < length; t += width * 0.5f )
				Circle( x + MathF.Sin( t * 0.05f ) * 2f, y + t, width * (1f - 0.3f * t / length), 1.2f );
			Circle( x, y + length, width * 1.3f, 1.4f );
		}

		var pixels = new byte[size * size * 4];
		for ( var y = 0; y < size; y++ )
		{
			for ( var x = 0; x < size; x++ )
			{
				var v = field[y * size + x];
				var alpha = Math.Clamp( (v - 0.35f) / 0.25f, 0f, 1f );

				// darker where it's thick, mottled by soft overlapping waves so it isn't flat (a per-pixel hash here
				// repeated in a lattice and read as a checkerboard, 2026-12-14)
				var fx = x / (float)size * MathF.PI * 2f;
				var fy = y / (float)size * MathF.PI * 2f;
				var wave = MathF.Sin( fx * 3.1f + seed ) * MathF.Cos( fy * 2.7f - seed * 0.7f )
					+ 0.6f * MathF.Sin( (fx + fy) * 5.3f + seed * 1.3f )
					+ 0.35f * MathF.Cos( fx * 9.1f - fy * 7.7f + seed * 0.4f );
				var mottle = 0.88f + 0.12f * wave;
				var thick = Math.Clamp( (v - 0.6f) / 1.2f, 0f, 1f );
				var colour = Vector3.Lerp( palette.Thick, palette.Thin, 1f - thick ) * mottle;
				var r = colour.x;
				var g = colour.y;
				var b = colour.z;

				var i = (y * size + x) * 4;
				pixels[i] = (byte)Math.Clamp( r, 0f, 255f );
				pixels[i + 1] = (byte)Math.Clamp( g, 0f, 255f );
				pixels[i + 2] = (byte)Math.Clamp( b, 0f, 255f );
				pixels[i + 3] = (byte)(alpha * palette.Opacity * 255f);
			}
		}

		var texture = Texture.Create( size, size ).WithDynamicUsage().Finish();
		texture.Update( pixels, 0, 0, size, size );
		return texture;
	}
}
