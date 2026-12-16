using Bongo.UI;

/// <summary>
/// bongo.game gang turf, every client: each capture point's flag (a pole with a cloth in the owner's colour, and a
/// second cloth in the attacker's colour that climbs the pole as their bar fills while the owner's comes down) and a
/// flat glowing band on the ground at the zone's edge (GangSystem.Ring.cs); the "your turf is being taken" markers and
/// <c>/turf</c>'s markers. All local objects built from <see cref="TurfPointState"/>; no assets (the engine's cube and
/// line renderer, the default white material), so a code deploy is enough.
/// </summary>
public sealed partial class GangSystem
{
	const string MarkerPrefix = "turf:";
	const float PoleHeight = 230f;

	// The two cloths are the same size, so the attacker's reaching the top reads as the new owner's flag.
	// 2026-12-14: "while the red flag is raising, the other flag that's up there should be lowering. Like they're
	// getting replaced."
	const float ClothLength = 54f;
	const float ClothHeight = 34f;
	const float ClothTop = PoleHeight - 22f;
	const float ClothBottom = 40f;
	/// <summary>The climbing cloth hangs this far off the owner's, so the two don't z-fight as they pass mid-pole.</summary>
	const float ClimbClothOffset = 1.5f;
	/// <summary>How quickly a cloth catches up with where the bar puts it (per second, exponential).</summary>
	const float ClothFollowRate = 6f;

	sealed class Flag
	{
		public TurfPointState State;
		public GameObject Root;
		public GameObject Hinge;
		public ModelRenderer Cloth;
		public GameObject ClimbHinge;
		public ModelRenderer Climb;
		public LineRenderer Ring;
		public string RingLook;
		public Vector3 BuiltAt;
		public float BuiltRadius;
		/// <summary>The cloths' heights on the pole now, and where the bar wants them.</summary>
		public float OwnerZ, OwnerTargetZ, ClimbZ, ClimbTargetZ;
		/// <summary>The owner the cloth was last painted for: a change means the climb cloth just reached the top.</summary>
		public int PaintedOwner;
		public bool Grounded;
		public int Attempts;
		public RealTimeSince SinceBuild;
		public float Phase;
	}

	readonly Dictionary<TurfPointState, Flag> _flags = new();
	static Material _white;

	/// <summary>This client: point id to when its alert marker goes (<see cref="Time.Now"/>).</summary>
	readonly Dictionary<string, float> _alerts = new( StringComparer.OrdinalIgnoreCase );
	float _markAllUntil;
	RealTimeSince _sinceClientTick;

	void TickClient()
	{
		AnimateFlags();

		if ( _sinceClientTick < 0.25f ) return;
		_sinceClientTick = 0;

		UpdateFlags();
		UpdateMarkers();
	}

	// ---- flags ----

	void UpdateFlags()
	{
		UpdateViewer();
		UpdateDrumsWanted();
		var states = States.ToList();

		foreach ( var gone in _flags.Keys.Where( x => !x.IsValid() || !states.Contains( x ) ).ToList() )
		{
			if ( _flags[gone].Root.IsValid() ) _flags[gone].Root.Destroy();
			_flags.Remove( gone );
		}

		foreach ( var state in states )
		{
			if ( state.Radius <= 0f ) continue; // not synced yet

			if ( !_flags.TryGetValue( state, out var flag ) )
				_flags[state] = flag = new Flag { State = state, Phase = Game.Random.Float( 0f, 10f ) };

			// moved, resized, swept away by a map cleanup, or never landed on the map (it wasn't loaded yet: a few retries)
			var moved = flag.BuiltAt != state.Position || MathF.Abs( flag.BuiltRadius - state.Radius ) > 0.5f;
			if ( moved ) flag.Attempts = 0;
			var stale = !flag.Root.IsValid() || moved || flag.RingLook != RingLook()
				|| (!flag.Grounded && flag.SinceBuild > 3f && flag.Attempts < 20);
			if ( stale ) Build( flag );

			Paint( flag );
		}
	}

	/// <summary>The ground under <paramref name="point"/>, ignoring props and players; null when nothing's there (the map isn't in yet).</summary>
	float? Ground( Vector3 point, float above = 150f, float below = 400f )
	{
		var trace = Scene.Trace.Ray( point + Vector3.Up * above, point - Vector3.Up * below )
			.IgnoreDynamic()
			.WithoutTags( "player", "trigger", "debris", "clientside" )
			.Run();
		return trace.Hit && !trace.StartedSolid ? trace.EndPosition.z : null;
	}

	static GameObject MakeLocal( GameObject parent, string name )
	{
		var go = parent is null ? new GameObject( true, name ) : new GameObject( parent, true, name );
		go.NetworkMode = NetworkMode.Never;
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		go.Tags.Add( "debris", "clientside" );
		return go;
	}

