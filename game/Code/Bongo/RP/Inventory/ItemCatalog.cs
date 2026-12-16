/// <summary>What kind of thing a pocket item is, which decides how it gets used and dropped.</summary>
public enum ItemKind
{
	/// <summary>A weapon prefab: taken out, it becomes a live weapon on the hotbar again.</summary>
	Weapon,

	/// <summary>Anything else (food, supplies, stolen goods). None exist yet; registered in code with <see cref="ItemCatalog.Register"/>.</summary>
	Item
}

/// <summary>
/// One kind of item a pocket can hold. Weapons don't need registering: any weapon prefab path is an item id,
/// and its definition is read from the prefab the first time it's asked for. Other items are registered in
/// code (no GameResource, so a code-only deploy ships them and there's no "new resource type needs an editor
/// restart" step).
/// </summary>
public sealed class ItemDefinition
{
	/// <summary>The item id: a weapon's prefab path, or a registered id such as <c>bongo/items/burger</c>.</summary>
	public string Id { get; init; }
	public string Title { get; init; }
	public string Description { get; init; }
	public ItemKind Kind { get; init; }

	/// <summary>How many fit in one pocket slot. Weapons are 1 (each keeps its own magazine).</summary>
	public int StackSize { get; init; } = 1;

	/// <summary>The tile's picture: a <c>thumb:</c> path, rendered by the engine from the item's model.</summary>
	public string Thumb { get; init; }

	/// <summary>
	/// Illegal to carry, whoever has it (drugs; <c>Drugs/DrugCatalog.cs</c>). Such items go in the pockets flagged
	/// <see cref="PocketItem.Contraband"/>, so they drop on death like stolen goods, and police find and seize them
	/// (<see cref="Contraband"/>).
	/// </summary>
	public bool Illegal { get; init; }

	// weapons only, read from the prefab
	public BaseAmmoResource AmmoType { get; init; }
	public BaseAmmoResource SecondaryAmmoType { get; init; }
	public bool UsesClips { get; init; }
	public int ClipMaxSize { get; init; }
}

/// <summary>
/// bongo.game inventory (docs/inventory-and-phone.md, "Built: core slice"): every item id resolves here.
/// </summary>
public static class ItemCatalog
{
	static readonly Dictionary<string, ItemDefinition> Items = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>Adds a non-weapon item. Call from a static constructor or a system's startup, on every peer.</summary>
	public static void Register( ItemDefinition definition )
	{
		if ( definition is null || string.IsNullOrWhiteSpace( definition.Id ) ) return;
		Items[definition.Id] = definition;
	}

	/// <summary>The definition for an id, or null when it's neither registered nor a weapon prefab that exists.</summary>
	public static ItemDefinition Get( string id )
	{
		if ( string.IsNullOrWhiteSpace( id ) ) return null;
		if ( Items.TryGetValue( id, out var known ) ) return known;

		var weapon = ReadWeapon( id );
		if ( weapon is not null )
			Items[id] = weapon;

		return weapon;
	}

	public static bool IsWeapon( string id ) => Get( id )?.Kind == ItemKind.Weapon;

	public static int StackSizeOf( string id ) => Math.Max( 1, Get( id )?.StackSize ?? 1 );

	/// <summary>A name to show even for an id we can't resolve (a prefab removed since it was saved).</summary>
	public static string TitleOf( string id )
	{
		var title = Get( id )?.Title;
		if ( !string.IsNullOrWhiteSpace( title ) ) return title;
		if ( string.IsNullOrWhiteSpace( id ) ) return "";

		var file = id.Replace( '\\', '/' );
		file = file[(file.LastIndexOf( '/' ) + 1)..];
		var dot = file.IndexOf( '.' );
		return dot > 0 ? file[..dot] : file;
	}

	/// <summary>The prefab path a live weapon was made from: its item id. Empty for a weapon that isn't a prefab instance.</summary>
	public static string IdOf( BaseCombatWeapon weapon )
	{
		if ( !weapon.IsValid() ) return "";

		var source = weapon.GameObject.PrefabInstanceSource;
		if ( string.IsNullOrEmpty( source ) && weapon.GameObject is PrefabScene template )
			source = template.Source?.ResourcePath;

		return source ?? "";
	}

	/// <summary>The prefab path of a loadout entry (a prefab template GameObject).</summary>
	public static string IdOfPrefab( GameObject prefab )
	{
		if ( prefab is null ) return "";
		if ( prefab is PrefabScene template ) return template.Source?.ResourcePath ?? "";
		return prefab.PrefabInstanceSource ?? "";
	}

	/// <summary>A weapon's name the way the selector shows it: <c>#phrase</c> names go through the language table.</summary>
	public static string NameOf( BaseCombatWeapon weapon )
	{
		var raw = weapon?.DisplayName ?? "";
		if ( !string.IsNullOrEmpty( raw ) && raw.StartsWith( '#' ) ) return Game.Language.GetPhrase( raw[1..] );
		return !string.IsNullOrWhiteSpace( raw ) ? raw : TitleOf( IdOf( weapon ) );
	}

	/// <summary>
	/// The picture for a weapon prefab: the spawn menu's own (<c>thumb:</c> on the weapon's .sent, which the spawn
	/// menu shows for every Facepunch gun), else <c>thumb:</c> on the prefab itself (our keys, lockpick, baton).
	/// </summary>
	public static string ThumbForPrefab( string prefabPath )
	{
		if ( string.IsNullOrWhiteSpace( prefabPath ) ) return null;

		var entity = ResourceLibrary.GetAll<ScriptedEntity>()
			.FirstOrDefault( x => x?.Prefab is not null && string.Equals( x.Prefab.ResourcePath, prefabPath, StringComparison.OrdinalIgnoreCase ) );

		return entity is not null ? $"thumb:{entity.ResourcePath}" : $"thumb:{prefabPath}";
	}

	static ItemDefinition ReadWeapon( string path )
	{
		if ( !path.EndsWith( ".prefab", StringComparison.OrdinalIgnoreCase ) ) return null;

		GameObject prefab;
		try
		{
			prefab = GameObject.GetPrefab( path );
		}
		catch
		{
			return null;
		}

		var weapon = prefab?.GetComponent<BaseCombatWeapon>( true );
		if ( weapon is null ) return null;

		return new ItemDefinition
		{
			Id = path,
			Title = NameOf( weapon ),
			Kind = ItemKind.Weapon,
			StackSize = 1,
			Thumb = ThumbForPrefab( path ),
			AmmoType = weapon.UsesAmmo ? weapon.PrimaryAmmoType : null,
			SecondaryAmmoType = weapon.SecondaryAmmoType,
			UsesClips = weapon.UsesAmmo && weapon.UsesClips,
			ClipMaxSize = weapon.ClipMaxSize,
		};
	}
}
