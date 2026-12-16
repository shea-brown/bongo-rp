using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;
using Sandbox.UI;

/// <summary>
/// bongo.game: what visitors may do (2026-12-03 and 2026-12-09; docs/visitor-tier.md). Visitors keep
/// the spawn menu the Garry's Mod RP way: props and building pieces, lights and chairs; no NPCs, weapons,
/// vehicles or other entities, no dupes, no fire, no breaking, no driving props, no noclip, and only the
/// building tools. Staff (<see cref="Staff"/>) keep the whole sandbox.
///
/// The host refuses: spawns through <see cref="Global.ISpawnEvents"/> (the spawn menu, the spawner tool,
/// the duplicator, entity spawners), tool actions through <see cref="IToolActionEvents"/>, and the
/// context menu, inspector, drive, noclip, god mode and physgun-player checks through one-line
/// "bongo:" hooks in Facepunch's files that call the Can* methods here. The Shows* methods are the
/// same rules for the local player's UI, so a visitor's menus don't offer what the host would refuse.
///
/// Every client also gets the "playing as visitor" badge (<see cref="VisitorBadge"/>).
/// </summary>
public sealed class VisitorRules : GameObjectSystem<VisitorRules>, Global.ISpawnEvents, IToolActionEvents, ISceneStartup
{
	/// <summary>Tool modes (type names) visitors may use: building, constraints, paint.</summary>
	public const string DefaultTools = "WeldTool,RopeTool,BallSocketTool,ElasticTool,SliderTool,NoCollideTool,BalloonTool,LightTool,ColourTool,MaterialTool,TrailTool,RemoverTool,SelectTool,BuilderTool,PrecisionTool,FadingDoorTool,KeypadTool";

	/// <summary>Entities visitors may spawn: a category (and its subcategories), or a .sent or prefab path.</summary>
	public const string DefaultEntities = "Chair,entities/sents/lights/bulblight.sent,entities/sents/lights/spotlight.sent";

