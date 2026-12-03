# Native recorded paint and measurement — #91

Integration slice, not full library compatibility. Target: OpenTUI 0.8.4
`d4a2af24ba50636da5f222367f91746a1bf89644`, checked Context ABI 2, Linux x64.
Read with [ADR 004](../plans/004-native-scene-architecture.md), the
[#90 driver](CONTEXT-FRAMES.md), and the [custom-renderable guide](../Bbt.OpenTui/Renderables/README.md#custom-painting-and-intrinsic-measurement).

## Frame and callback contracts

- `Renderable` publishes checked hook flags with a nonzero increasing generation
  on each native registration change. Before/after surround the node's body;
  recorded self is an explicit opt-in (no method reflection) and **replaces**
  that body. Native selects the slots and playback order. The root cannot paint;
  use a child. Regular built-ins without paint hooks are not visited for managed
  paint. A phase with no commands emits no `SLOT` record.
- The existing #90 owner turn and attempt limits drive `ot_scene_frame_step_with_geometry`.
  `RECORD` is a whole-frame ticket, not a node request. Query count and copy one
  native slot snapshot; validate complete node identities/flags/generations against
  current managed registrations. Slot geometry and inheritance are native
  observations, not recalculated or stored as a parallel layout. Acknowledgement
  passes the previous request verbatim. `DONE`, the candidate snapshot, commit
  outcomes and delivery endpoint remain separate. All scenes are preflushed
  before each measurement-capable native call, as in #89/#90.
- `RecordingSurface` is owner-only and expires at **phase return**, even on throw.
  No plane, capture/read, resize, disposal or frame API is available. Direct native
  reads/writes outside approved read-only scene access are rejected during the
  callback. An inherited clip/opacity floor and stack reset between phases are
  supplied by native, not simulated. `Clear` and color matrices are whole-frame
  effects regardless of slot clip and opacity. Use signed absolute cell coordinates.
- Exact generated `SLOT`, `DRAW` (including scalar cells, fitted text and cropped
  compose), `STACK`, `GRID`, `PACKED`, `SUPERSAMPLE`, `GRAYSCALE`, `UNICODE` and
  `COLOR_MATRIX` records have 8-byte alignment and zero padding. Text and each
  title are at most 65,536 UTF-8 bytes. The writer checks exact padded length
  before growing storage, rejects above 64 MiB or overflowing arithmetic, and
  releases stream storage and strong resource roots after native consumption or
  cancellation. Compose requires a live same-Context buffer; it retains the
  actual facade until native returns, not just the handle. Recorded Unicode
  glyphs likewise retain their live, same-Context encoding; encode it before the
  hook. Span payloads are copied when the command is recorded; later edits to
  the input do not affect playback. Native validates clip-dependent input and
  other checked constraints (e.g. visible sample finiteness, grid glyph width
  and stack capacity) at playback. Playback rejection does not replace the last
  presented frame. See [buffer drawing](CONTEXT-BUFFERS.md#drawing-and-color-values-103).
  The hook cannot query effective custom stack entries, read span lines, encode
  a new Unicode resource, or change Session `RespectAlpha`.
- `BufferedRenderable` creates a separate owned `OptimizedBuffer` at positive
  prepared dimensions, binds it with `ot_scene_set_surface` on a custom node and
  redraws on native-selected `UPDATE`/size changes. Zero dimensions unbind it;
  reappearance rebinds it. In `DrawSurface`, cells are local and readable via
  checked owned-buffer capture; before/after still record to the frame. Native
  composes the surface, not a managed subtree. `FrameBufferRenderable` allocates
  at the explicit initial requested size, before attachment, and keeps accepted
  same-size content. Size-changing native resize clears the cells; draw again if
  needed. Do not resize or dispose a borrowed surface reference. Node/Context
  cleanup destroys the binding before releasing the owned buffer. As with any
  other owner registration, finalization only posts an opaque release obligation.
- `SetMeasureProvider` uses one static unmanaged Cdecl entry point and routes
  via the owner ledger using the complete handle, including generation. Provider
  lifetime belongs to the node; the ledger weakly references the node's provider
  state and clears it at node/Session/Context retirement. This is leaf-only;
  clearing does not restore overwritten native providers. `InvalidateIntrinsicSize`
  calls the checked mark-dirty path; a pure paint request does not invalidate Yoga.
  Callback reentry may read scene style, completed layout, text and provider state
  without flushing. Exceptions never unwind through native; the trampoline leaves
  the pin's initialized NaN fallback (native sanitizes to zero and retries a failed
  cached measurement), records the exception, and the driver rethrows after native
  returns and cancels any live attempt. No fallback cells are committed on that
  attempt. The pinned source does not emit the diagnostic described by the header
  for invalid user dimensions; no warning-delivery promise is made.

## Destruction policy and acceptance distinction

At the pin, `scene.zig` snapshots paint members by checked handle; `PaintList.next`
skips a stale member and its recording/hits. `scene-record.zig:play` skips only
`StaleHandle` from commands, including removed composition sources, and propagates
other errors. `context.zig:sceneSetSurface` retains the bound native buffer, which
is a separate lifetime rule from a stream that just names a handle. Pinned Core
`NativeScene.ts` and `zig.ts:NativePaintRecorder` also defer native releases
through playback (for example when `destroy()` is called on a drawn buffer);
that is **not** the same as destroying its checked handle before playback.
The pinned custom-renderable and native frame docs describe those different layers.

ADR 004 forbids ordinary disposal during recording, including borrowed renderer
facades. `RecordingSurface.RequestRetirement` is the explicit #91 exception:

- Validate a live non-root node in the exact Session (including its owned subtree),
  or a live independently owned buffer in the same Context. Bound or temporarily
  unbound node-owned surfaces cannot be retired independently. No Session, Context,
  renderer or other resource type can be targeted. Measurement remains read-only.
- During recording, requests only enqueue and deduplicate by identity. The current
  phase finishes; later phases of pending nodes/descendants are skipped. Later
  compositions from pending sources emit no command; earlier commands keep the full
  original handle. A built-in phase that decorates another node can qualify its commands
  against that target. A pending target suppresses the phase, including earlier commands
  removed after the last callback; other phases keep native order.
  If recording throws, is interrupted, or preflush fails before
  retirement starts, no intent is applied.
- Before acknowledging the exact ticket, the owner proceeds child-first through
  requested nodes, then requested independent buffers. There are no application
  callbacks in this interval. Only after native accepts each release is its
  managed identity and topology retired; destruction of a buffered node also
  releases its binding, then its owned buffer handle. The first failure stops the
  batch and cancels the attempt. Earlier accepted releases are not rolled back;
  rejected/unattempted independent targets are not treated as retired. Native
  skips the destroyed members, their hits, and commands naming stale sources.
- After commit consumes the draft (or on the error/cancellation path), send accepted
  nodes' captured cleanup, focus/capture and attachment notifications on the owner.
  Those attempts' DONE geometry notifications also wait until this checkpoint.
  Callbacks see retired nodes as disposed. Refocus requests from retirement callbacks
  run through the normal focus queue after delivery of the loss. If an active
  transition already latched a loss for the retired target, retain that earlier
  reason and listener delivery in the focus queue instead of a second `Disposed`
  loss; see [interaction](CONTEXT-INTERACTION.md#routing-and-focus-policy). Attempt
  independent notifications and virtual cleanup even if another handler throws. A
  playback failure plus a notification failure reports both. For standalone `Render`, a
  callback error may throw even after the frame was accepted; it does not retract the
  accepted commit. Hosted commits still raise `FrameAttempted`; an accepted frame's
  callback error is reported after its presentation outcome, or during host teardown
  if that outcome is still pending. Pending transport still obeys normal native
  controls: use `CliRenderer.Resize` to resize after hosted publication rather than
  low-level `Renderer.Resize`, which rejects while output is pending. Native reflow
  is scheduled on a later attempt.
- If an off-owner caller has already queued release of a retiring node's borrowed
  surface, the owner coalesces that release with retirement after dropping the binding.
  A release request alone is not proof of native destruction; any earlier composition
  must still name a stale handle when playback starts.

Public wrapper tests cover same-frame survivor presentation, subtree/hits,
source skip, normal disposal rejection, interruption by a hook exception and
sticky retirement/cleanup on playback and notification failures. A raw fixture
also verifies stale-member and stale-source behavior directly at the pinned ABI.

## Reproduce and review

```sh
dotnet tool restore
python3 native/AbiGenerator/toolchain.py
dotnet script --disable-isolated-load-context build.csx -- --native-restore --all-rids
python3 native/FrameVerifier/verify.py
python3 native/SceneVerifier/verify.py
python3 native/SessionVerifier/verify.py
python3 native/OwnerVerifier/verify.py
python3 native/BufferVerifier/verify.py
python3 native/TextVerifier/verify.py
python3 native/AbiVerifier/verify.py
dotnet script --disable-isolated-load-context build.csx -- --native-ci --offline
```

The existing frame gate links the production implementation, shared no-sleep
`HostedRuntimeDriver`, actual sandbox `DemoPaintSurface` and `RecordedPaintTests`.
It also compiles the modified sandbox host and runs the headless branches of
`DragDemo` and `RenderablesDemo`, asserting cells from both. A separate real PTY
fixture waits for the interactive drag panel, sends `q` through the terminal
input path, and checks alternate-screen and termios restoration.
The scene gate now runs the two adapted `RenderableTests` hook cases rather than
excluding them: an exception leaves the scene dirty and the next frame can draw
beyond the failed hook's clip/opacity; scoped surfaces expire and paint-time
invalidation survives. The prior #90 “RECORD unsupported” sentinel is replaced
with a real registration installed in UPDATE, checked request-limit cancellation,
and successful later playback. No test or golden was deleted.

Full `dotnet build Bbt.OpenTui.Tests` and `dotnet build Bbt.OpenTui.Sandbox` still
fail building the full library (standalone `YogaDimension`, legacy widget layout,
text/editor/selection and old `RenderSelf(OptimizedBuffer)` overrides). The latter
signature is intentionally incompatible; downstream widgets need their native
migrations, not a dormant fake overload. No full xUnit/MSTest, sandbox `--check`,
TTY demo, packaging/consumer or full `--ci` pass is inferred. #104 remains the gate.

Observed on Linux x64 / .NET SDK 10.0.114, in each of JIT, self-contained trimmed
JIT and NativeAOT: FrameVerifier **77 cases** (plus the real DragDemo PTY in
each mode), SceneVerifier **48 cases**,
SessionVerifier **177 assertions** (plus its stdin and stdout PTY fixtures),
OwnerVerifier **169 assertions**, BufferVerifier **589 assertions**,
TextVerifier **38 cases**, and the ABI verifier passed. Offline native CI passed
its **155 acquisition assertions**, zero fixture HTTP requests and ABI 2 smoke.
Logs are under `/tmp/opencode/issue91-*.log`. The full builds stop in the library
before their tests/demo executables are available.
