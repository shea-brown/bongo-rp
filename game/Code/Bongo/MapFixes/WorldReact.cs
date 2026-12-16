using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Sandbox;

/// <summary>
/// A world that reacts to cars (2026-12-09: "Make it so you can kind of run over the signs ... drive over
/// the fire hydrants and have water spewing out"; round two the same day: street lamps "like you can in GTA",
/// benches and trash cans you can "plow through and have them basically explode if you're going fast enough").
/// docs/world-react.md.
///
/// emrald.rockford places its street furniture as plain map props: a ModelRenderer and a ModelCollider with no
/// Rigidbody, so each is a static body and a car stops dead against it. Once the map has loaded, every peer finds
/// them by model file name (<see cref="FixtureModels"/>; on Rockford 38 pole signs, 38 hydrants, 71 street lamps,
/// 16 parking meters, 49 benches and 26 street bins) and gives each a key from its model and rounded position, the same on every peer.
/// The street-name plates that sit on top of 28 of the stop signs' poles go with their sign.
///
/// The host watches its cars (it simulates them): a <see cref="FourWheelVehicle"/> faster than the fixture's
/// knock speed (<see cref="Tuning"/>) whose body is about to reach it knocks it before the physics step that would
/// have stopped it. The static prop is hidden and a networked loose copy takes its place, thrown along with the
/// car's speed; it collides with the world only (Sandbox's <c>nocollide_props</c> tag), so the car only slows by
/// the fixture's share, takes no crash damage, and nobody trips over the pole lying in the road. A hydrant sprays
/// water from its base for <see cref="SpraySeconds"/> (<see cref="HydrantFountain"/>, drawn by each client, capped
/// by <c>bongo.water_fx</c>). A street lamp's night light and glow (<see cref="DayNight"/>) are children of the
/// lamp post, so they go out with it and come back when it stands up again. A bench or bin hit faster than
/// <see cref="BurstSpeed"/> bursts: flung hard with a crunch and a spray of splinters (<see cref="WorldReactBurst"/>).
///
/// The host keeps the state in <see cref="WorldReactState"/>; every peer hides, shows and sprays from it. After
/// <see cref="RestoreSeconds"/> a fixture stands back up once no player is within <see cref="RestoreClearance"/> of
/// it or of its loose copy, and nothing physical is in its way.
/// </summary>
public sealed partial class WorldReact : GameObjectSystem<WorldReact>
{
	[ConVar( "bongo.water_fx", ConVarFlags.Saved, Help = "Water from knocked hydrants: 0 off (sound only), 1 low (the 2 nearest: the jet, 3 falling sheets, a few splashes and drops, a small wet patch), 2 full (the 4 nearest: the jet with its outer spray, 6 sheets, splashes, drops, mist, ripples and a spreading puddle)." )]
	public static int WaterQuality { get; set; } = 2;

	/// <summary>In/s per mph (the driving panel's figure).</summary>
	const float Mph = 17.6f;

	/// <summary>
	/// Car speed (in/s) that bursts a bench or bin instead of shoving it: 40 mph. We: "you'd have to be going really
	/// fast". Town driving on Rockford is 20 to 35 mph and the Saba tops out near 90, so 40 takes a deliberate run at it
	/// down a block but is easy to reach on purpose.
	/// </summary>
	public const float BurstSpeed = 40f * Mph;

	/// <summary>
	/// What each kind takes: the speed (in/s) that knocks it over (slower, it's a wall as before), the share of its speed
	/// the car loses (shoved, and burst), and the loose copy's mass.
	/// </summary>
	public readonly record struct Tuning( float KnockSpeed, float Slowdown, float BurstSlowdown, float Mass );

	/// <summary>
	/// Signs and hydrants as round one (10 mph; GTA, barely a bump). Lamps a bit higher (15 mph) and the car feels them
	/// more; benches and bins shove at 10 mph like a sign, a little heavier.
	/// </summary>
	public static Tuning TuningFor( Kind kind ) => kind switch
	{
		Kind.Sign => new Tuning( 10f * Mph, 0.03f, 0.03f, 15f ),
		Kind.Hydrant => new Tuning( 10f * Mph, 0.08f, 0.08f, 60f ),
		Kind.Lamp => new Tuning( 15f * Mph, 0.12f, 0.12f, 120f ),
		Kind.Bench => new Tuning( 10f * Mph, 0.06f, 0.10f, 35f ),
		Kind.Meter => new Tuning( 10f * Mph, 0.04f, 0.04f, 25f ),
		_ =>new Tuning( 10f * Mph, 0.04f, 0.06f, 20f ),
	};

	/// <summary>The slowest any kind is knocked (<see cref="TuningFor"/>): cars slower than this aren't checked at all.</summary>
	const float MinKnockSpeed = 10f * Mph;

	/// <summary>A knocked fixture stands back up this long after it went down...</summary>
	public const float RestoreSeconds = 180f;

	/// <summary>...once no player is this close to where it stood, or to the loose copy (so it doesn't pop).</summary>
	public const float RestoreClearance = 1000f;

	/// <summary>A knocked hydrant sprays this long.</summary>
	public const float SpraySeconds = 60f;

