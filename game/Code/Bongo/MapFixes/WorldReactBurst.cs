using System;
using Sandbox;

/// <summary>
/// The splinters and dust of a bench or bin a car burst (<see cref="WorldReact"/>, <see cref="WorldReactState.Burst"/>),
/// drawn by each client on its own. None of Rockford's benches or bins has break pieces, so the burst is the engine's
/// own bullet-impact effects for wood and metal (<c>prefabs/surface/*_bullet.prefab</c>: flecks, dust, a smoke ring),
/// a few of them scaled up round the prop and thrown up and along. Each removes itself when done (its own
/// <c>TemporaryEffect</c>). Capped: at most <see cref="MaxPerSecond"/> bursts a second across the map and none beyond
/// <see cref="DrawDistance"/>, so ploughing down a row of 20 benches costs a handful of effects.
/// </summary>
public static class WorldReactBurst
{
	const string WoodPrefab = "prefabs/surface/wood_bullet.prefab";
	const string MetalPrefab = "prefabs/surface/metal_bullet.prefab";

	public const float DrawDistance = 4000f;
	const int MaxPerSecond = 4;

	/// <summary>Effects per burst, and how much bigger than a bullet hole each is.</summary>
	const int Pieces = 3;
	const float PieceScale = 2.5f;

	static RealTimeSince _sinceWindow;
	static int _inWindow;
	static bool _warned;

	/// <summary>Splinters and dust round <paramref name="bounds"/>; a bin adds metal sparks to one of them.</summary>
	public static void Play( Scene scene, Vector3 center, BBox bounds, bool metal )
	{
		if ( scene is null || Application.IsDedicatedServer || Application.IsHeadless )
			return;

		var camera = scene.Camera;
		if ( camera.IsValid() && camera.WorldPosition.Distance( center ) > DrawDistance )
			return;

		if ( _sinceWindow > 1f )
		{
			_sinceWindow = 0;
			_inWindow = 0;
		}

		if ( _inWindow >= MaxPerSecond )
			return;

		_inWindow++;

		var size = bounds.Size;
		for ( var i = 0; i < Pieces; i++ )
		{
			var prefab = metal && i == 0 ? MetalPrefab : WoodPrefab;
			var at = center + new Vector3(
				Random.Shared.Float( -0.4f, 0.4f ) * size.x,
				Random.Shared.Float( -0.4f, 0.4f ) * size.y,
				Random.Shared.Float( -0.2f, 0.3f ) * size.z );

			// the impact effects spray along their forward axis: up and out
			var direction = (Vector3.Up * 1.2f + Vector3.Random.WithZ( 0 )).Normal;
			var transform = new Transform( at, Rotation.LookAt( direction ), PieceScale );

			GameObject fx;
			try
			{
				fx = GameObject.Clone( prefab, new CloneConfig { Transform = transform, StartEnabled = true } );
			}
			catch ( Exception e )
			{
				fx = null;
				if ( !_warned )
					Log.Warning( $"WorldReactBurst: couldn't make {prefab}: {e.Message}" );
				_warned = true;
			}

			if ( !fx.IsValid() )
			{
				if ( !_warned )
					Log.Warning( $"WorldReactBurst: couldn't load {prefab}, no splinters" );
				_warned = true;
				return;
			}

			fx.Name = "Burst splinters";
			fx.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
			fx.NetworkMode = NetworkMode.Never;
		}
	}
}
