/// <summary>
/// bongo.game media, host: the map's ambient radios (docs/media-radios-tvs.md, "Built: ambient radios";
/// <see cref="AmbientRadios"/> for the settings and placements).
///
/// - At map start (a loaded MapInstance, then <c>bongo.media.ambient_start_delay</c> seconds) it places every spot of
///   <see cref="AmbientRadios.SpotsFor"/>: the existing radio (<see cref="MediaRadio.BuildBody"/>) with no owner, no
///   rigidbody (it stays on its counter; prop protection keeps non-staff from moving, tooling or removing it, and it
///   doesn't take damage), network-spawned like a bought one so everyone hears the same stream. A map change removes
///   them and places the new map's. They aren't saved: they come back each map start.
/// - Each plays from its rotation (<see cref="AmbientRadios.StationsFor"/>), starting at a different station per radio,
///   and moves on every <c>bongo.media.ambient_rotate_minutes</c>, or when a listener reports the stream failed. A
///   player's change (station, link, off) holds for the same time; one turned off comes back after
///   <c>bongo.media.ambient_resume_minutes</c>. With no stations configured they stay silent, logged once.
/// - Every few seconds it writes who owns each radio's property onto it, for the panel.
/// </summary>
public sealed class AmbientRadioSystem : GameObjectSystem<AmbientRadioSystem>
{
	const float TickInterval = 1f;
	const float OwnerInterval = 3f;

	sealed class Running
	{
		public AmbientRadioSpot Spot;
		public MediaSpeaker Speaker;
		public int Cursor;
		public int OurPlayId = -1;
		public RealTimeSince SinceChange;
		public int FailStreak;
		public RealTimeSince SinceFailSkip = 1e6f;
		public bool LoggedAllFailed;
	}

	readonly List<Running> _radios = new();
	string _mapKey;
	string _pendingKey;
	RealTimeSince _sincePending;
	bool _placing;
	bool _loggedNoStations;
	RealTimeSince _sinceTick;
	RealTimeSince _sinceOwners;

	public AmbientRadioSystem( Scene scene ) : base( scene )
	{
		if ( scene.IsEditor ) return;
		Listen( Stage.StartUpdate, 0, Tick, "AmbientRadioSystem" );
	}

	/// <summary>The map being played, as MapInstance loads it (the launch map when it follows the launch arguments).</summary>
	string LoadedMapName()
	{
		var map = Scene.GetAllComponents<MapInstance>().FirstOrDefault( m => m.IsValid() && m.IsLoaded );
		if ( map is null ) return null;
		return map.UseMapFromLaunch && !string.IsNullOrWhiteSpace( LaunchArguments.Map ) ? LaunchArguments.Map : map.MapName;
	}

	void Tick()
	{
		if ( !Networking.IsHost || _sinceTick < TickInterval ) return;
		_sinceTick = 0;

		if ( !_placing )
		{
			var name = LoadedMapName();
			var key = AmbientRadios.MapKey( name );
			if ( key != _mapKey )
			{
				if ( _radios.Count > 0 ) RemoveAll();
				if ( key != _pendingKey ) { _pendingKey = key; _sincePending = 0; }

				if ( key is null ) _mapKey = null;
				else if ( _sincePending >= AmbientRadios.StartDelay )
				{
					_mapKey = key;
					// 2026-12-16: on the server the radios never came and nothing was logged; say each step
					Log.Info( $"[Media] Ambient radios: map {name} ({key}) loaded, placing." );
					_ = PlaceAllAsync( key, name );
				}
			}
		}

		Upkeep();
	}

	// ---- placing ----

