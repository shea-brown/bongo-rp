using Sandbox.UI;

public enum MediaSpeakerKind
{
	/// <summary>A radio prop someone bought (<see cref="MediaRadio"/>).</summary>
	Radio,

	/// <summary>A car's radio, put on the car by the host the first time someone uses it (<see cref="CarRadio"/>).</summary>
	Car
}

/// <summary>
/// bongo.game media, first slice (docs/media-radios-tvs.md, "Built: first slice"): what one radio or car radio is
/// playing, and who may change it. The host owns the state and syncs it; every client plays the stream itself, near
/// enough, through <see cref="MediaAudioSystem"/>, so everyone in range hears the same station. Live radio has no
/// timeline (each client joins the stream where it is, a few seconds apart); a file link is seeked to the host's start
/// time once its length is known.
///
/// Who may change it, on the host: a radio's owner picks (<see cref="Access"/>; docs "Viewing and control (2026-12-10)"):
/// only them, them and the players they share props with in the M menu (<see cref="PropSharingSystem"/>, the default),
/// or anyone nearby; staff (<see cref="Staff.IsStaff"/>) always. A car radio: whoever sits in the driver's seat, and staff (open question 6 unanswered; the design's default, driver only). A radio whose owner left
/// goes off; a car radio goes off a minute after the car is empty.
/// </summary>
[Title( "Media Speaker" ), Category( "Bongo" ), Icon( "radio" )]
public sealed partial class MediaSpeaker : Component
{
	/// <summary>Heard to about 30 m (open question 8, the design's default).</summary>
	public const float RadioRange = 1200f;

	/// <summary>A car radio heard from outside the car (open question 8, the design's default).</summary>
	public const float CarOutsideRange = 700f;

	/// <summary>The owner's volume knob starts here: modest, the client's own media volume comes on top.</summary>
	public const float DefaultVolume = 0.5f;

	/// <summary>Seconds a car radio keeps playing with nobody in the car.</summary>
	public const float CarIdleOffSeconds = 60f;

	[Sync( SyncFlags.FromHost )] public MediaSpeakerKind Kind { get; set; }
	[Sync( SyncFlags.FromHost )] public bool On { get; set; }
	[Sync( SyncFlags.FromHost )] public string Url { get; set; }
	[Sync( SyncFlags.FromHost )] public string Title { get; set; }
	[Sync( SyncFlags.FromHost )] public float Volume { get; set; } = DefaultVolume;

	/// <summary>Bumped on every change, so clients restart the stream even when the link is the same.</summary>
	[Sync( SyncFlags.FromHost )] public int PlayId { get; set; }

	/// <summary>Host <see cref="Time.NowDouble"/> when the current link started; file links seek to it.</summary>
	[Sync( SyncFlags.FromHost )] public double StartedAt { get; set; }

	/// <summary>A radio's owner (kept after they leave). 0 on a car radio.</summary>
	[Sync( SyncFlags.FromHost )] public long OwnerSteamId { get; set; }
	[Sync( SyncFlags.FromHost )] public string OwnerName { get; set; }

	/// <summary>Who last changed it (RP name), for the tooltip and /music.</summary>
	[Sync( SyncFlags.FromHost )] public string ChangedBy { get; set; }

	/// <summary>Who put the current station or link on (RP name); a volume change doesn't move it.</summary>
	[Sync( SyncFlags.FromHost )] public string PutOnBy { get; set; }

	/// <summary>A radio owner's setting: who may change it (staff always can). Not used on a car radio.</summary>
	[Sync( SyncFlags.FromHost )] public MediaAccess Access { get; set; } = MediaAccess.Shared;

	RealTimeSince _sinceTick;
	RealTimeSince _sinceOccupied;

	public float Range => Kind == MediaSpeakerKind.Car ? CarOutsideRange : Ambient ? AmbientRadios.EffectiveRange : RadioRange;

	public FourWheelVehicle Vehicle => Kind == MediaSpeakerKind.Car ? GetComponent<FourWheelVehicle>() : null;

	public Player Driver => Vehicle?.Seat?.GetOccupant()?.GetComponent<Player>();

	/// <summary>Where the sound comes from: the radio, or a little above a car's origin (cabin height).</summary>
	public Vector3 SoundPosition => Kind == MediaSpeakerKind.Car ? WorldPosition + WorldRotation.Up * 40f : WorldPosition;

	public bool IsPlaying => On && !string.IsNullOrWhiteSpace( Url );

	public string Describe() => Kind == MediaSpeakerKind.Car ? "the car radio" : Ambient ? $"the radio at {OwnerName ?? "this place"}" : $"{OwnerName ?? "someone"}'s radio";

	public string NowPlaying => IsPlaying ? (string.IsNullOrWhiteSpace( Title ) ? MediaPolicy.LabelFor( Url ) : Title) : "Off";

	// ---- control, host ----

