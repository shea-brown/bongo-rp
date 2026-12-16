using System.IO;

/// <summary>
/// Makes a map's elevators work (docs/elevators.md). The map's DoorRules list each elevator and its
/// stops (<see cref="DoorRules.Elevators"/>). On the host, once the map has loaded, the static door,
/// button and car props near each stop's box are found by model file name (the scan is scene-wide, as
/// in MapDoors), hidden, and replaced by networked copies: an <see cref="ElevatorController"/> with the
/// state, <see cref="ElevatorDoor"/> leaves it opens and closes, <see cref="ElevatorButton"/>s players
/// press, and the car (if the elevator has one) with its own door and button as children, so they
/// travel with it. Every peer hides its own static copies of the replaced props, matched by model and
/// position against each replacement's <see cref="ElevatorPart"/>.
///
/// Matching: a prop belongs to the stop whose box is nearest, within <see cref="MatchRadius"/>. A
/// button inside the box is the car's (it sends the car on); one outside calls it. With a car, the
/// props inside the box of the stop where the car is are mounted on the car.
/// </summary>
public sealed class ElevatorSystem : GameObjectSystem<ElevatorSystem>
{
	const float ScanInterval = 2f;

	/// <summary>How far outside a stop's box a door or button still belongs to it.</summary>
	const float MatchRadius = 100f;

	/// <summary>Scans before a static copy that never turns up stops being looked for on a client.</summary>
	const int MaxHideAttempts = 60;

	/// <summary>Scans with nothing found before saying so in the log, once.</summary>
	const int ReportAfterScans = 30;

	static readonly HashSet<string> DoorModels = new( StringComparer.OrdinalIgnoreCase )
	{
		"elevator_doora",
		"elevator_doorb",
		"elevator_door",
	};

	const string ButtonModel = "elevator_buttons";

	sealed record Candidate( GameObject Object, ModelRenderer Renderer, string Key );

	readonly HashSet<string> _built = new();
	readonly Dictionary<string, int> _lastCounts = new();
	readonly Dictionary<string, int> _emptyScans = new();
	readonly HashSet<Guid> _settledParts = new();
	readonly Dictionary<Guid, int> _hideAttempts = new();
	RealTimeSince _sinceScan;
	bool _allBuilt;

	public ElevatorSystem( Scene scene ) : base( scene )
	{
		if ( scene.IsEditor )
			return;

		_sinceScan = ScanInterval;
		Listen( Stage.StartUpdate, 0, Tick, "Elevators" );
	}