	async Task PlaceAllAsync( string key, string mapName )
	{
		_placing = true;
		try
		{
			// leftovers from before a code reload, or a second copy: one radio per spot
			foreach ( var stray in Scene.GetAll<MediaSpeaker>().Where( x => x.IsValid() && x.Ambient && !_radios.Any( r => r.Speaker == x ) ).ToList() )
				stray.GameObject.Destroy();

			if ( !AmbientRadios.Enabled )
			{
				Log.Info( $"[Media] Ambient radios are off (bongo.media.ambient_enabled 0); none placed on {key}." );
				return;
			}

			var spots = AmbientRadios.SpotsFor( mapName );
			if ( spots.Count == 0 )
			{
				// said out loud: on the server this used to return silently for the Workshop id (2026-12-15: "radios arent there")
				Log.Info( $"[Media] No ambient radio spots for {key} (map {mapName}); none placed." );
				return;
			}

			Log.Info( $"[Media] Ambient radios: {spots.Count} spots on {key}, waiting for the radio model." );
			var model = await MediaRadioModel.GetAsync();
			var now = AmbientRadios.MapKey( LoadedMapName() );
			if ( now != key )
			{
				Log.Info( $"[Media] Ambient radios: the map changed while loading the model ({key} to {now ?? "none"}); not placed." );
				return;
			}

			var placed = 0;
			for ( var i = 0; i < spots.Count; i++ )
				if ( Place( spots[i], i, model ) is not null ) placed++;

			Log.Info( $"[Media] {placed} ambient radios placed on {key} (range {AmbientRadios.EffectiveRange:0}, volume {AmbientRadios.DefaultVolume:0.00}, rotation {AmbientRadios.RotateMinutes:0} min)." );
			if ( !MediaStations.Playable.Any() && !_loggedNoStations )
			{
				_loggedNoStations = true;
				Log.Info( AmbientRadios.NoStationsLog );
			}
		}
		catch ( Exception ex )
		{
			Log.Warning( ex, $"[Media] Placing the ambient radios on {key} failed." );
		}
		finally
		{
			_placing = false;
		}
	}

	MediaSpeaker Place( AmbientRadioSpot spot, int index, Model model )
	{
		if ( !MediaRadio.PickModel( model, out var picked, out var placeholder, out var scale ) ) return null;

		// a stored spot is a surface point: settle it onto whatever is there now (a counter, a floor)
		var point = spot.WorldPosition;
		var down = Scene.Trace.Ray( point + Vector3.Up * 16f, point - Vector3.Up * 48f )
			.WithoutTags( "player", AmbientTag )
			.Run();
		if ( down.Hit ) point = down.EndPosition;

		var go = MediaRadio.BuildBody( picked, placeholder, scale, point, Rotation.FromYaw( spot.Yaw ).Forward, $"Ambient radio ({spot.Name ?? spot.Id})", dynamic: false );
		go.Tags.Add( AmbientTag );
		go.Flags |= GameObjectFlags.NotSaved;

		var speaker = go.Components.Create<MediaSpeaker>();
		speaker.Kind = MediaSpeakerKind.Radio;
		speaker.Ambient = true;
		speaker.AmbientId = spot.Id;
		speaker.OwnerSteamId = 0;
		speaker.OwnerName = string.IsNullOrWhiteSpace( spot.Name ) ? null : spot.Name.Trim();
		speaker.Access = MediaAccess.Anyone;
		speaker.Volume = Math.Clamp( spot.Volume ?? AmbientRadios.DefaultVolume, 0f, 1f );

		go.Components.Create<MediaRadio>();

		go.Enabled = true;
		go.NetworkSpawn();

		var running = new Running { Spot = spot, Speaker = speaker, Cursor = index - 1, SinceChange = 0 };
		_radios.Add( running );
		UpdateOwner( running );
		Advance( running, false );

		MediaPolicy.LogChange( null, $"ambient radio {spot.Id} ({go.Id})", $"placed at {go.WorldPosition} ({picked.ResourcePath}, scale {scale:0.##})" );
		return speaker;
	}

	/// <summary>Tag on every ambient radio (traces that place them skip the old copies).</summary>
	public const string AmbientTag = "ambient_radio";

	void RemoveAll()
	{
		foreach ( var r in _radios )
			if ( r.Speaker.IsValid() ) r.Speaker.GameObject.Destroy();
		_radios.Clear();
	}

	// ---- running ----

