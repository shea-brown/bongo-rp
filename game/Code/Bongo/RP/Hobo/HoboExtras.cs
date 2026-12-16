/// <summary>
/// bongo.game: the Hobo's extras (2026-12-13 play-through: "a deplorable meth addict type", "a throwable poop ...
/// it like stains like your UI for a second", "a cigarette that they could be smoking", "a really nasty like hacking
/// cough"). The settings and the job check; the pieces are <see cref="PoopWeapon"/> (thrown <see cref="PoopLump"/>,
/// <see cref="Bongo.RP.UI.PoopSmear"/> on the victim's screen), <see cref="CigaretteWeapon"/>, the cough
/// (<see cref="Player.RequestCough"/>, /cough, the hold-C wheel) and <see cref="HoboFx"/> (the effects on every peer).
/// docs/jobs-crime-and-trade.md, "Built: Hobo extras". Nothing here is a crime and nothing does damage.
/// </summary>
public static class HoboExtras
{
	public const string JobPath = "bongo/rp/jobs/hobo.jobdef";

	public const string PoopPrefab = "bongo/rp/weapons/poop.prefab";
	public const string CigarettePrefab = "bongo/rp/weapons/cigarette.prefab";

	public const string SquelchSound = "bongo/sounds/poop_squelch.sound";
	/// <summary>One sad trombone slide on a direct hit (2026-12-14: "more like one womp").</summary>
	public const string WompSound = "bongo/sounds/poop_womp.sound";
	public const string CoughSound = "bongo/sounds/hobo_cough.sound";

	[ConVar( "bongo.hobo.recorded_coughs", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting, Help = "Coughs use real recordings (Open Sound, CC0); 0 goes back to the synthesized ones." )]
	public static bool RecordedCoughs { get; set; } = true;
	public const string DragSound = "bongo/sounds/cig_drag.sound";
	public const string ExhaleSound = "bongo/sounds/cig_exhale.sound";
	/// <summary>Hawking a loogie: a rattly throat-clear, then "ptoo" at <see cref="SpitAt"/> (2026-12-14).</summary>
	public const string HawkSound = "bongo/sounds/hobo_hawk.sound";
	public const string ThrowSound = "weapons/crowbar/sounds/crowbar.swing.sound";

	public static bool IsHobo( PlayerData data ) =>
		data.IsValid() && string.Equals( data.JobDefinitionPath, JobPath, StringComparison.OrdinalIgnoreCase );

	// ---- poop ----

