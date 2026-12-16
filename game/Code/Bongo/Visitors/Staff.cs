using System;
using System.Collections.Generic;
using Sandbox;
using SboxSuperuser;

/// <summary>
/// bongo.game: who counts as staff (the crew, with the full sandbox) and who is a visitor (the RP
/// experience). One check for every visitor gate (docs/visitor-tier.md, VisitorRules, StaffOnlySpawns).
///
/// Staff is a Superuser owner, or a player in a Superuser group whose protection level is at least
/// <see cref="MinLevel"/> (Superuser's defaults: player 0, moderator 10, admin 50). When Superuser can't
/// answer (not running, still starting, or the editor without editor-owners.json) Sandbox's own admin
/// permission decides, which the host always has. Host-authoritative: the host asks Superuser; clients
/// only read the host's answer, mirrored on <see cref="PlayerData.IsStaffMember"/>, for their UI.
///
/// A staff member who turned on "play as visitor" (<see cref="PlayerData.PlayingAsVisitor"/>, /visitor)
/// is treated as a visitor by every gate. <see cref="IsMember"/> ignores that toggle; <see cref="IsStaff"/>
/// doesn't.
/// </summary>
public static class Staff
{
	/// <summary>
	/// Superuser protection level that counts as staff. 50 (admin) by default: the same bar the staff-only
	/// spawns (the Saba) have had since 2026-12-03, and moderators are for moderating, not for the sandbox.
	/// Put the crew in the admin group, or lower this to 10 to give moderators the sandbox too.
	/// </summary>
	[Title( "Staff Level" ), Group( "Gameplay" ), ServerSettings.Section( "Visitors" ), Order( 40 ), Range( 0, 100 ), Step( 1 )]
	[ConVar( "bongo.staff.level", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Superuser group level that counts as staff (moderator 10, admin 50). Everyone below is a visitor: restricted spawn menu, tools and context menu." )]
	public static int MinLevel { get; set; } = 50;

	const float CacheSeconds = 1f;

	static readonly Dictionary<Guid, (bool Member, RealTimeSince Age)> _cache = new();

	/// <summary>
	/// Whether this player is staff, ignoring "play as visitor". Null (the game itself) counts as staff.
	/// Host: asks Superuser (cached for a second). Clients: the host's answer.
	/// </summary>
	public static bool IsMember( Connection connection )
	{
		if ( connection is null )
			return true;

		if ( !Networking.IsHost )
			return PlayerData.For( connection ) is { } data && data.IsStaffMember;

		if ( _cache.TryGetValue( connection.Id, out var cached ) && cached.Age < CacheSeconds )
			return cached.Member;

		var member = Ask( connection );
		if ( _cache.Count > 256 ) _cache.Clear();
		_cache[connection.Id] = (member, 0);
		return member;
	}

	/// <summary>
	/// Whether every visitor gate should let this player through: staff, and not playing as a visitor.
	/// Null (the game itself) counts as staff. Use this for gates; it works on the host and, for the
	/// local player's UI, on clients.
	/// </summary>
	public static bool IsStaff( Connection connection )
	{
		if ( connection is null )
			return true;

		return IsMember( connection ) && !PlaysAsVisitor( connection );
	}

	/// <summary>The opposite of <see cref="IsStaff"/>.</summary>
	public static bool IsVisitor( Connection connection ) => !IsStaff( connection );

	/// <summary>Whether this staff member turned on "play as visitor".</summary>
	public static bool PlaysAsVisitor( Connection connection ) => PlayerData.For( connection ) is { } data && data.PlayingAsVisitor;

	/// <summary>The local player, for UI: what to show and hide. Worked out once a frame, since lists ask per item.</summary>
	public static bool LocalIsStaff
	{
		get
		{
			if ( _localAskedAt != RealTime.Now )
			{
				_localAskedAt = RealTime.Now;
				_localIsStaff = IsStaff( Connection.Local );
			}

			return _localIsStaff;
		}
	}

	static float _localAskedAt = -1f;
	static bool _localIsStaff;

	/// <summary>Host: forget the cached answer, after a change to groups or the level setting.</summary>
	internal static void Forget( Connection connection )
	{
		if ( connection is not null )
			_cache.Remove( connection.Id );
	}

	static bool Ask( Connection connection )
	{
		try
		{
			if ( Superuser.IsOwner( connection ) )
				return true;

			if ( Superuser.TryGetProtectionLevel( connection, out var level ) )
				return level >= MinLevel;
		}
		catch ( Exception e )
		{
			Log.Warning( $"[Staff] Superuser check failed, using Sandbox's admin permission: {e.Message}" );
		}

		// Superuser isn't answering: Sandbox's admin permission, which the host always has
		return Permissions.Has( connection, Permissions.Admin );
	}
}
