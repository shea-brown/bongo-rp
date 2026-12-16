using Sandbox.UI;

/// <summary>
/// bongo.game media: the radio prop (docs/media-radios-tvs.md, "Spawnable radio"; "Radio model and panel"). Bought in
/// the M menu shop (Media), placed in front of the buyer like a printer, owned, physgunned by its owner, shot apart by
/// anyone. E on it opens the radio panel (<see cref="Bongo.Media.UI.MediaPanel"/>): power, stations, volume, a link.
/// /music still does all of it from chat.
///
/// Built from code (no prefab, no new asset): a networked physics prop with the cloud model we picked,
/// <c>frogpond.radio</c> (<see cref="MediaRadioModel"/>), scaled to tabletop size, with the model's own physics or a
/// box fitted to its bounds. If the package can't load, Sandbox's emitter speaker stands in, as in the first slice.
/// </summary>
public sealed class MediaRadio : Component, Component.IPressable, IPhysgunEvent, Component.IDamageable
{
	public const string ShopId = "bongo/media/radio";

	/// <summary>Open question 7 unanswered: the design's default.</summary>
	public const int Price = 250;

	public static readonly ShopItem[] ShopItems =
	[
		new( ShopItemKind.Media, ShopId, "Radio", Price, "Plays a station or any audio link to everyone nearby (about 30 m). You choose who can change it; anyone can mute it for themselves. E on it opens its panel." ),
	];

	[Sync( SyncFlags.FromHost )] public float Health { get; set; } = 40f;

