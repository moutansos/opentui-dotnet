# Native pointer routing, focus, and link queries — #92

OpenTUI **0.8.4**, `d4a2af24ba50636da5f222367f91746a1bf89644`, checked ABI 2.
Read with [ADR004](../plans/004-native-scene-architecture.md), the
[frame driver](CONTEXT-FRAMES.md), [recording/retirement](CONTEXT-PAINT-HOOKS.md),
and the [host guide](../Bbt.OpenTui/Runtime/README.md#pointer-routing).

## Public queries and native publication

```csharp
CellPoint position = new(3, 2);  // absolute zero-based cell
Renderable? target = scene.HitTest(position);
uint id = scene.GetLinkIdAt(position);
string? url = scene.GetLinkAt(position);
```

- `HitTest` uses the pre-existing `ot_scene_hit_test` seam. The pin's `Scene.hitToken`
  swaps in the new hit list only when the renderer has published that frame's
  native endpoint. An uncommitted draft, accepted-but-pending commit, or `Skipped`
  commit is not a new hit list. A real size change invalidates the list until
  presentation. Outside the viewport, blank root area, unmapped native numbers,
  or currently hidden/detached/retired identities give `null`. A stale top hit
  does not trigger a search behind it. `Bounds` (and thus event-local coordinates)
  is a separate native preparation observation, not a presentation fence.
- `GetLinkIdAt` deliberately follows Core `renderer.ts:getLinkIdAt` and the checked
  header: `ot_session_get_link_id` reads the native encoder's **CURRENT** cell.
  Encoding can change links before hits or the delivered `CaptureFrame()` change.
  `renderer.zig:renderFrame` can skip before encoding (a full ordinary queue,
  leaving CURRENT alone), or reject output **after** synchronizing CURRENT (a
  partially full queue gives `Skipped`, an oversized encode gives `Failed`). These
  post-encode rejections can expose new links without new hits or capture. On an
  open, rendering Session, a miss/out-of-bounds returns zero; links in CURRENT can
  outlive a removed node. After terminal transport failure, link calls instead
  throw `OT_OUTPUT_FAILED`, even out of bounds, while previous hits and the last
  delivered capture remain readable before Session teardown. There is no
  presented-URL ABI in this pin; we don't add a link cache, a second hit grid, or
  infer URLs from `CellFrame` IDs. A copied frame does not keep interned URLs live.
- `GetLinkAt` reads the ID and copies its UTF-8 URL with `ot_context_get_link_url`
  in one owner turn, bounded by the checked 512-byte maximum. It returns an owned
  string, or `null` for no live link. `ResourceContext.GetLinkUrl(id)` still rejects
  unknown/retired IDs. Keeping a numeric ID does not extend its lifetime; don't
  compare or resolve it across Contexts. Queries neither paint nor wait for output;
  they marshal to the owner and do not bypass disposal or callback admission.

## Routing and focus policy

Managed code owns identity, the listener chain, hover, capture and focus policy,
not hit geometry. `HitGrid`, `AddHitRegion` and the managed hit clip stack had already
been retired by the native Session/scene slices. Historical references and the
legacy export inventory do not represent usable APIs. A paint or recording
scissor is not an independent hit clip.

Hover recheck runs at hosted presentation, before `FrameRendered`, and is
suppressed under active drag capture. A mouse report queued between native ACK
and the host notification publishes the due frame/hover first, without waiting
for future transport progress. Keep the resize barrier through `FrameRendered`;
if a resize applies there, the report then uses the resized viewport's hit state.
Once later output failure is recorded or the Session closes ordinary scene
admission, skip hover recheck but still raise `FrameRendered` for a frame whose
endpoint already delivered. If a hover listener closes admission while recheck
is running, stop the remaining hover callbacks and still publish the delivered
frame. This is an admission check, not suppression of user exceptions. Before
routing queued input, publish that delivery and surface the output/closure error;
neither the input report nor the remaining reports in that batch are routed
after the error is known.
Incoming targets are revalidated when handlers hide, detach or retire them.
Drag capture remains on first unprevented left drag, not on press; a subsequent
paint gives the native frame the excluded number. Release, capture-loss cleanup,
wheel fallback and stop/default flags remain managed. This intentionally keeps
the .NET policy rather than porting TS press-source capture, automatic focus,
selection or terminal protocol behavior in this issue.

[Standalone controls](CONTEXT-SLIDERS.md) and [native scroll boxes](CONTEXT-SCROLLBOX.md)
also use the common capture lifecycle for thumbs and arrows that take capture on
press. The scroll box's native bar hits share the box's public focus and capture
identity.

Core's `NativeScene.setFocus` calls the same checked native setter. In .NET an
eligible gain sets the one native target before publishing managed flags/events;
native paints the focus path on the next paint. Application focus requests from
notifications still run FIFO and are revalidated; a superseded gain doesn't reach
later subscribers on either the node or the host. Latch a structural focus loss
and clear the native target before any eligibility cleanup runs; an ancestor's
cleanup can restore visibility or attachment but cannot erase the loss or revive
native focus in a reentrant paint. At a cleanup checkpoint the loss precedes
queued refocus requests, with the first loss reason retained. Otherwise an
explicit queued blur remains FIFO. Recorded transport failure suppresses
remaining gain notifications and deferred gains without blocking blur and
teardown. Native destruction itself clears a matching handle, including before
#91 recorded playback; don't call through a retired registration. When a node
with an already-latched loss is destroyed, release its focus identity but keep
the accepted loss in the queue with its original reason. Snapshot node and
scene listeners before clearing handlers, then notify them once after the active
cleanup/transition; retirement does not convert that loss to `Disposed` or run a
value commit on the retired node. Managed loss/cleanup still runs during scene
disposal when the borrowed Context is alive, even if its Session already retired.
A stopped borrowed host does not dispose or clear the reusable scene's focus.

At the pin, `Scene.maintainCursor` places the cursor and sets mouse pointer style
for a focused editor that participates in paint. It releases the editor-owned
cursor when no editor owns it; it does not set a default mouse pointer on blur.
The focused tests bind a real `EditorView` to `OT_SCENE_EDITOR` and observe checked
cursor state and emitted OSC 22 in memory output. This is not a migrated managed
editor widget or evidence of terminal-emulator cursor support. The subsequent
[#98 editor migration](CONTEXT-EDITORS.md) tests the widget and documents the
pinned distinction between body clipping and cursor ownership.

## Verification

```sh
python3 native/FrameVerifier/verify.py
python3 native/SceneVerifier/verify.py
python3 native/SessionVerifier/verify.py
python3 native/OwnerVerifier/verify.py
python3 native/BufferVerifier/verify.py
python3 native/TextVerifier/verify.py
python3 native/AbiVerifier/verify.py
dotnet script --disable-isolated-load-context build.csx -- --native-ci --offline
dotnet build Bbt.OpenTui.Tests -c Release --artifacts-path /tmp/opencode/issue92-full-tests
dotnet build Bbt.OpenTui.Sandbox -c Release --artifacts-path /tmp/opencode/issue92-full-sandbox
```

`FrameVerifier` runs every test method in `PointerRoutingTests`,
`FocusDispatchTests` and `RendererTests`, through the exact source-linked wrappers
and shared headless driver. The old simulated skip is now **two actual native
skips**: an initial miss under output pressure, then a skipped draft that has
relocated a prior target and link, with previous hits and link still readable.
The original focus-dirtiness assertion uses a real delivered frame instead of
the retired `Paint(buffer)`. Additional cases cover pending-vs-presented links,
URL lifetime, clipped/captured/stale or unmapped targets, focus and native
editor retirement, and an owner FIFO report arriving after ACK but before the
host notification, with and without a deferred resize. No mock outcome, sleep,
stand-in widget API, change of native pin or new ABI import is used.

The full test and sandbox builds stop in the library at the existing standalone
`YogaDimension` and legacy widget geometry/selection/paint override errors
([#104](https://github.com/moutansos/opentui-dotnet/issues/104)). The focused gate
still builds the actual headless Drag/Renderables demos and runs the Drag demo's
real PTY input/restoration path; that is not a full sandbox `--check` or cutover.

Observed on Linux x64/glibc with .NET SDK 10.0.114 and the locked 0.8.4 header
and library:

| Command above | Result |
| --- | --- |
| `FrameVerifier/verify.py` | **111 cases per mode** in JIT, trimmed JIT and NativeAOT (14 pointer, 16 focus, 4 renderer, 77 existing frame/recording/demo cases). Headless TTY isolation and DragDemo real PTY passed in all modes. |
| Scene, Session, Owner, Buffer and Text verifiers | **48 cases, 177 assertions, 169 assertions, 589 assertions, 38 cases**, respectively, in each of the three modes. Session's stdin sentinel and real stdout PTY checks also passed. |
| `AbiVerifier/verify.py` | JIT/trim/AOT, 270 checked imports/94 records plus standalone Yoga layout and loader/generator checks passed. |
| `--native-ci --offline` | **155 acquisition assertions**, zero fixture HTTP calls, verified locked assets/exports/source bundle, ABI 2 smoke passed. |
| Full test/sandbox builds | Both reached generated ABI verification and stopped with 29 library compilation errors. Neither executable was available for full tests or sandbox checks. |

Logs: `/tmp/opencode/issue92-{frame,scene,session,owner,buffer,text,abi,native-ci,full-tests,full-sandbox}.log`.

### PR #148 review regressions

The nine added cases cover failure before a queued raw report, late output
failure or cancellation after actual ACK but before the host notification,
failure during a decoded batch, post-encode skip/oversize link observations,
and focus reentry through ancestor cleanup (including a throwing cleanup) and
transport failure. A tests-only build against `e2d72b4` reproduced six failures;
the late-failure ordering and both encoder observations were passing controls.
Baseline log: `/tmp/opencode/issue92-review-baseline.XxW5GZ/results.log`.

`python3 native/FrameVerifier/verify.py` passed **120 cases per mode** (20
pointer, 19 focus, 4 renderer, 77 existing frame/recording/demo cases), plus
headless TTY isolation and DragDemo real PTY in JIT, trimmed JIT and NativeAOT.
The Scene and Session gates were rerun in all three modes. Review logs:
`/tmp/opencode/issue92-review-{frame,scene,session}.log`. No text RSS gate or
threshold was changed; the full-build blockers above remain out of scope.

### PR #148 second review regressions

Six added cases verify cancellation inside a due `PointerOut` callback, the
unchanged handling of a thrown hover callback, and ordinary/recorded destruction
while a real editor's `Hidden` loss is latched (with and without cleanup and
listener exceptions). Five fail with the tests linked against unmodified
`d26887b`; a genuine throwing hover handler is the passing control.
Baseline: `/tmp/opencode/issue92-rereview-base.aUWPY6/results.log`.

- `python3 native/FrameVerifier/verify.py`: **126 cases per mode** in JIT,
  trimmed JIT, NativeAOT. Real headless TTY isolation and DragDemo PTY passed in
  all modes. `/tmp/opencode/issue92-rereview-frame.log`.
- `python3 native/SceneVerifier/verify.py`: **48 cases per mode** and real
  headless TTY isolation. `/tmp/opencode/issue92-rereview-scene.log`.
