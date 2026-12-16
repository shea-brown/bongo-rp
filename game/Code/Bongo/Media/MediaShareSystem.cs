/// <summary>
/// bongo.game media: screen shares (docs/media-radios-tvs.md, "Built: screen share (spike-ready)"). On the host it
/// runs each share: makes the relay login, waits for the sharer's browser, puts the stream on the TV, and ends the share
/// (time limit, the sharer stopping or leaving, the TV turned off or gone, staff). On each client it opens the share
/// page for the sharer and keeps their own TV muted for them while they share, so whole-screen sound doesn't echo.
/// </summary>
public sealed class MediaShareSystem : GameObjectSystem<MediaShareSystem>
{
	/// <summary>Polls missed in a row (2 s apart) before a live share counts as stopped.</summary>
	const int MissedPollsToEnd = 3;

	const float PollSeconds = 2f;

	public sealed class Session
	{
		public MediaTv Tv;
		public Connection Sharer;
		public long SteamId;
		public string Name;
		public string Path;
		public string LoginId;
		public Uri ViewUrl;
		public RealTimeSince Since;
		public RealTimeSince SinceLive;
		public bool Live;
		public bool Polling;
		public bool Ended;
		public int Missed;
		public int MostReaders;
		public RealTimeSince SincePoll;

		public string Describe() => $"{Name} ({SteamId}) on {Tv?.Describe() ?? "a TV that's gone"}: {(Live ? $"live {SinceLive / 60f:0} min, {MostReaders} watching at most" : $"waiting {Since:0} s")}";
	}

	readonly List<Session> _sessions = new();
	readonly Dictionary<long, RealTimeSince> _lastShare = new();

	/// <summary>Clients: TVs this machine's player shares to: when the link came, and whether this muted it.</summary>
	static readonly Dictionary<Guid, (RealTimeSince Since, bool Muted)> _myShares = new();

	/// <summary>The share's synced state may land after the link does: don't tidy up before this.</summary>
	const float ClientGraceSeconds = 10f;

	/// <summary>Clients: the last share page link per TV, for "Open the share page again".</summary>
	public static readonly Dictionary<Guid, string> LastLinks = new();

	public IReadOnlyList<Session> Sessions => _sessions;

	RealTimeSince _sinceTick;

