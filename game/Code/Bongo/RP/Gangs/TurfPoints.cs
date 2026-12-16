using System.Text.Json;
using System.Text.Json.Serialization;

/// <summary>One capture point on a map: where its flag stands and how far its zone reaches.</summary>
public sealed class TurfSpot
{
	/// <summary>Stable key: a file entry with the same id replaces the code's default (or hides it, <see cref="Disabled"/>).</summary>
	public string Id { get; set; }

	/// <summary>Shown on the HUD, in notices and chat: "the cinema parking lot".</summary>
	public string Name { get; set; }

	/// <summary>World x, y, z of the ground at the flag.</summary>
	public float[] Position { get; set; }

	/// <summary>The zone's radius in units; 0 or missing = <c>bongo.turf.radius</c>.</summary>
	public float Radius { get; set; }

	/// <summary>In the data file: hides the code default with this id.</summary>
	public bool Disabled { get; set; }

	[JsonIgnore]
	public Vector3 WorldPosition => Position is { Length: >= 3 } p ? new Vector3( p[0], p[1], p[2] ) : Vector3.Zero;

	[JsonIgnore]
	public bool IsUsable => !Disabled && Position is { Length: >= 3 } && !string.IsNullOrWhiteSpace( Id );
}

/// <summary>One map's entry in the turf data file.</summary>
public sealed class TurfMap
{
	/// <summary>True: the code's defaults for this map are dropped and only <see cref="Points"/> are used.</summary>
	public bool ReplaceDefaults { get; set; }

	public List<TurfSpot> Points { get; set; } = new();
}

/// <summary>
/// bongo.game: where the gang capture points stand (docs/jobs-crime-and-trade.md, "Built: gang turf"). A code default
/// per map (<see cref="Defaults"/>), changed by the host's data file <c>bongo/rp/turf-points.json</c>
/// (<see cref="DataPath"/>, in the server's data folder), keyed by map: an entry with a default's id replaces it,
/// <c>"Disabled": true</c> hides it, new ids add points, <c>"ReplaceDefaults": true</c> drops the defaults. Staff's
/// <c>/turf add</c> and <c>/turf remove</c> write that file. The same shape as the ambient radios' file.
/// </summary>
public static class TurfPoints
{
	public const string DataPath = "bongo/rp/turf-points.json";
	const string DataFolder = "bongo/rp";

	/// <summary>
	/// The code's default points, by map ident. Rockford's (2026-12-14) are read from the map's scene file (parking-stop
	/// props and parking decals for the lots, a top-down height raster to check nothing roofs them; method in
	/// docs/investigations/2026-12-03-rockford-survey.md), not walked. Open parking lots away from the police station,
	/// the spawn lobby and shop interiors. Check them in play mode (<c>/turf</c> marks them) and move any that's wrong
	/// with <c>/turf add</c> and <c>/turf remove</c>.
	/// </summary>
	public static readonly Dictionary<string, TurfSpot[]> Defaults = new( StringComparer.OrdinalIgnoreCase )
	{
		["emrald.rockford"] =
		[
			// plateau (ground z 536): the lot between the cinema (sofas, popcorn machines at x -2136..-964, y 2184..2680)
			// and the shops' back alley; parking stops x -2144..-752, y 2832..3680
			new() { Id = "rockford-cinema", Name = "the cinema parking lot", Position = [-1450f, 3250f, 536f] },
			// the lot between the taco place (door 622,2308) and the east gas station's shop (door 644,3936); parking
			// stops along y 2928
			new() { Id = "rockford-taco", Name = "the taco place lot", Position = [640f, 3150f, 536f] },
			// the lot beside the tavern (bar stools and tables at x -1376..-944, y 5300..6750); stops x -2320..-1520
			new() { Id = "rockford-tavern", Name = "the tavern parking lot", Position = [-1900f, 6000f, 536f] },
			// the big lot north of the supermarket, beside the tall block at x 1148; stops x 1360..2160, y 7616..9856
			new() { Id = "rockford-north", Name = "the north parking lot", Position = [1760f, 8700f, 536f] },
			// downtown (ground z 0): the lot between the town hall shops (door -2912,-5244) and the hospital (west wall
			// about x -1050); stops x -2768..-1232, y -6360..-5264. About 2,500 units east of the spawn lobby's doors.
			// the fenced recovery (tow) lot, where we stood (2026-12-14: the hospital lot was "too close to spawn and it's a hospital")
			new() { Id = "rockford-recovery-lot", Name = "the recovery lot", Position = [-7336f, 1298f, 0f] },
			// north-west downtown: the open ground in front of the power station's fence (cooling tanks and transformers
			// behind it at y 6900..7100, gates at -8882,6427 and -7054,6501)
			new() { Id = "rockford-power", Name = "the power station", Position = [-8000f, 6500f, 0f] },
		],
	};