	void Upkeep()
	{
		_radios.RemoveAll( x => !x.Speaker.IsValid() );
		if ( _radios.Count == 0 ) return;

		if ( _sinceOwners >= OwnerInterval )
		{
			_sinceOwners = 0;
			foreach ( var r in _radios ) UpdateOwner( r );
		}

		var anyStations = MediaStations.Playable.Any();
		foreach ( var r in _radios )
		{
			var speaker = r.Speaker;

			// a player (or staff's stop-all) changed it: their choice holds for a full rotation
			if ( speaker.PlayId != r.OurPlayId )
			{
				r.OurPlayId = speaker.PlayId;
				r.SinceChange = 0;
				r.FailStreak = 0;
				r.LoggedAllFailed = false;
				continue;
			}

			if ( !anyStations ) continue;

			// never played (no stations at map start, added since with /mediatest reload)
			if ( !speaker.On && string.IsNullOrWhiteSpace( speaker.Url ) )
			{
				Advance( r, false );
				continue;
			}

			if ( !speaker.On )
			{
				if ( AmbientRadios.ResumeMinutes > 0f && r.SinceChange > AmbientRadios.ResumeMinutes * 60f ) Advance( r, false );
				continue;
			}

			if ( AmbientRadios.RotateMinutes > 0f && r.SinceChange > AmbientRadios.RotateMinutes * 60f )
				Advance( r, false );
		}
	}

	/// <summary>Host: the next station in this radio's rotation (the same one again when it's the only one and still on).</summary>
	void Advance( Running r, bool afterFailure )
	{
		var stations = AmbientRadios.StationsFor( r.Spot.Stations );
		if ( stations.Count == 0 || !r.Speaker.IsValid() ) return;

		if ( !afterFailure )
		{
			r.FailStreak = 0;
			r.LoggedAllFailed = false;
		}

		r.Cursor = ((r.Cursor + 1) % stations.Count + stations.Count) % stations.Count;
		var station = stations[r.Cursor];

		var speaker = r.Speaker;
		var same = speaker.On && string.Equals( speaker.Url, station.Url, StringComparison.OrdinalIgnoreCase );
		if ( !same || afterFailure ) speaker.AmbientPlay( station );

		r.OurPlayId = speaker.PlayId;
		r.SinceChange = 0;
	}

	void UpdateOwner( Running r )
	{
		var owner = AmbientRadios.PropertyOwner( Scene, r.Speaker.WorldPosition );
		var id = (long)(owner?.SteamId ?? default);
		var name = owner is null ? null : PlayerData.For( owner )?.DisplayName ?? owner.DisplayName;
		if ( r.Speaker.PropertyOwnerSteamId != id )
		{
			r.Speaker.PropertyOwnerSteamId = id;
			r.Speaker.AmbientOpen = false; // a new owner starts with their radio to themselves
		}
		if ( r.Speaker.PropertyOwnerName != name ) r.Speaker.PropertyOwnerName = name;
	}

	/// <summary>Host, from <see cref="MediaSpeaker.ReportAmbientFailure"/>: a listener couldn't play it; try the next station.</summary>
	internal void OnStreamFailed( MediaSpeaker speaker, int playId, Connection by )
	{
		var r = _radios.FirstOrDefault( x => x.Speaker == speaker );
		if ( r is null || r.SinceFailSkip < AmbientRadios.FailSkipSeconds ) return;

		var count = AmbientRadios.StationsFor( r.Spot.Stations ).Count;
		if ( count == 0 ) return;

		r.FailStreak++;
		if ( r.FailStreak > count )
		{
			if ( !r.LoggedAllFailed )
			{
				r.LoggedAllFailed = true;
				Log.Warning( $"[Media] Every ambient station failed for listeners of the radio at {speaker.OwnerName ?? r.Spot.Id}; it tries again at the next rotation. Check the URLs in {MediaStations.DataPath}." );
			}
			return;
		}

		r.SinceFailSkip = 0;
		Log.Info( $"[Media] {by?.DisplayName ?? "A listener"} couldn't play {speaker.Title} <{speaker.Url}> on the ambient radio at {speaker.OwnerName ?? r.Spot.Id} (play #{playId}); next station." );
		Advance( r, true );
	}

	/// <summary>Host: the stations this ambient radio rotates through (null if it isn't one of ours).</summary>
	public List<MediaStation> StationsOf( MediaSpeaker speaker )
	{
		var r = _radios.FirstOrDefault( x => x.Speaker == speaker );
		return r is null ? null : AmbientRadios.StationsFor( r.Spot.Stations );
	}

	// ---- staff (/ambientradio) ----

	public IReadOnlyList<MediaSpeaker> Radios => _radios.Where( x => x.Speaker.IsValid() ).Select( x => x.Speaker ).ToList();

	public string MapKey => _mapKey;

