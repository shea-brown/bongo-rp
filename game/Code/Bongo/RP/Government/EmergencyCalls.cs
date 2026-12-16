using Bongo.UI;
using Sandbox.UI;

/// <summary>
/// bongo.game: 911 calls (docs/jobs-government.md, "/911"). A call has an id, the caller, the text and
/// where the caller stood when they called. Every responder (any Government job, plus jobs with
/// <see cref="JobDefinition.TakesEmergencyCalls"/>: the Medic; one list for both, 2026-12-09) gets
/// a chat line and a world marker. <c>/respond</c> claims a call; it closes when the responder who took
/// it (or, failing that, any responder but the caller) gets within <see cref="ArrivalRadius"/> of it, or
/// <see cref="CallLifetime"/> after it was placed or last claimed.
///
/// Host: the open calls, limits, expiry and arrival on a 0.25 s tick (LawSystem's pattern). Clients:
/// only responders hear about calls, through static RPCs filtered to them; a player who takes a
/// responder job is sent the open calls, and one who leaves it has them cleared.
/// </summary>
public sealed class EmergencyCalls : GameObjectSystem<EmergencyCalls>
{
	public const float ArrivalRadius = 300f;
	public const float CallLifetime = 300f;
	public const float CallerCooldown = 60f;
	public const int MaxOpenCalls = 10;
	public const int MinTextLength = 3;
	public const int MaxTextLength = 120;

	const string MarkerPrefix = "911:";
	const float UnitsToMetres = 0.0254f;

	sealed class Call
	{
		public int Id;
		public Connection Caller;
		public string CallerName;
		public long CallerSteamId;
		public string Text;
		public Vector3 Position;
		public float PlacedAt;
		public float ExpiresAt;
		public PlayerData Responder;
	}

	/// <summary>What a responder's client knows about a call.</summary>
	public sealed record CallInfo( int Id, string CallerName, string Text, Vector3 Position, Guid ResponderId, string ResponderName );

	// host
	readonly List<Call> _calls = new();
	readonly Dictionary<long, float> _lastCallBySteamId = new();
	readonly HashSet<Connection> _responders = new();
	int _nextId = 1;
	RealTimeSince _sinceCheck;

	// every client: the calls this client was sent
	readonly Dictionary<int, CallInfo> _known = new();

	public EmergencyCalls( Scene scene ) : base( scene )
	{
		Listen( Stage.StartUpdate, 12, Tick, "EmergencyCalls.Tick" );
	}

	/// <summary>Police (any Government job) and medics.</summary>
	public static bool IsResponder( PlayerData data )
	{
		return data.IsValid() && (LawSystem.IsPolice( data ) || data.CurrentJob?.TakesEmergencyCalls == true);
	}

	static IEnumerable<PlayerData> Online => PlayerData.All.Where( x => x.IsValid() && x.Network.Owner is not null );

	static IEnumerable<PlayerData> OnlineResponders => Online.Where( IsResponder );

	/// <summary>This client's open calls, for UI.</summary>
	public IReadOnlyCollection<CallInfo> KnownCalls => _known.Values;

