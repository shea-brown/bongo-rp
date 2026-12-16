using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// Turns off map objects that only make sense with a library the map author had
/// and we don't, and map objects that duplicate what our scene already provides.
/// Found on emrald.rockford (docs/research-2026-12-02.md, "Rockford from Emrald"):
///
/// - "Underwater Post Process" is a PostProcessVolume with fog, vignette, colour
///   grading and blur, gated by RedSnail.WaterTool2.UnderwaterDistortion. That
///   component is from a library the engine logs as missing, so nothing scopes the
///   volume to being underwater and the whole city renders blue and foggy.
/// - "Water Network" is the same library's water surface; without it the object
///   is an empty shell.
/// - "2D Skybox (painted)" is the map's own sky, whose material doesn't resolve on
///   this engine and draws as missing-material pink. It is turned off, and if that
///   leaves the scene with no sky at all (on a client the sandbox scene's own sky
///   never arrives, 2026-12-02), an engine day sky is created in its place.
///
/// Any CameraComponent the map ships (emrald.rockford has one at its root, which
/// the scene would otherwise adopt as the main camera and the player's view would
/// stick to it) is turned off too; the game's own camera is not under the map.
///
/// Runs on every peer with a renderer after each MapInstance load, client-side
/// only, matching by the object names the map ships. A map without these objects
/// is left alone. Like HotspotGlassFix: cosmetic, no Facepunch files touched, and
/// the real fix belongs to the map author.
/// </summary>
public sealed class MapObjectFixes : GameObjectSystem<MapObjectFixes>
{
	static readonly string[] DisableByName =
	{
		"Underwater Post Process",
		"Water Network",
		"2D Skybox (painted)",
	};

	const string FallbackSky = "materials/skybox/skybox_day_01.vmat";

	readonly HashSet<MapInstance> _applied = new();

	public MapObjectFixes( Scene scene ) : base( scene )
	{
		if ( Application.IsHeadless || Application.IsDedicatedServer || scene.IsEditor )
			return;

		Listen( Stage.StartUpdate, 0, Tick, "MapObjectFixes" );
	}

	void Tick()
	{
		foreach ( var map in Scene.GetAllComponents<MapInstance>() )
		{
			if ( !map.IsLoaded )
			{
				_applied.Remove( map );
				continue;
			}

			if ( !_applied.Add( map ) )
				continue;

			Apply( map );
		}
	}

	void Apply( MapInstance map )
	{
		var disabled = new List<string>();

		foreach ( var go in map.GameObject.GetAllObjects( true ) )
		{
			if ( go == map.GameObject || !go.Enabled )
				continue;

			if ( Array.IndexOf( DisableByName, go.Name ) < 0 )
				continue;

			go.Enabled = false;
			disabled.Add( go.Name );
		}

		var floating = HideFloatingTrafficLights( map );
		if ( floating > 0 )
			disabled.Add( $"{floating} floating traffic light(s)" );

		var cameras = 0;
		foreach ( var cam in map.GameObject.GetAllObjects( true ).SelectMany( g => g.Components.GetAll<CameraComponent>() ) )
		{
			if ( !cam.Enabled )
				continue;

			cam.Enabled = false;
			cameras++;
		}

		if ( disabled.Count > 0 || cameras > 0 )
			Log.Info( $"MapObjectFixes: on {map.MapName} disabled {string.Join( ", ", disabled )}{( cameras > 0 ? $" and {cameras} map camera(s)" : "" )}" );

		EnsureSky();
	}

	/// <summary>
	/// emrald.rockford hangs 8 of its 16 traffic lights at mast-arm height (z 254) with no arm or pole under
	/// them, at two intersections (2026-12-03: "floating traffic lights"). The arms didn't survive the
	/// conversion, and a pole would stand in the road, so the floating ones are hidden; the corner signals on
	/// poles stay. A light counts as floating when nothing touches it and the ground is far below.
	/// </summary>
	int HideFloatingTrafficLights( MapInstance map )
	{
		var hidden = 0;

		foreach ( var renderer in map.GameObject.GetAllObjects( true ).SelectMany( g => g.Components.GetAll<ModelRenderer>() ).ToList() )
		{
			var name = System.IO.Path.GetFileNameWithoutExtension( renderer.Model?.ResourcePath ?? "" );
			if ( !string.Equals( name, "traffic_light001a", StringComparison.OrdinalIgnoreCase ) || !renderer.GameObject.Enabled )
				continue;

			var bottom = renderer.WorldPosition + Vector3.Up * (renderer.Model.Bounds.Mins.z + 2f);
			var down = Scene.Trace.Ray( bottom, bottom + Vector3.Down * 3000f ).IgnoreGameObjectHierarchy( renderer.GameObject ).Run();
			var gap = down.Hit ? bottom.z - down.HitPosition.z : float.MaxValue;
			if ( gap < 60f )
				continue;

			var touching = Scene.Trace.Sphere( 14f, renderer.WorldPosition, renderer.WorldPosition + Vector3.Up ).IgnoreGameObjectHierarchy( renderer.GameObject ).Run();
			if ( touching.Hit )
				continue;

			renderer.GameObject.Enabled = false;
			hidden++;
		}

		return hidden;
	}

	void EnsureSky()
	{
		if ( Scene.GetAllComponents<SkyBox2D>().Any( s => s.Active ) )
			return;

		var mat = Material.Load( FallbackSky );
		if ( mat is null )
		{
			Log.Warning( $"MapObjectFixes: no sky in the scene and {FallbackSky} not found" );
			return;
		}

		var go = Scene.CreateObject();
		go.Name = "Fallback Sky";
		go.NetworkMode = NetworkMode.Never;
		go.Components.Create<SkyBox2D>().SkyMaterial = mat;
		Log.Info( $"MapObjectFixes: no sky in the scene, added {FallbackSky}" );
	}
}