	/// <summary>Loose copies kept at once; past this the oldest goes (its fixture stays down until it's restored).</summary>
	const int MaxLoose = 32;

	/// <summary>How far ahead (seconds of the car's motion) a fixture is checked, and the extra margin in inches.</summary>
	const float Lookahead = 0.08f;
	const float Margin = 4f;

	const float ScanInterval = 2f;

	/// <summary>On the loose copies and their children: they are ours, not the map's.</summary>
	public const string KnockedTag = "bongo_knocked";

	const string MetalKnockSound = "sounds/impacts/melee/impact-melee-metal.sound";
	const string WoodKnockSound = "sounds/impacts/melee/impact-melee-wood.sound";
	const string GlassSound = "sounds/impacts/melee/impact-melee-glass.sound";
	const string CrunchSound = "sounds/vehicles/buggy/impact_medium.sound";
	const string HeavyCrunchSound = "sounds/vehicles/buggy/impact_heavy.sound";
	const string WaterBurstSound = "sounds/water/water_splash_medium.sound";

	public enum Kind { Sign, Hydrant, Lamp, Bench, Bin, Meter }

	/// <summary>Model file names without extension, as emrald.rockford places them (docs/world-react.md).</summary>
	static readonly Dictionary<string, Kind> FixtureModels = new( StringComparer.OrdinalIgnoreCase )
	{
		["stop_sign"] = Kind.Sign,          // models/francis115, 31
		["nostopssign"] = Kind.Sign,        // models/props/cs_assault, 3
		["diamondsign_01"] = Kind.Sign,     // models/sickness, 2
		["diamondsign_02"] = Kind.Sign,     // models/sickness, 2
		["speed"] = Kind.Sign,              // models/francis115, 44 speed limit signs (we hit one, 2026-12-10: "an indestructible street sign")
		["donotenter"] = Kind.Sign,         // models/francis115, 3
		["parksign_01"] = Kind.Sign,        // models/sickness, 1
		["firehydrant"] = Kind.Hydrant,     // models/props/cs_assault, 38
		["lamppost03a_on"] = Kind.Lamp,     // models/props_c17, 71, each with a "Street Light" child (DayNight)
		["bench_wood"] = Kind.Bench,        // models/props/de_inferno, 49 on pavements and plazas
		["trashcanashtray_01"] = Kind.Bin,  // models/highrise, 26 street bins
		["phone_booth"] = Kind.Bin,         // models/props_equipment, 14 payphones (2026-12-09); metal, so they burst like bins
		["mail_dropbox"] = Kind.Bin,        // models/props_street, ~10 mail boxes (2026-12-09)
		["parkingmeter_01"] = Kind.Meter,   // models/sickness, 16 kerbside meters on two north-south streets (2026-12-10)

		// left out: pi_bench (20 seats in a tight grid at the spawn lobby's floor height, indoors by the look of it; with
		// players always about they'd seldom be restored), bench_indoor001a (11, a station hall), the indoor cans
		// trashcan01 (12) and trash_bin1 (2), dumpsters (17, too heavy to burst)
	};

	/// <summary>Kinds a car hits as a pole (the column round their foot) rather than as a box.</summary>
	static bool IsPole( Kind kind ) => kind is Kind.Sign or Kind.Lamp or Kind.Meter;

	/// <summary>Kinds that burst above <see cref="BurstSpeed"/>.</summary>
	public static bool CanBurst( Kind kind ) => kind is Kind.Bench or Kind.Bin;

	/// <summary>Plates mounted on a sign's pole (28 of 29 are pairs on stop-sign poles): they fall with the sign.</summary>
	static readonly HashSet<string> PlateModels = new( StringComparer.OrdinalIgnoreCase ) { "streetnamesign" };

	public sealed class Fixture
	{
		public string Key;
		public Kind Kind;
		public GameObject Object;
		public ModelRenderer Renderer;
		public readonly List<GameObject> Plates = new();

		/// <summary>Where it stands (the model's origin, at its foot).</summary>
		public Vector3 Base;

		/// <summary>What a car has to reach: a vertical column around <see cref="Center"/> (poles and hydrants)...</summary>
		public Vector3 Center;
		public float Radius;
		public float HalfHeight;
		public BBox WorldBounds;

		/// <summary>...or, for benches and bins, the model's box (its 8 corners in the world).</summary>
		public Vector3[] Corners;

		/// <summary>Where it would stand again: kept clear of cars and props before it's restored.</summary>
		public BBox Footprint;

		/// <summary>The state this peer has shown so far (a <see cref="WorldReactState"/> value).</summary>
		public int Applied;
	}

	readonly List<Fixture> _fixtures = new();
	readonly Dictionary<string, Fixture> _byKey = new();
	readonly Dictionary<string, HydrantFountain> _fountains = new();

	// host only
	readonly Dictionary<string, float> _knockedAt = new();
	readonly Dictionary<string, GameObject> _loose = new();
	readonly Dictionary<FourWheelVehicle, (BBox Box, RealTimeSince Since)> _carBoxes = new();
	readonly HashSet<string> _boxedModels = new();
	int _emptyScans;

