using System.Security.Cryptography;
using System.Text;
using Bongo.Building.UI;
using Sandbox.UI;

/// <summary>
/// bongo.game: base building, the GMod staples done our way (docs/base-building.md). Fading doors
/// (<see cref="FadingDoor"/>, the Fading Door tool) and keypads (<see cref="Keypad"/>, the Keypad tool), wired
/// together with Sandbox's own signals. This system holds what they share: who may manage or open someone's
/// things, and the keypad panel every client gets.
/// </summary>
public sealed class BaseBuilding : GameObjectSystem<BaseBuilding>, ISceneStartup, Global.ISpawnEvents
{
	public BaseBuilding( Scene scene ) : base( scene )
	{
	}

	void ISceneStartup.OnClientInitialize()
	{
		if ( Application.IsDedicatedServer )
			return;

		var ui = Scene.CreateObject();
		ui.Name = "Bongo Base Building UI";
		ui.NetworkMode = NetworkMode.Never;
		ui.Components.Create<ScreenPanel>();
		ui.Components.Create<KeypadPanel>();
	}

	/// <summary>
	/// Host: a pasted dupe or a loaded save brings its fading doors and keypads with the original owner's Steam ID;
	/// they belong to whoever spawned them now, as the props do.
	/// </summary>
	void Global.ISpawnEvents.OnPostSpawn( Global.ISpawnEvents.PostSpawnData e )
	{
		if ( !Networking.IsHost || e.Player is null || e.Objects is null ) return;

		var owner = (long)e.Player.SteamId;
		foreach ( var go in e.Objects )
		{
			if ( !go.IsValid() ) continue;

			foreach ( var door in go.GetComponentsInChildren<FadingDoor>( true ) )
				door.OwnerSteamId = owner;

			foreach ( var keypad in go.GetComponentsInChildren<Keypad>( true ) )
				keypad.OwnerSteamId = owner;
		}
	}

	/// <summary>
	/// Host: whether <paramref name="caller"/> is the owner (by Steam ID), someone the owner shares props with
	/// (the M menu's prop sharing), or staff. Things with no owner (0) are staff only. No notice, unlike
	/// <see cref="OwnableExtensions.HasAccess"/>, so it's safe to ask every frame.
	/// </summary>
	public static bool IsOwnerOrFriend( long ownerSteamId, Connection caller )
	{
		if ( caller is null ) return false;
		if ( Staff.IsStaff( caller ) ) return true;
		if ( ownerSteamId == 0 ) return false;

		var self = (long)caller.SteamId;
		return self == ownerSteamId || PropSharingSystem.SharesWith( ownerSteamId, self );
	}

	/// <summary>
	/// Client: the same question for the local player, from what the host mirrors (PlayerData's share list and
	/// staff flag). For hints only; the host decides.
	/// </summary>
	public static bool LocalIsOwnerOrFriend( long ownerSteamId, bool includeStaff = true )
	{
		if ( includeStaff && Staff.LocalIsStaff ) return true;
		if ( ownerSteamId == 0 || Connection.Local is null ) return false;

		var self = (long)Connection.Local.SteamId;
		if ( self == ownerSteamId ) return true;

		var owner = PlayerData.All.FirstOrDefault( x => x.IsValid() && x.SteamId == ownerSteamId );
		return owner.IsValid() && owner.IsSharingPropsWith( self );
	}

	/// <summary>Host: a short notice to one player.</summary>
	public static void Tell( Connection to, string icon, Color color, string text, float seconds = 3f )
	{
		if ( to is null ) return;
		Notices.SendNotice( to, icon, color, text, seconds );
	}
}

/// <summary>
/// bongo.game: keypad codes, kept secret from clients. A keypad's code is stored on it sealed
/// (<see cref="Keypad.SealedCode"/>): every [Property] goes to every client when the object is network spawned,
/// so a plain code would be readable by anyone with a memory viewer. Sealed with a secret only the host has
/// (made once and kept in the host's data folder, <c>bongo/keypad-secret.txt</c>), so codes survive dupes,
/// saves and restarts on the same server; a keypad brought from another server has no code until its owner
/// sets one. Also the brute-force guard: wrong codes per player and keypad.
/// </summary>
public static class KeypadCodes
{
	public const int MaxLength = 8;

	const string SecretPath = "bongo/keypad-secret.txt";

	/// <summary>Wrong codes allowed in <see cref="WrongWindow"/> seconds before that player is locked out of that keypad.</summary>
	public const int WrongLimit = 5;
	public const float WrongWindow = 60f;
	public const float LockoutSeconds = 30f;

	/// <summary>Seconds between two tries by the same player on the same keypad.</summary>
	public const float MinInterval = 0.4f;

	static byte[] _secret;

	sealed class Tries
	{
		public int Wrong;
		public RealTimeSince SinceFirstWrong;
		public RealTimeSince SinceLast;
		public RealTimeUntil LockedFor;
	}

	static readonly Dictionary<(Guid Caller, Guid Keypad), Tries> _tries = new();

	/// <summary>A code is 1 to <see cref="MaxLength"/> digits.</summary>
	public static bool IsValid( string code ) =>
		!string.IsNullOrEmpty( code ) && code.Length <= MaxLength && code.All( char.IsAsciiDigit );

