using Sandbox.Audio;

namespace Bimp;

/// <summary>
/// bongo: the host-synced state a <see cref="BimpPlayback"/> plays. BIMP keeps these as <c>[Sync( SyncFlags.FromHost )]</c>
/// properties on its MediaPlayer component; in bongo.game they live on <c>MediaTv</c>, which implements this.
/// </summary>
public interface IBimpSyncedMedia
{
	/// <summary> A play token (<see cref="Resolver.PlayToken"/>) or a direct url. Null or empty: nothing. </summary>
	string PlayUrl { get; }

	/// <summary> Bumped on every new item (and a loop restart), so clients reopen even the same link. </summary>
	int PlayId { get; }

	/// <summary> Bumped on every explicit seek, so clients jump at once instead of waiting for the drift check. </summary>
	int SeekId { get; }

	/// <summary> Host <see cref="Time.NowDouble"/> at which media time 0 would have played. </summary>
	double StartTime { get; }

	bool Paused { get; }
	float PausedAt { get; }

	/// <summary> Length in seconds, 0 while unknown (a direct file until someone has loaded it). </summary>
	float MediaDuration { get; }

	bool IsLive { get; }

	/// <summary> Merged (YouTube) media: it can't seek forward natively, it reopens at the target. </summary>
	bool SeekByReload { get; }

	/// <summary> Heights the resolver serves ("1080,720,480"), see <see cref="MediaStreamOptions"/>. </summary>
	string Qualities { get; }
}

/// <summary>
/// One client's local playback of a synced media item: the backend, drift correction, stall and refusal recovery.
///
/// bongo: adapted from the "Local playback" region of BIMP's MediaPlayer.cs (Claw256/sbox-bimp, MIT, see LICENSE in this
/// folder; the logic and its comments are BIMP's). Changes: it's a plain class driven by its owner (MediaTv) rather than a
/// component; no queue, so no next-item preload and no crossfade between items; no captions, audio-only view or dub
/// choice; the height preference comes from the owner (our client setting) instead of bimp_quality; notices are a
/// property the owner shows; the duration report is a callback.
/// </summary>
public sealed class BimpPlayback : IDisposable
{
	public MediaBackend Backend { get; private set; }

	/// <summary> The height this client asks for, 0 for the resolver's pick (the host's bimp_max_height). </summary>
	public int PreferredHeight { get; set; }

	/// <summary> Something to tell this client ("Can't play this: ..."), cleared after a while. </summary>
	public string Notice => notice is not null && sinceNotice < 8 ? notice : null;

	/// <summary> Called once per item on this client when a direct file's length becomes known (the host can't know it). </summary>
	public Action<int, float> OnDuration { get; set; }

	/// <summary> The picture, once there is one. </summary>
	public Texture Texture => Backend?.HasVideo == true ? Backend.Texture : null;

	public bool HasVideo => Backend?.HasVideo == true;
	public bool IsLoading => Backend is not null && Backend.Error is null && !Backend.Loaded;
	public string Error => Backend?.Error;

	string backendKey;
	string notice;
	RealTimeSince sinceNotice;

	string cachedPlayUrl;
	string cachedQualities;
	int cachedPlayId = -1;
	int cachedHeight = -1;
	string cachedLocalUrl;
	string cachedKey;

	bool initialSeekPending;
	bool lastAppliedPaused;
	int appliedSeekId;
	int reportedDurationFor = -1;
	MediaBackend notifiedError;
	MediaBackend notifiedWarning;
	RealTimeSince sinceCorrection;

	void ShowNotice( string text )
	{
		notice = text;
		sinceNotice = 0;
	}

	/// <summary> Where playback should be right now, according to the host. </summary>
	public static float CurrentTime( IBimpSyncedMedia s )
	{
		if ( string.IsNullOrEmpty( s.PlayUrl ) ) return 0;
		var t = s.Paused ? s.PausedAt : (float)Math.Max( 0, Time.NowDouble - s.StartTime );
		if ( s.MediaDuration > 0 ) t = MathF.Min( t, s.MediaDuration );
		return t;
	}