	RealTimeSince _sinceScan;
	RealTimeSince _sinceHostCheck;
	RealTimeSince _sinceFullSync;
	RealTimeSince _sinceStateLookup;
	RealTimeSince _sinceStateSeen;
	int _lastCount = -1;
	bool _built;
	WorldReactState _state;
	WorldReactState _syncedState;
	int _seenVersion = -1;

	/// <summary>State that arrives this soon after we first see the registry is history (a join's snapshot): no sounds.</summary>
	const float HistorySeconds = 3f;

	static bool HasEffects => !Application.IsHeadless && !Application.IsDedicatedServer;

	public WorldReact( Scene scene ) : base( scene )
	{
		if ( scene.IsEditor )
			return;

		_sinceScan = ScanInterval;
		Listen( Stage.StartUpdate, 0, Tick, "WorldReact" );
		Listen( Stage.StartFixedUpdate, 5, FixedTick, "WorldReact.Cars" );
	}

	public IReadOnlyList<Fixture> Fixtures => _fixtures;

	// ---------------------------------------------------------------------------------------------
	// Every peer: find the fixtures, follow the host's state, draw the water

	void Tick()
	{
		// a map without any of our fixtures (flatgrass): look much less often, it's a walk over every object
		if ( _sinceScan >= (_emptyScans > 3 ? ScanInterval * 8f : ScanInterval) )
		{
			_sinceScan = 0;
			Scan();
		}

		if ( _fixtures.Count == 0 )
		{
			UpdateFountains(); // bongo.water_test fountains work on any map
			return;
		}

		var state = State();
		if ( state is not null && (state.Version != _seenVersion || state != _syncedState || _sinceFullSync > 1f) )
			Sync( state );

		if ( Networking.IsHost && state is not null && _sinceHostCheck > 1f )
		{
			_sinceHostCheck = 0;
			HostCheck( state );
		}

		UpdateFountains();
	}

	WorldReactState State()
	{
		if ( _state.IsValid() )
			return _state;

		if ( _sinceStateLookup < 1f )
			return null;

		_sinceStateLookup = 0;
		_state = Scene.GetAllComponents<WorldReactState>().FirstOrDefault();

		if ( !_state.IsValid() && Networking.IsHost )
			_state = WorldReactState.Create( Scene );

		return _state.IsValid() ? _state : null;
	}

	void Scan()
	{
		if ( _built )
		{
			// the map went away (map change, play restart): start over
			if ( _fixtures.All( f => f.Object.IsValid() ) )
				return;

			Reset();
		}

		var maps = Scene.GetAllComponents<MapInstance>().ToList();
		if ( maps.Count > 0 && !maps.Any( m => m.IsValid() && m.IsLoaded ) )
			return;

		var found = new List<(GameObject Object, ModelRenderer Renderer, Kind Kind, string Model)>();
		var plates = new List<GameObject>();

		// disabled objects too: after a code hotload the props we hid are still hidden
		foreach ( var go in Scene.GetAllObjects( false ) )
		{
			// some scene objects have no root (seen live 2026-12-09: a null Root threw on every scan)
			if ( !go.IsValid() || go.Root is not { } root || root.Tags.Has( KnockedTag ) )
				continue;

			var renderer = go.Components.Get<ModelRenderer>( FindMode.EverythingInSelf );
			if ( renderer is null || go.Components.Get<Rigidbody>( FindMode.EverythingInSelf ) is not null )
				continue;

			var model = ModelKey( renderer.Model );
			if ( model is null )
				continue;

			if ( FixtureModels.TryGetValue( model, out var kind ) )
				found.Add( (go, renderer, kind, model) );
			else if ( PlateModels.Contains( model ) )
				plates.Add( go );
		}

		_emptyScans = found.Count == 0 ? _emptyScans + 1 : 0;

		// wait until the map's props have stopped arriving
		var settled = found.Count > 0 && found.Count == _lastCount;
		_lastCount = found.Count;
		if ( !settled )
			return;

		Build( found, plates );
	}

	void Build( List<(GameObject Object, ModelRenderer Renderer, Kind Kind, string Model)> found, List<GameObject> plates )
	{
		var fixtures = new List<Fixture>();
		foreach ( var (go, renderer, kind, model) in found )
		{
			var f = Measure( go, renderer, kind );
			f.Key = Key( model, f.Base );
			fixtures.Add( f );
		}

		// the same keys on every peer, whatever order the scene handed us the props in
		fixtures.Sort( ( a, b ) => string.CompareOrdinal( a.Key, b.Key ) );
		var seen = new Dictionary<string, int>();
		foreach ( var f in fixtures )
		{
			if ( seen.TryGetValue( f.Key, out var n ) )
			{
				seen[f.Key] = n + 1;
				f.Key += "#" + (n + 1).ToString( CultureInfo.InvariantCulture );
			}
			else
			{
				seen[f.Key] = 1;
			}
		}

		// plates on a pole: the nearest sign standing under them
		var attached = 0;
		foreach ( var plate in plates )
		{
			var p = plate.WorldPosition;
			Fixture best = null;
			var bestDistance = 16f;
			foreach ( var f in fixtures )
			{
				if ( f.Kind != Kind.Sign || p.z < f.Base.z + 40f || p.z > f.Base.z + 250f )
					continue;

				var d = (p - f.Base).WithZ( 0 ).Length;
				if ( d < bestDistance )
				{
					bestDistance = d;
					best = f;
				}
			}

			if ( best is null )
				continue;

			best.Plates.Add( plate );
			attached++;
		}

		foreach ( var f in fixtures )
		{
			// standing until the host's state says otherwise (a hotload leaves the ones we hid hidden)
			f.Object.Enabled = true;
			foreach ( var plate in f.Plates )
				plate.Enabled = true;

			_fixtures.Add( f );
			_byKey[f.Key] = f;
		}

		_built = true;

		if ( Networking.IsHost )
			AdoptLoose();

		int Count( Kind kind ) => fixtures.Count( f => f.Kind == kind );
		Log.Info( $"WorldReact: {Count( Kind.Sign )} street signs ({attached} name plates on their poles), {Count( Kind.Hydrant )} hydrants, "
			+ $"{Count( Kind.Lamp )} street lamps, {Count( Kind.Meter )} parking meters, {Count( Kind.Bench )} benches and {Count( Kind.Bin )} bins can be knocked over" );
	}

