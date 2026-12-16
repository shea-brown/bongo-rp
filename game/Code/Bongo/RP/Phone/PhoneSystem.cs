using System.IO;
using Sandbox.UI;

/// <summary>
/// bongo.game phone, first slice (docs/inventory-and-phone.md, "Built: phone, first slice"). Every player has a
/// number (<see cref="PhoneNumberRegistry"/>, kept in their file) and a phone they can't lose (default answer 11).
/// Texts between numbers, calls (ring, answer, typed lines: there's no voice on calls yet), 911 from the phone, and
/// the map's payphones.
///
/// Host: who is calling whom, ringing (<see cref="RingSeconds"/>), ending calls when someone dies, is jailed, leaves
/// or walks off from a payphone, relaying texts and typed lines, and the admins' test line
/// (<see cref="PhoneNumbers.TestLine"/>, see /phonetest) that answers and echoes so one player can test alone.
/// The owner's machine keeps its own texts and call list for the session (<see cref="PlayerData"/>, Phone partial).
///
/// Every peer: finds the payphones (model phone_booth; Rockford has 14) the way <see cref="BankSystem"/> finds ATMs,
/// numbers them 555-0101 upwards in an order every peer agrees on, and adds a local <see cref="Payphone"/> to each.
/// A knocked-over booth (<see cref="WorldReact"/> disables it) doesn't work until it stands again. A ringing booth
/// rings in the world on every client.
/// </summary>
public sealed class PhoneSystem : GameObjectSystem<PhoneSystem>
{
	public const string BoothModel = "phone_booth";

	/// <summary>A call rings this long before it's a missed call.</summary>
	public const float RingSeconds = 20f;

	/// <summary>A payphone call costs this, from cash, when it connects. 911 is free (our default answer 13: $5).</summary>
	public const int PayphoneCost = 5;

	/// <summary>How far from a booth (player origin to booth origin) it can be used; walking further hangs up.</summary>
	public const float PayphoneReach = 200f;

	/// <summary>"Share my number" reaches this far.</summary>
	public const float ShareReach = 300f;

	public const int MaxTextLength = 200;
	public const int MaxContacts = 100;
	public const int MaxContactNameLength = 24;

	/// <summary>Seconds between texts or typed lines from one player.</summary>
	const float TextInterval = 0.4f;

	const float ScanInterval = 5f;
	const string RingFile = "sounds/ui/ui.select.1.vsnd";

	sealed class Party
	{
		/// <summary>Who holds this end: the phone's owner, or whoever stands at the booth (null while a booth rings).</summary>
		public PlayerData Player;

		/// <summary>Set when this end is a payphone.</summary>
		public Payphone Booth;

		/// <summary>The number the other end sees.</summary>
		public string Number;

		/// <summary>The admins' test line.</summary>
		public bool Fake;

		public bool IsPayphone => Booth is not null;
	}

	sealed class Call
	{
		public int Id;
		public Party Caller;
		public Party Callee;
		public bool Connected;
		public RealTimeSince SinceStart;
		public RealTimeSince SinceConnected;
		public bool Greeted;

		public Party Other( Party party ) => party == Caller ? Callee : Caller;
	}

	sealed class Echo
	{
		public PlayerData To;
		public string FromNumber;
		public int CallId;
		public string Text;
		public float Due;
	}

	// every peer
	readonly List<Payphone> _payphones = new();
	readonly HashSet<int> _ringingBooths = new();
	int _lastBoothCount = -1;
	int _emptyScans;
	bool _boothsBuilt;
	RealTimeSince _sinceScan = ScanInterval;
	RealTimeSince _sinceRing;
	static SoundEvent _ringSound;

	// host
	readonly List<Call> _calls = new();
	readonly List<Echo> _echoes = new();
	readonly Dictionary<long, RealTimeSince> _sinceText = new();
	int _nextCallId = 1;
	RealTimeSince _sinceTick;