	/// <summary>Host: whether this player may change what it plays.</summary>
	public bool CanControl( Connection caller )
	{
		if ( caller is null ) return false;
		if ( Staff.IsStaff( caller ) ) return true;

		if ( Kind == MediaSpeakerKind.Car )
			return Driver is { } driver && driver.IsValid() && driver.Network.Owner == caller;

		if ( Ambient )
			return AmbientAllows( caller );

		return MediaAccessRules.Allows( Access, OwnerSteamId, caller );
	}

	string RefusalFor( Connection caller ) => Kind == MediaSpeakerKind.Car
		? "Only the driver can change the car radio."
		: Ambient ? AmbientRefusal()
		: MediaAccessRules.Refusal( Access, OwnerName, "radio" );

	/// <summary>Host: the owner's (or staff's) "Who can change it". Not on the change cooldown; logged.</summary>
	public bool TrySetAccess( Connection by, MediaAccess access, out string reason )
	{
		reason = null;
		if ( !Networking.IsHost ) { reason = "Not the host."; return false; }
		if ( Kind == MediaSpeakerKind.Car ) { reason = "The driver always controls the car radio."; return false; }
		if ( Ambient ) { reason = "This place's radio follows the property: its owner (and who they share with) can change it, or anyone while it's unowned."; return false; }
		if ( !MediaAccessRules.Choices.Contains( access ) ) { reason = "Unknown setting."; return false; }
		if ( !MediaAccessRules.CanSet( OwnerSteamId, by ) ) { reason = $"Only {OwnerName ?? "its owner"} can choose who changes this radio."; return false; }

		Access = access;
		MediaPolicy.LogChange( by, Where(), $"who can change it: {access}" );
		return true;
	}

	bool CheckTurn( Connection by, out string reason )
	{
		reason = null;
		if ( !Networking.IsHost ) { reason = "Not the host."; return false; }

		if ( by is not null && !CanControl( by ) )
		{
			reason = RefusalFor( by );
			return false;
		}

		return MediaPolicy.TryTakeTurn( Staff.IsStaff( by ) ? null : by, out reason );
	}

	/// <summary>Host: plays a link (already checked by <see cref="MediaPolicy.CheckLink"/>) or a station's URL.</summary>
	public bool TryPlay( Connection by, string url, string title, out string reason )
	{
		if ( !CheckTurn( by, out reason ) ) return false;
		if ( string.IsNullOrWhiteSpace( url ) ) { reason = "Nothing to play."; return false; }

		Url = url;
		Title = string.IsNullOrWhiteSpace( title ) ? MediaPolicy.LabelFor( url ) : title.Trim();
		On = true;
		StartedAt = Time.NowDouble;
		PlayId++;
		ChangedBy = NameOf( by );
		PutOnBy = ChangedBy;
		MediaPolicy.LogChange( by, Where(), $"{Title} <{Url}>" );
		return true;
	}

	/// <summary>Host: turns it off (it remembers the link for "on").</summary>
	public bool TryStop( Connection by, out string reason )
	{
		if ( !CheckTurn( by, out reason ) ) return false;
		if ( !On ) { reason = "It's already off."; return false; }

		On = false;
		PlayId++;
		ChangedBy = NameOf( by );
		MediaPolicy.LogChange( by, Where(), "off" );
		return true;
	}

	/// <summary>Host: back on with the last link, or the first station.</summary>
	public bool TryResume( Connection by, out string reason )
	{
		if ( IsPlaying ) { reason = "It's already on."; return false; }
		if ( string.IsNullOrWhiteSpace( Url ) )
		{
			var first = (Ambient ? AmbientRadioSystem.Current?.StationsOf( this ) : null)?.FirstOrDefault() ?? MediaStations.Playable.FirstOrDefault();
			if ( first is null ) { reason = NoStationsText; return false; }
			return TryPlay( by, first.Url, first.Title, out reason );
		}

		return TryPlay( by, Url, Title, out reason );
	}

	/// <summary>
	/// Host: the radio's button. Off goes to the first station; a station goes to the next; after the last it goes off.
	/// A pasted link counts as before the first station. With no stations set up, it switches the last link on and off.
	/// </summary>
	public bool TryNext( Connection by, out string reason )
	{
		var playable = MediaStations.Playable.ToList();
		if ( playable.Count == 0 )
		{
			if ( IsPlaying ) return TryStop( by, out reason );
			if ( !string.IsNullOrWhiteSpace( Url ) ) return TryPlay( by, Url, Title, out reason );
			reason = NoStationsText;
			return false;
		}

		var next = IsPlaying ? MediaStations.After( Url ) : playable[0];
		return next is null ? TryStop( by, out reason ) : TryPlay( by, next.Url, next.Title, out reason );
	}