	/// <summary>Host: the nearest ambient radio to a player within <see cref="AmbientRadios.CommandReach"/>.</summary>
	public MediaSpeaker Nearest( Player player ) => _radios
		.Where( x => x.Speaker.IsValid() && x.Speaker.WorldPosition.Distance( player.WorldPosition ) <= AmbientRadios.CommandReach )
		.OrderBy( x => x.Speaker.WorldPosition.Distance( player.WorldPosition ) )
		.Select( x => x.Speaker )
		.FirstOrDefault();

	/// <summary>Host: one line per placement on this map, for /ambientradio list.</summary>
	public List<string> Describe( Player player )
	{
		var lines = new List<string>();
		foreach ( var r in _radios.Where( x => x.Speaker.IsValid() ) )
		{
			var s = r.Speaker;
			var where = s.WorldPosition;
			var distance = player.IsValid() ? $", {where.Distance( player.WorldPosition ) / 39.37f:0} m from you" : "";
			var owner = s.PropertyOwnerSteamId == 0 ? "unowned" : $"owned by {s.PropertyOwnerName}";
			lines.Add( $"{r.Spot.Id} \"{s.OwnerName}\" at ({where.x:0}, {where.y:0}, {where.z:0}) yaw {r.Spot.Yaw:0}{distance}: {s.NowPlaying}, vol {s.Volume * 100:0}%, {owner}, next change in {MinutesLeft( r )}" );
		}
		return lines;
	}

	static string MinutesLeft( Running r )
	{
		var limit = r.Speaker.On ? AmbientRadios.RotateMinutes : AmbientRadios.ResumeMinutes;
		if ( limit <= 0f ) return "never";
		return $"{MathF.Max( 0f, limit - r.SinceChange / 60f ):0} min";
	}

	/// <summary>Host: a new ambient radio where the player looks, saved to the data file for this map. Returns the reply.</summary>
	public string AddHere( Player player, string name )
	{
		if ( !Networking.IsHost || !player.IsValid() ) return "You need to be alive for that.";

		var mapName = LoadedMapName();
		var key = AmbientRadios.MapKey( mapName );
		if ( key is null ) return "No map is loaded.";

		var eyes = player.EyeTransform;
		var trace = Scene.Trace.Ray( eyes.Position, eyes.Position + eyes.Forward * 250f )
			.IgnoreGameObjectHierarchy( player.GameObject )
			.WithoutTags( "player" )
			.Run();

		Vector3 point;
		if ( trace.Hit && trace.Normal.z > 0.7f )
			point = trace.EndPosition;
		else
		{
			// a wall (or nothing): a little back from it, then down onto whatever is below
			var start = trace.Hit ? trace.EndPosition - eyes.Forward.WithZ( 0 ).Normal * 10f : player.WorldPosition + Vector3.Up * 8f;
			var down = Scene.Trace.Ray( start + Vector3.Up * 8f, start - Vector3.Up * 256f )
				.IgnoreGameObjectHierarchy( player.GameObject )
				.WithoutTags( "player" )
				.Run();
			point = down.Hit ? down.EndPosition : player.WorldPosition;
		}

		var toPlayer = (player.WorldPosition - point).WithZ( 0 );
		var yaw = toPlayer.Length < 1f ? eyes.Rotation.Yaw() + 180f : MathF.Atan2( toPlayer.y, toPlayer.x ) * (180f / MathF.PI);

		if ( string.IsNullOrWhiteSpace( name ) )
			name = DoorRules.ForScene( Scene )?.FindArea( point )?.Name ?? "this place";
		name = MediaPolicy.CleanTitle( name ) ?? "this place";

		var spot = new AmbientRadioSpot
		{
			Id = $"staff-{DateTime.UtcNow:yyyyMMdd-HHmmss}",
			Name = name,
			Position = [MathF.Round( point.x, 1 ), MathF.Round( point.y, 1 ), MathF.Round( point.z, 1 )],
			Yaw = MathF.Round( yaw ),
		};

		var file = AmbientRadios.ReadFile( out var readError );
		if ( readError is not null ) return $"Couldn't read {AmbientRadios.DataPath} ({readError}); fix or delete it first, nothing was changed.";

		if ( !file.TryGetValue( key, out var entry ) || entry is null ) file[key] = entry = new AmbientRadioMap();
		entry.Radios ??= new();
		entry.Radios.Add( spot );
		if ( !AmbientRadios.WriteFile( file, out var writeError ) ) return $"Couldn't save {AmbientRadios.DataPath}: {writeError}";

		var speaker = Place( spot, _radios.Count, MediaRadioModel.Loaded );
		return speaker is null
			? $"Saved {spot.Id} to {AmbientRadios.DataPath}, but couldn't place it now (no radio model); it appears at the next map start."
			: $"Ambient radio {spot.Id} \"{name}\" placed at ({point.x:0}, {point.y:0}, {point.z:0}) facing you, saved to {AmbientRadios.DataPath} for {key}.";
	}

