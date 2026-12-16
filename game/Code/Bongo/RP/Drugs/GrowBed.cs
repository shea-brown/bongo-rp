using Sandbox.UI;

/// <summary>
/// bongo.game: a Weed Grower's grow bed (docs/crime-launch-plan.md, "Built: grow rooms"). 2026-12-14: "it would be
/// cool if you could maybe do like a 9x9 grid or so of plants and maybe have to run drippers to them."
///
/// One networked object, a wooden pallet with a grid of plant sites (<see cref="BedCols"/> x <see cref="BedRows"/>, 3x3
/// by default, so a grower lays several beds side by side for a 9x9 room; up to 9x9 in one bed). Bought from the M menu
/// (Shop, Drugs), owned, prop protection applies, only the owner moves it, anyone can shoot it apart. Session only.
///
/// Each site grows like a <see cref="WeedPot"/> (the same stages, <see cref="WeedPot.GrowMinutes"/> from seed to ripe,
/// <see cref="WeedPot.LightSpeed"/> times faster for a site within a <see cref="GrowLight"/>'s reach), but nobody waters
/// it by hand: a drip line from a <see cref="WaterReservoir"/> feeds the bed, every plant drinking <see cref="DripLiters"/>
/// over its life. A bed without a line, or on an empty reservoir, dries out over <see cref="DryMinutes"/> and its plants
/// stall. E on a site plants it (Shift+E: every empty site you have seeds for); E with anything ripe harvests every ripe
/// site (<see cref="BedYield"/> bags each). An officer's E seizes the whole bed for <see cref="BedRaidBounty"/> per planted
/// site; with <see cref="WeedPot.StealHarvest"/> on, criminals take up to <see cref="StealSites"/> ripe sites per E.
///
/// Network: the grid is one synced string (<see cref="Sites"/>, two hex characters a site), not an object per plant.
/// Looks: every peer draws the pallet, the pots and the plants itself (<see cref="GrowBedVisual"/>), with no physics
/// per plant and the plants hidden past <see cref="DrawDistance"/>.
/// </summary>
public sealed class GrowBed : Component, Component.IPressable, IPhysgunEvent, Component.IDamageable
{
	/// <summary>Stock model: Facepunch's wooden pallet, the spawn shape and the bed's look (tiled to the grid).</summary>
	public const string PalletModel = "models/sbox/warehouse/wooden_pallet/pallet.vmdl";

	/// <summary>If the pallet won't load: the engine's dev box.</summary>
	public const string FallbackModel = "models/dev/box.vmdl";

	/// <summary>How far past the bed's edge a player may stand and still reach it.</summary>
	public const float UseReach = 120f;

	/// <summary>Footprint margin around the grid (units, each side).</summary>
	public const float Margin = 4f;

	// ---- convars (Section "Crime", 190 to 209) ----