	/// <summary>Host: the owner's volume knob, 0 to 1.</summary>
	public bool TrySetVolume( Connection by, float volume, out string reason )
	{
		if ( !CheckTurn( by, out reason ) ) return false;

		Volume = Math.Clamp( volume, 0f, 1f );
		ChangedBy = NameOf( by );
		MediaPolicy.LogChange( by, Where(), $"volume {Volume:0.00}" );
		return true;
	}

	/// <summary>Host: off, whoever owns it (staff's stop-all, the owner leaving, an empty car).</summary>
	public void ForceOff( string why )
	{
		if ( !Networking.IsHost || !On ) return;

		On = false;
		PlayId++;
		MediaPolicy.LogChange( null, Where(), $"off ({why})" );
	}

	public const string NoStationsText = "No stations are set up yet. Paste a link: /music link <url>.";

	string Where() => Kind == MediaSpeakerKind.Car
		? $"car radio {GameObject.Name} ({GameObject.Id})"
		: Ambient ? $"ambient radio {AmbientId} {OwnerName} ({GameObject.Id})"
		: $"radio of {OwnerSteamId} {OwnerName} ({GameObject.Id})";

	static string NameOf( Connection by ) => by is null ? "staff" : PlayerData.For( by )?.DisplayName ?? by.DisplayName;

	/// <summary>Next station from a client (no longer E, which opens the panel since radio-ui; kept for callers).</summary>
	[Rpc.Host]
	public void RequestNext()
	{
		var caller = Rpc.Caller;
		var player = Player.FindForConnection( caller );
		if ( caller is null || !player.IsValid() || player.WorldPosition.Distance( WorldPosition ) > 300f ) return;

		if ( TryNext( caller, out var reason ) )
			Notices.SendNotice( caller, "radio", Color.Green, IsPlaying ? $"Now playing: {NowPlaying}" : "Radio off.", 2 );
		else if ( !string.IsNullOrEmpty( reason ) )
			Notices.SendNotice( caller, "block", Color.Red, reason, 3 );
	}

	// ---- host upkeep ----

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost ) return;
		if ( _sinceTick < 1f ) return;
		_sinceTick = 0;

		if ( !On ) return;

		if ( Kind == MediaSpeakerKind.Radio )
		{
			// "channels of a player who leaves stop"
			if ( OwnerSteamId != 0 && !Connection.All.Any( x => (long)x.SteamId == OwnerSteamId ) )
				ForceOff( "owner left" );
			return;
		}

		if ( GameObject.GetComponentsInChildren<BaseChair>().Any( x => x.IsValid() && x.IsOccupied ) )
			_sinceOccupied = 0;
		else if ( _sinceOccupied > CarIdleOffSeconds )
			ForceOff( "car empty" );
	}

	// ---- finding them ----

	/// <summary>
	/// Host: the radio a /music command means. The car the player sits in; else the radio they look at (within
	/// 250 units); else their own radio, if one is within range. Null with a reason when there's none.
	/// </summary>
	public static MediaSpeaker FindTarget( Player player, bool createCarRadio, out string reason )
	{
		reason = null;
		if ( !player.IsValid() ) { reason = "You need to be alive for that."; return null; }

		var car = CarRadio.CarOf( player ); // not player.IsSeated: only the local player keeps that up
		if ( car.IsValid() )
		{
			var isDriver = car.Seat?.GetOccupant()?.GetComponent<Player>() == player;
			var carRadio = CarRadio.For( car, createCarRadio && (isDriver || Staff.IsStaff( player.Network.Owner )) );
			if ( carRadio.IsValid() ) return carRadio;
			reason = "The car radio is off. Only the driver can turn it on.";
			return null;
		}

		var eyes = player.EyeTransform;
		var trace = player.Scene.Trace.Ray( eyes.Position, eyes.Position + eyes.Forward * 250f )
			.IgnoreGameObjectHierarchy( player.GameObject )
			.WithoutTags( "player" )
			.Run();

		if ( trace.Hit && trace.GameObject.IsValid() && trace.GameObject.Root.GetComponent<MediaSpeaker>() is { } looked && looked.IsValid() )
			return looked;

		var steamId = (long)(player.Network.Owner?.SteamId ?? default);
		var own = player.Scene.GetAll<MediaSpeaker>()
			.Where( x => x.IsValid() && x.Kind == MediaSpeakerKind.Radio && x.OwnerSteamId == steamId )
			.OrderBy( x => x.WorldPosition.Distance( player.WorldPosition ) )
			.FirstOrDefault();

		if ( own.IsValid() && own.WorldPosition.Distance( player.WorldPosition ) <= own.Range )
			return own;

		reason = "Look at a radio, sit in a car, or stand near your own radio. Buy one in the M menu shop (Media).";
		return null;
	}

	// ---- local mute (client) ----

	/// <summary>Speakers this client muted for itself (/music mute), by object id, until it leaves.</summary>
	public static readonly HashSet<Guid> LocallyMuted = new();

	public bool IsLocallyMuted => LocallyMuted.Contains( GameObject.Id );
}
