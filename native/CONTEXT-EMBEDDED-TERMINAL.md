# Embedded terminal (#124)

`EmbeddedTerminalRenderable` hosts the Ghostty VT emulator in OpenTUI **0.8.4**
(`d4a2af24ba50636da5f222367f91746a1bf89644`), checked Context ABI **2**. The
verified Linux x64/glibc binary includes the emulator. `NativeEmbeddedTerminal`
also exposes the checked emulator independently of a scene. Creation on a native
build without Ghostty VT reports `OT_UNSUPPORTED_RESOURCE`.

```csharp
var terminal = new EmbeddedTerminalRenderable(host.Context, new()
{
    Columns = 32,
    Rows = 6,
    MaxScrollback = 20_000,
});
host.Root.Add(terminal);
terminal.Write("hello \x1b[1;32mworld\x1b[0m\r\n");
terminal.Focus();
```

## Application-owned PTY

The application opens and configures the PTY, starts and reaps the child, and
handles EOF, cancellation, and I/O failures. Start the PTY at `terminal.Size`.
Set the child's `TERM` (for example `xterm-256color`) and optionally `COLORTERM`
as appropriate for the child. Subscribe before attaching the terminal or writing
child output:

| Direction | Contract |
| --- | --- |
| Child → renderable | Read bytes from the PTY master and call `terminal.Write(bytes)` in order. `Write` copies the bytes and dispatches synchronously to the Context owner; it can also be called from work queued with `host.InvokeAsync`. Preserve bytes rather than decoding each chunk to a string. Incomplete UTF-8 and escape sequences survive a write boundary. |
| Renderable → child | Enqueue **both** `Data` sources (`Input` and `Response`) to one ordered PTY writer. The event bytes are owned and can be queued without copying. Keep callbacks short and use the application's own backpressure/shutdown policy. |
| Resize | In `TerminalResized`, apply the new `(Columns, Rows)` to the PTY (e.g. `TIOCSWINSZ` on Linux). Order it with writes to the master. The event carries the accepted native grid size and fires only when it changes. |

All three events (`Data`, `TerminalResized`, `ScreenChanged`) run synchronously
on the Context owner. `Write` submits chunks of at most 1 MiB to the checked ABI,
requests a frame, and drains replies. A layout-driven resize also drains replies.
If a `Data` listener writes to the emulator or causes more input synchronously,
the resulting batches follow the current notification in order for every listener.
Disposal or host shutdown interrupts further delivery. A resize already accepted
by the emulator is reported on the same owner turn even if selection cleanup
hides the terminal or pauses frame processing.
The native reply queue retains at most 1 MiB; on overflow the renderable delivers
the retained prefix and discards the overflow, as upstream Core does. A caller
using `NativeEmbeddedTerminal.DrainResponses()` directly gets the checked
`OT_OUTPUT_BACKPRESSURE` status once and can retry to drain that prefix. Do not
retry the original child write to recover replies: native may already have parsed it.

When shutting down, stop posting new child output before disposing the node and
closing the PTY. Detaching a node retains its emulator. Disposing the node or its
scene releases the owned emulator and scene surface; the resource also participates
in normal Context teardown. No native calls run on a finalizer. Widget focus is
already accepted when focus data listeners run; callback failures follow the host's
ordinary input/scene failure policy. Terminal-window focus reports are separate.

## Layout, input and observation

- `Columns` and `Rows` constructor options set the starting grid. They default to
  valid integer point dimensions from `Layout`, otherwise 80×24. If `Layout` is
  omitted, the node starts with matching point dimensions. Use ordinary numeric,
  percent or flex layout to resize; the read-only `Size` reports the emulator's
  accepted dimensions. Native preparation resizes the emulator from positive,
  visible paint geometry, capping each axis at 65,535 and applying the Context's
  cell budget. Hidden, detached or culled nodes can retain their last grid until
  the scene prepares them again.
- `MaxScrollback` is a constructor-only **byte** budget (default 10,000; zero
  disables history). `Scroll` takes signed rows; `GetScroll()` queries the native
  offset, total and visible rows. The offset counts rows above the live screen.
  Vertical wheel reports that the child doesn't encode scroll by three rows when
  the pointer is inside the grid. Alternate-screen history and viewport changes
  follow the emulator.
