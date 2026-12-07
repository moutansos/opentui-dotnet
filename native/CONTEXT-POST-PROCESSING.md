# Finished-frame post-processing

`CliRenderer.AddPostProcess(Action<FrameDrawingSurface, TimeSpan>)` runs a synchronous
callback on the Context owner, after native scene paint and recorded-hook playback
return `DONE`, before output is encoded. The callback sees the whole draft. The
effects and presets in `Bbt.OpenTui.PostProcessing` target OpenTUI **0.8.4**
(`d4a2af24ba50636da5f222367f91746a1bf89644`). Layout, clipping, drawing and presented
hits still belong to the native scene. Moving visible cells does not move hit targets.
The [console overlay](CONTEXT-CONSOLE.md) is composited after the last callback,
so effects do not transform the console's cells.

```csharp
using Bbt.OpenTui.PostProcessing;
using Bbt.OpenTui.Rendering;

var rainbow = new RainbowTextEffect(speed: .003);
Action<FrameDrawingSurface, TimeSpan> effect = (surface, elapsed) =>
{
    rainbow.Apply(surface, elapsed);
    PostProcessFilters.ApplyScanlines(surface, strength: .7f);
};
host.AddPostProcess(effect);
using var live = host.RequestLive();
// Run the host. To stop processing while it is still running:
// host.RemovePostProcess(effect);
// live.Dispose();
// host.RequestRender(); // on the owner, to present the unprocessed scene
```

Callbacks run in registration order. Removing a delegate removes all equal
registrations; additions or removals during delivery change the next batch.
Registration and removal ordinarily do not request a frame. Use ordinary scene
invalidation, `RequestRender` for an explicit frame, or a live lease for continuous
animation. Removing a callback after failure can retry held split-footer scrollback.
The elapsed `TimeSpan` is zero on the first processed draft and otherwise measures
active host time since the previous processed draft, excluding paused time.
Registrations are local to the host, including when it borrows a reusable scene.
Perform all surface work before returning; do not use `async void` callbacks.

If a callback throws, subsequent callbacks do not run and the draft is cancelled.
`PostProcessFailed` receives the exception on the owner after cleanup. Neither
`FrameAttempted` nor `FrameRendered` fires for that draft, and the last presented
cells and hits remain available; selection can still use them if the managed
selection geometry and native layout and storage epochs match. The host also
reconciles completed native `UPDATE` observations for animation, subject to the
current rate version and eligibility. A static scene waits for a new mutation or
request before retrying; live demand continues at the normal target rate.
Requests issued by the cancelled attempt itself do not force a retry. An error
handler can remove the callback and make a fresh request. Split-footer scrollback
keeps its queue order. A later callback removal or a new resize with a held
prefix requests a retry; the prefix still submits at the old dimensions and its
presentation settles before the resize. Callback-side application changes and
effect-instance state are not rolled back. Exceptions
from cancelling the draft, settling retirements or notifying failure handlers
still use the host's ordinary `RunAsync` failure path.

## Reading and writing

- The callback's `FrameDrawingSurface` expires on return, even if a later callback
  sees the same draft. It can draw with the native clip and opacity stacks and copy
  resolved cells with `Capture()`. A capture is owned and remains usable after the
  callback. `CliRenderer.CaptureFrame()` continues to return the last **presented**
  frame; the modified candidate replaces it only after output delivery.
- `WithColors` acquires `ot_scene_frame_acquire_buffer_lease` for this exact
  `DONE` ticket and `NEXT` buffer and releases it on every exit. Its synchronous
  `FrameColors` view returns colors by value and exposes no pointers or writable
  character/attribute storage. Coordinate-based access validates the live lease,
  including after cancellation or storage replacement. `SetForeground` and
  `SetBackground` use the supplied RGBA samples and retain the destination's
  existing palette/default intent, including its palette slot.
  Take a resolved `Capture()` before or after `WithColors`: the native draft copy
  rejects with `OT_FRAME_BUSY` while a frame-qualified lease is held.
- `ApplyColorMatrix` on the draft uses the checked native matrix operation and
  restores intent bits over the transformed samples. Its matrix has sixteen
  row-major RGBA coefficients. The uniform overload targets foreground and
  background by default; the masked overload uses `(x, y, weight)` triples and
  an empty mask selects no cells. Matrix outputs blend with original samples by
  strength and respect native byte clamping, alpha and mask semantics. Like raw
  color writes, these effects are whole-frame operations: they do not apply clip,
  opacity or blending a second time. Use explicit RGB paint if the new colors must
  be displayed on terminals that honor indexed and default intent.
- These operations also work on a low-level `FrameDraft.Surface` before commit.
  `CaptureEncoderComparison()` remains an owned read of encoder `CURRENT`.
  Recorded hook surfaces remain write-only during preparation. Acquiring a
  frame-qualified lease taints the pin's retained paint path for that draft; the
  native renderer takes its full path. No extra render pass or scene is created.

## Included transforms and differences from the pin

`ColorMatrices` provides read-only sepia, grayscale, greenscale, invert,
technicolor, solarization, synthwave, achromatopsia and the three color-vision
simulation and compensation presets. `PostProcessFilters` includes scanlines,
invert, noise, chromatic aberration, ASCII art, brightness, gain and saturation.
As in Core, saturation strengths **0** and **1** are no-ops; use
`ColorMatrices.Grayscale` for full desaturation. The brightness, gain and
saturation helpers treat an omitted or empty mask as uniform. Noise accepts a
seed for a repeated pattern.

`DistortionEffect`, `VignetteEffect`, `CloudsEffect`, `FlamesEffect`,
`CrtRollingBarEffect`, `RainbowTextEffect` and `BloomEffect` have an `Apply`
method. Keep animated instances across frames; their mutable properties, phase
and RNG belong to the calling owner. Distortion, clouds and flames accept a
seed for repeatable results in .NET; they do not reproduce JavaScript's RNG
sequence. The effects normalize finite parameters when applied. Distortion uses
seconds for its per-second chance and `TimeSpan` durations. CRT uses seconds and
the pin's signed remainder, so negative speed can take the band out of view;
clouds, flames and rainbow retain the pin's milliseconds-based speed. Clouds
and vignette retain the pin's matrix fade of both RGB and alpha on their target
channels. Flames retain the pin's actual `1 - row / height` heat falloff in
top-origin coordinates. Vignette computes weights from the live draft rather
than retaining a size-specific mask.

Character rewrites use checked native single-cell drawing. ASCII art accepts a
nonempty printable ASCII ramp and rewrites unlinked direct scalars, including
non-ASCII scalars stored with `SetCell`. Pooled glyphs, continuations, hyperlinks,
and image tags retain their character entries. Glyph replacement uses native
clipping; its color matrices
still affect the whole frame. Distortion shift/flip leaves a row with pooled or
linked glyphs intact, honors the destination clip, and moves all packed colors
and styles together on a plain ASCII row. Chromatic aberration and rainbow use
the lead cell's position for wide continuations. Vignette uses a single weight
for adjacent pooled text, as in the pin. [Image-cell capture](CONTEXT-IMAGES.md#scene-and-capture) records the native tag and resolved glyph.
Raw color effects skip image cells. The checked native matrix validates image
placement ownership; it transforms selected RGBA samples even for valid
image-tagged cells, without changing image placements, tags, or image pixels.

The sandbox's `post-processing` demo switches between rainbow/scanlines, cloud
shadows, sepia and native colors. The shared headless tests check individual
cells and ownership, and `native/FrameVerifier/verify.py` runs those cases, the
demo and its terminal input/restoration check in JIT, trimmed JIT and NativeAOT.
