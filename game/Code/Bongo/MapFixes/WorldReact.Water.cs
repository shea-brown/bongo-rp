using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Sandbox;

/// <summary>
/// The hydrant water's look, tunable live from the console (round three, docs/world-react.md), and a test fountain
/// that needs no car: <c>bongo.water_test</c> puts a local one where you're looking. None of these are saved; the
/// numbers that look right go back into <see cref="HydrantFountain"/>'s defaults. <c>bongo.water_fx</c> (the
/// player's quality setting) is in <see cref="WorldReact"/>.
/// </summary>
public sealed partial class WorldReact
{
	[ConVar( "bongo.water_height", Help = "Hydrant water look: the geyser's height, times the default (about 9 m)." )]
	public static float WaterHeight { get; set; } = 1f;

	[ConVar( "bongo.water_width", Help = "Hydrant water look: the jet's width, times the default." )]
	public static float WaterWidth { get; set; } = 1f;

	[ConVar( "bongo.water_opacity", Help = "Hydrant water look: how solid the jet and the falling sheets are, times the default." )]
	public static float WaterOpacity { get; set; } = 1f;

	[ConVar( "bongo.water_flow", Help = "Hydrant water look: how fast the streaks run along the jet, times the default. Negative turns them round (if the jet's streaks run down)." )]
	public static float WaterFlow { get; set; } = 1f;

	[ConVar( "bongo.water_sheets", Help = "Hydrant water look: falling sheets round the jet, 0 to 8; -1 by quality (6 full, 3 low)." )]
	public static int WaterSheets { get; set; } = -1;

	[ConVar( "bongo.water_lit", Help = "Hydrant water look: 1 the jet and sheets take the scene's lighting (shaded, shiny; dark at night), 0 unlit (flat white, glows at night)." )]
	public static int WaterLit { get; set; } = 1;

	[ConVar( "bongo.water_tube", Help = "Hydrant water look: 0 the jet is a soft ribbon turned to the camera with a round column's thickness painted in, 1 a real cylinder tube." )]
	public static int WaterTube { get; set; } = 0;

	[ConVar( "bongo.water_lean", Help = "Hydrant water look: degrees the geyser leans over as it rises (each hydrant its own way)." )]
	public static float WaterLean { get; set; } = 4f;

	[ConVar( "bongo.water_wet", Help = "Hydrant water look: the wet patch and puddle on the ground, times the default size; 0 none. Applies to patches laid from now on." )]
	public static float WaterWet { get; set; } = 1f;

	[ConVar( "bongo.water_sprites", Help = "Hydrant water look: splashes, drops and mist, times the default rate; 0 for the jet and sheets alone." )]
	public static float WaterSprites { get; set; } = 1f;

	// test fountains: key to the time they stop
	readonly Dictionary<string, float> _testStops = new();
	int _testCount;

	[ConCmd( "bongo.water_test", Help = "Look test: a hydrant fountain on the ground where you're looking (this machine only, no car needed): bongo.water_test [seconds, 40]" )]
	public static void WaterTestCommand( string seconds = null )
	{
		var system = Current;
		var scene = Game.ActiveScene;
		var camera = scene?.Camera;
		if ( system is null || !camera.IsValid() )
		{
			Log.Info( "bongo.water_test: no scene or camera" );
			return;
		}

		var length = 40f;
		if ( !string.IsNullOrWhiteSpace( seconds ) && float.TryParse( seconds, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed ) )
			length = Math.Clamp( parsed, 2f, 600f );

		var from = camera.WorldPosition;
		var tr = scene.Trace.Ray( from, from + camera.WorldRotation.Forward * 3000f ).WithoutTags( "player", "trigger" ).Run();
		if ( !tr.Hit )
		{
			Log.Info( "bongo.water_test: look at the ground within 3,000 units" );
			return;
		}

		var key = $"test:{++system._testCount}";
		system._fountains[key] = new HydrantFountain( scene, tr.HitPosition, burst: true );
		system._testStops[key] = Time.Now + length;
		Log.Info( $"bongo.water_test: {key} at {tr.HitPosition:0} for {length:0} s ({tr.HitPosition.Distance( from ):0} units away; bongo.water_fx {WaterQuality})" );
	}

	[ConCmd( "bongo.water_test_clear", Help = "Look test: remove every bongo.water_test fountain now." )]
	public static void WaterTestClearCommand()
	{
		var system = Current;
		if ( system is null )
			return;

		foreach ( var key in system._fountains.Keys.Where( k => k.StartsWith( "test:" ) ).ToList() )
		{
			system._fountains[key].Destroy();
			system._fountains.Remove( key );
		}

		system._testStops.Clear();
	}

	void UpdateTestFountains()
	{
		if ( _testStops.Count == 0 )
			return;

		foreach ( var key in _testStops.Where( x => Time.Now >= x.Value ).Select( x => x.Key ).ToList() )
		{
			_testStops.Remove( key );
			if ( _fountains.TryGetValue( key, out var fountain ) )
				fountain.Stop();
		}
	}
}
