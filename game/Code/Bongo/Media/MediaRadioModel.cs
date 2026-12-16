/// <summary>
/// bongo.game media: the radio's model (docs/media-radios-tvs.md, "Radio model and panel"). We picked the cloud model
/// <c>frogpond.radio</c> (sbox.game/frogpond/radio, a Model package; 2026-12-10, "I like frogpond radio best").
///
/// Loaded at runtime on the host with <see cref="Cloud.Load{T}(string)"/>, the way Sandbox's spawn menu loads cloud
/// props (<c>PropSpawner</c>), not with the compile-time <c>Cloud.Model( "..." )</c>: that one is resolved by the
/// editor's code generator only (<c>ToolsDll.ResolvePackageAsset</c>), so a dedicated server compiling our source
/// (<c>ops/sbox deploy</c>) would get no <c>[assembly: Cloud.Asset]</c> and an error model. <c>Cloud.Load</c> mounts the
/// package through <c>ServerPackages.DownloadAndMount</c>, which on the host also registers it as a requirement, so
/// clients install it before they load in (or as soon as the host mounts it). Cloud models still load; only code in
/// community packages was cut (docs/investigations/2026-12-09-cloud-entities-no-code.md).
///
/// If the package can't be loaded, radios use the old placeholder (Sandbox's emitter speaker, scaled up) and the log
/// says so once.
/// </summary>
public static class MediaRadioModel
{
	public const string CloudIdent = "frogpond.radio";

	/// <summary>The placeholder: Sandbox's emitter speaker, about 4 units across, shown 3x.</summary>
	public const string FallbackPath = "entities/emitter/emitter_speaker.vmdl";

	public const float FallbackScale = 3f;

	/// <summary>A tabletop radio: the model is scaled so its longest side is in this range (inches, about 1 to 2 feet).</summary>
	public const float MinLongestSide = 12f;
	public const float MaxLongestSide = 22f;

	/// <summary>Yaw added when placing: the radio model's front is its -X (we saw a placed radio facing backwards,
	/// 2026-12-14).</summary>
	public const float FrontYaw = 180f;

	/// <summary>How long a purchase waits for the cloud model before it takes the placeholder.</summary>
	const float WaitSeconds = 15f;

	static Task<Model> _loading;
	static Model _cloud;
	static bool _failed;
	static bool _loggedFallback;

	/// <summary>The cloud model, once loaded; null while loading or when it failed.</summary>
	public static Model Loaded => _cloud is { IsError: false } ? _cloud : null;

	public static bool Failed => _failed;

	/// <summary>Host: starts loading the cloud model (once). Called at scene start and before every spawn.</summary>
	public static void Preload()
	{
		if ( _loading is not null || _cloud is not null ) return;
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

			_cloud = model;
			_failed = false;
			Log.Info( $"[Media] Radio model {CloudIdent} loaded ({model.ResourcePath}, bounds {model.Bounds.Size})." );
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
		_failed = true;
		_loading = null;
		if ( _loggedFallback ) return;
		_loggedFallback = true;
		Log.Warning( $"[Media] Couldn't load the radio model {CloudIdent} ({why}); radios use the placeholder {FallbackPath}." );
	}

	/// <summary>Host: the cloud model, waiting for it if it's still loading; null means use the placeholder.</summary>
	public static async Task<Model> GetAsync()
	{
		if ( Loaded is { } ready ) return ready;

		Preload();
		var loading = _loading;
		if ( loading is null ) return null;

		RealTimeSince waited = 0;
		while ( !loading.IsCompleted && waited < WaitSeconds )
			await GameTask.Delay( 100 );

		if ( Loaded is { } model ) return model;
		if ( !loading.IsCompleted ) Fail( $"still loading after {WaitSeconds:0} s" );
		return null;
	}

	/// <summary>The scale that makes this model a tabletop radio: 1 when it already is one.</summary>
	public static float ScaleFor( Model model )
	{
		var size = model.Bounds.Size;
		var longest = MathF.Max( size.x, MathF.Max( size.y, size.z ) );
		if ( !float.IsFinite( longest ) || longest <= 0.01f ) return 1f;
		if ( longest < MinLongestSide ) return MinLongestSide / longest;
		if ( longest > MaxLongestSide ) return MaxLongestSide / longest;
		return 1f;
	}
}

/// <summary>
/// bongo.game media: scene start. The host starts loading the radio's cloud model so the first radio bought doesn't
/// wait; every client with a screen gets the radio panel (<see cref="Bongo.Media.UI.MediaPanel"/>) and the car radio
/// picker (<see cref="Bongo.Vehicles.CarRadioPicker"/>) on its own screen panel, as the car dealer's menu does.
/// </summary>
public sealed class MediaUiSystem : GameObjectSystem<MediaUiSystem>, ISceneStartup
{
	public MediaUiSystem( Scene scene ) : base( scene )
	{
	}

	void ISceneStartup.OnHostInitialize()
	{
		MediaRadioModel.Preload();
		MediaTvModels.Preload(); // the flat screen's two cloud models
	}

	void ISceneStartup.OnClientInitialize()
	{
		if ( Application.IsDedicatedServer ) return;

		var ui = Scene.CreateObject();
		ui.Name = "Bongo Media UI";
		ui.NetworkMode = NetworkMode.Never;
		// above Sandbox's HUD and context menu (ZIndex 100), so the panels docked from the C menu take the mouse
		ui.Components.Create<ScreenPanel>().ZIndex = 110;
		ui.Components.Create<Bongo.Media.UI.MediaPanel>();
		ui.Components.Create<Bongo.Media.UI.TvPanel>(); // E on a TV (MediaTv)
		ui.Components.Create<Bongo.Media.UI.MediaBrowser>(); // Browse in the TV and radio panels
		ui.Components.Create<Bongo.Vehicles.CarRadioPicker>(); // middle mouse while driving
	}
}