	public PhoneSystem( Scene scene ) : base( scene )
	{
		if ( scene.IsEditor )
			return;

		Listen( Stage.StartUpdate, 14, Tick, "PhoneSystem" );
	}

	/// <summary>The payphones on this peer, in number order.</summary>
	public IReadOnlyList<Payphone> Payphones => _payphones;

	public Payphone PayphoneAt( int index ) => index >= 0 && index < _payphones.Count ? _payphones[index] : null;

	/// <summary>Every client: is this booth ringing (someone called its number)?</summary>
	public bool IsRinging( Payphone booth ) => booth.IsValid() && _ringingBooths.Contains( booth.Index );

	void Tick()
	{
		// a map without payphones (flatgrass): look much less often, it's a walk over every object
		if ( _sinceScan >= (_emptyScans > 3 ? ScanInterval * 8f : ScanInterval) )
		{
			_sinceScan = 0;
			ScanBooths();
		}

		if ( Networking.IsHost && _sinceTick >= 0.25f )
		{
			_sinceTick = 0;
			HostTick();
		}

		if ( !Application.IsDedicatedServer )
			RingBooths();
	}

	// ---------------------------------------------------------------------------------------------
	// Payphones (every peer)

	static string ModelKey( Model model )
	{
		var path = model?.ResourcePath;
		if ( string.IsNullOrEmpty( path ) ) path = model?.Name;
		if ( string.IsNullOrEmpty( path ) ) return null;

		var name = Path.GetFileNameWithoutExtension( path );
		if ( name.EndsWith( "_c", StringComparison.OrdinalIgnoreCase ) ) name = name[..^2];
		return name;
	}

	void ScanBooths()
	{
		if ( _boothsBuilt )
		{
			// the map went away (map change, play restart): start over
			if ( _payphones.All( x => x.IsValid() ) )
				return;

			_payphones.Clear();
			_ringingBooths.Clear();
			_boothsBuilt = false;
			_lastBoothCount = -1;
		}

		var maps = Scene.GetAllComponents<MapInstance>().ToList();
		if ( maps.Count > 0 && !maps.Any( m => m.IsValid() && m.IsLoaded ) )
			return;

		var found = new List<GameObject>();

		// disabled objects too: a booth knocked over by a car is hidden while it's down (WorldReact)
		foreach ( var go in Scene.GetAllObjects( false ) )
		{
			if ( !go.IsValid() || go.Root is not { } root || root.Tags.Has( WorldReact.KnockedTag ) )
				continue;

			var renderer = go.Components.Get<ModelRenderer>( FindMode.EverythingInSelf );
			if ( renderer is null || go.Components.Get<Rigidbody>( FindMode.EverythingInSelf ) is not null )
				continue;

			if ( !string.Equals( ModelKey( renderer.Model ), BoothModel, StringComparison.OrdinalIgnoreCase ) )
				continue;

			// map props only: a booth spawned from the spawn menu isn't a payphone
			if ( !MapProps.IsMapObject( go ) )
				continue;

			found.Add( go );
		}

		_emptyScans = found.Count == 0 ? _emptyScans + 1 : 0;

		// wait until the map's props have stopped arriving, so every peer numbers the same set
		var settled = found.Count > 0 && found.Count == _lastBoothCount;
		_lastBoothCount = found.Count;
		if ( !settled )
			return;

		// the same order on every peer, whatever order the scene handed them over in
		var ordered = found
			.OrderBy( x => MathF.Round( x.WorldPosition.x / 16f ) )
			.ThenBy( x => MathF.Round( x.WorldPosition.y / 16f ) )
			.ThenBy( x => MathF.Round( x.WorldPosition.z / 16f ) )
			.ToList();

		for ( var i = 0; i < ordered.Count && i < PhoneNumbers.FirstPlayerNumber - PhoneNumbers.PayphoneBase - 1; i++ )
		{
			var go = ordered[i];
			var booth = go.Components.Get<Payphone>( FindMode.EverythingInSelf ) ?? go.Components.Create<Payphone>();
			booth.Index = i;
			booth.Number = PhoneNumbers.Format( PhoneNumbers.PayphoneBase + 1 + i );
			_payphones.Add( booth );
		}

		_boothsBuilt = true;
		Log.Info( $"[Phone] {_payphones.Count} payphones, {_payphones.FirstOrDefault()?.Number} to {_payphones.LastOrDefault()?.Number}." );
	}

