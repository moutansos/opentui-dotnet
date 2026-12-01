# Console overlay — #112

`CliRendererOptions.ConsoleMode` is fixed for one host. The default `Disabled`
leaves the process writers and existing terminal behavior alone. `Overlay`
enables `host.ConsoleOverlay`, initially hidden unless `StartVisible` is true.
Hiding or blurring the overlay keeps capturing while the terminal is active.

```csharp
using Bbt.OpenTui;
using Microsoft.Extensions.Logging;

await using var host = CliRenderer.CreateTerminal(options: new()
{
    ConsoleMode = ConsoleMode.Overlay,
    ConsoleOverlay = new() { Position = ConsolePosition.Bottom, SizePercent = 30 },
});
TerminalConsole console = host.ConsoleOverlay!;
using ILoggerProvider provider = console.CreateLoggerProvider(LogLevel.Information);
ILogger logger = provider.CreateLogger("Application");
host.KeyDown += (_, key) =>
{
    if (key.Key == "`") { key.PreventDefault(); console.Toggle(); }
    if (key.Key == "q") host.Stop();
};
host.Resized += (_, _) => logger.LogInformation("Viewport ready");
await host.RunAsync();
```

Add the provider to an existing `ILoggerFactory` for application logging. The
provider is thread-safe, independently disposable and accepts log levels at or
above its configured threshold only while the host runs. It uses the supplied
formatter and records the category and optional exception text; it does not
persist structured state, scopes or event IDs. It never writes to another
logging provider or the process streams.

## Process capture and bounds

- An opted-in terminal host reserves capture before entering raw mode or sending
  setup or resume output. One host at a time can replace the process's
  `Console.Out` and `Console.Error`, from any producer thread. Memory/borrowed
  hosts can draw their own overlay using `ILogger`; they never redirect process
  writers. The renderer's native stdout transport does not use `Console.Out`.
- Suspension restores both original writers after ordered terminal restoration
  and termios cleanup. Resume reclaims them before entering raw mode. Stop,
  cancellation and faulted startup/shutdown keep the capture until the output
  restoration or abandonment fence and input cleanup then restore the original
  writer objects before the run settles. Held references to retired capture
  writers discard writes: they cannot forward into a later host's terminal.
  If external Context destruction rejects queued host teardown, the host waits
  for owner exit and faults any admitted suspend or resume that did not settle.
- Capture is for the managed `Console` properties. Do not keep and write to a
  pre-capture writer, replace the writers concurrently with the terminal host,
  or send bytes via `Console.OpenStandardOutput`, direct file descriptors or
  child process inheritance if you want them captured. The split-footer's
  explicit `ExternalOutputWriter` remains an independent, ordered route.
- Storage retains the newest **1,000 logical rows** across both streams and the
  logger, hidden or shown. Separate stdout and stderr partial lines are visible,
  even without `WriteLine`; writes extend their own stream's pending row until LF
  or `WriteLine`. CRLF becomes one break; remaining carriage returns and other
  C0/C1 controls (except tab) are displayed as `\xNN`. Invalid UTF-16 is replaced.
  Capture records at most **1,024 UTF-16 code units per row** and processes at
  most **16,384 per write or message/detail string**, followed by a truncation
  mark when data is dropped. The logger retains at most 256 code units of its
  category from creation and does not split a surrogate pair at that boundary.
  These bounds cover retained text, not application allocations inside a formatter.
  The native text view exposes the newest **3,000 wrapped rows** to scrolling.

## Display and input

The panel uses a same-Context native buffer and text view composited onto the
checked `DONE` draft **after** application post-processing and before commit.
Native owns text width, wrapping, viewport selection, clipping and drawing. The
panel does not add a retained scene node, restyle application nodes or rewrite
their native hit data. A late native width-method change rebuilds the overlay's
text view. Host mouse routing masks just the last delivered overlay rectangle
(local to the footer for split mode); a scene gesture already holding
capture keeps it through release. Application `Context.HitTest` still queries the
same native scene. Public console UI operations use the active owner and reject
frame preparation, suspend and shutdown; use `host.InvokeAsync` from other
threads. `PresentedBounds` tracks delivery, not requested position or a pending
frame. The independent native diagnostics overlay runs during encoding; if both
are enabled its cells may cover the console.

| Input while focused | Action |
| --- | --- |
| Up / Down, Page Up / Page Down | Scroll by a row or a page; the bottom follows new output |
| Shift+Up / Home, Shift+Down / End | First / last retained display rows |
| Ctrl+P / Ctrl+O | Previous / next edge in Top, Right, Bottom, Left order |
| `+` or Shift+`=`, `-` | Adjust size by five percentage points within 10–100 |
| Escape | Blur, keeping the console visible |
| Ctrl+Shift+C / `[Copy]` | Raise `CopyRequested` for nonempty selected text |

Position applies the percentage to rows for Top/Bottom and columns for
Left/Right, with a one-cell minimum. The default is Bottom at 30%. `Toggle`
cycles hidden → focused, blurred → focused, focused → hidden. There is no
reserved global toggle key. Reopening a hidden console returns to the log tail.
Host key/paste subscribers still run before console defaults; `PreventDefault`
skips console bindings. Widget key and paste targets
are suppressed while the console has input focus; their scene focus is retained.
The mouse wheel scrolls over the panel. Left drag selects native grapheme cells;
the endpoint clamps to the viewport and there is no timed drag autoscroll. A
drag freezes history updates until release; a subsequent history replacement
clears the native selection when the replacement presents. Copy continues using
the last presented overlay's selection while an incompatible draft is pending.
Explicitly hiding the console clears the selection immediately. Clicking outside
the panel returns keyboard input to the scene. A button is shown when subscribed
and there is room in the title.

Selection and the `CopyRequested` event perform no clipboard I/O. Applications
can use the owned `GetSelectedText()` string or explicitly call
`CopySelectionAsync(ClipboardDestination.TerminalOnly)` on the owner and await the returned
task off the owner. This uses the existing [checked clipboard policy](CONTEXT-CLIPBOARD.md),
including explicit host versus OSC 52 routing and native capability gates. The
copy action retains the selection. Like other host subscribers, an unhandled
copy subscriber failure faults the run. The sample previews selection in the
scene instead of accessing the clipboard.

## Unhandled failures

`OpenOnError` defaults to true in overlay mode. On an unhandled run failure,
the host attempts one final full-viewport diagnostic. It reserves the first
body rows for the exception type and the start of its message, wrapping at
native display width, then fills any remaining rows with the recent log tail.
It uses its only row for the exception in a one-row viewport. The diagnostic
does not change the normal log history. It uses the same Session and waits
up to one second for ordered output and presentation. It does not call the
application's frame, measurement, post-process or presentation callbacks again.
On a real terminal a delivered diagnostic remains visible for
`ErrorDisplayDuration` (two seconds by default; 0–30 seconds), then ordinary
terminal restoration continues. `RunAsync` still faults with the original error
after cleanup. A blocked, disconnected or uninitialized terminal or invalid
native scene can prevent a diagnostic frame. Normal stops and observed
`InvokeAsync` or recoverable `PostProcessFailed` errors do not open it. No
out-of-band write or file dump substitutes for a diagnostic frame.

## Upstream and verification

Based on OpenTUI **0.8.4**, `d4a2af24ba50636da5f222367f91746a1bf89644`, checked
ABI 2 (`packages/core/src/console.ts`, `packages/core/src/lib/output.capture.ts`,
and `packages/web/src/content/docs/core-concepts/console.mdx`). The pin defaults
to replacing JavaScript's global console, keeps a 1,000-entry hidden cache,
then up to 2,000 logs and 3,000 display rows in a visible overlay. The .NET
host uses one bounded per-run history in either visibility state. The panel
uses native character wrapping and explicit category/level styling. It has no
timestamps, stack-based caller inspection, key alias configuration, console
environment switches, automatic clipboard destination, or `Ctrl+S` file dump.

```sh
dotnet run --project Bbt.OpenTui.Sandbox -- --console-overlay
dotnet test Bbt.OpenTui.Tests -c Release --filter FullyQualifiedName~ConsoleOverlayTests
python3 native/FrameVerifier/verify.py
dotnet script --disable-isolated-load-context build.csx -- --ci
```

The FrameVerifier runs the shared headless cases and the actual sandbox PTY
probe in JIT, trimmed JIT and NativeAOT. The PTY checks normal, faulted and
signal-driven restoration, raw-mode boundaries, the explicit native selection
copy preview without clipboard I/O, and stdout/stderr writes after the run returns.