	/// <summary>
	/// Host: a player calls 911 from where they stand. Returns false with the reason to show them. A payphone call
	/// (Phone/PhoneSystem.cs) passes <paramref name="callerName"/> ("Payphone 555-0107": responders don't see who) and
	/// the booth's <paramref name="position"/>; the server log still has the caller's Steam ID.
	/// </summary>
	public bool TryPlace( PlayerData caller, string text, out string error, string callerName = null, Vector3? position = null )
	{
		error = null;

		if ( !Networking.IsHost || !caller.IsValid() || caller.Network.Owner is null )
		{
			error = "You can't call 911 right now.";
			return false;
		}

		text = text?.Trim() ?? "";
		if ( text.Length < MinTextLength )
		{
			error = "Usage: /911 <what's happening>";
			return false;
		}

		if ( text.Length > MaxTextLength )
			text = text[..MaxTextLength];

		if ( caller.IsJailed )
		{
			error = "You can't call 911 from jail.";
			return false;
		}

		var player = caller.Player;
		if ( !player.IsValid() )
		{
			error = "You need to be alive to call 911.";
			return false;
		}

		if ( _lastCallBySteamId.TryGetValue( caller.SteamId, out var last ) && Time.Now - last < CallerCooldown )
		{
			error = $"You called 911 recently. Wait {JobManager.FormatCooldown( CallerCooldown - (Time.Now - last) )}.";
			return false;
		}

		if ( _calls.Count >= MaxOpenCalls )
		{
			error = "The 911 line is busy (too many open calls). Try again soon.";
			return false;
		}

		var call = new Call
		{
			Id = _nextId++,
			Caller = caller.Network.Owner,
			CallerName = callerName ?? caller.DisplayName,
			CallerSteamId = caller.SteamId,
			Text = text,
			Position = position ?? player.WorldPosition,
			PlacedAt = Time.Now,
			ExpiresAt = Time.Now + CallLifetime,
		};

		_calls.Add( call );
		_lastCallBySteamId[caller.SteamId] = Time.Now;

		Log.Info( $"[911] #{call.Id} {call.CallerSteamId} {call.CallerName} at {call.Position}: {call.Text}" );

		var responders = OnlineResponders.Where( x => x != caller ).ToList();
		foreach ( var responder in responders )
		{
			var distance = DistanceText( responder, call.Position );
			RpChatCommands.Reply( responder.Network.Owner, $"[911] #{call.Id} {call.CallerName}: {call.Text}{distance}. /respond {call.Id}" );
			Notices.SendNotice( responder.Network.Owner, "phone_in_talk", Color.Orange, $"911 #{call.Id}: {call.CallerName}", 5 );
		}

		SendCall( call );

		var lifetime = JobManager.FormatCooldown( CallLifetime );
		RpChatCommands.Reply( call.Caller, responders.Count == 0
			? $"[911] Call #{call.Id} placed. No police or medics are on duty right now; it stays open for {lifetime}."
			: $"[911] Call #{call.Id} placed. Police and medics have your location." );

		return true;
	}

	/// <summary>
	/// Host: an automatic call with no caller, from a game system (a store alarm during a register robbery,
	/// Crime/CrimeSystem.cs). It goes out like a 911 call: chat line, notice and marker for every responder,
	/// <c>/respond</c> takes it, and it closes on arrival or expiry. Not limited by the caller cooldown; the
	/// crime's own cooldowns limit it. Returns the call id, or 0 if the line is full.
	/// </summary>
	public int PlaceAlarm( string source, string text, Vector3 position )
	{
		if ( !Networking.IsHost || string.IsNullOrWhiteSpace( text ) )
			return 0;

		// an alarm may push out the oldest call rather than be dropped
		if ( _calls.Count >= MaxOpenCalls )
		{
			var oldest = _calls.OrderBy( x => x.PlacedAt ).First();
			Close( oldest, $"#{oldest.Id} expired.", "Your 911 call expired." );
		}

		text = text.Trim();
		if ( text.Length > MaxTextLength )
			text = text[..MaxTextLength];

		var call = new Call
		{
			Id = _nextId++,
			Caller = null,
			CallerName = string.IsNullOrWhiteSpace( source ) ? "Alarm" : source,
			CallerSteamId = 0,
			Text = text,
			Position = position,
			PlacedAt = Time.Now,
			ExpiresAt = Time.Now + CallLifetime,
		};

		_calls.Add( call );
		Log.Info( $"[911] #{call.Id} {call.CallerName} at {call.Position}: {call.Text}" );

		foreach ( var responder in OnlineResponders )
		{
			RpChatCommands.Reply( responder.Network.Owner, $"[911] #{call.Id} {call.CallerName}: {call.Text}{DistanceText( responder, call.Position )}. /respond {call.Id}" );
			Notices.SendNotice( responder.Network.Owner, "notifications_active", Color.Red, $"911 #{call.Id}: {call.CallerName}", 5 );
		}

		SendCall( call );
		return call.Id;
	}