	public MediaShareSystem( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 42, Tick, "MediaShareSystem.Tick" );
	}

	public override void Dispose()
	{
		if ( Networking.IsHost )
		{
			foreach ( var session in _sessions.ToList() ) End( session, "the scene closed" );
		}

		base.Dispose();
	}

	// ---- host: starting ----

	public async Task StartAsync( MediaTv tv, Connection caller )
	{
		if ( !Networking.IsHost || !tv.IsValid() || caller is null ) return;

		if ( !CanStart( tv, caller, out var reason ) )
		{
			tv.ShareAnswer( caller, false, reason );
			return;
		}

		var name = PlayerData.For( caller )?.DisplayName ?? caller.DisplayName;
		var path = "share-" + Guid.NewGuid().ToString( "N" )[..16];
		var token = Guid.NewGuid().ToString( "N" );

		var session = new Session
		{
			Tv = tv,
			Sharer = caller,
			SteamId = (long)caller.SteamId,
			Name = name,
			Path = path,
			ViewUrl = new Uri( MediaShare.Fill( MediaShare.RtspTemplate, path ) ),
			Since = 0,
		};

		// held from now, so two presses can't both pass the limits while the relay answers
		_sessions.Add( session );
		_lastShare[session.SteamId] = 0;
		tv.ShareState = TvShareState.Waiting;
		tv.SharerName = name;
		tv.SharerSteamId = session.SteamId;
		tv.ShareAnswer( caller, true, "Asking the relay..." );

		try
		{
			session.LoginId = await MediaShare.AddPublisherAsync( path, token );
		}
		catch ( Exception e )
		{
			Log.Warning( $"[Media] screen share: the relay refused a login for {path}: {e.Message}" );
			End( session, "the relay didn't answer" );
			if ( tv.IsValid() ) tv.ShareAnswer( caller, false, "The screen share relay didn't answer. Is it running? (Staff: ops/screenshare/README.md)" );
			return;
		}

		if ( session.Ended || !tv.IsValid() )
		{
			_ = MediaShare.DeletePublisherAsync( session.LoginId );
			return;
		}

		var link = PageLink( session, token, tv );
		MediaPolicy.LogChange( caller, $"{tv.KindName} of {tv.OwnerSteamId} {tv.OwnerName} ({tv.GameObject.Id})", $"screen share started, waiting for the sender ({path})" );
		tv.SendShareLink( caller, link );
		tv.ShareAnswer( caller, true, "Your browser opens the share page: pick a window there. Nothing shows until you do." );
	}

	bool CanStart( MediaTv tv, Connection caller, out string reason )
	{
		reason = MediaShare.ConfigProblem();
		if ( reason is not null ) return false;

		var staff = Staff.IsStaff( caller );
		if ( !MediaShare.MayShare( caller ) ) { reason = "Only staff can share their screen on this server."; return false; }

		var id = (long)caller.SteamId;
		if ( tv.OwnerSteamId != id && !staff ) { reason = $"Only {tv.OwnerName ?? "its owner"} can share a screen to this {tv.KindName}."; return false; }
		if ( tv.IsSharing ) { reason = $"{tv.SharerName ?? "Someone"} is already sharing to this {tv.KindName}."; return false; }
		if ( _sessions.Any( x => x.SteamId == id ) ) { reason = "You're already sharing your screen. Stop that one first."; return false; }

		var max = Math.Max( 0, MediaShare.MaxShares );
		if ( _sessions.Count >= max ) { reason = max == 0 ? "Screen sharing is off on this server." : $"{max} screens are being shared already; try again later."; return false; }

		if ( !staff && _lastShare.TryGetValue( id, out var since ) && since < MediaShare.CooldownSeconds )
		{
			reason = $"Wait {MediaShare.CooldownSeconds - since:0} s before sharing again.";
			return false;
		}

		return true;
	}

	/// <summary>
	/// The share page with everything it needs in the fragment (never sent to whatever hosts the page): where to
	/// publish, the one-time login, what to call the TV, which audio to send, the time limit.
	/// </summary>
	static string PageLink( Session session, string token, MediaTv tv )
	{
		string Part( string key, string value ) => $"{key}={Uri.EscapeDataString( value ?? "" )}";

		var parts = new[]
		{
			Part( "whip", MediaShare.Fill( MediaShare.WhipTemplate, session.Path ) ),
			Part( "user", session.Path ),
			Part( "token", token ),
			Part( "tv", tv.IsMine ? $"your {tv.KindName}" : $"{tv.OwnerName}'s {tv.KindName}" ),
			Part( "name", session.Name ),
			Part( "audio", (MediaShare.Audio ?? "pcmu").Trim().ToLowerInvariant() ),
			Part( "minutes", Math.Max( 1, MediaShare.MaxMinutes ).ToString() ),
		};

		return MediaShare.Fill( MediaShare.PageTemplate, null ) + "#" + string.Join( "&", parts );
	}

	// ---- host: stopping ----

	/// <summary>Host: the panel's Stop sharing (the sharer, the TV's controllers, staff).</summary>
	public bool TryStop( MediaTv tv, Connection caller, out string reason )
	{
		reason = null;
		var session = _sessions.FirstOrDefault( x => x.Tv == tv );
		if ( session is null ) { reason = "Nothing is being shared to this TV."; return false; }

		if ( (long)caller.SteamId != session.SteamId && !tv.CanControl( caller ) )
		{
			reason = $"Only {session.Name} can stop this screen share.";
			return false;
		}

		End( session, (long)caller.SteamId == session.SteamId ? "stopped from the TV panel" : $"stopped by {PlayerData.For( caller )?.DisplayName ?? caller.DisplayName}" );
		return true;
	}

	/// <summary>Host, staff command: ends one player's share.</summary>
	public bool StopFor( long steamId, string why )
	{
		var session = _sessions.FirstOrDefault( x => x.SteamId == steamId );
		if ( session is null ) return false;

		End( session, why );
		return true;
	}

	/// <summary>Host, staff command: ends every share. Returns how many.</summary>
	public int StopAll( string why )
	{
		var all = _sessions.ToList();
		foreach ( var session in all ) End( session, why );
		return all.Count;
	}

	void End( Session session, string why )
	{
		if ( session.Ended ) return;
		session.Ended = true;
		_sessions.Remove( session );
		_lastShare[session.SteamId] = 0;

		var tv = session.Tv;
		if ( tv.IsValid() )
		{
			if ( tv.SharerSteamId == session.SteamId )
			{
				tv.ShareState = TvShareState.None;
				tv.SharerName = null;
				tv.SharerSteamId = 0;
			}

			// only if it still shows this share (the owner may have put something else on, which ended it)
			if ( tv.PlayUrl == session.ViewUrl.ToString() ) tv.ForceOff( $"screen share ended: {why}" );
		}

		var where = tv.IsValid() ? $"{tv.KindName} of {tv.OwnerSteamId} {tv.OwnerName} ({tv.GameObject.Id})" : "a TV that's gone";
		var length = session.Live ? $", live {session.SinceLive / 60f:0.0} min, {session.MostReaders} watching at most" : "";
		MediaPolicy.LogChange( session.Sharer, where, $"screen share ended ({why}){length} ({session.Path})" );

		if ( session.Sharer is not null && Connection.All.Contains( session.Sharer ) )
			RpChatCommands.Reply( session.Sharer, $"Your screen share ended: {why}." );

		_ = MediaShare.DeletePublisherAsync( session.LoginId );
		_ = MediaShare.KickPublisherAsync( session.Path );
	}

	// ---- the tick ----

	void Tick()
	{
		if ( !Application.IsDedicatedServer ) ClientTick();

		if ( !Networking.IsHost || _sessions.Count == 0 ) return;
		if ( _sinceTick < 0.5f ) return;
		_sinceTick = 0;

		foreach ( var session in _sessions.ToList() )
		{
			var tv = session.Tv;
			if ( !tv.IsValid() ) { End( session, "the TV is gone" ); continue; }
			if ( session.Sharer is null || !Connection.All.Contains( session.Sharer ) ) { End( session, "the sharer left" ); continue; }
			if ( !MediaShare.Enabled ) { End( session, "screen sharing was turned off" ); continue; }

			if ( !session.Live && session.Since > MediaShare.StartWindowSeconds )
			{
				End( session, "no window was picked in time" );
				continue;
			}

			if ( session.Live )
			{
				if ( tv.PlayUrl != session.ViewUrl.ToString() ) { End( session, "the TV was turned off or changed" ); continue; }
				if ( session.SinceLive > Math.Max( 1, MediaShare.MaxMinutes ) * 60f ) { End( session, $"the {Math.Max( 1, MediaShare.MaxMinutes )} minute limit" ); continue; }
			}

			if ( !session.Polling && session.LoginId is not null && session.SincePoll > PollSeconds )
			{
				session.Polling = true;
				session.SincePoll = 0;
				_ = PollAsync( session );
			}
		}
	}

	async Task PollAsync( Session session )
	{
		try
		{
			var state = await MediaShare.PathStateAsync( session.Path );
			if ( session.Ended || !session.Tv.IsValid() ) return;

			if ( state is { } known )
			{
				session.MostReaders = Math.Max( session.MostReaders, known.Readers );

				if ( known.Live && !session.Live ) GoLive( session );
				else if ( known.Live ) session.Missed = 0;
				else if ( session.Live ) session.Missed++;
			}
			else if ( session.Live )
			{
				// couldn't ask the relay: a live share keeps going for a few polls
				session.Missed++;
			}

			if ( session.Live && session.Missed >= MissedPollsToEnd )
				End( session, state is null ? "the relay stopped answering" : "sharing stopped in the browser" );
		}
		finally
		{
			session.Polling = false;
		}
	}

	void GoLive( Session session )
	{
		var tv = session.Tv;
		session.Live = true;
		session.SinceLive = 0;
		session.Missed = 0;

		tv.StartShareItem( session.ViewUrl, session.Sharer, session.Name );
		tv.ShareState = TvShareState.Live;

		// the link works once: from now on nobody else can publish there, and a dropped share is started again from the TV
		var login = session.LoginId;
		session.LoginId = "";
		_ = MediaShare.DeletePublisherAsync( login );

		tv.ShareAnswer( session.Sharer, true, "You're live on this TV. Viewers see it a few seconds behind." );
	}

	// ---- clients ----

	/// <summary>The host's share page link reached this client (the sharer): open it, and mute the TV here.</summary>
	public static void OnShareLink( GameObject tvObject, string url )
	{
		if ( !tvObject.IsValid() || string.IsNullOrEmpty( url ) ) return;

		LastLinks[tvObject.Id] = url;
		var muted = MediaSpeaker.LocallyMuted.Add( tvObject.Id ) || (_myShares.TryGetValue( tvObject.Id, out var old ) && old.Muted);
		_myShares[tvObject.Id] = (0f, muted);
		Game.Overlay.OpenUrl( url );
	}

	/// <summary>Unmutes the sharer's TV here once their share is over (if this muted it), and forgets the link.</summary>
	void ClientTick()
	{
		if ( _myShares.Count == 0 ) return;

		foreach ( var (id, share) in _myShares.ToList() )
		{
			if ( share.Since < ClientGraceSeconds ) continue;

			var tv = Scene.Directory.FindByGuid( id )?.GetComponent<MediaTv>();
			if ( tv.IsValid() && tv.IsMyShare ) continue;

			_myShares.Remove( id );
			LastLinks.Remove( id );
			if ( share.Muted ) MediaSpeaker.LocallyMuted.Remove( id );
		}
	}
}
