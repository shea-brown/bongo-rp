using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Sandbox;

/// <summary>
/// Turns the doors a scene map ships as static props into our roleplay doors.
///
/// emrald.rockford places 533 door-like objects (docs/research-2026-12-02.md):
/// each is a GameObject with a ModelRenderer and a static ModelCollider and
/// nothing else, so they can't be opened or walked through. Every few seconds,
/// on every peer, the scene is scanned for enabled renderers whose model file
/// name is in <see cref="DoorModels"/> and that aren't already one of our doors.
/// Each is disabled; on the host a networked clone of
/// bongo/rp/entities/roleplay_door.prefab is spawned in its place carrying the
/// map's own door model, so the door looks the same. SwingDoor swings it about its
/// origin, which these door models keep on the hinge edge. The prefab's wooden-door
/// handles are hidden, these models have their own (door02_double's sit past its edge and are
/// moved onto the leaf, <see cref="DoorLeafHandles"/>). Clients get the spawned doors
/// through the network like any other object and hide their own static copies the
/// same way the host did.
///
/// The scan is scene-wide and keyed on the file name rather than on a MapInstance
/// and a full path: the first version looked under the host's MapInstance for
/// exact paths and never fired on the dedicated server (2026-12-02, revision
/// 451650), where either the loaded MapInstance or the paths differ from the
/// editor. When a map has loaded and nothing matched, one diagnostic line says
/// what the scene held, so the next such gap is a log read rather than a guess.
///
/// Doors that slid in Garry's Mod (roll-up garages, cell gates, glass panels; the
/// map keeps them under Func/Sliding) are in <see cref="SlideModels"/>: the same
/// roleplay door, with SwingDoor's SlideOffset set from the model's bounds so it
/// moves up or sideways by its own size. Which way a sideways door goes was not
/// checked per model; it moves its full width, so the opening clears either way. Roll-up doors and the sliding
/// fence gates (<see cref="GateModels"/>) get motor sounds of our own (SwingDoor.MotorOpenSound, BongoSounds).
///
/// Door frames (doorframe_s) stay static. Before a door goes out on the network,
/// the host looks its position up in the loaded map's <see cref="DoorRules"/>
/// (bongo/rp/doors/*.doorrules): the first area containing it makes it public,
/// government, job-only or purchasable at another price. Doors outside every
/// area, and every door on a map without rules, stay purchasable at the
/// prefab's price.
/// </summary>
public sealed class MapDoors : GameObjectSystem<MapDoors>
{
	const string DoorPrefab = "bongo/rp/entities/roleplay_door.prefab";
	const float ScanInterval = 2f;

	/// <summary>Model file names without extension, as emrald.rockford places them.</summary>
	static readonly HashSet<string> DoorModels = new( StringComparer.OrdinalIgnoreCase )
	{
		"doormain01_small",
		"storedoor1",
		"door01_left",
		"doormainmetalsmall01",
		"doormainmetalwindowsmall01",
		"doormainmetalwindow01",
		"housefence_door",
		"door02_double",
		// hinged leftovers from the survey (docs/investigations/2026-12-03-rockford-survey.md): the town
		// hall's upstairs office doors (we found them dead), fire station bathrooms, two exterior doors
		// and two fence gates. The bank's gate_door01a waits until its overlap with gate_door03 is checked.
		"officedoor",
		"bathdoor",
		"exterior_door_01",
		"exterior_fence003b",
	};

	enum Slide { Up, Sideways }

	/// <summary>Model file names of sliding doors and the way each opens (docs/investigations/2026-12-03-rockford-survey.md).</summary>
	static readonly Dictionary<string, Slide> SlideModels = new( StringComparer.OrdinalIgnoreCase )
	{
		// roll-up and sectional garage doors
		["pddrdoor1"] = Slide.Up,
		["firedoor"] = Slide.Up,
		["ambudoor1"] = Slide.Up,
		["gm1_door"] = Slide.Up,
		["custom_door1"] = Slide.Up,
		["towdoor"] = Slide.Up,
		["waredoor1"] = Slide.Up,
		["waredoor2"] = Slide.Up,
		["door14"] = Slide.Up,
		["cou1door"] = Slide.Up,
		["sub1door"] = Slide.Up,
		["subdoor"] = Slide.Up,
		["villadoor1"] = Slide.Up,

		// cell gates, glass panels and fence gates
		["celldoor001a"] = Slide.Sideways,
		["hospentdoor"] = Slide.Sideways,
		["superdoor"] = Slide.Sideways,
		["gfntdoor"] = Slide.Sideways,
		["exterior_fence001a"] = Slide.Sideways,
	};