	/// <summary>Host: <paramref name="responder"/> takes call <paramref name="id"/>, or the newest open one when null.</summary>
	public bool TryRespond( PlayerData responder, int? id, out string error )
	{
		error = null;

		if ( !Networking.IsHost || !IsResponder( responder ) )
		{
			error = "Only police and medics can respond to 911 calls.";
			return false;
		}

		if ( _calls.Count == 0 )
		{
			error = "There are no open 911 calls.";
			return false;
		}

		var call = id is null
			? _calls.Where( x => !x.Responder.IsValid() ).OrderByDescending( x => x.PlacedAt ).FirstOrDefault() ?? _calls.OrderByDescending( x => x.PlacedAt ).First()
			: _calls.FirstOrDefault( x => x.Id == id.Value );

		if ( call is null )
		{
			error = $"No open call #{id}. Open: {string.Join( ", ", _calls.Select( x => $"#{x.Id}" ) )}.";
			return false;
		}

		if ( call.Responder == responder )
		{
			error = $"You're already responding to #{call.Id}.";
			return false;
		}

		if ( call.Responder.IsValid() )
		{
			error = $"{call.Responder.DisplayName} is already responding to #{call.Id}.";
			return false;
		}

		call.Responder = responder;
		call.ExpiresAt = Time.Now + CallLifetime;

		Log.Info( $"[911] #{call.Id} taken by {responder.SteamId} {responder.DisplayName}" );

		RpChatCommands.Reply( responder.Network.Owner, $"[911] You're responding to #{call.Id}{DistanceText( responder, call.Position )}. Get within {(int)(ArrivalRadius * UnitsToMetres)} m." );
		foreach ( var other in OnlineResponders.Where( x => x != responder ) )
			RpChatCommands.Reply( other.Network.Owner, $"[911] {responder.DisplayName} is responding to #{call.Id}." );

		if ( IsOnline( call.Caller ) )
		{
			var job = responder.CurrentJob?.Title ?? "responder";
			Notices.SendNotice( call.Caller, "directions_run", Color.Green, $"911 #{call.Id}: a {job} is on the way.", 5 );
		}

		SendCall( call );
		return true;
	}

	/// <summary>Host: the caller withdraws their newest open call.</summary>
	public bool TryCancelOwn( PlayerData caller, out string error )
	{
		error = null;

		var call = _calls.Where( x => x.CallerSteamId == caller.SteamId ).OrderByDescending( x => x.PlacedAt ).FirstOrDefault();
		if ( call is null )
		{
			error = "You have no open 911 call.";
			return false;
		}

		Close( call, $"#{call.Id} was cancelled by the caller.", "You cancelled your 911 call." );
		return true;
	}

	void Tick()
	{
		if ( !Networking.IsHost || _sinceCheck < 0.25f )
			return;

		_sinceCheck = 0;

		SyncResponders();

		foreach ( var call in _calls.ToList() )
		{
			if ( call.Responder is not null && !IsResponder( call.Responder ) )
			{
				// left the server or the job: the call is open again
				var name = call.Responder.IsValid() ? call.Responder.DisplayName : "The responder";
				call.Responder = null;
				foreach ( var other in OnlineResponders )
					RpChatCommands.Reply( other.Network.Owner, $"[911] {name} is no longer on #{call.Id}; it's open again." );
				SendCall( call );
			}

			if ( FindArrival( call ) is { } arrived )
			{
				Close( call, $"#{call.Id} closed: {arrived.DisplayName} is on scene.", "Help has arrived." );
				continue;
			}

			if ( Time.Now >= call.ExpiresAt )
				Close( call, $"#{call.Id} expired.", "Your 911 call expired." );
		}
	}

	/// <summary>
	/// Host: who has reached the call, if anyone: the responder who took it, or else any responder but the
	/// caller (an officer who drives there without typing /respond still closes it).
	/// </summary>
	PlayerData FindArrival( Call call )
	{
		if ( IsNear( call.Responder, call.Position ) )
			return call.Responder;

		return OnlineResponders.FirstOrDefault( x => x.Network.Owner != call.Caller && IsNear( x, call.Position ) );
	}

	static bool IsNear( PlayerData data, Vector3 position )
	{
		var body = data.IsValid() ? data.Player : null;
		return body.IsValid() && body.WorldPosition.Distance( position ) <= ArrivalRadius;
	}

