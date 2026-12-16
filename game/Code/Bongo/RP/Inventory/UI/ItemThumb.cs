using Sandbox.UI;

namespace Bongo.RP.UI;

/// <summary>
/// An item's picture: the engine's runtime render of its model (a <c>thumb:</c> path), loaded through Sandbox's
/// <see cref="ThumbnailLoader"/> so a screen of tiles spreads the work over frames, the way the spawn menu does.
/// Has the class <c>loading</c> until the texture is in and <c>failed</c> if there's none; the tile's name shows
/// either way (docs/investigations/2026-12-03-weapon-icons-blank.md: pictures can go missing).
/// </summary>
public sealed class ItemThumb : Panel
{
	[Parameter] public string Path { get; set; }

	string _applied;

	public override void Tick()
	{
		base.Tick();

		if ( Path == _applied ) return;

		if ( string.IsNullOrWhiteSpace( Path ) )
		{
			Style.SetBackgroundImage( (Texture)null );
			_applied = Path;
			SetClass( "loading", false );
			SetClass( "failed", true );
			return;
		}

		switch ( ThumbnailLoader.Get( Path, IsVisible, out var texture ) )
		{
			case ThumbnailLoader.State.Ready:
				Style.SetBackgroundImage( texture );
				_applied = Path;
				SetClass( "loading", false );
				SetClass( "failed", false );
				break;

			case ThumbnailLoader.State.Failed:
				Style.SetBackgroundImage( (Texture)null );
				_applied = Path;
				SetClass( "loading", false );
				SetClass( "failed", true );
				break;

			default:
				SetClass( "loading", true );
				break;
		}
	}
}
