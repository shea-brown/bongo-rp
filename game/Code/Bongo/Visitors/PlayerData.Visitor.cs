/// <summary>
/// bongo.game: the visitor tier on a player (docs/visitor-tier.md). The host writes both flags; clients
/// read them to decide what UI to show. Kept on PlayerData, which the host destroys when the player leaves,
/// so "play as visitor" ends with the connection.
/// </summary>
public sealed partial class PlayerData
{
	/// <summary>
	/// The host's answer to <see cref="Staff.IsMember"/> for this player, refreshed every second by
	/// <see cref="VisitorRules"/>. Only for clients' UI: the host asks Superuser itself.
	/// </summary>
	[Sync( SyncFlags.FromHost )] public bool IsStaffMember { get; internal set; }

	/// <summary>
	/// A staff member testing the game as a visitor: every visitor gate treats them as one
	/// (/visitor in chat, or the toggle in the M menu).
	/// </summary>
	[Sync( SyncFlags.FromHost )] public bool PlayingAsVisitor { get; internal set; }

	/// <summary>Owner: ask the host to turn "play as visitor" on or off. Staff only.</summary>
	[Rpc.Host]
	public void RequestPlayAsVisitor( bool on )
	{
		if ( Rpc.Caller != Network.Owner )
			return;

		VisitorRules.SetPlayingAsVisitor( this, on );
	}
}