	/// <summary>Host: new responders get every open call; players who stopped being one lose them.</summary>
	void SyncResponders()
	{
		var now = OnlineResponders.Select( x => x.Network.Owner ).ToHashSet();

		foreach ( var gone in _responders.Where( x => !now.Contains( x ) ).ToList() )
		{
			_responders.Remove( gone );
			if ( IsOnline( gone ) )
			{
				using ( Rpc.FilterInclude( gone ) )
					RpcClearCalls();
			}
		}

		foreach ( var added in now.Where( x => !_responders.Contains( x ) ).ToList() )
		{
			_responders.Add( added );
			if ( _calls.Count == 0 )
				continue;

			foreach ( var call in _calls )
				SendCall( call, added );

			RpChatCommands.Reply( added, $"[911] {_calls.Count} open call(s): {string.Join( ", ", _calls.Select( x => $"#{x.Id}" ) )}. /respond to take the newest." );
		}
	}

	void Close( Call call, string responderLine, string callerLine )
	{
		_calls.Remove( call );
		Log.Info( $"[911] {responderLine}" );

		foreach ( var responder in OnlineResponders )
			RpChatCommands.Reply( responder.Network.Owner, $"[911] {responderLine}" );

		if ( IsOnline( call.Caller ) && !string.IsNullOrEmpty( callerLine ) )
			Notices.SendNotice( call.Caller, "phone_in_talk", Color.Cyan, $"911 #{call.Id}: {callerLine}", 4 );

		using ( Rpc.FilterInclude( _responders.Where( IsOnline ) ) )
			RpcRemoveCall( call.Id );
	}

	/// <summary>Host: the call's current state to every responder, or to one.</summary>
	void SendCall( Call call, Connection only = null )
	{
		List<Connection> targets = only is not null ? [only] : _responders.Where( IsOnline ).ToList();
		if ( targets.Count == 0 )
			return;

		var responderId = call.Responder.IsValid() ? call.Responder.Network.Owner?.Id ?? Guid.Empty : Guid.Empty;
		var responderName = call.Responder.IsValid() ? call.Responder.DisplayName : "";

		using ( Rpc.FilterInclude( targets ) )
			RpcSetCall( call.Id, call.CallerName, call.Text, call.Position, responderId, responderName );
	}

	static bool IsOnline( Connection connection ) => connection is not null && PlayerData.For( connection ).IsValid();

	/// <summary>" (42 m)" from the responder's body, or nothing while they're dead.</summary>
	static string DistanceText( PlayerData data, Vector3 position )
	{
		var body = data.Player;
		return body.IsValid() ? $" ({(int)MathF.Round( body.WorldPosition.Distance( position ) * UnitsToMetres )} m)" : "";
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void RpcSetCall( int id, string callerName, string text, Vector3 position, Guid responderId, string responderName )
	{
		Current?.OnCallSet( new CallInfo( id, callerName, text, position, responderId, responderName ) );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void RpcRemoveCall( int id )
	{
		Current?.OnCallRemoved( id );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void RpcClearCalls()
	{
		Current?.OnCallsCleared();
	}

	void OnCallSet( CallInfo call )
	{
		_known[call.Id] = call;

		var mine = call.ResponderId != Guid.Empty && call.ResponderId == Connection.Local?.Id;
		var taken = call.ResponderId != Guid.Empty;
		var detail = taken && !mine ? $"{call.ResponderName} responding" : $"{call.CallerName}: {call.Text}";
		if ( detail.Length > 60 )
			detail = detail[..57] + "...";

		WorldMarkers.Current?.Set( new WorldMarker
		{
			Key = MarkerPrefix + call.Id,
			Position = call.Position + Vector3.Up * 40f,
			Icon = "phone_in_talk",
			Title = mine ? $"911 #{call.Id} (yours)" : $"911 #{call.Id}",
			Detail = detail,
			Color = mine ? new Color( 0.3882f, 0.9020f, 0.7451f ) : new Color( 1f, 0.541f, 0.580f ),
			Dim = taken && !mine,
		} );
	}

	void OnCallRemoved( int id )
	{
		_known.Remove( id );
		WorldMarkers.Current?.Remove( MarkerPrefix + id );
	}

	void OnCallsCleared()
	{
		_known.Clear();
		WorldMarkers.Current?.RemovePrefix( MarkerPrefix );
	}
}
