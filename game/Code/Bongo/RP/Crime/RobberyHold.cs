/// <summary>
/// bongo.game: the robber's side of holding use on a register (Crime/CrimeSystem.cs), shared by
/// <see cref="RobbableRegister"/> (a plain register: press and hold robs) and the taco place's
/// <see cref="FoodFixture"/> registers (tap to order, hold to rob, like a door's "press to open, hold to buy").
/// Lives on the presser's own machine; the host times the robbery and checks everything again. One per
/// pressable component.
/// </summary>
public sealed class RobberyHold
{
	/// <summary>How long use must be held before the robbery starts (and, at a register that also sells, before a tap becomes a hold).</summary>
	public const float TapSeconds = 0.6f;

	readonly string _key;
	readonly bool _hasTapAction;

	bool _holding;
	bool _sent;
	RealTimeSince _since;

	public RobberyHold( string key, bool hasTapAction )
	{
		_key = key;
		_hasTapAction = hasTapAction;
	}

	public string Key => _key;

	/// <summary>Whether this player's press is a robbery here (a criminal job, up and about).</summary>
	public static bool CanTryRob( Player player ) =>
		player.IsValid() && !player.IsDowned && player.Health > 0 && CrimeSystem.IsCriminal( player.PlayerData );

	/// <summary>The prompt for a criminal looking at this register, or null for anyone else.</summary>
	public Component.IPressable.Tooltip? GetTooltip( Player player, string title, string tapLine )
	{
		var state = CrimeState.Current;
		var robbery = state?.GetRobbery( _key );

		if ( robbery is not null )
		{
			var mine = player.IsValid() && robbery.Robber == player.Network.Owner?.Id;
			var keep = robbery.Gunpoint ? "keep your gun on the clerk" : "keep holding";
			return mine
				? new Component.IPressable.Tooltip( "Robbing", "payments", $"{ProgressBar( robbery.Progress )} {(int)MathF.Ceiling( robbery.SecondsLeft )} s, {keep}" )
				: new Component.IPressable.Tooltip( "Being robbed", "notifications_active", robbery.Alarm ? "The alarm is ringing" : "A hold-up" );
		}

		if ( !CanTryRob( player ) )
			return null;

		// robbed already: the whole store is shut for a while (Crime/CrimeSystem.Closures.cs)
		var system = CrimeSystem.Current;
		var register = system?.FindRegister( _key );
		var closed = register is not null && !register.IsTaco ? system.ClosedLeftAt( register.Position ) : 0f;
		if ( closed > 0f )
			return new Component.IPressable.Tooltip( "Closed", "money_off", $"Robbed. Opens again in {JobManager.FormatCooldown( closed )}" );

		var cooldown = state?.CooldownLeft( _key ) ?? 0f;
		if ( cooldown > 0f )
			return new Component.IPressable.Tooltip( title, "money_off", $"Emptied. Back in {JobManager.FormatCooldown( cooldown )}" );

		var seconds = (int)MathF.Ceiling( CrimeSystem.RobSeconds );
		var gunpoint = register is not null && system.ClerkFor( register ).IsValid() ? ", or point a gun at the clerk" : "";
		return new Component.IPressable.Tooltip( title, "payments", _hasTapAction ? $"{tapLine}, hold to rob ({seconds} s)" : $"Hold to rob ({seconds} s){gunpoint}" );
	}

	/// <summary>Press: a criminal's hold begins (true); anyone else gets false and the caller does its own press.</summary>
	public bool Press( Player player )
	{
		_holding = false;
		_sent = false;

		if ( !CanTryRob( player ) )
			return false;

		// already holding this register up at gunpoint: use does nothing (letting go would otherwise read as a stop)
		if ( CrimeState.Current?.GetRobbery( _key ) is { Gunpoint: true } robbery && robbery.Robber == player.Network.Owner?.Id )
			return false;

		// the robbery (alarm, wanted) starts only after a short hold, so a stray tap doesn't set it off
		_holding = true;
		_since = 0;
		return true;
	}

	/// <summary>Still holding: once past the tap time, ask the host to start. False when this press isn't a robbery hold.</summary>
	public bool Pressing( Player player )
	{
		if ( _holding && !_sent && _since >= TapSeconds )
			Send( player );

		return _holding;
	}

	/// <summary>Let go. Returns true when it was a tap (the caller does its tap action, like opening the shop).</summary>
	public bool Release( Player player )
	{
		var tap = _holding && !_sent;

		if ( _sent && player.IsValid() )
			player.RequestRobStop();

		_holding = false;
		_sent = false;
		return tap && _hasTapAction;
	}

	void Send( Player player )
	{
		_sent = true;
		if ( player.IsValid() )
			player.RequestRobStart( _key );
	}

	internal static string ProgressBar( float progress )
	{
		const int segments = 10;
		var filled = (int)MathF.Round( Math.Clamp( progress, 0f, 1f ) * segments );
		return $"[{new string( '#', filled )}{new string( '-', segments - filled )}]";
	}
}
