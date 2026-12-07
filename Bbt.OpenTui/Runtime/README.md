# CliRenderer lifecycle and dispatch

`CliRenderer` runs the native scene on the existing `RenderContext.ResourceContext`
owner. Its `Renderer` uses that scene's exact Session. `Root` is exactly
`Context.Root`; construct renderables with `host.Context`.

The behavioral reference is OpenTUI **0.8.4** at `d4a2af24`, checked ABI **2**.
See the [frame](../../native/CONTEXT-FRAMES.md), [interaction](../../native/CONTEXT-INTERACTION.md)
and [input](../../native/CONTEXT-INPUT.md) contracts for native details, and the
[migration guide](../../MIGRATION-0.2.md) for changes from 0.1.

```csharp
using Bbt.OpenTui;
using Bbt.OpenTui.Renderables;

await using CliRenderer host = new(40, 5);
TextRenderable text = new(host.Context) { Content = "Starting…" };
host.Root.Add(text);
using CancellationTokenSource lifetime = new(TimeSpan.FromSeconds(5));
Task run = host.RunAsync(lifetime.Token);
try
{
    string result = await Task.Run(() => "Background work completed");
    await host.InvokeAsync(() => text.Content = result);
    await run;
}
finally
{
    host.Stop();
    await run;
}
```

The production headless driver exercises the same host and native memory output
without terminal discovery, setup or stdin reads. Full CI also drives the sandbox
under an actual PTY to check terminal setup, input and restoration.

## Ownership and lifetime decisions

See the [imperative API contract](../../plans/003-imperative-api-contract.md)
for the relationship between the host, scene and application state.

| Resource/operation | Contract |
| --- | --- |
| Created context | Host owns it, including detached renderables; disposed by `DisposeAsync`. |
| Supplied context/backend | Borrowed; require the same Session and keep both alive until shutdown completes. With `new CliRenderer(renderer)` the host uses the renderer's canonical scene. To pair an existing scene explicitly, use `new Renderer(context.Session)` and `new CliRenderer(renderer, context)`. |
| Created backend | The native backend is part of the Context/Session group at construction. Terminal mode setup is deferred. Stopping a memory host disposes only its borrowed renderer facade, not the native group. |
| `Root.Add`, `Remove`, node disposal | Existing tree semantics: add/reparent; detach without disposal; recursive subtree disposal. |
| `RunAsync` | One run per host; acquires context execution immediately. Queued work may be submitted as soon as it returns. |
| Cancellation / `Stop` / input EOF | Normal completion after input joins and run cleanup. Pending invocations are canceled; pending posts discarded. |
| Stopped memory/borrowed host | Tree and Session remain usable. Start another host over the same Session (with a live renderer facade) to run it again. |
| `DisposeAsync` | Idempotent stop/join plus owned context disposal, also valid before startup. Observe run failures through `RunAsync`. |

Never dispose supplied resources during a run. There is no second UI thread or
native global frame lock.

## Execution and errors

- Built-in tree operations dispatch to the canonical owner, including setup and
  checked mutations from outside a run. Their notifications run on the owner.
  Use host dispatch for compound operations and custom application state while running. Do not
  hold locks across synchronous dispatch. `Children` is a membership snapshot.
- `Post(Action)` queues FIFO work. Unhandled posted callback, event handler,
  paint, startup, and input failures stop the host and fault `RunAsync` **after**
  cleanup. Cleanup failures are also reported by that task. [Post-process
  callbacks](../../native/CONTEXT-POST-PROCESSING.md) instead cancel the failed
  draft and report `PostProcessFailed`, allowing later frames.
- `InvokeAsync(Action)` reports callback exceptions to its returned task and keeps
  the host running. On the UI thread it executes inline. Completion acknowledges
  the callback, not presentation. `CaptureFrame` returns the last presented frame;
  observe `FrameRendered` to wait for presentation.
- Callbacks are synchronous: do not pass `async void` lambdas, block on work that
  needs the UI thread, or await host disposal inside a callback. Perform async I/O
  outside dispatch, then dispatch its result. Call `Stop` inside callbacks.
- `Resized` runs on the UI thread with dimensions in cells, initially and after
  backend resize, before painting. `Resize` and `CaptureFrame` require UI access.
  Sizes reported during preparation or pending presentation are coalesced. The latest
  is applied after that work, including `FrameRendered` callbacks, before the next
  attempt (also while paused). Stop discards unapplied sizes.
- An unblocked memory host makes its initial attempt before queued dispatch;
  delivery, terminal readiness and an already-pending external frame can take
  additional owner turns. Later mutations coalesce into a scheduled frame.

## Demand-driven frames and animation

Pass `new CliRendererOptions { TargetFps = 30, TimeProvider = clock }` to either
constructor or `CreateTerminal(options: ...)`. Defaults are 30 FPS and
`TimeProvider.System`. `TargetFps` (1–1000) caps all scheduled attempts, including
one-shot updates and skipped-commit retries. Monotonic timestamps measure elapsed
time; one-shot timers wake the dispatcher. Timers round up to millisecond precision,
so actual frame rate can be slightly lower than the target. A clean static tree
has no frame timer or polling loop. Late frames do not trigger catch-up bursts.

| Operation | Rendering contract within the single host run |
| --- | --- |
| `RunAsync` | Starts demand-driven rendering, including one initial frame. No `Start` call is needed for ordinary mutations. |
| `Start` | UI-thread operation; explicitly requests continuous frames and resumes scheduling. Repeated calls are idempotent. |
| `Pause` | UI-thread operation; suspends automatic painting and frame callbacks, cancels queued/timed frame work, preserves dirty state and live leases. Input and dispatch continue; terminal ownership is retained. |
| `Resume` | UI-thread operation; restores demand-driven/live or explicitly started rendering. The next frame callback has zero elapsed time, excluding paused time. |
| `Stop` / cancellation | Ends the run, joins input and cancels uncommitted frame work. Accepted bytes still belong to Session. The same host cannot restart. |
| `DisposeAsync` | Stops/joins the run, releases host-owned leases and disposes owned resources. |

`host.RequestLive()`, `context.RequestLive()` and `node.RequestLive()` return
independent `IDisposable` leases. Dispose each lease to release only its own request;
repeated disposal is harmless. Prefer leases for animations that should return to
idle when finished. `host.AddFrameCallback(Action<TimeSpan>)` and
`node.AddFrameCallback(Action<TimeSpan>)` also return leases and request live frames:

```csharp
TimeSpan animationTime = TimeSpan.Zero;
IDisposable animation = text.AddFrameCallback(elapsed =>
{
    animationTime += elapsed;
    text.Content = $"Elapsed: {animationTime.TotalSeconds:F1}s";
});
Task run = host.RunAsync(lifetime.Token);
// Later, while running:
await host.InvokeAsync(animation.Dispose);
```

Register before startup or through dispatch while running; release on the UI thread
while hosted. Frame callbacks run synchronously in registration order before the
renderable lifecycle pass and layout, so they may mutate the tree. They receive elapsed monotonic time since the previous
frame attempt (zero on the first frame after idle/resume). Registrations added during
callback delivery start next frame; removed registrations and ineligible/disposed
nodes are skipped even if already in that frame's snapshot. Callback failures fault
`RunAsync` after cleanup, like paint failures. `Stop` or `Pause` from a callback stops
further callback delivery and prevents that attempt's paint.

Node leases are active only when attached to `Context.Root` and visible through all
ancestors. Hiding/detaching suspends them; showing/reattaching restores them. Node
disposal releases them permanently, including descendants. Opacity and clipping do
not change live eligibility. Host leases are active only in that host's run and
end with it; context/node leases
belong to the context and survive a stopped borrowed host for use by a later host.

`FrameAttempted` reports every native commit outcome; `FrameRendered` reports
only delivered frames, with the same `FrameId` and `Elapsed`. Neither keeps the
host live. Capture from `FrameRendered` to observe delivered cells. A skipped
commit keeps dirty work and retries a fresh draft at the paced rate only after
real output progress. Failed commits fault the run rather than retrying. Pending
frames wait for their own endpoint, not for an empty output queue. A later output
failure can fault the run but does not erase an endpoint that already delivered.
Requests during
native preparation or event delivery can schedule later frames; native layout
feedback is bounded, not limited to a single follow-up. Recording is #91.

Explicit `RenderContext.Render` and `Renderer.RenderOnce` work outside an active
host; await the returned `Presentation` for delivery. They do not run hosted frame
callbacks or raise host events. Commit or dispose a retained low-level `FrameDraft`
before `RunAsync`; the host reservation rejects new low-level commits, and startup
fails if a draft is still retained. There is no arbitrary-destination `Context.Paint`.

