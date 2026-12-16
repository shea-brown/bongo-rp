/// <summary>
/// The arrest baton's own model (2026-12-13: "the arrest baton is a crowbar. We should probably find a different
/// model for that"). A side-handle police baton (PR-24 style) from sbox.game: <c>titanovsky.policebaton</c>, a Model
/// package made from the CC0 "Free CC0 Melee Weapons Pack" by 3dmodelscc0 (itch.io), so no attribution is required.
///
/// Loaded at runtime with <see cref="Cloud.Load{T}(string)"/> on every peer, as the radio and TV models are
/// (<see cref="MediaRadioModel"/> says why not the compile-time <c>Cloud.Model</c>): on the host that also registers the
/// package as a requirement, so joining clients install it. Until it loads, or if it never does, the baton keeps
/// Sandbox's crowbar, so it is never invisible.
///
/// From the package's metadata (version 53823, read 2026-12-13, not yet seen in game): the baton runs along the model's
/// Z from -5.96 to +5.80 (about 11.8 units, half a real 24-inch PR-24, so it's drawn at <see cref="Scale"/>), the side
/// handle sticks out toward -Y at z about +2.85 (the short end is +Z), and its physics hull covers only the side
/// handle, so the colliders stay the crowbar's.
/// </summary>
public static class ArrestBatonModel
{
	public const string CloudIdent = "titanovsky.policebaton";

	/// <summary>Drawn at twice its modelled size: about 23.5 units, a real PR-24's 24 inches.</summary>
	public const float Scale = 2f;

	/// <summary>How long a renderer waits for the package before it gives up and keeps the crowbar.</summary>
	const float WaitSeconds = 60f;

	static Task<Model> _loading;
	static Model _model;
	static bool _loggedFailure;
	static bool _failed;
	static RealTimeSince _sinceFailure;

	/// <summary>After a failed load, callers asking every frame wait this long before the next try.</summary>
	const float RetrySeconds = 30f;

	/// <summary>The baton model, once loaded; null while loading or when it failed.</summary>
	public static Model Loaded => _model is { IsError: false } ? _model : null;

	/// <summary>Starts loading the package (once per process; again <see cref="RetrySeconds"/> after a failure).</summary>
	public static void Preload()
	{
		if ( _loading is not null || Loaded is not null ) return;
		if ( _failed && _sinceFailure < RetrySeconds ) return;
		_loading = LoadAsync();
	}

	static async Task<Model> LoadAsync()
	{
		try
		{
			var model = await Cloud.Load<Model>( CloudIdent );
			if ( model is null || model.IsError )
			{
				Fail( "the package gave no model" );
				return null;
			}

			_model = model;
			_failed = false;
			Log.Info( $"[Law] Arrest baton model {CloudIdent} loaded ({model.ResourcePath}, bounds {model.Bounds.Size})." );
			return model;
		}
		catch ( Exception ex )
		{
			Fail( ex.Message );
			return null;
		}
	}

	static void Fail( string why )
	{
		_loading = null;
		_failed = true;
		_sinceFailure = 0;
		if ( _loggedFailure ) return;
		_loggedFailure = true;
		Log.Warning( $"[Law] Couldn't load the arrest baton model {CloudIdent} ({why}); the baton keeps the crowbar model." );
	}

	/// <summary>The baton model, waiting for it if it's still loading; null means keep the crowbar.</summary>
	public static async Task<Model> GetAsync()
	{
		if ( Loaded is { } ready ) return ready;

		Preload();
		var loading = _loading;
		if ( loading is null ) return null;

		RealTimeSince waited = 0;
		while ( !loading.IsCompleted && waited < WaitSeconds )
			await GameTask.Delay( 100 );

		return Loaded;
	}
}

/// <summary>
/// Puts the baton's cloud model on a renderer that shows the crowbar until it loads: the held world model
/// (<c>bongo/rp/weapons/arrest_baton_wm.prefab</c>) and the loose model in <c>arrest_baton.prefab</c>. The baton is placed
/// relative to where the crowbar was (the object's transform in the prefab), moved by <see cref="BatonOffset"/> and
/// <see cref="BatonAngles"/>, so with both at zero it lies where the crowbar did. They're applied every frame, so they
/// can be tuned live from the inspector in play.
/// </summary>
[Title( "Arrest Baton Cloud Model" )]
public sealed class ArrestBatonCloudModel : Component
{
	/// <summary>The renderer that shows the crowbar now and gets the baton; on this object.</summary>
	[Property] public ModelRenderer Renderer { get; set; }

	/// <summary>Moves the baton from where the crowbar was, in the crowbar's own space.</summary>
	[Property] public Vector3 BatonOffset { get; set; }

	/// <summary>Turns the baton from how the crowbar was turned.</summary>
	[Property] public Angles BatonAngles { get; set; }

	[Property] public float BatonScale { get; set; } = ArrestBatonModel.Scale;

	Transform _crowbarTransform;
	bool _swapped;

	protected override void OnStart()
	{
		_crowbarTransform = LocalTransform;
		_ = SwapAsync();
	}

	async Task SwapAsync()
	{
		var model = await ArrestBatonModel.GetAsync();
		if ( model is null || !this.IsValid() || !Renderer.IsValid() ) return;

		Renderer.Model = model;
		_swapped = true;
		Place();
	}

	protected override void OnUpdate()
	{
		if ( _swapped ) Place();
	}

	void Place()
	{
		LocalTransform = _crowbarTransform.ToWorld( new Transform( BatonOffset, BatonAngles.ToRotation(), BatonScale ) );
	}
}

/// <summary>Starts loading the baton model at scene start, on the host and on every client, so the first one out has it.</summary>
public sealed class ArrestBatonModelSystem : GameObjectSystem<ArrestBatonModelSystem>, ISceneStartup
{
	public ArrestBatonModelSystem( Scene scene ) : base( scene )
	{
	}

	void ISceneStartup.OnHostInitialize() => ArrestBatonModel.Preload();

	void ISceneStartup.OnClientInitialize() => ArrestBatonModel.Preload();
}
