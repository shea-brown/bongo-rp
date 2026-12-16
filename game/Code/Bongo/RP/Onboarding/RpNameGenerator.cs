/// <summary>
/// bongo.game: random "First Last" RP names for the name screen's Random button. Every name fits
/// <see cref="PlayerData.TryNormalizeRoleplayName"/> (letters, spaces and apostrophes, at most 24 characters).
/// </summary>
public static class RpNameGenerator
{
	static readonly string[] FirstNames =
	[
		"Alex", "Avery", "Billy", "Carla", "Casey", "Dante", "Dolores", "Eddie", "Frankie", "Gloria",
		"Harvey", "Iris", "Jackie", "Jesse", "Kim", "Lou", "Marty", "Maya", "Nico", "Norma",
		"Otis", "Pearl", "Quinn", "Ray", "Rosa", "Sal", "Stella", "Terry", "Vince", "Wanda",
	];

	static readonly string[] LastNames =
	[
		"Abbott", "Barnes", "Bishop", "Castillo", "Delgado", "Doyle", "Fischer", "Flores", "Grant", "Hayes",
		"Jensen", "Kowalski", "Lane", "Marino", "McCoy", "Mendez", "Novak", "O'Brien", "Park", "Quigley",
		"Reyes", "Romano", "Shaw", "Sullivan", "Tanaka", "Vargas", "Walsh", "Webb", "Young", "Zimmer",
	];

	/// <summary>A random name that passes <paramref name="isFree"/> (if given), or the last one tried after a few attempts.</summary>
	public static string Next( Func<string, bool> isFree = null )
	{
		var name = "";
		for ( var i = 0; i < 20; i++ )
		{
			name = $"{Game.Random.FromArray( FirstNames )} {Game.Random.FromArray( LastNames )}";
			if ( isFree is null || isFree( name ) )
				break;
		}

		return name;
	}
}