	/// <summary>"emrald.rockford#local", "Emrald.Rockford" and "emrald.rockford" all name the same map.</summary>
	public static string MapKey( string mapName )
	{
		return MapIdents.Normalize( mapName );
	}

	static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

	/// <summary>Host: the data file, every map's entry (empty when there's no file or it can't be read).</summary>
	public static Dictionary<string, TurfMap> ReadFile( out string error )
	{
		error = null;
		try
		{
			if ( FileSystem.Data is null || !FileSystem.Data.FileExists( DataPath ) )
				return new( StringComparer.OrdinalIgnoreCase );

			var file = JsonSerializer.Deserialize<Dictionary<string, TurfMap>>( FileSystem.Data.ReadAllText( DataPath ), JsonOptions );
			var result = new Dictionary<string, TurfMap>( StringComparer.OrdinalIgnoreCase );
			if ( file is not null )
				foreach ( var (map, entry) in file )
					if ( MapKey( map ) is { } key && entry is not null )
						result[key] = entry;
			return result;
		}
		catch ( Exception ex )
		{
			error = ex.Message;
			Log.Warning( ex, $"[Turf] Couldn't read {DataPath}; capture points use the code's defaults." );
			return new( StringComparer.OrdinalIgnoreCase );
		}
	}

	/// <summary>Host: writes the data file. False (and a reason) when it can't.</summary>
	public static bool WriteFile( Dictionary<string, TurfMap> file, out string error )
	{
		error = null;
		try
		{
			if ( !FileSystem.Data.DirectoryExists( DataFolder ) )
				FileSystem.Data.CreateDirectory( DataFolder );

			FileSystem.Data.WriteAllText( DataPath, JsonSerializer.Serialize( file, JsonOptions ) );
			return true;
		}
		catch ( Exception ex )
		{
			error = ex.Message;
			Log.Warning( ex, $"[Turf] Couldn't write {DataPath}." );
			return false;
		}
	}

	/// <summary>Host: the points on this map: the defaults, with the data file's entries on top.</summary>
	public static List<TurfSpot> SpotsFor( string mapName )
	{
		var key = MapKey( mapName );
		var result = new List<TurfSpot>();
		if ( key is null ) return result;

		var file = ReadFile( out _ );
		file.TryGetValue( key, out var entry );

		if ( entry is not { ReplaceDefaults: true } && Defaults.TryGetValue( key, out var defaults ) )
			result.AddRange( defaults );

		foreach ( var spot in entry?.Points ?? new() )
		{
			if ( spot is null || string.IsNullOrWhiteSpace( spot.Id ) ) continue;
			result.RemoveAll( x => string.Equals( x.Id, spot.Id, StringComparison.OrdinalIgnoreCase ) );
			result.Add( spot );
		}

		return result.Where( x => x.IsUsable ).ToList();
	}

	/// <summary>Host: whether this id is one of the code's defaults for the map.</summary>
	public static bool IsDefault( string mapName, string id ) =>
		MapKey( mapName ) is { } key && Defaults.TryGetValue( key, out var defaults )
		&& defaults.Any( x => string.Equals( x.Id, id, StringComparison.OrdinalIgnoreCase ) );

	/// <summary>Host: adds (or replaces) a point in the data file for this map.</summary>
	public static bool AddToFile( string mapName, TurfSpot spot, out string error )
	{
		error = null;
		var key = MapKey( mapName );
		if ( key is null ) { error = "No map loaded."; return false; }

		var file = ReadFile( out error );
		if ( error is not null ) return false;

		if ( !file.TryGetValue( key, out var entry ) )
			file[key] = entry = new TurfMap();

		entry.Points ??= new();
		entry.Points.RemoveAll( x => x is null || string.Equals( x.Id, spot.Id, StringComparison.OrdinalIgnoreCase ) );
		entry.Points.Add( spot );
		return WriteFile( file, out error );
	}

	/// <summary>
	/// Host: takes a point off this map: a file point is deleted from the file, a code default is hidden with a
	/// <c>Disabled</c> entry.
	/// </summary>
	public static bool RemoveFromFile( string mapName, string id, out string error )
	{
		error = null;
		var key = MapKey( mapName );
		if ( key is null ) { error = "No map loaded."; return false; }

		var file = ReadFile( out error );
		if ( error is not null ) return false;

		if ( !file.TryGetValue( key, out var entry ) )
			file[key] = entry = new TurfMap();

		entry.Points ??= new();
		entry.Points.RemoveAll( x => x is null || string.Equals( x.Id, id, StringComparison.OrdinalIgnoreCase ) );

		if ( IsDefault( mapName, id ) )
			entry.Points.Add( new TurfSpot { Id = id, Disabled = true } );

		return WriteFile( file, out error );
	}
}