	/// <summary>Only the digits of <paramref name="text"/>, at most <see cref="MaxLength"/>.</summary>
	public static string Digits( string text )
	{
		if ( string.IsNullOrEmpty( text ) ) return "";
		var digits = new string( text.Where( char.IsAsciiDigit ).ToArray() );
		return digits.Length > MaxLength ? digits[..MaxLength] : digits;
	}

	static byte[] Secret
	{
		get
		{
			if ( _secret is not null ) return _secret;

			try
			{
				if ( FileSystem.Data.FileExists( SecretPath ) )
				{
					var saved = Convert.FromBase64String( FileSystem.Data.ReadAllText( SecretPath ).Trim() );
					if ( saved.Length >= 16 ) return _secret = saved;
				}
			}
			catch ( Exception e )
			{
				Log.Warning( $"[Keypad] Couldn't read the keypad secret, making a new one: {e.Message}" );
			}

			_secret = Concat( Guid.NewGuid().ToByteArray(), Guid.NewGuid().ToByteArray() );

			try
			{
				if ( !FileSystem.Data.DirectoryExists( "bongo" ) ) FileSystem.Data.CreateDirectory( "bongo" );
				FileSystem.Data.WriteAllText( SecretPath, Convert.ToBase64String( _secret ) );
			}
			catch ( Exception e )
			{
				Log.Warning( $"[Keypad] Couldn't save the keypad secret; keypad codes won't survive a restart: {e.Message}" );
			}

			return _secret;
		}
	}

	static byte[] Hash( byte[] nonce, byte[] extra ) => SHA256.HashData( Concat( Concat( Secret, nonce ), extra ) );

	static byte[] Concat( byte[] a, byte[] b )
	{
		var result = new byte[a.Length + b.Length];
		a.CopyTo( result, 0 );
		b.CopyTo( result, a.Length );
		return result;
	}

	/// <summary>Host: the code, sealed for <see cref="Keypad.SealedCode"/>. Null for an invalid code.</summary>
	public static string Seal( string code )
	{
		if ( !IsValid( code ) ) return null;

		var nonce = Guid.NewGuid().ToByteArray();
		var plain = new byte[MaxLength];
		Encoding.UTF8.GetBytes( code ).CopyTo( plain, 0 );

		var stream = Hash( nonce, new byte[0] );
		var body = new byte[MaxLength];
		for ( var i = 0; i < MaxLength; i++ ) body[i] = (byte)(plain[i] ^ stream[i]);

		var tag = Hash( nonce, plain );
		var shortTag = new byte[8];
		Array.Copy( tag, shortTag, 8 );
		return Convert.ToBase64String( Concat( Concat( nonce, body ), shortTag ) );
	}

	/// <summary>Host: the code in a sealed value, or null if it's empty, damaged or from another server.</summary>
	public static string Unseal( string sealedCode )
	{
		if ( string.IsNullOrEmpty( sealedCode ) ) return null;

		try
		{
			var data = Convert.FromBase64String( sealedCode );
			if ( data.Length != 16 + MaxLength + 8 ) return null;

			var nonce = new byte[16];
			Array.Copy( data, nonce, 16 );
			var stream = Hash( nonce, new byte[0] );
			var plain = new byte[MaxLength];
			for ( var i = 0; i < MaxLength; i++ ) plain[i] = (byte)(data[16 + i] ^ stream[i]);

			var tag = Hash( nonce, plain );
			for ( var i = 0; i < 8; i++ )
			{
				if ( tag[i] != data[16 + MaxLength + i] ) return null;
			}

			var code = Encoding.UTF8.GetString( plain ).TrimEnd( '\0' );
			return IsValid( code ) ? code : null;
		}
		catch ( Exception )
		{
			return null;
		}
	}

	/// <summary>
	/// Host: whether this player may try a code on this keypad now. False while they're locked out (with the
	/// seconds left) or trying faster than <see cref="MinInterval"/>.
	/// </summary>
	public static bool MayTry( Connection caller, Keypad keypad, out float wait )
	{
		wait = 0f;
		if ( !_tries.TryGetValue( (caller.Id, keypad.GameObject.Id), out var tries ) ) return true;

		if ( tries.LockedFor > 0f )
		{
			wait = tries.LockedFor;
			return false;
		}

		return tries.SinceLast >= MinInterval;
	}

	/// <summary>Host: count a try. Returns the lockout in seconds if this wrong code started one, else 0.</summary>
	public static float Record( Connection caller, Keypad keypad, bool right )
	{
		var key = (caller.Id, keypad.GameObject.Id);
		if ( right )
		{
			_tries.Remove( key );
			return 0f;
		}

		if ( !_tries.TryGetValue( key, out var tries ) )
		{
			if ( _tries.Count > 2048 ) _tries.Clear();
			_tries[key] = tries = new Tries { SinceFirstWrong = 0 };
		}

		tries.SinceLast = 0;
		if ( tries.SinceFirstWrong > WrongWindow )
		{
			tries.Wrong = 0;
			tries.SinceFirstWrong = 0;
		}

		tries.Wrong++;
		if ( tries.Wrong < WrongLimit ) return 0f;

		tries.Wrong = 0;
		tries.SinceFirstWrong = 0;
		tries.LockedFor = LockoutSeconds;
		return LockoutSeconds;
	}
}
