/// <summary>
/// Cash on the floor. Dropped with /dropmoney or the roleplay menu, picked up with use. Can't be physgunned
/// away (that would be stealing from a distance). Ported from sousou63/DarkRP (MIT).
/// </summary>
public sealed class MoneyStack : Component, Component.IPressable, IPhysgunEvent
{
	public const string PrefabPath = "bongo/rp/entities/money_stack.prefab";

	List<TextRenderer> _labels = new();

	[Property, Sync( SyncFlags.FromHost ), Change( nameof( OnAmountChanged ) )]
	public int Amount { get; set; } = 100;

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e )
	{
		if ( Amount <= 0 )
			return null;

		return new IPressable.Tooltip( "Pick up", "$", MoneyFormatter.Format( Amount ) );
	}

	bool IPressable.CanPress( IPressable.Event e ) => Amount > 0;

	void IPhysgunEvent.OnPhysgunGrab( IPhysgunEvent.GrabEvent e )
	{
		e.Cancelled = true;
	}

	bool IPressable.Press( IPressable.Event e )
	{
		DoPickup( e.Source.GameObject );
		return true;
	}

	[Rpc.Host]
	void DoPickup( GameObject presserObject )
	{
		if ( GameObject.IsDestroyed || Amount <= 0 || !presserObject.IsValid() )
			return;

		var player = presserObject.Root.GetComponent<Player>();
		if ( !player.IsValid() || !player.PlayerData.IsValid() )
			return;

		player.PlayerData.GiveMoney( Amount );
		PlayPickupEffects();
		GameObject.Destroy();
	}

	[Rpc.Broadcast]
	void PlayPickupEffects()
	{
		if ( Application.IsDedicatedServer )
			return;

		Sound.Play( "sounds/ui/ui.spawn.sound", WorldPosition );
	}

	protected override void OnStart()
	{
		CacheLabels();
		RefreshLabels();
	}

	void CacheLabels()
	{
		_labels = GameObject.GetComponentsInChildren<TextRenderer>( true ).Where( x => x.IsValid() ).ToList();
	}

	void RefreshLabels()
	{
		if ( _labels.Count == 0 )
			CacheLabels();

		var text = $"${MoneyFormatter.FormatCompact( Amount )}";

		foreach ( var label in _labels )
		{
			if ( !label.IsValid() ) continue;

			label.Enabled = Amount > 0;

			var scope = label.TextScope;
			if ( scope.Text == text ) continue;

			scope.Text = text;
			label.TextScope = scope;
		}
	}

	void OnAmountChanged( int oldAmount, int newAmount ) => RefreshLabels();

	/// <summary>Host: throws a stack of <paramref name="amount"/> out in front of <paramref name="owner"/>.</summary>
	public static bool TrySpawn( Player owner, int amount )
	{
		if ( !Networking.IsHost || !owner.IsValid() || amount <= 0 )
			return false;

		var prefab = GameObject.GetPrefab( PrefabPath );
		if ( prefab is null )
		{
			Log.Warning( $"[RP] Prefab not found: {PrefabPath}" );
			return false;
		}

		var eyes = owner.EyeTransform;
		var direction = eyes.Forward.WithZ( 0 ).Normal;
		if ( direction.Length.AlmostEqual( 0.0f ) )
			direction = owner.WorldRotation.Forward.WithZ( 0 ).Normal;

		var position = eyes.Position + direction * 42.0f + Vector3.Down * 24.0f;
		var rotation = Rotation.LookAt( direction == Vector3.Zero ? Vector3.Forward : direction, Vector3.Up );

		var dropped = prefab.Clone( new CloneConfig { Transform = new Transform( position, rotation ), StartEnabled = true } );

		var stack = dropped.GetComponent<MoneyStack>( true );
		if ( !stack.IsValid() )
		{
			dropped.Destroy();
			return false;
		}

		stack.Amount = amount;
		stack.RefreshLabels();
		dropped.NetworkSpawn();
		Ownable.Set( dropped, owner.Network.Owner );

		if ( dropped.GetComponent<Rigidbody>() is { } body )
		{
			body.Velocity = owner.Controller.Velocity + direction * 120.0f + Vector3.Up * 60.0f;
			body.AngularVelocity = Vector3.Random * 4.0f;
		}

		return true;
	}

	/// <summary>
	/// Host: a stack of <paramref name="amount"/> at <paramref name="position"/> with nobody as its owner, e.g. the
	/// cash a player drops when they die (Bank/BankSystem.cs). Anyone can pick it up.
	/// </summary>
	public static bool TrySpawnAt( Vector3 position, int amount )
	{
		if ( !Networking.IsHost || amount <= 0 )
			return false;

		var prefab = GameObject.GetPrefab( PrefabPath );
		if ( prefab is null )
		{
			Log.Warning( $"[RP] Prefab not found: {PrefabPath}" );
			return false;
		}

		var rotation = Rotation.FromYaw( Game.Random.Float( 0f, 360f ) );
		var dropped = prefab.Clone( new CloneConfig { Transform = new Transform( position, rotation ), StartEnabled = true } );

		var stack = dropped.GetComponent<MoneyStack>( true );
		if ( !stack.IsValid() )
		{
			dropped.Destroy();
			return false;
		}

		stack.Amount = amount;
		stack.RefreshLabels();
		dropped.NetworkSpawn();

		if ( dropped.GetComponent<Rigidbody>() is { } body )
		{
			body.Velocity = Vector3.Up * 90.0f + Vector3.Random.WithZ( 0 ) * 40.0f;
			body.AngularVelocity = Vector3.Random * 4.0f;
		}

		return true;
	}
}
