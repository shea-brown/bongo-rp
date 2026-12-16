/// <summary>
/// bongo.game media: a radio that belongs to a place, not a player (docs/media-radios-tvs.md, "Built: ambient radios";
/// <see cref="AmbientRadioSystem"/>). The same radio as a bought one, networked the same way, with no owner: on by
/// default, quiet, heard mainly inside (<see cref="AmbientRadios.Range"/>), rotating through the host's stations.
///
/// Who may change it: staff always; anyone nearby while the property it stands in is unowned (a gas station, the
/// supermarket, an unbought restaurant); once someone owns a door of that area (rockford.rpdoors), only they and the
/// players they share props with (<see cref="PropSharingSystem.SharesEntitiesWith"/>). Its access setting isn't used.
/// </summary>
public sealed partial class MediaSpeaker
{
	/// <summary>A map-placed business radio (<see cref="AmbientRadioSystem"/>). Its <see cref="OwnerName"/> is the place's name.</summary>
	[Sync( SyncFlags.FromHost )] public bool Ambient { get; set; }

	/// <summary>Its placement's id (<see cref="AmbientRadioSpot.Id"/>).</summary>
	[Sync( SyncFlags.FromHost )] public string AmbientId { get; set; }

	/// <summary>Who owns the property it stands in (0 = nobody), kept up by the host every few seconds for the panel.</summary>
	[Sync( SyncFlags.FromHost )] public long PropertyOwnerSteamId { get; set; }

	[Sync( SyncFlags.FromHost )] public string PropertyOwnerName { get; set; }

	/// <summary>
	/// The property's owner has opened this radio to everyone (2026-12-14: "I like for people to be able to have
	/// ownership and maintain control of the radio. But if you want to enable the public to adjust it, you should
	/// definitely be able to choose that option"). Cleared when the property changes hands.
	/// </summary>
	[Sync( SyncFlags.FromHost )] public bool AmbientOpen { get; set; }

	/// <summary>The owner's choice in the panel: open the radio to everyone, or back to them and who they share with.</summary>
	[Rpc.Host]
	public void RequestAmbientOpen( bool open )
	{
		if ( !Ambient || !PanelCaller( out var caller ) ) return;

		var owner = AmbientRadios.PropertyOwner( Scene, WorldPosition );
		var mayChoose = owner is not null && ((long)owner.SteamId == (long)caller.SteamId || Staff.IsStaff( caller ));
		if ( !mayChoose )
		{
			Answer( caller, false, false, "Only this place's owner can choose who changes its radio." );
			return;
		}

		AmbientOpen = open;
		Answer( caller, true, false, open ? "Anyone can change this radio now." : "Only you and the people you share props with can change this radio now." );
	}

	/// <summary>Host: the property rule, checked fresh (doors can be bought or sold between the panel opening and a click).</summary>
	bool AmbientAllows( Connection caller )
	{
		var owner = AmbientRadios.PropertyOwner( Scene, WorldPosition );
		// a place nobody owns (gas stations, unsold shops) keeps its radio locked: staff only (2026-12-14: "the ones
		// in the gas stations should just be locked down")
		if ( owner is null ) return !AmbientRadios.UnownedLocked;
		if ( AmbientOpen ) return true;

		var id = (long)caller.SteamId;
		var ownerId = (long)owner.SteamId;
		return id == ownerId || PropSharingSystem.SharesEntitiesWith( ownerId, id );
	}

	string AmbientRefusal()
	{
		var owner = AmbientRadios.PropertyOwner( Scene, WorldPosition );
		if ( owner is null ) return "This radio belongs to the business. Buy the place to change it.";
		var name = owner is null ? PropertyOwnerName : PlayerData.For( owner )?.DisplayName ?? owner.DisplayName;
		return $"{name ?? "Someone"} owns this place. Only they and the people they share props with can change its radio.";
	}

	/// <summary>Host: the rotation puts a station on (no turn, no cooldown, not a player's change).</summary>
	internal void AmbientPlay( MediaStation station )
	{
		if ( !Networking.IsHost || station is null || !station.HasUrl ) return;

		Url = station.Url;
		Title = station.Title;
		On = true;
		StartedAt = Time.NowDouble;
		PlayId++;
		ChangedBy = null;
		PutOnBy = null;
		MediaPolicy.LogChange( null, Where(), $"{Title} <{Url}> (ambient rotation)" );
	}

	/// <summary>
	/// A listener's machine couldn't play this play id (an error from the engine, a link it refuses). The host moves an
	/// ambient radio to its next station, at most once per play id and <see cref="AmbientRadios.FailSkipSeconds"/>.
	/// </summary>
	[Rpc.Host]
	public void ReportAmbientFailure( int playId )
	{
		var caller = Rpc.Caller;
		if ( !Networking.IsHost || caller is null || !Ambient || playId != PlayId || !On ) return;

		// only someone who could hear it: the stream failing for a listener far away says nothing
		var player = Player.FindForConnection( caller );
		if ( !player.IsValid() || player.WorldPosition.Distance( SoundPosition ) > Range * 1.5f + 200f ) return;

		AmbientRadioSystem.Current?.OnStreamFailed( this, playId, caller );
	}
}
