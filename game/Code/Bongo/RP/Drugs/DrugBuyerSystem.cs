using Bongo.UI;
using Sandbox.UI;

/// <summary>
/// bongo.game: where the drug buyer stands right now, for every peer and late joiners (the <see cref="CrimeState"/>
/// pattern). Host-owned, networked; times are the host's <see cref="Time.Now"/>.
/// </summary>
public sealed class DrugBuyerState : Component
{
	/// <summary>Index into the spot list, -1 while he has none (a map without spots).</summary>
	[Sync( SyncFlags.FromHost )] public int Spot { get; set; } = -1;

	/// <summary>His feet.</summary>
	[Sync( SyncFlags.FromHost )] public Vector3 Position { get; set; }

	[Sync( SyncFlags.FromHost )] public float Yaw { get; set; }

	/// <summary>"the alley behind the supermarket".</summary>
	[Sync( SyncFlags.FromHost )] public string Place { get; set; }

	/// <summary>When he moves on.</summary>
	[Sync( SyncFlags.FromHost )] public float MovesAt { get; set; }

	/// <summary>Counts moves, so peers notice a move even back to an old spot.</summary>
	[Sync( SyncFlags.FromHost )] public int Moves { get; set; }

	public bool HasSpot => Spot >= 0;

	public static DrugBuyerState Current => Game.ActiveScene?.Get<DrugBuyerState>();

	public static DrugBuyerState Create( Scene scene )
	{
		var go = scene.CreateObject();
		go.Name = "Drug buyer state";
		var state = go.Components.Create<DrugBuyerState>();
		go.NetworkSpawn( null );
		go.Network.SetOwnerTransfer( OwnerTransfer.Fixed );
		return state;
	}
}

/// <summary>
/// bongo.game: the drug buyer (docs/crime-launch-plan.md, slice A; docs/jobs-crime-and-trade.md 4.4 and 5.9). One NPC
/// who buys weed and meth, standing in a back alley that changes every <see cref="MoveMinutes"/>. Criminal jobs find him
/// with <c>/dealer</c> (a chat line plus a marker for <see cref="MarkerSeconds"/>). He won't deal while an officer is
/// within <see cref="PoliceRadius"/>, and each sale has a <see cref="TipChance"/> of an anonymous tip-off: the seller
/// becomes wanted and police get a 911 alarm at the spot.
///
/// Host: picks the spot (the map rules' <see cref="DoorRules.DrugBuyerSpots"/>, else <see cref="RockfordSpots"/> on
/// Rockford), finds a clear place to stand near it, sells. Every peer: builds his body locally (never networked, like the
/// shopkeepers) and moves it when the synced <see cref="DrugBuyerState"/> changes.
/// </summary>
public sealed class DrugBuyerSystem : GameObjectSystem<DrugBuyerSystem>
{
	/// <summary>How close a seller must stand (feet to his feet).</summary>
	public const float SellReach = 200f;

