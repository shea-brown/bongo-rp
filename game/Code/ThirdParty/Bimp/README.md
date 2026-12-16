# BIMP (vendored)

The media playback and link resolving of **BIMP** ("Bimp Media Player", the "Media Screen"
We found in Sandbox), by Claw256 / Rexami Gameworks, MIT licence (`LICENSE` in this folder,
kept as it came). Source: https://github.com/Claw256/sbox-bimp, commit
`178ee31c388643a5461247a571c5516b295599e4` (2026-11-26). The Sandbox entities
(https://github.com/Claw256/sbox-bimp-addon, MIT, commit `66520eb`) were read but nothing was
taken from them.

Why a copy: Facepunch stopped loading code from community packages (2026-11-26), so the cloud
Media Screen spawns without it (docs/investigations/2026-12-09-cloud-entities-no-code.md), and
We asked for our own copy (docs/media-radios-tvs.md, "our answers"). It's in `game/Code/`
rather than `game/Libraries/` so it compiles with the game everywhere the game does (the
dedicated server compiles our source; a library folder is one more thing to sync) and the offline
compile check covers it.

## Taken (namespace `Bimp`, unchanged unless marked `// bongo:`)

- `Resolver/`: the host-side resolver (`BimpResolver`, link info for YouTube, Streamable, Vimeo,
  SoundCloud, Twitch, Kick, X, archive.org, Bandcamp, HLS and DASH links; TVs take only YouTube and
  video files unless the server lists more sites in `bongo.media.tv_sites`), the play token and each
  client's own stream resolve (`PlayToken.cs`, `StreamSessions`), YouTube's InnerTube clients and
  format choice, the WebM merging and segment writing for YouTube (`Media/`), and the live stream
  ingest (`Live/`: HLS, MPEG-TS, RTSP over HTTP, its AAC decoder).
- `MediaBackend.cs`, `SegmentPlayer.cs`, `VideoFrameSink.cs`: local playback on the engine's
  `VideoPlayer`.
- `MediaQueueItem.cs`, `MediaSource.cs`, `MediaStreamOptions.cs`, `MediaSettings.cs`,
  `Captions.cs` (the resolver lists caption tracks), `TaskExtensions.cs`.

## Left out

- `MediaPlayer.cs` (the networked component): bongo.game's `MediaTv` holds the synced state and
  its own host RPCs, so every request goes through `MediaPolicy`.
- All UI: `MediaScreen`, `MediaRemote`, `MediaSpeaker` (razor and scss), `EmbeddedStyles`,
  `MenuStyle`, `PanelFit`, `PadNavigation`, `InputGlyph`, `ScrollingText`, `SpectrumBars`,
  `MediaInteract`, `UseHandled`, `RecentLinks`, `MediaPermission`. Its Inter font and blue accent
  aren't the Civic look; the TV panel is ours (`Bongo/Media/UI/TvPanel.razor`).
- Developer probes, compiled only with `BIMP_DEV` anyway: `MediaProbe`, `LatencyLab`, `Trace`,
  `LabExtractor`. `Assembly.cs` (our project has the same global usings), prefabs, scenes, docs.

## Our changes

- `BimpPlayback.cs` (new): the "Local playback" region of BIMP's `MediaPlayer.cs` (backend,
  drift correction, stall and refusal recovery) as a plain class `MediaTv` drives, minus the queue
  preload, captions and dub choice. The logic and its comments are BIMP's.
- `BimpAudio.cs` (new): `MediaPlayer.AudioFalloff`, which three backend files read.
- `MediaBackend.cs`, `SegmentPlayer.cs`, `Resolver/Live/LivePcmAudio.cs`: `MediaPlayer.AudioFalloff`
  becomes `BimpAudio.Falloff` (marked `// bongo:`).
- `MediaSettings.cs`: the convars only the left-out component and UI read are removed (marked).

When YouTube breaks playback, the fix is usually upstream in `Resolver/Extractors/` (try the
`bimp_yt_clients` convar first; `bimp_yt_formats <id>` logs what each client gets). Compare with
the commit above and copy the changed files, keeping the marked lines.