- The node is focusable. Left click on a presented hit focuses it. Key presses,
  repeats, releases and paste go through the regular focused-widget dispatch and
  native mode-aware encoders. As elsewhere in .NET, host and widget input handlers
  run before widget defaults; `PreventDefault()` keeps the event out of the child.
  Meta maps to Alt, Super is distinct, and paste is limited to 1 MiB. Only the
  protocols enabled by the child and supported by the pin produce bytes. For
  example, duplicate mouse motion and mode 1016 pixel mouse produce no report,
  and the pin doesn't provide distinct buttons 8–11 or Kitty F26–F35 codes.
  Enhanced host shortcut keys without associated text are passed to the native
  key encoder without synthesized text. For legacy Ctrl+^ and Ctrl+_, the host
  supplies the corresponding printable key to the encoder so the child gets the
  control byte. Forwarded presses track their drag and release independently per
  button, including outside the grid. Terminal focus loss retires those routes.
- `Selectable` defaults to true. The shared selection coordinator uses native
  presented hits and local viewport cells. The ABI selects inclusive cell
  endpoints, inverts the selected text at compose, and copies the active screen's
  selection. It does not expand word/line gestures or expose a separate selection
  flag. `HasSelection` means the native selection returns nonempty text.
  Handling mouse input stops propagation to ancestors but preserves the shared
  capture and selection defaults. Disable `Selectable` for a child that exclusively
  manages selection. Child output, scrolling and grid resize invalidate a selection
  involving the previous viewport. New selection requires that viewport's compose
  and presentation, including when a prior frame is still pending on the writer.
  An existing native range stays copyable during a pending paint-only frame if
  its viewport revision has not changed.
- Native compose updates a retained buffer bound as a scene-owned custom node's
  body. The scene still decides order, opacity, clipping and hits. `BeforeRender`
  and `AfterRender` record onto the frame around this body; there is no writable
  embedded terminal surface in those callbacks. `CaptureScreen()` copies the last
  composed grid, excluding other nodes and frame hooks. Borrow the inherited
  `Surface` only for inspection; use `Invalidate()` to force a full redraw.
- `ScreenChanged` reports successful surface compositions during native frame
  preparation, including unchanged cells. A listener's output after compose
  requests a later frame. A layout retry that resizes the surface can compose again;
  a subsequent scene paint or output submission can be cancelled. This event is not
  a presentation fence or a dirty-content test. `Cursor` is a native observation
  of the latest compose, including visibility, shape, blink, wide-tail and RGB.
  Checked ABI 2 has no automatic Scene cursor binding for a custom surface, so
  this widget does not take control of the host cursor.
- `TransparentBackground` uses the host terminal's **default color intent** for
  the child's default background. It is not alpha transparency onto underlying
  cells. Explicit child colors are retained. The compositor draws the text grid,
  including wide glyphs and styles; it does not implement child Kitty graphics,
  Sixel or the Ghostty glyph protocol.

## Verification

`EmbeddedTerminalTests` uses production wrappers and the shared headless driver.
The Python 3 fixture starts a fixed local child on a Linux PTY and verifies exact
query replies, focus, mouse press/release, cursor-key and bracketed-paste bytes
read by the child. It checks the kernel PTY size after a `TIOCSWINSZ` and native
presented cells before and after reflow. Other cases cover clipping, selection,
Kitty key releases, scrollback, cursor, transparency, response overflow and
reentrant callbacks. The source-linked `FrameVerifier` runs the same cases plus
the scripted sandbox demo.

```sh
dotnet test Bbt.OpenTui.Tests -c Release --filter FullyQualifiedName~EmbeddedTerminalTests
dotnet run --project Bbt.OpenTui.Sandbox -c Release -- --demo embedded-terminal
dotnet run --project Bbt.OpenTui.Sandbox -c Release -- --demo embedded-terminal --interactive
dotnet run --project native/FrameVerifier -c Release -- EmbeddedTerminal --report
```

Pinned references: [checked header], [ABI implementation], [emulator],
[upstream component], [upstream guide].

[checked header]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/native/include/opentui.h
[ABI implementation]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/native/src/context-terminal-abi.zig
[emulator]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/native/src/embedded-terminal/main.zig
[upstream component]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/core/src/renderables/EmbeddedTerminal.ts
[upstream guide]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/web/src/content/docs/components/embedded-terminal.mdx
