using Sandbox.UI;

/// <summary>
/// bongo.game: a Weed Grower's grow light (docs/crime-launch-plan.md, slice B). Placed like the plant pots; every
/// <see cref="WeedPot"/> within <see cref="LightRadius"/> grows <see cref="WeedPot.LightSpeed"/> times faster, whoever
/// owns it. Stock model (Facepunch's studio light on a stand), so nothing waits on a download; each peer adds a soft
/// purple glow (no shadows, off with <c>bongo.weed.light_glow 0</c>).
/// </summary>
public sealed class GrowLight : Component, Component.IPressable, IPhysgunEvent, Component.IDamageable
{
	// the wall light panel reads as an LED grow panel (we picked it from the stock lights, 2026-12-14: "grow lights
	// typically are like the bar style, like rectangular lights"); was the studio light on a stand
	public const string LightModel = "models/sbox/industrial/wall_light/wall_light.vmdl";

	[Title( "Weed: Grow Light Reach" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 140 ), Range( 32, 1000 ), Step( 8 )]
	[ConVar( "bongo.weed.light_radius", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Plant pots this close to a grow light (units) grow faster." )]
	public static float LightRadius { get; set; } = 160f;

	[Title( "Weed: Max Grow Lights" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 141 ), Range( 1, 20 ), Step( 1 )]
	[ConVar( "bongo.weed.max_lights", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Grow lights each player may have out." )]
	public static int MaxLights { get; set; } = 2;

	[Title( "Weed: Grow Light Health" ), Group( "Gameplay" ), ServerSettings.Section( "Crime" ), Order( 142 ), Range( 1, 1000 ), Step( 5 )]
	[ConVar( "bongo.weed.light_health", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Damage a grow light takes before it breaks." )]
	public static float LightHealth { get; set; } = 80f;

	/// <summary>This machine only: draw the glow (a point light without shadows). Off for slow machines.</summary>
	[ConVar( "bongo.weed.light_glow", ConVarFlags.Saved, Help = "Draw the grow lights' purple glow (1) or not (0). This machine only." )]
	public static bool Glow { get; set; } = true;

	[Sync( SyncFlags.FromHost )] public float Health { get; set; } = 80f;

	public Connection Owner => GameObject.GetComponent<Ownable>()?.Owner;

	PointLight _glow;
	bool _broken;

	protected override void OnStart()
	{
		if ( Application.IsDedicatedServer ) return;

		var model = Model.Load( LightModel );
		var top = model is { IsError: false } ? model.Bounds.Center.WithZ( model.Bounds.Maxs.z * 0.8f ) : Vector3.Up * 48f;

		var go = Scene.CreateObject();
		go.Name = "Grow light glow";
		go.NetworkMode = NetworkMode.Never;
		go.Flags |= GameObjectFlags.NotSaved;
		go.SetParent( GameObject, false );
		go.LocalPosition = top;

		_glow = go.Components.Create<PointLight>();
		_glow.LightColor = new Color( 0.85f, 0.35f, 1f ) * 2f;
		_glow.Radius = LightRadius * 1.3f;
		_glow.Shadows = false;
	}

	protected override void OnUpdate()
	{
		if ( _glow.IsValid() && _glow.Enabled != Glow )
			_glow.Enabled = Glow;
	}

	/// <summary>Whether any grow light is within <see cref="LightRadius"/> of a point (on this peer).</summary>
	public static bool InReach( Vector3 position )
	{
		if ( Game.ActiveScene is null ) return false;
		var reach = LightRadius;
		return Game.ActiveScene.GetAll<GrowLight>().Any( x => x.IsValid() && !x._broken && x.WorldPosition.Distance( position ) <= reach );
	}

	public static int CountOwned( Connection owner )
	{
		if ( owner is null || Game.ActiveScene is null ) return 0;
		return Game.ActiveScene.GetAll<GrowLight>().Count( x => x.IsValid() && x.Owner == owner );
	}

	/// <summary>Host: a grow light of the player's on whatever they look at.</summary>
	public static bool TrySpawn( Player owner )
	{
		if ( !Networking.IsHost || !owner.IsValid() ) return false;

		var go = CookStation.SpawnProp( owner, LightModel, Color.White, "Grow light" );
		if ( go is null ) return false;

		var light = go.Components.Create<GrowLight>();
		light.Health = LightHealth;

		go.Enabled = true;
		go.NetworkSpawn();
		return true;
	}

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e ) =>
		new IPressable.Tooltip( "Grow light", "light_mode", $"Plants within {(int)MathF.Round( LightRadius * 0.0254f )} m grow {WeedPot.LightSpeed:0.#}x faster" );

	// pressing does nothing; the tooltip is the point (pressable so the engine shows it)
	bool IPressable.CanPress( IPressable.Event e ) => true;
	bool IPressable.Press( IPressable.Event e ) => true;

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
			Notices.SendNotice( owner, "warning", Color.Orange, "One of your grow lights was smashed.", 4 );

		CookStation.PlayBreakEffects( WorldPosition );
		GameObject.Destroy();
	}
}
