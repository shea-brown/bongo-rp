using System.IO;

/// <summary>
/// bongo.game: the map's barrier arms lift for the jobs allowed through and stay down for everyone else (
/// 2026-12-10: the police lot's arm, so nobody else drives in or out, to steal police cars for one). The arms are
/// listed in the map's DoorRules (<see cref="DoorRules.Barriers"/>).
///
/// Like MapDoors and the elevators: on the host, once the map has loaded, each listed arm prop (a static
/// ModelRenderer plus ModelCollider, found by model file name nearest the listed position) is hidden and replaced by a
/// networked copy carrying the same model and a <see cref="BarrierGate"/>, which decides when it's up and swings it on
/// every peer. Clients hide their own static copy when the gate arrives (<see cref="BarrierGate"/> does that).
///
/// Rockford, from the scene file (2026-12-10): `pdarm` at (-7050,-6424,52), yaw 0, on a post (a map box at
/// x -7060..-7040, y -6440..-6408) on the yard's east side. The arm lies across the yard's exit, a 256-wide driveway
/// over the pavement at y -6400..-6144 between that post and the garage's south wall, onto the road east of it.
/// `towarm` at (-7074,824,44) is the tow yard's; it isn't listed until there is a tow job to let through.
/// </summary>
public sealed class BarrierGates : GameObjectSystem<BarrierGates>
{
	const float ScanInterval = 2f;

	/// <summary>How far from the listed position the arm prop may be.</summary>
	const float MatchRadius = 96f;

	/// <summary>Scans with the map loaded and an arm still missing before saying so in the log, once.</summary>
	const int ReportAfterScans = 30;

	readonly HashSet<string> _built = new();
	readonly HashSet<string> _reported = new();
	int _scans;
	RealTimeSince _sinceScan;

	public BarrierGates( Scene scene ) : base( scene )
	{
		if ( scene.IsEditor )
			return;

		_sinceScan = ScanInterval;
		Listen( Stage.StartUpdate, 0, Tick, "BarrierGates" );
	}

	void Tick()
	{
		if ( !Networking.IsHost || _sinceScan < ScanInterval )
			return;

		_sinceScan = 0;

		var defs = DoorRules.ForScene( Scene )?.Barriers;
		if ( defs is null || defs.Count == 0 || defs.All( x => x is null || _built.Contains( Key( x ) ) ) )
			return;

		var map = Scene.GetAllComponents<MapInstance>().FirstOrDefault();
		if ( map is not null && !map.IsLoaded )
			return;

		_scans++;

		foreach ( var def in defs )
		{
			if ( def is null || string.IsNullOrWhiteSpace( def.Model ) || _built.Contains( Key( def ) ) )
				continue;

			var source = FindSource( Scene, def.Model, def.Position, MatchRadius );
			if ( source is null )
			{
				if ( _scans >= ReportAfterScans && _reported.Add( Key( def ) ) )
					Log.Warning( $"[Barriers] {def.Name}: no {def.Model} within {MatchRadius} of {def.Position}; that arm stays static" );
				continue;
			}

			_built.Add( Key( def ) );
			Build( def, source );
		}
	}

	static string Key( BarrierDefinition def ) => $"{def.Model}@{def.Position}";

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

	/// <summary>
	/// The map's own static prop with this model nearest <paramref name="position"/>, within <paramref name="radius"/>:
	/// enabled, not one of our gates. Every peer uses it (clients to hide their copy).
	/// </summary>
	public static ModelRenderer FindSource( Scene scene, string model, Vector3 position, float radius )
	{
		ModelRenderer best = null;
		var bestDistance = radius;

		foreach ( var renderer in scene.GetAllComponents<ModelRenderer>() )
		{
			var go = renderer.GameObject;
			if ( !go.IsValid() || !go.Enabled || !renderer.Enabled ) continue;
			if ( go.GetComponentInParent<BarrierGate>( true ) is not null ) continue;
			if ( !string.Equals( ModelKey( renderer.Model ), model.Trim(), StringComparison.OrdinalIgnoreCase ) ) continue;

			var distance = go.WorldPosition.Distance( position );
			if ( distance > bestDistance ) continue;

			best = renderer;
			bestDistance = distance;
		}

		return best;
	}

	void Build( BarrierDefinition def, ModelRenderer source )
	{
		var name = string.IsNullOrWhiteSpace( def.Name ) ? def.Model : def.Name.Trim();

		var go = new GameObject( true, $"Barrier {name}" );
		go.WorldTransform = source.GameObject.WorldTransform;
		go.Flags |= GameObjectFlags.NotSaved;

		var renderer = go.AddComponent<ModelRenderer>();
		renderer.Model = source.Model;
		renderer.MaterialOverride = source.MaterialOverride;
		renderer.Tint = source.Tint;

		// the arm stops cars (and people) while it's down
		var collider = go.AddComponent<ModelCollider>();
		collider.Model = source.Model;

		var gate = go.AddComponent<BarrierGate>();
		gate.GateName = name;
		gate.SourceModel = def.Model.Trim();
		gate.SourcePosition = source.GameObject.WorldPosition;
		gate.ClosedPosition = source.GameObject.WorldPosition;
		gate.ClosedRotation = source.GameObject.WorldRotation;
		gate.Access = def.Access;
		gate.AllowedJobs = def.Jobs;
		gate.Radius = def.Radius > 0f ? def.Radius : 500f;

		go.NetworkSpawn();

		// every peer swings the arm itself from the synced state (BarrierGate), so the host's transform isn't streamed
		go.Network.Flags |= NetworkFlags.NoTransformSync;

		source.GameObject.Enabled = false;

		Log.Info( $"[Barriers] {name}: {def.Model} at {source.GameObject.WorldPosition} replaced; {gate.Describe()}" );
	}
}