	/// <summary>
	/// Sliding fence gates, which get a rolling-gate sound (<see cref="BongoSounds.GateSlide"/>) instead of the swinging
	/// door's. The other sideways doors keep theirs: the cell doors and the glass entrance panels aren't gates on a track
	/// (2026-12-03: the power station's gate "plays the ordinary door sound").
	/// </summary>
	static readonly HashSet<string> GateModels = new( StringComparer.OrdinalIgnoreCase )
	{
		"exterior_fence001a",
	};

	/// <summary>Left showing when a door has slid open, so it can be seen and closed again.</summary>
	const float SlideLip = 8f;

	readonly HashSet<Guid> _handled = new();
	RealTimeSince _sinceScan;
	bool _diagnosed;
	int _totalReplaced;

	public MapDoors( Scene scene ) : base( scene )
	{
		if ( scene.IsEditor )
			return;

		_sinceScan = ScanInterval;
		Listen( Stage.StartUpdate, 0, Tick, "MapDoors" );
	}

	void Tick()
	{
		if ( _sinceScan < ScanInterval )
			return;

		_sinceScan = 0;
		Scan();
	}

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

	static bool IsDoorModel( Model model )
	{
		var key = ModelKey( model );
		return key is not null && (DoorModels.Contains( key ) || SlideModels.ContainsKey( key ));
	}

	/// <summary>How far a sliding door moves in its own space, or zero for a swinging one.</summary>
	static Vector3 SlideOffsetFor( Model model )
	{
		var key = ModelKey( model );
		if ( key is null || !SlideModels.TryGetValue( key, out var slide ) )
			return Vector3.Zero;

		var size = model.Bounds.Size;

		if ( slide == Slide.Up )
			return Vector3.Up * MathF.Max( size.z - SlideLip, 0f );

		// Sideways: along whichever horizontal axis the model is wider in.
		return size.y >= size.x
			? new Vector3( 0f, MathF.Max( size.y - SlideLip, 0f ), 0f )
			: new Vector3( MathF.Max( size.x - SlideLip, 0f ), 0f, 0f );
	}

	void Scan()
	{
		var statics = new List<(GameObject Object, Model Model)>();

		foreach ( var renderer in Scene.GetAllComponents<ModelRenderer>() )
		{
			var go = renderer.GameObject;
			if ( !go.IsValid() || !go.Enabled || !renderer.Enabled )
				continue;

			if ( _handled.Contains( go.Id ) )
				continue;

			// Our own spawned doors carry the same models; they have a SwingDoor, and so does the
			// parent of a door's moved handles (DoorLeafHandles), which use the door model too.
			if ( go.GetComponentInParent<SwingDoor>( true ) is not null )
				continue;

			if ( !IsDoorModel( renderer.Model ) )
				continue;

			statics.Add( (go, renderer.Model) );
		}

		if ( statics.Count == 0 )
		{
			Diagnose();
			return;
		}

		var spawned = 0;
		var prefab = Networking.IsHost ? GameObject.GetPrefab( DoorPrefab ) : null;

		if ( Networking.IsHost && prefab is null )
			Log.Warning( $"MapDoors: {DoorPrefab} not found; the map's doors stay static" );

		var mapName = CurrentMapName();
		var rules = Networking.IsHost ? DoorRules.ForMap( mapName ) : null;
		var hits = new Dictionary<string, int>();

		foreach ( var (go, model) in statics )
		{
			_handled.Add( go.Id );

			if ( prefab is not null && Spawn( prefab, go, model, rules, hits ) )
				spawned++;

			go.Enabled = false;
		}

		_totalReplaced += spawned;

		if ( !Networking.IsHost )
		{
			Log.Info( $"MapDoors: {statics.Count} static doors hidden, the host's doors take their place" );
			return;
		}

		var ruleNote = rules is null
			? $"no door rules for {mapName ?? "(no map name)"}, all purchasable"
			: hits.Count == 0
				? $"door rules {rules.ResourceName}: no area matched"
				: $"door rules {rules.ResourceName}: {string.Join( ", ", hits.Select( x => $"{x.Key} {x.Value}" ) )}";

		Log.Info( $"MapDoors: {statics.Count} static doors replaced by {spawned} roleplay doors ({_totalReplaced} so far); {ruleNote}" );
	}