	[Title( "Hobo: Poop Cooldown" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 500 ), Range( 0, 120 ), Step( 0.5f )]
	[ConVar( "bongo.hobo.poop_cooldown", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds between a hobo's poop throws. The poop never runs out." )]
	public static float PoopCooldown { get; set; } = 8f;

	[Title( "Hobo: Poop Throw Speed" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 501 ), Range( 200, 3000 ), Step( 50 )]
	[ConVar( "bongo.hobo.poop_speed", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Units per second a thrown poop leaves the hand at (plus a little lift and the thrower's own speed)." )]
	public static float PoopSpeed { get; set; } = 950f;

	[Title( "Hobo: Poop Gravity" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 502 ), Range( 0, 2000 ), Step( 25 )]
	[ConVar( "bongo.hobo.poop_gravity", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Units per second squared pulling a thrown poop down (the arc). The world's is about 800." )]
	public static float PoopGravity { get; set; } = 700f;

	[Title( "Hobo: Poop Smear Seconds" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 503 ), Range( 0, 10 ), Step( 0.25f )]
	[ConVar( "bongo.hobo.poop_smear_seconds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds the brown smear covers a hit player's screen (it fades out over the last part). 0: no smear." )]
	public static float PoopSmearSeconds { get; set; } = 6f; // 2.5 until 2026-12-14 ("it should stick around on your screen for a bit longer ... hobos are supposed to be annoying")

	[Title( "Hobo: Poop Hit Radius" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 504 ), Range( 4, 48 ), Step( 1 )]
	[ConVar( "bongo.hobo.poop_hit_radius", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Units from a player's middle (sideways) that count as a hit. A player is about 32 wide." )]
	public static float PoopHitRadius { get; set; } = 20f;

	[Title( "Hobo: Poop Stain Seconds" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 505 ), Range( 0, 600 ), Step( 5 )]
	[ConVar( "bongo.hobo.poop_stain_seconds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds the brown stain stays where a poop lands on the world. 0: no stains." )]
	public static float PoopStainSeconds { get; set; } = 60f;

	[Title( "Hobo: Poop Stain Size" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 506 ), Range( 4, 96 ), Step( 1 )]
	[ConVar( "bongo.hobo.poop_stain_size", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Width of a poop stain on the world, in units (inches)." )]
	public static float PoopStainSize { get; set; } = 26f;

	[Title( "Hobo: Most Poop Stains" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 507 ), Range( 0, 200 ), Step( 1 )]
	[ConVar( "bongo.hobo.poop_stain_max", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "The most poop stains at once on each machine; the oldest go first." )]
	public static int PoopStainMax { get; set; } = 40;

	[Title( "Hobo: Poop Lifetime" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 508 ), Range( 1, 20 ), Step( 0.5f )]
	[ConVar( "bongo.hobo.poop_lifetime", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds a thrown poop flies before it's gone if it never hits anything." )]
	public static float PoopLifetime { get; set; } = 5f;

	[Title( "Hobo: Poop Shade" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 509 ), Range( 0.3f, 2 ), Step( 0.05f )]
	[ConVar( "bongo.hobo.poop_shade", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Brightness of the poop's brown (1: as made; lower is darker). Read when a poop is drawn, so the next one shows it." )]
	public static float PoopShade { get; set; } = 1f;

	// ---- cough ----

	[Title( "Hobo: Cough Cooldown" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 510 ), Range( 0, 120 ), Step( 0.5f )]
	[ConVar( "bongo.hobo.cough_cooldown", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds between a hobo's coughs (/cough, the hold-C wheel, after a drag)." )]
	public static float CoughCooldown { get; set; } = 6f;

	[Title( "Hobo: Cough Shake" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 511 ), Range( 0, 5 ), Step( 0.1f )]
	[ConVar( "bongo.hobo.cough_shake", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "How hard the cougher's own view shakes on each hack. 0: no shake." )]
	public static float CoughShake { get; set; } = 1.2f;

	[Title( "Hobo: Cough After A Drag" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 512 ), Range( 0, 1 ), Step( 0.05f )]
	[ConVar( "bongo.hobo.cig_cough_chance", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Chance (0 to 1) that a long drag on the cigarette ends in a coughing fit (cooldown permitting)." )]
	public static float CigCoughChance { get; set; } = 0.25f;

	// ---- cigarette (cosmetic, so these only matter on clients; replicated so the server's values win) ----

	[Title( "Hobo: Cigarette Smoke" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 515 ), Range( 0, 3 ), Step( 0.1f )]
	[ConVar( "bongo.hobo.cig_smoke", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Scales the cigarette's smoke (the wisp off the tip and the exhaled puff). 0: no smoke." )]
	public static float CigSmoke { get; set; } = 1f;

	[Title( "Hobo: Cigarette Exhale Seconds" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 516 ), Range( 0, 5 ), Step( 0.1f )]
	[ConVar( "bongo.hobo.cig_exhale_seconds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Longest the exhaled smoke keeps coming after a drag (a short drag breathes out less)." )]
	public static float CigExhaleSeconds { get; set; } = 1.6f;

	[Title( "Hobo: Cigarette Long Drag" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 517 ), Range( 0.2f, 10 ), Step( 0.1f )]
	[ConVar( "bongo.hobo.cig_long_drag", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds of holding attack that make a full drag (the brightest tip, the biggest puff). Hold past it and you choke and cough." )]
	public static float CigLongDrag { get; set; } = 3.5f; // 2 until 2026-12-14: over-holding now always coughs

	[Title( "Hobo: Cigarette Tip Glow" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 518 ), Range( 0, 5 ), Step( 0.1f )]
	[ConVar( "bongo.hobo.cig_glow", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Brightness of the cigarette's tip during a drag (it smoulders at a fifth of this). 0: no glow." )]
	public static float CigGlow { get; set; } = 2.5f;

	// ---- spit (the cigarette's middle mouse: hawk a loogie; 2026-12-14) ----

	[Title( "Hobo: Spit Cooldown" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 530 ), Range( 0, 120 ), Step( 0.5f )]
	[ConVar( "bongo.hobo.spit_cooldown", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds between a hobo's loogies (middle mouse with the cigarette out)." )]
	public static float SpitCooldown { get; set; } = 6f;

	[Title( "Hobo: Spit Speed" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 531 ), Range( 200, 3000 ), Step( 50 )]
	[ConVar( "bongo.hobo.spit_speed", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Units per second the spit leaves the mouth at (plus the spitter's own speed)." )]
	public static float SpitSpeed { get; set; } = 1250f;

	[Title( "Hobo: Spit Gravity" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 532 ), Range( 0, 4000 ), Step( 25 )]
	[ConVar( "bongo.hobo.spit_gravity", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Units per second squared pulling the spit down. Higher than the poop's, so it drops sooner (a shorter range)." )]
	public static float SpitGravity { get; set; } = 1600f;

	[Title( "Hobo: Spit Hit Radius" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 533 ), Range( 2, 48 ), Step( 1 )]
	[ConVar( "bongo.hobo.spit_hit_radius", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Units from a player's middle (sideways) that count as a spit hit." )]
	public static float SpitHitRadius { get; set; } = 14f;

	[Title( "Hobo: Spit Smear Seconds" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 534 ), Range( 0, 10 ), Step( 0.1f )]
	[ConVar( "bongo.hobo.spit_smear_seconds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds a small wet smear shows on a player the spit hits. 0: none." )]
	public static float SpitSmearSeconds { get; set; } = 1.2f;

	[Title( "Hobo: Spit Stain Seconds" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 535 ), Range( 0, 600 ), Step( 5 )]
	[ConVar( "bongo.hobo.spit_stain_seconds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds the wet splat stays where spit lands on the world. 0: none. Counts towards the poop stain limit." )]
	public static float SpitStainSeconds { get; set; } = 30f;

	[Title( "Hobo: Spit Stain Size" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 536 ), Range( 2, 48 ), Step( 1 )]
	[ConVar( "bongo.hobo.spit_stain_size", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Width of a spit splat on the world, in units (inches)." )]
	public static float SpitStainSize { get; set; } = 9f;

	/// <summary>Seconds from middle mouse to the spit leaving the mouth: the "p" of the "ptoo" in hobo_hawk.wav
	/// (tools/audio/make_hobo_sounds.py, <c>HAWK_SPIT_AT</c>).</summary>
	public const float SpitAt = 0.72f;

	/// <summary>Seconds a spit flies before it's gone if it never hits anything.</summary>
	public const float SpitLifetime = 3f;

	/// <summary>Units per second of lift added to the spit (a little arc).</summary>
	public const float SpitLift = 40f;

	/// <summary>Where the spit starts, forward, right and down from the eye: just in front of the mouth.</summary>
	public static readonly Vector3 SpitReleaseOffset = new( 8f, 0f, 3.5f );

	/// <summary>The landing splat: the poop's squelch, higher and quieter.</summary>
	public const float SpitSplatPitch = 1.7f;
	public const float SpitSplatVolume = 0.35f;

	// ---- the hand (HoboHands: what's held and how the arm moves; cosmetic) ----

	[Title( "Hobo: Cigarette Raise Seconds" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 519 ), Range( 0.05f, 2 ), Step( 0.05f )]
	[ConVar( "bongo.hobo.cig_raise_seconds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds the hand takes to bring the cigarette up to the mouth for a drag, and to lower it again." )]
	public static float CigRaiseSeconds { get; set; } = 0.3f;

	[Title( "Hobo: Poop Wind-Up Seconds" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 520 ), Range( 0, 1 ), Step( 0.02f )]
	[ConVar( "bongo.hobo.poop_windup", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds the arm draws back before a poop throw." )]
	public static float PoopWindUp { get; set; } = 0.16f;

	[Title( "Hobo: Poop Swing Seconds" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 521 ), Range( 0.02f, 1 ), Step( 0.02f )]
	[ConVar( "bongo.hobo.poop_swing", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds the arm swings forward before the poop leaves the hand (it flies after wind-up plus swing)." )]
	public static float PoopSwing { get; set; } = 0.08f;

	[ConVar( "bongo.hobo.cig_hold", ConVarFlags.Replicated | ConVarFlags.Server, Help = "The body's hold type with the cigarette out (citizen holdtype: none hangs the arm, holditem holds the hand out in front)." )]
	public static string CigHold { get; set; } = "holditem";

	[ConVar( "bongo.hobo.poop_hold", ConVarFlags.Replicated | ConVarFlags.Server, Help = "The body's hold type with the poop out (citizen holdtype: none hangs the arm, holditem holds the hand out in front)." )]
	public static string PoopHold { get; set; } = "holditem";

	/// <summary>Seconds after a throw the poop's in hand again: when the cooldown allows another (and never before it's left).</summary>
	public static float PoopBackInHand => MathF.Max( PoopRelease + 0.1f, PoopCooldown );

	/// <summary>Seconds from the click to the poop leaving the hand.</summary>
	public static float PoopRelease => MathF.Max( 0f, PoopWindUp ) + MathF.Max( 0.02f, PoopSwing );

	/// <summary>
	/// Where a thrown poop starts, forward, right and down from the eye: the hand at the end of its swing, in the first
	/// person view and (pulled in to the arm's reach) on the body.
	/// </summary>
	public static readonly Vector3 PoopReleaseOffset = new( 14f, 7f, 4f );

	// ---- shared drawing helpers (dev shapes, as MediaTv's placing ghost and the keypad do) ----

	static Model _box;
	static Model _sphere;
	static Material _white;

	public static Model Box => _box ??= Model.Load( "models/dev/box.vmdl" );
	public static Model Sphere => _sphere ??= Model.Load( "models/dev/sphere.vmdl" );

	static Model _cylinder;

	/// <summary>A unit cylinder along X (-0.5 to 0.5, radius 0.5, both ends capped), built once in code: the engine has
	/// no dev cylinder and a box cigarette looked like a stick of chalk up close (2026-12-14: "a better model on
	/// the cigarette").</summary>
	public static Model Cylinder => _cylinder ??= BuildCylinder( 16 );

	static Model BuildCylinder( int sides )
	{
		var verts = new List<Vertex>();
		var indices = new List<int>();
		var tangent = new Vector4( 1f, 0f, 0f, 1f );

		for ( var i = 0; i <= sides; i++ )
		{
			var a = i / (float)sides * MathF.PI * 2f;
			var n = new Vector3( 0f, MathF.Cos( a ), MathF.Sin( a ) );
			verts.Add( new Vertex( new Vector3( -0.5f, 0f, 0f ) + n * 0.5f, n, tangent, new Vector2( i / (float)sides, 0f ) ) );
			verts.Add( new Vertex( new Vector3( 0.5f, 0f, 0f ) + n * 0.5f, n, tangent, new Vector2( i / (float)sides, 1f ) ) );
		}
		for ( var i = 0; i < sides; i++ )
		{
			var b = i * 2;
			indices.AddRange( new[] { b, b + 2, b + 1, b + 1, b + 2, b + 3 } );
		}

		void Cap( float x, Vector3 normal, bool flip )
		{
			var centre = verts.Count;
			var capTangent = new Vector4( 0f, 1f, 0f, 1f );
			verts.Add( new Vertex( new Vector3( x, 0f, 0f ), normal, capTangent, new Vector2( 0.5f, 0.5f ) ) );
			for ( var i = 0; i <= sides; i++ )
			{
				var a = i / (float)sides * MathF.PI * 2f;
				verts.Add( new Vertex( new Vector3( x, MathF.Cos( a ) * 0.5f, MathF.Sin( a ) * 0.5f ), normal, capTangent, new Vector2( 0.5f + MathF.Cos( a ) * 0.5f, 0.5f + MathF.Sin( a ) * 0.5f ) ) );
			}
			for ( var i = 0; i < sides; i++ )
			{
				if ( flip ) indices.AddRange( new[] { centre, centre + 2 + i, centre + 1 + i } );
				else indices.AddRange( new[] { centre, centre + 1 + i, centre + 2 + i } );
			}
		}
		Cap( 0.5f, Vector3.Forward, false );
		Cap( -0.5f, Vector3.Backward, true );

		var mesh = new Mesh( Material.Load( "materials/dev/primary_white.vmat" ) );
		mesh.CreateVertexBuffer( verts.Count, Vertex.Layout, verts );
		mesh.CreateIndexBuffer( indices.Count, indices );
		mesh.Bounds = new BBox( new Vector3( -0.5f ), new Vector3( 0.5f ) );
		return Model.Builder.AddMesh( mesh ).Create();
	}
	public static Material White => _white ??= Material.Load( "materials/default/white.vmat" );

	/// <summary>A child renderer of a dev shape stretched to <paramref name="size"/> (local units), tinted, never networked.</summary>
	public static ModelRenderer AddShape( GameObject parent, string name, Model model, Vector3 center, Vector3 size, Color tint )
	{
		if ( model is null || model.IsError || !parent.IsValid() ) return null;

		var bounds = model.Bounds;
		var child = parent.Scene.CreateObject( false );
		child.Name = name;
		child.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		child.NetworkMode = NetworkMode.Never;
		child.SetParent( parent, false );
		child.LocalScale = new Vector3( size.x / MathF.Max( 0.01f, bounds.Size.x ), size.y / MathF.Max( 0.01f, bounds.Size.y ), size.z / MathF.Max( 0.01f, bounds.Size.z ) );
		child.LocalPosition = center - bounds.Center * child.LocalScale;
		child.LocalRotation = Rotation.Identity;

		var renderer = child.Components.Create<ModelRenderer>();
		renderer.Model = model;
		renderer.Tint = tint;
		renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		if ( White is { } white && !white.IsError )
			renderer.MaterialOverride = white;

		child.Enabled = true;
		return renderer;
	}

	/// <summary>Where a player's mouth is, from the body's head bone (eye height and forward as a fallback).</summary>
	public static Transform MouthOf( Player player )
	{
		if ( !player.IsValid() ) return global::Transform.Zero;

		var renderer = player.Controller.IsValid() ? player.Controller.Renderer : null;

		// the citizen's "eyes" attachment (CameraEntity tracks NPCs by it): the mouth is a little below and in front
		if ( renderer.IsValid() && renderer.GetAttachment( "eyes" ) is { } eyes )
		{
			var facing = Rotation.FromYaw( eyes.Rotation.Yaw() );
			return new Transform( eyes.Position + Vector3.Down * 3.6f + facing.Forward * 1.6f, eyes.Rotation );
		}

		if ( renderer.IsValid() && renderer.TryGetBoneTransform( "head", out var head ) )
		{
			// the citizen's head bone sits at the base of the skull; the mouth is a little up and forward of it
			var facing = Rotation.FromYaw( player.EyeTransform.Rotation.Yaw() );
			var position = head.Position + Vector3.Up * 3.2f + facing.Forward * 4.6f;
			return new Transform( position, player.EyeTransform.Rotation );
		}

		var eye = player.EyeTransform;
		return new Transform( eye.Position + Vector3.Down * 3.5f + eye.Rotation.Forward * 3f, eye.Rotation );
	}
}
