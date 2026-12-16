using System;
using System.Collections.Generic;

/// <summary>
/// One spelling per map. A map can arrive under its package ident ("emrald.rockford", in the editor), a versioned
/// one ("emrald.rockford#local") or its Workshop item id ("3840731227": the dedicated server's MapInstance and every
/// client's, ClientMapLoader). Code keyed by the ident missed the id, so on the server Rockford's gang turf, food
/// vendors, drug buyers and ambient radios never came up (2026-12-15: "the gangster flags aren't in the
/// dedicated server?", "the npcs"). Normalise every map name through <see cref="Normalize"/> before comparing.
/// </summary>
public static class MapIdents
{
	/// <summary>Workshop item ids of the maps we know, to their package idents.</summary>
	static readonly Dictionary<string, string> WorkshopIds = new( StringComparer.OrdinalIgnoreCase )
	{
		["3840731227"] = "emrald.rockford",
	};

	/// <summary>Lower-case package ident without a "#version", Workshop ids mapped to their ident. Null for none.</summary>
	public static string Normalize( string mapName )
	{
		if ( string.IsNullOrWhiteSpace( mapName ) )
			return null;

		var hash = mapName.IndexOf( '#' );
		if ( hash >= 0 )
			mapName = mapName[..hash];

		mapName = mapName.Trim();
		if ( mapName.StartsWith( "workshop://", StringComparison.OrdinalIgnoreCase ) )
			mapName = mapName["workshop://".Length..];

		return WorkshopIds.TryGetValue( mapName, out var ident ) ? ident : mapName.ToLowerInvariant();
	}

	public static bool IsRockford( string mapName ) => Normalize( mapName )?.Contains( "rockford", StringComparison.Ordinal ) == true;
}