	/// <summary>The loaded map's name, as MapInstance has it, else the launch map.</summary>
	string CurrentMapName()
	{
		var map = Scene.GetAllComponents<MapInstance>().FirstOrDefault( x => !string.IsNullOrWhiteSpace( x.MapName ) );
		return map?.MapName ?? LaunchArguments.Map;
	}

	/// <summary>Once, after a map has loaded with no door found: say what the scene holds.</summary>
	void Diagnose()
	{
		// Only when nothing was ever found: once doors are handled, every later
		// scan finds nothing left, and that is not news.
		if ( _diagnosed || _handled.Count > 0 )
			return;

		var map = Scene.GetAllComponents<MapInstance>().FirstOrDefault();
		if ( map is null || !map.IsLoaded )
			return;

		_diagnosed = true;

		var renderers = Scene.GetAllComponents<ModelRenderer>().ToList();
		var doorish = renderers
			.Select( r => r.Model?.ResourcePath ?? r.Model?.Name ?? "(null model)" )
			.Where( p => p.Contains( "door", StringComparison.OrdinalIgnoreCase ) )
			.Distinct()
			.Take( 6 )
			.ToArray();

		Log.Info( $"MapDoors: no door models found after {map.MapName} loaded: {renderers.Count} renderers in the scene, {Scene.GetAllComponents<MapInstance>().Count()} MapInstance(s), door-like paths: {( doorish.Length == 0 ? "none" : string.Join( " | ", doorish ) )}" );
	}

	static bool Spawn( GameObject prefab, GameObject source, Model model, DoorRules rules, Dictionary<string, int> hits )
	{
		// Enabled from the start: a clone made disabled gets the prefab's data applied
		// when it is enabled, which would undo the model swap and the handle hiding below.
		var door = prefab.Clone( new CloneConfig
		{
			Transform = source.WorldTransform,
			StartEnabled = true,
			Name = $"Door {source.Name}",
		} );

		if ( !door.IsValid() )
			return false;

		if ( door.Components.Get<ModelRenderer>() is { } renderer )
			renderer.Model = model;

		if ( door.Components.Get<ModelCollider>() is { } collider )
			collider.Model = model;

		foreach ( var child in door.Children.ToArray() )
		{
			if ( child.Name.StartsWith( "handle", StringComparison.OrdinalIgnoreCase ) )
				child.Enabled = false;
		}

		// door02_double carries its handles past its own edge, where the other leaf is; put them on this one
		DoorLeafHandles.Apply( door, model );

		if ( door.Components.Get<SwingDoor>() is { } swing && SlideOffsetFor( model ) is { } slide && !slide.IsNearlyZero() )
		{
			swing.OpenAwayFromPlayer = false;

			if ( slide.z > 0f )
			{
				// garage doors roll up into themselves rather than sliding through the roof above
				swing.RollsUp = true;
				swing.RollTop = model.Bounds.Maxs.z;
				swing.OpenTime = 1.5f;

				// a motor's whirr rather than the swinging door's creak (2026-12-03 and 2026-12-09); each client
				// falls back to the prefab's sounds until the files are in (BongoSounds)
				swing.MotorOpenSound = BongoSounds.GarageDoorOpen;
				swing.MotorCloseSound = BongoSounds.GarageDoorClose;
			}
			else
			{
				swing.SlideOffset = slide;
				swing.OpenTime = 0.6f;

				if ( GateModels.Contains( ModelKey( model ) ?? "" ) )
				{
					swing.MotorOpenSound = BongoSounds.GateSlide;
					swing.MotorCloseSound = BongoSounds.GateSlide;
				}
			}
		}

		if ( rules?.FindArea( source.WorldPosition ) is { } area && door.Components.Get<RoleplayDoor>() is { } roleplayDoor )
		{
			area.ApplyTo( roleplayDoor );

			var key = string.IsNullOrWhiteSpace( area.Name ) ? area.Access.ToString() : area.Name;
			hits[key] = hits.GetValueOrDefault( key ) + 1;
		}

		door.NetworkSpawn();
		return true;
	}
}
