/// <summary>
/// bongo.game: a cook's supply crate (docs/jobs-cook-and-shops.md, "Supplies and stocking"): meat, bread, produce
/// or soda syrup, a number of portions. Cooks only: bought at the supermarket or the M menu's shop (placed in front
/// of the buyer), or ordered from the stove panel (delivered beside the stove, <see cref="TrySpawnNear"/>). A
/// stove uses any crate within <see cref="CookStation.SupplyReach"/>, whoever owns it ("have them nearby enough to
/// where the cook station pulls from them"). Only the owner can physgun it; anyone can shoot it apart.
/// Built from code (no prefab): a networked prop with the engine's crate or box model.
/// </summary>
public sealed class SupplyCrate : Component, Component.IPressable, IPhysgunEvent, Component.IDamageable
{
	public const int MaxOwnedPerPlayer = 8;

	[Sync( SyncFlags.FromHost )] public SupplyKind Kind { get; set; }
	[Sync( SyncFlags.FromHost )] public int Portions { get; set; }
	[Sync( SyncFlags.FromHost )] public float Health { get; set; } = 40f;

	public SupplyDefinition Definition => FoodCatalog.Supply( Kind );

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e ) =>
		new IPressable.Tooltip( $"{Definition?.Title} crate", "inventory_2", $"{Portions} portion{(Portions == 1 ? "" : "s")} left. A stove within reach uses it." );

	// pressing does nothing; the tooltip is the point (pressable so the engine shows it)
	bool IPressable.CanPress( IPressable.Event e ) => true;
	bool IPressable.Press( IPressable.Event e ) => true;

	void IPhysgunEvent.OnPhysgunGrab( IPhysgunEvent.GrabEvent e )
	{
		var owner = GameObject.GetComponent<Ownable>()?.Owner;
		if ( owner is not null && e.Grabber != owner )
			e.Cancelled = true;
	}

	void IDamageable.OnDamage( in DamageInfo damage )
	{
		if ( !Networking.IsHost || GameObject.IsDestroyed || damage.Damage <= 0f ) return;

		Health -= damage.Damage;
		if ( Health > 0f ) return;

		CookStation.PlayBreakEffects( WorldPosition );
		GameObject.Destroy();
	}

	/// <summary>Host: takes portions out. False (and nothing taken) if there aren't that many.</summary>
	public bool TryUse( int portions )
	{
		if ( !Networking.IsHost || portions <= 0 || Portions < portions ) return false;

		Portions -= portions;
		if ( Portions <= 0 )
			GameObject.Destroy();

		return true;
	}

	public static int CountOwned( Connection owner )
	{
		if ( owner is null || Game.ActiveScene is null ) return 0;
		return Game.ActiveScene.GetAll<SupplyCrate>().Count( x => x.IsValid() && x.GameObject.GetComponent<Ownable>()?.Owner == owner );
	}

	/// <summary>Host: a full crate of this kind in front of the player.</summary>
	public static bool TrySpawn( Player owner, SupplyDefinition definition )
	{
		if ( !Networking.IsHost || !owner.IsValid() || definition is null ) return false;

		var go = CookStation.SpawnProp( owner, definition.Model, definition.Tint, $"Supply crate ({definition.Title})" );
		if ( go is null ) return false;

		var crate = go.Components.Create<SupplyCrate>();
		crate.Kind = definition.Kind;
		crate.Portions = definition.Portions;

		go.Enabled = true;
		go.NetworkSpawn();
		return true;
	}

	/// <summary>
	/// Host: a full crate ordered from a stove's panel, delivered on the floor beside the stove on the cook's side
	/// (well inside <see cref="CookStation.SupplyReach"/>), a little to one side so a few orders don't stack.
	/// </summary>
	public static bool TrySpawnNear( Player owner, SupplyDefinition definition, CookStation station )
	{
		if ( !Networking.IsHost || !owner.IsValid() || definition is null || !station.IsValid() ) return false;

		var toCook = (owner.WorldPosition - station.WorldPosition).WithZ( 0 );
		var along = toCook.Length > 1f ? toCook.Normal : station.WorldRotation.Forward.WithZ( 0 ).Normal;
		var side = Vector3.Cross( along, Vector3.Up ).Normal;
		var point = station.WorldPosition.WithZ( MathF.Max( station.WorldPosition.z, owner.WorldPosition.z ) + 16f )
			+ along * Math.Clamp( toCook.Length * 0.6f, 40f, 72f )
			+ side * Game.Random.Float( -28f, 28f );

		var go = CookStation.SpawnProp( owner, definition.Model, definition.Tint, $"Supply crate ({definition.Title})", point );
		if ( go is null ) return false;

		var crate = go.Components.Create<SupplyCrate>();
		crate.Kind = definition.Kind;
		crate.Portions = definition.Portions;

		go.Enabled = true;
		go.NetworkSpawn();
		return true;
	}

	/// <summary>Every crate within <paramref name="reach"/> of a point, on this peer (Portions is synced).</summary>
	public static List<SupplyCrate> InReach( Vector3 position, float reach )
	{
		if ( Game.ActiveScene is null ) return new();
		return Game.ActiveScene.GetAll<SupplyCrate>()
			.Where( x => x.IsValid() && x.Portions > 0 && x.WorldPosition.Distance( position ) <= reach )
			.ToList();
	}

	/// <summary>Portions of each kind within reach.</summary>
	public static Dictionary<SupplyKind, int> CountInReach( Vector3 position, float reach )
	{
		var counts = new Dictionary<SupplyKind, int>();
		foreach ( var kind in Enum.GetValues<SupplyKind>() ) counts[kind] = 0;
		foreach ( var crate in InReach( position, reach ) ) counts[crate.Kind] += crate.Portions;
		return counts;
	}
}