	[Title( "Visitor Tools" ), Group( "Gameplay" ), ServerSettings.Section( "Visitors" ), Order( 41 )]
	[ConVar( "bongo.visitor.tools", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Tool modes visitors may use, by type name, comma separated (WeldTool,RopeTool,...). Staff can use every tool." )]
	public static string Tools { get; set; } = DefaultTools;

	[Title( "Visitor Entities" ), Group( "Gameplay" ), ServerSettings.Section( "Visitors" ), Order( 42 )]
	[ConVar( "bongo.visitor.entities", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Entities visitors may spawn, comma separated: a category such as Chair, or a .sent or .prefab path. Props and building blocks are always allowed." )]
	public static string Entities { get; set; } = DefaultEntities;

	[Title( "Visitors Spawn Workshop Props" ), Group( "Gameplay" ), ServerSettings.Section( "Visitors" ), Order( 43 )]
	[ConVar( "bongo.visitor.cloud_props", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Visitors may spawn props from the sbox.game workshop, not just the game's own and mounted ones." )]
	public static bool CloudProps { get; set; } = true;

	const float RefreshInterval = 1f;
	const float NoticeInterval = 1.5f;

	RealTimeSince _sinceRefresh;
	static readonly Dictionary<Guid, RealTimeSince> _lastNotice = new();

	public VisitorRules( Scene scene ) : base( scene )
	{
		Listen( Stage.StartUpdate, 12, Refresh, "VisitorRules.Refresh" );
	}

	void ISceneStartup.OnClientInitialize()
	{
		if ( Application.IsDedicatedServer )
			return;

		var ui = Scene.CreateObject();
		ui.Name = "Bongo Visitor UI";
		ui.NetworkMode = NetworkMode.Never;
		ui.Components.Create<ScreenPanel>();
		ui.Components.Create<Bongo.Visitors.VisitorBadge>();
	}

	/// <summary>Host: mirrors each player's staff status for their UI, and ends "play as visitor" for anyone no longer staff.</summary>
	void Refresh()
	{
		if ( !Networking.IsHost || _sinceRefresh < RefreshInterval )
			return;

		_sinceRefresh = 0;

		foreach ( var data in Scene.GetAll<PlayerData>() )
		{
			var owner = data.Network.Owner;
			if ( owner is null ) continue;

			var member = Staff.IsMember( owner );
			if ( data.IsStaffMember != member ) data.IsStaffMember = member;
			if ( !member && data.PlayingAsVisitor ) data.PlayingAsVisitor = false;
		}
	}

	/// <summary>Host: turn "play as visitor" on or off for a staff member, and tell them.</summary>
	public static void SetPlayingAsVisitor( PlayerData data, bool on )
	{
		if ( !Networking.IsHost || !data.IsValid() || data.Network.Owner is not { } owner )
			return;

		Staff.Forget( owner );
		if ( !Staff.IsMember( owner ) )
		{
			Notices.SendNotice( owner, "block", Color.Red, "Only staff can switch to player view.", 3 );
			return;
		}

		if ( data.PlayingAsVisitor == on )
		{
			Notices.SendNotice( owner, "person", Color.White, on ? "You're already in player view." : "You're not in player view.", 3 );
			return;
		}

		data.PlayingAsVisitor = on;
		data.IsStaffMember = true;

		if ( on )
			Notices.SendNotice( owner, "person_off", Color.Orange, "Player view: the spawn menu, tools and context menu are a regular player's now. /visitor again to stop.", 6 );
		else
			Notices.SendNotice( owner, "verified_user", Color.Green, "Back to staff.", 3 );

		Log.Info( $"[Visitor] {data.DisplayName} {(on ? "is playing as a visitor" : "is back to staff")}" );
	}

	// ---- spawning ----

	void Global.ISpawnEvents.OnSpawn( Global.ISpawnEvents.SpawnData e )
	{
		if ( !Networking.IsHost || e.Cancelled || e.Player is null || Staff.IsStaff( e.Player ) )
			return;

		if ( AllowsSpawner( e.Spawner, out var reason ) )
			return;

		e.Cancelled = true;
		Refuse( e.Player, reason );
	}

	/// <summary>
	/// Whether a visitor may spawn this. Props from the game, mounted games and (by default) the workshop,
	/// unless they explode; building blocks; the allowed entities. Dupes, mounted prefabs and anything
	/// unknown are refused.
	/// </summary>
	static bool AllowsSpawner( ISpawner spawner, out string reason )
	{
		reason = "Only staff can spawn that.";

		switch ( spawner )
		{
			case PropSpawner prop:
				if ( prop.FullIdent is not null && !CloudProps )
				{
					reason = "Only staff can spawn workshop props on this server.";
					return false;
				}

				if ( prop.Model?.Data?.Explosive == true )
				{
					reason = "Only staff can spawn explosive props.";
					return false;
				}

				return true;

			case MountSpawner mount:
				if ( mount.Model?.Data?.Explosive == true )
				{
					reason = "Only staff can spawn explosive props.";
					return false;
				}

				return true;

			case BuilderSpawner:
				return true;

			case EntitySpawner entity:
				if ( entity.Entity is { } sent ? AllowsEntity( sent ) : AllowsPath( entity.Path ) )
					return true;

				reason = "You can spawn props, lights and chairs; the rest is staff only.";
				return false;

			case DuplicatorSpawner:
				reason = "Only staff can paste dupes.";
				return false;

			default:
				return false;
		}
	}

	/// <summary>Whether this entity is on the visitor list (<see cref="Entities"/>), by category, .sent path or prefab path.</summary>
	public static bool AllowsEntity( ScriptedEntity entity )
	{
		if ( entity is null )
			return false;

		foreach ( var entry in List( Entities ) )
		{
			if ( IsPath( entry ) )
			{
				if ( SamePath( entry, entity.ResourcePath ) || SamePath( entry, entity.Prefab?.ResourcePath ) )
					return true;
			}
			else if ( SpawnMenuCategory.Matches( entity.Category, entry ) )
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>Whether this .sent or prefab path is on the visitor list, for spawns that carry no entity resource (spawnlist prefabs).</summary>
	public static bool AllowsPath( string path )
	{
		if ( string.IsNullOrWhiteSpace( path ) )
			return false;

		foreach ( var entry in List( Entities ) )
		{
			if ( IsPath( entry ) && SamePath( entry, path ) )
				return true;
		}

		return false;
	}

	// ---- tools ----

	void IToolActionEvents.OnToolAction( IToolActionEvents.ActionData e )
	{
		if ( !Networking.IsHost || e.Cancelled || e.Player is null || e.Tool is null || Staff.IsStaff( e.Player ) )
			return;

		if ( AllowsTool( e.Tool.GetType() ) )
			return;

		e.Cancelled = true;
		Refuse( e.Player, $"Only staff can use the {e.Tool.Name}." );
	}

	/// <summary>Whether this tool mode is on the visitor list (<see cref="Tools"/>).</summary>
	public static bool AllowsTool( Type tool )
	{
		if ( tool is null )
			return false;

		// Signs for businesses are an RP thing, so they have their own switch rather than an entry in the saved list
		if ( tool == typeof( TextScreenTool ) )
			return TextScreens.VisitorsMayUse;

		foreach ( var entry in List( Tools ) )
		{
			if ( string.Equals( entry, tool.Name, StringComparison.OrdinalIgnoreCase ) )
				return true;
		}

		return false;
	}

	// ---- context menu (GameManager.ContextMenu.cs hooks) ----

	/// <summary>Host: Ignite and Extinguish. Staff only: fire spreads to everything under the object and burns it down.</summary>
	public static bool CanUseFire( Connection caller ) => StaffOrRefuse( caller, "Only staff can start or put out fires." );

	/// <summary>Host: Break. Staff only: breaking an explosive barrel is an explosion.</summary>
	public static bool CanBreak( Connection caller ) => StaffOrRefuse( caller, "Only staff can break things." );

	/// <summary>Host: Delete. Visitors may delete only what they spawned, even if its owner shared it with them.</summary>
	public static bool CanDelete( Connection caller, GameObject target )
	{
		if ( Staff.IsStaff( caller ) || Owns( caller, target ) )
			return true;

		Refuse( caller, "You can only delete your own things." );
		return false;
	}

	/// <summary>UI: whether to offer Ignite and Extinguish.</summary>
	public static bool ShowsFire() => Staff.LocalIsStaff;

	/// <summary>UI: whether to offer Break.</summary>
	public static bool ShowsBreak() => Staff.LocalIsStaff;

	/// <summary>
	/// UI: whether to offer Delete. A visitor sees it on what is theirs; on objects with no recorded
	/// spawner (tool-made balloons and lights, the map's props) the host decides.
	/// </summary>
	public static bool ShowsDelete( GameObject target )
	{
		if ( Staff.LocalIsStaff || !target.IsValid() )
			return true;

		var ownable = FindOwnable( target );
		return !ownable.IsValid() || ownable.Owner == Connection.Local;
	}

	/// <summary>Host: whether <paramref name="caller"/> spawned this object.</summary>
	static bool Owns( Connection caller, GameObject target )
	{
		if ( caller is null || !target.IsValid() )
			return false;

		if ( PropProtection.OwnerOf( target ) is { } owner )
			return owner == (long)caller.SteamId;

		return FindOwnable( target ) is { } ownable && ownable.IsValid() && ownable.Owner == caller;
	}

	static Ownable FindOwnable( GameObject target ) =>
		target.Components.Get<Ownable>( FindMode.Enabled | FindMode.Disabled | FindMode.InSelf | FindMode.InAncestors );

	// ---- inspector (GameManager.ChangeProperty, GameObjectInspector hooks) ----

	/// <summary>
	/// Host: whether <paramref name="caller"/> may set this property from the inspector. Visitors get the
	/// looks only: tint and shadows of their props, the surface, and their lights' settings. Car tuning,
	/// weapons, NPCs, thrusters and the rest are staff only.
	/// </summary>
	public static bool CanChangeProperty( Connection caller, Component component, string propertyName )
	{
		if ( Staff.IsStaff( caller ) || IsCosmetic( component, propertyName ) )
			return true;

		Refuse( caller, "You can change how your things look; the rest is staff only." );
		return false;
	}

	/// <summary>UI: whether the inspector lists this property for the local player.</summary>
	public static bool ShowsProperty( Component component, string propertyName ) => Staff.LocalIsStaff || IsCosmetic( component, propertyName );

	static bool IsCosmetic( Component component, string propertyName )
	{
		if ( !component.IsValid() || string.IsNullOrEmpty( propertyName ) )
			return false;

		if ( component is ModelRenderer or Prop )
			return propertyName is nameof( ModelRenderer.Tint ) or nameof( ModelRenderer.RenderType );

		if ( component is Collider )
			return propertyName == nameof( Collider.Surface );

		if ( component is PointLightEntity or SpotLightEntity )
			return Game.TypeLibrary.GetType( component.GetType() )?.GetProperty( propertyName )?.HasAttribute<ClientEditableAttribute>() == true;

		return false;
	}

	// ---- drive, noclip, god mode, physgun players (one-line hooks in Sandbox's checks) ----

	/// <summary>Drive props, noclip, god mode and grabbing players with the physgun: staff only. No notice, these are asked every frame.</summary>
	public static bool AllowsSandboxPowers( Connection connection ) => Staff.IsStaff( connection );

	// ---- spawn menu UI ----

	/// <summary>UI: whether the spawn menu lists this entity for the local player.</summary>
	public static bool ShowsEntity( ScriptedEntity entity ) => Staff.LocalIsStaff || AllowsEntity( entity );

	/// <summary>UI: whether the Entities tab lists this top-level category for the local player.</summary>
	public static bool ShowsEntityCategory( string category )
	{
		if ( Staff.LocalIsStaff )
			return true;

		return ResourceLibrary.GetAll<ScriptedEntity>()
			.Any( e => !e.IsRemote && string.Equals( SpawnMenuCategory.Root( e.Category ), category, StringComparison.OrdinalIgnoreCase ) && AllowsEntity( e ) );
	}

	/// <summary>UI: whether a spawn menu icon with this ident ("prop:...", "entity:...") is listed for the local player.</summary>
	public static bool ShowsIdent( string ident )
	{
		if ( Staff.LocalIsStaff )
			return true;

		var (type, path, _) = SpawnlistItem.ParseIdent( ident );
		return type switch
		{
			"prop" => IsLocalModel( path ) || CloudProps,
			"mount" or "builder" => true,
			"entity" or "sent" => AllowsEntity( ResourceLibrary.Get<ScriptedEntity>( path ) ),
			"prefab" => AllowsPath( path ),
			_ => false
		};
	}

	/// <summary>UI: whether the tool list offers this mode to the local player.</summary>
	public static bool ShowsTool( Type tool ) => Staff.LocalIsStaff || AllowsTool( tool );

	static bool IsLocalModel( string path ) =>
		path is not null && (path.EndsWith( ".vmdl", StringComparison.OrdinalIgnoreCase ) || path.EndsWith( ".vmdl_c", StringComparison.OrdinalIgnoreCase ));

	// ---- helpers ----

	static bool StaffOrRefuse( Connection caller, string message )
	{
		if ( Staff.IsStaff( caller ) )
			return true;

		Refuse( caller, message );
		return false;
	}

	/// <summary>Host: tells the player why, at most every so often (held tool inputs refuse every frame).</summary>
	static void Refuse( Connection caller, string message )
	{
		if ( !Networking.IsHost || caller is null )
			return;

		if ( _lastNotice.TryGetValue( caller.Id, out var since ) && since < NoticeInterval )
			return;

		if ( _lastNotice.Count > 256 ) _lastNotice.Clear();
		_lastNotice[caller.Id] = 0;

		Notices.SendNotice( caller, "block", Color.Red, message, 3 );
	}

	static IEnumerable<string> List( string text ) =>
		(text ?? "").Split( ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries );

	static bool IsPath( string entry ) =>
		entry.EndsWith( ".sent", StringComparison.OrdinalIgnoreCase ) || entry.EndsWith( ".prefab", StringComparison.OrdinalIgnoreCase );

	static bool SamePath( string a, string b )
	{
		if ( string.IsNullOrEmpty( a ) || string.IsNullOrEmpty( b ) )
			return false;

		return string.Equals( a.TrimStart( '/' ), b.TrimStart( '/' ), StringComparison.OrdinalIgnoreCase );
	}
}
