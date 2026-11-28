# Session-backed scene nodes — #89

Integration slice, **not a complete library migration**. Target: OpenTUI 0.8.4,
`d4a2af24ba50636da5f222367f91746a1bf89644`, checked Context ABI 2. Read with
[004](../plans/004-native-scene-architecture.md), [ownership](CONTEXT-OWNERSHIP.md),
[buffers](CONTEXT-BUFFERS.md), and [Sessions](CONTEXT-SESSIONS.md).
The follow-up [frame driver](CONTEXT-FRAMES.md) adds preparation callbacks and hosted pacing.

```csharp
using RenderContext scene = new(20, 6); // inert memory Session; default constructor is 1 × 1
BoxRenderable box = new(scene) { Border = BorderSides.All, Layout = new() { PaddingHorizontal = 1 } };
TextRenderable text = new(scene) { Content = "native: é界" };
box.Add(text);
scene.Root.Add(box);
FrameSubmission frame = scene.Render();
CellFrame? delivered = await frame.Presentation;
CellRect bounds = text.Bounds;
```

`RenderContext` binds identity to the **existing #88 Session root** through
`WithScene`. `new RenderContext(owner, width, height)` borrows an explicit
Context while owning its own Session. Use `new Renderer(scene.Session)` for a
same-Session output facade; a foreign renderer cannot render the scene, even
when its Context matches. `Session.ResizeRenderer` controls the viewport. No
terminal setup, stdin, pacing, recursive managed painting, managed hit grid,
standalone Yoga tree or scene-in-a-second-Session participates. Offscreen work
uses a checked DONE `FrameDraft.CopyTo` into a same-sized, same-Context owned buffer (native
copy, not drawing into the destination's stacks), followed by explicit native
composition if needed. There is no legacy `Paint(OptimizedBuffer)` traversal.

## Identity, observation, and paint

- The root is reserved native number 1. Each other renderable has a distinct
  immutable native number and a complete Context/slot/generation registration.
  `Id` need not be unique; lookups use logical child order, object identity and
  ordinal string equality. `Children` returns a read-only membership snapshot
  (not a live wrapper around the owner-thread list).
- Native acceptance precedes logical publication. Add/InsertBefore use one
  checked move with an index **after removing the child from the old order**;
  an invalid anchor, index, cycle, leaf or foreign Session rejects before move.
  `Remove` passes NULL parent; descendants retain their parent and native state.
  Dispose destroys descendants first, then their node; the Session owns the
  native root and also bulk-destroys any surviving detached nodes. Explicit tree
  disposal attempts independent cleanup even when an application notification fails.
  Disposing the exposed Session alone does not dispose the managed tree; dispose the
  render context while the Context owner is still alive for its cleanup and events.
- Setup calls dispatch synchronously to the existing OS thread. Attachment,
  focus, and eligibility cleanup run on that owner with the accepted logical
  state visible. Focus and input handler state remain C# policy; see
  [#92](CONTEXT-INTERACTION.md) for hosted routing, native focus mirroring and link
  queries. [#97](CONTEXT-TEXT-NODES.md) adds explicit native text-local selection; cross-widget
  selection remains deferred. `HitTest` uses the **presented** native token, then rejects
  detached/disposed/ineligible identities; it does not speculate about another
  target behind a stale native hit.
- `Layout` is an immutable **requested** complete replacement. Absent values
  reset explicit native edges/gutters. `MarginHorizontal/Vertical` and
  `PaddingHorizontal/Vertical` are real Yoga axis edges; explicitly set physical
  edges take precedence. `PositionType.Static` is the pinned Yoga static mode.
  `TranslateX/Y` use finite doubles, bounded by `float.MaxValue` as native requires.
  Opacity, display, z-index, clipping, border widths and painting are native.
  In particular equal-z order is **attachment** order, not Yoga index order.
  Same-parent reordering doesn't change paint order; detach then attach does.
- `GetLayout(Public)` reads native local public geometry (minimum one cell on
  prepared dimensions) and accepted screen composition; `Yoga` reads all six
  raw Yoga values and zero screen coordinates; `Paint` reads native paint geometry
  or its native solved fallback. Queries do not solve. `Bounds` is a cached copy
  of completed native PAINT observations from DONE or a successful explicit
  `MeasureLayout`. It does not update just because a requested style, attachment
  or transform changed; a subsequent observation clears detached bounds. Its
  integer projection uses native paint's truncation, not managed rounding or
  adding parent offsets. Paint/presentation failure does not imply a rollback
  of a completed native solve; `Bounds` is not a presentation fence.
  [#100 scroll descendants](CONTEXT-SCROLLBOX.md) without geometry subscribers
  use an on-demand native paint observation (including the native solved fallback
  outside the paint membership) instead of joining an eager per-row readback.
- Native `OT_SCENE_TEXT` owns layout measurement, wrapping, view preparation,
  graphemes and cells. `TextNode` is just inline content/style metadata; plain
  and styled UTF-8 go to the native body. Text options and box details without
  a property record use their own checked setters after flushing their scene.
  **Pinned difference:** `scene.zig:prepareView` sets native text viewport width
  and height from the **border box**, and native text paint starts at the box
  origin. Yoga still includes padding in measured height. The old 8×6 padded
  text case expected `hello` at `(1,1)` and got `orld ` there instead; native
  output has `hello` at `(0,0)` and `world` at `(0,1)`. Use a native padded
  `BoxRenderable` parent to inset the painted text and get the old 4→3 total
  height on resize. No C# padding subtraction or viewport repositioning is added.
- [Native sliders and scrollbars (#99)](CONTEXT-SLIDERS.md) use the native slider
  and arrow bodies, with checked options and the host's capture and repeat policy.

### Native boxes (#96)

`BoxRenderable` uses `OT_SCENE_BOX`. Its paint properties set the native side
mask, style, fill and colors; `ot_scene_set_box_details` replaces both titles,
their alignments, the optional title color and optional custom glyphs together.
There is no managed layout or drawing fallback. Native reserves a cell for each
enabled side even if its color is transparent. For subclass paint, the #91
before/after hooks still surround the native body; `SetRecordedBody(true)`
explicitly replaces it with `RenderSelf(RecordingSurface)`.

- `CustomBorderChars` is a nullable, immutable `BorderCharacters` value with
  eleven named `Rune`s in native order. Unlike the TypeScript string slots, C#
  requires a single scalar rather than taking the first scalar of a string;
  use `new Rune(' ')` for a blank. Controls are rejected before upload; the
  pinned native validator checks one-cell width, including on junctions that
  the box body does not draw. `null` clears the override without changing the
  built-in style, sides or titles. Assigning custom glyphs does not enable sides
  (like the TypeScript setter, unlike its constructor options); set `Border`
  explicitly in a C# object initializer.
- Assigning `BorderColor` or `FocusedBorderColor`, or changing `BorderStyle`,
  enables all sides if none are enabled; an existing partial mask is preserved.
  Setting a style when sides are disabled also enables the border, even if the
  style value is unchanged. A style write that takes effect clears custom glyphs;
  reassigning the current style with sides already enabled is a no-op. To clear
  unconditionally, assign `CustomBorderChars = null`. Style and width changes and
  the glyph reset use one native record. Each border color and its side mask also
  use one record. These setters flush preceding staged properties and publish
  only after the isolated record is accepted. Unlike the upstream TypeScript
  setters, they do not publish a requested value before native acceptance.
  `Border`, `BackgroundColor` and `ShouldFill` retain the staged contract below.
- `FocusedBorderColor` is a typed `Color`, defaults to `Color.Rgb(0, 170, 255)`,
  and can be reset by assigning that value. It does not change `Focusable`.
  Native selects the focused color for a focusable box on the accepted focus
  path, including a focusable ancestor of the target. `TitleColor = null` uses
  the active border color; an explicit color is independent of focus.
- Titles paint only on their enabled edge and only if the native single-row
  text fits with four spare columns. Native measures display columns and
  handles controls and clipping; no managed truncation is used. Empty and null
  both remove the painted title. Each title is bounded by 65,536 UTF-8 bytes.

`FrameVerifier` source-links `NativeBoxTests` and `GoldenTests`, with default
native retention verification via the [#95 driver](CONTEXT-HEADLESS.md). It
checks composed cells, focus repaint without managed draw, and presented band
and zero-damage work. `SceneVerifier` still runs the existing box layout/title
and recording-phase cases. The locked library, existing snapshot baseline and
full #104 cutover gate are unchanged.

## Flush and correction

Style writes and visual patches share one FIFO record stream per Session; no
last-wins coalescing can reorder overlapping shorthand/physical writes. Complete
style validation occurs before any record is queued. Native batches use checked
headers, native byte order, zero padding, and at most 4,096 records/call; the
accepted count is in **records**, not bytes. Every acknowledged prefix stays
applied. A record-local rejection (`INVALID_ARGUMENT`, `WRONG_KIND`, `STALE_HANDLE`)
is reported once as `ScenePropertyException` (node number, property, count, native
status/identity); recovery explicitly discards **that exact rejected record**, not
its node, not another visual field, and not the unapplied suffix. Requested
getters do not silently become accepted-state getters. Stage a valid replacement
to correct the requested value; accepted native state retains the preceding
write until correction. Non-record-local failures fault the stream and preserve
the failed head and suffix, rather than silently painting them. `RetryProperties`
explicitly retries; node/Session disposal discards their pending writes.

Every production frame step and measure-only call flushes **all open scenes on
that Context**, including those not being solved. In a native measurement callback
only reviewed checked scene reads may reenter: no flush (even empty), mutate,
dispose, subscription update, or nested solve. A captured callback failure is
surfaced after native returns, before publishing a managed observation or committing
the fallback draft; cleanup failures remain visible. The focused test registers a
real checked provider as a fixture; this does **not** introduce a public managed
provider registration API or change standalone `LayoutTree`/`LayoutNode` ownership.

## Verification and remaining work

```sh
dotnet tool restore
python3 native/AbiGenerator/toolchain.py
dotnet script --disable-isolated-load-context build.csx -- --native-restore --all-rids
python3 native/SceneVerifier/verify.py
python3 native/SessionVerifier/verify.py
python3 native/BufferVerifier/verify.py
python3 native/OwnerVerifier/verify.py
python3 native/AbiVerifier/verify.py
dotnet script --disable-isolated-load-context build.csx -- --native-ci --offline
```

`native-scene-node-contract` compiles exact production sources and exercises
the actual applicable `RenderableTests` methods and the shared `SceneHarness`
in JIT, trimmed self-contained JIT and NativeAOT. It also runs the unchanged real
headless TTY gate. `SceneLayoutMutationTests` exercises the hosted equivalents
of detached ownership, invalid replacement/reset, measurement failures/reentry
and provider-clear invalidation; it is not a substitute for the separate
standalone `LayoutMutationTests`. It places an actual native color rejection
in the second flush batch, observes the applied prefix before suffix retry,
and verifies cell output and presentation counts. It checks real native stale
handles after scene disposal while another Session keeps the Context alive.
Run the retained legacy padded-text assertion with `SceneVerifier --legacy-text-padding`
to reproduce its known failure; the default gate runs the explicit pinned
oracle and native-box composition test instead. The two borrowed-buffer hook
tests originally deferred here now use the [#91 write-only recording contract](CONTEXT-PAINT-HOOKS.md)
and are included in this verifier.

`LayoutTree`/`LayoutNode` remain a separate standalone API/source, not a hosted
layout facade. Their checked 0.8 bridge migration, raw/standalone coverage versus
public `LayoutMutationTests`, and preservation of styled roots/computed padding/
fractional borders remain separate work. This slice does not add aspect ratio
or list layout. This original #89 slice deferred geometry notifications, hosted frames,
pacing, recording, terminal host/input and view-backed widgets. See the follow-up
guides for current status: [frames](CONTEXT-FRAMES.md), [hooks](CONTEXT-PAINT-HOOKS.md),
[input](CONTEXT-INPUT.md), and [scene text](CONTEXT-TEXT-NODES.md). `TextRenderable`
and `TextBufferRenderable` share `TextFlowRenderable` but only the bound native view
exposes a standalone document/view, custom tab width or arbitrary-width measurement.
Unmigrated widgets
still need migration; their tests and full sandbox have not been made to compile by
introducing no-op/throwing compatibility APIs. Full `--ci` and [#104](https://github.com/moutansos/opentui-dotnet/issues/104)
remain the cutover gate. This document is not demo, package, full-test or full
build success evidence.

### Observed results (2026-11-19)

Linux x64/glibc, .NET SDK 10.0.114, exact locked native 0.8.4:

- `python3 native/SceneVerifier/verify.py`: **25 cases each** in JIT, trimmed
  self-contained JIT and NativeAOT; headless real-TTY check passed in all three.
  In addition to the original behavior cases, this includes an actual rejected
  native move (host-measured leaf) with unchanged logical topology/notifications,
  and a throwing attachment observer during disposal with real stale nodes and
  a surviving independent Session. `/tmp/opencode/issue89-scene-final.log`.
- Session, buffer and owner commands above: **177**, **589**, **167** assertions
  respectively in each of their three modes, plus the Session verifier's real
  PTY and untouched-stdin gates. ABI verifier: layout/signature/callback and
  standalone raw Yoga matrix, lock/generator checks and loader negative cases,
  JIT/trim/AOT passed. Logs: `/tmp/opencode/issue89-{session,buffer,owner,abi}.log`.
- `--native-ci --offline`: **155** acquisition assertions, zero fixture HTTP
  calls, lock, asset and generated ABI checks and ABI 2 smoke passed.
  `/tmp/opencode/issue89-native-ci.log`.
- `dotnet build Bbt.OpenTui.Tests -c Release --artifacts-path /tmp/opencode/issue89-full-tests-build`
  and `dotnet build Bbt.OpenTui.Sandbox -c Release --artifacts-path /tmp/opencode/issue89-sandbox-build`
  reached generated ABI verification and failed during full library compilation:
  the pre-existing retired `YogaDimension` imports and deferred widgets' legacy
  `RenderSelf`/`SynchronizeBounds`/selection overrides. No standalone public test
  assembly, sandbox/demo/PTY, consumer, full `--ci`, or package pass is inferred.
  Logs: `/tmp/opencode/issue89-{full-tests-build,sandbox-build}.log`.

### PR #143 review regressions

- Inline edits, styles and structural changes build candidate uploads without
  publishing topology or changing caches. They flush prior properties and
  publish only after the checked upload accepts. Cross-flow moves upload the
  destination before removing source text. If the source setter subsequently
  fails, restore the destination; if restoration also fails, preserve both
  errors and retry the owned restoration at the next flush boundary before
  allowing a frame/solve. Tests exercise real destination rejection from an
  inherited invalid packed color; they do not inject allocator failure into
  the compensating upload.
- Context-wide preflush checks the native lifecycle of Sessions with queued
  properties. Closed, closing, cancelled or failed Sessions do not block a
  sibling's frame or measure. Their queued properties are retained for own
  explicit access/retry or disposal. Unexpected native status and genuine
  open-scene property rejections continue to surface.
- Shutdown sweeps all tracked nodes, including nodes detached by a disposal
  observer. Reentrant focus and attachment notifications follow the accepted
  structural tree and do not publish superseded gains or ancestor detachments.
  An accepted hide invalidates and notifies even if cleanup throws; nested
  visibility changes stop obsolete cleanup walks. Protected registrations
  marshal setup to the owner and reject changes during measurement. Releasing
  an already retired registration is harmless after shutdown.

The ten new regression cases all failed with the original 25 still passing
when the expanded test sources were built against an untouched archive of
`4a43726` (`/tmp/opencode/issue89-review-baseline-5o8E3G/baseline-results.log`).
`python3 native/SceneVerifier/verify.py` then passed **35** cases in each of JIT,
trimmed JIT and NativeAOT, including the real headless TTY run in each mode
(`/tmp/opencode/issue89-review-fix-scene.log`). The affected shared production
gate `python3 native/SessionVerifier/verify.py` passed **177** assertions in
each mode, plus headless, stdin-isolation and real PTY checks
(`/tmp/opencode/issue89-review-fix-session.log`). These are not new full-build,
standalone Yoga, buffer, owner, ABI-matrix, or acquisition results; the previous
section records the initial #89 runs.

### PR #143 lifetime re-review

- Each node and host focus-gain subscriber is checked against the current
  target and pending loss requests. A queued loss suppresses remaining gain
  subscribers even if reattachment restores eligibility. A queued request to
  focus another target alone does not suppress a valid gain; it runs later in
  FIFO order and is revalidated then.
- Visibility notifications validate the actual ancestor path and revision
  stamps, so an ancestor hide/show cycle supersedes an older notification even
  if visibility returns to the same value. Attachment stamps are separate from
  visibility and Yoga order. A reorder within one parent raises no attachment
  event and does not consume owed ancestor attach/detach notifications.
- The first follow-up moved the external Session retirement check onto the
  owner turn. The subsequent teardown fix below handles both orders of queued
  cancellation and the managed obligations remaining after external retirement.

Against untouched `f38f189`, seven new cases reproduced the notification and
queued-cancellation defects; the eighth passed as a control proving that a user
`ObjectDisposedException` is preserved. The baseline log is
`/tmp/opencode/issue89-followup-baseline-rZrTsJ/baseline-results.log`.
`python3 native/SceneVerifier/verify.py` passed **43** cases per mode in JIT,
trimmed JIT and NativeAOT, with real headless TTY isolation in all three modes
(`/tmp/opencode/issue89-followup-scene.log`). The cancellation regression uses
real queued native retirement and a FIFO barrier for the already-retired case,
and verifies stale handles with a surviving sibling Session. No native pin,
shared Session source, or CI acquisition change was needed for this round.

### PR #143 Session teardown re-review

`CancelTransport` starts native close on the owner, but queues the retirement
pump separately. Scene disposal is an owner control operation, not an ordinary
Session operation. While the owner is alive, it walks and unlinks the managed
tree and releases managed resources in the open, closing, and already-retired
Session states. The native release ledger still decides whether each node
requires a native destroy call. Only the cleanup lane admits on-owner releases
after ordinary admission has closed; it does not reopen tree, style or frame
calls, and it preserves user cleanup errors and native callback phase guards.
Once the whole Context owner has stopped, no application cleanup is run off-thread.

The cancellation regressions explicitly park the owner and check FIFO admission
for `cancel → dispose → retirement pump`, and separately use an owner barrier
for `cancel → retirement pump → dispose`. Both check attached and detached
standalone buffers, exactly-once managed cleanup, structural unlink, stale native
handles and a sibling Session that still renders. Additional cases cover a
Context already rejecting ordinary admission and user-thrown
`ObjectDisposedException` during managed teardown of an already-retired Session.

Four cases reproduced against `72d7d9a` with only the read-only FIFO observer
added for the fixture (`/tmp/opencode/issue89-teardown-baseline-4Ivrx6/baseline-results.log`).
`python3 native/SceneVerifier/verify.py` passed **46** cases and real headless
TTY isolation in each of JIT, trimmed JIT and NativeAOT. The Session, owner,
and buffer verification commands above passed **177**, **167**, and **589**
assertions per mode, respectively; Session also passed the stdin sentinel and
real stdout PTY checks. Logs: `/tmp/opencode/issue89-teardown-{scene,session,owner,buffer}.log`.