	static ModelRenderer Box( GameObject parent, string name, Vector3 localPosition, Vector3 size, Color tint )
	{
		var go = MakeLocal( parent, name );
		go.LocalPosition = localPosition;
		go.LocalScale = size / Model.Cube.Bounds.Size;

		var renderer = go.Components.Create<ModelRenderer>();
		renderer.Model = Model.Cube;
		renderer.Tint = tint;
		_white ??= Material.Load( "materials/default/white.vmat" );
		if ( _white is not null ) renderer.MaterialOverride = _white;
		return renderer;
	}

	void Build( Flag flag )
	{
		if ( flag.Root.IsValid() ) flag.Root.Destroy();

		var state = flag.State;
		flag.BuiltAt = state.Position;
		flag.BuiltRadius = state.Radius;
		flag.SinceBuild = 0;
		flag.Attempts++;

		var groundZ = Ground( state.Position );
		flag.Grounded = groundZ.HasValue;
		var foot = state.Position.WithZ( groundZ ?? state.Position.z );

		var root = MakeLocal( null, $"Turf flag ({state.PointId}, local)" );
		root.WorldPosition = foot;
		root.WorldRotation = Rotation.Identity;
		flag.Root = root;

		// the pole, a cap, and a concrete foot
		Box( root, "Pole", new Vector3( 0f, 0f, PoleHeight * 0.5f ), new Vector3( 3.5f, 3.5f, PoleHeight ), new Color( 0.62f, 0.63f, 0.66f ) );
		Box( root, "Cap", new Vector3( 0f, 0f, PoleHeight + 2f ), new Vector3( 6f, 6f, 4f ), new Color( 0.8f, 0.72f, 0.35f ) );
		Box( root, "Foot", new Vector3( 0f, 0f, 3f ), new Vector3( 22f, 22f, 6f ), new Color( 0.45f, 0.45f, 0.45f ) );

		// the owner's cloth, on a hinge at the pole so it can sway; it comes down as a rival's bar fills
		var clothCentre = ClothLength * 0.5f + 2f;
		flag.OwnerZ = flag.OwnerTargetZ = ClothTop;
		flag.Hinge = MakeLocal( root, "Hinge" );
		flag.Hinge.LocalPosition = new Vector3( 0f, 0f, flag.OwnerZ );
		flag.Cloth = Box( flag.Hinge, "Cloth", new Vector3( 0f, clothCentre, 0f ), new Vector3( 1f, ClothLength, ClothHeight ), Gangs.NeutralColor );
		flag.PaintedOwner = state.Owner;

		// the attacker's cloth, climbing the pole with their bar
		flag.ClimbZ = flag.ClimbTargetZ = ClothBottom;
		flag.ClimbHinge = MakeLocal( root, "Climb hinge" );
		flag.ClimbHinge.LocalPosition = new Vector3( 0f, 0f, flag.ClimbZ );
		flag.Climb = Box( flag.ClimbHinge, "Climb cloth", new Vector3( ClimbClothOffset, clothCentre, 0f ), new Vector3( 1f, ClothLength, ClothHeight ), Gangs.NeutralColor );
		flag.ClimbHinge.Enabled = false;

		// the flat glowing band at the zone's edge (GangSystem.Ring.cs)
		flag.Ring = BuildRing( root, foot, state.Radius );
		flag.RingLook = RingLook();
	}

	void Paint( Flag flag )
	{
		var state = flag.State;
		if ( !flag.Root.IsValid() ) return;

		// a new owner: the climbing cloth just reached the top, so the owner's cloth (now theirs) is up there
		if ( state.Owner != flag.PaintedOwner )
		{
			flag.PaintedOwner = state.Owner;
			flag.OwnerZ = ClothTop;
		}

		var owner = Gangs.ColorOf( state.OwnerGang );
		if ( flag.Cloth.IsValid() && flag.Cloth.Tint != owner ) flag.Cloth.Tint = owner;

		// the attacker's cloth climbs with the bar while the owner's comes down (on a neutral point the grey one does)
		var climbing = state.UnderAttack;
		var progress = Math.Clamp( state.Progress, 0f, 1f );
		flag.OwnerTargetZ = climbing ? MathX.Lerp( ClothTop, ClothBottom, progress ) : ClothTop;
		flag.ClimbTargetZ = climbing ? MathX.Lerp( ClothBottom, ClothTop, progress ) : ClothBottom;

		if ( flag.ClimbHinge.IsValid() )
		{
			if ( flag.ClimbHinge.Enabled != climbing )
			{
				flag.ClimbHinge.Enabled = climbing;
				if ( climbing ) flag.ClimbZ = flag.ClimbTargetZ; // appears where the bar is, then follows it
			}
			if ( climbing )
			{
				var attacker = Gangs.ColorOf( state.CapturerGang );
				if ( flag.Climb.IsValid() && flag.Climb.Tint != attacker ) flag.Climb.Tint = attacker;
			}
		}
	}