	/// <summary>The model's file name without extension (MapDoors' rule: the map's paths differ between machines).</summary>
	static string ModelKey( Model model )
	{
		var path = model?.ResourcePath;
		if ( string.IsNullOrEmpty( path ) )
			path = model?.Name;
		if ( string.IsNullOrEmpty( path ) )
			return null;

		var name = Path.GetFileNameWithoutExtension( path );
		if ( name.EndsWith( "_c", StringComparison.OrdinalIgnoreCase ) )
			name = name[..^2];
		return name;
	}

	static string Key( string model, Vector3 p ) =>
		// invariant culture: a Swedish client would otherwise write its minus sign differently from the server
		model.ToLowerInvariant() + ":" + string.Join( ",",
			((int)MathF.Round( p.x )).ToString( CultureInfo.InvariantCulture ),
			((int)MathF.Round( p.y )).ToString( CultureInfo.InvariantCulture ),
			((int)MathF.Round( p.z )).ToString( CultureInfo.InvariantCulture ) );

	static Fixture Measure( GameObject go, ModelRenderer renderer, Kind kind )
	{
		var model = renderer.Model;
		var local = model.PhysicsBounds;
		if ( local.Size.LengthSquared < 1f )
			local = model.Bounds;

		var transform = go.WorldTransform;
		var world = BBox.FromPoints( local.Corners.Select( c => transform.PointToWorld( c ) ) );
		var size = world.Size;

		var f = new Fixture
		{
			Kind = kind,
			Object = go,
			Renderer = renderer,
			Base = transform.Position,
			WorldBounds = world,
			HalfHeight = MathF.Max( size.z * 0.5f, 4f ),
		};

		switch ( kind )
		{
			case Kind.Sign:
			case Kind.Meter:
				// the pole stands on the model's origin; the plate (a meter's head) is thin, so the narrow side is about the pole
				f.Center = transform.Position.WithZ( world.Center.z );
				f.Radius = Math.Clamp( MathF.Min( size.x, size.y ) * 0.5f, 2f, 6f );
				break;

			case Kind.Lamp:
				// an 11 m post with its arm 92 out one side at the top: the narrow side is about the post, and only its
				// foot can be reached by a car (the arm's box would knock it from a lane away)
				f.HalfHeight = 60f;
				f.Center = transform.Position + Vector3.Up * f.HalfHeight;
				f.Radius = Math.Clamp( MathF.Min( size.x, size.y ) * 0.5f, 3f, 9f );
				break;

			case Kind.Hydrant:
				f.Center = world.Center;
				f.Radius = Math.Clamp( MathF.Max( size.x, size.y ) * 0.4f, 6f, 16f );
				break;

			default:
				// benches and bins: their own box, turned with them
				f.Center = world.Center;
				f.Radius = MathF.Max( size.x, size.y ) * 0.5f;
				f.Corners = local.Corners.Select( c => transform.PointToWorld( c ) ).ToArray();
				break;
		}

		// what must be clear before it stands up again: a pole's foot, or the whole of anything else
		f.Footprint = IsPole( kind )
			? new BBox( f.Base - new Vector3( f.Radius + 8f, f.Radius + 8f, 0f ), f.Base + new Vector3( f.Radius + 8f, f.Radius + 8f, 120f ) )
			: world;

		return f;
	}

	void Reset()
	{
		foreach ( var fountain in _fountains.Values )
			fountain.Destroy();

		_fountains.Clear();
		_testStops.Clear();
		_fixtures.Clear();
		_byKey.Clear();
		_knockedAt.Clear();
		_carBoxes.Clear();
		_built = false;
		_lastCount = -1;
		_syncedState = null;
		_seenVersion = -1;

		if ( Networking.IsHost )
		{
			foreach ( var loose in _loose.Values )
			{
				if ( loose.IsValid() )
					loose.Destroy();
			}

			// the keys were the old map's
			if ( _state.IsValid() )
			{
				foreach ( var key in _state.Fixtures.Keys.ToList() )
					_state.Set( key, 0 );
			}
		}

		_loose.Clear();
	}

