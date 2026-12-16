using System.Collections.Generic;
using Sandbox;

/// <summary>
/// Takes the thin dark dotted lines off the top of Rockford's flat "cardboard" tree walls (2026-12-06:
/// "a black line above them", running across the sky over the trees at the map's edge).
///
/// The walls are displacements painted with <c>materials/nature/clifftrees_cardboard01a/02a.vmat</c>. Their
/// colour texture is see-through along the top and solid along the bottom, and it repeats: at a wall's top edge
/// the renderer blends in a little of the bottom row, so the alpha test lets a broken line of near-black pixels
/// through all along the edge, well above the visible tree tops. Clearing the alpha of the texture's bottom few
/// rows (the walls' bottoms are in the ground) leaves nothing solid to blend in. Proven live in the editor: the
/// line is gone and the trees look the same.
///
/// The texture is rebuilt once per process from the map's own (it's inside the author's package, so this is the
/// only place to change it) and put on the loaded material after each map load. Client-side cosmetics only.
///
/// 2026-12-09: the lines were back on far walls (near the pink apartments). Two changes, both proven live
/// together at first: the walls' meshes are switched off and on again one tick after the texture is swapped (with
/// the meshes already built, part of the renderer kept the old texture: hiding and showing them for a frame cleared
/// the lines on its own), and a sixteenth of the rows was cleared. The sixteenth opened a gap under walls standing
/// on open ground, so it's back to 4 rows; check the far walls still have no line.
/// </summary>
public sealed class TreeCardEdgeFix : GameObjectSystem<TreeCardEdgeFix>
{
	static readonly string[] Materials =
	{
		"materials/nature/clifftrees_cardboard01a.vmat",
		"materials/nature/clifftrees_cardboard02a.vmat",
	};

	/// <summary>
	/// Bottom rows of the colour texture made fully see-through. Four: a sixteenth (32 of 512) cleared the walls'
	/// visible bases where they stand on open ground, so they floated over a strip of sky (2026-12-09, at
	/// (-8803,-11069)). The lines were cured by rebuilding the meshes after the swap, not by more rows.
	/// </summary>
	static int ClearRows( int height ) => 4;

	/// <summary>Tree-wall meshes switched off this tick, to switch back on next tick (rebuilds how they draw).</summary>
	readonly List<MeshComponent> _reenable = new();

	static readonly Dictionary<string, Texture> Fixed = new();

	readonly HashSet<MapInstance> _applied = new();

	public TreeCardEdgeFix( Scene scene ) : base( scene )
	{
		if ( Application.IsHeadless || Application.IsDedicatedServer || scene.IsEditor )
			return;

		Listen( Stage.StartUpdate, 0, Tick, "TreeCardEdgeFix" );
	}

	void Tick()
	{
		if ( _reenable.Count > 0 )
		{
			foreach ( var mesh in _reenable )
				if ( mesh.IsValid() ) mesh.Enabled = true;
			_reenable.Clear();
		}

		foreach ( var map in Scene.GetAllComponents<MapInstance>() )
		{
			if ( !map.IsLoaded )
			{
				_applied.Remove( map );
				continue;
			}

			if ( _applied.Add( map ) && Apply( map ) )
				RebuildWalls();
		}
	}

	/// <summary>
	/// Switch every enabled mesh with tree-wall faces off; <see cref="Tick"/> switches them back on next tick.
	/// </summary>
	void RebuildWalls()
	{
		foreach ( var mesh in Scene.GetAllComponents<MeshComponent>() )
		{
			if ( !mesh.Enabled || mesh.Mesh is null ) continue;
			foreach ( var face in mesh.Mesh.FaceHandles )
			{
				var material = mesh.Mesh.GetFaceMaterial( face );
				if ( material is null || System.Array.IndexOf( Materials, material.ResourcePath ) < 0 ) continue;
				mesh.Enabled = false;
				_reenable.Add( mesh );
				break;
			}
		}
	}

	/// <summary>Put the fixed texture on the map's tree-wall materials. True if any were found.</summary>
	static bool Apply( MapInstance map )
	{
		var count = 0;
		foreach ( var path in Materials )
		{
			var material = Material.Load( path );
			// not on this map (a missing material can come back as the engine's error material)
			if ( material is null || !string.Equals( material.ResourcePath, path, System.StringComparison.OrdinalIgnoreCase ) )
				continue;

			if ( !Fixed.TryGetValue( path, out var texture ) || !texture.IsValid() )
			{
				texture = Rebuild( material.GetTexture( "g_tColor" ) );
				if ( texture is null )
					continue;

				Fixed[path] = texture;
			}

			if ( material.GetTexture( "g_tColor" ) != texture )
				material.Set( "g_tColor", texture );

			count++;
		}

		if ( count > 0 )
			Log.Info( $"TreeCardEdgeFix: {count} tree-card materials on {map.MapName} no longer draw a line along their top" );

		return count > 0;
	}

	static Texture Rebuild( Texture source )
	{
		if ( source is null || !source.IsValid() || source.Height <= ClearRows( source.Height ) )
			return null;

		var bitmap = source.GetBitmap( 0 );
		if ( bitmap is null )
			return null;

		for ( var y = bitmap.Height - ClearRows( bitmap.Height ); y < bitmap.Height; y++ )
		for ( var x = 0; x < bitmap.Width; x++ )
			bitmap.SetPixel( x, y, bitmap.GetPixel( x, y ).WithAlpha( 0f ) );

		return bitmap.ToTexture( true );
	}
}
