using System.Threading.Tasks;
using Sandbox;

/// <summary>Which media player a <see cref="MediaSpawnEntity"/> places.</summary>
public enum MediaSpawnKind { FlatScreen, Projector, RetroTv, Radio }

/// <summary>
/// bongo.game: a spawn-menu stand-in for our media players (2026-12-13: "can the media players go in staff
/// entities menu"). Our TVs and radios are built in code (MediaTv.Placing, MediaRadio), not prefabs, so the
/// spawn menu's entry is a tiny prefab holding only this: on the host, once the spawn menu has made the spawner its
/// owner, it places the real one where that player looks, the same as buying it (owned by them, no price) and
/// removes itself. Staff only: the .sent paths are in <see cref="StaffOnlySpawns"/>.
/// </summary>
[Title( "Media Spawn" ), Category( "Media" )]
public sealed class MediaSpawnEntity : Component
{
	[Property] public MediaSpawnKind Kind { get; set; } = MediaSpawnKind.FlatScreen;

	protected override void OnStart()
	{
		if ( !Networking.IsHost ) return;
		_ = PlaceAsync();
	}

	async Task PlaceAsync()
	{
		// the spawner sets the owner right after the spawn; give it a moment
		await GameTask.DelaySeconds( 0.1f );
		if ( !this.IsValid() ) return;

		var owner = GameObject.Components.Get<Ownable>()?.Owner;
		var player = owner is null ? null : Player.FindForConnection( owner );

		try
		{
			if ( player.IsValid() )
			{
				if ( Kind == MediaSpawnKind.Radio )
					await MediaRadio.SpawnAsync( player );
				else
					await MediaTv.SpawnAsync( player, Kind switch
					{
						MediaSpawnKind.Projector => TvDisplay.Projector,
						MediaSpawnKind.RetroTv => TvDisplay.Retro,
						_ => TvDisplay.FlatScreen,
					} );
			}
			else
			{
				Log.Warning( $"MediaSpawnEntity: no owner to place a {Kind} for" );
			}
		}
		finally
		{
			if ( GameObject.IsValid() ) GameObject.Destroy();
		}
	}
}
