/// <summary>
/// bongo.game: the local player's side of downed and revive (DownedSystem is the host's). Every frame on the
/// client: holds the camera in third person while down (Sandbox's seated camera then orbits the body), counts the
/// give-up hold (jump, <see cref="DownedSystem.GiveUpHoldSeconds"/>), and finds a downed player in front of us for
/// the revive or book hold on use. The host times the hold itself; the progress here is for the HUD only.
/// DownedHud reads the statics. Also gives our own player the crawl (<see cref="DownedMoveMode"/>) the first time
/// they go down.
/// </summary>
public sealed class DownedClient : GameObjectSystem<DownedClient>
{
	/// <summary>How far from our eyes a downed body can be helped.</summary>
	const float Reach = 130f;

	/// <summary>The downed player we're looking at, or null.</summary>
	public static Player Target { get; private set; }

	/// <summary>What holding use on <see cref="Target"/> does.</summary>
	public static DownedSystem.HoldAction Action { get; private set; }

	/// <summary>0 to 1 while holding use on <see cref="Target"/>.</summary>
	public static float HoldProgress { get; private set; }

	/// <summary>
	/// 0 to 1 while holding jump to give up, for the HUD's bar. It follows the hold while jump is down and eases back
	/// to empty when let go early; the hold itself (<c>_giveUpHeld</c>) starts again from nothing.
	/// </summary>
	public static float GiveUpProgress { get; private set; }

	/// <summary>How fast the give-up bar empties after an early release, per second (a full bar in a third of a second).</summary>
	const float GiveUpEaseBack = 3f;

	Player _player;
	bool? _thirdPersonBefore;

	Player _holdTarget;
	RealTimeSince _holding;
	float _giveUpHeld;
	bool _giveUpSent;

	public DownedClient( Scene scene ) : base( scene )
	{
		if ( scene.IsEditor )
			return;

		Listen( Stage.StartUpdate, 13, Tick, "DownedClient" );
	}

	void Tick()
	{
		if ( Application.IsDedicatedServer )
			return;

		var player = Player.FindLocalPlayer();
		if ( player != _player )
		{
			_player = player;
			_thirdPersonBefore = null;
			_holdTarget = null;
			_giveUpHeld = 0f;
			_giveUpSent = false;
		}

		if ( !player.IsValid() || !player.Controller.IsValid() )
		{
			Target = null;
			HoldProgress = 0f;
			GiveUpProgress = 0f;
			return;
		}

		UpdateCamera( player );
		UpdateCrawl( player );
		UpdateGiveUp( player );
		UpdateHelp( player );
	}

	/// <summary>Third person while down, the way CarThirdPerson does it for cars; the old view back after.</summary>
	void UpdateCamera( Player player )
	{
		if ( player.IsDowned )
		{
			_thirdPersonBefore ??= player.Controller.ThirdPerson;
			player.Controller.ThirdPerson = true;
		}
		else if ( _thirdPersonBefore is { } before )
		{
			player.Controller.ThirdPerson = before;
			_thirdPersonBefore = null;
		}
	}

	/// <summary>
	/// Our own player, down: the crawl move mode, added once to this body on this client (where its movement runs) and
	/// kept; it only scores while down. Not networked: other peers pose our body from the synced IsDowned (DownedPose).
	/// </summary>
	static void UpdateCrawl( Player player )
	{
		if ( !player.IsDowned || player.GetComponent<DownedMoveMode>( true ).IsValid() )
			return;

		var mode = player.GameObject.AddComponent<DownedMoveMode>( false );
		mode.Flags |= ComponentFlags.NotNetworked | ComponentFlags.NotSaved;
		mode.Enabled = true;
	}

	void UpdateGiveUp( Player player )
	{
		var holding = player.IsDowned && player.CanGiveUp && Input.Down( "jump" );
		if ( holding )
		{
			_giveUpHeld += Time.Delta;
			if ( _giveUpHeld >= DownedSystem.GiveUpHoldSeconds && !_giveUpSent )
			{
				_giveUpSent = true;
				player.RequestGiveUp();
			}
		}
		else
		{
			_giveUpHeld = 0f;
			_giveUpSent = false;
		}

		var held = Math.Clamp( _giveUpHeld / DownedSystem.GiveUpHoldSeconds, 0f, 1f );
		GiveUpProgress = holding || !player.IsDowned ? held : MathF.Max( 0f, GiveUpProgress - GiveUpEaseBack * Time.Delta );
	}

	void UpdateHelp( Player player )
	{
		var target = player.IsDowned || player.IsSeated ? null : FindTarget( player );
		Target = target;
		Action = target.IsValid() ? DownedSystem.GetAction( player.PlayerData, target ) : DownedSystem.HoldAction.None;

		var useButton = player.Controller.UseButton;
		var useDown = !string.IsNullOrEmpty( useButton ) && Input.Down( useButton );

		// the medkit's attack on a downed player is the same revive hold as use (MedkitSystem)
		if ( !useDown && Input.Down( "attack1" ) && MedkitSystem.HoldsMedkit( player ) )
			useDown = true;

		var seconds = DownedSystem.SecondsFor( Action );

		if ( target.IsValid() && useDown && seconds > 0f )
		{
			if ( _holdTarget != target )
			{
				if ( _holdTarget.IsValid() )
					player.RequestDownedHoldStop();

				_holdTarget = target;
				_holding = 0;
				player.RequestDownedHold( target.GameObject );
			}

			HoldProgress = Math.Clamp( _holding / seconds, 0f, 1f );
			return;
		}

		// no kit: one press asks the host, which answers with where to get one
		if ( target.IsValid() && Action == DownedSystem.HoldAction.NeedKit && !string.IsNullOrEmpty( useButton ) && Input.Pressed( useButton ) )
			player.RequestDownedHold( target.GameObject );

		if ( _holdTarget is not null )
		{
			player.RequestDownedHoldStop();
			_holdTarget = null;
		}

		HoldProgress = 0f;
	}

	/// <summary>The downed player nearest the middle of the screen, within reach.</summary>
	Player FindTarget( Player player )
	{
		var eyes = player.EyeTransform;
		Player best = null;
		var bestDot = 0.75f;

		foreach ( var other in Scene.GetAll<Player>() )
		{
			if ( !other.IsValid() || other == player || !other.IsDowned )
				continue;

			var to = other.WorldPosition + Vector3.Up * 16f - eyes.Position;
			var distance = to.Length;
			if ( distance > Reach || distance < 1f )
				continue;

			var dot = eyes.Forward.Dot( to / distance );
			if ( dot <= bestDot )
				continue;

			best = other;
			bestDot = dot;
		}

		return best;
	}
}

/// <summary>bongo.game: no crosshair, ammo or hotbar while the local player is down. Created with DownedHud.</summary>
public sealed class DownedHudRules : Component, IHudEvents
{
	void IHudEvents.OnHudVisibility( ref HudElement hidden )
	{
		if ( Player.FindLocalPlayer()?.IsDowned == true )
			hidden |= HudElement.Crosshair | HudElement.Ammo | HudElement.Inventory;
	}
}