	void RefreshStreamCache( IBimpSyncedMedia s )
	{
		if ( s.PlayId == cachedPlayId && PreferredHeight == cachedHeight && string.Equals( s.PlayUrl, cachedPlayUrl ) && string.Equals( s.Qualities, cachedQualities ) )
			return;

		var quality = MediaStreamOptions.ChooseQuality( MediaStreamOptions.ParseQualities( s.Qualities ), PreferredHeight );
		var url = MediaStreamOptions.ApplyTo( s.PlayUrl, quality, null );

		cachedLocalUrl = url;
		cachedKey = string.IsNullOrEmpty( url ) ? null : $"{s.PlayId}|{url}";
		cachedPlayUrl = s.PlayUrl;
		cachedQualities = s.Qualities;
		cachedPlayId = s.PlayId;
		cachedHeight = PreferredHeight;
	}

	string LocalStreamUrl( IBimpSyncedMedia s ) { RefreshStreamCache( s ); return cachedLocalUrl; }
	string CurrentKey( IBimpSyncedMedia s ) { RefreshStreamCache( s ); return cachedKey; }

	/// <summary> Throw away local playback and start it again at the synced time. </summary>
	void ReloadBackend( IBimpSyncedMedia s )
	{
		DisposeBackend();
		backendKey = CurrentKey( s );
		if ( backendKey is not null ) CreateBackend( s );
	}

	void DisposeBackend()
	{
		Backend?.Dispose();
		Backend = null;
		backendKey = null;
	}

	void CreateBackend( IBimpSyncedMedia s )
	{
		// Merged media starts at the synced time: segment files are written from the cue point before it,
		// with absolute timestamps, so there's no time offset. Everything else starts at 0 and seeks once loaded.
		var t = CurrentTime( s );
		var url = LocalStreamUrl( s );

		Backend = s.IsLive ? MediaBackend.CreateLive( url, MediaSettings.ClampHeight( PreferredHeight > 0 ? PreferredHeight : MediaSettings.MaxVideoHeight ) )
			: Resolver.PlayToken.IsToken( url ) ? MediaBackend.CreateNative( url, false, s.SeekByReload ? t : 0 )
			: MediaBackend.Create( url, false, 0 );
		sinceCorrection = 0;
		initialSeekPending = !s.IsLive; // once loaded, land exactly on the synced time (see CorrectDrift)
		appliedSeekId = s.SeekId; // a fresh backend starts at the right time anyway (initial seek)
		lastAppliedPaused = false; // fresh backends start unpaused; avoid a spurious Resume() on the first frame

		if ( Backend.Error is not null )
		{
			notifiedError = Backend;
			ShowNotice( $"Can't play this: {Backend.Error}" );
		}
	}

