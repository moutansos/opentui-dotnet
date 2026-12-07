# Checked Session / renderer / ordered output — #88

Integration-only, **not a usable NuGet/high-level library migration**. The target
remains OpenTUI **0.8.4**, commit `d4a2af24ba50636da5f222367f91746a1bf89644`,
checked ABI 2, linux-x64/glibc. Generated 270-function ABI, standalone Yoga 52,
loader, lock, source/header/library hashes and acquisition trust roots are unchanged.
Read alongside [ownership](CONTEXT-OWNERSHIP.md), [buffers](CONTEXT-BUFFERS.md),
[diagnostics](CONTEXT-DIAGNOSTICS.md) and accepted [004](../plans/004-native-scene-architecture.md).

## One canonical group, explicit borrowing

`NativeSession` owns one actual transport, attached renderer and native scene root.
The root is created **before the first frame or other node**. It is the root #89
will associate with managed tree identity; no second Session/root, managed layout,
managed hit grid or recursive paint engine is introduced here. The internal
`WithScene` handoff uses this existing owner/Session/root. Scene registrations carry
the exact owning Session. Destruction retires precisely those tracked nodes,
including detached nodes, **only after native acceptance**. Unrelated resources and
stale-but-unreleased leases are never retired as Session children.

```csharp
await using ResourceContext owner = new();
await using NativeSession session = new(owner, 40, 4); // borrows owner
using Renderer renderer = new(session);              // borrows this exact Session
using OptimizedBuffer offscreen = new(owner, 12, 1);
offscreen.Clear(Color.Black);
offscreen.DrawText("é界", 0, 0, Color.White);
FrameSubmission attempt = renderer.RenderOnce(surface =>
{
    surface.Compose(offscreen, 1, 0);
    surface.DrawText("checked native frame", 0, 1, Color.White);
}, force: true);
CellFrame? delivered = await attempt.Presentation;
CellFrame saved = renderer.CaptureFrame(); // owned last PRESENTED cells
```

`new Renderer(width,height)` / `new NativeSession(width,height,...)` own one complete
ResourceContext/Session/scene/renderer group. `Renderer(owner,...)` owns its Session
but borrows the supplied Context. `Renderer(session)` borrows exactly that Session;
disposing that facade does not close it. A borrowed Context remains usable for
unrelated buffers after Session disposal. Foreign composition rejects, never
rebinds or copies pooled IDs. All native calls and errors run on #85's persistent
owner OS thread. Synchronous cross-owner dispatch remains forbidden.

## Deliberate API breaks: tickets, not naked framebuffer handles

Old `CurrentBuffer` / `NextBuffer` returning `OptimizedBuffer`, ownerless/uint buffer
constructors, `RenderOnce(bool)`, arbitrary `AddHitRegion` and managed hit clips are
retired. No throwing/no-op compatibility constructors or truncated IDs replace them.
Use `BeginFrame()` / `FrameDraft.Surface` or atomic `RenderOnce(draw,...)` instead.
`FrameDraft.CaptureEncoderComparison()` is explicitly **encoder comparison state**,
not a last-presented capture. `CaptureFrame()` has no implicit paint and throws
before any presentation. An owned `CellFrame` survives mutation, resize and disposal.

The direct API uses checked `ot_scene_frame_step_with_geometry` with a hook-free
real root, positive fixed budgets (8 / 65,536), the complete returned **DONE ticket**,
and frame-qualified checked buffer drawing. It does not fabricate host-hook
acknowledgements; lifecycle/recorded hooks and tree driving belong to #89/#90/#91.
The drawing surface cannot resize/destroy a Session-owned buffer. Views reject
after consumption, cancellation, resize or owner destruction. Native resize can
requalify storage under the same retained ticket, but the managed draft and its
surface stay invalidated: both capture and commit validate the active frame identity
and storage epoch on owner before accessing a lease or submitting native output.
Dispose the invalidated draft (cancellation does not require its old storage epoch)
and begin a fresh one to draw/commit again. A same-size resize keeps the epoch;
changing dimensions away and back cannot resurrect an old draft.