	void Sync( WorldReactState state )
	{
		// the first state we see from a registry is history (we just joined, or it was just made): no sounds
		if ( state != _syncedState )
			_sinceStateSeen = 0;

		var effects = state == _syncedState && _sinceStateSeen > HistorySeconds && HasEffects;
		_syncedState = state;
		_seenVersion = state.Version;
		_sinceFullSync = 0;

		foreach ( var f in _fixtures )
		{
			var value = state.Get( f.Key );
			if ( value == f.Applied )
				continue;

			Show( f, value, effects );
		}
	}

	void Show( Fixture f, int value, bool effects )
	{
		var was = f.Applied;
		f.Applied = value;

		var standing = value == 0;
		if ( f.Object.IsValid() )
			f.Object.Enabled = standing;

		foreach ( var plate in f.Plates )
		{
			if ( plate.IsValid() )
				plate.Enabled = standing;
		}

		if ( effects && was == 0 && !standing )
			PlayKnock( f, value == WorldReactState.Burst );

		if ( f.Kind != Kind.Hydrant || !HasEffects )
			return;

		if ( value == WorldReactState.Spraying )
		{
			if ( !_fountains.TryGetValue( f.Key, out var fountain ) || fountain.Stopping )
			{
				fountain?.Destroy();
				_fountains[f.Key] = new HydrantFountain( Scene, f.Base, burst: effects );
			}
		}
		else if ( _fountains.TryGetValue( f.Key, out var fountain ) )
		{
			if ( standing )
			{
				fountain.Destroy();
				_fountains.Remove( f.Key );
			}
			else
			{
				fountain.Stop();
			}
		}
	}

	/// <summary>This peer: the sound (and for a burst, the splinters) of a fixture going down, where it stood.</summary>
	void PlayKnock( Fixture f, bool burst )
	{
		var low = f.Base + Vector3.Up * 20f;
		switch ( f.Kind )
		{
			case Kind.Hydrant:
				Sound.Play( MetalKnockSound, f.Center );
				Sound.Play( WaterBurstSound, low );
				break;

			case Kind.Lamp:
				// the post clangs and the lamp's glass goes (its light is out with it)
				Sound.Play( MetalKnockSound, low );
				Sound.Play( CrunchSound, low );
				Sound.Play( GlassSound, f.Base + Vector3.Up * 300f );
				break;

			case Kind.Meter:
				// the post clangs and the head's little window goes
				Sound.Play( MetalKnockSound, low );
				Sound.Play( GlassSound, f.Base.WithZ( f.WorldBounds.Maxs.z - 6f ) );
				break;

			case Kind.Bench:
				Sound.Play( WoodKnockSound, f.Center );
				break;

			default:
				Sound.Play( MetalKnockSound, f.Center );
				break;
		}

		if ( !burst )
			return;

		Sound.Play( HeavyCrunchSound, f.Center );
		WorldReactBurst.Play( Scene, f.Center, f.WorldBounds, f.Kind == Kind.Bin );
	}

	void UpdateFountains()
	{
		if ( _fountains.Count == 0 )
			return;

		UpdateTestFountains();

		var quality = Math.Clamp( WaterQuality, 0, 2 );
		var camera = Scene.Camera;
		var eye = camera.IsValid() ? camera.WorldPosition : Vector3.Zero;

		// nearest first: only the closest few draw and only the closest two are heard
		var order = _fountains.Values.OrderBy( x => x.Position.DistanceSquared( eye ) ).ToList();
		var drawn = 0;
		var heard = 0;
		var maxDrawn = quality >= 2 ? 4 : quality == 1 ? 2 : 0;

		foreach ( var fountain in order )
		{
			var distance = fountain.Position.Distance( eye );
			var draw = drawn < maxDrawn && distance < HydrantFountain.DrawDistance;
			var hear = heard < 2 && distance < HydrantFountain.HearDistance;
			if ( draw ) drawn++;
			if ( hear ) heard++;

			fountain.Update( Time.Delta, draw, hear, quality );
		}

		foreach ( var key in _fountains.Where( x => x.Value.Finished ).Select( x => x.Key ).ToList() )
		{
			_fountains[key].Destroy();
			_fountains.Remove( key );
		}
	}

	// ---------------------------------------------------------------------------------------------
	// Host: cars knocking fixtures over

	void FixedTick()
	{
		if ( !Networking.IsHost || _fixtures.Count == 0 )
			return;

		var state = State();
		if ( state is null )
			return;

		foreach ( var vehicle in Scene.GetAll<FourWheelVehicle>() )
		{
			if ( !vehicle.IsValid() || !vehicle.Active )
				continue;

			var body = vehicle.GetComponent<Rigidbody>();
			if ( !body.IsValid() || !body.MotionEnabled )
				continue;

			var velocity = body.Velocity;
			var speed = velocity.Length;
			if ( speed < MinKnockSpeed )
				continue;

			CheckCar( state, vehicle, body, velocity, speed );
		}
	}

