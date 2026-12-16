/// <summary>
/// bongo.game gang turf, every client: a faint war-drum loop for gang members standing in a zone while its capture bar
/// runs. 2026-12-14: "I'm wanting a little bit more interactivity ... whenever you're doing the capture as a
/// gangster ... almost like a drum beat, just a faint drum beat, like while it's happening."
///
/// Local and 2D (the .sound is a UI sound), nobody else hears this client's drums. It fades in when the bar starts
/// (or the player walks in) and out when the bar stops or they leave; a little faster (higher pitch) when the zone is
/// contested or the bar is nearly full. Synthesised by <c>tools/audio/make_turf_sounds.py</c>.
/// </summary>
public sealed partial class GangSystem
{
	public const string TurfDrumsSound = "bongo/sounds/turf_drums.sound";

	[ConVar( "bongo.turf_drums", ConVarFlags.Saved, Help = "Turf capture drums: their volume, 0 to 1 (0 = off). Gang members hear them in a zone while its capture bar runs." )]
	public static float DrumsVolume { get; set; } = 0.35f;

	/// <summary>Seconds to fade in and out.</summary>
	const float DrumsFadeIn = 1.5f;
	const float DrumsFadeOut = 2f;
	/// <summary>Pitch (and so tempo): contested, and with the bar past <see cref="DrumsLateProgress"/>.</summary>
	const float DrumsContestedPitch = 1.12f;
	const float DrumsLatePitch = 1.06f;
	const float DrumsLateProgress = 0.75f;
	/// <summary>How quickly the pitch moves to a new tempo (per second, exponential).</summary>
	const float DrumsPitchRate = 2f;
	/// <summary>When the sound isn't in the game yet, how often to look again (seconds).</summary>
	const float DrumsRetrySeconds = 5f;

	SoundHandle _drums;
	float _drumsLevel;
	float _drumsPitch = 1f;
	RealTimeSince _sinceDrumsMissing = 999f;

	bool _drumsWanted;
	float _drumsTargetPitch = 1f;

	/// <summary>4 times a second, with the flags: whether this client should hear the drums, and how fast.</summary>
	void UpdateDrumsWanted()
	{
		_drumsWanted = false;
		_drumsTargetPitch = 1f;
		if ( DrumsVolume <= 0f || _viewerGang == Gang.None || !_viewer.IsValid() ) return;

		var zone = ZoneAt( _viewer.WorldPosition );
		if ( zone is null || !zone.UnderAttack ) return;

		_drumsWanted = true;
		_drumsTargetPitch = zone.Contested ? DrumsContestedPitch : zone.Progress >= DrumsLateProgress ? DrumsLatePitch : 1f;
	}

	/// <summary>Every frame, from <see cref="AnimateFlags"/>: the fades.</summary>
	void UpdateDrums()
	{
		var want = _drumsWanted && DrumsVolume > 0f;
		var pitch = _drumsTargetPitch;

		var dt = Time.Delta;
		_drumsLevel = want
			? MathF.Min( 1f, _drumsLevel + dt / DrumsFadeIn )
			: MathF.Max( 0f, _drumsLevel - dt / DrumsFadeOut );
		_drumsPitch = MathX.Lerp( _drumsPitch, pitch, 1f - MathF.Exp( -DrumsPitchRate * dt ) );

		if ( _drumsLevel <= 0f )
		{
			StopDrums();
			return;
		}

		if ( _drums is null || !_drums.IsValid() || _drums.IsStopped )
		{
			// a new start only while wanted (fading out, a loop that ended stays ended)
			if ( !want || _sinceDrumsMissing < DrumsRetrySeconds ) return;
			if ( BongoSounds.Get( TurfDrumsSound ) is not { } sound )
			{
				_sinceDrumsMissing = 0;
				return;
			}
			_drums = Sound.Play( sound, _viewer.IsValid() ? _viewer.WorldPosition : Vector3.Zero );
			if ( _drums is null ) return;
		}

		_drums.Volume = Math.Clamp( DrumsVolume, 0f, 1f ) * _drumsLevel;
		_drums.Pitch = _drumsPitch;
	}

	void StopDrums()
	{
		if ( _drums is not null && _drums.IsValid() && !_drums.IsStopped ) _drums.Stop( 0.2f );
		_drums = null;
		_drumsLevel = 0f;
	}
}
