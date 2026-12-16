using System.IO;
using Bongo.RP.UI;
using Sandbox.UI;

/// <summary>
/// bongo.game: gun licenses (docs/crime-launch-plan.md, slice D, "Built: D"). 2026-12-13: "an NPC (a government
/// official) at the spawn room desk; pay an application fee; valid for about 45 minutes", and police search shows
/// "whether they hold a license".
///
/// A clerk (<see cref="GunLicenseNpc"/>) stands behind the reception counter of Rockford's town hall lobby, where
/// everyone spawns. Pressing him opens <see cref="GunLicenseMenu"/>; paying <see cref="Fee"/> in cash gives a license
/// for <see cref="Minutes"/> of play (buying again resets it to the full time). The fee goes to the city treasury. A
/// license makes carrying a firearm legal when police search you (<see cref="PoliceSearch"/>); without one, police
/// may seize the gun and you're wanted for it. Government jobs don't need one. The Police Chief or the Mayor can
/// revoke a license (/revokelicense), and the holder can't buy another for <see cref="RevokeBanMinutes"/>.
///
/// Where the clerk stands, from the map's scene file (2026-12-14, not yet seen in game): the lobby's reception counter is
/// a map mesh from x -4932 to -4604 at y -5220 (customer side, a raised ledge, top z 120) to -5180 (staff side, work
/// top z 100), lit by the U of inset lights at y -5200; the lobby floor is z 64, and behind the counter a 52-unit
/// gap runs to the lobby's north wall (y -5128; the council chamber's pews are on its far side). The clerk stands in
/// the middle of that gap, at (-4768, -5154, 64), facing south (yaw -90) at the spawn points. It's only
/// placed on Rockford: the lobby's first ATM (atm01 at -5472, -5440, 64) must be there. <see cref="NpcSpot"/>
/// overrides the spot on any map. Every peer builds the clerk itself, never networked (like the car dealers); the
/// host keeps the spot to check that a purchase comes from the counter.
/// </summary>
public sealed class GunLicenseOffice : GameObjectSystem<GunLicenseOffice>, ISceneStartup
{
	// ---- settings ----