	[Title( "Grow Bed: Columns" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 190 ), Range( 1, 9 ), Step( 1 )]
	[ConVar( "bongo.weed.bed_cols", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Plant sites across a new grow bed (1 to 9). Beds already out keep their size." )]
	public static int BedCols { get; set; } = 3;

	[Title( "Grow Bed: Rows" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 191 ), Range( 1, 9 ), Step( 1 )]
	[ConVar( "bongo.weed.bed_rows", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Plant sites deep on a new grow bed (1 to 9)." )]
	public static int BedRows { get; set; } = 3;

	[Title( "Grow Bed: Site Spacing" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 192 ), Range( 16, 96 ), Step( 1 )]
	[ConVar( "bongo.weed.bed_spacing", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Units between plant sites on a new grow bed (36: a 3x3 bed is about 2.9 m square)." )]
	public static float BedSpacing { get; set; } = 36f;

	[Title( "Grow Bed: Price Per Site" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 193 ), Range( 0, 2000 ), Step( 5 )]
	[ConVar( "bongo.weed.bed_site_price", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "A grow bed costs this times its sites (60: a 3x3 bed is 540)." )]
	public static int SitePrice { get; set; } = 60;

	[Title( "Grow Bed: Max Beds" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 194 ), Range( 1, 50 ), Step( 1 )]
	[ConVar( "bongo.weed.max_beds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Grow beds each player may have out (9 beds of 3x3 make a 9x9 room)." )]
	public static int MaxBeds { get; set; } = 9;

	[Title( "Grow Bed: Yield Per Plant" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 195 ), Range( 1, 50 ), Step( 1 )]
	[ConVar( "bongo.weed.bed_yield", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Bags of weed from one ripe plant in a grow bed (a pot gives bongo.weed.yield)." )]
	public static int BedYield { get; set; } = 4;

	[Title( "Grow Bed: Water Per Plant" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 196 ), Range( 0, 200 ), Step( 0.5f )]
	[ConVar( "bongo.weed.drip_liters", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Litres one plant in a grow bed drinks from its reservoir from seed to ripe (0: water is free, but a line is still needed)." )]
	public static float DripLiters { get; set; } = 10f;

	[Title( "Grow Bed: Dry Minutes" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 197 ), Range( 0.1f, 30 ), Step( 0.1f )]
	[ConVar( "bongo.weed.bed_dry_minutes", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Minutes a grow bed keeps growing after its water stops (no line, empty reservoir); then its plants stall." )]
	public static float DryMinutes { get; set; } = 1f;

	[Title( "Grow Bed: Hose Length" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 198 ), Range( 50, 3000 ), Step( 10 )]
	[ConVar( "bongo.weed.hose_length", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Longest drip line from a reservoir to a grow bed's edge (units). Moved further apart, the line comes off." )]
	public static float HoseLength { get; set; } = 600f;

	[Title( "Grow Bed: Raid Bounty Per Plant" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 199 ), Range( 0, 2000 ), Step( 5 )]
	[ConVar( "bongo.weed.bed_raid_bounty", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "What an officer gets per planted site for seizing a grow bed (E on it). A full 3x3 bed at 40 is 360." )]
	public static int BedRaidBounty { get; set; } = 40;

	[Title( "Grow Bed: Health" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 200 ), Range( 1, 2000 ), Step( 5 )]
	[ConVar( "bongo.weed.bed_health", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Damage a grow bed takes before it breaks." )]
	public static float BedHealth { get; set; } = 150f;

	[Title( "Grow Bed: Plants Stolen Per E" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 201 ), Range( 1, 81 ), Step( 1 )]
	[ConVar( "bongo.weed.bed_steal_sites", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Ripe plants a criminal takes from someone else's grow bed per E (bongo.weed.steal_harvest must be on)." )]
	public static int StealSites { get; set; } = 3;

	/// <summary>This machine only: how far away the beds' pots and plants are drawn.</summary>
	[ConVar( "bongo.weed.bed_draw_distance", ConVarFlags.Saved, Help = "Units from the camera past which grow beds draw only the pallet, no pots or plants. This machine only." )]
	public static float DrawDistance { get; set; } = 1500f;

	/// <summary>This machine only: plants in beds cast shadows. Off by default for slower machines.</summary>
	[ConVar( "bongo.weed.bed_shadows", ConVarFlags.Saved, Help = "Grow bed plants cast shadows (1) or not (0, cheaper). This machine only." )]
	public static bool Shadows { get; set; } = false;

	// ---- state (host truth, synced) ----

	[Sync( SyncFlags.FromHost )] public int Cols { get; set; }
	[Sync( SyncFlags.FromHost )] public int Rows { get; set; }
	[Sync( SyncFlags.FromHost )] public float Spacing { get; set; } = 36f;

	/// <summary>Local z of the pallet's bottom and top (the pots stand on the top).</summary>
	[Sync( SyncFlags.FromHost )] public float BottomZ { get; set; }
	[Sync( SyncFlags.FromHost )] public float TopZ { get; set; } = 6f;

	/// <summary>Every site, two hex characters each, row by row: "--" empty, "00" to "fe" growing, "ff" ripe.</summary>
	[Sync( SyncFlags.FromHost )] public string Sites { get; set; } = "";

	/// <summary>0 to 1: 1 while the drip line delivers, running down over <see cref="DryMinutes"/> once it stops.</summary>
	[Sync( SyncFlags.FromHost )] public float Moisture { get; set; }

	/// <summary>The linked <see cref="WaterReservoir"/>'s GameObject id, or empty.</summary>
	[Sync( SyncFlags.FromHost )] public string ReservoirId { get; set; } = "";

	/// <summary>Growing sites within a grow light's reach at the last tick.</summary>
	[Sync( SyncFlags.FromHost )] public int LitSites { get; set; }

	[Sync( SyncFlags.FromHost )] public float Health { get; set; } = 150f;

	public int SiteCount => Math.Max( 0, Cols * Rows );

	public Connection Owner => GameObject.GetComponent<Ownable>()?.Owner;

	/// <summary>The bed's price at the current convars.</summary>
	public static int Price => Math.Max( 0, SitePrice ) * Math.Clamp( BedCols, 1, 9 ) * Math.Clamp( BedRows, 1, 9 );

	/// <summary>Half the footprint, local x and y.</summary>
	public Vector2 HalfExtents => new( Cols * Spacing * 0.5f + Margin, Rows * Spacing * 0.5f + Margin );

	/// <summary>Local z of the plane a player aims at (about the pots' rims).</summary>
	float AimZ => TopZ + 8f;

	float[] _growth = Array.Empty<float>(); // host truth, -1 = empty
	RealTimeSince _sinceTick;
	bool _broken;

	// ---- the grid ----

	/// <summary>A site's centre on the pallet's top, in the bed's space.</summary>
	public Vector3 SiteLocal( int index )
	{
		var cols = Math.Max( 1, Cols );
		var col = index % cols;
		var row = index / cols;
		return new Vector3( (col - (Cols - 1) * 0.5f) * Spacing, (row - (Rows - 1) * 0.5f) * Spacing, TopZ );
	}

	public static WeedStage StageOf( float growth ) => growth < 0f ? WeedStage.Empty
		: growth >= 1f ? WeedStage.Ripe
		: growth >= 0.6f ? WeedStage.Growing
		: growth >= 0.25f ? WeedStage.Young
		: WeedStage.Sprout;

	static string Encode( float[] growth )
	{
		var sb = new System.Text.StringBuilder( growth.Length * 2 );
		foreach ( var g in growth )
		{
			if ( g < 0f ) { sb.Append( "--" ); continue; }
			var v = g >= 1f ? 255 : Math.Clamp( (int)(g * 255f), 0, 254 );
			sb.Append( v.ToString( "x2" ) );
		}
		return sb.ToString();
	}

	string _decodedFrom;
	float[] _decoded = Array.Empty<float>();

	/// <summary>Every site's growth on this peer (-1 empty, 0 to 1), from <see cref="Sites"/> (the host's own on the host).</summary>
	public float[] Growth
	{
		get
		{
			if ( Networking.IsHost && _growth.Length == SiteCount && SiteCount > 0 ) return _growth;

			var sites = Sites ?? "";
			if ( ReferenceEquals( sites, _decodedFrom ) && _decoded.Length == SiteCount ) return _decoded;

			var count = SiteCount;
			var result = new float[count];
			for ( var i = 0; i < count; i++ )
			{
				if ( i * 2 + 1 >= sites.Length ) { result[i] = -1f; continue; }
				var pair = sites.Substring( i * 2, 2 );
				result[i] = pair == "--" || !int.TryParse( pair, System.Globalization.NumberStyles.HexNumber, null, out var v ) ? -1f
					: v >= 255 ? 1f
					: v / 255f;
			}

			_decodedFrom = sites;
			_decoded = result;
			return result;
		}
	}

	public int PlantedCount => Growth.Count( x => x >= 0f );
	public int RipeCount => Growth.Count( x => x >= 1f );
	public int EmptyCount => Growth.Count( x => x < 0f );

	/// <summary>Host: sets the bed up before it's network spawned.</summary>
	internal void Init( int cols, int rows, float spacing, float bottomZ, float topZ )
	{
		Cols = Math.Clamp( cols, 1, 9 );
		Rows = Math.Clamp( rows, 1, 9 );
		Spacing = Math.Clamp( spacing, 16f, 96f );
		BottomZ = bottomZ;
		TopZ = topZ;
		_growth = Enumerable.Repeat( -1f, SiteCount ).ToArray();
		Sites = Encode( _growth );
	}

	void Publish() => Sites = Encode( _growth );

	/// <summary>Host: every planted site jumps to this growth (/drugtest bedgrow).</summary>
	internal void SetPlantedGrowth( float growth, bool plantEmpty )
	{
		if ( !Networking.IsHost ) return;
		EnsureHostGrid();
		for ( var i = 0; i < _growth.Length; i++ )
			if ( _growth[i] >= 0f || plantEmpty ) _growth[i] = Math.Clamp( growth, 0f, 1f );
		Publish();
	}

	void EnsureHostGrid()
	{
		if ( _growth.Length == SiteCount ) return;
		var from = Growth;
		_growth = from.Length == SiteCount ? from.ToArray() : Enumerable.Repeat( -1f, SiteCount ).ToArray();
	}

	/// <summary>The linked reservoir, if it's still there (any peer).</summary>
	public WaterReservoir Reservoir
	{
		get
		{
			if ( string.IsNullOrEmpty( ReservoirId ) || !Guid.TryParse( ReservoirId, out var id ) ) return null;
			var reservoir = Scene.Directory.FindByGuid( id )?.GetComponent<WaterReservoir>();
			return reservoir.IsValid() && !reservoir.IsBroken ? reservoir : null;
		}
	}

	/// <summary>The point on the bed's edge, at the pallet's top, nearest a world position (where the hose plugs in).</summary>
	public Vector3 EdgePointToward( Vector3 world )
	{
		var local = WorldTransform.PointToLocal( world );
		var half = HalfExtents;
		var clamped = new Vector3( Math.Clamp( local.x, -half.x, half.x ), Math.Clamp( local.y, -half.y, half.y ), TopZ );
		return WorldTransform.PointToWorld( clamped );
	}

	/// <summary>Distance from a world point to the bed's footprint (0 when over it).</summary>
	public float DistanceTo( Vector3 world )
	{
		var local = WorldTransform.PointToLocal( world );
		var half = HalfExtents;
		var dx = MathF.Max( 0f, MathF.Abs( local.x ) - half.x );
		var dy = MathF.Max( 0f, MathF.Abs( local.y ) - half.y );
		return MathF.Sqrt( dx * dx + dy * dy );
	}

	/// <summary>The site a ray points at (the nearest one to where it meets the rims' plane), or -1.</summary>
	public int SiteAt( Vector3 origin, Vector3 direction )
	{
		if ( SiteCount == 0 ) return -1;

		var o = WorldTransform.PointToLocal( origin );
		var d = WorldRotation.Inverse * direction;
		if ( d.z > -0.02f ) return -1;

		var t = (AimZ - o.z) / d.z;
		if ( t < 0f ) return -1;

		var p = o + d * t;
		var half = HalfExtents;
		if ( MathF.Abs( p.x ) > half.x + Spacing || MathF.Abs( p.y ) > half.y + Spacing ) return -1;

		var col = Math.Clamp( (int)MathF.Round( p.x / Spacing + (Cols - 1) * 0.5f ), 0, Cols - 1 );
		var row = Math.Clamp( (int)MathF.Round( p.y / Spacing + (Rows - 1) * 0.5f ), 0, Rows - 1 );
		return row * Cols + col;
	}

	// ---- host: growing ----

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost || IsProxy || _broken || _sinceTick < 1f ) return;

		var delta = (float)_sinceTick;
		_sinceTick = 0;

		EnsureHostGrid();

		// the drip line comes off if the bed and reservoir end up too far apart (or the reservoir is gone)
		var reservoir = Reservoir;
		if ( !string.IsNullOrEmpty( ReservoirId ) && (!reservoir.IsValid() || DistanceTo( reservoir.HosePoint ) > HoseLength) )
		{
			ReservoirId = "";
			reservoir = null;
			if ( Owner is { } owner )
				Notices.SendNotice( owner, "warning", Color.Orange, "A drip line came off one of your grow beds.", 4 );
		}

		var growing = 0;
		for ( var i = 0; i < _growth.Length; i++ )
			if ( _growth[i] >= 0f && _growth[i] < 1f ) growing++;

		if ( growing == 0 )
		{
			if ( LitSites != 0 ) LitSites = 0;
			return;
		}

		// which growing sites a grow light reaches (each site on its own, so one light can't cover a whole 9x9 bed)
		var reach = GrowLight.LightRadius;
		var lights = Scene.GetAll<GrowLight>()
			.Where( x => x.IsValid() && x.WorldPosition.Distance( WorldPosition ) <= reach + HalfExtents.Length + 1f )
			.Select( x => x.WorldPosition )
			.ToList();

		var baseRate = 1f / (MathF.Max( 0.05f, WeedPot.GrowMinutes ) * 60f);
		var speed = MathF.Max( 1f, WeedPot.LightSpeed );
		var lit = new bool[_growth.Length];
		var litCount = 0;
		var demand = 0f; // growth to add this tick, summed over sites
		for ( var i = 0; i < _growth.Length; i++ )
		{
			if ( _growth[i] < 0f || _growth[i] >= 1f ) continue;
			if ( lights.Count > 0 )
			{
				var at = WorldTransform.PointToWorld( SiteLocal( i ) );
				lit[i] = lights.Any( x => x.Distance( at ) <= reach );
			}
			if ( lit[i] ) litCount++;
			demand += MathF.Min( 1f - _growth[i], baseRate * (lit[i] ? speed : 1f) * delta );
		}

		if ( LitSites != litCount ) LitSites = litCount;

		// drink: the whole tick's water from the reservoir, or what's left of it
		if ( reservoir.IsValid() && (reservoir.Liters > 0f || DripLiters <= 0f) )
		{
			var need = demand * MathF.Max( 0f, DripLiters );
			reservoir.Liters = MathF.Max( 0f, reservoir.Liters - need );
			Moisture = 1f;
		}
		else if ( Moisture > 0f )
		{
			Moisture = MathF.Max( 0f, Moisture - delta / (MathF.Max( 0.05f, DryMinutes ) * 60f) );
		}

		if ( Moisture <= 0f ) return;

		for ( var i = 0; i < _growth.Length; i++ )
		{
			if ( _growth[i] < 0f || _growth[i] >= 1f ) continue;
			_growth[i] = MathF.Min( 1f, _growth[i] + baseRate * (lit[i] ? speed : 1f) * delta );
		}

		Publish();
	}

	/// <summary>Seconds until the least grown planted site is ripe, watered all the way (lit sites counted as lit).</summary>
	public float SecondsToAllRipe
	{
		get
		{
			var growth = Growth;
			var least = growth.Where( x => x >= 0f && x < 1f ).DefaultIfEmpty( 1f ).Min();
			var speed = LitSites > 0 && LitSites >= growth.Count( x => x >= 0f && x < 1f ) ? MathF.Max( 1f, WeedPot.LightSpeed ) : 1f;
			return MathF.Max( 0f, (1f - least) * MathF.Max( 0.05f, WeedPot.GrowMinutes ) * 60f / speed );
		}
	}

	// ---- pressing ----

	static Player GetPlayer( IPressable.Event e ) => e.Source.IsValid() ? e.Source.GameObject.Root.GetComponent<Player>() : null;

	int AimedSite( Player player )
	{
		if ( !player.IsValid() ) return -1;
		var eyes = player.EyeTransform;
		return SiteAt( eyes.Position, eyes.Forward );
	}

	/// <summary>On this peer: the reservoir whose drip line the local player is holding, if any.</summary>
	public static WaterReservoir LocalLinking()
	{
		if ( Game.ActiveScene is null || Connection.Local is null ) return null;
		var me = Connection.Local.Id.ToString();
		return Game.ActiveScene.GetAll<WaterReservoir>().FirstOrDefault( x => x.IsValid() && x.LinkingFor == me );
	}

	string WaterLine()
	{
		var reservoir = Reservoir;
		if ( reservoir.IsValid() && (reservoir.Liters > 0f || DripLiters <= 0f) )
			return $"Drip line on (reservoir {(int)reservoir.Liters} / {(int)WaterReservoir.Capacity} L)";

		var dry = Moisture > 0f ? $", dry in {JobManager.FormatCooldown( Moisture * DryMinutes * 60f )}" : ", DRY: plants have stopped";
		return reservoir.IsValid() ? $"Reservoir EMPTY{dry}" : $"No drip line{dry}";
	}

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e )
	{
		var player = GetPlayer( e );
		var data = player?.PlayerData;
		var growth = Growth;
		var planted = growth.Count( x => x >= 0f );
		var ripe = growth.Count( x => x >= 1f );
		var size = $"{Cols}x{Rows}";

		if ( CitySystem.IsOfficer( data ) )
			return new IPressable.Tooltip( "Seize grow bed", "gavel",
				planted > 0 ? $"{planted} weed plants. E: seize the bed (+{MoneyFormatter.Format( planted * Math.Max( 0, BedRaidBounty ) )})" : "An empty grow bed. E: seize it" );

		var title = $"Grow bed {size}: {planted}/{SiteCount} planted{(ripe > 0 ? $", {ripe} ripe" : "")}";

		var linking = LocalLinking();
		if ( linking.IsValid() && Owner == Connection.Local )
		{
			var on = ReservoirId == linking.GameObject.Id.ToString();
			return new IPressable.Tooltip( title, "water_drop", on ? "E: take the drip line off this bed" : $"E: connect the drip line here ({(int)DistanceTo( linking.HosePoint )} of {(int)HoseLength} units)" );
		}

		var site = AimedSite( player );
		var siteText = "";
		if ( site >= 0 && site < growth.Length )
		{
			var g = growth[site];
			siteText = g < 0f ? "This site: empty. " : $"This plant: {WeedPot.StageName( StageOf( g ) )}{(g < 1f ? $" {(int)(g * 100f)}%" : "")}. ";
		}

		string action;
		if ( ripe > 0 ) action = $"E: harvest {ripe} ripe ({ripe * Math.Max( 1, BedYield )} bags)";
		else if ( site >= 0 && site < growth.Length && growth[site] < 0f ) action = "E: plant a seed here, Shift+E: plant every empty site";
		else if ( planted < SiteCount ) action = "Shift+E: plant every empty site";
		else action = planted > 0 ? $"All ripe in about {JobManager.FormatCooldown( SecondsToAllRipe )}" : "";

		var lights = LitSites > 0 ? $", {LitSites} under grow lights" : "";
		return new IPressable.Tooltip( title, ripe > 0 ? "grass" : "yard", $"{siteText}{WaterLine()}{lights}. {action}" );
	}

	bool IPressable.CanPress( IPressable.Event e ) => GetPlayer( e ) is { } player && !player.IsDowned && player.Health > 0;

	bool IPressable.Press( IPressable.Event e )
	{
		var player = GetPlayer( e );
		if ( player.IsValid() && !player.IsProxy )
			RequestUse( AimedSite( player ), Input.Down( "run" ) );

		return true;
	}

	void Tell( Connection to, string icon, Color color, string text, float seconds = 3f )
	{
		if ( to is not null )
			Notices.SendNotice( to, icon, color, text, seconds );
	}

	/// <summary>The presser asks for whatever comes next: seize (police), connect a line, harvest, plant.</summary>
	[Rpc.Host]
	public void RequestUse( int site, bool all )
	{
		var caller = Rpc.Caller;
		var data = PlayerData.For( caller );
		var player = data.IsValid() ? data.Player : null;
		if ( !player.IsValid() || player.Health <= 0 || player.IsDowned || GameObject.IsDestroyed || _broken ) return;
		if ( DistanceTo( player.WorldPosition ) > UseReach ) return;
		if ( data.IsJailed ) return;

		Use( data, caller, site, all );
	}

	/// <summary>Host: does the next thing for this player (also /drugtest).</summary>
	internal void Use( PlayerData data, Connection caller, int site, bool all )
	{
		EnsureHostGrid();
		var mine = GameObject.HasAccess( caller );

		if ( CitySystem.IsOfficer( data ) )
		{
			Seize( data );
			return;
		}

		// holding a drip line from a reservoir: connect it here, or take it off
		var linking = WaterReservoir.LinkingBy( caller );
		if ( linking.IsValid() )
		{
			if ( !mine ) { Tell( caller, "block", Color.Orange, "That isn't your grow bed." ); return; }

			var id = linking.GameObject.Id.ToString();
			if ( ReservoirId == id )
			{
				ReservoirId = "";
				Tell( caller, "water_drop", Color.Yellow, "Drip line taken off this bed." );
				return;
			}

			if ( DistanceTo( linking.HosePoint ) > HoseLength )
			{
				Tell( caller, "block", Color.Orange, $"Too far from the reservoir: a drip line reaches {(int)MathF.Round( HoseLength * 0.0254f )} m." );
				return;
			}

			ReservoirId = id;
			linking.KeepLinking();
			Tell( caller, "water_drop", Color.Green, "Drip line connected. E on more beds to run it on, or E on the reservoir to put it down." );
			return;
		}

		var ripe = _growth.Count( x => x >= 1f );
		if ( ripe > 0 )
		{
			Harvest( data, caller, mine );
			return;
		}

		if ( !mine ) { Tell( caller, "block", Color.Orange, "That isn't your grow bed." ); return; }
		if ( !DrugCatalog.IsWeedGrower( data ) ) { Tell( caller, "block", Color.Orange, "Only Weed Growers plant here (M menu, Jobs)." ); return; }

		var aimedEmpty = site >= 0 && site < _growth.Length && _growth[site] < 0f;
		if ( !all && !aimedEmpty )
		{
			var planted = _growth.Count( x => x >= 0f );
			Tell( caller, "info", Color.Yellow, planted == 0
				? "Aim at a site and press E to plant a seed, or Shift+E to plant them all."
				: $"{planted} growing. {WaterLine()}. All ripe in about {JobManager.FormatCooldown( SecondsToAllRipe )}." );
			return;
		}

		// the aimed site first, then (Shift) every other empty one, as far as the seeds go
		var targets = new System.Collections.Generic.List<int>();
		if ( aimedEmpty ) targets.Add( site );
		if ( all )
			for ( var i = 0; i < _growth.Length; i++ )
				if ( _growth[i] < 0f && i != site ) targets.Add( i );

		if ( targets.Count == 0 ) { Tell( caller, "info", Color.Yellow, "Every site is planted." ); return; }

		var seeds = data.TakeFromPockets( DrugCatalog.WeedSeed, targets.Count );
		if ( seeds <= 0 ) { Tell( caller, "block", Color.Orange, "You have no seeds. Buy some in the M menu (Shop, Drugs)." ); return; }

		for ( var i = 0; i < seeds; i++ )
			_growth[targets[i]] = 0f;
		Publish();

		var water = Reservoir.IsValid() ? "" : " Run a drip line to it from a reservoir (E on the reservoir, then E here).";
		Tell( caller, "yard", Color.Green, $"Planted {seeds} seed{(seeds == 1 ? "" : "s")}{(seeds < targets.Count ? $" (out of seeds; {targets.Count - seeds} sites left)" : "")}.{water}", 4f );
	}

	void Harvest( PlayerData data, Connection caller, bool mine )
	{
		var stealing = !mine;
		if ( stealing && !(WeedPot.StealHarvest && CrimeSystem.IsCriminal( data )) )
		{
			Tell( caller, "block", Color.Orange, "That isn't your grow bed." );
			return;
		}

		var perPlant = Math.Max( 1, BedYield );
		var limit = stealing ? Math.Max( 1, StealSites ) : int.MaxValue;
		var plants = 0;
		for ( var i = 0; i < _growth.Length && plants < limit; i++ )
		{
			if ( _growth[i] < 1f ) continue;
			if ( !Contraband.CanGive( data, DrugCatalog.Weed, perPlant ) ) break;

			Contraband.Give( data, DrugCatalog.Weed, perPlant );
			_growth[i] = -1f;
			plants++;
		}

		if ( plants == 0 )
		{
			Tell( caller, "block", Color.Orange, "Your pockets are full." );
			return;
		}

		Publish();
		var bags = plants * perPlant;
		var left = _growth.Count( x => x >= 1f );
		Log.Info( $"[Drugs] {data.SteamId} {data.DisplayName} harvested {plants} plants ({bags} weed) from a grow bed{(stealing ? $" owned by {Owner?.DisplayName}" : "")}" );
		Tell( caller, "grass", Color.Green, $"Harvested {plants} plant{(plants == 1 ? "" : "s")}: {bags} bags of weed (pockets, I).{(left > 0 ? $" {left} ripe left{(stealing ? "" : "; your pockets are full")}." : "")} Sell to the drug buyer: /dealer.", 4f );

		if ( stealing && Owner is { } owner && owner != caller )
			Tell( owner, "warning", Color.Orange, $"Someone took {plants} ripe plant{(plants == 1 ? "" : "s")} from one of your grow beds.", 4f );
	}

	void Seize( PlayerData officer )
	{
		var planted = _growth.Count( x => x >= 0f );
		_broken = true;

		var bounty = planted * Math.Max( 0, BedRaidBounty );
		if ( bounty > 0 )
			officer.GiveMoney( bounty );

		Log.Info( $"[Drugs] {officer.SteamId} {officer.DisplayName} seized a grow bed owned by {Owner?.DisplayName} ({planted} plants, bounty {bounty})" );
		Tell( officer.Network.Owner, "gavel", Color.Green, bounty > 0 ? $"Grow bed seized, {planted} plants: +{MoneyFormatter.Format( bounty )}." : "Grow bed seized.", 4f );
		if ( Owner is { } owner )
			Tell( owner, "warning", Color.Red, $"Police seized one of your grow beds{(planted > 0 ? $" ({planted} plants)" : "")}.", 4f );

		CookStation.PlayBreakEffects( WorldPosition );
		GameObject.Destroy();
	}

	void IPhysgunEvent.OnPhysgunGrab( IPhysgunEvent.GrabEvent e )
	{
		var owner = Owner;
		if ( owner is not null && e.Grabber != owner )
			e.Cancelled = true;
	}

	void IDamageable.OnDamage( in DamageInfo damage )
	{
		if ( !Networking.IsHost || _broken || GameObject.IsDestroyed || damage.Damage <= 0f ) return;

		Health = MathF.Max( 0f, Health - damage.Damage );
		if ( Health > 0f ) return;

		_broken = true;
		if ( Owner is { } owner )
			Tell( owner, "warning", Color.Orange, "One of your grow beds was smashed.", 4f );

		CookStation.PlayBreakEffects( WorldPosition );
		GameObject.Destroy();
	}

	// ---- spawning and counting ----

	public static int CountOwned( Connection owner )
	{
		if ( owner is null || Game.ActiveScene is null ) return 0;
		return Game.ActiveScene.GetAll<GrowBed>().Count( x => x.IsValid() && x.Owner == owner );
	}

	/// <summary>Host: an empty grow bed of the player's on the floor in front of them, sized by the convars.</summary>
	public static bool TrySpawn( Player owner )
	{
		if ( !Networking.IsHost || !owner.IsValid() ) return false;

		var cols = Math.Clamp( BedCols, 1, 9 );
		var rows = Math.Clamp( BedRows, 1, 9 );
		var spacing = Math.Clamp( BedSpacing, 16f, 96f );
		var half = MathF.Max( cols, rows ) * spacing * 0.5f + Margin;

		// in front of the player, clear of them (a 9x9 bed is over 3 m across)
		var forward = owner.EyeTransform.Forward.WithZ( 0 ).Normal;
		if ( forward.Length.AlmostEqual( 0f ) ) forward = owner.WorldRotation.Forward;
		// but not through a wall: stop the bed's far edge short of whatever is in the way
		var reach = half + 40f;
		var chest = owner.WorldPosition + Vector3.Up * 40f;
		var wall = Game.SceneTrace.Ray( chest, chest + forward * (reach + half) )
			.IgnoreGameObjectHierarchy( owner.GameObject )
			.WithoutTags( "player" )
			.Run();
		if ( wall.Hit ) reach = wall.Distance - half - 4f;

		// too close to a wall for the bed to fit in front: say so instead of sinking half of it into the wall
		// (seen 2026-12-14 with the player a pace from a wall: the bed's centre landed on the player)
		if ( reach < half * 0.5f )
		{
			if ( owner.Network.Owner is { } who )
				Notices.SendNotice( who, "block", Color.Orange, "Not enough room for a grow bed here. Step back from the wall.", 3 );
			return false;
		}

		var at = owner.WorldPosition + forward * reach;

		var modelPath = PalletModel;
		var go = CookStation.SpawnProp( owner, modelPath, Color.White, "Grow bed", at );
		if ( go is null )
		{
			modelPath = FallbackModel;
			go = CookStation.SpawnProp( owner, modelPath, Color.White, "Grow bed", at );
		}
		if ( go is null ) return false;

		var model = Model.Load( modelPath );
		var bottom = model.Bounds.Mins.z;
		var top = modelPath == PalletModel ? model.Bounds.Maxs.z : bottom + 6f;

		// one box over the whole grid; every peer draws the pallets, pots and plants itself (GrowBedVisual)
		go.Components.Get<ModelRenderer>()?.Destroy();
		go.Components.Get<ModelCollider>()?.Destroy();

		var bed = go.Components.Create<GrowBed>();
		bed.Init( cols, rows, spacing, bottom, top );
		bed.Health = BedHealth;

		var height = top - bottom + 10f; // pallet plus the pots, so aiming at the pots hits the bed
		var box = go.Components.Create<BoxCollider>();
		box.Scale = new Vector3( bed.HalfExtents.x * 2f, bed.HalfExtents.y * 2f, height );
		box.Center = new Vector3( 0f, 0f, bottom + height * 0.5f );

		go.Components.Create<GrowBedVisual>();

		go.Enabled = true;
		go.NetworkSpawn();
		return true;
	}
}

/// <summary>
/// Draws a <see cref="GrowBed"/> on this peer, never networked: pallets tiled to the bed's footprint, then a pot and a
/// plant per site in WeedPotVisual's look (the KeepItDev models once loaded, the plant nested in its pot and scaling
/// smoothly with its growth; stock buckets until then), the drip lines along the rows and the hose to the reservoir.
/// No collider per plant, no shadows unless <see cref="GrowBed.Shadows"/>, nothing but the pallets past
/// <see cref="GrowBed.DrawDistance"/>, and the per-site renderers are only touched when the grid string changes.
/// </summary>
public sealed class GrowBedVisual : Component
{
	readonly System.Collections.Generic.List<ModelRenderer> _pallets = new();
	readonly System.Collections.Generic.List<ModelRenderer> _pots = new();
	readonly System.Collections.Generic.List<ModelRenderer> _plants = new();
	(int cols, int rows, float spacing, float bottom, float top) _built;
	string _drawnKey;
	RealTimeSince _sinceCheck = 999f;

	GameObject _lines;
	LineRenderer _hose;
	LineRenderer _header;
	readonly System.Collections.Generic.List<LineRenderer> _drips = new();
	Vector3 _hoseFrom, _hoseTo;
	bool _dripsShown;

	/// <summary>A site's plant scale through its life, as WeedPotVisual (sprout from 30%, the small plant to full, medium, big).</summary>
	static readonly (float From, float To)[] StageGrowth =
	{
		(0f, 0f),
		(0.30f, 0.65f),
		(0.65f, 1.00f),
		(0.70f, 1.00f),
		(1.00f, 1.00f),
	};

	protected override void OnStart()
	{
		if ( Application.IsDedicatedServer ) return;
		CloudModels.Preload( WeedPot.PotModels );
	}

	protected override void OnDestroy()
	{
		if ( _lines.IsValid() ) _lines.Destroy();
		_lines = null;
	}

	ModelRenderer MakeRenderer( string name )
	{
		var go = Scene.CreateObject();
		go.Name = name;
		go.NetworkMode = NetworkMode.Never;
		go.Flags |= GameObjectFlags.NotSaved;
		go.SetParent( GameObject, false );
		go.LocalTransform = global::Transform.Zero;
		var renderer = go.Components.Create<ModelRenderer>();
		renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		return renderer;
	}

	void Clear( System.Collections.Generic.List<ModelRenderer> list )
	{
		foreach ( var r in list )
			if ( r.IsValid() ) r.GameObject.Destroy();
		list.Clear();
	}

	void Build( GrowBed bed )
	{
		Clear( _pallets );
		Clear( _pots );
		Clear( _plants );
		_drawnKey = null;
		_built = (bed.Cols, bed.Rows, bed.Spacing, bed.BottomZ, bed.TopZ);

		// pallets tiled over the footprint, each stretched a little to fit
		var pallet = Model.Load( GrowBed.PalletModel );
		if ( pallet is null || pallet.IsError ) pallet = Model.Load( GrowBed.FallbackModel );
		if ( pallet is not null && !pallet.IsError )
		{
			var half = bed.HalfExtents;
			var size = pallet.Bounds.Size;
			var nx = Math.Max( 1, (int)MathF.Round( half.x * 2f / MathF.Max( 1f, size.x ) ) );
			var ny = Math.Max( 1, (int)MathF.Round( half.y * 2f / MathF.Max( 1f, size.y ) ) );
			var scale = new Vector3( half.x * 2f / nx / MathF.Max( 1f, size.x ), half.y * 2f / ny / MathF.Max( 1f, size.y ), MathF.Max( 0.05f, (bed.TopZ - bed.BottomZ) / MathF.Max( 0.5f, size.z ) ) );
			for ( var x = 0; x < nx; x++ )
				for ( var y = 0; y < ny; y++ )
				{
					var r = MakeRenderer( "Bed pallet" );
					r.Model = pallet;
					var centre = new Vector3( -half.x + (x + 0.5f) * half.x * 2f / nx, -half.y + (y + 0.5f) * half.y * 2f / ny, 0f );
					r.GameObject.LocalPosition = new Vector3( centre.x - pallet.Bounds.Center.x * scale.x, centre.y - pallet.Bounds.Center.y * scale.y, bed.BottomZ - pallet.Bounds.Mins.z * scale.z );
					r.GameObject.LocalScale = scale;
					_pallets.Add( r );
				}
		}

		for ( var i = 0; i < bed.SiteCount; i++ )
		{
			_pots.Add( MakeRenderer( "Bed pot" ) );
			_plants.Add( MakeRenderer( "Bed plant" ) );
		}
	}

	protected override void OnUpdate()
	{
		if ( Application.IsDedicatedServer ) return;

		var bed = GameObject.GetComponent<GrowBed>();
		if ( !bed.IsValid() || bed.SiteCount == 0 ) return;

		UpdateHose( bed );

		if ( _sinceCheck < 0.25f ) return;
		_sinceCheck = 0;

		// the prop's own renderer can come back after spawn (as on the pots): the pallets are ours
		if ( GameObject.Components.Get<ModelRenderer>() is { } own && own.Enabled )
			own.Enabled = false;

		if ( _built != (bed.Cols, bed.Rows, bed.Spacing, bed.BottomZ, bed.TopZ) || _pots.Count != bed.SiteCount || _pots.Any( x => !x.IsValid() ) )
			Build( bed );

		var camera = Scene.Camera;
		var far = camera.IsValid() && bed.DistanceTo( camera.WorldPosition ) > GrowBed.DrawDistance;

		var stock = Model.Load( WeedPot.StockPotModel );
		var empty = CloudModels.Get( WeedPot.PotModels[0] );
		var models = new Model[4];
		for ( var m = 1; m < 4; m++ ) models[m] = CloudModels.Get( WeedPot.PotModels[m] );

		var key = $"{bed.Sites}|{far}|{empty is not null}|{models[1] is not null}{models[2] is not null}{models[3] is not null}|{GrowBed.Shadows}|{WeedPot.RipeScale}|{WeedPot.GrowingScale}";
		if ( key == _drawnKey ) return;
		_drawnKey = key;

		var growth = bed.Growth;
		var shadows = GrowBed.Shadows ? ModelRenderer.ShadowRenderType.On : ModelRenderer.ShadowRenderType.Off;
		for ( var i = 0; i < _pots.Count; i++ )
		{
			var pot = _pots[i];
			var plant = _plants[i];
			if ( far || stock is null )
			{
				pot.Enabled = false;
				plant.Enabled = false;
				continue;
			}

			var site = bed.SiteLocal( i );
			var g = i < growth.Length ? growth[i] : -1f;

			// pots the size of the single plant pot's bucket (so plants match the pots'), never wider than the site allows
			var potWidth = MathF.Min( stock.Bounds.Size.x, bed.Spacing * 0.8f );
			if ( empty is null )
			{
				Place( pot, stock, potWidth / MathF.Max( 1f, stock.Bounds.Size.x ), site, site.z );
				plant.Enabled = false;
				continue;
			}

			var fit = potWidth / MathF.Max( 1f, empty.Bounds.Size.x );
			Place( pot, empty, fit, site, site.z );

			var stage = GrowBed.StageOf( g );
			var index = stage switch
			{
				WeedStage.Sprout or WeedStage.Young => 1,
				WeedStage.Growing => 2,
				WeedStage.Ripe => 3,
				_ => 0,
			};
			var model = index == 0 ? null : models[index];
			if ( model is null )
			{
				plant.Enabled = false;
				continue;
			}

			var (lo, hi) = stage switch
			{
				WeedStage.Sprout => (0f, 0.25f),
				WeedStage.Young => (0.25f, 0.6f),
				WeedStage.Growing => (0.6f, 1f),
				_ => (1f, 1f),
			};
			var t = hi > lo ? Math.Clamp( (g - lo) / (hi - lo), 0f, 1f ) : 1f;
			var (from, to) = StageGrowth[(int)stage];
			var stageScale = index switch { 2 => WeedPot.GrowingScale, 3 => WeedPot.RipeScale, _ => 1f };
			var k = fit * stageScale * MathX.Lerp( from, to, t );

			// nested in the pot with the rims level, as on the single pots
			var rim = site.z + empty.Bounds.Size.z * fit;
			Place( plant, model, k, site, rim - empty.Bounds.Size.z * k );
			plant.RenderType = shadows;
		}
	}

	/// <summary>Draws <paramref name="model"/> at <paramref name="scale"/>, centred on a site, its bottom at <paramref name="bottomZ"/>.</summary>
	static void Place( ModelRenderer renderer, Model model, float scale, Vector3 site, float bottomZ )
	{
		if ( renderer.Model != model ) renderer.Model = model;
		renderer.Enabled = true;

		var bounds = model.Bounds;
		var centre = bounds.Center * scale;
		renderer.GameObject.LocalTransform = new Transform(
			new Vector3( site.x - centre.x, site.y - centre.y, bottomZ - bounds.Mins.z * scale ),
			Rotation.Identity,
			scale );
	}

	// ---- the hose and drip lines (world-space lines on one local object) ----

	LineRenderer MakeLine( float width )
	{
		var line = _lines.AddComponent<LineRenderer>();
		line.UseVectorPoints = true;
		line.VectorPoints = new System.Collections.Generic.List<Vector3>();
		line.Face = SceneLineObject.FaceMode.Cylinder;
		line.Width = width;
		line.Color = new Color( 0.06f, 0.07f, 0.06f );
		line.Lighting = true;
		line.Opaque = true;
		line.CastShadows = false;
		// no material override: with materials/default/white.vmat the line ignored its Color and drew white (seen 2026-12-14)
		return line;
	}

	void UpdateHose( GrowBed bed )
	{
		var reservoir = bed.Reservoir;
		if ( !reservoir.IsValid() )
		{
			if ( _lines.IsValid() ) _lines.Enabled = false;
			_dripsShown = false;
			return;
		}

		// a map cleanup clears local leftovers like ours: draw it again
		if ( !_lines.IsValid() )
		{
			_lines = Scene.CreateObject();
			_lines.Name = "Grow bed drip lines (local)";
			_lines.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
			_lines.NetworkMode = NetworkMode.Never;
			_lines.Tags.Add( "debris", "clientside" );
			_hose = MakeLine( 1.2f );
			_header = MakeLine( 0.8f );
			_drips.Clear();
			_dripsShown = false;
			_hoseFrom = _hoseTo = Vector3.Zero;
		}

		_lines.Enabled = true;

		var from = reservoir.HosePoint;

		// the rows' drip lines run along the bed's X; a header pipe across the end nearest the reservoir joins them,
		// and the hose feeds that header (2026-12-14: "they're missing one like horizontal connector")
		var half = bed.HalfExtents;
		var localFrom = bed.WorldTransform.PointToLocal( from );
		var xEnd = (localFrom.x >= 0f ? 1f : -1f) * (half.x - 1f);
		var yFirst = RowY( bed, 0 );
		var yLast = RowY( bed, bed.Rows - 1 );
		var zTop = bed.TopZ + 1f;
		var to = bed.WorldTransform.PointToWorld( new Vector3( xEnd, Math.Clamp( localFrom.y, MathF.Min( yFirst, yLast ), MathF.Max( yFirst, yLast ) ), zTop ) );
		var moved = from.Distance( _hoseFrom ) > 0.5f || to.Distance( _hoseTo ) > 0.5f;
		if ( !moved && _dripsShown ) return;

		_hoseFrom = from;
		_hoseTo = to;

		// the hose lies slack, on the floor between the two
		var floor = bed.WorldTransform.PointToWorld( new Vector3( 0, 0, bed.BottomZ ) ).z + 1f;
		var distance = from.Distance( to );
		var sag = 4f + MathF.Min( MathF.Max( 0f, GrowBed.HoseLength - distance ) * 0.3f, 40f );
		var points = new System.Collections.Generic.List<Vector3>();
		const int count = 12;
		for ( var i = 0; i < count; i++ )
		{
			var t = i / (float)(count - 1);
			var p = Vector3.Lerp( from, to, t ) + Vector3.Down * (sag * 4f * t * (1f - t));
			var low = MathF.Min( floor, MathF.Min( from.z, to.z ) );
			if ( p.z < low ) p = p.WithZ( low );
			points.Add( p );
		}
		_hose.VectorPoints = points;

		// the header across the near end, from the first row's line to the last
		if ( _header.IsValid() )
		{
			_header.VectorPoints = new System.Collections.Generic.List<Vector3>
			{
				bed.WorldTransform.PointToWorld( new Vector3( xEnd, yFirst, zTop ) ),
				bed.WorldTransform.PointToWorld( new Vector3( xEnd, yLast, zTop ) ),
			};
		}

		// a thin drip line along each row, beside the pots, a little above the pallet
		while ( _drips.Count < bed.Rows ) _drips.Add( MakeLine( 0.5f ) );
		for ( var r = 0; r < _drips.Count; r++ )
		{
			var line = _drips[r];
			if ( r >= bed.Rows ) { line.Enabled = false; continue; }
			line.Enabled = true;
			var y = RowY( bed, r );
			var z = zTop;
			line.VectorPoints = new System.Collections.Generic.List<Vector3>
			{
				bed.WorldTransform.PointToWorld( new Vector3( -half.x + 1f, y, z ) ),
				bed.WorldTransform.PointToWorld( new Vector3( half.x - 1f, y, z ) ),
			};
		}

		_dripsShown = true;
	}

	/// <summary>A row's drip line, across the bed (local Y), beside its pots.</summary>
	static float RowY( GrowBed bed, int row ) => (row - (bed.Rows - 1) * 0.5f) * bed.Spacing + bed.Spacing * 0.42f;
}
