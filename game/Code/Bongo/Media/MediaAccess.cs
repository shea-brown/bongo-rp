/// <summary>
/// Who may change a media device (docs/media-radios-tvs.md, "Viewing and control (2026-12-10)"). 2026-12-10:
/// "you as the owner can choose to lock it to where nobody else can change it. But they still can maybe like mute it".
/// Set by the owner (or staff) in the radio and TV panels; staff can always change it; everyone can always mute it
/// for themselves and, on a screen, stop watching. A car radio isn't set this way: its driver controls it.
/// </summary>
public enum MediaAccess
{
	/// <summary>Only the owner (and staff).</summary>
	OnlyMe,

	/// <summary>The owner and the players they share props with in the M menu (<see cref="PropSharingSystem"/>). The default.</summary>
	Shared,

	/// <summary>Anyone near it: close enough to use its panel (or to look at it for /music).</summary>
	Anyone,
}

public static class MediaAccessRules
{
	public static readonly MediaAccess[] Choices = [MediaAccess.OnlyMe, MediaAccess.Shared, MediaAccess.Anyone];

	/// <summary>Host: whether <paramref name="caller"/> may change a device owned by <paramref name="ownerSteamId"/>.</summary>
	public static bool Allows( MediaAccess access, long ownerSteamId, Connection caller )
	{
		if ( caller is null ) return false;
		if ( Staff.IsStaff( caller ) ) return true;
		if ( access == MediaAccess.Anyone ) return true;

		var id = (long)caller.SteamId;
		if ( ownerSteamId == 0 ) return false;
		if ( id == ownerSteamId ) return true;
		return access == MediaAccess.Shared && PropSharingSystem.SharesEntitiesWith( ownerSteamId, id );
	}

	/// <summary>Host: whether <paramref name="caller"/> may change the setting itself: the owner and staff only.</summary>
	public static bool CanSet( long ownerSteamId, Connection caller ) =>
		caller is not null && (Staff.IsStaff( caller ) || (ownerSteamId != 0 && (long)caller.SteamId == ownerSteamId));

	/// <summary>The panel's button labels.</summary>
	public static string Label( MediaAccess access ) => access switch
	{
		MediaAccess.OnlyMe => "Only me",
		MediaAccess.Anyone => "Anyone nearby",
		_ => "Me and people I share with",
	};

	/// <summary>One line for everyone: who may change it. "<paramref name="thing"/>" is "radio", "TV" or "projector".</summary>
	public static string Describe( MediaAccess access, string ownerName, bool mine, string thing )
	{
		var owner = mine ? "you" : ownerName ?? "its owner";
		return access switch
		{
			MediaAccess.OnlyMe => mine ? $"Only you can change this {thing} (and staff)." : $"Only {owner} can change this {thing}.",
			MediaAccess.Anyone => mine ? $"Anyone nearby can change this {thing}." : $"{owner} lets anyone nearby change this {thing}.",
			_ => mine ? $"You and the people you share props with can change this {thing}." : $"Only {owner} and the people they share props with can change this {thing}.",
		};
	}

	/// <summary>A refusal on the host: why this caller can't change it.</summary>
	public static string Refusal( MediaAccess access, string ownerName, string thing ) => access == MediaAccess.OnlyMe
		? $"{ownerName ?? "Its owner"} has locked this {thing}: only they can change it."
		: $"This {thing} belongs to {ownerName ?? "someone else"}. Only they and the people they share props with can change it.";
}
