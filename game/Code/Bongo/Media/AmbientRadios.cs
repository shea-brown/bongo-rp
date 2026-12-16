using System.Text.Json;
using System.Text.Json.Serialization;

/// <summary>One ambient radio's place on a map: where it sits, which way it faces and what it plays.</summary>
public sealed class AmbientRadioSpot
{
	/// <summary>Stable key: a file entry with the same id replaces the code's default (or hides it, <see cref="Disabled"/>).</summary>
	public string Id { get; set; }

	/// <summary>Shown on the radio ("Radio: east gas station") and in /ambientradio list.</summary>
	public string Name { get; set; }

	/// <summary>World x, y, z of the surface it stands on (a counter top, a floor).</summary>
	public float[] Position { get; set; }

	/// <summary>Which way its front faces, degrees (0 = +x, 90 = +y).</summary>
	public float Yaw { get; set; }

	/// <summary>Station titles or genres from stations.json for this radio's rotation; empty = <c>bongo.media.ambient_stations</c>.</summary>
	public List<string> Stations { get; set; }

	/// <summary>Its volume knob at map start, 0 to 1; null = <c>bongo.media.ambient_default_volume</c>.</summary>
	public float? Volume { get; set; }

	/// <summary>In the data file: hides the code default with this id.</summary>
	public bool Disabled { get; set; }

	[JsonIgnore]
	public Vector3 WorldPosition => Position is { Length: >= 3 } p ? new Vector3( p[0], p[1], p[2] ) : Vector3.Zero;

	[JsonIgnore]
	public bool IsUsable => !Disabled && Position is { Length: >= 3 } && !string.IsNullOrWhiteSpace( Id );
}

/// <summary>One map's entry in the data file.</summary>
public sealed class AmbientRadioMap
{
	/// <summary>True: the code's defaults for this map are dropped and only <see cref="Radios"/> are placed.</summary>
	public bool ReplaceDefaults { get; set; }

	public List<AmbientRadioSpot> Radios { get; set; } = new();
}

/// <summary>
/// bongo.game media: built-in background radios in businesses (docs/media-radios-tvs.md, "Built: ambient radios";
/// 2026-12-14: "just sort of there and on by default, just like a little bit of like background music"). The settings,
/// the per-map placement list and the property rule; <see cref="AmbientRadioSystem"/> places and runs them on the host,
/// <see cref="MediaAudioSystem"/> plays them on each client.
///
/// Placements: a code default per map (<see cref="Defaults"/>, Rockford's gas stations, taco place and supermarket),
/// changed by the host's data file <c>bongo/media/ambient-radios.json</c> (<see cref="DataPath"/>), keyed by map: an entry
/// with a default's id replaces it, <c>"Disabled": true</c> hides it, new ids add radios, <c>"ReplaceDefaults": true</c>
/// drops the defaults. Staff's <c>/ambientradio add</c> and <c>remove</c> write that file.
/// </summary>
public static class AmbientRadios
{
	public const string DataPath = "bongo/media/ambient-radios.json";

	// ---- host settings ----

	[Title( "Media: Ambient Radios" ), Group( "Gameplay" ), ServerSettings.Section( "Media" ), Order( 70 )]
	[ConVar( "bongo.media.ambient_enabled", ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "1 = the host places the map's ambient radios in businesses at map start (gas stations, the taco place, the supermarket). 0 = none (takes effect at the next map start or /ambientradio reload)." )]
	public static bool Enabled { get; set; } = true;

	[Title( "Media: Ambient Volume" ), Group( "Gameplay" ), ServerSettings.Section( "Media" ), Order( 71 ), Range( 0, 1 ), Step( 0.01f )]
	[ConVar( "bongo.media.ambient_default_volume", ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "An ambient radio's volume knob at map start, 0 to 1 (about 5% by default). Players can turn it up or down like any radio." )]
	public static float DefaultVolume { get; set; } = 0.5f; // 0.05 until 2026-12-14 ("way too quiet", then "maybe fifty percent everywhere")