	MediaSpeaker Speaker => GetComponent<MediaSpeaker>();

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e )
	{
		var speaker = Speaker;
		if ( !speaker.IsValid() ) return null;

		var whose = speaker.Ambient ? AmbientRadios.Label( speaker )
			: speaker.OwnerSteamId == (long)(Connection.Local?.SteamId ?? default) ? "Your radio" : $"{speaker.OwnerName ?? "Someone"}'s radio";
		return new IPressable.Tooltip( "Radio", "radio", $"{whose}: {speaker.NowPlaying}" );
	}

	bool IPressable.CanPress( IPressable.Event e ) => Speaker.IsValid();

	/// <summary>Runs on the presser's machine: the panel opens there, and each change it makes is a host request.</summary>
	bool IPressable.Press( IPressable.Event e )
	{
		var player = e.Source.IsValid() ? e.Source.GameObject.Root.GetComponent<Player>() : null;
		var speaker = Speaker;
		if ( player.IsValid() && !player.IsProxy && speaker.IsValid() )
			Bongo.Media.UI.MediaPanel.Toggle( speaker );

		return true;
	}

	void IPhysgunEvent.OnPhysgunGrab( IPhysgunEvent.GrabEvent e )
	{
		var owner = GameObject.GetComponent<Ownable>()?.Owner;
		if ( owner is not null && e.Grabber != owner )
			e.Cancelled = true;

		// the map's ambient radios: staff only (they have no body anyway; prop protection refuses everyone else too)
		if ( Speaker is { Ambient: true } && !Staff.IsStaff( e.Grabber ) )
			e.Cancelled = true;
	}

	void IDamageable.OnDamage( in DamageInfo damage )
	{
		if ( !Networking.IsHost || GameObject.IsDestroyed || damage.Damage <= 0f ) return;

		// a business's ambient radio is part of the place: it can't be shot apart (AmbientRadioSystem)
		if ( Speaker is { Ambient: true } ) return;

		Health -= damage.Damage;
		if ( Health > 0f ) return;

		var speaker = Speaker;
		MediaPolicy.LogChange( null, $"radio of {speaker?.OwnerSteamId} {speaker?.OwnerName} ({GameObject.Id})", "destroyed" );
		PlayBreakEffects( WorldPosition );
		GameObject.Destroy();
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void PlayBreakEffects( Vector3 position )
	{
		if ( Application.IsDedicatedServer ) return;
		Sound.Play( "sounds/ui/ui.undo.sound", position );
	}

	// ---- owning and buying (host) ----

	public static int CountOwned( long steamId )
	{
		if ( steamId == 0 || Game.ActiveScene is null ) return 0;
		return Game.ActiveScene.GetAll<MediaSpeaker>().Count( x => x.IsValid() && x.Kind == MediaSpeakerKind.Radio && x.OwnerSteamId == steamId );
	}

	public static ShopItem FindShopItem( string id ) => ShopItems.FirstOrDefault( x => string.Equals( x.Path, id, StringComparison.OrdinalIgnoreCase ) );

	/// <summary>Buyers whose radio is waiting for the cloud model, so a second click can't buy a second radio.</summary>
	static readonly HashSet<long> _placing = new();

	/// <summary>Host: sells a radio and places it in front of the player (as <see cref="ShopCatalog.TryBuyPrinter"/>).</summary>
	public static void TryBuy( Player player, string id )
	{
		if ( !Networking.IsHost || !player.IsValid() || player.Network.Owner is null ) return;

		var owner = player.Network.Owner;
		var steamId = (long)owner.SteamId;
		var item = FindShopItem( id );
		if ( !ShopCatalog.CanBuy( player.PlayerData, item, out var reason ) )
		{
			Notices.SendNotice( owner, "block", Color.Red, reason, 3 );
			return;
		}

		if ( _placing.Contains( steamId ) )
			return;

		if ( CountOwned( steamId ) >= MediaPolicy.MaxRadios )
		{
			Notices.SendNotice( owner, "block", Color.Red, MediaPolicy.MaxRadios == 1 ? "You already own a radio." : $"You already own {MediaPolicy.MaxRadios} radios.", 3 );
			return;
		}

		if ( !player.PlayerData.TryTakeMoney( item.Price ) )
			return;

		_ = PlaceBoughtAsync( player, owner, item );
	}

	static async Task PlaceBoughtAsync( Player player, Connection owner, ShopItem item )
	{
		var steamId = (long)owner.SteamId;
		_placing.Add( steamId );
		MediaSpeaker speaker = null;
		try
		{
			speaker = await SpawnAsync( player );
		}
		finally
		{
			_placing.Remove( steamId );
		}

		if ( speaker is not null )
		{
			Notices.SendNotice( owner, "$", Color.Green, $"{item.Title} purchased for {MoneyFormatter.Format( item.Price )}. E on it opens its panel.", 4 );
			return;
		}

		var data = PlayerData.For( owner );
		if ( data.IsValid() ) data.GiveMoney( item.Price );
		Notices.SendNotice( owner, "block", Color.Red, "Unable to place the radio right now.", 3 );
	}

	/// <summary>Host: a radio owned by this player on whatever they look at, with the cloud model (waiting for it if it's still loading).</summary>
	public static async Task<MediaSpeaker> SpawnAsync( Player owner )
	{
		var model = await MediaRadioModel.GetAsync();
		return TrySpawn( owner, model );
	}

	/// <summary>
	/// Host: a radio owned by this player on whatever they look at. No price or limit (the shop checks those).
	/// <paramref name="model"/> null means the cloud model if it's loaded by now, else the placeholder.
	/// </summary>
	public static MediaSpeaker TrySpawn( Player owner, Model model = null )
	{
		if ( !Networking.IsHost || !owner.IsValid() || owner.Network.Owner is null ) return null;

		if ( !PickModel( model, out model, out var placeholder, out var scale ) ) return null;

		var eyes = owner.EyeTransform;
		var trace = Game.SceneTrace.Ray( eyes.Position, eyes.Position + eyes.Forward * 120f )
			.IgnoreGameObjectHierarchy( owner.GameObject )
			.WithoutTags( "player" )
			.Run();

		var forward = eyes.Forward.WithZ( 0 ).Normal;
		if ( forward.Length.AlmostEqual( 0f ) ) forward = owner.WorldRotation.Forward;

		var point = trace.Hit ? trace.EndPosition - forward * 12f : trace.EndPosition;
		var down = Game.SceneTrace.Ray( point + Vector3.Up * 32f, point - Vector3.Up * 256f )
			.IgnoreGameObjectHierarchy( owner.GameObject )
			.WithoutTags( "player" )
			.Run();
		if ( down.Hit ) point = down.EndPosition;

		var go = BuildBody( model, placeholder, scale, point, -forward, $"Radio ({owner.Network.Owner.DisplayName})", dynamic: true );
		go.Tags.Add( "removable" );

		Ownable.Set( go, owner.Network.Owner );

		var data = owner.PlayerData;
		var speaker = go.Components.Create<MediaSpeaker>();
		speaker.Kind = MediaSpeakerKind.Radio;
		speaker.OwnerSteamId = (long)owner.Network.Owner.SteamId;
		speaker.OwnerName = data?.DisplayName ?? owner.Network.Owner.DisplayName;
		speaker.Volume = MediaSpeaker.DefaultVolume;

		go.Components.Create<MediaRadio>();

		go.Enabled = true;
		go.NetworkSpawn();

		MediaPolicy.LogChange( owner.Network.Owner, $"radio ({go.Id})", $"placed at {go.WorldPosition} ({model.ResourcePath}, scale {scale:0.##})" );
		return speaker;
	}

	/// <summary>
	/// The model a radio is built with: <paramref name="wanted"/> (null means the cloud model if it's loaded by now), else
	/// the placeholder speaker, else a dev box. False when not even that loads.
	/// </summary>
	internal static bool PickModel( Model wanted, out Model model, out bool placeholder, out float scale )
	{
		model = wanted ?? MediaRadioModel.Loaded;
		placeholder = model is null || model.IsError;
		if ( placeholder )
		{
			MediaRadioModel.Preload();
			model = Model.Load( MediaRadioModel.FallbackPath );
			if ( model is null || model.IsError ) model = Model.Load( "models/dev/box.vmdl" );
		}

		scale = placeholder ? MediaRadioModel.FallbackScale : MediaRadioModel.ScaleFor( model );
		return model is not null && !model.IsError;
	}

	/// <summary>
	/// Host: the radio's object, disabled and not yet networked: the model (or the placeholder speaker), scaled, its
	/// bottom on <paramref name="point"/>, its front towards <paramref name="facing"/>, with colliders and, when
	/// <paramref name="dynamic"/>, a rigidbody. Shared by bought radios and the map's ambient radios (<see cref="AmbientRadioSystem"/>).
	/// </summary>
	internal static GameObject BuildBody( Model model, bool placeholder, float scale, Vector3 point, Vector3 facing, string name, bool dynamic )
	{
		var go = Game.ActiveScene.CreateObject( false );
		go.Name = name;
		go.WorldRotation = Rotation.LookAt( facing.WithZ( 0 ).Normal, Vector3.Up ) * Rotation.FromYaw( placeholder ? 0f : MediaRadioModel.FrontYaw );
		go.WorldScale = Vector3.One * scale;

		if ( placeholder )
		{
			// the emitter speaker prefab's own collider and body rotation
			go.WorldPosition = point + Vector3.Up * 2f;

			var collider = go.Components.Create<BoxCollider>();
			collider.Center = new Vector3( 0f, 0f, 1.81f );
			collider.Scale = new Vector3( 4f, 4f, 3.39f );

			var body = Game.ActiveScene.CreateObject( false );
			body.Name = "Body";
			body.SetParent( go, false );
			body.LocalRotation = new Rotation( 0.269457906f, 0.653752565f, 0.269457906f, 0.653752565f );
			var bodyRenderer = body.Components.Create<ModelRenderer>();
			bodyRenderer.Model = model;
			body.Enabled = true;
		}
		else
		{
			// sit the model's bottom on the ground, whatever its origin
			go.WorldPosition = point + Vector3.Up * (0.5f - model.Bounds.Mins.z * scale);

			var renderer = go.Components.Create<ModelRenderer>();
			renderer.Model = model;

			// its own physics if it has a solid shape (as Sandbox's PropSpawner decides), else a box on its bounds.
			// A triangle-mesh-only model (frogpond.radio, 2026-12-10) gives a dynamic body no volume: mass 0, and
			// the physgun couldn't move it ("stuck in the ground"), so a mesh alone counts as no physics.
			var solid = model.Physics?.Parts?.Any( p => p.Hulls.Count + p.Spheres.Count + p.Capsules.Count > 0 ) ?? false;
			if ( solid )
			{
				var collider = go.Components.Create<ModelCollider>();
				collider.Model = model;
			}
			else
			{
				var collider = go.Components.Create<BoxCollider>();
				collider.Center = model.Bounds.Center;
				collider.Scale = model.Bounds.Size;
			}
		}

		// a static fixture (ambient radios) has no body: it can't be knocked off its counter or physgunned
		if ( dynamic ) go.Components.Create<Rigidbody>();

		return go;
	}
}