### Shared animation clock

```csharp
using IDisposable ticks = host.OnAnimationTick(12.5, (elapsed, count, time) =>
{
    text.Content = $"Elapsed: {time.TotalSeconds:F1}s";
});
using IDisposable next = host.RequestAnimationFrame(elapsed => text.Visible = true);
await host.IdleAsync(); // During a run, waits for the requested frame and its delivery.
```

- Tick registrations share `(1000 / fps)`-millisecond due times on the host's
  injected `TimeProvider`. One scheduler timer wakes for the first due time of
  the fastest rate, or when a slower rate's tolerance expires. Any frame can
  deliver due ticks. Tolerance defaults to half the interval; an explicit
  `TimeSpan` must be nonnegative and shorter than the interval. The coalescing
  window has a 1 ms minimum. Rates must have a positive representable interval.
  Elapsed time is since that subscriber's previous tick (or registration),
  `count` covers due intervals after a stall or rate cap, and `time` is monotonic
  active time from host startup. Host pause and terminal suspend freeze the clock.
- Ticks run first, then one-shot frame requests, then existing live frame
  callbacks. All are synchronous on the Context owner before native preparation.
  Mutations and ordinary render requests from these callbacks are included in the
  current attempt. Registrations made by animation callbacks begin on a later
  attempt; cancellation suppresses callbacks that have not begun, including
  those in the current batch. `CancelAnimationFrame(lease)` is equivalent to
  disposing that host's request. A request holds frame demand only until it fires
  or is canceled. Its elapsed value is since the previous attempt, including
  demand-driven idle, and zero on initial attempt or after host resume. Existing
  live callback elapsed semantics are unchanged. A `Pause` or `Stop` interrupts
  the batch; a thrown callback faults `RunAsync`, using the existing .NET error
  boundary instead of Core's log-and-continue behavior for ticker errors.
- `IdleAsync(token)` observes frame work on the owner. It waits for queued or
  paced frames and pending presentation/retry, including startup's first frame.
  Future ticker alarms are not frame demand; idle can complete between ticks
  without advancing the clock. Pausing drops frame demand until resume. Caller
  cancellation cancels only the wait. Before `RunAsync` there is no scheduled
  work; after stop an outstanding wait joins run teardown and observes any run
  failure. Idle is a frame-work observation, independent of unrelated timers,
  posted application work and terminal service replies.
- On a renderable, set `AnimationFps` and override `OnAnimationTick(elapsed,
  count, time)`. A native `UPDATE` observation enrolls the node for subsequent
  frames. Changing the rate retires the observed ticker and requires a fresh
  `UPDATE`, even if a callback restores the previous rate before painting.
  Losing native preparation eligibility (including ScrollBox culling)
  drops its ticker, and later preparation can enroll it again. Hide, detach and
  disposal suppress ticks even if the node was prepared last time. Setting the
  rate to `null` stops ticks independently of `OnLifecyclePass`. Eligibility
  follows the native hook selection, not a managed clip or occlusion test.
  Standalone rendering still prepares native frames without a host clock.
- All three APIs share `TargetFps` and existing native output backpressure.
  Stalled output does not run callbacks or add a retry loop; the next frame
  coalesces missed intervals. Leases end with the host (including disposal before
  startup). Nodes retain their configured rate on a reusable, borrowed scene.

### Timeline

`Bbt.OpenTui.Animation.Timeline` uses the same host clock. Build it paused, then
play it explicitly. A typed getter/setter pair works with numeric renderable
properties or application state without reflection or a managed scene model:

```csharp
using Bbt.OpenTui.Animation;

var leg = TimeSpan.FromMilliseconds(400);
using Timeline timeline = new(host, new() { Duration = 2 * leg, FrameRate = 20 });
timeline.Add(() => text.TranslateX, value => text.TranslateX = value, 12, new()
{
    Duration = leg, Easing = Easing.InOutSine, Iterations = 2, Alternate = true,
}).Call(() => text.Content = "Returning", leg).Play();
```

- `Add` and `Call` accept a nonnegative offset. Items evaluate in registration
  order; register an earlier tween before a later one when they share a property.
  A tween reads its start value on first activation and keeps it across loops and
  restarts. `Once` adds at the current time and retires after completion. The 16
  curves match the pin, including overshoot for Back and Elastic. Assignments and
  callbacks are synchronous. Include unit conversion, rounding, or clamping in
  the setter when a property requires it.
- Timeline duration is a separate cutoff (default 1 second). An item can take
  zero time, repeat a positive number of iterations (default one, `null` for
  unbounded), wait between repeats with `LoopDelay`, and alternate by reversing
  the eased assignment on odd cycles. There is no trailing delay after the last
  cycle. A large delta evaluates current progress, without replaying every missed
  update or loop callback. A newly observed repeat can notify `OnLoop` before its
  final `OnUpdate` and `OnComplete` on the same tick. The parent evaluates to its
  cutoff and, if looping, advances only the final overshoot. It does not evaluate
  items beyond its cutoff.
- `Sync(child, offset)` gives the parent exclusive control of a same-host
  child. The first child update gets the overshoot; after that it follows its
  parent's deltas and cutoff. Cycles and duplicate ownership are rejected. No
  child starts or advances while its parent is paused. `Pause` preserves time
  and notifies only when playback was active; `Play` resumes or restarts a
  completed timeline. `Restart` resets item and child scheduling and begins
  playback; values update on the next tick. Disposing the parent retires its
  nested timelines too.
- Unlike Core's global engine and factory, each C# timeline names a host and
  has a disposable lifetime; there is no manual elapsed-time update API or
  string-based target/label lookup. Top-level timelines keep their individual
  requested rates on the shared clock. At or above `TargetFps` (including
  `double.PositiveInfinity`), a playing timeline requests paced frames; below
  it, a future timeline tick does not keep the host busy. Children use their
  parent's clock. Callback changes to playback or disposal suppress further work
  from the interrupted playback turn.

Run `--demo timeline --interactive` in the [sandbox](../../Bbt.OpenTui.Sandbox/README.md).

## Terminal lifecycle and test seams

Terminal construction allocates the native scene but does no terminal I/O until
`RunAsync`. Linux x64 stdin is an exclusive managed input lease. It saves termios,
enters raw mode before native setup output, polls for readiness with a bounded
timeout off the owner and observes size through stdin. `CreateTerminal(alternateScreen: false)`
selects the main screen. `CliRendererOptions.ScreenMode` selects alternate-screen,
main-screen or split-footer explicitly, and takes precedence over the legacy argument.
The checked Session and its existing
pump own ANSI setup, output delivery and restoration. Do not write through the
host's Session outside the active terminal lease.

`SuspendAsync` interrupts frames and stops the reader. It completes after the
native suspend packets, including cursor-settle waits, are delivered and managed
termios is restored. The input reservation stays exclusive while suspended; the
run remains open for dispatch and tree mutations. Suspension ends drag capture
and clears hover without synthesizing a button release/drop. The Linux stdin
hangup watcher polls without reading, so the shell can receive input during
suspension. It cannot detect a separate stdout failure in the absence of output.
`ResumeAsync` reacquires raw mode before native resume output and waits for a
checked idle pump after pending mode corrections, including changes made by the
resume-time `Resized` callback. Then it enables input, repaints the same tree and
refreshes the pixel resolution and theme. It does not repeat startup capability
negotiation. This is independent of frame-only `Pause`/`Resume`.
Callers can enqueue transitions from managed callbacks, but must not block the
owner waiting for them. Same-direction calls share completion; once already in
the target state they do nothing. The opposite transition during an in-flight
operation rejects; cancellation after admission only cancels the caller's wait.

`RunAsync` completes after shutdown. The terminal host joins its reader, closes
its owned Session and delivers ANSI restoration before restoring termios and
releasing stdin. An owned terminal Session is reserved for its creating host even
if that run stops before setup; another host cannot borrow it to run. Use
suspend/resume within the run to keep the tree. The normal borrowing/rehosting
contract still applies to memory and independently configured Sessions.
Direct Session/scene close rejects while a host is admitted. Stop and join the
host first, and do not close its ResourceContext directly during a run.
Definite transport loss ends a process terminal run normally: no undeliverable
restoration is attempted or reported as delivered. Explicit terminal transport
cancellation also stops delivery of the current input batch and pending frames.
If a live sink stalls past
the graceful budget, shutdown faults and explicitly cancels remaining output;
even then the lease stays held until any accepted stream write **and flush**
settle. Disposal is not a guarantee that an unreachable terminal was restored.
Hosted stdout uses the same copied-output fence as streams. Its off-owner worker
polls for write readiness and observes cancellation without changing descriptor
flags. The deadline cannot interrupt a syscall already blocked in the kernel;
the input lease still stays held until that write returns. The low-level
`SessionOutput.StandardOutput()` path remains synchronous.

