using Sandbox;
using SboxSuperuser;

/// <summary>
/// Superuser's player actions for bongo.game. The library's default (<see cref="PlayerControllerActions"/>) leaves
/// god mode, health and armor to the game, and answered "This game hasn't told Superuser about god mode" until this
/// was registered (2026-12-15: "superuser godmode doesn't work"). Registered on the host by
/// <see cref="SuperuserSetup"/>.
///
/// God mode here is <see cref="AdminGod"/>, not Sandbox's <c>PlayerData.IsGodMode</c>: Sandbox's switches itself off
/// on the next hit for anyone without the engine's sandbox.godmode permission, which nobody on the dedicated server
/// has, so an admin couldn't god a player (or themselves) through it.
/// </summary>
public sealed class BongoPlayerActions : PlayerControllerActions
{
	public override CommandResult SetGod( string steamId, bool god )
	{
		if ( FindPlayer( steamId ) is not { } player ) return Missing( steamId );
		if ( !AdminGod.Set( player, god ) ) return new CommandResult( CommandStatus.NoChange, god ? "Already in god mode." : "Not in god mode." );
		return Done();
	}

	public override CommandResult SetHealth( string steamId, int health )
	{
		if ( FindPlayer( steamId ) is not { } player ) return Missing( steamId );
		if ( player.IsDowned ) return new CommandResult( CommandStatus.InvalidArguments, "That player is down; revive them first." );
		if ( health < 1 ) return Kill( steamId, false );
		player.Health = health;
		if ( health > player.MaxHealth ) player.MaxHealth = health;
		return Done();
	}

	public override CommandResult SetArmor( string steamId, int armor )
	{
		if ( FindPlayer( steamId ) is not { } player ) return Missing( steamId );
		player.Armour = MathF.Max( 0, armor );
		if ( armor > player.MaxArmour ) player.MaxArmour = armor;
		return Done();
	}

	static Player FindPlayer( string steamId ) =>
		Game.ActiveScene?.GetAll<Player>().FirstOrDefault( p => p.IsValid() && p.Network.Owner is { } owner && owner.SteamId.ToString() == steamId );

	static CommandResult Missing( string steamId ) =>
		new( CommandStatus.NotFound, Connection.All.Any( c => c.IsActive && c.SteamId.ToString() == steamId )
			? "That player has no body right now."
			: "That player is not connected." );
}
