# Native scene frame driver — #90

Integration slice against OpenTUI **0.8.4**, `d4a2af24ba50636da5f222367f91746a1bf89644`,
checked Context ABI 2. Read with [ADR004](../plans/004-native-scene-architecture.md),
[#88 Sessions](CONTEXT-SESSIONS.md), [#89 scene nodes](CONTEXT-SCENE-NODES.md),
the [#92 interaction contract](CONTEXT-INTERACTION.md), and the [host guide](../Bbt.OpenTui/Runtime/README.md).

## Native authority and host callbacks

`CliRenderer` reserves exclusive frame execution synchronously at `RunAsync`.
Owner-side startup rejects a still-retained low-level draft before attaching
callbacks, input or terminal setup. A low-level commit admitted on owner before
reservation can finish; later public commits reject without consuming the draft.
Disposal can still cancel it. An already-accepted presentation is not a draft:
startup can wait for that endpoint without claiming it as the host's frame.
Setup/dispatch, frame callbacks, native preparation, geometry and frame events
execute on the **existing** `ResourceContext` owner. No UI thread, blocking host
loop, extra Session or parallel layout/paint/hit authority is created.
`new CliRenderer(renderer)` borrows the renderer's canonical scene on its
existing Session, creating the managed facade there if needed. An explicit
`RenderContext` must use that **exact same Session**. Disposing a borrowed host
or renderer facade does not retire the scene; explicit Session close retires
it on the owner before closing the native Session. An unblocked memory host
makes its initial attempt before queued application callbacks; delivery is not a
startup barrier. Checked tree access retains #89's dispatch behavior. Use
`Post`/`InvokeAsync` for application state and compound operations. The latter is
inline on owner while accepting; its task acknowledges the callback, not output.

- Synchronous frame callbacks run once before each preparation attempt (as in
  pinned Core's `renderer.ts:loop`), in registration order while still eligible.
  They are not per-node native `UPDATE` requests. Protected lifecycle registration
  publishes a real `UPDATE` hook. `OnLifecyclePass` is selected by native at most
  once per node per attempt; Yoga may have already solved. Native may skip hidden
  or non-visible members. Neither registration nor subscribing to frame events
  requests continuous frames; live leases and `Start` do. A host's live leases
  and callbacks belong only to its own run, even when another host is constructed
  over the same borrowed scene. Scene/node leases retain their scene lifetimes.
- [Shared animation (#109)](../Bbt.OpenTui/Runtime/README.md#shared-animation-clock)
  uses the same scheduler and owner. Tickers and one-shot callbacks run before
  native preparation and share the existing pacing and presentation barriers.
  A native `UPDATE` observation also enrolls opted-in nodes for later ticks;
  it does not replace `OnLifecyclePass` or add a managed geometry walk.
- [Post-process callbacks (#110)](CONTEXT-POST-PROCESSING.md) read or transform
  the native `DONE` draft before submission. A callback failure cancels the draft
  and reports `PostProcessFailed` after lease cleanup; a later attempt can proceed.
- [Rendering diagnostics (#111)](CONTEXT-DIAGNOSTICS.md) expose host attempt and
  native presentation work, scheduler state, and the Session's checked overlay.
- `RESIZE` uses the native request's separate PAINT observation (or a checked
  native layout read). `LAYOUT_CHANGED` is a root hook and follows a native Yoga
  solve; registered geometry listeners receive changed native paint rectangles.
  Update the cached observation before notifying. `DONE` synchronizes the remaining
  bounds, including changes without a native geometry request (e.g., a transform
  with no solve or leaving the layout). Mutations at this last point affect a
  later frame. If a callback changes topology or visibility, stop dispatching
  that observation, including later handlers on the same node and the remaining
  nodes in a batch. The native attempt continues, and later checked observations
  can deliver fresh bounds. No cross-node update/resize/geometry ordering is promised.
  `MeasureLayout` still only synchronizes cached observations, without events.
  [Native scroll boxes](CONTEXT-SCROLLBOX.md) use `SCROLL` requests for offset
  observations and `AfterLayout`; unsubscribed scroll children read paint bounds
  on demand rather than participating in the DONE sweep.
- Use `ot_scene_paint` with no hooks; otherwise use checked
  `ot_scene_frame_step_with_geometry`. Each step preflushes **all open scenes on
  the owner** before entering native; no flush or mutation inside a measurement
  callback. Host callbacks run between native calls, not inside Yoga. Keep the
  full returned request unaltered until acknowledgement; geometry never becomes
  part of the ticket. Each call refreshes the excluded hit token after preflush.
  Capture changes after paint leave work dirty to repair the next native hit list.
  Registration uses strictly increasing native generations,
  and removal/disposal retires hook delivery. Prepared work may require more than
  one follow-up. Default bounds are 8 layout rounds / 65,536 host requests
  (smaller positive internal test limits); `OT_LAYOUT_LIMIT` and
  `OT_FRAME_REQUEST_LIMIT` end the native attempt without presenting.
- Stop, pause (even pause→resume within one preparation), callback failure and
  abandoned drafts cancel a retained attempt with `ot_scene_frame_cancel`.
  Cancellation does not undo accepted mutations or observations. Native may
  already have canceled an accepted failing step; only that stale cleanup
  outcome is tolerated. Recursion into same-scene frame submission or measurement
  during preparation is rejected. Synchronous owner shutdown/join is rejected;
  call `Stop` and await outside the owner. Native measurement/writer callback
  admission remains stricter than managed preparation callbacks.

## Admission, delivery and demand

`FrameAttempted` reports `Rendered` (`PRESENTED`), `Pending`, `Skipped` and
`Failed` at checked commit, including no-byte commits. `FrameRendered` means
**delivered** and uses the same ID/elapsed and `Rendered` status; skipped/failed
commits have no corresponding event. This resolves the earlier ADR naming in
favor of #90's presentation-endpoint requirement. Before-commit failures and
cancellations are not reported as commits. Apart from the recoverable post-process
failures above, callback exceptions fault `RunAsync`; observe a rejection or
execution failure in `InvokeAsync` through that task.

The endpoint belongs to the frame, not the whole Session queue. The retained
snapshot/hits become visible after delivery of the frame's bytes (including an
unchanged frame's zero-byte endpoint), even if later output is blocked or fails
before the host's queued notification runs. A
`PENDING` commit does not clean the scene early; subsequent mutations and explicit
preparation-time requests remain pending for a later attempt. Low-level
`FrameSubmission.Presentation` is independent of the host. Pause does not stop
pumping or suppress delivery of already accepted frames; Stop ends that host's
observations but does not cancel accepted transport work or claim delivery.
Host resize requests during native preparation or presentation coalesce to the latest
size. Apply it once the native ticket is no longer retained and the presentation has
settled, including completion of the hosted `FrameRendered` callbacks. A pause that
cancels preparation applies the size without waiting for output progress. Apply before
another attempt; `Resized` reports applied dimensions, not each input report. Stop
drops an unapplied size without changing the Session's accepted transport work.

The existing Session pump still owns all transport and deadline decisions (AGAIN
posts a fair turn; OUTPUT_PENDING waits for progress; WAIT_UNTIL uses its native
deadline; IDLE never polls). The scheduler observes output progress/presentation
through a weak owner-side wakeup, not another pump timer. Managed Stream
write/flush still run **off owner**; the native ACK and application presentation
event run on owner. A skipped outcome consumes the draft and keeps dirty work.
Retry a fresh draft **only** after a delivered prefix, at `TargetFps`; another
skip waits again. There is no periodic queue probing when the writer is blocked.
A failed commit reports `Failed`, leaves dirty work and faults the run without
automatic retry. Attempt pacing does not catch up in bursts, and a static clean
tree needs no frame timer. Owning memory hosts keep the Session/tree until
disposal; a stopped borrowed tree can be reused with its original Session.

## Paint mutation: pinned native behavior vs. managed policy

The pinned `opentui.h` step contract and `scene.zig:frameStep`/`paintRecorded`
freeze prepared members, geometry, clipping, opacity and sibling order during
`RECORD`. `NativeScene.ts:advancePaint` collects slots and flushes staged writes
before acknowledging with the exact ticket. As shown in upstream `native/core`
and `rendering-pipeline`, text and color (even on an earlier paint member) can
land in that **same** frame. Layout, translation, opacity, z-order, insertion,
hide and reparent affect preparation for the **next** frame; destroy is an
exception: native skips the destroyed member's drawing/recording/hits now.
Changes are not atomic application transactions. There is no framebuffer access
or root paint hook in `RECORD`.

ADR004 deliberately requires a **stricter managed rule**: no direct application
tree/style/property/disposal mutation while recording. `RequestRender` is for
later work. Use frame/preparation callbacks for general same-frame mutations.
[#91](CONTEXT-PAINT-HOOKS.md) consumes `RECORD` and permits only an explicit,
queued retirement exception: checked destruction before playback skips stale
identities, with notifications deferred until commit or cancellation.

## Tests and limits

`python3 native/FrameVerifier/verify.py` source-links exact production code, the
shared headless driver and the actual `FrameSchedulingTests` / `LifecycleTests`
methods. No mocked geometry, injected commit result, stand-in API, or wall-clock
sleeps. Gates run JIT, trimmed self-contained JIT, NativeAOT and the unchanged
real-TTY memory isolation test. CI: `native-frame-driver-contract`.

Reviewed original assertions: the phase tests no longer assume pre-Yoga node
updates, cross-node order or a single follow-up solve; pinned native text padding
uses a box parent as in #89. Owner-side scene disposal replaces the old disposal
inside paint assertion with join rejection plus recovery; paint-only assertions
are not claimed until #91. The paint-boundary synchronization/invalidation tests
now park or request work in real native preparation, not at a fake paint hook.
The two synthetic `Skipped` tests now fill real native output capacity and require
delivery before retrying. Pause/resume inside the active callback abandons that
attempt with no commit ID. Shared driver `Frames` are now presentations;
`Attempts` records commits. Dispatcher quiescence is **not** a transport fence.
See [#95](CONTEXT-HEADLESS.md) for the idle and native verification contract.

The owned legacy terminal adapter still uses the existing decoder/source, requests
checked Session setup on run, waits for readiness, and closes/restores that owned
Session before releasing the input lease. If the graceful close times out or fails,
the host reports the error and requests native transport cancellation on the owner.
Cancellation abandons remaining restoration (it is not successful restoration).
Keep the input lease until the old Session is retired, including waiting for any
copied Stream write and flush that already started. If the fence cannot be
established, do not release input. The shared manual-clock driver can advance
armed native close deadlines even after host dispatch stops; it does not advance
an arbitrary timeout to turn a blocked writer into a normal close.
This describes #90's disposal-only host. See the [terminal lifecycle guide](../Bbt.OpenTui/Runtime/README.md#terminal-lifecycle-and-test-seams)
for #93's in-run suspension/resumption and protocol gate. The full test project and sandbox remain blocked on
retired standalone Yoga types and legacy widget overrides; do not weaken or
replace legacy full `--ci`, `verify-host.py`, sandbox or #104 cutover checks.

For #93, the same source-linked verifier runs the actual `HostedProtocolTests`,
`HostedInputTests` and `HostedTerminalLifecycleTests` in JIT, trimmed JIT, and
NativeAOT. It invokes `native/verify-host.py` against the actual sandbox
host, keyboard and protocol diagnostic sources (`cancel`, `fail`, `input`,
`input-delayed`, `input-invalid`, `protocol`, with the original assertions),
plus separate PTY checks for main screen, suspend/resume, SIGTERM, hangup and
broken stdout. No subset is used by the default full `verify-host.py` invocation.
The five `menu*` cases, `editor`, and the repeated `unicode-early-stop` and
`diagnostics-early-stop` cases remain part of the full sandbox cutover gate.

### Local verification (Linux x64/glibc, .NET SDK 10.0.114)

- `FrameVerifier`: **57 cases each** in JIT, trimmed JIT and NativeAOT, with
  real-TTY isolation in all three modes. Includes the unchanged bordered tree
  (`Hello` → `Ready`, then zero bytes), both native limits and recovery, real
  queue pressure, endpoint vs. later blocked bytes, off-owner Stream flush,
  cancellation during preparation, queued invocation cancellation, and sibling
  preflush on repeated native measurement. Review regressions include capture
  release during UPDATE and DONE, detached/reparented geometry peers, whole-frame
  RECORD cancellation, preflush prefix recovery, a one-byte drain budget with
  failures before and after the endpoint, coalesced/discarded resize, retained
  draft admission, borrowed host registration isolation, exact close deadlines,
  and writer/Stream restoration timeouts. Follow-up regressions isolate native
  LAYOUT_CHANGED and RESIZE delegate delivery after detach/reparent, and exercise
  resize during UPDATE, pause/stop, startup behind external output, and during and
  immediately before hosted presentation notification.
  `/tmp/opencode/issue90-geometry-resize-frames.log`.
- `SceneVerifier`: **46 cases each** in the same three modes, plus real-TTY
  isolation. `SessionVerifier`: **177 assertions each**, with real-TTY isolation,
  untouched stdin sentinel, and real stdout PTY delivery/restoration/failure.
  Logs: `/tmp/opencode/issue90-geometry-resize-scene.log`, `/tmp/opencode/issue90-geometry-resize-session.log`.
- `dotnet script --disable-isolated-load-context build.csx -- --native-ci --offline`:
  **155 acquisition assertions**, zero fixture HTTP calls, locked native asset,
  export, source and ABI 2 checks passed. `/tmp/opencode/issue90-native-ci.log`.
- Full test and sandbox builds both reached ABI verification and failed in the
  unmigrated library (`LayoutTree.cs` `YogaDimension`; legacy render, geometry,
  selection and bounds overrides). No full test assembly, sandbox executable,
  interactive host PTY check or full `--ci` pass is claimed.
  Logs: `/tmp/opencode/issue90-fixed-tests.log`, `/tmp/opencode/issue90-fixed-sandbox.log`.
