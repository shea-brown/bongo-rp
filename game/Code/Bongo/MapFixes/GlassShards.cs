using System;
using System.Collections.Generic;
using Sandbox;

/// <summary>
/// Falling glass from <see cref="GlassPane"/>s: client-side only (never networked, nothing on a dedicated
/// server). Each shard is the real shape of the piece that fell, a thin slab with the pane's own material, on
/// a light rigidbody; it tumbles, bounces with a tinkle, and shrinks away after a few seconds. Live shards are
/// capped (<see cref="MaxShards"/>): when the cap is reached the oldest goes first, so a city block of
/// shattering windows costs the same as one. Big pieces are split into a few shards before they fall.
/// </summary>
public static class GlassShards
{
	/// <summary>Most shards alive at once (GTX 970-class budget).</summary>
	public const int MaxShards = 90;

	/// <summary>Pieces smaller than this (square units) are dust: not worth a body.</summary>
	const float MinArea = 0.6f;

	/// <summary>Pieces bigger than this are split into a few shards before they fall.</summary>
	const float SplitArea = 260f;

	/// <summary>Most tinkle sounds per second, across all shards.</summary>
	const int MaxTinklesPerSecond = 8;

	static readonly LinkedList<GlassShard> _live = new();
	static readonly List<Vertex> _vertices = new( 128 );
	static readonly List<int> _indices = new( 192 );
	static RealTimeSince _sinceTinkleWindow;
	static int _tinkles;

	public static int Count => _live.Count;

	internal static void Register( GlassShard shard, out LinkedListNode<GlassShard> node ) => node = _live.AddLast( shard );

	internal static void Unregister( LinkedListNode<GlassShard> node )
	{
		if ( node.List == _live )
			_live.Remove( node );
	}

	/// <summary>Rate limit for tinkles, so a hundred shards landing at once don't make a hundred sounds.</summary>
	internal static bool TryTinkle()
	{
		if ( _sinceTinkleWindow > 1f )
		{
			_sinceTinkleWindow = 0;
			_tinkles = 0;
		}

		if ( _tinkles >= MaxTinklesPerSecond )
			return false;

		_tinkles++;
		return true;
	}

	/// <summary>Drops <paramref name="piece"/> (pane-local u, v) out of <paramref name="pane"/>.</summary>
	public static void Spawn( GlassPane pane, Vector2[] piece, Vector3 velocity, float spin, int depth = 0 )
	{
		if ( Application.IsDedicatedServer || !pane.IsValid() )
			return;

		var area = GlassFracture.Area( piece );
		if ( area < MinArea )
			return;

		if ( area > SplitArea && depth < 3 )
		{
			var parts = new List<Vector2[]>( 8 );
			var rng = new GlassRng( (uint)Game.Random.Int( 1, int.MaxValue - 1 ) );
			var centroid = GlassFracture.Centroid( piece );
			var bounds = GlassFracture.Bounds( piece );
			var offset = new Vector2( rng.Range( -0.2f, 0.2f ) * bounds.Size.x, rng.Range( -0.2f, 0.2f ) * bounds.Size.y );
			var spokes = Math.Clamp( 3 + (int)(area / 300f), 3, 7 );
			GlassFracture.Spokes( piece, centroid + offset, ref rng, spokes, parts );

			foreach ( var part in parts )
				Spawn( pane, part, velocity + Vector3.Random * 25f, spin, depth + 1 );

			return;
		}

		SpawnOne( pane, piece, velocity, spin );
	}

