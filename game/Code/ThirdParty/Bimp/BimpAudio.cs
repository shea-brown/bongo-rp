namespace Bimp;

/// <summary>
/// bongo: the audio falloff curve BIMP's <c>MediaPlayer.AudioFalloff</c> defined. MediaPlayer.cs isn't vendored (our
/// <c>MediaTv</c> holds the synced state and <see cref="BimpPlayback"/> plays it), so the backends read it from here.
/// Values unchanged from BIMP (MIT, see LICENSE in this folder).
/// </summary>
public static class BimpAudio
{
	/// <summary> Flatter than the engine's default, which is made for a 15000 unit range. </summary>
	public static readonly Curve Falloff = new( new( 0, 1 ), new( 0.15f, 0.92f ), new( 0.45f, 0.55f ), new( 0.75f, 0.2f ), new( 1, 0 ) );
}