	/// <summary>Every frame: the cloths sway and slide to where the bar puts them, and the ring pulses and fades.</summary>
	void AnimateFlags()
	{
		var t = Time.Now;
		var follow = 1f - MathF.Exp( -ClothFollowRate * Time.Delta );
		foreach ( var flag in _flags.Values )
		{
			if ( !flag.Root.IsValid() || !flag.State.IsValid() ) continue;

			var sway = MathF.Sin( (t + flag.Phase) * 1.6f ) * 14f + MathF.Sin( (t + flag.Phase) * 3.7f ) * 4f;
			flag.OwnerZ = MathX.Lerp( flag.OwnerZ, flag.OwnerTargetZ, follow );
			if ( flag.Hinge.IsValid() )
			{
				flag.Hinge.LocalRotation = Rotation.FromYaw( sway );
				flag.Hinge.LocalPosition = new Vector3( 0f, 0f, flag.OwnerZ );
			}
			if ( flag.ClimbHinge.IsValid() && flag.ClimbHinge.Enabled )
			{
				flag.ClimbZ = MathX.Lerp( flag.ClimbZ, flag.ClimbTargetZ, follow );
				flag.ClimbHinge.LocalRotation = Rotation.FromYaw( -sway * 0.8f );
				flag.ClimbHinge.LocalPosition = new Vector3( 0f, 0f, flag.ClimbZ );
			}

			AnimateRing( flag, t );
		}

		UpdateDrums();
	}

	// ---- markers ----

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void RpcAlert( string id, float seconds )
	{
		if ( Current is not { } system || string.IsNullOrEmpty( id ) ) return;
		system._alerts[id] = Time.Now + seconds;
		system._sinceClientTick = 1f; // show it now
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void RpcClearAlert( string id )
	{
		if ( Current is not { } system || string.IsNullOrEmpty( id ) ) return;
		system._alerts.Remove( id );
		system._sinceClientTick = 1f;
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void RpcMarkAll( float seconds )
	{
		if ( Current is not { } system ) return;
		system._markAllUntil = Time.Now + seconds;
		system._sinceClientTick = 1f;
	}

	void UpdateMarkers()
	{
		var markers = WorldMarkers.Current;
		if ( markers is null ) return;

		var states = States.ToList();
		var now = Time.Now;
		var shown = new HashSet<string>( StringComparer.OrdinalIgnoreCase );

		foreach ( var (id, until) in _alerts.ToList() )
		{
			var state = states.FirstOrDefault( x => string.Equals( x.PointId, id, StringComparison.OrdinalIgnoreCase ) );
			if ( now > until || state is null || !state.UnderAttack )
			{
				_alerts.Remove( id );
				continue;
			}

			shown.Add( id );
			markers.Set( new WorldMarker
			{
				Key = MarkerPrefix + id,
				Position = state.Position + Vector3.Up * (PoleHeight + 20f),
				Icon = "flag",
				Title = "Turf under attack",
				Detail = state.Contested
					? $"{state.Title}: contested"
					: $"{state.Title}: {Gangs.NameOf( state.CapturerGang )} {(int)(state.Progress * 100f)}%",
				Color = Gangs.ColorOf( state.CapturerGang ),
			} );
		}

		if ( now < _markAllUntil )
		{
			foreach ( var state in states )
			{
				if ( shown.Contains( state.PointId ) ) continue;
				shown.Add( state.PointId );
				markers.Set( new WorldMarker
				{
					Key = MarkerPrefix + state.PointId,
					Position = state.Position + Vector3.Up * (PoleHeight + 20f),
					Icon = "flag",
					Title = state.Title,
					Detail = state.Owner == 0 ? "neutral" : $"{Gangs.NameOf( state.OwnerGang )} turf",
					Color = Gangs.ColorOf( state.OwnerGang ),
				} );
			}
		}

		foreach ( var marker in markers.All.Where( x => x.Key.StartsWith( MarkerPrefix, StringComparison.Ordinal ) ).ToList() )
			if ( !shown.Contains( marker.Key[MarkerPrefix.Length..] ) )
				markers.Remove( marker.Key );
	}

	public override void Dispose()
	{
		foreach ( var flag in _flags.Values )
			if ( flag.Root.IsValid() ) flag.Root.Destroy();
		_flags.Clear();
		StopDrums();
		WorldMarkers.Current?.RemovePrefix( MarkerPrefix );
		base.Dispose();
	}
}