Capture uses #86's **same** `BufferCapture`: native resolved UTF-8/cell lengths,
four packed ushort color words, complete u32 attributes, continuation metadata,
width method/version/asset RID and [image placement tags](CONTEXT-IMAGES.md#scene-and-capture). No local grapheme/color
conversion is duplicated. The candidate is copied from qualified **NEXT before
commit** into a same-Context scratch buffer with `ot_scene_frame_copy_buffer`.
Only that offscreen copy is leased; both the lease and buffer are released before
submission, including all failure paths. A direct frame lease taints retention
in this pin; see [#95](CONTEXT-HEADLESS.md).

`ot_status` is checked separately from outcome. Explicit mappings preserve old
managed values (`Rendered=0`, `Skipped=1`) while adding `Pending=2`, `Failed=3`:

| Native outcome | Managed outcome | Ticket / presentation |
| --- | --- | --- |
| PRESENTED | Rendered | consumed, native endpoint already delivered |
| PENDING | Pending | consumed, await `Presentation` |
| SKIPPED | Skipped | consumed; completed-null presentation; fresh draft after pressure |
| FAILED | Failed | consumed; completed-null presentation; surface oversize/encoding failure |

An **error status** preserves the draft for retry, e.g. a held qualified lease
returns `OT_FRAME_BUSY`; release it then commit that same exact ticket. A successful
commit consumes it for **all four outcomes**. Never retry a consumed ticket.
Painting while an earlier accepted frame is pending can return `OT_OUTPUT_BUSY`;
that error is **not** relabelled Skipped. Oversize Failed never schedules a retry loop.

The separate presentation task is not dispatcher completion or commit admission.
Publication requires the expected native **frame_count** transition and a nonfailed,
noncancelled Session. Pending candidate cells/hits never publish early. Later control
bytes may remain queued after a frame endpoint: queue emptiness is not the fence.
Rejected/skipped/failed/dropped candidates are discarded. Native owns presented hits.

## Exactly one immutable destination

Choose one `SessionOutput` at construction; it binds once to one Session:

* `MemoryOutput(maxRetainedBytes)` — real copied `read_output` / `complete_output`.
  Internal memory delivery is acknowledged synchronously after the copy. Retained
  ANSI history is bounded (8 MiB default), not an unbounded log. Exceeding it fails
  transport rather than silently losing/replaying bytes. `GetMemoryOutput()` returns
  an owned byte copy, not native storage. `TakeMemoryOutput()` additionally clears
  that already-delivered transcript, without reading/ACKing native output again.
* `StandardOutput()` — checked `ot_session_drain_stdout`, no second host byte queue.
  A nonblocking descriptor can return zero; call `NotifyWritable` on real progress.
  **A blocking descriptor can block the owner**; a byte budget cannot impose a wall
  clock bound on a kernel write. The hosted `CliRenderer.CreateTerminal` instead
  uses the copied-output ticket path and a Linux stdout worker, so a stalled fd
  does not block the owner. A syscall that entered the kernel still owns its
  ticket/terminal lease until it returns; no global fd flags are changed.
* `ToWriter(SessionOutputWriter)` — checked synchronous native writer callback,
  explicit unmanaged Cdecl entry point/user data and #85 Writer callback-phase guard.
  Return the actually delivered prefix, zero for pressure, or -1 for failure.
  Native retains the suffix, never replays delivered bytes and never retains the
  callback, user data or span. Managed exceptions become -1, are captured, then
  reported **after native return together with its OT_OUTPUT_FAILED**. No span or
  native address may escape, and callback mutation/reentry rejects.
* `ToStream(Stream)` — copy bytes plus the **whole** native output ticket on owner;
  one in-flight write runs on an unsafe ThreadPool dispatch **outside the owner**
  (including its synchronous preamble), awaits `WriteAsync` **and `FlushAsync`**,
  then ACKs the exact ticket on owner. A successful Stream operation promises the
  entire supplied memory; use Writer for actual partial counts. This boundary is
  the supplied Stream's flush contract, not a claim of remote display/physical disk
  delivery. The Stream is borrowed and never disposed by Session.

No public manual-copy or alternate-drain escape hatch can mix strategies. Synchronous
partial writes schedule a fresh bounded turn; zero stops until `NotifyWritable`.
Stream cancellation is cancellation of **waiting**, not an invented delivery ACK.
A failed copied completion can itself return `OT_OK` while failing the Session;
the implementation obtains actual `OT_OUTPUT_FAILED` through the next native pump,
retains the original I/O exception, faults presentation/setup/close waiters and
stops without replay. An explicit transport-loss cancellation invalidates its
pending ticket; a returning in-flight worker does not ACK a cancelled/freed pointer.
Accepted host I/O is a managed destruction blocker even when native cancel would
otherwise make destruction eligible. The worker settles on owner before Context
destruction is permitted.

The [split-footer host](../Bbt.OpenTui/Runtime/README.md#split-footer-and-external-output)
can use checked `ot_session_post_stdout` on supported blocking stdout TTYs. It collects
the native writer's prefix on the owner, using the same Session pump and
presentation fence, and selects the hosted copied-output fallback only if no
bytes were consumed. The host reads descriptor flags before setup and uses the
cancellable copied-output route for `O_NONBLOCK`: the pinned writer can poll
indefinitely after `EAGAIN`. It does not change the flags. On the pinned ABI,
direct cancellation would abandon a
posted copy without joining it. The host defers that cancellation until the
copy settles instead of releasing the terminal lease early. `wait=1` is a
process-exit operation and is never used for ordinary shutdown. The native
writer pins its loaded image until process exit.

Split footer commits pass the full checked `DONE` ticket and same-Context
snapshot handles through `ot_session_render_split`. Detached scenes use
`ot_session_sync_detached` and copy their painted draft into an owned buffer
before canceling it, without ever presenting the detached scene. Normal frame
delivery publishes only footer cells/hits. Shutdown waits for older endpoints
and then uses null-ticket batches for queued snapshots, without publishing a
new footer draft. The host checks `frame_pending` first because the pinned ABI
can otherwise return `PENDING` for an earlier submission without accepting the
caller’s snapshots. Reset, offset and viewport transitions use `split_control`.

Options default to 4 KiB chunks / 1 MiB queue / 512 spans / 4 KiB reserved control,
8 pump work units, 16 KiB read/drain turns. These deliberately smaller managed
defaults are configurable, not a change to native storage/admission policy. Max
bytes is positive, a whole chunk multiple, and fits u32 chunks. Reserved control
rounds **up to whole chunks** and must leave an ordinary chunk **and span slot**.
Setup needs at least 4,096 rounded reserved bytes. Read/drain work is positively
bounded (up to 1 MiB); stdout drain minimum is four bytes. Capacity is not a total
Context/native memory budget. `WriteLimit` is the maximum atomic ordinary write
in an **empty** queue, not an observation of current available capacity.

## Memory has no implicit terminal/stdio work

Default attachment uses `_with_env` with an explicitly **empty copied environment**.
It does not inherit ambient terminal hints. Memory does not mean remote; choose
Local/Auto/Remote independently. `SessionRendererOptions.Environment=null` explicitly
selects basic `attach_renderer` and its separate remote boolean, not a managed
process-environment lookup; a supplied list
uses `_with_env` and exactly framed LE-u32 UTF-8 key/value lengths. Bounds (256 entries /
65,536 total bytes), NUL/empty/equals restrictions and duplicate-last-wins semantics
are retained. Native borrows these bytes for the attachment call only.

Construction performs no terminal setup, input read, terminal geometry discovery,
stdin/stdout mode acquisition or output. Dimensions are explicit accepted native
dimensions, not `COLUMNS`/`LINES`. `SetupTerminalAsync` is explicit and **must precede
the first accepted frame**; await it before rendering. `Renderer.CreateTerminal`
requests setup; await `renderer.Session.TerminalReady` before the first frame.
Terminal requests emit through the same chosen destination, including memory tests.
Capabilities are copied initialized checked records decoded by byte lengths;
flags, width/multiplexer/image/OSC52 values and accepted Kitty intent are preserved.
Kitty intent is not proof that the terminal enabled the requested mode.

### Terminal controls (#106)

The [public guide](../Bbt.OpenTui/Runtime/README.md#terminal-controls) describes
admission, memory behavior, and suspend/close. The pinned `session.zig:control`
stores cursor/pointer intent; `renderer.zig` owns when it is encoded, and
`scene.zig:maintainCursor` can replace the caret intent for a focused editor.
`ot_scene_get_cursor_state` returns normalized RGBA only. Title and background
reset use checked `ot_session_control`; program status uses that same operation
with the generated `ot_session_program_status` record and follows the native
OSC 7501 encoding. A positive `OT_CAP_PROGRAM_STATUS` is required by the managed
wrapper even though the pin's encoder does not require it. Notifications use the
actual admission flag returned by `ot_session_notification`. Both result paths
use the live native capability snapshot on the Context owner.

`TerminalControlTests` and the pending copied-output check use the production
headless driver; `native/verify-terminal-controls.py` drives the actual sandbox
demo on a PTY for supported and unsupported cases. Its separate memory check
compares native frame transcripts with and without the new controls, proves the
legacy cursor still reaches a memory frame, and checks zero external output and
untouched terminal modes and stdin on a real PTY. The PTY gate also compares
actual stdout frames before terminal setup. The borrowed host regression
checks the same uninitialized phase on both a synchronous writer and a copied
stream sink. These checks run in full `--ci`.
`native/FrameVerifier/verify.py` source-links the same tests and sandbox demo in
JIT, trimmed JIT and NativeAOT. `native/SessionVerifier/verify.py` covers the
low-level wrappers and output regressions in those three modes.

### Clipboard (#107)

The [checked clipboard service](CONTEXT-CLIPBOARD.md) adds host reads, writes and
clear plus ordered OSC 52 write and clear on this Session. The ResourceContext
owns the native host service and retires it before Context destruction.

### Palette, theme and pixels (#108)

See the [public host contract](../Bbt.OpenTui/Runtime/README.md#palette-theme-pixel-resolution-and-raw-input).
The host calls the generated `ot_session_control` operations for palette, theme
and pixel queries. The pinned `session.zig:validatePaletteQuery` accepts only
complete query-only OSC 4/10–17/19 packets, with the optional tmux DCS wrapper
restricted to OSC 4. The host bounds each packet by the checked empty-queue
`WriteLimit` and the ABI's 4 KiB limit; protocol timeout never stands in for an
output acknowledgement. There is no per-control delivery ticket at this level;
absent a matching reply, response windows start from a checked idle observation.
If a packet cannot fit even at idle, the host leaves those observations missing.
Existing capability controls keep arrival order and precede the query retry path.

`ot_session_set_palette_state` copies up to 256 literal RGBA entries with channels
0–255. A completed sweep supplies the full normalized table and a changed epoch
for native ANSI approximation, with a repaint through the usual host path. Palette
and theme parse BEL or ST-terminated OSC, `#rrggbb` or one to four hexadecimal
digits per `rgb:r/g/b` component, and one indexed color per reply. The host never
uses a terminal reply as native output payload. The checked pixel query uses
argument 0 so no additional DA1 competes with startup. The positive full-terminal
cell/pixel dimensions (or four zeroes to clear) go through
`ot_session_set_image_resolution`. Split-footer viewport size is not passed as
full-terminal geometry. Neither this call nor the report enables DEC 1016.

The reply state, timers, caches, native calls and events are driven on the existing
Context owner. `TerminalPaletteTests` and `FrameSchedulingTests` observe real
native ANSI fallback selection, resize ordering, capability precedence after
startup, partial/missing replies, cancellation and copied-output backpressure.
The `palette`, `palette-native` and `palette-shadow` cases in `native/verify-host.py`
answer actual native probes on a real PTY. They exercise delayed reply prefixes,
an unrelated OSC capability lookalike, semicolonless OSC and restoration through
the public sandbox. `FrameVerifier` runs these cases with the same production
sources under JIT, trim and NativeAOT.

## Pump, deadline, shutdown and collection

All public and shutdown pumps share **the owner's TimeProvider origin** and monotonic
u64 nanoseconds. `ResourceContext(TimeProvider,...)` supplies a deterministic host
clock. No new Stopwatch epoch at close, native sleeps, fixed 10 ms guesses or async-void
owner actions exist. One scheduler/timer per driven Session maps native results:
AGAIN -> fresh FIFO turn; OUTPUT_PENDING -> real transport progress; WAIT_UNTIL ->
one-shot TimeProvider deadline posting owner work; IDLE -> no polling; CLOSED -> settle.
The raw #85 participant still supports raw Sessions unchanged; when a production
driver is attached it delegates pumping instead of introducing a second timer.

Close **requests** restoration; it is not delivery. Normal `CloseAsync`/Dispose
continues ordered transport, native pumping and actual restoration before destroy.
Waiting is bounded (five seconds by default); timeout/cancellation retains native
ownership and the control seam.
The same total budget covers waiting for close-request **dispatch**, even when
the owner is inside a blocking synchronous writer/kernel call, and subsequent
pumps/destruction/join. The wait cannot interrupt that writer or claim delivery.
`DropOutput` is an **explicit deadline policy**:
it preserves any held copied prefix and remaining restoration work, never ACKs
the prefix or releases leases. `CancelTransport` is an **explicit loss/abandon-
restoration policy**, never restoration success. `PumpProcessExit` is only the
native process-exit fallback, not normal stop/disposal. There is no permanent
ProcessExit event handler retaining public facades. The [terminal lifecycle guide](../Bbt.OpenTui/Runtime/README.md#terminal-lifecycle-and-test-seams)
describes how #93 drives this pump for hosted setup, suspend/resume and run shutdown.

Non-BUSY asynchronous failures fault existing close generations; later explicit
cancel/recovery and a fresh close cannot convert old waiters into success. Failed
release/destroy does not retire identities or discard retry control. Borrowed
owners are not implicitly closed; owned Context close follows successful Session
destruction. Owner-thread and synchronous cross-owner joins reject.
Failure publication happens on the **same owner turn after native return**, not a
later asynchronous error post: even immediate same-turn cancel/recovery cannot
erase an existing ResourceContext close failure.

The owner, timers and shutdown participants retain independent state only, never
Session/Renderer/ResourceContext facades, registration tokens, Streams or user writers.
Transport references in state are weak; only accepted in-flight I/O strongly retains
its transport until settlement. Finalizers only post close/cancel/release work, with
no P/Invoke, user I/O or waiting. Abandoned terminal output can remain blocked:
finalization is leak containment, **not a terminal restoration guarantee**, and
never silently cancels lost/unacknowledged bytes.
Successful destruction detaches the shutdown driver and drops its internal last
capture, while previously returned owned snapshots and failed waiter tasks keep
their own values. A long-lived borrowed Context therefore does not retain retired
Session captures/task graphs through old shutdown participants.

## Focused verification and honest boundaries

```sh
python3 native/SessionVerifier/verify.py
python3 native/BufferVerifier/verify.py
python3 native/OwnerVerifier/verify.py
python3 native/AbiVerifier/verify.py
dotnet script --disable-isolated-load-context build.csx -- --native-ci --offline
```

`SessionVerifier` has **no ProjectReference** to the intentionally broken full
library. It source-links the exact production Session/Renderer, owner/error/resource,
buffer/capture/value files, generated ABI, strict loader and shared snapshot/renderer
harness. It has no copied production implementation or test loader. Each mode runs
the unchanged `native/verify-headless.py` under real available TTYs / dumb and xterm
environments with bogus dimensions, plus a **separate real stdout PTY gate**. PTY
captures verify known text, red ANSI, alternate-screen setup/normal restoration,
explicit cancelled-not-restored state and actual native stdout EBADF transport
failure followed by explicit cancellation. Termios remains unchanged: an input
host/raw-input-mode claim belongs to #93, not this output slice.
The additional stdin sentinel gate leaves actual bytes queued on a raw fixture TTY
and verifies all remain unconsumed and termios unchanged. This is observable
read-consumption proof, **not syscall tracing**. No runtime absence-of-TCGETS trace
is claimed (`strace` is unavailable locally); no-stdio/no-ioctl native memory path
evidence also includes exact pinned `context.zig:attachSessionRenderer`,
`renderer.zig:createWithOptions` and `terminal.zig:init/checkEnvironmentOverrides`
source review. Runtime .NET startup classification queries are not attributed to
the native Session. The existing headless script is not edited or weakened.

The suite includes real native direct drafts, native hits, packed captures, qualified
lease BUSY/retry and stale release, resized/consumed/cancelled views, owned snapshots,
slow/zero/invalid/throwing writer exact bytes, copied Stream ownership/cancellation/
deadline drop/negative ACK/no replay, original + native errors across close generations,
genuine **raw queue** SKIPPED and oversize FAILED, with-env/basic attachment, capabilities,
same/foreign owner boundaries, exact node retirement and a frame endpoint while later
control output is blocked. The manual clock is a labelled **controller-only clock**
driving real native lifecycle deadlines, not fake native geometry/hardware.
Coverage also includes all four outcome mappings, no-byte frames behind earlier
raw bytes but ahead of later control, delayed native hit relocation publication,
same-turn failure/recovery, Stream flush backpressure and actual graph collection
both for abandoned facades and retired state under a still-live borrowed Context.
An internal native-only cancellation fixture produces a real draft-cleanup rejection
and verifies the Renderer retains **both** its managed drawing error and native
cleanup error. The blocked-writer zero-budget close case uses no time-based sleep;
it proves a timeout bounds waiting without interrupting accepted output work.

Reviewed fixed frame evidence (not an automatic golden rewrite): the real PTY
frame is 20×2, begins `PTY-88界`, uses native packed red foreground
`{255,0,0,255}`, opaque-black background and Bold attribute 1; the wide `界` has
an empty continuation cell. Its actual ANSI includes the literal UTF-8 text,
`255;0;0` RGB color output and `CSI ?1049h`; normal close emits `CSI ?1049l`,
while explicit/failed-transport cancellation does **not**. No existing snapshot
golden was changed. These are output/native-capture observations, not an emulator
screen, hardware display or terminal-input integration claim.

`RendererTests`/`RendererHarness` preserve the relevant assertions adapted to scoped
drafts and a presentation fence; arbitrary hit regions become an actual native-node
fixture. Other legacy tests/demos/PTY/default consumer/full `--ci` are not deleted,
disabled or made to compile with fake wrappers. The new honestly named CI gate is
`native-session-output-contract`. Existing acquisition/raw ABI/generator/owner/buffer,
main and full-CI meanings remain intact. No text resources (#87), managed tree (#89),
runtime driver (#90), CliRenderer/input/parser/widgets or full-package cutover (#104)
is claimed. Initial supported evidence is linux-x64/glibc, not every platform.

Successful unique `/tmp/opencode` verifier scratch is removed; failed diagnostics
are retained. Shared caches and unknown prior trees are never deleted.

## Observed evidence (2026-11-18)

Linux x64/glibc, .NET SDK 10.0.114, exact locked native 0.8.4:

- `SessionVerifier/verify.py`: **165 assertions each** in JIT, self-contained
  trimmed JIT and NativeAOT, zero build/publish warnings. In every mode the unchanged
  headless TTY gate, additional untouched-stdin sentinel gate and separate real PTY
  normal restoration / explicit cancellation / actual stdout-failure cases passed.
  Final log: `/tmp/opencode/issue88-session-final6.log`.
- Unchanged `BufferVerifier/verify.py`: **589 assertions each**, all three modes,
  zero warnings. `/tmp/opencode/issue88-buffer-final3.log`.
- Unchanged `OwnerVerifier/verify.py`: **167 assertions each**, all three modes,
  zero warnings, including the original ambient-context / close-generation /
  Session-child retirement regressions. `/tmp/opencode/issue88-owner-final3.log`.
- Unchanged raw ABI verifier and generator negatives/determinism/lock-bound MSBuild
  regressions, all 94 header records plus standalone Yoga layout, real native
  callback/resource/lease cases, isolated loader rejection/unload, JIT/trim/AOT:
  passed without warnings. `/tmp/opencode/issue88-abi-final3.log`.
- Official `--native-ci --offline`: **155 acquisition assertions**, zero fixture
  HTTP calls, immutable replay and unchanged generated/header/source identity,
  all locked assets/exports/dependencies/source verification and ABI 2 smoke passed.
  `/tmp/opencode/issue88-native-ci-final3.log`.
- The retired-driver graph test first reproduced its expected managed retention
  failure before the cleanup fix. Evidence is retained at
  `/tmp/opencode/issue88-retired-driver-before-fix.log`. This is graph lifetime
  evidence, **not native allocator fault injection or total memory accounting**.
- Full production build passed generated ABI verification and still failed in
  unmigrated `Bbt.OpenTui/Layout/LayoutTree.cs:261` on retired `YogaDimension`,
  as before this slice. `/tmp/opencode/issue88-full-library-build.log`.
  No full assembly/test/demo/package-consumer/full-`--ci` pass is asserted.
- `git diff --check` passed. No staging, commit, push, forge mutation or #87/#89
  implementation; the parent owns independent review and integration.

### Independent review P2 — resized draft commit (2026-11-19)

`FrameDraft.Commit` now passes its captured storage epoch into the owner-side
commit operation. That operation runs the same active-frame/epoch validation as
drawing/capture **before** acquiring a candidate lease or submitting native output.
Rejection does not consume the draft; cancellation intentionally remains independent
of the old epoch so callers can dispose it and prepare a fresh frame.

The focused `SessionVerifier --draft-resize` case reproduces rejection with no
presentation-count advance, pending frame, output bytes or replacement of the last
presented snapshot. It then cancels and presents a fresh frame. It also checks
same-size resize preservation and rejects an epoch invalidated by resizing away
and back to the original dimensions. The corresponding original `RendererTests`
assertions are retained and extended; no full legacy test-project pass is claimed.

- The new regression failed against unchanged production commit `3a952ef` because
  the forced resized-draft commit did not throw.
- After the fix: focused isolated **JIT only**, **12 assertions** passed; the whole
  source-linked Session JIT verifier also passed **177 assertions**, with zero
  build warnings. No trim/AOT/owner/buffer/ABI/acquisition matrix rerun is claimed;
  that remains deferred pending the separate transport review.
- Before/after/build logs are retained in
  `/tmp/opencode/issue88-draft-epoch-review-p70q1l02/` (`before.log`, `after.log`,
  `session-jit.log`, `build-before.log`, `build-after.log`).
