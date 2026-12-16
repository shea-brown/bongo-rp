using System;
using System.Collections.Generic;
using Sandbox;

/// <summary>
/// Makes window glass visible on maps whose panes use Facepunch's hotspot glass
/// (<c>materials/hotspots/glass_a_hs.vmat</c>). That material is an opaque,
/// single-sided, reflection-driven "dark glass" on the complex shader, and on the
/// 26.12 engine generation it draws as a solid black slab from the front and
/// nothing from the back, so a building looks like it has no windows
/// (docs/investigations/2026-12-01-rpdowntown3t-windows.md; seen on
/// thieves.rpdowntown3t, staging and public builds, 2026-12-01/02).
///
/// After a MapInstance finishes loading, every world mesh compiled from that
/// material (its model name ends in <c>_mt_glass_a_hs.vmdl</c>) gets its material
/// replaced with a translucent glass material. The map bundles Facepunch's
/// <c>materials/glass/glass_a.vmat</c> (glass shader, both sides drawn), so clients
/// that mounted the map can load it. Tested in the editor on both engine builds:
/// from the street the panes become tinted glass with the interior faintly
/// visible, and from inside they draw too.
///
/// Client-side cosmetics only: a dedicated server has no renderer and the edit-mode
/// scene is left alone. The map's own geometry and materials are inside the
/// author's Workshop item, so this is the only place we can touch them. Cheap: one
/// component lookup per frame until the map reports loaded, then one pass over the
/// scene world.
/// </summary>
public sealed class HotspotGlassFix : GameObjectSystem<HotspotGlassFix>
{
	const string MeshSuffix = "_mt_glass_a_hs.vmdl";
	const string GlassMaterial = "materials/glass/glass_a.vmat";

	readonly HashSet<MapInstance> _applied = new();

	public HotspotGlassFix( Scene scene ) : base( scene )
	{
		if ( Application.IsHeadless || Application.IsDedicatedServer || scene.IsEditor )
			return;

		Listen( Stage.StartUpdate, 0, Tick, "HotspotGlassFix" );
	}

	void Tick()
	{
		foreach ( var map in Scene.GetAllComponents<MapInstance>() )
		{
			if ( !map.IsLoaded )
			{
				// A new load (or a map change) starts the pass again.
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
		var glass = Material.Load( GlassMaterial );
		if ( glass is null )
		{
			Log.Warning( $"HotspotGlassFix: {GlassMaterial} not found after loading {map.MapName}; windows stay as the map draws them" );
			return;
		}

		var count = 0;
		foreach ( var obj in Scene.SceneWorld.SceneObjects )
		{
			var name = obj?.Model?.Name;
			if ( name is null || !name.EndsWith( MeshSuffix, StringComparison.OrdinalIgnoreCase ) )
				continue;

			obj.SetMaterialOverride( glass );
			count++;
		}

		if ( count > 0 )
			Log.Info( $"HotspotGlassFix: {count} hotspot-glass meshes on {map.MapName} now use {GlassMaterial}" );
	}
}