	void CheckCar( WorldReactState state, FourWheelVehicle vehicle, Rigidbody body, Vector3 velocity, float speed )
	{
		var box = CarBox( vehicle, body );
		var transform = vehicle.WorldTransform;
		var reach = box.Size.Length * 0.5f + speed * Lookahead + 64f;

		// the fixture moves past the car the opposite way the car moves past it
		var motion = -(transform.Rotation.Inverse * velocity) * Lookahead;

		foreach ( var f in _fixtures )
		{
			if ( f.Applied != 0 || !f.Object.IsValid() || !f.Object.Enabled || state.Get( f.Key ) != 0 )
				continue;

			if ( speed < TuningFor( f.Kind ).KnockSpeed )
				continue;

			var near = reach + f.Radius;
			if ( (f.Center - transform.Position).WithZ( 0 ).LengthSquared > near * near )
				continue;

			Vector3 at;
			Vector3 grow;
			if ( f.Corners is { Length: > 0 } corners )
			{
				// a box in the car's space: its corners' bounds (a little generous when it stands at an angle)
				var mins = new Vector3( float.MaxValue );
				var maxs = new Vector3( float.MinValue );
				foreach ( var corner in corners )
				{
					var p = transform.PointToLocal( corner );
					mins = Vector3.Min( mins, p );
					maxs = Vector3.Max( maxs, p );
				}

				at = (mins + maxs) * 0.5f;
				grow = (maxs - mins) * 0.5f + Margin;
			}
			else
			{
				at = transform.PointToLocal( f.Center );
				grow = new Vector3( f.Radius + Margin, f.Radius + Margin, f.HalfHeight + Margin );
			}

			var hitBox = new BBox( box.Mins - grow, box.Maxs + grow );
			if ( !SegmentHitsBox( at, motion, hitBox ) )
				continue;

			Knock( state, f, body, velocity, speed );
		}
	}

	/// <summary>
	/// The car in its own space: its solid colliders and its wheels (raycast wheels, no colliders of their own).
	/// Not the renderers: smoke and lamp sprites hang off the car and would make it look kilometres long.
	/// </summary>
	BBox CarBox( FourWheelVehicle vehicle, Rigidbody body )
	{
		if ( _carBoxes.TryGetValue( vehicle, out var cached ) && cached.Since < 2f )
			return cached.Box;

		var transform = vehicle.WorldTransform;
		var points = new List<Vector3>();

		foreach ( var collider in vehicle.GameObject.Components.GetAll<Collider>( FindMode.EnabledInSelfAndDescendants ) )
		{
			if ( collider.IsTrigger )
				continue;

			// the car's own shapes, not a seated player's
			if ( collider.GameObject.Components.Get<Rigidbody>( FindMode.EverythingInSelfAndAncestors ) != body )
				continue;

			var colliderTransform = collider.WorldTransform;
			foreach ( var corner in collider.LocalBounds.Corners )
				points.Add( transform.PointToLocal( colliderTransform.PointToWorld( corner ) ) );
		}

		var scale = MathF.Max( MathF.Abs( vehicle.WorldScale.z ), 0.001f );
		for ( var i = 0; i < FourWheelVehicle.WheelCount; i++ )
		{
			var radius = (i < 2 ? vehicle.FrontAxle : vehicle.RearAxle).WheelRadius * scale;
			var center = transform.PointToLocal( vehicle.WheelPosition( i ) );
			if ( center.IsNearlyZero() )
				continue;

			points.Add( center - radius );
			points.Add( center + radius );
		}

		var box = points.Count > 0 ? BBox.FromPoints( points ) : new BBox( new Vector3( -80, -40, 0 ), new Vector3( 80, 40, 50 ) );
		_carBoxes[vehicle] = (box, 0);
		return box;
	}

	/// <summary>Whether the segment from <paramref name="start"/> along <paramref name="delta"/> touches the box (slab test).</summary>
	static bool SegmentHitsBox( Vector3 start, Vector3 delta, BBox box )
	{
		var tMin = 0f;
		var tMax = 1f;

		for ( var axis = 0; axis < 3; axis++ )
		{
			var s = start[axis];
			var d = delta[axis];
			var lo = box.Mins[axis];
			var hi = box.Maxs[axis];

			if ( MathF.Abs( d ) < 1e-5f )
			{
				if ( s < lo || s > hi )
					return false;

				continue;
			}

			var t1 = (lo - s) / d;
			var t2 = (hi - s) / d;
			if ( t1 > t2 )
				(t1, t2) = (t2, t1);

			tMin = MathF.Max( tMin, t1 );
			tMax = MathF.Min( tMax, t2 );
			if ( tMin > tMax )
				return false;
		}

		return true;
	}

	void Knock( WorldReactState state, Fixture f, Rigidbody car, Vector3 velocity, float speed )
	{
		// gone before the physics step that would have stopped the car
		f.Object.Enabled = false;
		foreach ( var plate in f.Plates )
		{
			if ( plate.IsValid() )
				plate.Enabled = false;
		}

		var burst = CanBurst( f.Kind ) && speed >= BurstSpeed;
		var loose = SpawnLoose( f, velocity, burst );
		if ( loose.IsValid() )
			_loose[f.Key] = loose;

		_knockedAt[f.Key] = Time.Now;
		state.Set( f.Key, f.Kind == Kind.Hydrant ? WorldReactState.Spraying : burst ? WorldReactState.Burst : WorldReactState.Knocked );

		// a thump, no more: the fixture's share of the car's speed
		var tuning = TuningFor( f.Kind );
		car.Velocity = velocity * (1f - (burst ? tuning.BurstSlowdown : tuning.Slowdown));

		TrimLoose();
	}

