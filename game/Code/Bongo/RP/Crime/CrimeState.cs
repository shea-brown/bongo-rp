using Sandbox;

/// <summary>
/// bongo.game: host-owned, networked crime state for every peer and late joiners (the <see cref="WorldReactState"/>
/// pattern): which registers are being robbed right now (and how far along), when each one can be robbed again,
/// and which stores are closed after a robbery. A register's key is its rounded map position
/// (<see cref="CrimeSystem.RegisterKey"/>), built the same way on every peer.
/// Times are the host's <see cref="Time.Now"/>, the clock the wanted banner uses too. Since 2026-12-14 also which
/// shop clerks have been shot dead (<see cref="DeadClerks"/>).
/// </summary>
public sealed class CrimeState : Component
{
	/// <summary>
	/// Register key to "robber connection id|progress 0-1|seconds left at the current pace|flags". Since the
	/// robbery rework (2026-12-14) the pace changes (a robber threatening the clerk, shooting near him, or not), so
	/// the host sends the progress itself rather than an end time. Flags, one letter each: a = the alarm is ringing,
	/// g = held up at gunpoint (else the hold-use register flow), t = the clerk is being threatened right now,
	/// h = the clerk is hurrying (a shot near him), s = stalled (nobody's threatening him).
	/// </summary>
	[Sync( SyncFlags.FromHost )] public NetDictionary<string, string> Robberies { get; set; } = new();

	/// <summary>Register key to the time it can be robbed again. Past times are left in and read as ready.</summary>
	[Sync( SyncFlags.FromHost )] public NetDictionary<string, float> ReadyAt { get; set; } = new();

	/// <summary>
	/// Robbed register's key to the time its store opens again (2026-12-13: closed 5-10 minutes after a
	/// robbery). The store is the register's door area, or the ground near it (<see cref="CrimeSystem.IsClosedAt"/>).
	/// </summary>
	[Sync( SyncFlags.FromHost )] public NetDictionary<string, float> ClosedUntil { get; set; } = new();

	/// <summary>
	/// Shot shop clerks (Crime/CrimeSystem.Clerk.cs, 2026-12-14): the clerk's key (<see cref="CrimeSystem.ClerkKey"/>)
	/// to "time he died|time he's back|push x,y,z", the push being the ragdoll's throw from the killing shot. Every
	/// peer ragdolls its own copy of him from this; he stands up again (and the entry goes) when he's back.
	/// </summary>
	[Sync( SyncFlags.FromHost )] public NetDictionary<string, string> DeadClerks { get; set; } = new();

	public static CrimeState Current => Game.ActiveScene?.Get<CrimeState>();

	public sealed record DeadClerk( string Key, float DiedAt, float BackAt, Vector3 Push );

	public sealed record Robbery( string Key, Guid Robber, float Progress, float SecondsLeft, string Flags )
	{
		public bool Alarm => Flags.Contains( 'a' );
		public bool Gunpoint => Flags.Contains( 'g' );
		public bool Threatened => Flags.Contains( 't' );
		public bool Hurried => Flags.Contains( 'h' );
		public bool Stalled => Flags.Contains( 's' );
	}

	public static CrimeState Create( Scene scene )
	{
		var go = scene.CreateObject();
		go.Name = "Crime state";
		var state = go.Components.Create<CrimeState>();
		go.NetworkSpawn( null );
		go.Network.SetOwnerTransfer( OwnerTransfer.Fixed );
		return state;
	}

	public Robbery GetRobbery( string key )
	{
		if ( key is null || !Robberies.TryGetValue( key, out var text ) || string.IsNullOrEmpty( text ) )
			return null;

		var parts = text.Split( '|' );
		if ( parts.Length != 4 || !Guid.TryParse( parts[0], out var robber )
			|| !float.TryParse( parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var progress )
			|| !float.TryParse( parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var left ) )
			return null;

		return new Robbery( key, robber, Math.Clamp( progress, 0f, 1f ), MathF.Max( 0f, left ), parts[3] ?? "" );
	}

