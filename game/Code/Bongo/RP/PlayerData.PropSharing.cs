/// <summary>
/// bongo.game: who this player shares their props with, as the M menu's Property tab shows it. The
/// host's PropSharingSystem owns the state and mirrors it here so the owner's client can draw the
/// toggles. Superuser keeps the real share list but has no public way to read it, so this mirror only
/// knows the shares made through our menu (a "props share" typed in chat isn't seen here).
/// </summary>
public sealed partial class PlayerData
{
	/// <summary>Steam IDs, comma separated, of the players picked one by one in the menu.</summary>
	[Sync( SyncFlags.FromHost )] public string PropShareIds { get; private set; } = "";

	/// <summary>Everyone with the same job may touch this player's props.</summary>
	[Sync( SyncFlags.FromHost )] public bool PropShareJob { get; private set; }

	/// <summary>This player's Steam friends on the server may touch their props.</summary>
	[Sync( SyncFlags.FromHost )] public bool PropShareFriends { get; private set; }

	/// <summary>Everyone in a government job (police, mayor...) may touch this player's props. Off by default.</summary>
	[Sync( SyncFlags.FromHost )] public bool PropShareGovernment { get; private set; }

	/// <summary>Everyone this player shares props with may also drive their cars and use their radios. Off by default.</summary>
	[Sync( SyncFlags.FromHost )] public bool PropShareEntities { get; private set; }

	string _parsedPropShareIds;
	HashSet<long> _propShareSet = new();

	/// <summary>Host: copies PropSharingSystem's state for this owner, writing only what changed.</summary>
	internal void SetPropSharing( string ids, bool job, bool friends, bool government, bool entities )
	{
		if ( !Networking.IsHost ) return;

		ids ??= "";
		if ( PropShareIds != ids ) PropShareIds = ids;
		if ( PropShareJob != job ) PropShareJob = job;
		if ( PropShareFriends != friends ) PropShareFriends = friends;
		if ( PropShareGovernment != government ) PropShareGovernment = government;
		if ( PropShareEntities != entities ) PropShareEntities = entities;
	}

	/// <summary>Whether this player picked <paramref name="steamId"/> by hand in the menu.</summary>
	public bool IsSharingPropsWith( long steamId )
	{
		var ids = PropShareIds ?? "";
		if ( !string.Equals( ids, _parsedPropShareIds, StringComparison.Ordinal ) )
		{
			var set = new HashSet<long>();
			foreach ( var token in ids.Split( ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries ) )
			{
				if ( long.TryParse( token, out var id ) )
					set.Add( id );
			}

			_propShareSet = set;
			_parsedPropShareIds = ids;
		}

		return _propShareSet.Contains( steamId );
	}
}
