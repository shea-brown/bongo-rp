using System.Text.Json;

/// <summary>
/// bongo.game phone: every player number ever given out, with its owner's Steam ID, in one file next to the player
/// files (<c>bongo/rp/phone_numbers.json</c>). It keeps numbers unique without reading every player file, tells
/// "nobody has that number" apart from "switched off" (an offline player), and gives a player back their number
/// if their own file lost it. Host only.
/// </summary>
public static class PhoneNumberRegistry
{
	const string Path = "bongo/rp/phone_numbers.json";
	const string Folder = "bongo/rp";

	sealed class FileData
	{
		public Dictionary<string, long> Numbers { get; set; } = new();
	}

	static Dictionary<string, long> _numbers;

	static Dictionary<string, long> Numbers
	{
		get
		{
			if ( _numbers is not null ) return _numbers;

			_numbers = new();
			try
			{
				if ( FileSystem.Data.FileExists( Path ) )
				{
					var loaded = JsonSerializer.Deserialize<FileData>( FileSystem.Data.ReadAllText( Path ) );
					foreach ( var (number, owner) in loaded?.Numbers ?? new() )
						if ( PhoneNumbers.Normalize( number ) is { } clean ) _numbers[clean] = owner;
				}
			}
			catch ( Exception ex )
			{
				Log.Warning( ex, "[Phone] Couldn't read the number registry; starting a new one." );
			}

			return _numbers;
		}
	}

	/// <summary>The Steam ID a number was given to, or 0.</summary>
	public static long OwnerOf( string number ) => number is not null && Numbers.TryGetValue( number, out var owner ) ? owner : 0;

	/// <summary>The number given to this Steam ID, or null.</summary>
	public static string NumberOf( long steamId ) =>
		steamId <= 0 ? null : Numbers.FirstOrDefault( x => x.Value == steamId ).Key;

	/// <summary>
	/// Host: the number this player keeps. <paramref name="saved"/> (from their file) wins if it's still theirs;
	/// else the one the registry remembers for them; else a new random one, unique.
	/// </summary>
	public static string Claim( long steamId, string saved )
	{
		saved = PhoneNumbers.Normalize( saved );

		if ( saved is not null && PhoneNumbers.Suffix( saved ) >= PhoneNumbers.FirstPlayerNumber )
		{
			var owner = OwnerOf( saved );
			if ( owner == 0 || owner == steamId )
			{
				if ( owner == 0 ) Register( saved, steamId );
				return saved;
			}
		}

		if ( NumberOf( steamId ) is { } known )
			return known;

		for ( var attempt = 0; attempt < 200; attempt++ )
		{
			var number = PhoneNumbers.Format( Game.Random.Int( PhoneNumbers.FirstPlayerNumber, 9999 ) );
			if ( OwnerOf( number ) != 0 ) continue;

			Register( number, steamId );
			return number;
		}

		// 9,800 numbers all taken, or very unlucky: walk them in order
		for ( var n = PhoneNumbers.FirstPlayerNumber; n <= 9999; n++ )
		{
			var number = PhoneNumbers.Format( n );
			if ( OwnerOf( number ) != 0 ) continue;

			Register( number, steamId );
			return number;
		}

		return null;
	}

	static void Register( string number, long steamId )
	{
		if ( steamId <= 0 ) return;

		// one number per player: drop any other they held (a file that lost its number)
		foreach ( var old in Numbers.Where( x => x.Value == steamId && x.Key != number ).Select( x => x.Key ).ToList() )
			Numbers.Remove( old );

		Numbers[number] = steamId;
		Write();
	}

	static void Write()
	{
		try
		{
			if ( !FileSystem.Data.DirectoryExists( Folder ) )
				FileSystem.Data.CreateDirectory( Folder );

			var json = JsonSerializer.Serialize( new FileData { Numbers = Numbers }, new JsonSerializerOptions { WriteIndented = true } );
			FileSystem.Data.WriteAllText( Path, json );
		}
		catch ( Exception ex )
		{
			Log.Warning( ex, "[Phone] Couldn't write the number registry." );
		}
	}
}