	/// <summary>The dead clerk with this key, or null when he's alive (or his time is up).</summary>
	public DeadClerk GetDeadClerk( string key )
	{
		if ( key is null || !DeadClerks.TryGetValue( key, out var text ) || string.IsNullOrEmpty( text ) )
			return null;

		var ci = System.Globalization.CultureInfo.InvariantCulture;
		var style = System.Globalization.NumberStyles.Float;
		var parts = text.Split( '|' );
		if ( parts.Length != 3 || !float.TryParse( parts[0], style, ci, out var died ) || !float.TryParse( parts[1], style, ci, out var back ) )
			return null;

		if ( back <= Time.Now ) return null;

		var push = Vector3.Zero;
		var axes = parts[2].Split( ',' );
		if ( axes.Length == 3 && float.TryParse( axes[0], style, ci, out var x ) && float.TryParse( axes[1], style, ci, out var y ) && float.TryParse( axes[2], style, ci, out var z ) )
			push = new Vector3( x, y, z );

		return new DeadClerk( key, died, back, push );
	}

	public IEnumerable<Robbery> AllRobberies()
	{
		foreach ( var key in Robberies.Keys.ToList() )
			if ( GetRobbery( key ) is { } robbery )
				yield return robbery;
	}

	/// <summary>Seconds until this register can be robbed again, 0 when it can.</summary>
	public float CooldownLeft( string key ) => key is not null && ReadyAt.TryGetValue( key, out var at ) ? MathF.Max( 0f, at - Time.Now ) : 0f;

	/// <summary>Seconds until the store robbed at this register opens again, 0 when it's open.</summary>
	public float ClosedLeft( string key ) => key is not null && ClosedUntil.TryGetValue( key, out var at ) ? MathF.Max( 0f, at - Time.Now ) : 0f;

	// ---- host ----

	internal void SetRobbery( string key, Guid robber, float progress, float secondsLeft, string flags )
	{
		if ( !Networking.IsHost || key is null ) return;

		var ci = System.Globalization.CultureInfo.InvariantCulture;
		var text = $"{robber}|{progress.ToString( "0.###", ci )}|{secondsLeft.ToString( "0.#", ci )}|{flags}";
		if ( Robberies.TryGetValue( key, out var old ) && old == text ) return;
		Robberies[key] = text;
	}

	internal void ClearRobbery( string key )
	{
		if ( Networking.IsHost && key is not null )
			Robberies.Remove( key );
	}

	internal void SetReadyAt( string key, float at )
	{
		if ( !Networking.IsHost || key is null ) return;

		if ( at <= Time.Now )
			ReadyAt.Remove( key );
		else
			ReadyAt[key] = at;
	}

	internal void SetClosedUntil( string key, float at )
	{
		if ( !Networking.IsHost || key is null ) return;

		if ( at <= Time.Now )
			ClosedUntil.Remove( key );
		else
			ClosedUntil[key] = at;
	}

	internal void SetDeadClerk( string key, float diedAt, float backAt, Vector3 push )
	{
		if ( !Networking.IsHost || key is null ) return;

		var ci = System.Globalization.CultureInfo.InvariantCulture;
		DeadClerks[key] = $"{diedAt.ToString( "0.##", ci )}|{backAt.ToString( "0.##", ci )}|{push.x.ToString( "0.#", ci )},{push.y.ToString( "0.#", ci )},{push.z.ToString( "0.#", ci )}";
	}

	internal void ClearDeadClerk( string key )
	{
		if ( Networking.IsHost && key is not null )
			DeadClerks.Remove( key );
	}

	internal void ClearDeadClerks()
	{
		if ( Networking.IsHost )
			DeadClerks.Clear();
	}

	internal void ClearCooldowns()
	{
		if ( Networking.IsHost )
			ReadyAt.Clear();
	}

	internal void ClearClosures()
	{
		if ( Networking.IsHost )
			ClosedUntil.Clear();
	}
}