	/// <summary>
	/// Call every frame while this client plays the item. <paramref name="volume"/> is the final volume (0 to 1);
	/// <paramref name="spatial"/> false plays it flat at the listener.
	/// </summary>
	public void Update( IBimpSyncedMedia s, Vector3 soundPos, bool spatial, float volume, float distance, Mixer mixer )
	{
		var wantKey = CurrentKey( s );

		if ( wantKey != backendKey )
		{
			DisposeBackend();
			backendKey = wantKey;
			if ( wantKey is not null ) CreateBackend( s );
		}

		if ( Backend is null ) return;

		Backend.SyncedTime = s.Paused || s.IsLive ? null : CurrentTime( s );
		Backend.Present();

		// not a failure, but not all of it either (a limited YouTube stream) - say so once
		if ( Backend.Warning is not null && notifiedWarning != Backend )
		{
			notifiedWarning = Backend;
			ShowNotice( Backend.Warning );
		}

		Backend.SetAudio( soundPos, spatial, volume, distance, mixer );

		if ( Backend.Error is not null )
		{
			// the stream's urls were refused (403/410) even after a refresh - re-resolve from the next client,
			// the same way a seek reopens, instead of sitting on the error
			if ( Backend.Refused && TryRefusalReload( s ) )
				return;

			if ( notifiedError != Backend )
			{
				notifiedError = Backend;
				ShowNotice( $"Can't play this: {Backend.Error}" );
			}
			return;
		}

		if ( !Backend.Loaded )
		{
			// A newer seek arrived while the previous target was still downloading: fetch the new target now
			if ( s.SeekByReload && !s.IsLive && appliedSeekId != s.SeekId )
			{
				ReloadBackend( s );
				return;
			}

			if ( Backend.SinceCreated > 20 && Notice is null )
				ShowNotice( "This is taking a while to load..." );
			return;
		}

		// Tell the host the duration of direct files, it can't know until something loads them
		if ( s.MediaDuration <= 0 && !s.IsLive && !s.SeekByReload && reportedDurationFor != s.PlayId && Backend.Duration > 0 )
		{
			reportedDurationFor = s.PlayId;
			OnDuration?.Invoke( s.PlayId, Backend.Duration );
		}

		// A freshly opened player runs until it has landed on the synced time, even when paused
		var wantPaused = s.Paused && !initialSeekPending;
		if ( wantPaused != lastAppliedPaused )
		{
			lastAppliedPaused = wantPaused;
			sinceCorrection = 0;
			ResetStallTimer();
		}

		Backend.SetPaused( wantPaused );

		// A stuck stream (source hiccup, dropped connection) reconnects at the synced time / the live edge
		if ( CheckStalled( s ) ) return;

		if ( s.IsLive ) return; // nothing to sync to - everyone watches the live edge

		CorrectDrift( s );
	}

	/// <summary> Where this client's playback actually is, if it's loaded and roughly in sync (null otherwise). </summary>
	public float? LocalPlaybackPosition( IBimpSyncedMedia s )
	{
		if ( Backend is null || Backend.Error is not null || !Backend.Loaded || backendKey != CurrentKey( s ) ) return null;

		var expected = CurrentTime( s );
		var t = Backend.Time;
		if ( MathF.Abs( t - expected ) > 3.0f ) return null; // way off (stalled / still seeking) - don't trust it
		if ( s.MediaDuration > 0 ) t = MathF.Min( t, s.MediaDuration );
		return MathF.Max( 0, t );
	}

	/// <summary> Whether this client's player reached the end of the media. </summary>
	public bool Finished => Backend is { Loaded: true, Error: null } && Backend.Finished;

	const float StallSeconds = 5.0f;
	const int MaxStallReloads = 3;

	float lastProgressTime;
	RealTimeSince sinceProgress;
	int stallReloads;
	int stallPlayId = -1;

	/// <summary>
	/// If playback should be moving but hasn't for a while (the decoder got stuck after a seek, the connection
	/// dropped...), throw the backend away and start again at the right time. Returns true if it reloaded.
	/// </summary>
	bool CheckStalled( IBimpSyncedMedia s )
	{
		if ( stallPlayId != s.PlayId )
		{
			stallPlayId = s.PlayId;
			stallReloads = 0;
			ResetStallTimer();
		}

		var t = Backend.Time;
		if ( s.Paused || MathF.Abs( t - lastProgressTime ) > 0.05f )
		{
			lastProgressTime = t;
			sinceProgress = 0;
			return false;
		}

		// Reached the end, not stuck
		if ( s.MediaDuration > 0 && t >= s.MediaDuration - 1.0f ) return false;

		if ( sinceProgress < StallSeconds || stallReloads >= MaxStallReloads ) return false;

		stallReloads++;
		Log.Warning( $"[bimp] Playback stalled at {t:0.0}s, reloading ({stallReloads}/{MaxStallReloads})" );
		ShowNotice( "Playback got stuck, reloading..." );

		ReloadBackend( s );
		ResetStallTimer();
		return true;
	}

	void ResetStallTimer()
	{
		lastProgressTime = -1;
		sinceProgress = 0;
	}

	const int MaxRefusalReloads = 2;
	int refusalReloads;
	int refusalPlayId = -1;

