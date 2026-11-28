# CliRenderer lifecycle and dispatch

`CliRenderer` runs the native scene on the existing `RenderContext.ResourceContext`
owner. Its `Renderer` uses that scene's exact Session. `Root` is exactly
`Context.Root`; construct renderables with `host.Context`.

This is the [#90 frame driver](../../native/CONTEXT-FRAMES.md) and
[#92 interaction](../../native/CONTEXT-INTERACTION.md) integration, not the full
package/build cutover. The terminal protocol and legacy widget sections below do
not describe fully migrated or verified widgets.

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

The source-linked `FrameVerifier` exercises the same host and native memory
output without terminal discovery, setup or stdin reads. The full sandbox is
still blocked by unmigrated library sources.

## Ownership and lifetime decisions

These are the implemented A2/A3/A4a/A4b/B2 subset of the
[imperative API contract](../../plans/003-imperative-api-contract.md) (#35).
That decision specifies the remaining widget design and illustrative examples.
Pointer routing (#43) and the select widget with shared key bindings (#44) are implemented;
text input widgets remain pending.

| Resource/operation | Contract |
| --- | --- |
| Created context | Host owns it, including detached renderables; disposed by `DisposeAsync`. |
| Supplied context/backend | Borrowed; require the same Session and keep both alive until shutdown completes. A supplied renderer requires its explicit context. |
| Created backend | The native backend is part of the Context/Session group at construction. Terminal mode setup is deferred. Stopping a memory host disposes only its borrowed renderer facade, not the native group. |
| `Root.Add`, `Remove`, node disposal | Existing tree semantics: add/reparent; detach without disposal; recursive subtree disposal. |
| `RunAsync` | One run per host; acquires context execution immediately. Queued work may be submitted as soon as it returns. |
| Cancellation / `Stop` / input EOF | Normal completion after input joins and run cleanup. Pending invocations are canceled; pending posts discarded. |
| Stopped memory/borrowed host | Tree and Session remain usable. Start another host over the same Session (with a live renderer facade) to run it again. |
| `DisposeAsync` | Idempotent stop/join plus owned context disposal, also valid before startup. Observe run failures through `RunAsync`. |

Never dispose supplied resources during a run. There is no second UI thread or
native global frame lock.

## Execution and errors

- Built-in tree operations dispatch to the canonical owner. Use host dispatch for
  compound operations and custom widget/application state while running. Do not
  hold locks across synchronous dispatch. `Children` is a membership snapshot.
- `Post(Action)` queues FIFO work. Unhandled posted callback, event handler,
  paint, startup, and input failures stop the host and fault `RunAsync` **after**
  cleanup. Cleanup failures are also reported by that task.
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

## Terminal lifecycle and test seams

Terminal construction allocates the native scene but does no terminal I/O until
`RunAsync`. Linux x64 stdin is an exclusive managed input lease. It saves termios,
enters raw mode before native setup output, polls for readiness with a bounded
timeout off the owner and observes size through stdin. `CreateTerminal(alternateScreen: false)`
selects the main screen; there is no split footer. The checked Session and its existing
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
resume-time `Resized` callback. Then it enables input and repaints the same tree
without probing again. This is independent of frame-only `Pause`/`Resume`.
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
| Resize / pause | No renegotiation or mode change. Pending cursor-report expectations and button state are retained. |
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
or derive pixel size from a resize. Unsupported or consumed without application
delivery: wheel releases, SGR zero coordinates, urxvt (1015), OSC 10/11 theme
replies and color-scheme notifications,
pixel-size (`CSI 4;h;w t`), DA2/DA3 and other `CSI >`/`CSI =` replies, kitty image
transport replies (images are deferred) and other OSC strings. Managed consumes
PM strings; the pinned native parser does not frame PM and can interpret its bytes
as ordinary/Alt keys instead.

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

Selection capture keeps its owner in the presented hit grid so native overlap
and clipping still determine the other selection endpoint. The host's selection
methods and `Selection` event share the Context's coordinator. See
[scene selection](../../native/CONTEXT-SELECTION.md) for gesture and copy policy.

## Deterministic headless driver

`Bbt.OpenTui.Tests/Harness/HostedRuntimeDriver` drives the production `CliRenderer`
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

## Upstream relationship

Upstream's imperative renderer/root/property model is preserved with C# naming,
typed size payloads, explicit resource ownership and asynchronous shutdown. The
native dependency for these checked runtime seams is OpenTUI 0.8.4 at `d4a2af24`.
The full package is still in cutover (#104). JavaScript event-loop semantics are adapted
to one managed UI thread and explicit dispatch. Against issue #37's fixed
`4954312d` reference, live-request counters become ownership-safe leases and async
JavaScript frame callbacks become synchronous C# callbacks. One target FPS limit
applies to both one-shot and continuous frames (no separate upstream `maxFps`).
`Stop` retains A2's terminal shutdown meaning; `Start` controls continuous rendering
within a run, rather than restarting a stopped host. Pause does not suspend terminal
modes. Key/paste/mouse/terminal-focus payloads, independent cancellation flags and one
focused keyboard/paste target and pointer routing are implemented. Select navigation
defaults are implemented; text editing defaults remain pending. A key that changes focus is not delivered again, which is
the managed snapshot-at-entry rule rather than upstream's post-global handler
snapshot. Upstream reports kitty
repeats as presses with a `repeated` flag; here they are `KeyEventKind.Repeat`.
Upstream's `useKittyKeyboard` boolean becomes typed flags; mouse coordinates and
modifier sets are typed rather than raw button codes. Key naming adapts upstream
`return` to `enter`. The default managed path treats high-bit input as UTF-8.
Bounded buffering fails explicitly instead of truncating; EOF paste carries an
explicit incomplete marker. The native pin is unchanged.
