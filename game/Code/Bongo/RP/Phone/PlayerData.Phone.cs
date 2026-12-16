using System.Text.Json;

/// <summary>
/// bongo.game phone, a player's side (docs/inventory-and-phone.md, "Built: phone, first slice").
///
/// Host: the number (synced, so anyone's phone could show it; it isn't secret, it's on your contact card) and the
/// contacts (saved in <see cref="RpSaveData.Phone"/>, sent to the owner alone). Every request from the phone UI is a
/// host RPC here that checks the caller owns this PlayerData and hands over to <see cref="PhoneSystem"/>.
///
/// Owner's machine: what the phone shows. Texts and the call list are kept for the session only (our default
/// answer 15), so they live here and nowhere else; the host only relays.
/// </summary>
public sealed partial class PlayerData
{
	/// <summary>"555-0142", given by the host on join and kept for good.</summary>
	[Sync( SyncFlags.FromHost )] public string PhoneNumber { get; private set; }

	// ---- host: the truth ----

	readonly List<PhoneContact> _phoneContacts = new();

	internal bool HasPhoneContact( string number ) => _phoneContacts.Any( x => x.Number == number );

	/// <summary>Host: the number saved under this name (case ignored), or null.</summary>
	internal string PhoneContactNumber( string name ) =>
		_phoneContacts.FirstOrDefault( x => string.Equals( x.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase ) )?.Number;

	/// <summary>Host: add a contact, or rename the one with this number. False when the list is full.</summary>
	internal bool SetPhoneContact( string name, string number )
	{
		if ( !Networking.IsHost ) return false;

		var existing = _phoneContacts.FirstOrDefault( x => x.Number == number );
		if ( existing is not null )
		{
			existing.Name = name;
		}
		else
		{
			if ( _phoneContacts.Count >= PhoneSystem.MaxContacts ) return false;
			_phoneContacts.Add( new PhoneContact { Name = name, Number = number } );
		}

		SaveRoleplayData();
		PushPhoneContacts();
		return true;
	}

	internal void RemovePhoneContact( string number )
	{
		if ( !Networking.IsHost || _phoneContacts.RemoveAll( x => x.Number == number ) == 0 ) return;

		SaveRoleplayData();
		PushPhoneContacts();
	}

	void PushPhoneContacts()
	{
		if ( !Networking.IsHost || Network.Owner is null ) return;
		ReceivePhoneContacts( JsonSerializer.Serialize( _phoneContacts ) );
	}

	/// <summary>Host, from LoadRoleplayData: the saved number if it's still this player's, else a new one; the contacts.</summary>
	void RestorePhoneState( RpSaveData data )
	{
		_phoneContacts.Clear();

		foreach ( var saved in data?.Phone?.Contacts ?? [] )
		{
			var number = PhoneNumbers.Normalize( saved?.Number );
			if ( number is null || string.IsNullOrWhiteSpace( saved.Name ) || _phoneContacts.Any( x => x.Number == number ) ) continue;
			if ( _phoneContacts.Count >= PhoneSystem.MaxContacts ) break;
			_phoneContacts.Add( new PhoneContact { Name = saved.Name.Trim(), Number = number } );
		}

		PhoneNumber = PhoneNumberRegistry.Claim( SteamId, data?.Phone?.Number );
	}

	void WritePhoneState( RpSaveData save )
	{
		save.Phone = new RpPhoneSave
		{
			Number = PhoneNumber,
			Contacts = _phoneContacts.Select( x => x.Copy() ).ToList(),
		};
	}

	// ---- owner -> host ----

	bool FromOwner => Rpc.Caller == Network.Owner;

	[Rpc.Host]
	public void RequestPhoneContacts()
	{
		if ( FromOwner ) PushPhoneContacts();
	}

	[Rpc.Host]
	public void RequestPhoneDial( string number )
	{
		if ( FromOwner ) PhoneSystem.Current?.Dial( this, number );
	}

	[Rpc.Host]
	public void RequestPhoneAnswer()
	{
		if ( FromOwner ) PhoneSystem.Current?.Answer( this );
	}

	[Rpc.Host]
	public void RequestPhoneHangUp()
	{
		if ( FromOwner ) PhoneSystem.Current?.HangUp( this );
	}

	[Rpc.Host]
	public void RequestPhoneLine( string text )
	{
		if ( FromOwner ) PhoneSystem.Current?.SendLine( this, text );
	}

	[Rpc.Host]
	public void RequestPhoneText( string number, string text )
	{
		if ( FromOwner ) PhoneSystem.Current?.SendText( this, number, text );
	}

	[Rpc.Host]
	public void RequestPhoneSaveContact( string name, string number )
	{
		if ( FromOwner ) PhoneSystem.Current?.SaveContact( this, name, number );
	}

