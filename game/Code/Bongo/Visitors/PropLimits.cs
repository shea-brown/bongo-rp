using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;
using Sandbox.UI;

/// <summary>
/// bongo.game: prop spam and visitor prop limits (2026-12-09; docs/visitor-tier.md, "Limits, spawn rate,
/// size cap, cleanup"). On the host:
///
/// - Visitor limits: how many props, building blocks, constraints, balloons, lights, text screens and other entities a visitor
///   may have out (<c>bongo.visitor.limit.*</c>). Staff are exempt (<see cref="Staff.IsStaff"/>, so /visitor tests
///   it). Sandbox's own <c>sandbox.limit.*</c> (LimitsSystem) still apply to everyone on top.
/// - A spawn rate limit for everyone but staff: a token bucket per player (<c>bongo.spawnrate.*</c>) on spawns
///   (spawn menu, spawner tool, dupes, entity spawners) and on tool actions that create something.
/// - A size cap for visitors (<c>bongo.visitor.max_size</c>): props and building blocks whose longest side is over it.
/// - A size cap on workshop models for everyone, staff included (<c>bongo.cloud.max_size</c>): refused at spawn, and
///   scaled back if anything (the Resizer, a dupe) grows one past it.
/// - A ragdoll limit for everyone (<c>bongo.limit.ragdolls</c>, 2), applied through Sandbox's LimitsSystem.
/// - Cleanup: anyone's things (staff too) go <c>bongo.visitor.cleanup_delay</c> seconds (10 min) after they leave, unless they rejoin;
///   staff's stay. /cleanup (RpChatCommands.Cleanup.cs) removes your own, or a player's for staff.
///
/// It keeps its own per-player list (by Steam ID, so it survives a rejoin) from the spawn and tool post-events,
/// since LimitsSystem's counts are private and it only counts constraints tagged "constraint", which the weld,
/// rope, ball socket, elastic, slider and no-collide tools don't tag. Each player's counts are mirrored to
/// <see cref="PlayerData"/> for the spawn menu readout (<see cref="Bongo.Visitors.PropLimitHud"/>).
/// </summary>
public sealed class PropLimits : GameObjectSystem<PropLimits>, Global.ISpawnEvents, IToolActionEvents, Global.IConnectionEvents, ISceneStartup
{
	// ---- settings ----

