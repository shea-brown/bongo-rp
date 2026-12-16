using Bongo.RP.UI;
using Sandbox.UI;

/// <summary>
/// bongo.game: the Medic's medkit (docs/jobs-medic-downed.md, "Built: medkit"). 2026-12-13 play-through: "they
/// should also have some kind of like health pack, like first aid kit, medic kit type thing, to where they can heal
/// people by like clicking on them".
///
/// A medic holds attack with the medkit (<see cref="MedkitWeapon"/>) on a hurt, living player in reach: +<see cref="HealAmount"/>
/// HP every <see cref="HealInterval"/> s up to their max health. Alt-attack patches the medic up instead, slower
/// (<see cref="SelfAmount"/> every <see cref="SelfInterval"/> s). After a heal that reaches full health the medkit rests
/// for <see cref="Cooldown"/> s. On a downed player the medkit's attack starts the ordinary revive hold
/// (<see cref="DownedClient"/>), so nothing here touches downed players.
///
/// Pay: <see cref="PayPerHp"/> per HP healed on someone else, paid when the heal ends, from the city treasury while it
/// has money, else made from nothing like a salary (<see cref="PayNeedsTreasury"/> turns that off). Each patient is
/// worth at most <see cref="PayHpCap"/> paid HP per <see cref="PayWindow"/> s, whichever medics heal them, and other
/// medics are worth nothing unless <see cref="PayForMedics"/>, so two medics can't farm each other.
///
/// Host: every rule, the healing ticks and the pay. Every peer: the bandage sound and chime (<see cref="RpcHealFx"/>).
/// Every client: the HUD (<see cref="MedkitHud"/>: the medic's readout and the patient's green screen edge). The owner's
/// input is <see cref="MedkitWeapon"/>; it repeats its request every half second while held (a keepalive) and the host
/// ends a heal that stops hearing it.
/// </summary>
public sealed class MedkitSystem : GameObjectSystem<MedkitSystem>, ISceneStartup
{
	public const string ZipSound = "bongo/sounds/medkit_bandage.sound";
	public const string ChimeSound = "bongo/sounds/medkit_chime.sound";

	// ---- settings ----

	[Title( "Medkit: HP Per Tick" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 160 ), Range( 1, 50 ), Step( 1 )]
	[ConVar( "bongo.rp.medkit.heal_amount", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "HP the medic's medkit gives another player each tick." )]
	public static float HealAmount { get; set; } = 5f;

