/// <summary>
/// A tier of money printer: what it costs, how fast it prints, how much it holds, what colour it is.
/// One .pdef per tier under Assets/bongo/rp/printers. Ported from sousou63/DarkRP (MIT).
/// </summary>
[AssetType( Name = "RP Money Printer", Extension = "pdef", Category = "Bongo RP", Flags = AssetTypeFlags.NoEmbedding | AssetTypeFlags.IncludeThumbnails )]
public sealed class MoneyPrinterDefinition : GameResource, IDefinitionResource
{
	/// <summary>bongo: a convar since 2026-12-14 (<see cref="PrinterRules.MaxOwned"/>, 5).</summary>
	public static int MaxOwnedPerPlayer => Math.Max( 1, PrinterRules.MaxOwned );

	[Property] public PrefabFile Prefab { get; set; }
	[Property] public string Title { get; set; }
	[Property] public string Description { get; set; }
	[Property] public int Price { get; set; }
	[Property] public int MoneyPerTick { get; set; } = 25;
	[Property] public float Interval { get; set; } = 20.0f;
	[Property] public int MaxStoredMoney { get; set; } = 8000;
	[Property] public Color Tint { get; set; } = Color.White;

	public static IReadOnlyList<MoneyPrinterDefinition> GetAll()
	{
		return ResourceLibrary.GetAll<MoneyPrinterDefinition>()
			.Where( x => x.Prefab is not null )
			.OrderBy( x => x.Price )
			.ToArray();
	}

	public static MoneyPrinterDefinition Get( string resourcePath )
	{
		if ( string.IsNullOrWhiteSpace( resourcePath ) )
			return null;

		return ResourceLibrary.Get<MoneyPrinterDefinition>( resourcePath );
	}
}