	void Tick()
	{
		if ( _sinceScan < ScanInterval )
			return;

		_sinceScan = 0;

		if ( Networking.IsHost && !_allBuilt )
			BuildPending();

		HideReplacedStatics();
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

	static bool SameKey( string a, string b ) => !string.IsNullOrWhiteSpace( a ) && string.Equals( a.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase );

	static bool IsButton( string key ) => SameKey( key, ButtonModel );

	// Host: find and replace

	void BuildPending()
	{
		var rules = DoorRules.ForScene( Scene );
		var defs = rules?.Elevators;
		if ( defs is null || defs.Count == 0 )
			return;

		List<Candidate> candidates = null;
		var pending = 0;

		for ( var i = 0; i < defs.Count; i++ )
		{
			var def = defs[i];
			if ( def?.Stops is null || def.Stops.Count < 2 || def.Stops.Any( x => x is null ) )
				continue;

			var name = string.IsNullOrWhiteSpace( def.Name ) ? $"Elevator {i + 1}" : def.Name.Trim();
			if ( _built.Contains( name ) )
				continue;

			pending++;
			candidates ??= GatherCandidates( defs );

			var parts = candidates.Where( x => Belongs( def, x ) ).ToList();
			var last = _lastCounts.GetValueOrDefault( name, -1 );
			_lastCounts[name] = parts.Count;

			if ( parts.Count == 0 )
			{
				var empty = _emptyScans[name] = _emptyScans.GetValueOrDefault( name ) + 1;
				if ( empty == ReportAfterScans )
					Log.Info( $"Elevators: no door, button or car props found near the stops of {name} ({rules.ResourceName})" );
				continue;
			}

			// wait for the map to settle: build once two scans in a row find the same props
			if ( parts.Count != last )
				continue;

			Build( name, def, parts );
			_built.Add( name );
			pending--;
		}

		if ( pending == 0 )
			_allBuilt = true;
	}

	List<Candidate> GatherCandidates( List<ElevatorDefinition> defs )
	{
		var carModels = defs
			.Where( x => !string.IsNullOrWhiteSpace( x?.CarModel ) )
			.Select( x => x.CarModel.Trim() )
			.ToHashSet( StringComparer.OrdinalIgnoreCase );

		var list = new List<Candidate>();

		foreach ( var renderer in Scene.GetAllComponents<ModelRenderer>() )
		{
			var go = renderer.GameObject;
			if ( !go.IsValid() || !go.Enabled || !renderer.Enabled )
				continue;

			// our own replacements carry the same models
			if ( go.Components.Get<ElevatorPart>() is not null )
				continue;

			var key = ModelKey( renderer.Model );
			if ( key is null )
				continue;

			if ( DoorModels.Contains( key ) || IsButton( key ) || carModels.Contains( key ) )
				list.Add( new Candidate( go, renderer, key ) );
		}

		return list;
	}

	static int StopOf( ElevatorDefinition def, Vector3 position )
	{
		var best = 0;
		var bestDistance = float.MaxValue;
		for ( var i = 0; i < def.Stops.Count; i++ )
		{
			var distance = def.Stops[i].DistanceTo( position );
			if ( distance < bestDistance )
			{
				best = i;
				bestDistance = distance;
			}
		}

		return best;
	}

	static bool Belongs( ElevatorDefinition def, Candidate candidate )
	{
		var wanted = DoorModels.Contains( candidate.Key ) || IsButton( candidate.Key ) || SameKey( def.CarModel, candidate.Key );
		if ( !wanted )
			return false;

		var position = candidate.Object.WorldPosition;
		return def.Stops[StopOf( def, position )].DistanceTo( position ) <= MatchRadius;
	}

	sealed record Placed( Candidate Source, int Stop, bool OnCar, bool IsButton, bool Inside );

	void Build( string name, ElevatorDefinition def, List<Candidate> parts )
	{
		var stops = def.Stops;

		// the car, if this elevator has one: the car-model prop nearest a stop box
		var carSource = string.IsNullOrWhiteSpace( def.CarModel )
			? null
			: parts.Where( x => SameKey( def.CarModel, x.Key ) )
				.OrderBy( x => stops[StopOf( def, x.Object.WorldPosition )].DistanceTo( x.Object.WorldPosition ) )
				.FirstOrDefault();

		var startStop = 0;
		List<Vector3> carPositions = null;

		if ( carSource is not null )
		{
			var carPosition = carSource.Object.WorldPosition;
			startStop = StopOf( def, carPosition );
			var offset = carPosition - stops[startStop].Center;
			carPositions = stops
				.Select( ( x, i ) => i == startStop ? carPosition : x.HasCarPosition ? x.CarPosition : x.Center + offset )
				.ToList();
		}

		var placed = parts
			.Where( x => !SameKey( def.CarModel, x.Key ) )
			.Select( x =>
			{
				var position = x.Object.WorldPosition;
				var stop = StopOf( def, position );
				var inside = stops[stop].Contains( position );
				return new Placed( x, stop, carSource is not null && stop == startStop && inside, IsButton( x.Key ), inside );
			} )
			.ToList();

		var buttonPositions = placed.Where( x => x.IsButton ).Select( x => x.Source.Object.WorldPosition ).ToList();

		// the controller first, so the parts find it as soon as they arrive
		var controllerObject = new GameObject( true, $"Elevator {name}" );
		controllerObject.WorldPosition = stops[startStop].Center;
		controllerObject.Flags |= GameObjectFlags.NotSaved;

		GameObject car = null;
		if ( carSource is not null )
		{
			car = new GameObject( true, $"Elevator car ({name})" );
			car.WorldTransform = carSource.Object.WorldTransform;
			car.Flags |= GameObjectFlags.NotSaved;
			AddModel( car, carSource.Renderer );
			AddPart( car, name, carSource );
		}

		var controller = controllerObject.AddComponent<ElevatorController>();
		controller.ElevatorName = name;
		controller.Access = def.Access;
		controller.AllowedJobs = def.Jobs;
		controller.SetupHost( stops, carPositions, car, startStop );
		controllerObject.NetworkSpawn();

		var doors = 0;
		var buttons = 0;

		foreach ( var part in placed )
		{
			var source = part.Source.Object;
			var go = part.OnCar ? new GameObject( car, true, source.Name ) : new GameObject( true, $"Elevator {name} {source.Name}" );
			go.WorldTransform = source.WorldTransform;
			go.Flags |= GameObjectFlags.NotSaved;

			AddModel( go, part.Source.Renderer );
			AddPart( go, name, part.Source );

			if ( part.IsButton )
			{
				var button = go.AddComponent<ElevatorButton>();
				button.ElevatorName = name;
				button.StopIndex = part.OnCar ? -1 : part.Stop;
				button.IsInside = part.Inside;
				buttons++;
			}
			else
			{
				var door = go.AddComponent<ElevatorDoor>();
				door.ElevatorName = name;
				door.StopIndex = part.OnCar ? -1 : part.Stop;
				door.ClosedLocalPosition = go.LocalPosition;
				door.ClosedLocalScale = go.LocalScale;

				var group = placed.Where( x => !x.IsButton && x.OnCar == part.OnCar && (part.OnCar || x.Stop == part.Stop) ).ToList();
				var (axis, edge) = SquashFor( part, group, buttonPositions );
				door.Squash = axis;
				door.SquashEdge = edge;
				doors++;
			}

			// a car's door and button go out with the car
			if ( !part.OnCar )
				go.NetworkSpawn();

			source.Enabled = false;
		}

		if ( car is not null )
		{
			car.NetworkSpawn();
			carSource.Object.Enabled = false;
		}

		var carNote = car is null ? "no car" : $"car at {StopNameOf( stops, startStop )}";
		Log.Info( $"Elevators: {name} built: {stops.Count} stops, {doors} doors, {buttons} buttons, {carNote}" );
	}

	static string StopNameOf( List<ElevatorStop> stops, int index ) => string.IsNullOrWhiteSpace( stops[index].Name ) ? $"stop {index + 1}" : stops[index].Name;

	static void AddModel( GameObject go, ModelRenderer source )
	{
		var renderer = go.AddComponent<ModelRenderer>();
		renderer.Model = source.Model;
		renderer.MaterialOverride = source.MaterialOverride;
		renderer.Tint = source.Tint;

		// buttons need it for the use trace, the car for its floor, doors to block the shaft
		var collider = go.AddComponent<ModelCollider>();
		collider.Model = source.Model;
	}

	void AddPart( GameObject go, string name, Candidate source )
	{
		var part = go.AddComponent<ElevatorPart>();
		part.ElevatorName = name;
		part.SourcePosition = source.Object.WorldPosition;
		part.SourceModel = source.Key;

		// the host hid its static copy itself
		_settledParts.Add( part.GameObject.Id );
	}

	/// <summary>
	/// Which local axis a leaf squashes along (its wide one) and which edge stays put: the one away from
	/// the opening's centre. A leaf with a partner beside it along that axis (elevator_doora and doorb)
	/// keeps the edge away from the pair's middle; a single leaf keeps the edge away from the nearest
	/// button, so the buttons beside the doorway stay clear.
	/// </summary>
	static (SwingDoor.SquashAxis Axis, float Edge) SquashFor( Placed door, List<Placed> group, List<Vector3> buttons )
	{
		var source = door.Source.Object;
		var bounds = door.Source.Renderer.Model.Bounds;
		var size = bounds.Size * source.WorldScale;
		var alongY = MathF.Abs( size.y ) >= MathF.Abs( size.x );
		var width = alongY ? MathF.Abs( size.y ) : MathF.Abs( size.x );
		var worldAxis = source.WorldRotation * (alongY ? new Vector3( 0f, 1f, 0f ) : new Vector3( 1f, 0f, 0f ));
		var position = source.WorldPosition;

		var partner = group
			.Where( x => x != door )
			.Select( x => x.Source.Object.WorldPosition )
			.Where( x => MathF.Abs( Vector3.Dot( x - position, worldAxis ) ) > width * 0.25f )
			.OrderBy( x => x.Distance( position ) )
			.Cast<Vector3?>()
			.FirstOrDefault();

		Vector3 away;
		if ( partner is { } other )
			away = position - other;
		else if ( buttons.Count > 0 )
			away = position - buttons.OrderBy( x => x.Distance( position ) ).First();
		else
			away = worldAxis;

		var outward = Vector3.Dot( away, worldAxis ) >= 0f;

		return alongY
			? (SwingDoor.SquashAxis.Y, outward ? bounds.Maxs.y : bounds.Mins.y)
			: (SwingDoor.SquashAxis.X, outward ? bounds.Maxs.x : bounds.Mins.x);
	}

	// Every peer: hide the static props the host replaced

	void HideReplacedStatics()
	{
		var pending = Scene.GetAllComponents<ElevatorPart>()
			.Where( x => x.IsValid() && !_settledParts.Contains( x.GameObject.Id ) && !string.IsNullOrEmpty( x.SourceModel ) )
			.ToList();

		if ( pending.Count == 0 )
			return;

		var keys = pending.Select( x => x.SourceModel ).ToHashSet( StringComparer.OrdinalIgnoreCase );

		foreach ( var renderer in Scene.GetAllComponents<ModelRenderer>().ToList() )
		{
			var go = renderer.GameObject;
			if ( !go.IsValid() || !go.Enabled || !renderer.Enabled )
				continue;

			if ( go.Components.Get<ElevatorPart>() is not null )
				continue;

			var key = ModelKey( renderer.Model );
			if ( key is null || !keys.Contains( key ) )
				continue;

			var match = pending.FirstOrDefault( x => !_settledParts.Contains( x.GameObject.Id )
				&& SameKey( x.SourceModel, key )
				&& go.WorldPosition.Distance( x.SourcePosition ) < 2f );

			if ( match is null )
				continue;

			go.Enabled = false;
			_settledParts.Add( match.GameObject.Id );
		}

		// give up on a copy that never turns up (it may already be gone), rather than scanning forever
		foreach ( var part in pending.Where( x => !_settledParts.Contains( x.GameObject.Id ) ) )
		{
			var attempts = _hideAttempts[part.GameObject.Id] = _hideAttempts.GetValueOrDefault( part.GameObject.Id ) + 1;
			if ( attempts >= MaxHideAttempts )
			{
				_settledParts.Add( part.GameObject.Id );
				Log.Info( $"Elevators: no static {part.SourceModel} at {part.SourcePosition} to hide for {part.ElevatorName}" );
			}
		}
	}
}
