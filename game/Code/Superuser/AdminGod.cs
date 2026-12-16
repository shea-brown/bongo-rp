using Sandbox;

/// <summary>
/// Host: god mode given with Superuser's god and ungod (<see cref="BongoPlayerActions"/>). Every hit on a godded
/// player is cancelled in <c>IDamageable.IEvents.OnDamaging</c>, which Player.OnDamage raises before it takes any
/// health, so no Facepunch file is changed. Kept by SteamID for the rest of the server's run, so it survives a
/// respawn or a rejoin; ungod clears it.
///
/// Let through: Superuser's slay (an admin kill always lands) and DownedSystem's own bleed-out and give-up deaths,
/// so a player godded while already down isn't stuck down forever.
/// </summary>
public sealed class AdminGod : GameObjectSystem<AdminGod>, Component.IDamageable.IEvents
{
	static readonly HashSet<long> _godded = new();

	public AdminGod( Scene scene ) : base( scene )
	{
	}

	/// <summary>Host: whether this player is in admin god mode.</summary>
	public static bool Has( Player player ) =>
		player.IsValid() && player.Network.Owner is { } owner && _godded.Contains( (long)owner.SteamId );

	/// <summary>Host: turns admin god mode on or off. False if it was already that way.</summary>
	public static bool Set( Player player, bool god )
	{
		if ( !player.IsValid() || player.Network.Owner is not { } owner )
			return false;

		var changed = god ? _godded.Add( (long)owner.SteamId ) : _godded.Remove( (long)owner.SteamId );
		if ( changed )
			Log.Info( $"[AdminGod] {owner.DisplayName}: god mode {(god ? "on" : "off")}." );
		return changed;
	}

	void Component.IDamageable.IEvents.OnDamaging( Component.IDamageable.DamageEvent e )
	{
		if ( !Networking.IsHost || e.Cancelled || !e.Victim.IsValid() || _godded.Count == 0 )
			return;

		var player = e.Victim.GetComponent<Player>();
		if ( !Has( player ) )
			return;

		var tags = e.DamageInfo?.Tags;
		if ( tags is not null && (tags.Contains( "superuser.slay" ) || tags.Contains( DownedSystem.BleedOutTag ) || tags.Contains( DownedSystem.GiveUpTag )) )
			return;

		e.Cancelled = true;
	}
}