	/// <summary>
	/// The stream's urls were refused even after a refresh: forget the cached session and reload, so it resolves
	/// fresh from the next source (StreamSessions skips the client that just died). Budgeted like a stall.
	/// </summary>
	bool TryRefusalReload( IBimpSyncedMedia s )
	{
		if ( refusalPlayId != s.PlayId ) { refusalPlayId = s.PlayId; refusalReloads = 0; }
		if ( refusalReloads >= MaxRefusalReloads ) return false;

		refusalReloads++;
		Log.Warning( $"[bimp] stream refused at {Backend.Time:0.0}s, re-resolving from another source ({refusalReloads}/{MaxRefusalReloads})" );
		ShowNotice( "The stream stopped answering, switching source..." );

		Backend.InvalidateSession();
		ReloadBackend( s );
		ResetStallTimer();
		return true;
	}

	/// <summary> Merged media lands within this of the synced time without seeking (the drift threshold). </summary>
	const float MergedLandingTolerance = 1.5f;

	/// <summary> The play and seek that merged media last reopened for, after landing too far behind. </summary>
	(int playId, int seekId) landingReloadFor = (-1, -1);

	/// <summary> Keep local playback close to where the host says it should be. </summary>
	void CorrectDrift( IBimpSyncedMedia s )
	{
		var expected = CurrentTime( s );
		var drift = Backend.Time - expected;
		var absDrift = MathF.Abs( drift );

		// Just loaded: land exactly on the synced time. For merged media the first segment starts at the keyframe
		// cluster before it, so this is a short hop forward inside the first cluster (a few seconds at most).
		if ( initialSeekPending )
		{
			// A new explicit seek arrived while initial landing was pending: handle it immediately
			if ( appliedSeekId != s.SeekId )
			{
				initialSeekPending = false;
			}
			else
			{
				var canNativeAudioSeek = Backend.IsAudioOnly && Backend.CanNativeSeek( expected );

				// The loaded event can come a frame or two before the player's clock reports the segment's position
				// (it reads 0) - wait for it, or we'd skip the hop and sit a second behind
				if ( s.SeekByReload && !canNativeAudioSeek && absDrift >= 15.0f && Backend.SinceCreated < 10.0f ) return;

				initialSeekPending = false;
				appliedSeekId = s.SeekId;
				var tolerance = s.SeekByReload ? MergedLandingTolerance : 0.75f;
				if ( absDrift > tolerance && (!s.SeekByReload || canNativeAudioSeek || absDrift < 15.0f) )
				{
					// Landed further behind than planned (a slow load): open again, now planned with the real load time,
					// rather than seek forward. Once per play or seek, so a load that's always slow can't loop.
					if ( s.SeekByReload && !canNativeAudioSeek && drift < 0 && landingReloadFor != (s.PlayId, s.SeekId) )
					{
						landingReloadFor = (s.PlayId, s.SeekId);
						ReloadBackend( s );
						return;
					}

					Backend.Seek( expected );
					sinceCorrection = 0;
				}
				return;
			}
		}

		// Someone seeked: apply it now, not as drift after a cooldown
		var explicitSeek = appliedSeekId != s.SeekId;
		appliedSeekId = s.SeekId;

		// The same tolerance applies while paused - pausing must never seek
		const float threshold = 1.5f;
		var drifted = absDrift >= threshold && sinceCorrection >= 3.0f;
		if ( !(explicitSeek && absDrift > 0.25f) && !drifted ) return;

		if ( s.SeekByReload && !Backend.CanNativeSeek( expected ) )
		{
			// The engine's player can't seek forward in a stream (it decodes every frame in between), so merged
			// media never asks it to jump: it reopens at the target, writing segment files that start there.
			if ( s.MediaDuration > 0 && expected >= s.MediaDuration - 2 ) return;
			ReloadBackend( s );
			return;
		}

		// Direct files, or backward seeks within the current video segment
		Backend.Seek( expected );
		sinceCorrection = 0;
	}

	public void Dispose()
	{
		DisposeBackend();
		cachedPlayId = -1;
	}
}
