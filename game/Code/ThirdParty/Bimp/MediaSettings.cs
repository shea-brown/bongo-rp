namespace Bimp;

/// <summary>
/// Console variables for the media player (bimp).
/// </summary>
public static class MediaSettings
{
	// bongo: removed the convars only BIMP's MediaPlayer component and UI read (bimp_volume, bimp_spatial, bimp_mute,
	// bimp_ui_scale, bimp_quality, bimp_audio_lang, bimp_subs, bimp_sub_lang, bimp_debug): neither is vendored, and
	// bongo.game has its own (bongo.media.volume, bongo.media.tv_quality; docs/media-radios-tvs.md, "Built: TVs").
	/// <summary> Smallest and tallest video height anything is asked for (8K). </summary>
	public const int MinSupportedHeight = 144;
	public const int MaxSupportedHeight = 4320;

	public static int ClampHeight( int height ) => Math.Clamp( height, MinSupportedHeight, MaxSupportedHeight );

	/// <summary>
	/// YouTube InnerTube clients to try, in order (see <see cref="Resolver.InnerTubeClients"/>). YouTube changes
	/// which clients work now and then - this lets a server adjust without a code change.
	/// </summary>
	[ConVar( "bimp_yt_clients", ConVarFlags.Replicated | ConVarFlags.Saved, Help = "YouTube clients to try in order (visionos, android_vr, ios, android)" )]
	public static string YouTubeClients { get; set; } = Resolver.InnerTubeClients.DefaultOrder;

	/// <summary>
	/// Minimum length of a live stream segment, in seconds (segments are cut at keyframes, so they're never shorter
	/// than the source's keyframe interval). Every segment boundary costs a small hitch - a frame skip and a short
	/// audio crossfade - so longer segments hitch less often, at the cost of about twice that much extra latency.
	/// </summary>
	[ConVar( "bimp_live_segment", ConVarFlags.Saved, Min = 1, Max = 20, Help = "Minimum live segment length in seconds: longer = fewer hitches, more latency (default 4)" )]
	public static float LiveSegmentSeconds { get; set; } = 4.0f;

	/// <summary>
	/// Live latency mode for RTSP and MPEG-TS streams. "low": a segment per keyframe interval and no overlap, so the
	/// delay is about one keyframe interval plus ~0.2 s (a camera with a 1 s keyframe interval plays about 1.2 s
	/// behind). "normal": longer segments (bimp_live_segment) with fewer decoder restarts, ~2 segments behind.
	/// HLS segments always play the normal way (a whole segment arrives at once), but in "low" it joins about 6-10 s
	/// behind the newest segment instead of 4-5 segments. Takes effect on the next stream.
	/// </summary>
	[ConVar( "bimp_live_latency", ConVarFlags.Saved, Help = "Live stream latency: low (about one keyframe interval) or normal (bimp_live_segment segments)" )]
	public static string LiveLatency { get; set; } = "low";

	internal static bool LowLatencyLive => !string.Equals( LiveLatency?.Trim(), "normal", StringComparison.OrdinalIgnoreCase );

	/// <summary>
	/// Play YouTube videos at 4K above 30 fps from their AV1 copy. The engine's VP9 decoder can't keep up with 4K60
	/// (19-45 frames a second measured), its AV1 decoder plays the same video at a steady 60. Only the Android clients get
	/// AV1, and YouTube refuses their urls after ~88 MB (about a minute of 4K), so playback switches to VP9 1440p60 at a
	/// keyframe before that (see WebmSegmenter).
	/// </summary>
	[ConVar( "bimp_av1", ConVarFlags.Saved, Help = "Play YouTube 4K60 as AV1 while YouTube serves it (about a minute), then VP9 1440p60 - 0 = VP9 4K60 throughout (19-45 fps)" )]
	public static bool PreferAv1 { get; set; } = true;

	/// <summary>
	/// [probe] "h264": play YouTube as its H.264 (avc1) + AAC MP4 formats, through the DASH path, to compare decoders. Not
	/// saved, and only up to the 1080p YouTube offers in H.264.
	/// </summary>
	[ConVar( "bimp_yt_codec", Help = "[probe] h264 = play YouTube from its H.264/AAC formats (up to 1080p60) instead of VP9/AV1; empty = default" )]
	public static string YouTubeCodec { get; set; } = "";

	/// <summary>
	/// [probe] Prefer an HDR format over the SDR one at the same height, to see how HDR frames come out of the decoder.
	/// Not saved. Normal playback always prefers SDR (see FormatSelector.ScoreVideo).
	/// </summary>
	[ConVar( "bimp_yt_hdr", Help = "[probe] 1 = pick HDR YouTube formats over SDR (to test HDR output); 0 = default (SDR first)" )]
	public static bool PreferHdr { get; set; }

	/// <summary>
	/// Max video height clients stream. Lower is easier on bandwidth.
	/// </summary>
	[ConVar( "bimp_max_height", ConVarFlags.Replicated | ConVarFlags.Saved, Help = "Max video height streamed (e.g. 480, 720, 1080; up to 4320)" )]
	public static int MaxVideoHeight { get; set; } = 720;

}