	[Title( "Drug Buyer: Minutes Per Spot" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 103 ), Range( 1, 120 ), Step( 1 )]
	[ConVar( "bongo.drugs.buyer_move_minutes", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Minutes the drug buyer stays at one spot before he moves to another." )]
	public static float MoveMinutes { get; set; } = 15f;

	[Title( "Drug Buyer: Tip-off Chance" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 104 ), Range( 0, 1 ), Step( 0.05f )]
	[ConVar( "bongo.drugs.tip_chance", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Chance (0 to 1) that a sale to the drug buyer gets an anonymous tip to the police: the seller becomes wanted and police get an alarm at the spot." )]
	public static float TipChance { get; set; } = 0.2f;

	[Title( "Drug Buyer: Police Radius" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 105 ), Range( 0, 5000 ), Step( 50 )]
	[ConVar( "bongo.drugs.buyer_police_radius", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "The drug buyer won't deal while a police officer is this close to him (units; 0 = never refuses)." )]
	public static float PoliceRadius { get; set; } = 900f;

	[Title( "Drug Buyer: Marker Seconds" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 106 ), Range( 0, 600 ), Step( 5 )]
	[ConVar( "bongo.drugs.marker_seconds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds the marker from /dealer stays on the asker's screen (0 = no marker, just the chat line)." )]
	public static float MarkerSeconds { get; set; } = 90f;

	/// <summary>
	/// Rockford, when its rules have no spots (a compiled .rpdoors from before the field existed): back alleys by the
	/// map's dumpsters, read from the scene file (2026-12-14; the names are guesses from the door areas, not walked in
	/// game). The same list is in rockford.rpdoors. He stands at the nearest clear spot a few metres from each.
	/// </summary>
	static readonly (string Name, Vector3 Position)[] RockfordSpots =
	[
		("the alley east of the town hall", new Vector3( -3496f, -4400f, 8f )),
		("the downtown alley north of the town hall", new Vector3( -4304f, -3120f, 8f )),
		("the back of the car dealership", new Vector3( -2840f, -1864f, 0f )),
		("the alley behind the plateau shops", new Vector3( -1912f, 3832f, 536f )),
		("behind the east gas station", new Vector3( 1035f, 4390f, 536f )),
		("behind the supermarket", new Vector3( 2088f, 6888f, 536f )),
		("the alley west of the supermarket", new Vector3( -696f, 6120f, 536f )),
	];

	static readonly string[] Outfit =
	[
		"models/citizen_clothes/body/human01.clothing",
		"models/citizen_clothes/jacket/hoodie/hoodie_black.clothing",
		"models/citizen_clothes/hat/beanie/beanie.clothing",
		"models/citizen_clothes/trousers/jeans/jeans_black.clothing",
		"models/citizen_clothes/shoes/sneakers/sneakers.clothing",
	];

	readonly List<MapSpot> _spots = new();
	RealTimeSince _sinceTick;
	RealTimeSince _sinceSpotsRead = 999f;

	// every peer: his body
	GameObject _body;
	int _bodyMoves = -1;

	// this client: the /dealer marker
	int _markerMoves = -1;
	float _markerUntil;
	const string MarkerKey = "drugbuyer";

	public DrugBuyerSystem( Scene scene ) : base( scene )
	{
		DrugCatalog.EnsureRegistered();

		if ( scene.IsEditor )
			return;

		Listen( Stage.StartUpdate, 16, Tick, "DrugBuyerSystem" );
	}

	void Tick()
	{
		if ( _sinceTick < 0.5f ) return;
		_sinceTick = 0;

		if ( Networking.IsHost )
			TickHost();

		if ( !Application.IsDedicatedServer )
		{
			UpdateBody();
			UpdateMarker();
		}
	}

	// ---- host: where he stands ----

	void TickHost()
	{
		if ( _sinceSpotsRead >= 10f )
		{
			_sinceSpotsRead = 0;
			ReadSpots();
		}

		var state = Scene.Get<DrugBuyerState>();
		if ( _spots.Count == 0 )
		{
			if ( state.IsValid() && state.HasSpot ) state.Spot = -1;
			return;
		}

		if ( !state.IsValid() )
			state = DrugBuyerState.Create( Scene );

		if ( !state.HasSpot || state.Spot >= _spots.Count || Time.Now >= state.MovesAt )
			Move( state, -1 );
	}

	void ReadSpots()
	{
		_spots.Clear();

		var rules = DoorRules.ForScene( Scene );
		if ( rules?.DrugBuyerSpots is { Count: > 0 } listed )
		{
			_spots.AddRange( listed.Where( x => x is not null ) );
			return;
		}

		if ( IsRockford() )
			_spots.AddRange( RockfordSpots.Select( x => new MapSpot { Name = x.Name, Position = x.Position } ) );
	}

	bool IsRockford()
	{
		var map = Scene.GetAllComponents<MapInstance>().FirstOrDefault( x => !string.IsNullOrWhiteSpace( x.MapName ) );
		var name = map?.MapName ?? LaunchArguments.Map;
		return MapIdents.IsRockford( name );
	}

	/// <summary>Host: moves him to spot <paramref name="index"/>, or a random other one (-1). False with no spots.</summary>
	internal bool Move( DrugBuyerState state, int index )
	{
		if ( !Networking.IsHost || !state.IsValid() || _spots.Count == 0 ) return false;

		if ( index < 0 || index >= _spots.Count )
		{
			index = Game.Random.Int( 0, _spots.Count - 1 );
			if ( _spots.Count > 1 && index == state.Spot )
				index = (index + 1 + Game.Random.Int( 0, _spots.Count - 2 )) % _spots.Count;
		}

		var spot = _spots[index];
		var (position, yaw) = FindStandPoint( spot.Position );

		state.Spot = index;
		state.Position = position;
		state.Yaw = yaw;
		state.Place = string.IsNullOrWhiteSpace( spot.Name ) ? "a back alley" : spot.Name;
		state.MovesAt = Time.Now + MathF.Max( 1f, MoveMinutes ) * 60f;
		state.Moves++;

		Log.Info( $"[Drugs] The drug buyer moved to {state.Place} ({position}), for {MoveMinutes:0} min." );
		return true;
	}

	/// <summary>
	/// A clear place for a person to stand within a few metres of <paramref name="anchor"/> (often a dumpster): floor at
	/// about the anchor's height, room for a body, and no wall between it and the anchor. Faces away from the anchor.
	/// Falls back to the floor under the anchor.
	/// </summary>
	(Vector3 Position, float Yaw) FindStandPoint( Vector3 anchor )
	{
		float[] rings = [72f, 100f, 130f, 48f];
		var startAngle = Game.Random.Float( 0f, 360f );
		var body = new BBox( new Vector3( -14f, -14f, 0f ), new Vector3( 14f, 14f, 64f ) );

		foreach ( var ring in rings )
		{
			for ( var i = 0; i < 12; i++ )
			{
				var angle = startAngle + i * 30f;
				var direction = Rotation.FromYaw( angle ).Forward;
				var point = anchor + direction * ring;

				var floor = Scene.Trace.Ray( point + Vector3.Up * 60f, point + Vector3.Down * 120f )
					.WithoutTags( "player", "trigger", "debris" )
					.Run();
				if ( !floor.Hit || floor.StartedSolid || floor.Normal.z < 0.8f ) continue;
				if ( MathF.Abs( floor.EndPosition.z - anchor.z ) > 40f ) continue;

				var feet = floor.EndPosition;

				var clear = Scene.Trace.Box( body, feet + Vector3.Up * 4f, feet + Vector3.Up * 5f )
					.WithoutTags( "player", "trigger", "debris" )
					.Run();
				if ( clear.Hit || clear.StartedSolid ) continue;

				// no wall between him and the dumpster (over its lid)
				var sight = Scene.Trace.Ray( anchor + Vector3.Up * 80f, feet + Vector3.Up * 50f )
					.WithoutTags( "player", "trigger", "debris" )
					.Run();
				if ( sight.Hit ) continue;

				return (feet, angle);
			}
		}

		var under = Scene.Trace.Ray( anchor + Vector3.Up * 60f, anchor + Vector3.Down * 120f ).WithoutTags( "player", "trigger" ).Run();
		return (under.Hit ? under.EndPosition : anchor, 0f);
	}

	// ---- host: selling ----

	static void Tell( PlayerData data, string icon, Color color, string text, float seconds = 4f )
	{
		if ( data?.Network.Owner is { } to )
			Notices.SendNotice( to, icon, color, text, seconds );
	}

	/// <summary>An officer within <see cref="PoliceRadius"/> of a point, on this peer.</summary>
	public static bool PoliceNear( Vector3 position )
	{
		if ( PoliceRadius <= 0f || Game.ActiveScene is null ) return false;

		foreach ( var data in PlayerData.All )
		{
			if ( !data.IsValid() || !CitySystem.IsOfficer( data ) ) continue;
			var body = data.Player;
			if ( body.IsValid() && body.Health > 0 && body.WorldPosition.Distance( position ) <= PoliceRadius ) return true;
		}

		return false;
	}

	/// <summary>Why this player can't sell to him now, or null.</summary>
	public string WhyCantSell( PlayerData data )
	{
		var state = DrugBuyerState.Current;
		var player = data.IsValid() ? data.Player : null;

		if ( !state.IsValid() || !state.HasSpot ) return "There's no drug buyer on this map.";
		if ( !player.IsValid() || player.Health <= 0 || player.IsDowned ) return "You need to be up for that.";
		if ( data.IsJailed ) return "You're in jail.";
		if ( player.WorldPosition.Distance( state.Position ) > SellReach ) return "Walk up to him.";
		if ( !CrimeSystem.IsCriminal( data ) ) return "\"I don't know you. Beat it.\" (He only deals with criminal jobs.)";
		if ( PoliceNear( state.Position ) ) return "\"Not now. There's cops around.\"";
		if ( data.CountInPockets( DrugCatalog.Weed ) + data.CountInPockets( DrugCatalog.Meth ) <= 0 )
			return "\"You got nothing I want.\" He buys weed and meth.";

		return null;
	}

	/// <summary>Host: sells every bag of weed and meth the player carries. Each sale may be tipped off to the police.</summary>
	public void TrySell( PlayerData data )
	{
		if ( !Networking.IsHost || !data.IsValid() ) return;

		var reason = WhyCantSell( data );
		if ( reason is not null )
		{
			Tell( data, "block", Color.Orange, reason, 3f );
			return;
		}

		var state = DrugBuyerState.Current;
		var weed = data.TakeFromPockets( DrugCatalog.Weed, int.MaxValue );
		var meth = data.TakeFromPockets( DrugCatalog.Meth, int.MaxValue );
		var pay = weed * DrugCatalog.BuyerPrice( DrugCatalog.Weed ) + meth * DrugCatalog.BuyerPrice( DrugCatalog.Meth );
		// selling in your own gang's turf pays more (Gangs/GangSystem; 1 outside it or for non-gang sellers)
		pay = (int)MathF.Round( pay * GangSystem.SaleMultiplier( data, state.Position ) );
		if ( weed + meth <= 0 ) return;

		data.GiveMoney( pay );

		var what = string.Join( " and ", new[] { weed > 0 ? $"{weed} weed" : null, meth > 0 ? $"{meth} meth" : null }.Where( x => x is not null ) );
		Log.Info( $"[Drugs] {data.SteamId} {data.DisplayName} sold {what} to the drug buyer at {state.Place} for {pay} ({CrimeSystem.OfficersOnline()} officers online)" );
		Tell( data, "payments", Color.Green, $"Sold {what}: +{MoneyFormatter.Format( pay )}.", 4f );

		// found him and sold: his /dealer marker goes off that seller's screen (2026-12-14: "after you do the
		// sell, the icon of showing where they are should go away")
		if ( data.Network.Owner is { } seller )
		{
			using ( Rpc.FilterInclude( seller ) )
				RpcHideMarker();
		}

		if ( TipChance > 0f && Game.Random.Float( 0f, 1f ) < TipChance )
			TipOff( data, state );
	}

	void TipOff( PlayerData seller, DrugBuyerState state )
	{
		Log.Info( $"[Drugs] Tip-off: {seller.SteamId} {seller.DisplayName} at {state.Place}" );

		seller.SetWanted( $"Drug dealing at {state.Place}" );
		EmergencyCalls.Current?.PlaceAlarm( "Anonymous tip", $"Drug deal going down at {state.Place}", state.Position );
		Tell( seller, "local_police", Color.Red, "Someone saw the deal and called it in. You're wanted: get out of there!", 5f );
	}

	// ---- host: /dealer ----

	/// <summary>Host: tells a criminal where the buyer is and puts a marker on their screen. Null when told, else why not.</summary>
	public string Locate( PlayerData data )
	{
		if ( !Networking.IsHost || !data.IsValid() ) return null;

		var state = DrugBuyerState.Current;
		if ( !CrimeSystem.IsCriminal( data ) ) return "Only criminal jobs know where the drug buyer is.";
		if ( !state.IsValid() || !state.HasSpot ) return "There's no drug buyer on this map.";

		var body = data.Player;
		var distance = body.IsValid() ? $", {(int)MathF.Round( body.WorldPosition.Distance( state.Position ) * 0.0254f )} m away" : "";
		var moves = JobManager.FormatCooldown( MathF.Max( 0f, state.MovesAt - Time.Now ) );
		RpChatCommands.Reply( data.Network.Owner, $"[Drugs] The buyer is at {state.Place}{distance}. He moves on in {moves}. Weed {MoneyFormatter.Format( DrugCatalog.BuyerPrice( DrugCatalog.Weed ) )}, meth {MoneyFormatter.Format( DrugCatalog.BuyerPrice( DrugCatalog.Meth ) )} a bag." );

		if ( MarkerSeconds > 0f && data.Network.Owner is { } to )
		{
			using ( Rpc.FilterInclude( to ) )
				RpcShowMarker( state.Moves, MarkerSeconds );
		}

		return null;
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void RpcHideMarker()
	{
		if ( Current is { } system )
			system._markerUntil = 0f;
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void RpcShowMarker( int moves, float seconds )
	{
		if ( Current is not { } system ) return;
		system._markerMoves = moves;
		system._markerUntil = Time.Now + seconds;
	}

	// ---- every peer: body and marker ----

	void UpdateBody()
	{
		var state = DrugBuyerState.Current;
		if ( !state.IsValid() || !state.HasSpot )
		{
			if ( _body.IsValid() ) _body.Destroy();
			_body = null;
			_bodyMoves = -1;
			return;
		}

		if ( !_body.IsValid() )
		{
			_body = DrugBuyerNpc.Build( Scene, Outfit );
			_bodyMoves = -1;
		}

		if ( _bodyMoves == state.Moves ) return;
		_bodyMoves = state.Moves;
		_body.WorldTransform = new Transform( state.Position, Rotation.FromYaw( state.Yaw ) );
	}

	void UpdateMarker()
	{
		var markers = WorldMarkers.Current;
		if ( markers is null ) return;

		var state = DrugBuyerState.Current;
		var show = state.IsValid() && state.HasSpot && state.Moves == _markerMoves && Time.Now < _markerUntil;
		if ( !show )
		{
			markers.Remove( MarkerKey );
			return;
		}

		markers.Set( new WorldMarker
		{
			Key = MarkerKey,
			Position = state.Position + Vector3.Up * 76f,
			Icon = "local_pharmacy",
			Title = "Drug buyer",
			Detail = state.Place,
			Color = new Color( 0.55f, 0.9f, 0.45f ),
		} );
	}

	public override void Dispose()
	{
		if ( _body.IsValid() ) _body.Destroy();
		_body = null;
		base.Dispose();
	}
}
