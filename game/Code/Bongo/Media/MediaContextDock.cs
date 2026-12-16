/// <summary>
/// bongo.game media: the TV and radio panels from the hold-C context menu (docs/media-radios-tvs.md, "Viewing and
/// control (2026-12-10)"). 2026-12-10: "if your cursor is on the screen and you go into the C menu, it pops up on
/// the left side of the screen ... so you don't have to be like right up close to it to manipulate it."
///
/// Each client, while Sandbox's context menu is open (<see cref="InspectCursor.IsOpen"/>): the mouse ray (up to
/// <see cref="Reach"/>, stopped by the world and props) finds a TV, flat screen, projector picture or radio; moving
/// onto one opens its panel docked on the left (<see cref="Bongo.Media.UI.TvPanel.OpenDocked"/>,
/// <see cref="Bongo.Media.UI.MediaPanel.OpenDocked"/>). It stays while the mouse goes to it or elsewhere, switches when
/// another device is hovered, and closes with the menu (or its X, or past <see cref="CloseDistance"/>). Hovering the
/// same device again after closing it reopens it only once the mouse has left it. Permissions are the E panel's: the
/// host checks who may change it and accepts panel requests from up to <see cref="HostReach"/>. A car radio isn't
/// docked (hovering a car is for other things; the driver has the picker). No Facepunch file: it reads the context
/// menu's public cursor.
/// </summary>
public sealed class MediaContextDock : GameObjectSystem<MediaContextDock>
{
	/// <summary>How far the mouse ray finds media devices (about 50 m).</summary>
	public const float Reach = 2000f;

	/// <summary>A docked panel closes when the player is further than this from the device.</summary>
	public const float CloseDistance = 2300f;

	/// <summary>The host accepts panel requests from this far (a little more than <see cref="CloseDistance"/>).</summary>
	public const float HostReach = 2500f;

	const float HoverInterval = 0.05f;

	Component _hovered;
	bool _wasOpen;
	RealTimeSince _sinceHover;

	public MediaContextDock( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 42, Tick, "MediaContextDock.Tick" );
	}

	void Tick()
	{
		if ( Application.IsDedicatedServer ) return;

		if ( !InspectCursor.IsOpen )
		{
			// the panels close themselves with the menu; forget the hover so the next C starts fresh
			_wasOpen = false;
			_hovered = null;
			return;
		}

		if ( !_wasOpen )
		{
			_wasOpen = true;
			_sinceHover = HoverInterval;
		}

		if ( _sinceHover < HoverInterval ) return;
		_sinceHover = 0;

		// the mouse on a docked panel: whatever is behind it doesn't count
		var tvPanel = Bongo.Media.UI.TvPanel.Current;
		var radioPanel = Bongo.Media.UI.MediaPanel.Current;
		if ( tvPanel is { IsPointerOver: true } || radioPanel is { IsPointerOver: true } ) return;

		var target = FindHovered();
		if ( target == _hovered ) return;
		_hovered = target;

		switch ( target )
		{
			case MediaTv tv when tv.IsValid():
				if ( tvPanel is null || !tvPanel.IsShowing( tv ) ) Bongo.Media.UI.TvPanel.OpenDocked( tv );
				break;

			case MediaSpeaker speaker when speaker.IsValid():
				if ( radioPanel is null || !radioPanel.IsShowing( speaker ) ) Bongo.Media.UI.MediaPanel.OpenDocked( speaker );
				break;
		}
	}

	/// <summary>The TV or radio under the mouse, or null.</summary>
	Component FindHovered()
	{
		var camera = Scene.Camera;
		if ( !camera.IsValid() ) return null;

		var ray = InspectCursor.Ray;
		var local = Player.FindLocalPlayer();

		var trace = Scene.Trace.Ray( ray.Position, ray.Position + ray.Forward * Reach )
			.WithoutTags( "player", "trigger" );
		if ( local.IsValid() ) trace = trace.IgnoreGameObjectHierarchy( local.GameObject );
		var hit = trace.Run();

		var hitDistance = hit.Hit ? hit.Distance : Reach;
		Component found = null;
		var foundDistance = float.MaxValue;

		if ( hit.Hit && hit.GameObject.IsValid() )
		{
			var root = hit.GameObject.Root;
			if ( root.GetComponent<MediaTv>() is { } hitTv && hitTv.IsValid() )
			{
				found = hitTv;
				foundDistance = hitDistance;
			}
			else if ( root.GetComponent<MediaSpeaker>() is { } speaker && speaker.IsValid() && speaker.Kind == MediaSpeakerKind.Radio )
			{
				found = speaker;
				foundDistance = hitDistance;
			}
		}

		// a picture in front of whatever the ray hit (a projector's picture lies on the wall it hit)
		foreach ( var tv in Scene.GetAll<MediaTv>() )
		{
			if ( !tv.IsValid() || !tv.PictureHit( ray, out var distance ) ) continue;
			if ( distance > hitDistance + 4f || distance > Reach || distance >= foundDistance ) continue;

			found = tv;
			foundDistance = distance;
		}

		return found;
	}
}
