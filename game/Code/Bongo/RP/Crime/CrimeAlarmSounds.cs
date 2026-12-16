using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// bongo.game: rings a store alarm bell at every register being robbed, on each client (2026-12-13: the robbery
/// says "the alarm is ringing" and there was no alarm). Reads the synced <see cref="CrimeState.Robberies"/>, so late
/// joiners hear it too; a hold-up at gunpoint rings only once its alarm has gone off (the robbery rework, 2026-12-14:
/// <see cref="CrimeState.Robbery.Alarm"/>). A register's key is its rounded position (<see cref="CrimeSystem.RegisterKey"/>). The bell is
/// a 2 s loop (tools/audio/make_store_alarm.py), restarted when it ends, stopped when the robbery ends.
/// </summary>
public sealed class CrimeAlarmSounds : GameObjectSystem<CrimeAlarmSounds>
{
	const string AlarmSound = "bongo/sounds/store_alarm.sound";

	readonly Dictionary<string, SoundHandle> _ringing = new();
	RealTimeSince _sinceCheck;

	public CrimeAlarmSounds( Scene scene ) : base( scene )
	{
		if ( Application.IsDedicatedServer || scene.IsEditor ) return;
		Listen( Stage.FinishUpdate, 20, Tick, "CrimeAlarmSounds" );
	}

	void Tick()
	{
		if ( _sinceCheck < 0.2f ) return;
		_sinceCheck = 0;

		var state = CrimeState.Current;
		var active = state.IsValid() ? state.AllRobberies().Where( x => x.Alarm ).Select( x => x.Key ).ToHashSet() : new HashSet<string>();

		foreach ( var key in _ringing.Keys.ToList() )
		{
			if ( active.Contains( key ) ) continue;
			if ( _ringing[key].IsValid() ) _ringing[key].Stop( 0.3f );
			_ringing.Remove( key );
		}

		foreach ( var key in active )
		{
			if ( _ringing.TryGetValue( key, out var handle ) && handle.IsValid() && handle.IsPlaying ) continue;
			if ( !TryPosition( key, out var position ) ) continue;
			_ringing[key] = Sound.Play( AlarmSound, position );
		}
	}

	/// <summary>"reg:x,y,z" back to a position.</summary>
	static bool TryPosition( string key, out Vector3 position )
	{
		position = default;
		if ( key is null || !key.StartsWith( "reg:" ) ) return false;
		var parts = key[4..].Split( ',' );
		if ( parts.Length != 3 || !int.TryParse( parts[0], out var x ) || !int.TryParse( parts[1], out var y ) || !int.TryParse( parts[2], out var z ) )
			return false;
		position = new Vector3( x, y, z );
		return true;
	}
}
