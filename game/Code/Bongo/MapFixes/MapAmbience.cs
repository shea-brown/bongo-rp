using System;
using System.Linq;
using Sandbox;

/// <summary>
/// Gives a silent map a soundscape, and switches it between outdoors and indoors.
///
/// emrald.rockford ships no sound at all: no SoundscapeTriggers, no sound points
/// (checked live 2026-12-02), where Downtown's compiled map carries sound event
/// points and an outdoor soundscape. Players notice a silent city before they
/// notice anything else about it.
///
/// After a MapInstance loads on a client, if the scene has no SoundscapeTrigger
/// of its own, one is created and fed one of two soundscapes of ours, built from
/// the engine's ambience loops and stings (bongo/rp/sounds/soundscapes/, shipped
/// by the Resources rule for that folder). The trigger's type is Point, which the
/// engine documents as heard from anywhere, so no bounds are needed; scene maps
/// report none.
///
/// Indoors is decided the way the map can't tell us: a trace straight up from the
/// camera. A hit within <see cref="CeilingDistance"/> means a roof overhead. The
/// check runs a few times a second and the soundscape only switches after the
/// answer has held for <see cref="SwitchDelay"/>, so a doorway or an awning
/// doesn't flap it. The engine crossfades the loops on a switch.
///
/// Client-side only; sound is local. Maps with their own soundscapes are left alone.
/// </summary>
public sealed class MapAmbience : GameObjectSystem<MapAmbience>
{
	const string OutsideSoundscape = "bongo/rp/sounds/soundscapes/city_outside.sndscape";
	const string InsideSoundscape = "bongo/rp/sounds/soundscapes/city_inside.sndscape";

	const float CeilingDistance = 700f;
	const float CheckInterval = 0.25f;
	const float SwitchDelay = 0.6f;

	SoundscapeTrigger _trigger;
	Soundscape _outside;
	Soundscape _inside;

	bool _ready;
	bool _gaveUp;
	string _mapKey;
	bool _isInside;
	bool _pendingInside;
	RealTimeSince _sinceCheck;
	RealTimeSince _sincePendingChanged;

	public MapAmbience( Scene scene ) : base( scene )
	{
		if ( Application.IsHeadless || Application.IsDedicatedServer || scene.IsEditor )
			return;

		Listen( Stage.StartUpdate, 0, Tick, "MapAmbience" );
	}

	void Tick()
	{
		// A different map (or the same MapInstance pointed at a new map, as in the
		// editor) starts the decision over: its own soundscapes may differ.
		var map = Scene.GetAllComponents<MapInstance>().FirstOrDefault( m => m.IsLoaded );
		var key = map?.MapName;
		if ( key != _mapKey )
		{
			_mapKey = key;
			_ready = false;
			_gaveUp = false;
			if ( _trigger.IsValid() )
				_trigger.GameObject.Destroy();
			_trigger = null;
		}

		if ( _gaveUp || map is null )
			return;

		if ( !_ready )
		{
			TryStart( map );
			return;
		}

		if ( !_trigger.IsValid() )
		{
			_ready = false;
			return;
		}

		if ( _sinceCheck < CheckInterval )
			return;

		_sinceCheck = 0;
		UpdateInsideOutside();
	}

	void TryStart( MapInstance map )
	{
		if ( Scene.GetAllComponents<SoundscapeTrigger>().Any( t => t.GameObject.Name != "Map Ambience" ) )
		{
			_gaveUp = true;
			return;
		}

		_outside = ResourceLibrary.Get<Soundscape>( OutsideSoundscape );
		_inside = ResourceLibrary.Get<Soundscape>( InsideSoundscape );

		if ( _outside is null )
		{
			Log.Warning( $"MapAmbience: {OutsideSoundscape} not found; {map.MapName} stays silent" );
			_gaveUp = true;
			return;
		}

		var go = Scene.CreateObject();
		go.Name = "Map Ambience";
		go.NetworkMode = NetworkMode.Never;

		_trigger = go.Components.Create<SoundscapeTrigger>( false );
		_trigger.Type = SoundscapeTrigger.TriggerType.Point;
		_trigger.StayActiveOnExit = true;
		_trigger.Enabled = true;

		_isInside = false;
		_pendingInside = false;
		_trigger.Soundscape = _outside;
		_ready = true;

		Log.Info( $"MapAmbience: {map.MapName} had no soundscape, playing {OutsideSoundscape}" + ( _inside is null ? " (no indoor soundscape found)" : "" ) );
	}

	void UpdateInsideOutside()
	{
		if ( _inside is null )
			return;

		var camera = Scene.Camera;
		if ( !camera.IsValid() )
			return;

		var from = camera.WorldPosition;
		var trace = Scene.Trace.Ray( from, from + Vector3.Up * CeilingDistance )
			.WithoutTags( "player", "trigger" )
			.Run();

		var insideNow = trace.Hit;

		if ( insideNow != _pendingInside )
		{
			_pendingInside = insideNow;
			_sincePendingChanged = 0;
			return;
		}

		if ( _pendingInside == _isInside || _sincePendingChanged < SwitchDelay )
			return;

		_isInside = _pendingInside;
		_trigger.Soundscape = _isInside ? _inside : _outside;
	}
}