Raw bytes enter one UI-thread delivery lane for keys, paste, mouse, focus and terminal
replies (see [terminal protocols](#terminal-protocols-mouse-and-focus)). The process
reader waits off-owner for each copied read to be processed or discarded before reading
the next 4 KiB; it does not wait for output delivery. Cancellation releases the handoff
wait and stale reader generations cannot dispatch after suspend. Keyboard and paste
then follow the [focused target](#focus-and-keyboardpaste-dispatch). Mouse reports follow the
[presented native hits](#pointer-routing). Ctrl+C is an ordinary key by default;
`ExitOnCtrlC` consumes a Control+C press with no additional modifiers and stops
normally. `ExitOnSignals` on a process terminal intercepts SIGINT and SIGTERM for
the duration of its lease; it does not install a process-exit hook or change OS
signal policy for a memory or borrowed host. There is no automatic Tab policy.
The default terminal source supports the package's Linux x64 RID. Do not run a
separate low-level terminal renderer or console reader concurrently with the host.

The [deterministic headless driver](#deterministic-headless-driver) shares the
canonical Session and uses explicit controlled transports for real native
backpressure, not injected commit outcomes.
`native/verify-host.py` runs the
production terminal host in a PTY, verifies raw mode, output, cancellation and
handler-failure shutdown, exact termios restoration and alternate-screen exit. It also
drives the public keyboard/paste screen (`--input-check`), sandbox menu and editor.
It runs with the standard `--test`/`--ci` build targets.

## Terminal controls

Use `CliRenderer` on its owner during a run, for example in a key handler or
through `InvokeAsync`. The same operations are available on `Renderer` and
`NativeSession` for direct use. After setup, you can change the terminal title
and cursor or ask the terminal to handle a notification or a status report:

```csharp
using Bbt.OpenTui.Rendering;

await host.InvokeAsync(() =>
{
    host.SetTerminalTitle("Build monitor");
    host.SetCursorPosition(3, 2, visible: true);
    host.SetCursorStyle(CursorShape.Line, blinking: true);
    host.SetCursorColor(Color.Rgb(20, 160, 220));
    host.SetMousePointer(MousePointerShape.Crosshair);
    bool notified = host.TriggerNotification("Build started", "Build monitor");
    bool reported = host.SetProgramStatus(new(ProgramState.Working)
    { Id = "build/test", App = "monitor", Progress = 0 });
});
```

- **Cursor and pointer:** `GetCursorState()` reads native intent (position,
  visibility, shape, blink, and RGBA snapshot), even before presentation. The
  original `Renderer.SetCursor` and position-only `Renderer.Cursor` still work.
  Coordinates are one-based viewport cells; values below 1 clamp to 1, and
  values above 65,536 throw. The split footer's native offset is added on output.
  The attached renderer starts at `(1, 1)`, hidden, with the terminal-default
  shape, no explicit blink, and white. `CursorShape.Default` lets the terminal
  choose its own shape and blink. The checked encoder uses RGB for cursor color;
  it does not send alpha or palette intent. A focused native editor can
  replace cursor intent on the next paint; releasing its caret hides it. Use
  the editor's own settings to change that caret. A focused built-in editor
  also sets the mouse pointer to `Text` when it paints. Blurring the editor
  leaves that pointer in place; call `SetMousePointer` again after blur to
  change it. The ABI does not expose a mouse-pointer getter or negotiate
  support for individual OSC 22 shapes.
- **When bytes are emitted:** cursor and pointer calls only change native
  intent. In an active terminal run the host requests a paced frame; a paused
  host applies the intent when painting resumes. A low-level renderer applies
  it on the next submitted frame. Cursor shape/color output waits until the
  cursor is visible. Title and `ResetTerminalBackground()` are immediate
  ordered controls in the active terminal phase, subject to ordinary Session
  capacity. The legacy `NativeSession.SetTitle` retains checked native
  validation and reports a native phase error before terminal setup.
  The background reset sends OSC 111 and does not change a scene's background.
  Bytes follow earlier accepted frame or raw bytes, including any copied prefix
  awaiting acknowledgement. Admission does not wait for delivery.
- **Notifications and program status:** both return `true` only on admission
  to an active terminal's ordered queue. `false` covers no capability yet,
  inactive terminal, or lack of capacity; notifications also return `false`
  for encoding/packet-size rejection. These results do not confirm display or
  suppress ownership/disposal errors. Notifications use the protocol selected
  by native detection or override. `Capabilities.ProgramStatus` requires a
  recognized OSC 7501 reply, including a late reply; neither `TERM` nor an
  unsolicited status report is enough. Unlike upstream Core, the .NET method
  requires positive detection before sending a status report. Neither method
  retries rejected output automatically.
- **Text validation:** `SetTerminalTitle` accepts up to 4,091 UTF-8 bytes.
  Program status titles/messages accept 192/2,048 bytes; both controls reject
  invalid Unicode, C0, DEL, and C1 controls. A program ID is at most 128 bytes
  in up to eight slash-separated segments; each segment and the optional app
  name accept 1–32 ASCII letters, digits or `_.+-`. Kind requires `Blocked`; progress (0–100)
  requires `Working` or `Blocked`; `Clear` accepts only an ID. For other
  states, a null or empty ID addresses the root record. `Clear` with an ID
  removes that record and its descendants; a null or empty ID clears every
  record in the terminal, including records left by other programs. Invalid
  title or report values throw even before setup. Notification protocol framing,
  sanitization and multiplexer handling are native, including OSC 99's base64
  title/body and the total 4 KiB packet limit.
- **Before terminal setup:** `SetCursorPosition`, `SetCursorStyle`,
  `SetCursorColor`, `SetMousePointer`, `SetTerminalTitle`, and
  `ResetTerminalBackground` validate their arguments and leave native intent
  and output unchanged, regardless of the Session's sink. Notification and
  program status return `false`. These controls contribute no bytes to later
  frames. The legacy `Renderer.SetCursor` and editor-driven cursor and
  pointer still work in ordinary frames through the native encoder. A memory
  sink retains that transcript in memory without writing to a process TTY or
  acquiring terminal modes. A Session explicitly set up as a terminal can
  use the controls with any sink, including a memory sink for capture.
- **Suspend and close:** the native pump sends a default cursor shape and
  color, shows the cursor, resets the mouse pointer, and clears the title. It
  cannot recover a previous title or cursor style/color. It does not send OSC
  111 automatically (the pin intentionally omits that reset because of a
  Ghostty background-reporting interaction), retract notifications, or clear
  program status records. Explicit `Clear` can remove a status while still
  active. Resume does not replay the former title or pointer; a new pointer
  request made while suspended can take effect on the next frame. The cursor
  starts hidden again. Its retained shape and color intent can take effect when
  made visible, unless a native editor sets its own caret intent. A lost
  transport cannot deliver restoration. An uninitialized Session has
  nothing to restore.

Try `--demo terminal-controls --interactive` in the [sandbox](../../Bbt.OpenTui.Sandbox/README.md).

## Palette, theme, pixel resolution and raw input

```csharp
await using CliRenderer host = CliRenderer.CreateTerminal();
host.ThemeModeChanged += (_, mode) => UpdateTheme(mode); // Context owner
using IDisposable osc = host.SubscribeOsc(bytes => ObserveOsc(bytes));
Task run = host.RunAsync();
TerminalPalette colors = await host.GetPaletteAsync(size: 16);
ThemeMode? mode = await host.WaitForThemeModeAsync();
PixelResolution? pixels = host.Resolution;
// Run the application, then Stop() and await run.
```

- `GetPaletteAsync` accepts 1–256 indexed colors (16 by default), and reports
  supported special colors such as `DefaultForeground`, `DefaultBackground` and
  `CursorColor`. The snapshot is read-only; a missing reply is `null`. The
  terminal host uses checked OSC 4 and 10–17/19 queries without a separate test
  query. On tmux it asks for OSC 10–12 and uses OSC 4 passthrough for a detected
  version before 3.6. Unknown tmux versions use direct OSC. ANSI-256-only terminals
  also start a 16-color sweep automatically. The native fallback uses the detected
  colors with the standard ANSI table, white and black filling missing entries;
  the public snapshot preserves missing values.
- `PaletteDetectionStatus` reports `Idle`, `Detecting`, or `Cached`. A larger
  in-flight request extends the shared sweep, and a larger cached snapshot can
  serve smaller requests without new output. Timing starts once the checked
  output pump is idle. The sweep completes when all reports arrive, or after
  300 ms without new answers, with a five-second ceiling on the response window.
  A matching response can arrive before output acknowledgement. A caller's token
  cancels its own wait; suspending or ending the run cancels the shared sweep.
  The cache is cleared on suspend, a scheme notification, or a changed default
  color; a sweep already sent when a scheme notification arrives is not cached
  and callers join its replacement. This also happens when another theme refresh
  is pending and its wire query is coalesced. Palette detection requires a hosted terminal
  run (it can be requested while startup is in progress).
- `ThemeMode` starts `null`. A valid OSC 11 reply updates it using the pinned
  weighted RGB threshold (>128 is `Light`); OSC 10 is foreground and cannot
  select a mode. `ThemeModeChanged` fires on the owner for the first known mode
  and subsequent changes. `CSI ?997;1n`/`?997;2n` request fresh OSC 10/11 colors
  through the Session; they do not directly set a mode. A pending refresh is
  coalesced until a background reply or its 250 ms response window elapses.
  Startup OSC 10/11 have their own response window even if the DA1 capability
  timeout is disabled.
  Valid OSC 10/11 replies are consumed even after startup. `WaitForThemeModeAsync`
  returns the known mode immediately, or waits (one second by default; zero
  checks the current value and `Timeout.InfiniteTimeSpan` waits without a deadline).
  Timeout or shutdown before a known reply yields `null`; caller cancellation
  cancels the wait. The last known mode remains readable after shutdown.
- `Resolution` is the full terminal window in pixels, initially `null`. The host
  sends `CSI 14 t` at startup, after a change in terminal cell dimensions and on
  resume. Size changes clear the now-obsolete observation; footer-only changes
  do not. A pending report for the old size is consumed without publication,
  then the latest resize gets one query. A 250 ms response window releases the
  requery guard; a late reply can still report the current size. The protocol has
  no request identity, so a report delayed beyond a replacement query cannot be
  distinguished from its reply. The host accepts positive `int` dimensions and
  passes the full cell and pixel sizes to the native renderer. `Resolution` is
  cleared on suspend or stop and does not alter mouse coordinate units.
  Images use this geometry for fit and Sixel; see [image protocols and Kitty
  transmission](../../native/CONTEXT-IMAGES.md) for the transport status and clock.
- `AddInputHandler` appends and `PrependInputHandler` inserts first among public
  handlers; both return disposable registrations. `SubscribeOsc` observes
  unconsumed, complete OSC (including their framing) before the handler chain.
  Callbacks receive owned wire bytes (`ReadOnlyMemory<byte>`, no UTF-8 conversion)
  on the Context owner, independent of read chunk boundaries within the parser's
  normal limits. Returning `true` stops later handlers and suppresses a key's
  typed delivery. Unconsumed replies, raw keys and valid mouse reports with mouse
  routing disabled can reach the chain; normal bracketed paste, focus and routed
  mouse keep their typed paths. Normalized input injection does not invoke raw
  handlers. Registration during delivery starts with the next sequence.
- Native capability replies, solicited pixel and palette replies, and supported
  theme reports take precedence over **all** app handlers (including prepends and
  OSC subscriptions), even after DA1 and the capability timeout. An OSC 99 app
  message, an OSC 7501 status report or an XTGETTCAP reply for a different capability
  is available to applications. Ordinary
  output pressure and rejected recognized capability packets do not expose those
  packets to applications. Parser-classified incomplete reply fragments are not
  sent to OSC subscribers or raw handlers. An unrelated OSC, unsolicited indexed
  color or malformed color is available to application handlers if framed by
  the selected parser. Consuming a sequence in a raw handler does not bypass
  the host's built-in `ExitOnCtrlC` shortcut.

See [checked Session details](../../native/CONTEXT-SESSIONS.md#palette-theme-and-pixels-108)
and run `--palette-check` in the [sandbox](../../Bbt.OpenTui.Sandbox/README.md).

## Split footer and external output

```csharp
await using CliRenderer host = CliRenderer.CreateTerminal(options: new()
{
    ScreenMode = ScreenMode.SplitFooter,
    FooterHeight = 3,
    ExitOnCtrlC = true,
});
host.Root.Add(new TextRenderable(host.Context) { Content = "Working…" });
host.KeyDown += (_, key) => { if (key.Key == "q") host.Stop(); };
host.Resized += (_, _) => host.ExternalOutputWriter.WriteLine("Terminal viewport ready");
await host.RunAsync();
```

- `Width`, `Height`, the `Resized` payload and frame captures are viewport cells.
  `TerminalWidth`, `TerminalHeight` and `Resize(width, height)` describe the full
  terminal. `FooterHeight` requests a positive height (default 12), capped at
  the terminal height. Change it during a run on the owner. The viewport starts
  below the reported startup cursor when available and moves toward the bottom
  as rows arrive. Startup waits at most 120 ms for that report; if none arrives
  or capability detection is disabled, the native offset starts at the top.
  Host `Mouse` reports retain terminal coordinates; routed pointer events and
  `Context.HitTest` use footer-local cells.
- Mode is chosen at construction. Use a host-owned Session for split-footer mode.
  A sized memory host can exercise split rendering without changing terminal
  modes. The default terminal factory and the `alternateScreen` argument keep
  their earlier behavior.
- `ExternalOutputWriter` is an explicit `TextWriter`. Capture is the split default
  and requires split mode; the other modes default to passthrough. Pass the writer
  to your log producer or use it directly. `Console.Out`, stderr, descriptors, and
  native/child-process writes are left alone. Passthrough writes UTF-8 to the same
  Session sink; in split mode they are raw terminal bytes and may disturb the
  footer until it repaints. They do not emit a capture event. The route accepts
  writes during the active run, after initial `Resized`; `Flush()` seals a partial
  captured line. A completed `WriteLine` or `Flush` acknowledges admission only.
- Capture treats output as plain text. It filters ANSI controls across writes,
  handles CRLF and replacement of the current unfinished line by bare CR, and
  uses native text for tab expansion, wrapping and display widths. LF, `Flush`,
  a later structured append/reset, or shutdown seals the partial line. A write
  is bounded to 65,536 UTF-16 code units. Unlike upstream Core's streaming byte
  decoder and `stdout` interception, there is no process-global redirect or
  automatic dropping of old lines. The queue holds up to 64 entries and the
  native split copy budget (default 1 MiB at 24 bytes per cell); an over-limit
  submission throws. A snapshot that cannot be encoded into an empty native
  output queue faults the run instead of silently discarding output.
- Structured output uses `WriteToScrollback(text)` or
  `WriteToScrollback(height, scene => …)`; build renderables against the supplied
  scene. A disposable `CreateScrollbackSurface(height)` is reusable: populate
  its root and call `Append()` to snapshot it at the current width. Pass
  `startOnNewLine` / `trailingNewline` explicitly to control snapshot boundaries.
  Surfaces share `ResourceContext` and the owner, but have separate native
  Sessions/roots. They have no terminal transport or host of their own. Capture
  and append on the host owner, and dispose surfaces when finished. The host
  also retires forgotten surfaces at shutdown. Detached Sessions reject transport
  cancellation. `ExternalOutput` reports queued snapshots on the owner with source,
  optional text and dimensions before native submission. A handler can write
  again without nesting notifications. Stop can suppress queued notifications
  while still draining accepted snapshots.
- Resizes wait for any outstanding footer presentation; regular resizing also
  waits for the scrollback already queued when the first resize was requested.
  Later writes do not extend that wait, even when resize requests coalesce.
  A snapshot retains the width at which it was captured. Native owns the append cursor
  and scroll region. Existing terminal history is not reflowed by the host. If
  the terminal is only as tall as the footer, there is no persistent visible
  output pane. `ResetSplitFooterForReplay(clearSavedLines: …)` places an ordered,
  explicit display reset before later scrollback; saved terminal lines are only
  requested to clear when opted in, and support depends on the terminal.
- Frame-only `Pause()` leaves output queued for the next paint. Terminal suspend
  clears a previously drawn footer and restores the input modes. Queued snapshots
  can wait for resume; an already queued replay reset drains before suspension.
  Normal stop drains accepted snapshots and a final partial line, clears the
  displayed footer, and then delivers native restoration before releasing stdin.
  The scrollback flush and native close share the five-second graceful deadline.
  Split mode over a blocking stdout TTY first tries checked `ot_session_post_stdout`;
  an already nonblocking descriptor, or an unsupported result before delivery,
  selects the existing cancellable copied-output sink. The pinned ABI has no
  asynchronous completion notification for a posted prefix, so the owner uses a
  bounded-rate timer to collect it. Cancel/close never releases stdin while that
  accepted prefix can still write, even if the underlying write stalls past the
  graceful deadline. Process fd flags stay unchanged.

Try `--split-mode` or `--streaming-footer` in the [sandbox](../../Bbt.OpenTui.Sandbox/README.md).

## Keyboard and paste input

```csharp
using Bbt.OpenTui.Input;

host.KeyDown += (_, key) =>
{
    if (key.Key == "escape" ||
        (key.Key == "c" && key.Modifiers.HasFlag(KeyModifiers.Control))) host.Stop();
    else if (key.Text is not null) text.Content += key.Text;
};
host.Paste += (_, paste) => text.Content += paste.Text;
```

`KeyDown`, `KeyUp` and `Paste` use owned typed payloads on the same UI thread as
tree updates. Host listener lists are snapshotted at event entry. `PreventDefault`
does **not** skip user listeners; `StopPropagation` stops subsequent listeners and
the focused-target stage. Both flags are independent and monotonic. `Target` is the
focused node frozen at entry, or null when none is eligible; `CurrentTarget` is that
node only while its own handlers run. Handler failures from terminal input
stop/fault the run after cleanup, like other runtime events.

The legacy subset includes UTF-8 scalar text, ordinary/control keys, Alt-prefixed
text, CSI/SS3 navigation, Shift-Tab, F1–F12, application keypad and xterm modifier
bits (Shift/Alt/Control/Super/Hyper). `Key` uses lower-case names; CR is `enter`,
LF is `linefeed`, uppercase ASCII has Shift plus its original `Text`. Text retains
whole Unicode scalars (including supplementary characters); combining/ZWJ clusters
can span multiple keys and are not claimed to be single physical key strokes.
Legacy bytes produce presses only, never invented repeats or releases; those require
the negotiated kitty protocol below. Normalized injection can deliver all three kinds.
Recognized terminal replies are not treated as typing. The managed decoder emits
`Key == "unknown"` for unrecognized complete key sequences; the native option can
classify them as internal replies instead. `Code` identifies recognized sequence keys,
e.g. `[A` or `[57358u`; `KeyCode` identifies the numeric Kitty key, independent of `Text`;
`BaseLayoutCode` is the optional base-layout scalar for a printable Kitty key; an
invalid optional scalar is ignored without discarding the primary key. None of
these fields changes existing shortcut matching or Ctrl+C policy. Both parsers
distinguish Alt+Linefeed from Alt+Enter and apply .NET casing to synthesized Kitty
text. Native intentionally keeps the pin's legacy Terminal.app Option+Left/Right
mapping for `ESC B` / `ESC F`; Managed (including Shadow delivery) treats these
same bytes as Alt+Shift+B/F with text.

Bracketed paste produces exactly one `PasteEventArgs`, including empty paste,
newlines and embedded escape bytes. Delimiters are excluded from owned `Bytes`;
`Text` decodes their UTF-8 with replacement fallback. No synthetic keys, ANSI
stripping, newline normalization or widget-level length limits are applied here.
Native terminal setup/restoration continues to own bracketed-paste mode; no second
managed terminal setup is introduced.

| Boundary | Defined outcome |
| --- | --- |
| Read/chunk boundaries | No semantic effect; incomplete UTF-8 scalars and delimiters are retained. |
| Escape ambiguity | Managed: after 25 ms inactivity (configurable `options.Input.EscapeTimeout`), emit Escape; an unfinished ordinary CSI/SS3 emits Escape then its literal suffix. A plausible startup reply waits for compatible continuations after that deadline; an incompatible byte starts fresh input. Native: 20 ms from the pinned parser; unfinished units can be fragments or held replies/mouse/Kitty prefixes. A newly arrived native feed resolves an already-due unit before parsing its bytes. Timer wakeups never advance the native clock or split a later unit. |
| Incomplete UTF-8 | Wait for bytes without an Escape timeout, including Alt+Unicode. EOF emits a replacement character with the original pending bytes. Malformed UTF-8 before EOF follows .NET replacement in Managed mode; the pin can emit eight-bit Alt events instead. |
| EOF | Deliver previously queued bytes first, resolve pending Escape/UTF-8, emit unfinished paste once with `IsComplete == false`, then stop. |
| Stop/cancellation/failure | Stop consuming the current byte batch, discard partial parser state, cancel timers and join the single input source. No partial paste is committed, and bytes after a stopping handler cannot turn normal shutdown into a parser-overflow failure. |
| Buffer limits | Default 256-byte escape sequence, 1 MiB paste plus a bounded delimiter/scalar suffix. Configurable via `TerminalInputOptions`. The native parser additionally has fixed pending-unit limits (256-byte CSI/SS3, 4 KiB strings) and eight associated-text scalars per key. Observed overflow/truncation faults with `IOException`; a paste is never split or silently truncated. |

`CliRendererOptions.Input.ParserMode` defaults to `Managed`. `Native` opts into
the checked parser on the **same** Session. `Shadow` keeps Managed delivery and
compares a passive Native lane, without running application handlers or terminal
control twice. Read observations with `host.DrainInputParserDifferences()`; the
bounded snapshot is also available after shutdown. Treat summaries as sensitive
input diagnostics; they can contain key names and input fingerprints. See
[the #94 evidence and exact pin differences](../../native/CONTEXT-INPUT.md).

`HostedRuntimeDriver.InputAsync` accepts raw bytes through the host's input-source
seam or normalized payloads; normalized injection copies the payload and resets its
dispatch flags. Its manual clock exercises Escape timeouts without sleeps.

## Focus and keyboard/paste dispatch

```csharp
Field name = new(host.Context) { Focusable = true };
host.Root.Add(name);
name.Focus(); // No-op when not focusable, hidden, detached or already focused. Disposed throws.
host.KeyDown += (_, key) =>
{
    if (key.Key != "tab") return;
    key.PreventDefault();   // Suppresses the focused control's default, not its listeners.
    key.StopPropagation();  // Also keeps this key from reaching the focused control.
    other.Focus();          // The newly focused control does not receive this same key.
};
name.KeyDown += (_, key) => { if (key.Key == "enter") key.PreventDefault(); };
```

One context has one `Focused` target, also exposed by the host. `Focusable` defaults
to false. `HasFocusedDescendant` is true on ancestors of that target, not on the
target itself, and follows a reparent that stays effectively visible. `GotFocus` and
`LostFocus` use the same `FocusChangedEventArgs` as host `FocusChanged`: previous,
current and a reason (`Explicit`, `Hidden`, `Detached`, `Disposed`, `Unfocusable`).
This is widget focus. `TerminalFocusChanged` remains the terminal window signal.
The owner mirrors accepted eligible focus to the native scene before notifying
listeners, so native focus-dependent painting follows the managed transition.

| Transition | Observable result |
| --- | --- |
| `Focus` / `Blur` before `RunAsync` | Dispatches to the existing Context owner. Ineligible `Focus` and `Blur` of an unfocused node do nothing. |
| A → B | Flags update first. Then A's `CommitFocusedValue` (focus is already false), A's `LostFocus`, B's `GotFocus`, and host `FocusChanged`. All observe the new target. |
| Request during a notification | Queued until the current transition finishes, then revalidated. A node hidden or disposed in the meantime is skipped and never receives `GotFocus`. |
| Hide, detach, dispose, or `Focusable = false` | Clears focus. Hide and detach commit; disposal and becoming unfocusable do not. Reattachment or showing does not restore focus. Reparenting within the visible tree keeps it. |
| Ancestor hidden or disposed | The focused descendant is cleared too, and descendant cleanup registrations suspend. |

Keyboard and paste do not bubble through ancestors, and Tab is not a built-in
traversal. For one event:

1. Snapshot the eligible focused node and the host listener list. Run host handlers.
2. If propagation continues and that same node is still eligible and focused, run the
   listener list captured at entry. Subscriptions added during the event wait.
3. Revalidate after every callback. If the original node is no longer the focused
   target, skip its remaining listeners and its default. The newly focused node does
   not receive this event.
4. Run `OnKeyDown` or `OnPaste` only when that stage was reached, the node is still
   the target, and `DefaultPrevented` is false. `KeyUp` has no default. `StopPropagation`
   from a target listener skips later target listeners but not a default already reached;
   a handler that wants both calls both methods.

`CommitFocusedValue(FocusChangeReason)` is the widget hook for a blur value commit.
Input widgets (#47) use it; disposal and shutdown do not call it, so teardown is not
a submission. Blur and focus both request a render, so focus-dependent styling repaints.

Built-in widget defaults resolve keys through `KeyBindingMap<TAction>` in `OnKeyDown`, so the
rules above decide whether a binding runs: `SelectRenderable` navigates and activates only as the
original target with its default not prevented. See [select and key bindings](../Renderables/README.md#select-and-key-bindings).

## Terminal protocols, mouse and focus

```csharp
host.Mouse += (_, mouse) =>
{
    if (mouse.Kind == MouseEventKind.Scroll) Scroll(mouse.Scroll);
    else if (mouse.Kind == MouseEventKind.Down && mouse.Button == MouseButton.Left) Click(mouse.X, mouse.Y);
};
host.TerminalFocusChanged += (_, focus) => dimmed = !focus.IsFocused;
host.CapabilitiesChanged += (_, capabilities) => status.Content = capabilities.Name;
```

Requests are configured with `CliRendererOptions.Input` (`TerminalInputOptions`):
`UseMouse` and `MouseMovement` (both default true), `KittyKeyboard` flags (default
`Disambiguate | AlternateKeys`; add `EventTypes` for repeat/release) and
`CapabilityTimeout` (5 s). Kitty flags apply to host-created terminals; an active
host can change them through `SetKittyKeyboardFlags` on its owner thread. A borrowed
renderer keeps its own Session's intent. The checked Session owns every ANSI
mode change; the managed host never writes escape sequences itself.

`SynchronizedOutput` is `Auto` (default), `Always`, or `Never`. Auto follows the
pinned native policy, including DECRQM/DA1 settling on a remote endpoint and
separate detection of a host-side multiplexer. `Remote` is nullable: true/false
forces remote/local; null infers from environment hints. `Environment` replaces
the selected local detection hints with a copied map (an empty map forwards
nothing). With `Remote = true` and no map, nothing is inherited. These are
detection hints, not changes to the process environment or an SSH transport.

| Phase | Behavior |
| --- | --- |
| Start | Checked `ot_session_set_screen` selects the screen and size. Checked `ot_session_setup_terminal` requests startup queries, kitty/mouse intent and synchronized-output policy. The pump drains setup packets before the initial frame. |
| Replies | Checked setup ends its query packet with DA1 (`CSI c`), including inside tmux. Split reply prefixes can wait for `CSI ? … c`, not a fixed 500 ms inactivity window. The 5 s `CapabilityTimeout` is a fallback if no DA1 arrives and starts after setup delivery; zero disables these startup expectations. Complete classified replies still go to `OT_CONTROL_CAPABILITY_RESPONSE` later. A changed snapshot forces repaint and raises `CapabilitiesChanged`; a reentrant change supersedes delivery of the older snapshot. |
| Pending cursor reports | Setup asks for one cursor report plus two explicit-width probes unless `OPENTUI_FORCE_EXPLICIT_WIDTH=0`/`false` skips the probes. Matching `CSI row;col R` replies consume these expectations until the count, DA1 or the backstop ends them. DA1 ends parser expectations even if that reply waits in the ordered control queue. Without a cursor expectation, `CSI 1;n R` can be legacy modified F3; Native reserves that form for replies when Kitty is active. Memory hosts without setup and borrowed renderers send no new queries and expect no cursor replies. |
| Kitty keyboard | `NegotiatedKittyKeyboard` is the renderer's requested flags once native reports support (native pushes exactly those), otherwise `None`. Only then are `CSI … u` and `CSI …;mods:event` sequences decoded as kitty keys, with `Repeat` (to `KeyDown`) and `Release` (to `KeyUp`), the Meta modifier, associated text and kitty key names (`kp0`, `leftshift`, `mediaplay`, …). Caps/Num Lock are reported in `KeyEventArgs.Locks`, not `Modifiers`, so shortcut matching is the same as on legacy terminals; Caps Lock uppercases synthesized text. |
| Traditional terminals | Legacy keys keep working. xterm modifyOtherKeys (`CSI 27;m;c ~`, `CSI c;m u`) are decoded as presses with `Protocol == ModifyOtherKeys`. Event-type subparameters without negotiation produce `unknown`. |
| Mouse | SGR (1006) and X10 reports become zero-based cells, including extended buttons `Button8`–`Button11`. Motion is a drag while an unreleased button is tracked; only left drag initiates capture. `SgrPixelCellSize` declares a preconfigured pixel source (1016): `Pixels` stores zero-based pixels and `X`/`Y` stay zero-based cells for the [pointer route](#pointer-routing). X10 remains cell-based. Coordinates are not clamped. Disabling `UseMouse` clears tracked presses, capture and hover, and invalidates the rest of any pointer report already in flight even if reporting is immediately re-enabled. |
| Terminal focus | `CSI I`/`CSI O` become deduplicated `TerminalFocusChanged` events (`TerminalFocused` holds the last state). Focus regained after a blur re-sends all active modes through native `restoreTerminalModes`, because some terminals drop them while unfocused. |
| Resize / pause | No capability renegotiation or mode change. Pending cursor-report expectations and button state are retained. A terminal cell size change triggers a new pixel probe. |
| Suspend / stop | Parser partial sequences and button state are discarded; the capability timer is disposed. The checked suspend/close pump pops kitty flags and disables modifyOtherKeys, mouse, focus and bracketed paste before leaving the alternate screen. A borrowed renderer outlives the run, so the host disables the mouse reporting it enabled. |

Automatic capability and focus-restoration controls preserve arrival order when
ordinary output is temporarily full and retry after actual delivery or a checked
idle observation, not on a polling timer. Typing is not held behind that queue.
The host retains at most 32 owned replies (each no larger than the native 4 KiB
packet limit) and one coalesced pending restore. Excess new replies, invalid or
unsupported packets, and controls still rejected at checked idle are discarded.
Suspend and stop discard pending unadmitted controls; already accepted bytes
still follow the native Session’s delivery/cancellation rules.

The checked mouse control enables 1006, not 1016. Pixel decoding is opt-in for a
source already supplying 1016 with the declared positive cell dimensions; it does
not activate 1016, infer it from `Capabilities.SgrPixels`, guess from coordinates,
or derive the mouse cell dimensions from pixel resolution. Unsupported mouse
reports include wheel releases, SGR zero coordinates and urxvt (1015). DA2/DA3
and other `CSI >`/`CSI =` replies can reach raw input handlers; Kitty graphics
capability replies take the private native path. The pinned Native parser does
not frame PM strings and can interpret their bytes as ordinary/Alt keys; Managed
frames them as control strings.

`HostedRuntimeDriver(terminal: true)` runs native terminal setup against memory output,
so tests feed real reply bytes through the production pipeline. `--protocol-check` is
an interactive diagnostic; `native/verify-host.py` drives it as a fake kitty terminal.

## Pointer routing

```csharp
panel.PointerDown += (_, pointer) => grabbed = pointer.LocalPosition;
panel.PointerDrag += (_, pointer) =>
    panel.Layout = panel.Layout with
    {
        Inset = new() { Left = pointer.Position.X - grabbed.X, Top = pointer.Position.Y - grabbed.Y }
    };
```

Native paint records hits in paint order and clips them to ancestor overflow. A mouse report resolves
against the **presented** hits. Pending, skipped and cancelled frames don't publish draft hits. A real
size change clears the native hits until another frame presents. If a mouse report runs after the
delivery endpoint but before the queued host progress callback, the host publishes the due hover/frame
notifications first, then applies any deferred resize before routing the report.
If output has since failed or the Session closes scene admission, skip the hover query but still raise
`FrameRendered` for an already delivered frame. The host surfaces the failure before routing more input.
`Position` is the absolute, zero-based cell; `LocalPosition` is relative to the recipient's last
completed native paint bounds. Those bounds can advance during preparation even while hit identity
still comes from the previous presentation.

```csharp
CellPoint cell = new(2, 1);
Renderable? node = host.Context.HitTest(cell);  // presented hit, only if still eligible
string? url = host.Context.GetLinkAt(cell);    // owned copy from native CURRENT cells
```

`GetLinkIdAt` and `GetLinkAt` read the encoder's **CURRENT** cells, not the hit list or last
delivered snapshot. A pending commit can advance those cells before its output is delivered.
So can a `Skipped` or `Failed` commit that reached encoding; a skip before encoding leaves CURRENT
alone. After transport failure, both link queries report `OT_OUTPUT_FAILED` even though the presented
hits and delivered capture remain readable before Session teardown.
`GetLinkIdAt` returns zero for no link; IDs are Context-local and do not retain a pool entry. Use
`GetLinkAt` for an ID-to-URL copy in one owner turn. None of these methods paints or waits for output.

| Report | Delivery |
| --- | --- |
| Down, move | The hit node, then each ancestor. `StopPropagation` ends the walk; `PreventDefault` skips pointer defaults, including a selection start. |
| First left drag | Captures the node under the pointer unless default was prevented. Later drag reports stay on it, including outside its bounds. Slider, scrollbar thumb/arrow, and selectable-text presses can capture immediately. |
| Initiating button up while captured | `PointerDragEnd`, then `PointerUp`, on the capture owner, then `PointerDrop` on the node now under the pointer. Other buttons deliver ordinary `PointerUp` without ending capture. An unidentified X10 release ends the current capture. |
| Move or drag onto a different node | `PointerOut` on the node left, then `PointerOver` on the node entered. The capture owner does not get `PointerOut` while it holds the drag. |
| Scroll | The hit node, or the focused node when the wheel lands on the root or misses the tree. |
| After a presented frame | Hover is rechecked, so a mutation under a still pointer enters and leaves like a move. |

Hiding, detaching or disposing the capture owner clears the capture, and showing it again does not resume the drag.
An unfocusable slider or scrollbar cannot acquire capture; ordinary nonfocusable renderables can still capture.
Every shared capture loss invokes the owner's protected `OnPointerCaptureLost` cleanup hook, after capture
changes, even if release defaults were prevented. Sliders and scrollbars clear gesture state there, so a
later automatic capture cannot resume a cancelled gesture. The hook is not a successful completion event.
Scrollbar hit tokens for the native track and arrows route to the scrollbar, with its focus and capture
identity. The pin excludes only one native node number during capture, so private parts can still be the
top native hit while the public bar owns capture; a hit on one of those parts does not send a drop to itself.
The same eligibility walk releases hover. Host `Mouse` runs after the pointer route if propagation
of the terminal report hasn't already stopped. `StopPropagation` in a host mouse listener only stops
subsequent host listeners.

Selection capture keeps its owner in the presented native hit list so native overlap
and clipping still determine the other selection endpoint. The host's selection
methods and `Selection` event share the Context's coordinator. See
[scene selection](../../native/CONTEXT-SELECTION.md) for gesture and copy policy.

## Rendering diagnostics

```csharp
using Bbt.OpenTui;
using Bbt.OpenTui.Renderables;

await using var host = CliRenderer.CreateTerminal(options: new()
{
    DebugOverlayEnabled = true,
    MaxStatSamples = 120,
    MemorySnapshotInterval = TimeSpan.FromSeconds(3),
});
host.Root.Add(new TimeToFirstDrawRenderable(host.Context));
host.KeyDown += (_, key) =>
{
    if (key.Key == "o") host.ToggleDebugOverlay();
    if (key.Key == "q") host.Stop();
};
host.FrameRendered += (_, _) =>
{
    RendererStats stats = host.GetStats();  // On the owner; safe to retain after the run.
    uint latestCells = stats.Native.CellsUpdated;
};
await host.RunAsync();
```

- On the owner during a run, use `GetStats()`, `GetNativeStats()` and
  `GetSchedulerState()` directly or through `InvokeAsync`. They do not submit
  frames or wait for output. `Renderer.GetStats()` and `NativeSession.GetStats()`
  read the native part without a host. The native count, cell updates and native
  timings describe completed Session presentations (including split scrollback);
  `OutputWriteTime` measures enqueue into the native output feed and excludes
  transport wait and terminal delivery. `FrameWork` advances only when a scene
  frame presents. An unchanged submitted frame can present with zero damaged
  rows. A truly idle scheduler presents nothing.
  `RequestFullRepaint()` forces encoding of the viewport without forcing native
  layout or repaint of unchanged scene content.
- Host `FrameAttempts` counts entries to preparation, including interrupted or
  uncommitted attempts; `FrameRendered.FrameId` (also in scheduler state) tracks
  commits and is a separate sequence from native `FrameWork.FrameId`.
  `PresentedFrames` counts observations at the host's delivery endpoint. Host
  frame time includes output wait and ends when the owner observes delivery;
  the callback time covers synchronous pre-layout callbacks and animation.
  FPS is the rounded rate over the latest observed window of at least one second;
  it is recalculated on presentation, so it can retain the last reading while idle.
  History is off by default (`MaxStatSamples = 0`), or retains the latest bounded
  sequence in arrival order (maximum 4,096). `ResetStats()` clears host counters,
  timing and memory; outstanding attempts started before reset do not fill the
  new samples. It leaves native figures, frame IDs and frame scheduling alone.
- `GetSchedulerState()` shows paced/scheduled work, preparation, publication,
  presentation or retry pressure, and deferred host work such as startup or
  resize. `IsIdle` describes the public frame scheduler snapshot. It need not
  mean unrelated output drained; future animation wakes are visible but do not
  prevent frame idle. A paused scheduler can be idle with dirty/live work.
- An optional `MemorySnapshot` event follows `FrameRendered` on the owner.
  The first eligible presentation samples, then at most once per configured
  interval. Sampling never arms a timer, forces GC or requests a frame.
  The estimates are process-wide .NET GC used and committed bytes; they exclude
  native allocations and do not cover total process memory. The native overlay's
  32-bit memory fields saturate at `uint.MaxValue`; its JavaScript array-buffer
  field has no managed equivalent. Subscriber failures fault the run after
  cleanup, like other host events.
- `ConfigureDebugOverlay(enabled: ..., corner: ...)` and `ToggleDebugOverlay()`
  change checked Session intent and request a paced frame when it changes.
  The native overlay needs at least 42×13 viewport cells. It shows the last
  available sample as of encoding and can cause full-row diffing; leave it off
  when comparing retained work. `NativeSession.SetDebugOverlay` and the low-level
  `Renderer` facade only set intent. The encoder adds the overlay after the copy
  of the DONE draft. You can see it in output bytes (including memory output);
  it is absent from `CaptureFrame()` and the hit list.
- `DumpHitGrid()` explicitly asks native to write `hitgrid_<unix-seconds>.txt`
  in the working directory. It uses viewport-local **presented** native tokens,
  printing the last digit or `.` for a miss. It does not resolve managed objects,
  advance a pending frame or touch terminal output. The filename has one-second
  resolution and native I/O can overwrite a previous dump or fail silently;
  use a trusted working directory. Nothing dumps automatically.
- `TimeToFirstDrawRenderable.Elapsed` is time since creation of the owning
  Context, based on its `TimeProvider`. It is null until the first recorded
  draw of its intersecting text row, even if that frame is later cancelled or
  fails. `Reset()` clears it and requests a draw without changing its clock
  origin. Unlike upstream's process time origin and centered text, the managed
  marker fits from the left of its native box at whole graphemes; the default
  box is centered, one row tall, full width and nonshrinking. Configure
  `Foreground`, `Label` (single line, at most 256 UTF-16 units) and `Precision`
  (0–9 decimal places, default 2).

### Managed `OTUI_*` environment settings

The managed host honors **only `OTUI_SHOW_STATS`**, read once per host at
construction. `true`, `1`, `on` and `yes` (case insensitive) enable it; any other
explicit value disables it. `CliRendererOptions.DebugOverlayEnabled` takes
precedence. If both are absent the Session's current intent is preserved (off
on a new Session); the setting takes effect when the host is admitted to run.
It works in memory and terminal hosts and is independent of `Environment`, the
map of terminal detection hints. The host does not set or forward this variable.

Use explicit `ScreenMode`, `ExternalOutputMode`, `Input.ParserMode`, and
`DrainInputParserDifferences()` instead of upstream's `OTUI_USE_ALTERNATE_SCREEN`,
`OTUI_OVERRIDE_STDOUT`, `OTUI_NATIVE_INPUT_PARSER` or `OTUI_NATIVE_INPUT_SHADOW`.
`OTUI_DEBUG`, `OTUI_STDIN_LOG`, `OTUI_DUMP_CAPTURES`, `OTUI_DEBUG_FFI`,
`OTUI_TRACE_FFI`, `OTUI_USE_CONSOLE`, and `OTUI_NO_NATIVE_RENDER` do not activate
capture, logging, hooks, or transport changes. The host also does not apply
`OTUI_STDOUT_THREAD`, `OTUI_PALETTE_IDLE_TIMEOUT_MS`, `OTUI_ASSET_ROOT`, or the
Tree-sitter variables. The native pin can read `OTUI_GHOSTTY_LOG_LEVEL`
internally, but the managed host installs no process log callback. Existing
`OPENTUI_*` terminal detection hints are a separate native policy.

See the [pin and allocator details](../../native/CONTEXT-DIAGNOSTICS.md) and run
`--demo native-diagnostics --interactive` in the [sandbox](../../Bbt.OpenTui.Sandbox/README.md).

## Deterministic headless driver

For application tests, use [`Bbt.OpenTui.Testing`](../../Bbt.OpenTui.Testing/README.md).
Its public `TestRenderer` shares the driver described below.

`Bbt.OpenTui.Testing/HostedRuntimeDriver.cs` drives the production `CliRenderer`
over one checked Context/Session, with memory output, explicit dimensions and a
shared manual `TimeProvider` (10 FPS, so one frame interval is 100 ms). The owner
uses that same clock for input, frame pacing and native pump deadlines. The harness
does not replace native layout, paint or hit testing. Drive it from the test, not
from an application callback or through concurrent clock-advancing operations.

```csharp
await using HostedRuntimeDriver driver = new(width: 24, height: 5);
TextRenderable label = new(driver.Host.Context) { Content = "0" };
driver.Host.Root.Add(label);
driver.Host.KeyDown += (_, key) => { if (key.Key == "up") label.Content = "1"; };
await driver.StartAsync();                     // Initial Resized, layout, paint and commit.
await driver.InputAsync("\x1b[A");             // Raw bytes through the input source and decoder.
Assert.AreEqual(1, await driver.RunUntilIdleAsync());
FrameSnapshot frame = await driver.CaptureAsync();
Assert.AreEqual("1", frame.GetText(0, 0, 1));
await driver.DispatchAsync(() => Assert.AreEqual(new CellRect(0, 0, 24, 1), label.Bounds));
```

| Operation | Behavior |
| --- | --- |
| `StartAsync` | Starts the run and drains ready owner work. This can include the first presentation with memory output, but does not wait for a blocked transport. |
| `DispatchAsync` / `ReadAsync` | Runs a callback on the UI thread after previously queued work. A callback failure is reported to the caller and the host keeps running. Read tree state, geometry and `Frames` this way. |
| `InputAsync(bytes or string)` | Raw terminal bytes (UTF-8 for a string) through the host's input source, as the terminal reader delivers them. |
| `InputAsync(InputEventArgs)` | Routes a copy of a normalized payload like decoded input. |
| `ResizeAsync` | Reports dimensions through the input source; if deferred, the latest size applies after preparation or presentation completes. |
| `EndInputAsync` | Terminal EOF: queued bytes decode, pending Escape/UTF-8/paste resolve, the host stops and the run is joined. |
| `AdvanceAsync` | Moves the manual clock (default one frame interval), firing due timers. |
| `StateAsync` | After ready work, observe frame demand, owner FIFO and release/close work, pending output, in-flight writes and known failure, deferred host work, timers and the native pump deadline. Does not move the clock or join a stopping run. |
| `RunUntilIdleAsync(maxPasses)` | Drains ready owner turns and advances to the next due timer until genuinely idle. Returns the number of commits (including skipped attempts) after the first FIFO observation. Bounds timer advances, consecutive ready passes and asynchronous settling (20 each by default). `maxPasses: 0` only observes. An endless live loop or blocked output throws `TimeoutException` with diagnostics. |
| `CaptureAsync` | One FIFO read of the owned **last presented** cells. It neither drains later work nor paints, advances time, or waits for a pending frame or run shutdown. Before the first presentation it throws `InvalidOperationException`, even if a frame has been admitted. |
| `StopAsync` / `DisposeAsync` | Stop and join the run. Disposal also releases the owned context and every node; repeated disposal does nothing. |

Dispatcher operations drain ready owner work, including a frame that was already
due. This is not a presentation fence. Outside shutdown, only `AdvanceAsync` and
`RunUntilIdleAsync` move time. A mutation inside the pacing interval waits for the
clock, while one made after an idle interval can commit without an advance. Work
that keeps requeueing itself throws `TimeoutException` after a bounded number of
passes. Terminal shutdown also advances exactly to armed native close deadlines
after dispatch stops; blocked output still requires actual transport progress.

Idle means no queued owner/input/dispatch work, no runnable or scheduled frame,
no deferred host work, no pending output (including bytes **after** a presented
frame and a Stream's in-flight flush), and no timer or native pump deadline. A
paused host may be dirty or live without requesting a frame. A normally stopped
memory host may still have accepted output to deliver; stop alone is not idle.
Once no timer or runnable turn can help, `RunUntilIdleAsync` reports a blocked
transport without polling it. For deliberate pressure, release the test's
transport gate and call `Session.NotifyWritable()` for a synchronous writer;
for a Stream, synchronize on its actual write/flush or a presentation event.
Do not advance an arbitrary timeout to pretend that an undelivered write settled.
Known output failure is not recoverable pressure: let the run finish its cleanup
and surface the error; any accepted in-flight write still holds its lease.
Escape/reply timeouts and the terminal capability window are timers too; with
`terminal: true`, startup may advance to `CapabilityTimeout` if no reply arrives.

Failure boundaries match production. Input, resize, frame callback and paint failures
stop the host and fault the run after cleanup. The driver operation that triggered the
failure rethrows the run's failure rather than a cancellation, and so does any later
operation. `DisposeAsync` rethrows a run failure that no operation observed, and any
additional cleanup failures behind an observed one. If a handler stops the host
normally (for example, Escape calls `Stop`), the operation that delivered the input
completes normally. After a normal stop, operations that need active dispatch
(including capture) reject. Capture does not join a stopping run: if rejected
or canceled, it reports an already-settled run failure if available, otherwise
the dispatch error. Previously returned snapshots remain usable after resize,
stop or disposal. A failed or skipped submission never replaces them.

Native retention verification is enabled by default. Use `sceneMode:
SceneTestMode.FullFrame` for a forced full-path control, or `SceneTestMode.Retained`
for ordinary retention without verification. A paint skip (zero damaged rows)
is not a skipped commit. See [the #95 contract](../../native/CONTEXT-HEADLESS.md)
for how to exercise and identify retained comparisons and run the focused tests.

## Console overlay

Choose `CliRendererOptions.ConsoleMode = ConsoleMode.Overlay` to capture
process `Console.Out` and `Console.Error` during terminal ownership. The overlay
renders after post-processing and also accepts `ILogger` messages. See the
[console guide](../../native/CONTEXT-CONSOLE.md) for input, bounds, copying,
capture lifetime and open-on-error behavior.

## Upstream relationship

Upstream's 0.8.4 imperative renderer/root/property model maps to C# naming,
typed size payloads, explicit resource ownership and asynchronous shutdown.
JavaScript event-loop semantics map to one managed owner thread and explicit
dispatch; live-request counters become leases and async JavaScript frame callbacks
become synchronous C# callbacks. One target FPS limit
applies to both one-shot and continuous frames (no separate upstream `maxFps`).
`Stop` retains A2's terminal shutdown meaning; `Start` controls continuous rendering
within a run, rather than restarting a stopped host. Pause does not suspend terminal
modes. Key/paste/mouse/terminal-focus payloads, independent cancellation flags and one
focused keyboard/paste target and pointer routing are implemented. Select navigation
and textarea/input have typed editing defaults. A key that changes focus is not delivered again, which is
the managed snapshot-at-entry rule rather than upstream's post-global handler
snapshot. Upstream reports kitty
repeats as presses with a `repeated` flag; here they are `KeyEventKind.Repeat`.
Upstream's `useKittyKeyboard` boolean becomes typed flags; mouse coordinates and
modifier sets are typed rather than raw button codes. Key naming adapts upstream
`return` to `enter`. The default managed path treats high-bit input as UTF-8.
Bounded buffering fails explicitly instead of truncating; EOF paste carries an
explicit incomplete marker.
