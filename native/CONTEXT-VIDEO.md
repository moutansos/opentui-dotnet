# Native video (#122)

`VideoRenderable` wraps `OT_SCENE_VIDEO`, `ot_scene_set_video` and `ot_video_*` in
OpenTUI **0.8.4**, `d4a2af24ba50636da5f222367f91746a1bf89644`, checked Context ABI **2**.
The Linux x64/glibc package verified in [#83] statically links the minimal LGPL
**FFmpeg 9.0.2** build for local MOV/MP4, H.264 video and optional AAC audio. The
[native lock](opentui.lock.json) checks the official binary, the paired header, and
the corresponding source revision and hashes. See [FFmpeg sources](notices/FFMPEG-SOURCE.md)
and the [source/relink guide](SOURCE-RELINK.md) for the locked build inputs. A prebuild
without FFmpeg reports an open failure; there is no separate managed decoder or
runtime dependency on an `ffmpeg` executable.

```csharp
var video = new VideoRenderable(host.Context)
{
    Layout = new() { Width = 48, Height = 12 },
    Fit = ImageFit.Fit,
    AudioEnabled = false,
    Autoplay = true,
};
video.Ready += (_, metadata) => { /* configure application controls */ };
video.Error += (_, error) => { /* show error.Detail */ };
host.Root.Add(video);
video.Open("./clip.mp4");
```

## Opening, controls and events

- `Open(path)` replaces the player synchronously. A failed open clears the old player and
  reports `Error` with the native detail; `Open` returns `false`. `Source` retains the
  attempted path so `Play()` can retry. `Close()` (also `Open(null)` or `Open("")`)
  clears it and cancels pending play. A successfully opened source is initially paused
  unless `Autoplay`, `Play()` without a source, or playback of the replaced source
  requested playback. Changing `AudioEnabled` reopens the source from the start.
- `Loop`, `Muted`, `Volume` (finite and non-negative), `AvSyncOffset` (±60 seconds),
  and `MaxFps` (1–120, default 30) can be set before or after open. A positive sync
  offset selects video frames earlier relative to the audio. The native player caps
  presentation at the lower of the requested rate and the source rate when known.
- `Play`, `Pause` and `Seek` are owner calls. `CurrentTime` and `Duration` are
  `TimeSpan`s; assigning `CurrentTime` seeks. Seek clamps to the native duration even
  with looping enabled. Once a frame has painted, a paused seek attempts to decode its
  preview before returning. Before first paint preview decoding is deferred; seeking
  exactly to the end can succeed with no preview. A seek or play can retry a failed
  decoder. `State` reads from native and may advance its clock, even on a hidden or
  detached player. Its `FrameTime` is the decoded frame PTS, not a delivery fence.
- Subscribe to `Ready`, `Played`, `Paused`, `Seeked`, `TimeUpdated`, `Ended` and `Error`.
  They run on the Context owner. In .NET command notifications are synchronous
  (including open and ready-driven autoplay), so subscribe and set options before
  calling `Open`. `Ready` runs before autoplay, and handlers can cancel it with
  `Pause()`, replace the source, or dispose the node. `Autoplay` is an option for
  subsequent opens; use `Play()` to start a source that is already open.
  An exception from `Ready` cancels pending autoplay for that player. A listener
  that replaces the source or changes playback can supersede a notification before
  it reaches later listeners. If reentrant seeks settle back at the position
  already being reported before a different time update starts, the remaining time
  listeners still receive that position once. Each accepted seek raises `Seeked`.
- `TimeUpdated` reports changed native positions on frame attempts and on explicit
  pauses and seeks. Native looping, seeking, or replay can move the position backwards.
  The final update precedes `Ended` for the same playback. `Error` reports a failed
  open or command, or a fatal decode flag observed after native paint. Checked call
  failures include the `NativeError` record in the event; a failed flag is a status in
  the native player snapshot, with its text from `ot_video_get_error`. `LastError`
  also exposes native non-fatal audio diagnostics. Other checked ABI/admission failures
  throw the usual native exceptions.

## Pacing, presentation, and teardown

The host's animation scheduler asks for frames while video plays, even when hidden
or scrolled out. It polls after attempts, respects normal host pacing and output
backpressure, and retires the demand on pause, EOF, failure, close or disposal.
The headless `RenderContext.Render()` path observes once per caller-driven attempt.
If a time listener renders the same player again, a nested end or error observation
waits until the active time notification finishes.
If a listener pauses the host after paint, outstanding observations and their
remaining listeners resume on a later owner turn, without requiring another paint.
An intervening seek or replacement can invalidate an older notification. Stopping
the host discards its pending notifications. While the host is paused or output
blocks a new attempt, new time/end/decode notifications can wait until the next
attempt. This does not pause the **native** media clock.
The native elapsed clock is independent of the managed `TimeProvider`, including
in a headless Session. The stock headless driver can use system pacing and await
events when testing that clock.

The frame stays native. Fit and crop follow [image semantics](CONTEXT-IMAGES.md): a
crop outside the source falls back to the whole frame. Video always uses the native
automatic graphics protocol, including block fallback and adaptive Kitty quality
(`State.QualityTier`). Clipping and hits come from the native scene. The prepared
cell snapshot carries image tags, while block colors or graphics data are produced
by the encoder. Media events are not presentation events. An already accepted frame
or its image storage can remain pending after a seek, source replacement or destruction
until the Session's existing presentation fence settles.

The video player owns its private native audio engine; no `NativeAudioEngine`
instance or handle is supplied. `AudioEnabled = false` passes `OT_VIDEO_OPEN_NO_AUDIO`:
it opens no engine or device and uses the native wall clock, but metadata still
indicates whether the file has audio. When enabled, a source with audio attempts
to start its own device on play even if muted. The audio clock drives media when
available; if device or audio decoding fails, native falls back to the wall clock.
The checked ABI exposes clock/buffering flags and error text, but no offline
video audio mixer, device selector, or worker handles/counters.

`Close`, replacement and scene destruction release the native player synchronously.
The corresponding `Video.deinit` cancels and joins the decode worker, signals and
joins the audio thread if started, then releases the engine, decoder and frames.
Managed cleanup retires the pacing lease and does not make native calls from a
finalizer. A detached node remains owned by its scene until explicitly disposed or
until the scene is destroyed. Stopping a host that borrows a scene removes its
pacing registrations; the player belongs to the scene and can resume frame pacing
when another host acquires it.

## Verification

`VideoRenderableTests` use production wrappers and the shared headless driver. The
fixtures are generated upstream files at the same pin ([provenance](../Bbt.OpenTui.Tests/Fixtures/VIDEO.md)).
The tests verify real-time EOF, monotonic time updates, changing decoded PTS and
native ANSI block colors, clipping and presented hits, a hidden loop, synchronous
seek, recoverable decode failures, source replacement, borrowed-host handoff, and
removal during a pending playback frame. The headless teardown case disables audio and observes disposal,
the pending fence and cancellation of further playback work. It cannot count native
workers or validate audible output. The pinned upstream [native video tests] use
private worker and offline audio APIs to check teardown with active workers.
See the pinned [checked header], [scene implementation] and [player implementation]
for the ABI, paint path, clock and worker lifecycle.

```sh
dotnet test Bbt.OpenTui.Tests -c Release --filter FullyQualifiedName~VideoRenderableTests
dotnet run --project Bbt.OpenTui.Sandbox -c Release -- --demo video
dotnet run --project Bbt.OpenTui.Sandbox -c Release -- --demo video --interactive
```

[#83]: https://github.com/moutansos/opentui-dotnet/issues/83
[native video tests]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/native/src/tests/video_test.zig
[checked header]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/native/include/opentui.h
[scene implementation]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/native/src/scene.zig
[player implementation]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/native/src/video.zig
