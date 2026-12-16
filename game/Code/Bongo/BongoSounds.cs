/// <summary>
/// bongo.game: our own sound events whose audio file is dropped in by hand (game/Assets/bongo/sounds/;
/// docs/backlog.md, "Garage door sound"). Each .sound asset is committed with the code that plays it, pointing at a
/// planned file (garage_door_open.vsnd for a garage_door_open.wav, .mp3 or .ogg beside it). Until that file is in the
/// game, <see cref="Get"/> returns null and the caller keeps the sound it had before, so a missing file means the old
/// sound, never silence or an error.
///
/// Callers ask on the peer that plays the sound (each client), not on the host: the dedicated server plays nothing
/// and may not hold the audio at all.
/// </summary>
public static class BongoSounds
{
	/// <summary>A motorised roll-up garage door going up (MapDoors, roll-up models).</summary>
	public const string GarageDoorOpen = "bongo/sounds/garage_door_open.sound";

	/// <summary>A motorised roll-up garage door coming down.</summary>
	public const string GarageDoorClose = "bongo/sounds/garage_door_close.sound";

	/// <summary>A metal fence gate rolling along its track, both ways (MapDoors, exterior_fence001a).</summary>
	public const string GateSlide = "bongo/sounds/gate_slide.sound";

	/// <summary>An elevator's motor hum through a ride (ElevatorController).</summary>
	public const string ElevatorHum = "bongo/sounds/elevator_hum.sound";

	/// <summary>A barrier arm's little motor whirr while it rises or falls (BarrierGate).</summary>
	public const string BarrierMotor = "bongo/sounds/barrier_motor.sound";

	/// <summary>A car alarm's two-tone "whoop whoop" on locking with the fob (RpVehicle).</summary>
	public const string CarLockChirp = "bongo/sounds/car_lock_chirp.sound";

	/// <summary>A car alarm's single chirp on unlocking (RpVehicle).</summary>
	public const string CarUnlockChirp = "bongo/sounds/car_unlock_chirp.sound";

	static readonly Dictionary<string, SoundEvent> _found = new( StringComparer.OrdinalIgnoreCase );
	static readonly HashSet<string> _reported = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>The .sound at this path if it and its audio file are in the game, else null (play the old sound).</summary>
	public static SoundEvent Get( string path )
	{
		if ( string.IsNullOrWhiteSpace( path ) )
			return null;

		if ( _found.TryGetValue( path, out var known ) )
			return known;

		var sound = ResourceLibrary.Get<SoundEvent>( path );
		if ( sound is not null && HasAudio( sound ) )
		{
			_found[path] = sound;
			return sound;
		}

		// once per path, so "I dropped the file in and still hear the old sound" is a log read
		if ( _reported.Add( path ) )
			Log.Info( $"BongoSounds: {path} {( sound is null ? "isn't in the game" : "has no audio file yet" )}, playing the old sound" );

		return null;
	}

	/// <summary>Whether any file the event plays exists, compiled (the editor writes name.vsnd_c beside the source).</summary>
	static bool HasAudio( SoundEvent sound )
	{
		if ( sound.Sounds is null )
			return false;

		foreach ( var file in sound.Sounds )
		{
			if ( file is null )
				continue;

			var path = file.ResourcePath;
			if ( !string.IsNullOrEmpty( path ) && FileSystem.Mounted.FileExists( path.EndsWith( "_c", StringComparison.OrdinalIgnoreCase ) ? path : path + "_c" ) )
				return true;

			if ( file.IsLoaded && file.Duration > 0f )
				return true;
		}

		return false;
	}
}
