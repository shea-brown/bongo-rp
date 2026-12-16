using System;
using System.Collections.Generic;
using Sandbox;
using Sandbox.UI;

/// <summary>
/// Spawn-menu entries only staff may spawn (2026-12-03: police cars are "something that any random person
/// would not be able to spawn"). The host refuses the spawn unless the player is staff (<see cref="Staff.IsStaff"/>:
/// a Superuser owner or a group at bongo.staff.level, admin 50 by default; Sandbox's admin permission, which the host
/// has, while Superuser isn't answering; not while "play as visitor" is on). Entries are matched by the .sent path or
/// the prefab path. Visitors can't spawn vehicles at all (VisitorRules, docs/visitor-tier.md), and their spawn menu
/// doesn't list them; this list is for things staff-only even among entities visitors may spawn.
/// </summary>
public sealed class StaffOnlySpawns : GameObjectSystem<StaffOnlySpawns>, Global.ISpawnEvents
{
	/// <summary>.sent or prefab paths, lower case.</summary>
	public static readonly HashSet<string> Paths = new( StringComparer.OrdinalIgnoreCase )
	{
		"vehicles/saba95/saba95.sent",
		"vehicles/saba95/saba95.prefab",
		"vehicles/murphy97sp/murphy97sp.sent",
		"vehicles/murphy97sp/murphy97sp.prefab",
		"vehicles/lolita91/lolita91.sent",
		"vehicles/lolita91/lolita91.prefab",
		"vehicles/tozzo98/tozzo98.sent",
		"vehicles/tozzo98/tozzo98.prefab",
		"vehicles/shvan92custom/shvan92custom.sent",
		"vehicles/shvan92custom/shvan92custom.prefab",
		"vehicles/lightbody90pickup/lightbody90pickup.sent",
		"vehicles/lightbody90pickup/lightbody90pickup.prefab",
		"vehicles/lightbody90tow/lightbody90tow.sent",
		"vehicles/lightbody90tow/lightbody90tow.prefab",
		"vehicles/slater93/slater93.sent",
		"vehicles/slater93/slater93.prefab",
		"vehicles/duke69/duke69.sent",
		"vehicles/duke69/duke69.prefab",
		"vehicles/kiri94rm/kiri94rm.sent",
		"vehicles/kiri94rm/kiri94rm.prefab",
		"vehicles/jdm99/jdm99.sent",
		"vehicles/jdm99/jdm99.prefab",

		// BIMP's cloud Media Screen: our own TVs (Media/MediaTv.cs, the M menu shop) replace it, with our link checks
		// and opt-in viewing; it also arrives without its code since Facepunch cut code from community packages
		// (docs/media-radios-tvs.md, "Built: TVs"). Matched by the spawn menu's path, the package ident.
		"rexi.bimp_screen",
		// our media players in the spawn menu (Media/MediaSpawnEntity.cs): staff only, like buying them is for players
		"bongo/rp/entities/media_flatscreen.sent",
		"bongo/rp/entities/media_flatscreen.prefab",
		"bongo/rp/entities/media_projector.sent",
		"bongo/rp/entities/media_projector.prefab",
		"bongo/rp/entities/media_retro_tv.sent",
		"bongo/rp/entities/media_retro_tv.prefab",
		"bongo/rp/entities/media_radio.sent",
		"bongo/rp/entities/media_radio.prefab",
	};

	public StaffOnlySpawns( Scene scene ) : base( scene ) { }

	void Global.ISpawnEvents.OnSpawn( Global.ISpawnEvents.SpawnData e )
	{
		if ( !Networking.IsHost || e.Cancelled || e.Spawner is not EntitySpawner spawner )
			return;

		var prefab = spawner.Entity?.Prefab?.ResourcePath;
		if ( !Paths.Contains( spawner.Path ?? "" ) && !Paths.Contains( prefab ?? "" ) )
			return;

		if ( IsStaff( e.Player ) )
			return;

		e.Cancelled = true;
		if ( e.Player is not null )
			Notices.SendNotice( e.Player, "block", Color.Red, "Only staff can spawn that.", 3 );
	}

	/// <summary>Host: staff, the shared check (<see cref="Staff.IsStaff"/>). Null is the game itself.</summary>
	public static bool IsStaff( Connection player ) => Staff.IsStaff( player );
}