	[Title( "Medkit: Seconds Per Tick" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 161 ), Range( 0.05f, 3 ), Step( 0.05f )]
	[ConVar( "bongo.rp.medkit.heal_interval", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds between the medkit's heal ticks on another player." )]
	public static float HealInterval { get; set; } = 0.3f;

	[Title( "Medkit: Self HP Per Tick" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 162 ), Range( 0, 50 ), Step( 1 )]
	[ConVar( "bongo.rp.medkit.self_amount", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "HP the medkit gives the medic each tick when they patch themselves up (alt-attack). 0: no self-heal." )]
	public static float SelfAmount { get; set; } = 5f;

	[Title( "Medkit: Self Seconds Per Tick" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 163 ), Range( 0.05f, 5 ), Step( 0.05f )]
	[ConVar( "bongo.rp.medkit.self_interval", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds between ticks when a medic patches themselves up (slower than healing others)." )]
	public static float SelfInterval { get; set; } = 0.8f;

	[Title( "Medkit: Reach" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 164 ), Range( 50, 300 ), Step( 10 )]
	[ConVar( "bongo.rp.medkit.reach", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "How far the medkit reaches from the medic's eyes." )]
	public static float Reach { get; set; } = 110f;

	[Title( "Medkit: Cooldown After Full Heal" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 165 ), Range( 0, 60 ), Step( 0.5f )]
	[ConVar( "bongo.rp.medkit.cooldown", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds the medkit rests after a heal that brought someone (or the medic) to full health." )]
	public static float Cooldown { get; set; } = 4f;

	[Title( "Medkit: Pay Per HP" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 166 ), Range( 0, 20 ), Step( 0.25f )]
	[ConVar( "bongo.rp.medkit.pay_per_hp", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Money a medic earns per HP healed on another player. 0: no pay, salary only." )]
	public static float PayPerHp { get; set; } = 1f;

	[Title( "Medkit: Paid HP Per Patient" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 167 ), Range( 0, 500 ), Step( 5 )]
	[ConVar( "bongo.rp.medkit.pay_hp_cap", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Most HP one patient is paid for within the pay window, whichever medics heal them." )]
	public static float PayHpCap { get; set; } = 60f;

	[Title( "Medkit: Patient Pay Window" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 168 ), Range( 0, 3600 ), Step( 10 )]
	[ConVar( "bongo.rp.medkit.pay_window", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds from a patient's first paid heal until they're worth paying for again in full (the per-patient cooldown)." )]
	public static float PayWindow { get; set; } = 300f;

	[Title( "Medkit: Pay For Healing Medics" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 169 )]
	[ConVar( "bongo.rp.medkit.pay_medics", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Healing another medic pays too. Off: medics healing each other earn nothing (no farming)." )]
	public static bool PayForMedics { get; set; } = false;

	[Title( "Medkit: Pay Only From The Treasury" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 170 )]
	[ConVar( "bongo.rp.medkit.pay_needs_treasury", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "On: heal pay comes only from the city treasury, and an empty treasury pays nothing. Off: what the treasury can't cover is paid anyway, like a salary." )]
	public static bool PayNeedsTreasury { get; set; } = false;

	[Title( "Medkit: Bandage Sound Every" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 171 ), Range( 0.3f, 10 ), Step( 0.1f )]
	[ConVar( "bongo.rp.medkit.sound_interval", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds between bandage sounds while a heal goes on (one plays when it starts; a chime at full health)." )]
	public static float SoundInterval { get; set; } = 1.6f;

	[Title( "Medkit: Green Flash" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 172 ), Range( 0, 1 ), Step( 0.05f )]
	[ConVar( "bongo.rp.medkit.flash", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "How strongly the patient's screen edge glows green on each heal tick. 0: no glow." )]
	public static float FlashStrength { get; set; } = 0.45f;

	/// <summary>Host slack over the client's reach (lag, body size), as the search tool has.</summary>
	const float HostSlack = 100f;

	/// <summary>Host: a heal ends when the medic's client hasn't repeated its request for this long.</summary>
	const float KeepAliveSeconds = 1.2f;

	// ---- host state ----

	sealed class Heal
	{
		public Player Target;
		public bool Self;
		public RealTimeSince SinceTick;
		public RealTimeSince SinceHeard;
		public RealTimeSince SinceSound;
		public float Healed;
	}

	sealed class PatientPay
	{
		public RealTimeSince Since;
		public float PaidHp;
	}

	readonly Dictionary<Player, Heal> _heals = new();

	/// <summary>Host: paid HP per patient (PlayerData id) in their current pay window.</summary>
	readonly Dictionary<Guid, PatientPay> _patients = new();

	public MedkitSystem( Scene scene ) : base( scene )
	{
		Listen( Stage.StartUpdate, 14, Tick, "MedkitSystem.Tick" );
	}

	void ISceneStartup.OnClientInitialize()
	{
		if ( Application.IsDedicatedServer || Scene.IsEditor ) return;

		var ui = Scene.CreateObject();
		ui.Name = "Bongo Medkit UI";
		ui.NetworkMode = NetworkMode.Never;
		ui.Components.Create<ScreenPanel>();
		ui.Components.Create<MedkitHud>();
	}

	// ---- rules, every peer ----

	/// <summary>Whether <paramref name="player"/> holds a medkit right now.</summary>
	public static bool HoldsMedkit( Player player ) =>
		player.IsValid() && player.GetComponent<PlayerInventory>()?.ActiveWeapon is MedkitWeapon;

	/// <summary>Someone the medkit can heal: alive, up (downed players get the revive) and below max health.</summary>
	public static bool NeedsHealing( Player player ) =>
		player.IsValid() && player.Health > 0f && !player.IsDowned && player.Health < player.MaxHealth - 0.01f;

	/// <summary>Seconds until <paramref name="medic"/>'s medkit is ready again, 0 when it is.</summary>
	public static float CooldownLeft( Player medic ) => medic.IsValid() ? MathF.Max( 0f, medic.MedkitReadyAt - Time.Now ) : 0f;

	static string NameOf( Player player ) => player.PlayerData?.DisplayName ?? player.RpName;

	static void Tell( Player player, string icon, Color color, string text, float seconds = 4f )
	{
		if ( player.IsValid() && player.Network.Owner is { } to )
			Notices.SendNotice( to, icon, color, text, seconds );
	}

	// ---- host: requests from the medkit ----

	string Blocker( Player medic, Player target, bool self )
	{
		if ( !medic.IsValid() || medic.Health <= 0f || medic.IsDowned ) return "You need to be up for that.";
		if ( !DownedSystem.IsMedic( medic.PlayerData ) ) return "Only medics know how to use the medkit (/medic).";
		if ( !HoldsMedkit( medic ) ) return "Take out your medkit.";
		if ( self && SelfAmount <= 0f ) return "The medkit can't be used on yourself here.";
		if ( !target.IsValid() || target.Health <= 0f ) return "Nobody to heal.";
		if ( target.IsDowned ) return "They're down: hold E (or attack) to revive them.";
		if ( !self && medic.WorldPosition.Distance( target.WorldPosition ) > Reach + HostSlack ) return "Get closer.";
		return null;
	}

	/// <summary>
	/// Host, from the medkit (repeated every half second while held): heal <paramref name="target"/>, or the medic
	/// themselves when <paramref name="self"/>. Starts a heal, or keeps the current one alive.
	/// </summary>
	internal void Request( Player medic, Player target, bool self )
	{
		if ( !Networking.IsHost || !medic.IsValid() ) return;
		if ( self ) target = medic;

		if ( _heals.TryGetValue( medic, out var current ) )
		{
			if ( current.Target == target && current.Self == self )
			{
				current.SinceHeard = 0;
				return;
			}

			End( medic, current, false );
		}

		var blocker = Blocker( medic, target, self );
		if ( blocker is not null )
		{
			Tell( medic, "block", Color.Orange, blocker, 3f );
			return;
		}

		// the client waits these out too; the host just says nothing
		if ( CooldownLeft( medic ) > 0f || !NeedsHealing( target ) )
			return;

		_heals[medic] = new Heal { Target = target, Self = self, SinceTick = 0, SinceHeard = 0, SinceSound = 0 };
		RpcHealFx( target.GameObject, false );
	}

	/// <summary>Host, from the medkit: let go.</summary>
	internal void Stop( Player medic )
	{
		if ( Networking.IsHost && medic.IsValid() && _heals.TryGetValue( medic, out var heal ) )
			End( medic, heal, false );
	}

	// ---- host: the healing ----

	void Tick()
	{
		if ( !Networking.IsHost || _heals.Count == 0 ) return;

		foreach ( var (medic, heal) in _heals.ToList() )
		{
			var target = heal.Target;
			if ( heal.SinceHeard > KeepAliveSeconds || Blocker( medic, target, heal.Self ) is not null )
			{
				End( medic, heal, false );
				continue;
			}

			if ( !NeedsHealing( target ) )
			{
				End( medic, heal, true );
				continue;
			}

			var interval = MathF.Max( 0.05f, heal.Self ? SelfInterval : HealInterval );
			if ( heal.SinceTick < interval ) continue;
			heal.SinceTick = 0;

			var amount = MathF.Min( MathF.Max( 0f, heal.Self ? SelfAmount : HealAmount ), target.MaxHealth - target.Health );
			if ( amount <= 0f )
			{
				End( medic, heal, true );
				continue;
			}

			target.Health = MathF.Min( target.MaxHealth, target.Health + amount );
			heal.Healed += amount;
			FlashFor( target );

			if ( !NeedsHealing( target ) )
			{
				End( medic, heal, true );
				continue;
			}

			if ( heal.SinceSound >= SoundInterval )
			{
				heal.SinceSound = 0;
				RpcHealFx( target.GameObject, false );
			}
		}
	}

	/// <summary>Host: a heal is over. <paramref name="full"/>: it brought them to full health (chime, cooldown).</summary>
	void End( Player medic, Heal heal, bool full )
	{
		_heals.Remove( medic );

		var target = heal.Target;
		if ( full && target.IsValid() )
		{
			RpcHealFx( target.GameObject, true );
			if ( medic.IsValid() ) medic.MedkitReadyAt = Time.Now + MathF.Max( 0f, Cooldown );
		}

		var healed = (int)MathF.Round( heal.Healed );
		if ( healed <= 0 || !medic.IsValid() ) return;

		if ( heal.Self || !target.IsValid() || target == medic )
		{
			Tell( medic, "healing", Color.Green, $"Patched yourself up: +{healed} HP.", 3f );
			Log.Info( $"[Medkit] {medic.RpName} healed themselves +{healed} HP." );
			return;
		}

		var medicName = NameOf( medic );
		var patientName = NameOf( target );
		Tell( target, "healing", Color.Green, $"Patched up by {medicName} (+{healed} HP).", 4f );

		var (pay, note) = Pay( medic, target, heal.Healed );
		var line = $"Patched up {patientName}: +{healed} HP";
		if ( pay > 0 ) line += $", +{MoneyFormatter.Format( pay )}";
		if ( !string.IsNullOrEmpty( note ) ) line += $" ({note})";
		Tell( medic, "healing", Color.Green, line + ".", 4f );

		Log.Info( $"[Medkit] {medic.RpName} healed {target.RpName} +{healed} HP, paid {pay}{(string.IsNullOrEmpty( note ) ? "" : $" ({note})")}." );
	}

	// ---- host: pay ----

	/// <summary>Host: pays the medic for <paramref name="healed"/> HP on <paramref name="patient"/>. Returns the pay and why it was less.</summary>
	(int Pay, string Note) Pay( Player medic, Player patient, float healed )
	{
		var medicData = medic.PlayerData;
		var patientData = patient.PlayerData;
		if ( PayPerHp <= 0f || !medicData.IsValid() || !patientData.IsValid() || healed <= 0f )
			return (0, null);

		if ( !PayForMedics && DownedSystem.IsMedic( patientData ) )
			return (0, "no pay for healing a medic");

		// the window starts at a patient's first paid heal
		var key = patientData.GameObject.Id;
		if ( _patients.TryGetValue( key, out var record ) && record.Since > PayWindow )
		{
			_patients.Remove( key );
			record = null;
		}

		var paidHp = MathF.Min( healed, MathF.Max( 0f, PayHpCap - (record?.PaidHp ?? 0f) ) );
		if ( paidHp <= 0f )
			return (0, record is null ? null : $"no pay: they were patched up recently, again in {JobManager.FormatCooldown( PayWindow - record.Since )}");

		var owed = (int)MathF.Floor( paidHp * PayPerHp );
		if ( owed <= 0 )
			return (0, null);

		var fromCity = CitySystem.Current?.TakeFromTreasury( owed ) ?? 0;
		var pay = PayNeedsTreasury ? fromCity : owed;
		if ( pay <= 0 )
			return (0, "the city treasury is empty");

		// only what was actually paid counts against the patient's cap
		if ( record is null )
		{
			record = new PatientPay { Since = 0, PaidHp = 0f };
			_patients[key] = record;
		}

		record.PaidHp += pay / PayPerHp;
		medicData.GiveMoney( pay );

		string note = null;
		if ( paidHp < healed ) note = "part unpaid: they were patched up recently";
		else if ( PayNeedsTreasury && pay < owed ) note = "the treasury ran short";
		return (pay, note);
	}

	// ---- host: admin test (/medtest) ----

	/// <summary>Host, /medtest status: what the pay rules say about <paramref name="patient"/> right now.</summary>
	internal string DescribePatient( PlayerData patient )
	{
		if ( !patient.IsValid() ) return "nobody";
		if ( !_patients.TryGetValue( patient.GameObject.Id, out var record ) || record.Since > PayWindow )
			return $"{patient.DisplayName}: worth {PayHpCap:0} paid HP";

		var left = MathF.Max( 0f, PayHpCap - record.PaidHp );
		return $"{patient.DisplayName}: {left:0} of {PayHpCap:0} paid HP left, window resets in {JobManager.FormatCooldown( PayWindow - record.Since )}";
	}

	/// <summary>Host, /medtest reset: forget the pay windows and <paramref name="medic"/>'s cooldown.</summary>
	internal void ResetForTesting( Player medic )
	{
		_patients.Clear();
		if ( medic.IsValid() ) medic.MedkitReadyAt = 0f;
	}

	// ---- every peer: effects ----

	/// <summary>Host: the patient's screen edge glows green (their machine only).</summary>
	static void FlashFor( Player patient )
	{
		if ( FlashStrength <= 0f || patient.Network.Owner is not { } to ) return;
		using ( Rpc.FilterInclude( to ) )
			RpcFlash( FlashStrength );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void RpcFlash( float strength )
	{
		if ( !Application.IsDedicatedServer )
			MedkitHud.Flash( strength );
	}

	/// <summary>Every peer: the bandage sound on <paramref name="patient"/>, or the chime when <paramref name="done"/>.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void RpcHealFx( GameObject patient, bool done )
	{
		if ( Application.IsDedicatedServer || !patient.IsValid() ) return;

		var handle = Sound.Play( done ? ChimeSound : ZipSound, patient.WorldPosition + Vector3.Up * 40f );
		if ( !handle.IsValid() ) return;
		handle.Parent = patient;
		handle.FollowParent = true;
	}
}
