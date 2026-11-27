# Native sliders and scrollbars — #99

OpenTUI **0.8.4**, commit `d4a2af24ba50636da5f222367f91746a1bf89644`, checked
Context ABI 2. See the [public controls guide](../Bbt.OpenTui/Renderables/README.md#slider),
[scene nodes](CONTEXT-SCENE-NODES.md), [pointer routing](CONTEXT-INTERACTION.md), and
[shared driver](CONTEXT-HEADLESS.md).

## Native body and observations

- Both tracks are `OT_SCENE_SLIDER` nodes. The wrappers upload complete arguments
  using `ot_scene_set_slider` on the Context owner, publishing a change and
  delivering typed events after native acceptance. A finite managed range and
  viewport can still be rejected if their sum overflows in native; the old
  options, range, value and cells remain accepted. Native may repaint those
  unchanged cells after a rejection. Managed steps, snapping, range and endpoint
  policies, and scroll offsets remain application state on the owner.
- `TrackBounds` uses the completed native paint box. At the pin, node padding
  does not inset the slider paint; use a padded parent for insets. Inherited
  clipping and opacity apply natively. `scene.zig:paintSlider` fills the track,
  then draws the block glyph with the configured background again. A translucent
  track or a track under inherited opacity can be stronger beneath the thumb.
  The wrapper keeps this compositing behavior. The C# slider's focus palette
  switches native options at the accepted focus transition before listeners.
- `ot_scene_get_slider_thumb` reports `start` and `size` in half cells using the
  last observed **public** wrapper dimensions. Native paint uses its completed
  paint dimensions; public dimensions have a one-cell floor. A hidden, detached
  or zero-size track exposes an empty thumb. A measure-only solve can update
  `TrackBounds` without refreshing the public observation: if the track length
  and observed dimension disagree, `ThumbBounds` is empty until frame preparation
  refreshes it. Queries never run layout. The pin enters the mutation gate for
  this read, so it is unavailable in a native measurement callback. Thumb reads
  are also outside the managed recording callback's admitted query set.
- Thumb bounds apply native truncation after adding the local cell offset to the
  fractional paint origin. Drag and track presses translate screen cells back to
  that local track; ordinary `Bounds` and pointer `LocalPosition` keep their
  integer box projection. Two local cells can map to screen cell zero at a
  negative fractional origin. A thumb grab uses the later painted cell if both
  are in the thumb; a press at the start of the track can still reach Min.
- Use the standard `BeforeRender`/`AfterRender` recording hooks for decorations.
  A simple slider can opt into `SetRecordedBody(true)` to replace its body with
  `RenderSelf(RecordingSurface)` if it intentionally wants custom drawing. The
  old buffer override does not apply. A scrollbar's own recording hooks address
  its outer box; its native children paint in scene order afterwards.

## Scrollbar composition and interaction

- Two private `OT_SCENE_ARROW` nodes and one private slider track are composed in
  native Yoga and initialized on the owner before the scrollbar is published.
  `ShowArrows` stages both display records together. The track takes
  the remaining space along the orientation; its public bounds exclude the arrow
  slots. `StartArrowOptions` and `EndArrowOptions` are independent checked
  replacements (with separate reset). `TrackOptions` changes the track colors and
  optionally its virtual viewport. Neither arrow configuration can change direction
  or the scrollbar's value state. Tick/drag/keyboard updates all upload through the
  same native track handle.
- The checked arrow setter accepts text (the later comment and implementation
  in `opentui.h`/`context-abi.zig` implement copied UTF-8 despite the earlier generic
  comment about custom strings). The pin does not measure `OT_SCENE_ARROW` nodes
  or clip their body to their own slot. The C# options therefore expose a single
  `Rune`, rejecting controls and line/paragraph separators and validating its
  width through `ot_unicode_*` against the Session's current
  width method. Slots request one Yoga cell on the main axis and stretch on the
  other. A terminal capability change can change the effective Unicode width
  after option acceptance. Arrow text uses the ordinary native checked text
  path, whose opaque-background fast path can bypass partial inherited opacity.
  There is no C# glyph reflow, compositing or separate hit rectangle.
- The production router obtains the top native hit and keeps its internal part
  identity for the default press. Public hit, pointer, focus and capture identity
  stay on the scrollbar. The ABI can exclude only one exact native node number
  from the hit list during capture. This excludes the public bar's own box, while
  the track and arrow parts can still be the top hit. A hit mapped from the capture
  owner's own private part produces no self-drop. There is no lookup behind it.
- An arrow steps by current `ScrollStep` on press, then after 500 ms and every
  200 ms on the host `TimeProvider`. One-shot timers dispatch back to the owner,
  arm only after the previous callback returns, and don't catch up a burst of
  missed ticks. `ArrowRepeatEnabled = false` cancels the current repeat, while a
  later press still gives the immediate step. Release, hide, detachment, an
  unfocusable/disabled bar, removing arrows, disposal, disabling host mouse
  reporting, and host suspension/stop
  retire the hold. A callback already queued cannot adopt a later press. The
  same scene can start a new hold under a later host and its clock. The native
  pin's TypeScript arrows instead use viewport fractions.
- The only ScrollBox integration change is the ancestor keyboard dispatch seam
  (`TryScrollKey`). It lets a focused bar retain its ancestor fallback without
  requiring the unmigrated `ScrollBoxRenderable` source in the focused verifier.
  The old managed ScrollBox layout and demos remain #100.

## Verification

```sh
python3 native/FrameVerifier/verify.py
python3 native/SceneVerifier/verify.py
dotnet script --disable-isolated-load-context build.csx -- --native-ci --offline
```

`FrameVerifier` links the actual `SliderRenderableTests`, `ScrollBarRenderableTests`
and the `SliderDemo` sandbox entry point. Its default headless verification compares
retained native paint and hits with a scratch full repaint where applicable. Tests
drive real capture, focus, half-cell cells, clipping, atomic rejection and the manual
host clock. The standalone slider/scrollbar demo also renders in the source-linked
headless sandbox. The full test and sandbox projects still require the outstanding
0.8 library migrations; #104 remains the full cutover gate.

Observed on Linux x64 with .NET SDK 10.0.114 and the locked 0.8.4 library:
`FrameVerifier` passed 372 cases in each of JIT, trimmed self-contained JIT and
NativeAOT (31 slider cases, 14 scrollbar cases and the linked slider demo), plus
its existing real TTY/PTY checks. The scene, Session, owner, buffer, text and ABI
gates also passed their three-mode matrices. Offline native CI passed 155
acquisition assertions and verified the unchanged ABI 2 assets. Full test and
sandbox builds stop in the library at six pre-existing errors in standalone Yoga,
ScrollBox, Select and TabSelect. Logs: `/tmp/opencode/issue99/`.

The PR #157 review fixtures compare real painted cells and pointer grabs in both
orientations, reject recapture while a control remains unfocusable, and exercise
mouse reporting changes during a hold, pointer/focus/position callbacks, and a
raw report that publishes a due native frame before dispatch. The tests-only
baseline on `a29a081` reproduces the geometry, capture, mouse reporting and glyph
validation failures. `FrameVerifier` passed 385 cases and its TTY/PTY checks in
each mode; `SceneVerifier` passed 48 cases and its TTY check in each mode.
Review logs: `/tmp/opencode/issue99-review-fixes/`.