	[Title( "Media: Ambient Range" ), Group( "Gameplay" ), ServerSettings.Section( "Media" ), Order( 72 ), Range( 100, 2000 ), Step( 25 )]
	[ConVar( "bongo.media.ambient_range", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "How far an ambient radio is heard, in units (500 = about 13 m: inside the shop, faint at the door). A bought radio carries 1200." )]
	public static float Range { get; set; } = 500f;

	[Title( "Media: Ambient Rotation Minutes" ), Group( "Gameplay" ), ServerSettings.Section( "Media" ), Order( 73 ), Range( 0, 240 ), Step( 1 )]
	[ConVar( "bongo.media.ambient_rotate_minutes", ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Minutes an ambient radio stays on one station before moving to the next in its rotation (a player's pick also gets this long). 0 = never rotates." )]
	public static float RotateMinutes { get; set; } = 30f;

	[ConVar( "bongo.media.ambient_resume_minutes", ConVarFlags.Server | ConVarFlags.Saved, Help = "Minutes after a player turns an ambient radio off before it comes back on with its next station. 0 = it stays off until the next map start." )]
	public static float ResumeMinutes { get; set; } = 30f;

	[ConVar( "bongo.media.ambient_stations", ConVarFlags.Server | ConVarFlags.Saved, Help = "Comma-separated station titles or genres from stations.json that ambient radios rotate through (e.g. \"Lo-fi, Jazz\"). Empty = every station with a URL. A radio's own Stations list in ambient-radios.json wins." )]
	public static string StationFilter { get; set; } = "";

	[ConVar( "bongo.media.ambient_fail_skip_seconds", ConVarFlags.Server | ConVarFlags.Saved, Help = "When a listener reports an ambient radio's stream failed, it moves to the next station, at most once per this many seconds." )]
	public static float FailSkipSeconds { get; set; } = 10f;

	[ConVar( "bongo.media.ambient_start_delay", ConVarFlags.Server | ConVarFlags.Saved, Help = "Seconds after the map has loaded before the host places the ambient radios (so the map's floors and doors are in)." )]
	public static float StartDelay { get; set; } = 5f;

	[ConVar( "bongo.media.ambient_command_reach", ConVarFlags.Server | ConVarFlags.Saved, Help = "Staff's /ambientradio remove and next act on the nearest ambient radio within this many units." )]
	public static float CommandReach { get; set; } = 400f;

	// ---- each player's own machine ----

	[ConVar( "bongo.media.ambient_music", ConVarFlags.Saved, Help = "Ambient music (the built-in radios in shops) on this machine, 0 to 1, on top of bongo.media.volume. 0 = off: they aren't even fetched." )]
	public static float MusicVolume { get; set; } = 1f;

	[ConVar( "bongo.media.ambient_max_streams", ConVarFlags.Saved, Help = "At most this many ambient radios play at once on this machine (nearest first), within bongo.media.max_streams; players' radios take the slots first." )]
	public static int MaxStreams { get; set; } = 1;

	[ConVar( "bongo.media.ambient_yield", ConVarFlags.Saved, Help = "Ambient radios go quiet on this machine while a player's radio, car radio or TV plays within this many units of you (0 = never)." )]
	public static float YieldDistance { get; set; } = 800f;

	/// <summary>The range, kept sane whatever the convar says.</summary>
	public static float EffectiveRange => Math.Clamp( Range, 50f, 4000f );

	/// <summary>The client multiplier, 0 to 1.</summary>
	public static float EffectiveMusicVolume => Math.Clamp( MusicVolume, 0f, 1f );

	// ---- placements ----

	/// <summary>
	/// The code's default placements, by map ident. Rockford's (2026-12-14) are read from the map's scene file (props and
	/// the building mesh's counter faces, method in docs/investigations/2026-12-03-rockford-survey.md), not walked:
	/// each sits on a counter top behind the till or in a corner out of the way. Check them in play mode
	/// (<c>/ambientradio list</c>) and move any that's wrong with <c>/ambientradio add</c> + <c>remove</c>.
	/// </summary>
	public static readonly Dictionary<string, AmbientRadioSpot[]> Defaults = new( StringComparer.OrdinalIgnoreCase )
	{
		["emrald.rockford"] =
		[
			// the counter's L-return against the back wall, behind the clerk (1010,3968), past the second register (968,4032)
			new() { Id = "rockford-gas-east", Name = "the east gas station", Position = [1052f, 4080f, 592f], Yaw = 180f },
			// mirrored: the L-return at the counter's south end, behind the clerk (-14642,2624), past the register (-14600,2560)
			new() { Id = "rockford-gas-west", Name = "the west gas station", Position = [-14684f, 2512f, 440f], Yaw = 0f },
			// the dining room's drinks counter (fountain at 680,1764), its south end, away from the order counter
			new() { Id = "rockford-taco", Name = "the taco place", Position = [703.5f, 1948.5f, 582f], Yaw = 138f }, // the front counter right of the register, where we aimed (2026-12-14)
			// the floor in the empty front corner by the north wall, past the first checkout (1602,5886; cashier 1602,5976),
			// facing into the store (the other front corner has the vending machines)
			new() { Id = "rockford-supermarket", Name = "the supermarket", Position = [1720f, 5736f, 574f], Yaw = 135f },
			// the car dealer's counter, right of his register (-4704,-720,40), facing the customers (2026-12-14: NPC-run
			// places get one; the player-run buildings don't)
			new() { Id = "rockford-dealership", Name = "the car dealership", Position = [-4674f, -720f, 40f], Yaw = -90f },
		],
	};

	/// <summary>"emrald.rockford#local", "Emrald.Rockford" and "emrald.rockford" all name the same map.</summary>
	public static string MapKey( string mapName )
	{
		return MapIdents.Normalize( mapName );
	}

	static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

	/// <summary>Host: the data file, every map's entry (empty when there's no file or it can't be read).</summary>
	public static Dictionary<string, AmbientRadioMap> ReadFile( out string error )
	{
		error = null;
		try
		{
			if ( FileSystem.Data is null || !FileSystem.Data.FileExists( DataPath ) )
				return new( StringComparer.OrdinalIgnoreCase );

			var file = JsonSerializer.Deserialize<Dictionary<string, AmbientRadioMap>>( FileSystem.Data.ReadAllText( DataPath ), JsonOptions );
			var result = new Dictionary<string, AmbientRadioMap>( StringComparer.OrdinalIgnoreCase );
			if ( file is not null )
				foreach ( var (map, entry) in file )
					if ( MapKey( map ) is { } key && entry is not null )
						result[key] = entry;
			return result;
		}
		catch ( Exception ex )
		{
			error = ex.Message;
			Log.Warning( ex, $"[Media] Couldn't read {DataPath}; ambient radios use the code's defaults." );
			return new( StringComparer.OrdinalIgnoreCase );
		}
	}

	/// <summary>Host: writes the data file. False (and a reason) when it can't.</summary>
	public static bool WriteFile( Dictionary<string, AmbientRadioMap> file, out string error )
	{
		error = null;
		try
		{
			if ( !FileSystem.Data.DirectoryExists( "bongo/media" ) )
				FileSystem.Data.CreateDirectory( "bongo/media" );

			FileSystem.Data.WriteAllText( DataPath, JsonSerializer.Serialize( file, JsonOptions ) );
			return true;
		}
		catch ( Exception ex )
		{
			error = ex.Message;
			Log.Warning( ex, $"[Media] Couldn't write {DataPath}." );
			return false;
		}
	}

	/// <summary>Host: the radios to place on this map: the defaults, with the data file's entries on top.</summary>
	public static List<AmbientRadioSpot> SpotsFor( string mapName )
	{
		var key = MapKey( mapName );
		var result = new List<AmbientRadioSpot>();
		if ( key is null ) return result;

		var file = ReadFile( out _ );
		file.TryGetValue( key, out var entry );

		if ( entry is not { ReplaceDefaults: true } && Defaults.TryGetValue( key, out var defaults ) )
			result.AddRange( defaults );

		foreach ( var spot in entry?.Radios ?? new() )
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

	// ---- stations ----

	/// <summary>
	/// Host: the playable stations a radio rotates through: its own list (titles or genres), else
	/// <c>bongo.media.ambient_stations</c>, else every station with a URL; a list that matches nothing falls back to all.
	/// </summary>
	public static List<MediaStation> StationsFor( IEnumerable<string> own )
	{
		var playable = MediaStations.Playable.ToList();
		if ( playable.Count == 0 ) return playable;

		var wanted = own?.Where( x => !string.IsNullOrWhiteSpace( x ) ).Select( x => x.Trim() ).ToList();
		if ( wanted is not { Count: > 0 } )
			wanted = (StationFilter ?? "").Split( ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries ).ToList();

		if ( wanted.Count == 0 ) return playable;

		var picked = playable.Where( s => wanted.Any( w =>
			string.Equals( s.Title, w, StringComparison.OrdinalIgnoreCase )
			|| string.Equals( s.Genre, w, StringComparison.OrdinalIgnoreCase )
			|| s.Title.Contains( w, StringComparison.OrdinalIgnoreCase ) ) ).ToList();

		return picked.Count > 0 ? picked : playable;
	}

	public const string NoStationsLog = "[Media] Ambient radios are placed but silent: no stations are set up. Add stations to bongo/media/stations.json in the host's data folder (a JSON list of { \"Title\": \"...\", \"Genre\": \"...\", \"Url\": \"https://...mp3 stream\" }), then /mediatest reload; they start within a few seconds.";

	// ---- who may change one ----

	/// <summary>
	/// Host: who owns the property an ambient radio stands in: the owner of a door in the door area (rockford.rpdoors)
	/// around <paramref name="position"/>, or null when the area has no owned door, is public or a shop, or there's no area.
	/// </summary>
	[ConVar( "bongo.media.unowned_locked", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "1 = a shop radio in a place nobody owns (gas stations, unsold shops) is locked to staff; 0 = anyone nearby can change it." )]
	public static bool UnownedLocked { get; set; } = true;

	public static Connection PropertyOwner( Scene scene, Vector3 position )
	{
		var area = DoorRules.ForScene( scene )?.FindArea( position );
		if ( area is null || string.IsNullOrWhiteSpace( area.Name ) ) return null;

		return scene.GetAllComponents<RoleplayDoor>()
			.Where( x => x.IsValid() && x.IsOwned && string.Equals( x.AreaName, area.Name, StringComparison.OrdinalIgnoreCase ) )
			.Select( x => x.Owner )
			.FirstOrDefault( x => x is not null );
	}

	/// <summary>The radio's name on its tooltip and panel: "Radio at the east gas station".</summary>
	public static string Label( MediaSpeaker speaker ) =>
		string.IsNullOrWhiteSpace( speaker?.OwnerName ) ? "The radio here" : $"Radio at {speaker.OwnerName}";

	/// <summary>One line for everyone: who may change this ambient radio now.</summary>
	public static string DescribeAccess( MediaSpeaker speaker, bool localIsOwner )
	{
		if ( speaker is null ) return "";
		if ( speaker.PropertyOwnerSteamId == 0 ) return UnownedLocked ? "The business's own radio: locked." : "Anyone nearby can change this radio while the place has no owner.";
		if ( speaker.AmbientOpen ) return localIsOwner ? "Your property, open to everyone: anyone can change this radio." : $"{speaker.PropertyOwnerName ?? "The owner"} lets anyone change this radio.";
		if ( localIsOwner ) return "Your property: you and the people you share props with can change this radio.";
		return $"{speaker.PropertyOwnerName ?? "The owner"} owns this place: only they and the people they share props with can change this radio.";
	}
}