	[Rpc.Host]
	public void RequestPhoneDeleteContact( string number )
	{
		if ( FromOwner ) RemovePhoneContact( PhoneNumbers.Normalize( number ) );
	}

	/// <summary>Give your number to the player whose connection this is (the one you look at; the host checks the distance).</summary>
	[Rpc.Host]
	public void RequestPhoneShare( Guid connectionId )
	{
		if ( !FromOwner ) return;
		PhoneSystem.Current?.ShareNumber( this, For( Connection.Find( connectionId ) ) );
	}

	[Rpc.Host]
	public void RequestPhone911( string text )
	{
		if ( FromOwner ) PhoneSystem.Current?.Call911( this, text, -1 );
	}

	[Rpc.Host]
	public void RequestPayphoneDial( int booth, string number )
	{
		if ( FromOwner ) PhoneSystem.Current?.DialFromBooth( this, booth, number );
	}

	[Rpc.Host]
	public void RequestPayphoneAnswer( int booth )
	{
		if ( FromOwner ) PhoneSystem.Current?.AnswerBooth( this, booth );
	}

	[Rpc.Host]
	public void RequestPayphone911( int booth, string text )
	{
		if ( FromOwner ) PhoneSystem.Current?.Call911( this, text, Math.Max( 0, booth ) );
	}

	// ---- owner: what the phone shows ----

	public const int MaxPhoneRecents = 30;
	public const int MaxThreadMessages = 60;

	readonly List<PhoneContact> _ownContacts = new();
	readonly Dictionary<string, PhoneThread> _threads = new();
	readonly List<PhoneRecent> _recents = new();
	readonly List<PhoneMessage> _callLines = new();

	/// <summary>Owner: bumps on every change, so the phone knows to redraw.</summary>
	public int PhoneVersion { get; private set; }

	/// <summary>Owner: true once the host has sent the contacts.</summary>
	public bool HasPhoneContacts { get; private set; }

	public IReadOnlyList<PhoneContact> OwnPhoneContacts => _ownContacts;
	public IEnumerable<PhoneThread> PhoneThreads => _threads.Values.OrderByDescending( x => x.LastAt );
	public IReadOnlyList<PhoneRecent> PhoneRecents => _recents;
	public PhoneThread PhoneThreadWith( string number ) => number is not null && _threads.TryGetValue( number, out var thread ) ? thread : null;
	public int PhoneUnread => _threads.Values.Sum( x => x.Unread );
	public int PhoneMissedCalls { get; private set; }

	public int PhoneCallId { get; private set; }
	public PhoneCallState PhoneCall { get; private set; }
	public string PhoneCallNumber { get; private set; }
	public bool PhoneCallIsPayphone { get; private set; }

	/// <summary>The payphone this player is on the call from (or answered), else -1.</summary>
	public int PhoneCallBooth { get; private set; } = -1;

	public RealTimeSince PhoneCallSince { get; private set; }
	public IReadOnlyList<PhoneMessage> PhoneCallLines => _callLines;

	/// <summary>Why the last call ended ("No answer."), shown for a moment.</summary>
	public string PhoneCallEndedReason { get; private set; }
	public RealTimeSince PhoneCallEndedAgo { get; private set; } = 999f;

	/// <summary>The newest text or missed call, for the toast while the phone is away.</summary>
	public string PhoneToastTitle { get; private set; }
	public string PhoneToastText { get; private set; }
	public RealTimeSince PhoneToastAgo { get; private set; } = 999f;

	/// <summary>Owner: a contact's name, a payphone's label, or the number itself.</summary>
	public string PhoneLabel( string number, bool payphone = false )
	{
		if ( string.IsNullOrEmpty( number ) ) return "Unknown";
		if ( _ownContacts.FirstOrDefault( x => x.Number == number ) is { } contact ) return contact.Name;
		if ( number == PhoneNumbers.TestLine ) return "Test line";
		if ( payphone || PhoneNumbers.IsPayphone( number ) ) return $"Payphone {number}";
		return number;
	}

	public void MarkPhoneThreadRead( string number )
	{
		if ( PhoneThreadWith( number ) is { Unread: > 0 } thread )
		{
			thread.Unread = 0;
			PhoneVersion++;
		}
	}

	public void ClearPhoneMissedCalls()
	{
		if ( PhoneMissedCalls == 0 ) return;
		PhoneMissedCalls = 0;
		PhoneVersion++;
	}

	static string PhoneClock() => DayNight.HasClock ? DayNight.FormatHour( DayNight.Hour ) : "";

	PhoneThread ThreadFor( string number, bool payphone )
	{
		if ( !_threads.TryGetValue( number, out var thread ) )
		{
			thread = new PhoneThread { Number = number, IsPayphone = payphone };
			_threads[number] = thread;
		}

		thread.LastAt = RealTime.Now;
		return thread;
	}

