using Sandbox.UI;

/// <summary>
/// bongo.game: the bag a player's drugs (and other non-weapon contraband) drop in when they die (docs/crime-launch-plan.md,
/// "Built: A and B"; stolen guns already drop as guns, <see cref="RpInventorySystem"/>). Before this, non-weapon
/// contraband was simply lost on death. Anyone presses E to take what fits in their pockets; an officer pressing it
/// seizes it instead (it's destroyed). Gone after <see cref="LifetimeSeconds"/>. Built from code: a networked physics
/// prop with the engine's trash bag model, host truth in one synced string.
/// Since 2026-12-14 it's also the bag anything dropped from the I screen goes in (food, seeds; PlayerData.InventoryActions.cs):
/// an officer seizes a bag only when something in it is contraband, and takes a clean one like anyone else.
/// </summary>
public sealed class ContrabandStash : Component, Component.IPressable
{
	public const string BagModel = "models/citizen_props/trashbag02.vmdl";

	/// <summary>How far from the bag a player may take it (host check, feet to bag).</summary>
	public const float TakeReach = 160f;

	[Title( "Drugs: Dropped Bag Lifetime" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 121 ), Range( 10, 1800 ), Step( 10 )]
	[ConVar( "bongo.drugs.stash_seconds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds the bag of drugs a player drops on death lies there before it's cleared away." )]
	public static float LifetimeSeconds { get; set; } = 180f;

	/// <summary>"id|count|stolen;..." (stolen: 1 when the pocket was flagged and the item isn't illegal by kind).</summary>
	[Sync( SyncFlags.FromHost )] public string ContentsText { get; set; } = "";

	readonly record struct Entry( string Id, int Count, bool Flagged );

	IEnumerable<Entry> Entries()
	{
		foreach ( var part in (ContentsText ?? "").Split( ';', StringSplitOptions.RemoveEmptyEntries ) )
		{
			var bits = part.Split( '|' );
			if ( bits.Length < 2 || !int.TryParse( bits[1], out var count ) || count <= 0 ) continue;
			yield return new Entry( bits[0], count, bits.Length > 2 && bits[2] == "1" );
		}
	}

	static string Write( IEnumerable<Entry> entries ) => string.Join( ";", entries.Where( x => x.Count > 0 ).Select( x => $"{x.Id}|{x.Count}|{(x.Flagged ? 1 : 0)}" ) );

	string ContentsSummary() => string.Join( ", ", Entries().Select( x => $"{x.Count} {ItemCatalog.TitleOf( x.Id )}" ) );

	/// <summary>Anything in the bag is stolen or illegal: an officer seizes it rather than taking it.</summary>
	bool HasContraband => Entries().Any( x => x.Flagged || ItemCatalog.Get( x.Id )?.Illegal == true );

	static Player GetPlayer( IPressable.Event e ) => e.Source.IsValid() ? e.Source.GameObject.Root.GetComponent<Player>() : null;

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e )
	{
		var officer = HasContraband && GetPlayer( e ) is { } player && CitySystem.IsOfficer( player.PlayerData );
		return new IPressable.Tooltip( officer ? "Seize bag" : "Take bag", officer ? "gavel" : "shopping_bag", ContentsSummary() );
	}

	bool IPressable.CanPress( IPressable.Event e ) => GetPlayer( e ) is { } player && !player.IsDowned && player.Health > 0;

	bool IPressable.Press( IPressable.Event e )
	{
		var player = GetPlayer( e );
		if ( player.IsValid() && !player.IsProxy )
			RequestTake();

		return true;
	}

	[Rpc.Host]
	void RequestTake()
	{
		var data = PlayerData.For( Rpc.Caller );
		var player = data.IsValid() ? data.Player : null;
		if ( !player.IsValid() || player.Health <= 0 || player.IsDowned || GameObject.IsDestroyed ) return;
		if ( player.WorldPosition.Distance( WorldPosition ) > TakeReach ) return;

		var entries = Entries().ToList();
		if ( entries.Count == 0 )
		{
			GameObject.Destroy();
			return;
		}

		if ( HasContraband && CitySystem.IsOfficer( data ) )
		{
			Log.Info( $"[Crime] {data.SteamId} {data.DisplayName} seized a dropped bag: {ContentsSummary()}" );
			Notices.SendNotice( Rpc.Caller, "gavel", Color.Green, $"Seized: {ContentsSummary()}.", 4 );
			GameObject.Destroy();
			return;
		}

		var left = new List<Entry>();
		var took = new List<string>();
		foreach ( var entry in entries )
		{
			var notIn = data.AddToPockets( entry.Id, entry.Count, entry.Flagged || ItemCatalog.Get( entry.Id )?.Illegal == true );
			if ( notIn < entry.Count ) took.Add( $"{entry.Count - notIn} {ItemCatalog.TitleOf( entry.Id )}" );
			if ( notIn > 0 ) left.Add( entry with { Count = notIn } );
		}

		if ( took.Count > 0 )
			Notices.SendNotice( Rpc.Caller, "shopping_bag", Color.Yellow, $"Took {string.Join( ", ", took )}.", 3 );

		if ( left.Count == 0 )
		{
			GameObject.Destroy();
			return;
		}

		ContentsText = Write( left );
		Notices.SendNotice( Rpc.Caller, "block", Color.Orange, "Your pockets are full; the rest is still in the bag.", 3 );
	}

	/// <summary>
	/// Host: drops these pockets in a bag at <paramref name="position"/>. Weapons are skipped (they drop as guns). Cleared
	/// after <paramref name="lifetime"/> seconds, or <see cref="LifetimeSeconds"/> when it's 0 or less.
	/// </summary>
	public static ContrabandStash Drop( IEnumerable<PocketItem> pockets, Vector3 position, float lifetime = 0f )
	{
		if ( !Networking.IsHost || pockets is null ) return null;

		var entries = pockets
			.Where( x => x is not null && x.Count > 0 && !ItemCatalog.IsWeapon( x.Id ) )
			.GroupBy( x => (Id: x.Id.ToLowerInvariant(), Flagged: x.Contraband) )
			.Select( g => new Entry( g.First().Id, g.Sum( x => x.Count ), g.Key.Flagged ) )
			.ToList();

		if ( entries.Count == 0 ) return null;

		var model = Model.Load( BagModel );
		var go = Game.ActiveScene.CreateObject( false );
		go.Name = entries.Any( x => x.Flagged || ItemCatalog.Get( x.Id )?.Illegal == true ) ? "Dropped bag (contraband)" : "Dropped bag";
		go.WorldPosition = position;
		go.WorldRotation = Rotation.FromYaw( Game.Random.Float( 0f, 360f ) );

		if ( model is not null && !model.IsError )
		{
			var renderer = go.Components.Create<ModelRenderer>();
			renderer.Model = model;

			var collider = go.Components.Create<ModelCollider>();
			collider.Model = model;
		}
		else
		{
			var box = go.Components.Create<BoxCollider>();
			box.Scale = new Vector3( 16f, 16f, 16f );
		}

		go.Components.Create<Rigidbody>();

		var stash = go.Components.Create<ContrabandStash>();
		stash.ContentsText = Write( entries );

		go.Enabled = true;
		go.NetworkSpawn();

		stash.Invoke( MathF.Max( 10f, lifetime > 0f ? lifetime : LifetimeSeconds ), () =>
		{
			if ( stash.IsValid() ) stash.GameObject.Destroy();
		} );

		return stash;
	}
}