	[Title( "Visitor Prop Limit" ), Group( "Gameplay" ), ServerSettings.Section( "Visitors" ), Order( 44 ), Range( -1, 1024 ), Step( 1 )]
	[ConVar( "bongo.visitor.limit.props", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Props a visitor may have out at once. -1 = unlimited. Staff have no limit." )]
	public static int MaxProps { get; set; } = 50;

	[Title( "Visitor Building Block Limit" ), Group( "Gameplay" ), ServerSettings.Section( "Visitors" ), Order( 45 ), Range( -1, 1024 ), Step( 1 )]
	[ConVar( "bongo.visitor.limit.blocks", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Building blocks a visitor may have out at once. -1 = unlimited." )]
	public static int MaxBlocks { get; set; } = 100;

	[Title( "Visitor Constraint Limit" ), Group( "Gameplay" ), ServerSettings.Section( "Visitors" ), Order( 46 ), Range( -1, 1024 ), Step( 1 )]
	[ConVar( "bongo.visitor.limit.constraints", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Welds, ropes and other constraints a visitor may have at once. -1 = unlimited." )]
	public static int MaxConstraints { get; set; } = 50;

	[Title( "Visitor Balloon Limit" ), Group( "Gameplay" ), ServerSettings.Section( "Visitors" ), Order( 47 ), Range( -1, 256 ), Step( 1 )]
	[ConVar( "bongo.visitor.limit.balloons", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Balloons a visitor may have out at once. -1 = unlimited." )]
	public static int MaxBalloons { get; set; } = 10;

	[Title( "Visitor Light Limit" ), Group( "Gameplay" ), ServerSettings.Section( "Visitors" ), Order( 48 ), Range( -1, 256 ), Step( 1 )]
	[ConVar( "bongo.visitor.limit.lights", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Lights (light tool, bulb light, spotlight) a visitor may have out at once. -1 = unlimited." )]
	public static int MaxLights { get; set; } = 10;

	[Title( "Visitor Entity Limit" ), Group( "Gameplay" ), ServerSettings.Section( "Visitors" ), Order( 49 ), Range( -1, 256 ), Step( 1 )]
	[ConVar( "bongo.visitor.limit.entities", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Chairs and other entities a visitor may have out at once. -1 = unlimited." )]
	public static int MaxEntities { get; set; } = 10;

	[Title( "Visitor Max Prop Size" ), Group( "Gameplay" ), ServerSettings.Section( "Visitors" ), Order( 50 ), Range( -1, 8192 ), Step( 10 )]
	[ConVar( "bongo.visitor.max_size", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Visitors can't spawn a prop or building block whose longest side is over this many units. -1 = no cap." )]
	public static float MaxSize { get; set; } = 600f;

	[Title( "Visitor Cleanup Delay" ), Group( "Gameplay" ), ServerSettings.Section( "Visitors" ), Order( 51 ), Range( -1, 3600 ), Step( 10 )]
	[ConVar( "bongo.visitor.cleanup_delay", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds after anyone leaves (staff too) before their props are removed; rejoining in time keeps them (a crash grace). -1 = never remove." )]
	public static float CleanupDelay { get; set; } = 600f;

	[Title( "Spawn Burst" ), Group( "Gameplay" ), ServerSettings.Section( "Visitors" ), Order( 52 ), Range( 0, 50 ), Step( 1 )]
	[ConVar( "bongo.spawnrate.burst", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Spawns (and tool placements) a player can make in a quick burst before being slowed down. 0 = no rate limit. Staff aren't limited." )]
	public static int RateBurst { get; set; } = 5;

	[Title( "Spawns Per Second" ), Group( "Gameplay" ), ServerSettings.Section( "Visitors" ), Order( 53 ), Range( 0, 20 ), Step( 0.5f )]
	[ConVar( "bongo.spawnrate.per_second", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "How fast the spawn burst refills, in spawns per second. 0 = no rate limit." )]
	public static float RatePerSecond { get; set; } = 2f;

	[Title( "Workshop Prop Max Size" ), Group( "Gameplay" ), ServerSettings.Section( "Visitors" ), Order( 54 ), Range( -1, 8192 ), Step( 10 )]
	[ConVar( "bongo.cloud.max_size", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Nobody, staff included, can spawn a workshop (sbox.game) model whose longest side, mesh or collision, is over this many units, or resize one past it. -1 = no cap." )]
	public static float CloudMaxSize { get; set; } = 600f;

	[Title( "Ragdoll Limit" ), Group( "Gameplay" ), ServerSettings.Section( "Visitors" ), Order( 55 ), Range( -1, 64 ), Step( 1 )]
	[ConVar( "bongo.limit.ragdolls", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Ragdolls (characters, any model with more than one physics body) each player may have out, staff included. Sets Sandbox's sandbox.limit.ragdolls, which counts them. -1 = unlimited." )]
	public static int MaxRagdolls { get; set; } = 2;

	[Title( "Text Screen Limit" ), Group( "Gameplay" ), ServerSettings.Section( "Visitors" ), Order( 56 ), Range( -1, 64 ), Step( 1 )]
	[ConVar( "bongo.visitor.limit.textscreens", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Text screens (signs from the Text Screen tool) a player may have up at once. -1 = unlimited. Staff have no limit." )]
	public static int MaxTextScreens { get; set; } = 5;

	// ---- state ----

	public enum Piece { Prop, Block, Constraint, Balloon, Light, Entity, TextScreen }

	readonly record struct Owned( GameObject Object, Piece Kind );

	sealed class Bucket
	{
		public float Tokens;
		public RealTimeSince Since;
	}

	const float NoticeInterval = 1.5f;
	const float RefreshInterval = 1f;

	/// <summary>What each player spawned or made with a tool, by Steam ID. Kept after they leave, until cleaned up.</summary>
	readonly Dictionary<long, List<Owned>> _owned = new();
	readonly HashSet<GameObject> _all = new();

	/// <summary>Visitors who left: when their things go.</summary>
	readonly Dictionary<long, RealTimeUntil> _pendingCleanup = new();
	readonly Dictionary<long, string> _names = new();

	readonly Dictionary<long, Bucket> _buckets = new();
	readonly Dictionary<Guid, RealTimeSince> _lastNotice = new();
	RealTimeSince _sinceRefresh;

	/// <summary>Workshop models out in the world, with their unscaled size and who spawned them, held to <see cref="CloudMaxSize"/>.</summary>
	readonly Dictionary<Prop, (Vector3 Size, long Owner)> _cloudProps = new();

	public PropLimits( Scene scene ) : base( scene )
	{
		Listen( Stage.StartUpdate, 13, Tick, "PropLimits.Tick" );
	}

	void ISceneStartup.OnClientInitialize()
	{
		if ( Application.IsDedicatedServer )
			return;

		var ui = Scene.CreateObject();
		ui.Name = "Bongo Prop Limit HUD";
		ui.NetworkMode = NetworkMode.Never;
		var screen = ui.Components.Create<ScreenPanel>();
		screen.ZIndex = 500; // above the spawn menu, which it's shown with
		ui.Components.Create<Bongo.Visitors.PropLimitHud>();
	}

	public override void Dispose()
	{
		base.Dispose();
		_owned.Clear();
		_all.Clear();
		_pendingCleanup.Clear();
		_buckets.Clear();
		_cloudProps.Clear();
	}

	// ---- limits ----

	/// <summary>The visitor limit for this kind of thing; -1 is none.</summary>
	public static int LimitFor( Piece kind ) => kind switch
	{
		Piece.Prop => MaxProps,
		Piece.Block => MaxBlocks,
		Piece.Constraint => MaxConstraints,
		Piece.Balloon => MaxBalloons,
		Piece.Light => MaxLights,
		Piece.TextScreen => MaxTextScreens,
		_ => MaxEntities,
	};

	public static string NameOf( Piece kind ) => kind switch
	{
		Piece.Prop => "Prop",
		Piece.Block => "Building block",
		Piece.Constraint => "Constraint",
		Piece.Balloon => "Balloon",
		Piece.Light => "Light",
		Piece.TextScreen => "Text screen",
		_ => "Entity",
	};

	/// <summary>Host: how many of this kind the player with this Steam ID has out.</summary>
	public int Count( long steamId, Piece kind )
	{
		if ( !_owned.TryGetValue( steamId, out var list ) )
			return 0;

		Prune( list );
		return list.Count( x => x.Kind == kind );
	}

	/// <summary>
	/// Host: whether a visitor may add one more of <paramref name="kind"/>. Tells them when not. True for staff,
	/// for the game itself (null) and when that limit is off.
	/// </summary>
	bool CheckLimit( Connection player, Piece kind )
	{
		if ( player is null || Staff.IsStaff( player ) )
			return true;

		var max = LimitFor( kind );
		if ( max < 0 )
			return true;

		var count = Count( (long)player.SteamId, kind );
		if ( count + 1 <= max )
			return true;

		Refuse( player, $"{NameOf( kind )} limit reached ({count}/{max})." );
		return false;
	}

	/// <summary>
	/// Host: take one spawn from the player's bucket. False, with a notice, when they're spawning too fast.
	/// Staff, the game itself and a rate of 0 aren't limited.
	/// </summary>
	bool TakeSpawn( Connection player )
	{
		if ( player is null || RateBurst <= 0 || RatePerSecond <= 0f || Staff.IsStaff( player ) )
			return true;

		var id = (long)player.SteamId;
		if ( !_buckets.TryGetValue( id, out var bucket ) )
		{
			if ( _buckets.Count > 512 ) _buckets.Clear();
			_buckets[id] = bucket = new Bucket { Tokens = RateBurst, Since = 0 };
		}

		bucket.Tokens = MathF.Min( RateBurst, bucket.Tokens + bucket.Since * RatePerSecond );
		bucket.Since = 0;

		if ( bucket.Tokens >= 1f )
		{
			bucket.Tokens -= 1f;
			return true;
		}

		Refuse( player, "Slow down: you're spawning too fast." );
		return false;
	}

	/// <summary>Host: whether the visitor size cap refuses something this big. Tells them when it does.</summary>
	bool CheckSize( Connection player, Vector3 size )
	{
		if ( player is null || MaxSize <= 0f || Staff.IsStaff( player ) )
			return true;

		var longest = MathF.Max( size.x, MathF.Max( size.y, size.z ) );
		if ( !float.IsFinite( longest ) || longest <= MaxSize )
			return true;

		Refuse( player, $"That's too big ({longest:0} units, the limit is {MaxSize:0}); bigger props are staff only." );
		return false;
	}

	/// <summary>
	/// Host: whether the workshop size cap refuses this model at this scale, for everyone, staff included (
	/// 2026-12-10: "nobody can spawn something that is like really excessively large"). Tells them when it does.
	/// </summary>
	bool CheckCloudSize( Connection player, Model model, Vector3 scale )
	{
		if ( CloudMaxSize <= 0f )
			return true;

		var longest = Longest( ModelSize( model ), scale );
		if ( !float.IsFinite( longest ) || longest <= CloudMaxSize )
			return true;

		Refuse( player, $"That workshop prop is too big ({longest:0} units, the limit is {CloudMaxSize:0})." );
		return false;
	}

	/// <summary>
	/// A model's size: the larger of its meshes' and its physics shapes' bounds on each axis, so a small mesh with a
	/// huge invisible collision hull counts at its hull's size.
	/// </summary>
	static Vector3 ModelSize( Model model )
	{
		if ( model is null || model.IsError )
			return Vector3.Zero;

		var size = model.Bounds.Size;
		var physics = model.PhysicsBounds.Size;
		if ( physics.IsFinite )
			size = new Vector3( MathF.Max( size.x, physics.x ), MathF.Max( size.y, physics.y ), MathF.Max( size.z, physics.z ) );

		return size;
	}

	/// <summary>The longest side of <paramref name="size"/> scaled by <paramref name="scale"/> (both in the object's own axes).</summary>
	static float Longest( Vector3 size, Vector3 scale ) =>
		MathF.Max( size.x * MathF.Abs( scale.x ), MathF.Max( size.y * MathF.Abs( scale.y ), size.z * MathF.Abs( scale.z ) ) );

	/// <summary>What a spawn will be, unscaled: the model's mesh and physics size for props, the spawner's bounds otherwise.</summary>
	static Vector3 SpawnSize( ISpawner spawner ) => spawner switch
	{
		PropSpawner { IsReady: true } prop => ModelSize( prop.Model ),
		MountSpawner { HasModel: true } mount => ModelSize( mount.Model ),
		null => Vector3.Zero,
		_ => spawner.Bounds.Size,
	};

	/// <summary>Whether this model came from the sbox.game workshop (a model package), not the game or a mounted game.</summary>
	static bool IsCloudModel( Model model )
	{
		if ( model is null || model.IsError || string.IsNullOrEmpty( model.ResourcePath ) )
			return false;

		try
		{
			return Cloud.ResolvePrimaryAsset( model.ResourcePath ) is { TypeName: "model" };
		}
		catch ( Exception )
		{
			return false;
		}
	}

	// ---- spawning ----

	void Global.ISpawnEvents.OnSpawn( Global.ISpawnEvents.SpawnData e )
	{
		if ( !Networking.IsHost || e.Cancelled || e.Player is null )
			return;

		// The workshop size cap is for everyone. A dupe's workshop props are held to it once they're out (ClampCloudProps).
		if ( e.Spawner is PropSpawner { FullIdent: not null, IsReady: true } cloud && !CheckCloudSize( e.Player, cloud.Model, e.Transform.Scale ) )
		{
			e.Cancelled = true;
			return;
		}

		if ( Staff.IsStaff( e.Player ) )
			return;

		// Dupes are staff only (VisitorRules), so for visitors a spawn is one thing
		if ( e.Spawner is not DuplicatorSpawner )
		{
			if ( !CheckSize( e.Player, SpawnSize( e.Spawner ) * e.Transform.Scale ) || !CheckLimit( e.Player, WillCreate( e.Spawner ) ) )
			{
				e.Cancelled = true;
				return;
			}
		}

		if ( !TakeSpawn( e.Player ) )
			e.Cancelled = true;
	}

	void Global.ISpawnEvents.OnPostSpawn( Global.ISpawnEvents.PostSpawnData e )
	{
		if ( !Networking.IsHost || e.Player is null || e.Objects is null )
			return;

		foreach ( var go in e.Objects )
		{
			if ( !go.IsValid() )
				continue;

			Track( e.Player, go, Classify( go ) );
			WatchCloudProps( e.Player, go );
		}

		UpdateCounts( e.Player );
	}

	/// <summary>Host: remember the workshop models in what was just spawned (a prop, or anywhere in a dupe), to hold them to the cap.</summary>
	void WatchCloudProps( Connection player, GameObject root )
	{
		if ( CloudMaxSize <= 0f )
			return;

		foreach ( var prop in root.GetComponentsInChildren<Prop>( true ) )
		{
			if ( prop.IsValid() && !_cloudProps.ContainsKey( prop ) && IsCloudModel( prop.Model ) )
				_cloudProps[prop] = (ModelSize( prop.Model ), (long)player.SteamId);
		}
	}

	/// <summary>
	/// Host, every frame: a workshop prop grown past the cap (the Resizer, a dupe of an inflated one) is scaled back
	/// to it. The spawn check covers plain spawns; this covers scale.
	/// </summary>
	void ClampCloudProps()
	{
		if ( _cloudProps.Count == 0 )
			return;

		List<Prop> gone = null;
		foreach ( var (prop, info) in _cloudProps )
		{
			if ( !prop.IsValid() )
			{
				(gone ??= new()).Add( prop );
				continue;
			}

			if ( CloudMaxSize <= 0f )
				continue;

			var go = prop.GameObject;
			var scale = go.WorldScale;
			var longest = Longest( info.Size, scale );
			if ( !float.IsFinite( longest ) || longest <= CloudMaxSize )
				continue;

			go.WorldScale = scale * (CloudMaxSize / longest);

			if ( Connection.All.FirstOrDefault( x => (long)x.SteamId == info.Owner ) is { } owner )
				Refuse( owner, $"Workshop props can't be bigger than {CloudMaxSize:0} units." );
		}

		if ( gone is null )
			return;

		foreach ( var prop in gone )
			_cloudProps.Remove( prop );
	}

	/// <summary>
	/// Host: Sandbox's ragdoll limit (LimitsSystem, <c>sandbox.limit.ragdolls</c>) counts and refuses ragdolls for
	/// everyone, spawn menu, spawner tool and dupes alike; <see cref="MaxRagdolls"/> is the saved setting that drives it.
	/// </summary>
	static void ApplyRagdollLimit()
	{
		if ( LimitsSystem.MaxRagdolls != MaxRagdolls )
			LimitsSystem.MaxRagdolls = MaxRagdolls;
	}

	/// <summary>What a spawn will make, as far as the limits go.</summary>
	static Piece WillCreate( ISpawner spawner ) => spawner switch
	{
		PropSpawner or MountSpawner => Piece.Prop,
		BuilderSpawner => Piece.Block,
		_ when spawner?.Prefab is { } prefab => Classify( prefab ),
		_ => Piece.Entity,
	};

	/// <summary>What a spawned object (or an unspawned prefab) counts as.</summary>
	static Piece Classify( GameObject go )
	{
		if ( go.GetComponent<TextScreen>( true ).IsValid() ) return Piece.TextScreen;
		if ( go.GetComponent<BuilderProp>( true ).IsValid() ) return Piece.Block;
		if ( go.GetComponent<BalloonEntity>( true ).IsValid() ) return Piece.Balloon;
		if ( go.GetComponent<PointLightEntity>( true ).IsValid() || go.GetComponent<SpotLightEntity>( true ).IsValid() ) return Piece.Light;
		if ( go.GetComponent<Prop>( true ).IsValid() ) return Piece.Prop;
		return Piece.Entity;
	}

	// ---- tools ----

	void IToolActionEvents.OnToolAction( IToolActionEvents.ActionData e )
	{
		if ( !Networking.IsHost || e.Cancelled || e.Player is null || e.Tool is null || e.UpdatingExisting || e.Input == ToolInput.Reload )
			return;

		if ( Staff.IsStaff( e.Player ) || !Creates( e.Tool, e.Input ) )
			return;

		if ( PlacedBy( e.Tool ) is { } kind && !CheckLimit( e.Player, kind ) )
		{
			e.Cancelled = true;
			return;
		}

		if ( !TakeSpawn( e.Player ) )
			e.Cancelled = true;
	}

	void IToolActionEvents.OnPostToolAction( IToolActionEvents.PostActionData e )
	{
		if ( !Networking.IsHost || e.Player is null || e.Tool is null || e.CreatedObjects is not { Count: > 0 } )
			return;

		// A trail is a child of the prop it's on and goes with it; one per prop
		if ( e.Tool is TrailTool )
			return;

		// One constraint is two end objects (each parented to what it joins); count the action once, by its first
		if ( e.Tool is BaseConstraintToolMode or PrecisionTool )
		{
			Track( e.Player, e.CreatedObjects.FirstOrDefault( x => x.IsValid() ), Piece.Constraint );
		}
		else
		{
			foreach ( var go in e.CreatedObjects )
			{
				if ( !go.IsValid() ) continue;

				// The builder tool takes any size from the client, so the size cap can only look once it's made
				if ( e.Tool is BuilderTool && BlockSize( go ) is { } size && !CheckSize( e.Player, size ) )
				{
					go.Destroy();
					continue;
				}

				Track( e.Player, go, Classify( go ) );
			}
		}

		UpdateCounts( e.Player );
	}

	/// <summary>Tool actions that make something new (not ones that change or remove what's there).</summary>
	static bool Creates( ToolMode tool, ToolInput input ) => tool switch
	{
		BaseConstraintToolMode => true,
		BuilderTool or TrailTool or TextScreenTool => input == ToolInput.Primary,
		KeypadTool or FadingDoorTool => input == ToolInput.Primary, // base building (Bongo/Building): a keypad, or making a fading door
		BalloonTool or LightTool or ThrusterTool or WheelTool or EmitterTool or ButtonTool or HoverballTool or CameraTool => true,
		_ => false,
	};

	/// <summary>Which visitor limit a tool action places one more of, if any.</summary>
	static Piece? PlacedBy( ToolMode tool ) => tool switch
	{
		BaseConstraintToolMode => Piece.Constraint,
		BuilderTool => Piece.Block,
		BalloonTool => Piece.Balloon,
		TextScreenTool => Piece.TextScreen,
		LightTool => Piece.Light,
		ThrusterTool or WheelTool or EmitterTool or ButtonTool or HoverballTool or CameraTool => Piece.Entity,
		KeypadTool => Piece.Entity, // fading doors have their own limit (FadingDoor.MaxPerPlayer): the prop already counts
		_ => null,
	};

	static Vector3? BlockSize( GameObject go )
	{
		var block = go.GetComponent<BuilderProp>( true );
		if ( !block.IsValid() || !block.TryGetKey( out var key ) )
			return null;

		return BuilderShapes.Get( block.Shape ).GetBounds( key ).Size;
	}

	/// <summary>
	/// Host: the precision tool's weld (our tool, Bongo/Tools/PrecisionTool.cs), which shares its inputs with moves
	/// and spins, so the tool asks before welding rather than through <see cref="IToolActionEvents"/>.
	/// </summary>
	public static bool AllowsWeld( Connection player )
	{
		if ( Current is not { } system )
			return true;

		return system.CheckLimit( player, Piece.Constraint ) && system.TakeSpawn( player );
	}

	// ---- tracking ----

	void Track( Connection player, GameObject go, Piece kind )
	{
		if ( player is null || !go.IsValid() || !_all.Add( go ) )
			return;

		var id = (long)player.SteamId;
		if ( !_owned.TryGetValue( id, out var list ) )
			_owned[id] = list = new List<Owned>();

		list.Add( new Owned( go, kind ) );
		_names[id] = player.DisplayName;
	}

	void Prune( List<Owned> list )
	{
		for ( var i = list.Count - 1; i >= 0; i-- )
		{
			if ( list[i].Object.IsValid() ) continue;

			_all.Remove( list[i].Object );
			list.RemoveAt( i );
		}
	}

	void Tick()
	{
		if ( !Networking.IsHost )
			return;

		ApplyRagdollLimit();
		ClampCloudProps();

		foreach ( var (steamId, until) in _pendingCleanup.Count > 0 ? _pendingCleanup.ToArray() : [] )
		{
			if ( !until ) continue;

			_pendingCleanup.Remove( steamId );
			var name = _names.TryGetValue( steamId, out var n ) ? n : steamId.ToString();
			var removed = RemoveAll( steamId );
			if ( removed > 0 )
				Log.Info( $"[PropLimits] Removed {removed} things of {name}, who left {CleanupDelay:0} s ago" );
		}

		if ( _sinceRefresh < RefreshInterval )
			return;

		_sinceRefresh = 0;

		foreach ( var (steamId, list) in _owned.ToArray() )
		{
			Prune( list );
			if ( list.Count == 0 && !_pendingCleanup.ContainsKey( steamId ) )
				_owned.Remove( steamId );
		}

		foreach ( var data in Scene.GetAll<PlayerData>() )
			UpdateCounts( data );
	}

	void UpdateCounts( Connection player ) => UpdateCounts( PlayerData.For( player ) );

	/// <summary>Host: mirror a player's counts to their PlayerData for the spawn menu readout.</summary>
	void UpdateCounts( PlayerData data )
	{
		if ( !data.IsValid() || data.Network.Owner is null )
			return;

		var steamId = data.SteamId;
		data.SetPropCounts(
			Count( steamId, Piece.Prop ),
			Count( steamId, Piece.Block ),
			Count( steamId, Piece.Constraint ),
			Count( steamId, Piece.Balloon ),
			Count( steamId, Piece.Light ),
			Count( steamId, Piece.Entity ) );
	}

	// ---- cleanup ----

	/// <summary>
	/// Host: remove everything this player spawned or made with a tool (what the limits count). Returns how many
	/// objects went. Works for players who have left too.
	/// </summary>
	public int RemoveAll( long steamId, Connection client = null )
	{
		if ( !Networking.IsHost || !_owned.TryGetValue( steamId, out var list ) )
			return 0;

		Prune( list );
		var objects = list.Select( x => x.Object ).ToList();

		// Sandbox's cleanup event, so listeners can keep things (only for someone still here: a null client means "the map")
		if ( client is not null )
		{
			var e = new CleanupEvent { Client = client, Objects = objects };
			Scene.RunEvent<ICleanupEvents>( x => x.OnCleaningUp( e ) );
			if ( e.Cancelled ) return 0;
		}

		var removed = 0;
		foreach ( var go in objects )
		{
			if ( !go.IsValid() ) continue;

			go.Destroy();
			removed++;
		}

		Prune( list );
		if ( client is not null ) UpdateCounts( client );
		return removed;
	}

	/// <summary>Host: whether anything is recorded for this Steam ID, and the name it was last seen with.</summary>
	public bool Knows( long steamId, out string name )
	{
		name = _names.TryGetValue( steamId, out var n ) ? n : null;
		return _owned.ContainsKey( steamId );
	}

	void Global.IConnectionEvents.OnPlayerLeft( PlayerData playerData )
	{
		if ( !Networking.IsHost || !playerData.IsValid() || CleanupDelay < 0f )
			return;

		var steamId = playerData.SteamId;
		if ( steamId == 0 || !_owned.ContainsKey( steamId ) )
			return;

		// Everyone's builds go after they leave, staff included (2026-12-09: "staff loses builds like everybody
		// else"), after a long grace so a game crash costs nothing: rejoining in time keeps them.

		_names[steamId] = playerData.Network.Owner?.DisplayName ?? playerData.DisplayName;
		_pendingCleanup[steamId] = MathF.Max( 0f, CleanupDelay );
		Log.Info( $"[PropLimits] {_names[steamId]} left; their props go in {CleanupDelay:0} s unless they rejoin" );
	}

	void Global.IConnectionEvents.OnPlayerJoined( PlayerData playerData )
	{
		if ( !Networking.IsHost || !playerData.IsValid() )
			return;

		if ( _pendingCleanup.Remove( playerData.SteamId ) )
			Log.Info( $"[PropLimits] {playerData.Network.Owner?.DisplayName} rejoined; their props stay" );
	}

	// ---- helpers ----

	void Refuse( Connection player, string message )
	{
		if ( !Networking.IsHost || player is null )
			return;

		if ( _lastNotice.TryGetValue( player.Id, out var since ) && since < NoticeInterval )
			return;

		if ( _lastNotice.Count > 256 ) _lastNotice.Clear();
		_lastNotice[player.Id] = 0;

		Notices.SendNotice( player, "block", Color.Red, message, 3 );
	}
}