	static void AddCapped( List<PhoneMessage> list, PhoneMessage message, int cap )
	{
		list.Add( message );
		if ( list.Count > cap ) list.RemoveAt( 0 );
	}

	void AddRecent( string number, bool payphone, PhoneRecentKind kind )
	{
		_recents.Insert( 0, new PhoneRecent { Number = number, IsPayphone = payphone, Kind = kind, Clock = PhoneClock() } );
		if ( _recents.Count > MaxPhoneRecents ) _recents.RemoveAt( _recents.Count - 1 );
	}

	void Toast( string title, string text )
	{
		PhoneToastTitle = title;
		PhoneToastText = text;
		PhoneToastAgo = 0;
	}

	[Rpc.Owner( NetFlags.HostOnly | NetFlags.Reliable )]
	void ReceivePhoneContacts( string json )
	{
		List<PhoneContact> contacts;
		try
		{
			contacts = JsonSerializer.Deserialize<List<PhoneContact>>( json );
		}
		catch ( Exception ex )
		{
			Log.Warning( ex, "[Phone] Bad contacts snapshot." );
			return;
		}

		_ownContacts.Clear();
		_ownContacts.AddRange( (contacts ?? new()).Where( x => x is not null ).OrderBy( x => x.Name, StringComparer.OrdinalIgnoreCase ) );
		HasPhoneContacts = true;
		PhoneVersion++;
	}

	[Rpc.Owner( NetFlags.HostOnly | NetFlags.Reliable )]
	internal void ReceiveText( string fromNumber, bool fromPayphone, string text )
	{
		var thread = ThreadFor( fromNumber, fromPayphone );
		AddCapped( thread.Messages, new PhoneMessage { Mine = false, Text = text, Clock = PhoneClock() }, MaxThreadMessages );
		thread.Unread++;
		Toast( PhoneLabel( fromNumber, fromPayphone ), text );
		PhoneVersion++;
		Sound.Play( "sounds/ui/ui.select.sound" );
	}

	[Rpc.Owner( NetFlags.HostOnly | NetFlags.Reliable )]
	internal void ReceiveTextSent( string toNumber, string text )
	{
		var thread = ThreadFor( toNumber, false );
		AddCapped( thread.Messages, new PhoneMessage { Mine = true, Text = text, Clock = PhoneClock() }, MaxThreadMessages );
		PhoneVersion++;
	}

	[Rpc.Owner( NetFlags.HostOnly | NetFlags.Reliable )]
	internal void ReceiveCallState( int id, int state, string number, bool payphone, int myBooth )
	{
		var next = (PhoneCallState)state;
		var newCall = id != PhoneCallId;

		if ( newCall )
		{
			_callLines.Clear();
			PhoneCallEndedReason = null;
			if ( next == PhoneCallState.Dialling ) AddRecent( number, payphone, PhoneRecentKind.Outgoing );
		}

		if ( next == PhoneCallState.Active && PhoneCall == PhoneCallState.Ringing )
			AddRecent( number, payphone, PhoneRecentKind.Incoming );

		// a payphone you pick up was never ringing on your own phone
		if ( next == PhoneCallState.Active && newCall && myBooth >= 0 )
			AddRecent( number, payphone, PhoneRecentKind.Incoming );

		if ( next == PhoneCallState.Active && PhoneCall != PhoneCallState.Active )
			PhoneCallSince = 0;

		PhoneCallId = id;
		PhoneCall = next;
		PhoneCallNumber = number;
		PhoneCallIsPayphone = payphone;
		PhoneCallBooth = myBooth;
		PhoneVersion++;
	}

	[Rpc.Owner( NetFlags.HostOnly | NetFlags.Reliable )]
	internal void ReceiveCallLine( int id, bool mine, string text )
	{
		if ( id != PhoneCallId ) return;

		AddCapped( _callLines, new PhoneMessage { Mine = mine, Text = text, Clock = PhoneClock() }, MaxThreadMessages );
		if ( !mine ) Sound.Play( "sounds/ui/ui.hover.sound" );
		PhoneVersion++;
	}

	[Rpc.Owner( NetFlags.HostOnly | NetFlags.Reliable )]
	internal void ReceiveCallEnded( int id, string reason )
	{
		if ( id != PhoneCallId ) return;

		if ( PhoneCall == PhoneCallState.Ringing )
		{
			AddRecent( PhoneCallNumber, PhoneCallIsPayphone, PhoneRecentKind.Missed );
			PhoneMissedCalls++;
			Toast( "Missed call", PhoneLabel( PhoneCallNumber, PhoneCallIsPayphone ) );
		}

		PhoneCall = PhoneCallState.None;
		PhoneCallBooth = -1;
		PhoneCallEndedReason = string.IsNullOrEmpty( reason ) ? "Call ended." : reason;
		PhoneCallEndedAgo = 0;
		PhoneVersion++;
	}
}