	/// <summary>Host: removes the nearest ambient radio and records that in the data file (a default is disabled there).</summary>
	public string RemoveNearest( Player player )
	{
		if ( !Networking.IsHost || !player.IsValid() ) return "You need to be alive for that.";

		var key = _mapKey;
		var speaker = Nearest( player );
		if ( speaker is null || key is null ) return $"No ambient radio within {AmbientRadios.CommandReach / 39.37f:0} m. /ambientradio list shows where they are.";

		var r = _radios.First( x => x.Speaker == speaker );
		var id = r.Spot.Id;

		var file = AmbientRadios.ReadFile( out var readError );
		if ( readError is not null ) return $"Couldn't read {AmbientRadios.DataPath} ({readError}); fix or delete it first, nothing was changed.";

		if ( !file.TryGetValue( key, out var entry ) || entry is null ) file[key] = entry = new AmbientRadioMap();
		entry.Radios ??= new();
		entry.Radios.RemoveAll( x => x is not null && string.Equals( x.Id, id, StringComparison.OrdinalIgnoreCase ) );

		var isDefault = AmbientRadios.IsDefault( LoadedMapName(), id );
		if ( isDefault ) entry.Radios.Add( new AmbientRadioSpot { Id = id, Name = r.Spot.Name, Disabled = true } );
		if ( entry.Radios.Count == 0 && !entry.ReplaceDefaults ) file.Remove( key );

		if ( !AmbientRadios.WriteFile( file, out var writeError ) ) return $"Couldn't save {AmbientRadios.DataPath}: {writeError}";

		_radios.Remove( r );
		MediaPolicy.LogChange( null, $"ambient radio {id} ({speaker.GameObject.Id})", "removed by staff" );
		speaker.GameObject.Destroy();

		return isDefault
			? $"Removed {id} \"{r.Spot.Name}\" (a built-in spot: disabled in {AmbientRadios.DataPath}; delete that entry to bring it back)."
			: $"Removed {id} \"{r.Spot.Name}\" and deleted it from {AmbientRadios.DataPath}.";
	}

	/// <summary>Host: staff skip the nearest ambient radio to its next station.</summary>
	public string Next( Player player )
	{
		var speaker = player.IsValid() ? Nearest( player ) : null;
		var r = speaker is null ? null : _radios.FirstOrDefault( x => x.Speaker == speaker );
		if ( r is null ) return $"No ambient radio within {AmbientRadios.CommandReach / 39.37f:0} m.";
		if ( !MediaStations.Playable.Any() ) return AmbientRadios.NoStationsLog.Replace( "[Media] ", "" );

		var stations = AmbientRadios.StationsFor( r.Spot.Stations );
		r.Cursor = ((r.Cursor % stations.Count) + stations.Count) % stations.Count;
		Advance( r, true );
		return $"The radio at {speaker.OwnerName ?? r.Spot.Id}: {speaker.NowPlaying}.";
	}

	/// <summary>Host: removes every ambient radio and places this map's again from the data file.</summary>
	public string Reload()
	{
		if ( !Networking.IsHost ) return "Not the host.";
		if ( _placing ) return "Already placing them; try again in a few seconds.";

		var name = LoadedMapName();
		var key = AmbientRadios.MapKey( name );
		if ( key is null ) return "No map is loaded.";

		RemoveAll();
		_loggedNoStations = false;
		_mapKey = key;
		_pendingKey = key;
		_ = PlaceAllAsync( key, name );

		var count = AmbientRadios.Enabled ? AmbientRadios.SpotsFor( name ).Count : 0;
		return AmbientRadios.Enabled
			? $"Placing {count} ambient radios on {key} again ({AmbientRadios.DataPath} re-read). {MediaStations.Playable.Count()} stations with a URL."
			: "Ambient radios are off (bongo.media.ambient_enabled 0): removed them all.";
	}
}