	/// <summary>Every client: a ringing booth rings where it stands, two blips every 2.5 s.</summary>
	void RingBooths()
	{
		if ( _ringingBooths.Count == 0 || _sinceRing < 2.5f )
			return;

		_sinceRing = 0;
		var sound = RingSound();
		if ( sound is null ) return;

		foreach ( var index in _ringingBooths )
		{
			var booth = PayphoneAt( index );
			if ( !booth.IsValid() || !booth.Active ) continue;

			var at = booth.WorldPosition + Vector3.Up * 60f;
			Sound.Play( sound, at );
			_ = PlayLaterAsync( sound, at, 0.35f );
		}
	}

	static async Task PlayLaterAsync( SoundEvent sound, Vector3 at, float seconds )
	{
		await GameTask.DelaySeconds( seconds );
		Sound.Play( sound, at );
	}

	/// <summary>No ring sound ships with the game: Sandbox's UI blip, made into a 3D sound and pitched up.</summary>
	static SoundEvent RingSound()
	{
		if ( _ringSound is not null ) return _ringSound;

		var file = SoundFile.Load( RingFile );
		if ( file is null ) return null;

		_ringSound = new SoundEvent
		{
			Sounds = new List<SoundFile> { file },
			UI = false,
			Volume = 1f,
			Pitch = 1.6f,
			DistanceAttenuation = true,
			Distance = 1500f,
			OcclusionEnabled = true,
		};
		return _ringSound;
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	static void RpcBoothRinging( int index, bool ringing )
	{
		var system = Current;
		if ( system is null ) return;

		if ( ringing ) system._ringingBooths.Add( index );
		else system._ringingBooths.Remove( index );
	}

	// ---------------------------------------------------------------------------------------------
	// Host: who can use a phone

	static IEnumerable<PlayerData> Online => PlayerData.All.Where( x => x.IsValid() && x.Network.Owner is not null );

	static void Tell( PlayerData data, string text, bool error = true )
	{
		if ( Networking.IsHost && !string.IsNullOrEmpty( text ) && data.IsValid() && data.Network.Owner is not null )
			Notices.SendNotice( data.Network.Owner, error ? "phone_disabled" : "phone_iphone", error ? Color.Red : Color.White, text, 4 );
	}

	static bool IsAlive( PlayerData data ) => data.IsValid() && data.Player is { } body && body.IsValid() && body.Health > 0;

	static bool IsAdmin( PlayerData data ) => data.IsValid() && data.Network.Owner is not null && Permissions.Has( data.Network.Owner, Permissions.Admin );

	/// <summary>Host: can this player use their own phone at all (jail takes it away while you're inside).</summary>
	bool CanUsePhone( PlayerData data, out string error )
	{
		error = null;
		if ( !data.IsValid() ) { error = "No signal."; return false; }
		if ( data.IsJailed ) { error = "No phones in jail."; return false; }
		if ( string.IsNullOrEmpty( data.PhoneNumber ) ) { error = "Your phone has no number yet. Try again in a moment."; return false; }
		return true;
	}

	bool IsNearBooth( PlayerData data, Payphone booth ) =>
		booth.IsValid() && booth.Active && data.Player is { } body && body.IsValid()
		&& body.WorldPosition.Distance( booth.WorldPosition ) <= PayphoneReach;

	Call CallOf( PlayerData data ) => data.IsValid() ? _calls.FirstOrDefault( x => x.Caller.Player == data || x.Callee.Player == data ) : null;

	Call CallOfBooth( Payphone booth ) => booth.IsValid() ? _calls.FirstOrDefault( x => x.Caller.Booth == booth || x.Callee.Booth == booth ) : null;

	PlayerData FindByNumber( string number ) => number is null ? null : Online.FirstOrDefault( x => x.PhoneNumber == number );

	Payphone FindBooth( string number ) => _payphones.FirstOrDefault( x => x.IsValid() && x.Number == number );

	public bool IsInCall( PlayerData data ) => CallOf( data ) is not null;

	// ---------------------------------------------------------------------------------------------
	// Host: calls

	/// <summary>Host: <paramref name="from"/> dials <paramref name="number"/> on their own phone.</summary>
	public void Dial( PlayerData from, string number )
	{
		if ( !Networking.IsHost ) return;
		if ( !CanUsePhone( from, out var error ) ) { Tell( from, error ); return; }
		if ( !IsAlive( from ) ) { Tell( from, "You can't make calls right now." ); return; }

		StartCall( from, new Party { Player = from, Number = from.PhoneNumber }, number );
	}

	/// <summary>Host: <paramref name="from"/> dials from the payphone <paramref name="boothIndex"/>. Works from jail too.</summary>
	public void DialFromBooth( PlayerData from, int boothIndex, string number )
	{
		if ( !Networking.IsHost || !from.IsValid() ) return;

		var booth = PayphoneAt( boothIndex );
		if ( !IsNearBooth( from, booth ) ) { Tell( from, "Stand at the payphone to use it." ); return; }
		if ( CallOfBooth( booth ) is not null ) { Tell( from, "This payphone is in use." ); return; }

		var normalized = PhoneNumbers.Normalize( number );
		if ( normalized != PhoneNumbers.Emergency && !from.CanAfford( PayphoneCost ) )
		{
			Tell( from, $"A call costs {MoneyFormatter.Format( PayphoneCost )} in cash." );
			return;
		}

		StartCall( from, new Party { Player = from, Booth = booth, Number = booth.Number }, number );
	}

	void StartCall( PlayerData from, Party caller, string number )
	{
		var normalized = PhoneNumbers.Normalize( number );
		if ( normalized is null ) { Tell( from, "That isn't a phone number. Numbers look like 555-0142." ); return; }
		if ( normalized == PhoneNumbers.Emergency ) { Tell( from, "For 911, use the 911 app (or the payphone's 911 key)." ); return; }
		if ( normalized == caller.Number || (normalized == from.PhoneNumber && !caller.IsPayphone) ) { Tell( from, "You can't call yourself." ); return; }
		if ( CallOf( from ) is not null ) { Tell( from, "You're already on a call." ); return; }

		Party callee;
		if ( normalized == PhoneNumbers.TestLine && IsAdmin( from ) )
		{
			callee = new Party { Number = PhoneNumbers.TestLine, Fake = true };
		}
		else if ( FindBooth( normalized ) is { } booth )
		{
			if ( !booth.Active ) { Tell( from, $"{normalized} is out of order." ); return; }
			if ( booth == caller.Booth ) { Tell( from, "You can't call the payphone you're at." ); return; }
			if ( CallOfBooth( booth ) is not null ) { Tell( from, $"{normalized} is busy." ); return; }
			callee = new Party { Booth = booth, Number = booth.Number };
		}
		else if ( FindByNumber( normalized ) is { } target )
		{
			if ( target == from ) { Tell( from, "You can't call yourself." ); return; }
			if ( target.IsJailed || !IsAlive( target ) ) { Tell( from, $"{normalized} is switched off." ); return; }
			if ( CallOf( target ) is not null ) { Tell( from, $"{normalized} is busy." ); return; }
			callee = new Party { Player = target, Number = target.PhoneNumber };
		}
		else
		{
			Tell( from, PhoneNumberRegistry.OwnerOf( normalized ) != 0 ? $"{normalized} is switched off." : $"{normalized} isn't in service." );
			return;
		}

		var call = new Call { Id = _nextCallId++, Caller = caller, Callee = callee, SinceStart = 0 };
		_calls.Add( call );

		Log.Info( $"[Phone] call #{call.Id} {from.SteamId} {caller.Number} -> {callee.Number}" );

		SendState( call, caller, PhoneCallState.Dialling );
		if ( callee.Player.IsValid() ) SendState( call, callee, PhoneCallState.Ringing );
		if ( callee.IsPayphone ) RpcBoothRinging( callee.Booth.Index, true );
	}

	/// <summary>Host: the call ringing <paramref name="who"/>'s own phone is answered.</summary>
	public void Answer( PlayerData who )
	{
		if ( !Networking.IsHost || !who.IsValid() ) return;

		var call = _calls.FirstOrDefault( x => !x.Connected && x.Callee.Player == who && !x.Callee.IsPayphone );
		if ( call is null ) return;

		Connect( call );
	}

	/// <summary>Host: <paramref name="who"/> picks up the ringing payphone <paramref name="boothIndex"/>.</summary>
	public void AnswerBooth( PlayerData who, int boothIndex )
	{
		if ( !Networking.IsHost || !who.IsValid() ) return;

		var booth = PayphoneAt( boothIndex );
		if ( !IsNearBooth( who, booth ) ) { Tell( who, "Stand at the payphone to answer it." ); return; }
		if ( CallOf( who ) is not null ) { Tell( who, "You're already on a call." ); return; }

		var call = _calls.FirstOrDefault( x => !x.Connected && x.Callee.Booth == booth && !x.Callee.Player.IsValid() );
		if ( call is null ) { Tell( who, "It stopped ringing." ); return; }

		call.Callee.Player = who;
		RpcBoothRinging( booth.Index, false );
		Connect( call );
	}

	void Connect( Call call )
	{
		// a payphone caller pays when the other end picks up
		if ( call.Caller.IsPayphone && call.Caller.Player.IsValid() && !call.Caller.Player.TryTakeMoney( PayphoneCost ) )
		{
			End( call, "You're out of change.", "The line went dead." );
			return;
		}

		call.Connected = true;
		call.SinceConnected = 0;
		SendState( call, call.Caller, PhoneCallState.Active );
		SendState( call, call.Callee, PhoneCallState.Active );
	}

	/// <summary>Host: <paramref name="who"/> hangs up, declines, or stops dialling.</summary>
	public void HangUp( PlayerData who )
	{
		if ( !Networking.IsHost ) return;

		var call = CallOf( who );
		if ( call is null ) return;

		var mine = call.Caller.Player == who ? call.Caller : call.Callee;
		var otherReason = call.Connected ? "They hung up." : mine == call.Callee ? "They didn't pick up." : null;
		if ( mine == call.Caller ) End( call, null, otherReason );
		else End( call, otherReason, null );
	}

	/// <summary>Host: a typed line on the call <paramref name="who"/> is on.</summary>
	public void SendLine( PlayerData who, string text )
	{
		if ( !Networking.IsHost || !who.IsValid() ) return;

		var call = CallOf( who );
		if ( call is null || !call.Connected ) return;
		if ( !TryCleanText( who, text, out var clean ) ) return;

		var mine = call.Caller.Player == who ? call.Caller : call.Callee;
		var other = call.Other( mine );

		who.ReceiveCallLine( call.Id, true, clean );
		if ( other.Player.IsValid() )
			other.Player.ReceiveCallLine( call.Id, false, clean );
		else if ( other.Fake )
			_echoes.Add( new Echo { To = who, CallId = call.Id, Text = $"(test line) I hear you: \"{clean}\"", Due = Time.Now + 1f } );
	}

	/// <summary>Host: end a call; each reason goes to that end's player (null for none).</summary>
	void End( Call call, string callerReason, string calleeReason )
	{
		if ( !_calls.Remove( call ) ) return;

		if ( call.Callee.IsPayphone && !call.Connected )
			RpcBoothRinging( call.Callee.Booth.Index, false );

		Log.Info( $"[Phone] call #{call.Id} ended after {(call.Connected ? (int)call.SinceConnected : 0)} s" );

		if ( call.Caller.Player.IsValid() ) call.Caller.Player.ReceiveCallEnded( call.Id, callerReason ?? "" );
		if ( call.Callee.Player.IsValid() ) call.Callee.Player.ReceiveCallEnded( call.Id, calleeReason ?? "" );
	}

	void SendState( Call call, Party to, PhoneCallState state )
	{
		if ( !to.Player.IsValid() || to.Player.Network.Owner is null ) return;

		var other = call.Other( to );
		to.Player.ReceiveCallState( call.Id, (int)state, other.Number, other.IsPayphone, to.IsPayphone ? to.Booth.Index : -1 );
	}

	void HostTick()
	{
		foreach ( var call in _calls.ToList() )
		{
			if ( !call.Connected )
			{
				// the test line picks up after two seconds
				if ( call.Callee.Fake && call.SinceStart > 2f ) { Connect( call ); continue; }

				if ( call.SinceStart > RingSeconds ) { End( call, "No answer.", "" ); continue; }
			}
			else if ( !call.Greeted && call.SinceConnected > 0.5f )
			{
				call.Greeted = true;
				var fake = call.Caller.Fake ? call.Caller : call.Callee.Fake ? call.Callee : null;
				var real = fake is null ? null : call.Other( fake );
				if ( real?.Player.IsValid() == true )
					real.Player.ReceiveCallLine( call.Id, false, "(test line) Hello, this is the test line. Type something and I'll say it back." );
			}

			if ( DropReason( call, call.Caller ) is { } callerDrop ) { End( call, callerDrop, "The line went dead." ); continue; }
			if ( DropReason( call, call.Callee ) is { } calleeDrop ) { End( call, "The line went dead.", calleeDrop ); continue; }
		}

		for ( var i = _echoes.Count - 1; i >= 0; i-- )
		{
			var echo = _echoes[i];
			if ( Time.Now < echo.Due ) continue;
			_echoes.RemoveAt( i );

			if ( !echo.To.IsValid() ) continue;
			if ( echo.CallId > 0 )
			{
				if ( _calls.Any( x => x.Id == echo.CallId && x.Connected ) )
					echo.To.ReceiveCallLine( echo.CallId, false, echo.Text );
			}
			else
			{
				echo.To.ReceiveText( echo.FromNumber, false, echo.Text );
			}
		}
	}

	/// <summary>Why this end can't stay on the call, or null. Says it to that end's own player.</summary>
	string DropReason( Call call, Party party )
	{
		if ( party.Fake ) return null;

		if ( party.IsPayphone )
		{
			// a ringing booth nobody has picked up yet only needs to be standing
			if ( !party.Player.IsValid() ) return party.Booth.IsValid() && party.Booth.Active ? null : "";
			if ( party.Player.Network.Owner is null ) return "";
			return IsNearBooth( party.Player, party.Booth ) ? null : "You walked away from the payphone.";
		}

		if ( !party.Player.IsValid() || party.Player.Network.Owner is null ) return "";
		if ( party.Player.IsJailed ) return "Your phone was taken.";
		if ( !IsAlive( party.Player ) ) return "Call dropped.";
		return null;
	}

	// ---------------------------------------------------------------------------------------------
	// Host: texts, contacts, sharing, 911

	bool TryCleanText( PlayerData from, string text, out string clean )
	{
		clean = CitySystem.CleanText( text, MaxTextLength );
		if ( string.IsNullOrEmpty( clean ) ) return false;

		if ( _sinceText.TryGetValue( from.SteamId, out var since ) && since < TextInterval )
		{
			Tell( from, "Slow down." );
			return false;
		}

		_sinceText[from.SteamId] = 0;
		return true;
	}

	/// <summary>Host: a text from <paramref name="from"/>'s phone to <paramref name="number"/>.</summary>
	public void SendText( PlayerData from, string number, string text )
	{
		if ( !Networking.IsHost ) return;
		if ( !CanUsePhone( from, out var error ) ) { Tell( from, error ); return; }

		var to = PhoneNumbers.Normalize( number );
		if ( to is null ) { Tell( from, "That isn't a phone number. Numbers look like 555-0142." ); return; }
		if ( to == PhoneNumbers.Emergency ) { Tell( from, "You can't text 911. Use the 911 app." ); return; }
		if ( to == from.PhoneNumber ) { Tell( from, "You can't text yourself." ); return; }
		if ( PhoneNumbers.IsPayphone( to ) ) { Tell( from, "Payphones can't take texts." ); return; }

		var isTest = to == PhoneNumbers.TestLine && IsAdmin( from );
		var target = isTest ? null : FindByNumber( to );
		if ( !isTest && !target.IsValid() )
		{
			Tell( from, PhoneNumberRegistry.OwnerOf( to ) != 0 ? $"Not delivered: {to} is switched off." : $"Not delivered: {to} isn't in service." );
			return;
		}

		if ( !TryCleanText( from, text, out var clean ) ) return;

		from.ReceiveTextSent( to, clean );

		if ( isTest )
		{
			_echoes.Add( new Echo { To = from, FromNumber = PhoneNumbers.TestLine, Text = $"(test line) Got it: \"{clean}\"", Due = Time.Now + 1.5f } );
			return;
		}

		Log.Info( $"[Phone] text {from.SteamId} {from.PhoneNumber} -> {target.SteamId} {to}: {clean}" );
		target.ReceiveText( from.PhoneNumber, false, clean );
	}

	/// <summary>Host, for /phonetest: a text to <paramref name="to"/> from a number nobody holds.</summary>
	public void TestText( PlayerData to, string fromNumber, string text )
	{
		if ( !Networking.IsHost || !to.IsValid() ) return;
		to.ReceiveText( fromNumber, PhoneNumbers.IsPayphone( fromNumber ), CitySystem.CleanText( text, MaxTextLength ) );
	}

	/// <summary>Host, for /phonetest: the test line calls <paramref name="to"/>'s phone.</summary>
	public bool TestCall( PlayerData to, out string error )
	{
		error = null;
		if ( !Networking.IsHost || !to.IsValid() ) return false;
		if ( CallOf( to ) is not null ) { error = "You're already on a call."; return false; }
		if ( !CanUsePhone( to, out error ) ) return false;

		var call = new Call
		{
			Id = _nextCallId++,
			Caller = new Party { Number = PhoneNumbers.TestLine, Fake = true },
			Callee = new Party { Player = to, Number = to.PhoneNumber },
			SinceStart = 0,
		};
		_calls.Add( call );
		SendState( call, call.Callee, PhoneCallState.Ringing );
		return true;
	}

	/// <summary>Host, for /phonetest: the test line rings payphone <paramref name="boothIndex"/>.</summary>
	public bool TestRingBooth( int boothIndex, out string error )
	{
		error = null;
		var booth = PayphoneAt( boothIndex );
		if ( !booth.IsValid() ) { error = _payphones.Count == 0 ? "This map has no payphones." : $"Pick a payphone from 1 to {_payphones.Count}."; return false; }
		if ( CallOfBooth( booth ) is not null ) { error = "That payphone is busy."; return false; }

		var call = new Call
		{
			Id = _nextCallId++,
			Caller = new Party { Number = PhoneNumbers.TestLine, Fake = true },
			Callee = new Party { Booth = booth, Number = booth.Number },
			SinceStart = 0,
		};
		_calls.Add( call );
		RpcBoothRinging( booth.Index, true );
		return true;
	}

	/// <summary>Host: add or rename a contact.</summary>
	public void SaveContact( PlayerData owner, string name, string number )
	{
		if ( !Networking.IsHost || !owner.IsValid() ) return;

		var clean = PhoneNumbers.Normalize( number );
		if ( clean is null || clean == PhoneNumbers.Emergency ) { Tell( owner, "That isn't a phone number. Numbers look like 555-0142." ); return; }

		name = CitySystem.CleanText( name, MaxContactNameLength );
		if ( string.IsNullOrEmpty( name ) ) { Tell( owner, "Give the contact a name." ); return; }

		if ( !owner.SetPhoneContact( name, clean ) )
			Tell( owner, $"Your contacts are full ({MaxContacts})." );
	}

	/// <summary>Host: <paramref name="from"/> gives their number to the player they're looking at, who gets it as a contact.</summary>
	public void ShareNumber( PlayerData from, PlayerData target )
	{
		if ( !Networking.IsHost ) return;
		if ( !CanUsePhone( from, out var error ) ) { Tell( from, error ); return; }
		if ( !target.IsValid() || target == from || target.Network.Owner is null ) { Tell( from, "Look at a player to share your number." ); return; }

		var a = from.Player;
		var b = target.Player;
		if ( !a.IsValid() || !b.IsValid() || a.WorldPosition.Distance( b.WorldPosition ) > ShareReach ) { Tell( from, $"Get closer to {target.DisplayName}." ); return; }

		if ( target.HasPhoneContact( from.PhoneNumber ) )
		{
			Tell( from, $"{target.DisplayName} already has your number.", false );
			return;
		}

		var name = CitySystem.CleanText( from.DisplayName, MaxContactNameLength );
		if ( !target.SetPhoneContact( name, from.PhoneNumber ) )
		{
			Tell( from, $"{target.DisplayName}'s contacts are full." );
			return;
		}

		Tell( from, $"You gave {target.DisplayName} your number.", false );
		Tell( target, $"{from.DisplayName} gave you their number ({from.PhoneNumber}). It's in your contacts.", false );
	}

	/// <summary>Host: 911 from the phone, or from a payphone (<paramref name="boothIndex"/> 0 or more): anonymous, from the booth.</summary>
	public void Call911( PlayerData from, string text, int boothIndex )
	{
		if ( !Networking.IsHost || !from.IsValid() ) return;

		var calls = EmergencyCalls.Current;
		if ( calls is null ) { Tell( from, "911 isn't available right now." ); return; }

		string error;
		if ( boothIndex >= 0 )
		{
			var booth = PayphoneAt( boothIndex );
			if ( !IsNearBooth( from, booth ) ) { Tell( from, "Stand at the payphone to use it." ); return; }

			if ( !calls.TryPlace( from, text, out error, $"Payphone {booth.Number}", booth.WorldPosition ) )
				Tell( from, error );
			return;
		}

		if ( !CanUsePhone( from, out error ) ) { Tell( from, error ); return; }
		if ( !calls.TryPlace( from, text, out error ) )
			Tell( from, error );
	}

	/// <summary>Host: a player left. Their calls end (the other end hears the line go dead).</summary>
	internal void OnPlayerGone( PlayerData data )
	{
		foreach ( var call in _calls.Where( x => x.Caller.Player == data || x.Callee.Player == data ).ToList() )
		{
			if ( call.Caller.Player == data ) End( call, null, "The line went dead." );
			else End( call, "The line went dead.", null );
		}
	}

	/// <summary>Host: a summary line for /phonetest info.</summary>
	public string Describe() =>
		$"{_payphones.Count} payphones ({_payphones.FirstOrDefault()?.Number ?? "none"} up), {_calls.Count} call(s) live, {Online.Count( x => !string.IsNullOrEmpty( x.PhoneNumber ) )} player(s) with numbers online.";
}