	/// <summary>
	/// Host: a networked loose copy of the fixture (and its plates), thrown the way the car was going; hard and
	/// spinning when it <paramref name="burst"/>. A model with break pieces breaks into them instead.
	/// </summary>
	GameObject SpawnLoose( Fixture f, Vector3 carVelocity, bool burst )
	{
		var model = f.Renderer?.Model;
		if ( model is null )
			return null;

		if ( burst && HasBreakPieces( model ) )
			return SpawnPieces( f, model, carVelocity );

		var go = Scene.CreateObject();
		go.Name = $"knocked {f.Key}";
		go.WorldTransform = f.Object.WorldTransform.WithPosition( f.Object.WorldPosition + Vector3.Up * 2f );
		go.Tags.Add( KnockedTag );
		go.Tags.Add( "debris" );

		// collides with the world only: no crash damage, no snagging the car, nobody tripping over it
		go.Tags.Add( GameManager.NoPropCollisionsTag );

		var renderer = go.Components.Create<ModelRenderer>();
		renderer.Model = model;
		renderer.Tint = f.Renderer.Tint;

		if ( HasDynamicShapes( model ) )
		{
			go.Components.Create<ModelCollider>().Model = model;
		}
		else
		{
			// a static-only collision mesh can't move: a box instead
			if ( _boxedModels.Add( model.ResourcePath ?? model.Name ?? "" ) )
				Log.Info( $"WorldReact: {model.ResourcePath} has no movable collision shapes, its loose copies use a box" );

			var bounds = model.PhysicsBounds.Size.LengthSquared > 1f ? model.PhysicsBounds : model.Bounds;
			var box = go.Components.Create<BoxCollider>();
			if ( f.Kind == Kind.Lamp )
			{
				// the post only: a box round the arm too would hold the post up off the road when it lands
				var width = f.Radius * 2f;
				box.Center = new Vector3( 0f, 0f, (bounds.Mins.z + bounds.Maxs.z) * 0.5f );
				box.Scale = new Vector3( width, width, MathF.Max( bounds.Size.z, 2f ) );
			}
			else
			{
				box.Center = bounds.Center;
				box.Scale = Vector3.Max( bounds.Size, 2f );
			}
		}

		var body = go.Components.Create<Rigidbody>();
		body.MassOverride = TuningFor( f.Kind ).Mass;
		body.EnableImpactDamage = false;

		foreach ( var plate in f.Plates )
		{
			var plateRenderer = plate.IsValid() ? plate.Components.Get<ModelRenderer>( FindMode.EverythingInSelf ) : null;
			if ( plateRenderer?.Model is null )
				continue;

			var child = Scene.CreateObject();
			child.Name = plate.Name;
			child.SetParent( go, false );
			child.WorldTransform = plate.WorldTransform.WithPosition( plate.WorldPosition + Vector3.Up * 2f );
			child.Components.Create<ModelRenderer>().Model = plateRenderer.Model;
		}

		go.NetworkSpawn();

		var direction = carVelocity.WithZ( 0 ).Normal;

		// spinning about this tips the top of an upright thing forward, the way the car goes
		var tipForward = Vector3.Cross( Vector3.Up, direction );

		if ( burst )
		{
			// flung: up and on along the car's line, wildly spinning
			body.Velocity = carVelocity * 1.15f + Vector3.Up * 280f + Vector3.Random.WithZ( 0 ) * 80f;
			body.AngularVelocity = Vector3.Random * 14f;
			return go;
		}

		switch ( f.Kind )
		{
			case Kind.Sign:
				// the foot goes with the car and the top lags, so it tips back over the bonnet and spins away
				body.Velocity = carVelocity * 0.75f + Vector3.Up * 90f;
				body.AngularVelocity = -tipForward * 4f + Vector3.Random * 1.5f;
				break;

			case Kind.Meter:
				// snapped at the base like a sign, but the heavy head keeps it lower: it folds back over the bonnet and
				// tumbles off the car's line
				body.Velocity = carVelocity * 0.7f + Vector3.Up * 60f;
				body.AngularVelocity = -tipForward * 3.5f + Vector3.Random * 1.5f;
				break;

			case Kind.Lamp:
				// snapped off its base: the foot is shoved along and the post topples over ahead of the car (GTA)
				body.Velocity = carVelocity * 0.35f + Vector3.Up * 30f;
				body.AngularVelocity = tipForward * 1.4f + Vector3.Random * 0.3f;
				break;

			case Kind.Hydrant:
				body.Velocity = carVelocity * 0.6f + Vector3.Up * 160f;
				body.AngularVelocity = Vector3.Random * 6f;
				break;

			default:
				// shoved off the pavement, tumbling the way the car goes
				body.Velocity = carVelocity * 0.85f + Vector3.Up * (f.Kind == Kind.Bin ? 110f : 70f);
				body.AngularVelocity = tipForward * 2f + Vector3.Random * 2f;
				break;
		}

		return go;
	}