	static void SpawnOne( GlassPane pane, Vector2[] piece, Vector3 velocity, float spin )
	{
		if ( GlassFracture.Area( piece ) < MinArea )
			return;

		// over the cap: retire the oldest first
		while ( _live.Count >= MaxShards && _live.First is { } oldest )
		{
			_live.RemoveFirst();
			if ( oldest.Value.IsValid() )
				oldest.Value.GameObject.Destroy();
		}

		var centroid = GlassFracture.Centroid( piece );
		var bounds = GlassFracture.Bounds( piece );
		var half = pane.HalfThickness;

		_vertices.Clear();
		_indices.Clear();
		GlassPane.AddSlab( piece, half, centroid, _vertices, _indices, null, null, 128f, Vector2.Zero );
		if ( _vertices.Count == 0 )
			return;

		var mins = _vertices[0].Position;
		var maxs = _vertices[0].Position;
		foreach ( var v in _vertices )
		{
			mins = mins.ComponentMin( v.Position );
			maxs = maxs.ComponentMax( v.Position );
		}

		var mesh = new Mesh( pane.GlassMaterial );
		mesh.CreateVertexBuffer( _vertices.Count, _vertices );
		mesh.CreateIndexBuffer( _indices.Count, _indices );
		mesh.Bounds = new BBox( mins - 0.5f, maxs + 0.5f );
		var model = Model.Builder.AddMesh( mesh ).Create();

		var transform = pane.PieceTransform( centroid );
		var go = pane.Scene.CreateObject();
		go.Name = "glass shard";
		go.NetworkMode = NetworkMode.Never;
		go.Tags.Add( "debris" );

		// Shards collide with the world only (Sandbox's nocollide_props, as WorldReact's loose signs), and cars'
		// wheels skip debris. A car through a window pushed every shard of it ahead of it (up to 24 of up to 20 kg)
		// and its wheels met the ones falling: it lost about a fifth of its speed in a burst of impacts, each one
		// crash damage and a crash sound (2026-12-10).
		go.Tags.Add( "nocollide_props" );
		go.WorldTransform = transform;

		var renderer = go.Components.Create<ModelRenderer>();
		renderer.Model = model;
		renderer.RenderType = ModelRenderer.ShadowRenderType.Off;

		var size = bounds.Size;
		var collider = go.Components.Create<BoxCollider>();
		collider.Center = new Vector3( 0f, bounds.Center.x - centroid.x, bounds.Center.y - centroid.y );
		collider.Scale = new Vector3( MathF.Max( half * 2f, 1f ), MathF.Max( size.x * 0.8f, 0.6f ), MathF.Max( size.y * 0.8f, 0.6f ) );
		collider.Surface = Surface.FindByName( "glass" );

		var body = go.Components.Create<Rigidbody>();

		// our own rate-limited tinkles instead of the engine's per-body impact sounds; shards hurt nobody
		body.RigidbodyFlags |= RigidbodyFlags.DisableCollisionSounds;
		body.EnableImpactDamage = false;
		body.MassOverride = Math.Clamp( GlassFracture.Area( piece ) * half * 2f * 0.04f, 0.1f, 20f );
		body.Velocity = velocity;
		body.AngularVelocity = Vector3.Random * (6f * spin);

		var shard = go.Components.Create<GlassShard>();
		shard.Lifetime = Game.Random.Float( 3.5f, 6f );
		shard.Track();
	}
}

/// <summary>One falling piece of glass: tinkles when it lands, shrinks away at the end of its life.</summary>
public sealed class GlassShard : Component, Component.ICollisionListener
{
	const float FadeSeconds = 0.6f;

	static string TinkleSound => "sounds/footsteps/footstep-glass.sound";

	public float Lifetime { get; set; } = 4f;

	LinkedListNode<GlassShard> _node;
	RealTimeSince _alive;
	Vector3 _scale = Vector3.One;
	int _bounces;

	/// <summary>Counts this shard against the cap from the moment it exists, not from its first frame.</summary>
	internal void Track()
	{
		if ( _node is null )
			GlassShards.Register( this, out _node );
	}

	protected override void OnStart()
	{
		_alive = 0;
		_scale = WorldScale;
		Track();
	}

	protected override void OnDestroy()
	{
		if ( _node is not null )
			GlassShards.Unregister( _node );
	}

	protected override void OnUpdate()
	{
		float alive = _alive;
		if ( alive < Lifetime - FadeSeconds )
			return;

		if ( alive >= Lifetime )
		{
			GameObject.Destroy();
			return;
		}

		var t = (Lifetime - alive) / FadeSeconds;
		WorldScale = _scale * MathF.Max( t, 0.05f );
	}

	void Component.ICollisionListener.OnCollisionStart( Collision collision )
	{
		if ( _bounces++ > 2 )
			return;

		var speed = MathF.Abs( collision.Contact.NormalSpeed );
		if ( speed < 40f || !GlassShards.TryTinkle() )
			return;

		var sound = Sound.Play( TinkleSound, collision.Contact.Point );
		if ( sound.IsValid() )
		{
			sound.Volume = Math.Clamp( speed / 300f, 0.15f, 0.6f );
			sound.Pitch = Game.Random.Float( 1.3f, 2.1f );
		}
	}
}