	[Title( "Gun License Fee" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 90 ), Range( 0, 20000 ), Step( 50 )]
	[ConVar( "bongo.rp.license.fee", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Cash a gun license costs at the town hall clerk. It goes to the city treasury." )]
	public static int Fee { get; set; } = 500;

	[Title( "Gun License Minutes" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 91 ), Range( 1, 600 ), Step( 5 )]
	[ConVar( "bongo.rp.license.minutes", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Minutes of play a gun license lasts." )]
	public static float Minutes { get; set; } = 45f;

	[Title( "Gun License Warning" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 92 ), Range( 0, 60 ), Step( 1 )]
	[ConVar( "bongo.rp.license.warn_minutes", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Minutes before a gun license runs out that its holder is told. 0: no warning." )]
	public static float WarnMinutes { get; set; } = 5f;

	[Title( "Gun License Revoke Ban" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 93 ), Range( 0, 240 ), Step( 1 )]
	[ConVar( "bongo.rp.license.revoke_ban_minutes", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Minutes after a revoked gun license before its holder can buy another." )]
	public static float RevokeBanMinutes { get; set; } = 10f;

	[Title( "Gun License Refused When Wanted" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 94 )]
	[ConVar( "bongo.rp.license.refuse_wanted", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "The clerk won't sell a gun license to a wanted player." )]
	public static bool RefuseWanted { get; set; } = true;

	[ConVar( "bongo.rp.license.npc_spot", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.Saved, Help = "Where the gun license clerk stands: \"x,y,z,yaw\" (feet, facing the customers). Empty: Rockford's town hall counter." )]
	public static string NpcSpot { get; set; } = "";

	/// <summary>How far from the clerk the host accepts a purchase (player origin to clerk origin, across the counter).</summary>
	public const float UseReach = 230f;

	// ---- Rockford ----

	/// <summary>Rockford: the clerk's feet, behind the middle of the lobby's reception counter.</summary>
	static readonly Vector3 RockfordSpot = new( -4768f, -5154f, 64f );

	/// <summary>Rockford: facing south, across the counter at the spawn points.</summary>
	const float RockfordYaw = -90f;

	/// <summary>Rockford: the counter's customer edge (y -5220) is this far in front of the clerk.</summary>
	const float RockfordCounterFront = 66f;

	/// <summary>Rockford: the lobby's first ATM, which tells us this is Rockford's town hall.</summary>
	static readonly Vector3 RockfordMarker = new( -5472f, -5440f, 64f );
	const string RockfordMarkerModel = "atm01";

	const float ReadInterval = 2f;

	Transform? _spot;
	string _spotSignature;
	GameObject _body;
	RealTimeSince _sinceRead = ReadInterval;
	RealTimeSince _sinceTick;
	bool _rockfordChecked;
	bool _isRockford;

	/// <summary>Host: when each Steam id whose license was revoked may buy again.</summary>
	readonly Dictionary<long, RealTimeUntil> _revokeBans = new();

	/// <summary>Host: licenses (by their expiry time) whose holder has had the "running out" warning.</summary>
	readonly Dictionary<Guid, float> _warned = new();

	public GunLicenseOffice( Scene scene ) : base( scene )
	{
		if ( scene.IsEditor ) return;
		Listen( Stage.StartUpdate, 32, Tick, "GunLicenseOffice" );
	}

	void ISceneStartup.OnClientInitialize()
	{
		if ( Application.IsDedicatedServer ) return;

		var ui = Scene.CreateObject();
		ui.Name = "Bongo Gun License UI";
		ui.NetworkMode = NetworkMode.Never;
		ui.Components.Create<ScreenPanel>();
		ui.Components.Create<GunLicenseMenu>();
		ui.Components.Create<GunLicenseHud>();
	}

	/// <summary>Where the clerk stands on this peer, or null when this map has no office.</summary>
	public Transform? Spot => _spot;

	/// <summary>Whether <paramref name="position"/> is at the clerk's counter.</summary>
	public bool AtCounter( Vector3 position ) => _spot is { } spot && spot.Position.Distance( position ) <= UseReach;

	public static float LicenseSeconds => MathF.Max( 1f, Minutes ) * 60f;

	/// <summary>"44:59", "1:05:00".</summary>
	public static string Clock( float seconds )
	{
		var whole = Math.Max( 0, (int)MathF.Ceiling( seconds ) );
		return whole >= 3600 ? $"{whole / 3600}:{whole / 60 % 60:00}:{whole % 60:00}" : $"{whole / 60}:{whole % 60:00}";
	}

	/// <summary>Who doesn't need a license to carry: the Government jobs (their guns are issued). Every peer.</summary>
	public static bool IsExempt( PlayerData data ) => LawSystem.IsPolice( data );

	void Tick()
	{
		if ( _sinceRead >= ReadInterval )
		{
			_sinceRead = 0;
			ReadSpot();
		}

		if ( !Networking.IsHost || _sinceTick < 1f ) return;
		_sinceTick = 0;
		TickLicenses();
	}

	// ---- the clerk ----

	void ReadSpot()
	{
		var map = Scene.GetAllComponents<MapInstance>().FirstOrDefault();
		if ( map is not null && !map.IsLoaded ) return;

		Transform? spot = null;
		var counterFront = 0f;

		if ( TryParseSpot( NpcSpot, out var custom ) )
		{
			spot = custom;
		}
		else
		{
			if ( !_rockfordChecked )
			{
				_isRockford = FindMarker();
				// the map may still be streaming its props in; look again on the next read until it's found
				_rockfordChecked = _isRockford;
			}

			if ( _isRockford )
			{
				spot = new Transform( RockfordSpot, Rotation.FromYaw( RockfordYaw ) );
				counterFront = RockfordCounterFront;
			}
		}

		var signature = spot is { } s ? $"{s.Position:0}@{s.Rotation.Yaw():0}" : "";
		if ( signature == _spotSignature ) return;
		_spotSignature = signature;

		if ( spot is { } placed )
		{
			var floor = FloorAt( placed.Position ) ?? placed.Position;
			_spot = new Transform( floor, placed.Rotation );
			Log.Info( $"[Law] Gun license clerk at {floor:0}, yaw {placed.Rotation.Yaw():0}." );
		}
		else
		{
			_spot = null;
		}

		if ( _body.IsValid() ) _body.Destroy();
		_body = null;

		if ( _spot is { } at && !Application.IsDedicatedServer )
			_body = GunLicenseNpc.Build( Scene, at, counterFront );
	}

	/// <summary>"x,y,z,yaw" (or with spaces) into a transform. False for empty or bad text.</summary>
	static bool TryParseSpot( string text, out Transform spot )
	{
		spot = default;
		if ( string.IsNullOrWhiteSpace( text ) ) return false;

		var parts = text.Split( [',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries );
		if ( parts.Length < 3 ) return false;

		var values = new float[4];
		for ( var i = 0; i < Math.Min( 4, parts.Length ); i++ )
		{
			if ( !float.TryParse( parts[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out values[i] ) )
				return false;
		}

		spot = new Transform( new Vector3( values[0], values[1], values[2] ), Rotation.FromYaw( values[3] ) );
		return true;
	}

	bool FindMarker()
	{
		foreach ( var renderer in Scene.GetAllComponents<ModelRenderer>() )
		{
			var go = renderer.GameObject;
			if ( !go.IsValid() || !MapProps.IsMapObject( go ) ) continue;
			if ( go.WorldPosition.Distance( RockfordMarker ) > 48f ) continue;

			var path = renderer.Model?.ResourcePath ?? renderer.Model?.Name;
			if ( string.IsNullOrEmpty( path ) ) continue;

			var name = Path.GetFileNameWithoutExtension( path );
			if ( name.EndsWith( "_c", StringComparison.OrdinalIgnoreCase ) ) name = name[..^2];
			if ( string.Equals( name, RockfordMarkerModel, StringComparison.OrdinalIgnoreCase ) ) return true;
		}

		return false;
	}

	Vector3? FloorAt( Vector3 feet )
	{
		var trace = Scene.Trace.Ray( feet + Vector3.Up * 40f, feet + Vector3.Down * 200f )
			.WithoutTags( "player", "trigger", GunLicenseNpc.Tag )
			.Run();

		return trace.Hit ? trace.EndPosition : null;
	}

	public override void Dispose()
	{
		if ( _body.IsValid() ) _body.Destroy();
		_body = null;
		base.Dispose();
	}

	// ---- host: buying, revoking, expiry ----

	static void Tell( PlayerData data, string icon, Color color, string text, float seconds = 4f )
	{
		if ( data.IsValid() && data.Network.Owner is not null )
			Notices.SendNotice( data.Network.Owner, icon, color, text, seconds );
	}

	/// <summary>Host: why <paramref name="data"/> can't buy a license right now, or null when they can (reach and cash aside).</summary>
	public string BlockerFor( PlayerData data )
	{
		if ( !data.IsValid() ) return "Nobody to sell to.";
		if ( IsExempt( data ) ) return "Government jobs carry issued weapons; you don't need a license.";
		if ( data.IsJailed ) return "Not from jail.";
		if ( RefuseWanted && data.IsWanted ) return "The clerk won't license someone who's wanted.";
		if ( _revokeBans.TryGetValue( data.SteamId, out var ban ) && ban > 0f )
			return $"Your license was revoked. You can apply again in {Clock( ban )}.";
		return null;
	}

	/// <summary>Host: <paramref name="data"/> asks the clerk for a license. Tells them why not if they can't have one.</summary>
	public bool TryBuy( PlayerData data )
	{
		if ( !Networking.IsHost || !data.IsValid() ) return false;

		var body = data.Player;
		string reason = BlockerFor( data );
		if ( reason is null )
		{
			if ( !body.IsValid() || body.Health <= 0 || body.IsDowned ) reason = "You need to be up for that.";
			else if ( !AtCounter( body.WorldPosition ) ) reason = "Talk to the clerk at the town hall counter.";
		}

		var fee = Math.Max( 0, Fee );
		if ( reason is null && !data.CanAfford( fee ) )
			reason = $"A license costs {MoneyFormatter.Format( fee )} in cash.";

		if ( reason is not null )
		{
			Tell( data, "block", Color.Orange, reason, 4f );
			return false;
		}

		if ( fee > 0 && !data.TryTakeMoney( fee ) )
			return false;

		var renewed = data.HasGunLicense;
		var seconds = LicenseSeconds;
		data.GrantGunLicense( seconds );
		_warned.Remove( data.GameObject.Id );

		var toCity = fee > 0 ? CitySystem.Current?.AddToTreasury( fee ) ?? 0 : 0;
		Log.Info( $"[Law] {data.SteamId} {data.DisplayName} {(renewed ? "renewed" : "bought")} a gun license for {fee} ({toCity} to the treasury), {seconds / 60f:0} min." );

		Tell( data, "badge", Color.Green, renewed
			? $"Gun license renewed: {Clock( seconds )}. -{MoneyFormatter.Format( fee )}"
			: $"Gun license issued: {Clock( seconds )}. You may carry a firearm. -{MoneyFormatter.Format( fee )}", 6f );
		return true;
	}

	/// <summary>Whether <paramref name="by"/> may revoke licenses: the Police Chief or the Mayor. Every peer.</summary>
	public static bool CanRevoke( PlayerData by ) => CitySystem.IsChief( by ) || CitySystem.IsMayor( by );

	/// <summary>Host: takes <paramref name="target"/>'s license away. <paramref name="by"/> is the chief, mayor or admin; null for a system.</summary>
	public bool Revoke( PlayerData target, PlayerData by, string reason, out string error )
	{
		error = null;
		if ( !Networking.IsHost || !target.IsValid() ) return false;

		if ( !target.HasGunLicense )
		{
			error = $"{target.DisplayName} has no gun license.";
			return false;
		}

		target.ClearGunLicense();
		_warned.Remove( target.GameObject.Id );

		var banMinutes = MathF.Max( 0f, RevokeBanMinutes );
		if ( banMinutes > 0f && target.SteamId != 0 )
			_revokeBans[target.SteamId] = banMinutes * 60f;

		reason = string.IsNullOrWhiteSpace( reason ) ? null : reason.Trim();
		if ( reason is not null && reason.Length > LawSystem.MaxReasonLength ) reason = reason[..LawSystem.MaxReasonLength];

		var byText = by.IsValid() ? $" by {by.DisplayName}" : "";
		var why = reason is null ? "" : $": {reason}";
		var again = banMinutes > 0f ? $" You can apply again in {Clock( banMinutes * 60f )}." : "";
		Tell( target, "gavel", Color.Red, $"Your gun license was revoked{byText}{why}.{again}", 6f );

		Log.Info( $"[Law] Gun license of {target.SteamId} {target.DisplayName} revoked{(by.IsValid() ? $" by {by.SteamId} {by.DisplayName}" : "")}{why}." );
		return true;
	}

	void TickLicenses()
	{
		var warnSeconds = MathF.Max( 0f, WarnMinutes ) * 60f;

		foreach ( var data in Scene.GetAll<PlayerData>().ToList() )
		{
			if ( !data.IsValid() || data.GunLicenseUntil <= 0f ) continue;

			if ( !data.HasGunLicense )
			{
				data.ClearGunLicense();
				_warned.Remove( data.GameObject.Id );
				Tell( data, "badge", Color.Orange, "Your gun license has run out. Renew it at the town hall counter.", 6f );
				continue;
			}

			if ( warnSeconds <= 0f || data.GunLicenseSecondsLeft > warnSeconds || data.GunLicenseDuration <= warnSeconds ) continue;
			if ( _warned.TryGetValue( data.GameObject.Id, out var until ) && until == data.GunLicenseUntil ) continue;

			_warned[data.GameObject.Id] = data.GunLicenseUntil;
			Tell( data, "badge", Color.Yellow, $"Your gun license runs out in {Clock( data.GunLicenseSecondsLeft )}.", 5f );
		}
	}
}
