/// <summary>
/// bongo.game media: the flat screen TV's models (docs/media-radios-tvs.md, "Built: flat screens and projectors").
/// 2026-12-10, on the CRT: "yo wtf is this model this should be like a big flat screen by default".
///
/// Two cloud models of one TV by Baik (sbox.game/baik/flatscreen_tv and sbox.game/baik/flatscreen_tv_stand, Model
/// packages): the same 60" class panel wall-mounted and on its stand, each with its own physics hull. Loaded at runtime
/// on the host with <see cref="Cloud.Load{T}(string)"/> as the radio's model is (MediaRadioModel.cs says why not
/// <c>Cloud.Model</c>); clients get the package through the server's package list.
///
/// Measured 2026-12-10 from their vertices (engine 26.12.08a), before <see cref="FlatScale"/>:
/// - stand: upright, the screen faces +X; the glass is at x -2.35, 49.4 wide (y) by 28.9 high (z), centred at z 17.15;
///   the bezel's front is at x -2.10 and the stand's foot reaches x +1.72; the bottom is at z 0.
/// - wall: lies flat, the screen faces +Z; the glass is at z 1.54, 49.4 (y) by 28.9 (x), centred on the origin; the
///   back is at z 0, so the origin sits on the wall.
///
/// If a package can't load, the TV is built from Sandbox's dev box instead (a black slab of the same size).
/// </summary>
public static class MediaTvModels
{
	public static readonly CloudPropModel Stand = new( "baik.flatscreen_tv_stand", "flat screen TV (stand)" );
	public static readonly CloudPropModel Wall = new( "baik.flatscreen_tv", "flat screen TV (wall)" );

	/// <summary>
	/// How much bigger than modelled the flat screen is shown: 2.4 since 2026-12-10, about a 135" screen with a
	/// 119 x 69 unit picture ("I kind of want the flat screen TV to be quite a bit bigger", then "Even bigger than
	/// that" after a live 1.8). Was 1.15, a 65" TV.
	/// </summary>
	public const float FlatScale = 2.4f;

	/// <summary>The glass, in each model's own space (before <see cref="FlatScale"/>).</summary>
	public static readonly Vector2 ScreenSize = new( 49.4f, 28.9f );

	public static readonly Vector3 StandScreenCenter = new( -2.30f, 0f, 17.15f );

	public static readonly Vector3 WallScreenCenter = new( 0f, 0f, 1.59f );

	/// <summary>The wall model's screen faces its +Z with its +X up: a picture facing +X, up +Z, turned onto that.</summary>
	public static Rotation WallScreenRotation => Rotation.LookAt( Vector3.Up, Vector3.Forward );

	/// <summary>Host: starts loading both (once). Called at scene start and before every flat screen is placed.</summary>
	public static void Preload()
	{
		Stand.Preload();
		Wall.Preload();
	}
}

/// <summary>
/// A cloud Model package loaded at runtime on the host, as <see cref="MediaRadioModel"/> loads the radio's: once, waited
/// for up to 15 s by a purchase, logged once if it fails (the caller then builds a stand-in).
/// </summary>
public sealed class CloudPropModel
{
	public string Ident { get; }

	readonly string _what;
	Task<Model> _loading;
	Model _model;
	bool _loggedFailure;

	const float WaitSeconds = 15f;

	public CloudPropModel( string ident, string what )
	{
		Ident = ident;
		_what = what;
	}

	/// <summary>The model, once loaded; null while loading or when it failed.</summary>
	public Model Loaded => _model is { IsError: false } ? _model : null;

	public bool Failed { get; private set; }

	public void Preload()
	{
		if ( _loading is not null || Loaded is not null ) return;
		_loading = LoadAsync();
	}

	async Task<Model> LoadAsync()
	{
		try
		{
			var model = await Cloud.Load<Model>( Ident );
			if ( model is null || model.IsError )
			{
				Fail( "the package gave no model" );
				return null;
			}

			_model = model;
			Failed = false;
			Log.Info( $"[Media] {_what} model {Ident} loaded ({model.ResourcePath}, bounds {model.Bounds.Size})." );
			return model;
		}
		catch ( Exception ex )
		{
			Fail( ex.Message );
			return null;
		}
	}

	void Fail( string why )
	{
		Failed = true;
		_loading = null;
		if ( _loggedFailure ) return;
		_loggedFailure = true;
		Log.Warning( $"[Media] Couldn't load the {_what} model {Ident} ({why}); building a stand-in from the dev box." );
	}

	/// <summary>Host: the model, waiting for it if it's still loading; null means build the stand-in.</summary>
	public async Task<Model> GetAsync()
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
}