	/// <summary>Whether the model comes with break pieces (gibs). None of Rockford's benches or bins do (2026-12-09).</summary>
	static bool HasBreakPieces( Model model )
	{
		try
		{
			return model.GetData<Sandbox.ModelEditor.Nodes.ModelBreakPiece[]>() is { Length: > 0 };
		}
		catch ( Exception )
		{
			return false;
		}
	}

	/// <summary>Host: a networked prop of the fixture, broken at once into its model's pieces (Sandbox's own gibs).</summary>
	GameObject SpawnPieces( Fixture f, Model model, Vector3 carVelocity )
	{
		var go = new GameObject( false, $"knocked {f.Key}" );
		go.WorldTransform = f.Object.WorldTransform;
		go.Tags.Add( KnockedTag );
		go.Tags.Add( "debris" );
		go.Tags.Add( GameManager.NoPropCollisionsTag );

		var prop = go.AddComponent<Prop>();
		prop.Model = model;
		go.NetworkSpawn( true, null );

		if ( go.GetComponent<Rigidbody>() is { } body && body.IsValid() )
			body.Velocity = carVelocity * 1.1f + Vector3.Up * 200f;

		prop.Break();
		return go;
	}

	/// <summary>
	/// Whether the model's collision can be simulated: hulls, spheres or capsules. Props converted from a Source map
	/// may only have a triangle mesh, which a moving body can't use (it would fall through the road).
	/// </summary>
	static bool HasDynamicShapes( Model model )
	{
		var physics = model?.Physics;
		if ( physics is null )
			return false;

		foreach ( var part in physics.Parts )
		{
			if ( part.Hulls.Count > 0 || part.Spheres.Count > 0 || part.Capsules.Count > 0 )
				return true;
		}

		return false;
	}

	/// <summary>Host, after a hotload: our loose copies are still in the scene; find them again by name.</summary>
	void AdoptLoose()
	{
		foreach ( var go in Scene.GetAllObjects( true ) )
		{
			if ( go != go.Root || !go.Tags.Has( KnockedTag ) || !go.Name.StartsWith( "knocked ", StringComparison.Ordinal ) )
				continue;

			var key = go.Name["knocked ".Length..];
			if ( _byKey.ContainsKey( key ) && !_loose.ContainsKey( key ) )
				_loose[key] = go;
		}
	}

	void TrimLoose()
	{
		while ( _loose.Count > MaxLoose )
		{
			var oldest = _loose.Keys.OrderBy( k => _knockedAt.GetValueOrDefault( k ) ).First();
			if ( _loose[oldest].IsValid() )
				_loose[oldest].Destroy();

			_loose.Remove( oldest );
		}
	}

	// ---------------------------------------------------------------------------------------------
	// Host: water off, fixtures back up

	void HostCheck( WorldReactState state )
	{
		var now = Time.Now;

		foreach ( var (key, loose) in _loose.ToList() )
		{
			// thrown out of the world, or removed with the remover
			if ( !loose.IsValid() )
			{
				_loose.Remove( key );
				continue;
			}

			if ( _byKey.TryGetValue( key, out var f ) && loose.WorldPosition.z < f.Base.z - 4000f )
			{
				loose.Destroy();
				_loose.Remove( key );
			}
		}

		if ( state.Fixtures.Count == 0 )
			return;

		var players = Scene.GetAllComponents<Player>().Where( p => p.IsValid() ).Select( p => p.WorldPosition ).ToList();

		foreach ( var (key, value) in state.Fixtures.ToList() )
		{
			if ( !_byKey.TryGetValue( key, out var f ) )
			{
				state.Set( key, 0 );
				continue;
			}

			if ( !_knockedAt.TryGetValue( key, out var at ) )
			{
				// state from before a hotload or from a previous host: start its clock now
				_knockedAt[key] = now;
				continue;
			}

			var age = now - at;
			if ( value == WorldReactState.Spraying && age > SpraySeconds )
				state.Set( key, WorldReactState.Knocked );

			if ( age < RestoreSeconds )
				continue;

			_loose.TryGetValue( key, out var loose );
			if ( Near( players, f.Base ) || (loose.IsValid() && Near( players, loose.WorldPosition )) )
				continue;

			if ( Blocked( f ) )
				continue;

			if ( loose.IsValid() )
				loose.Destroy();

			_loose.Remove( key );
			_knockedAt.Remove( key );
			state.Set( key, 0 );
		}
	}

	static bool Near( List<Vector3> players, Vector3 position )
	{
		var limit = RestoreClearance * RestoreClearance;
		return players.Any( p => p.DistanceSquared( position ) < limit );
	}

	/// <summary>Something physical (a parked car, a prop) where the fixture would stand: it waits.</summary>
	bool Blocked( Fixture f )
	{
		var space = f.Footprint.Grow( 4f );
		foreach ( var go in Scene.FindInPhysics( space ) )
		{
			if ( !go.IsValid() || go.Root is not { } root || root.Tags.Has( KnockedTag ) || go.Tags.Has( "debris" ) )
				continue;

			if ( go.Components.Get<Rigidbody>( FindMode.EverythingInSelfAndAncestors ) is { } body && body.MotionEnabled )
				return true;
		}

		return false;
	}
}
