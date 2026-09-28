# CliRenderer lifecycle and dispatch

`CliRenderer` composes the existing `RenderContext` (tree and Yoga owner) and
`Rendering.Renderer` (native backend). `Root` is exactly `Context.Root`;
construct built-in or custom renderables with `host.Context`.

```csharp
using Bbt.OpenTui;
using Bbt.OpenTui.Renderables;

await using CliRenderer host = CliRenderer.CreateTerminal();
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

The compiling counterpart is the sandbox's `--host-check` (`--interactive` for
terminal output). `new CliRenderer(width, height)` uses the same production host
with native memory output, without terminal discovery, setup, or stdin reads.

## Ownership and lifetime decisions

These are the implemented A2 subset of the
[imperative API contract](../../plans/003-imperative-api-contract.md) (#35).
That decision specifies the proposed event/focus/widget design and illustrative
examples; those wider APIs remain pending implementation.

| Resource/operation | Contract |
| --- | --- |
| Created context | Host owns it, including detached renderables; disposed by `DisposeAsync`. |
| Supplied context/backend | Borrowed; caller keeps them alive and exclusively available until shutdown/disposal completes. |
| Omitted context with supplied backend | Host creates and owns the context, but borrows the backend. |
| Created backend | Created at startup, disposed at the end of the run, including failures. |
| `Root.Add`, `Remove`, node disposal | Existing tree semantics: add/reparent; detach without disposal; recursive subtree disposal. |
| `RunAsync` | One run per host; acquires context execution immediately. Queued work may be submitted as soon as it returns. |
| Cancellation / `Stop` / input EOF | Normal completion after input joins and backend cleanup. Pending invocations are canceled; pending posts discarded. |
| Stopped host | Context remains usable on the caller's application thread. Start another host to run it again. |
| `DisposeAsync` | Idempotent stop/join plus owned context disposal, also valid before startup. Observe run failures through `RunAsync`. |

Never dispose supplied resources during a run. The native global gate serializes
native ABI calls; it does **not** dispatch managed tree operations.

## Execution and errors

- Construction and tree setup happen before running. During execution, tree
  reads, property changes, construction, tree operations, and disposal belong to
  the dedicated UI thread. Built-in property access and tree entry points diagnose
  off-thread access. Previously retained child-list views and custom widget state
  remain subject to the same rule; they are not thread-safe snapshots.
- `Post(Action)` queues FIFO work. Unhandled posted callback, event handler,
  paint, startup, and input failures stop the host and fault `RunAsync` **after**
  cleanup. Cleanup failures are also reported by that task.
- `InvokeAsync(Action)` reports callback exceptions to its returned task and keeps
  the host running. On the UI thread it executes inline. Completion acknowledges
  the callback, not presentation; a subsequent dispatched capture observes its frame.
- Callbacks are synchronous: do not pass `async void` lambdas, block on work that
  needs the UI thread, or await host disposal inside a callback. Perform async I/O
  outside dispatch, then dispatch its result. Call `Stop` inside callbacks.
- `Resized` runs on the UI thread with dimensions in cells, initially and after
  backend resize, before painting. `Resize` and `CaptureFrame` require UI access.
- This lifecycle implementation paints the initial tree and dirty trees after
  dispatched work. Frame pacing, animation/live updates, and skipped-frame retry
  scheduling belong to #37. There is no second layout or render tree.

## Terminal lifecycle and test seams

Terminal construction is inert until `RunAsync`. The Linux x64 input source saves
stdin termios, enters raw mode, and polls raw bytes with bounded cancellable delays.
It also samples terminal dimensions. It has a single-reader lease and injected
`TimeProvider`; it never leaves a blocked stdin read behind. The native renderer
owns ANSI setup/alternate screen and restoration through its existing disposal
path. Shutdown cancels and joins input, disposes the native renderer, then
restores termios and releases the input source's terminal lease. This keeps a new
host from acquiring the terminal before native restoration finishes. Native setup
failure and managed callback failure use the same cleanup.

Raw bytes enter one internal UI-thread input seam. Key/paste decoding and terminal
protocol negotiation/routing are pending #38/#39; no public key events or automatic
Ctrl+C handling are claimed yet. Use external cancellation or `Stop` for lifetime.
The default terminal source supports the package's Linux x64 RID. Do not run a
separate low-level terminal renderer or console reader concurrently with the host.

Internal backend/input factories let lifecycle tests inject input/startup failures
while exercising the production host and native memory renderer; A5 can build its
shared deterministic driver on these seams. `native/verify-host.py` runs the
production terminal host in a PTY, verifies raw mode, output, cancellation and
handler-failure shutdown, exact termios restoration and alternate-screen exit.
It runs with the standard `--test`/`--ci` build targets.

## Upstream relationship

Upstream's imperative renderer/root/property model is preserved with C# naming,
typed size payloads, explicit resource ownership and asynchronous shutdown. The
native dependency remains OpenTUI 0.5.11 at the repository lock's commit, rather
than the newer issue-reference commit. JavaScript event-loop semantics are adapted
to one managed UI thread and explicit dispatch. Focus, routed input/events,
`PreventDefault`/`StopPropagation`, and frame scheduling are later-stage work.
