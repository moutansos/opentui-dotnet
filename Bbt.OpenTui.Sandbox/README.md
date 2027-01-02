# Sandbox

An interactive playground for the pinned native engine. Every demo draws through the same
public wrappers a consumer would use.

The sandbox uses the pinned OpenTUI 0.8.4 checked Session and scene. Full CI runs
every demo headlessly and exercises the host, input and restoration under a PTY.
`native-flex-layout` computes standalone Yoga rectangles before submitting them
to `DemoPaintSurface` as drawing input.

```sh
dotnet run --project Bbt.OpenTui.Sandbox                       # interactive menu
dotnet run --project Bbt.OpenTui.Sandbox -- --list             # demo ids
dotnet run --project Bbt.OpenTui.Sandbox -- --demo native-flex-layout --frames 5
dotnet run --project Bbt.OpenTui.Sandbox -- --demo persistent-renderable-tree --frames 5
dotnet run --project Bbt.OpenTui.Sandbox -- --demo box-gallery --interactive
dotnet run --project Bbt.OpenTui.Sandbox -- --demo border-gallery --interactive
dotnet run --project Bbt.OpenTui.Sandbox -- --demo relative-positioning --interactive
dotnet run --project Bbt.OpenTui.Sandbox -- --demo layout-switching --interactive
dotnet run --project Bbt.OpenTui.Sandbox -- --demo nested-z-index --interactive
dotnet run --project Bbt.OpenTui.Sandbox -- --demo custom-renderables --interactive
dotnet run --project Bbt.OpenTui.Sandbox -- --demo editable-wrapped-text --interactive
dotnet run --project Bbt.OpenTui.Sandbox -- --demo select-menu --interactive
dotnet run --project Bbt.OpenTui.Sandbox -- --demo tab-select --interactive
dotnet run --project Bbt.OpenTui.Sandbox -- --demo slider --interactive
dotnet run --project Bbt.OpenTui.Sandbox -- --demo styled-text --interactive
dotnet run --project Bbt.OpenTui.Sandbox -- --demo text-nodes --interactive
dotnet run --project Bbt.OpenTui.Sandbox -- --demo text-selection --interactive
dotnet run --project Bbt.OpenTui.Sandbox -- --demo syntax-highlighted-code --interactive
dotnet run --project Bbt.OpenTui.Sandbox -- --demo line-numbers --interactive
dotnet run --project Bbt.OpenTui.Sandbox -- --demo text-table --interactive
dotnet run --project Bbt.OpenTui.Sandbox -- --demo markdown --interactive
dotnet run --project Bbt.OpenTui.Sandbox -- --demo input-form --interactive
dotnet run --project Bbt.OpenTui.Sandbox -- --demo scrollbox --interactive
dotnet run --project Bbt.OpenTui.Sandbox -- --demo sticky-streaming-log --interactive
dotnet run --project Bbt.OpenTui.Sandbox -- --demo terminal-controls --interactive
dotnet run --project Bbt.OpenTui.Sandbox -- --demo embedded-terminal --interactive
dotnet run --project Bbt.OpenTui.Sandbox -- --demo plugin-slots --interactive
dotnet run --project Bbt.OpenTui.Sandbox -- --demo keymap-core --interactive
dotnet run --project Bbt.OpenTui.Sandbox -- --demo qr-code --interactive
dotnet run --project Bbt.OpenTui.Sandbox -- --palette-check    # palette, live theme, pixels and OSC
dotnet run --project Bbt.OpenTui.Sandbox -- --split-mode        # styled scrollback, Space appends stdout
dotnet run --project Bbt.OpenTui.Sandbox -- --streaming-footer  # 16 stdout lines over an animated footer
dotnet run --project Bbt.OpenTui.Sandbox -- --console-overlay   # capture Console.Out, Console.Error and ILogger
dotnet run --project Bbt.OpenTui.Sandbox -- --ssh host.pem client.pub # loopback application server
dotnet run --project Bbt.OpenTui.Sandbox -- --check            # render every demo headlessly
```

Menu keys: `↑`/`↓` or `j`/`k` move, `Shift`+`↑`/`↓` jump five, `home`/`end`, `enter` or `space`
runs, `1`-`9` jump straight to a demo, `q` quits. The menu is a `SelectRenderable<IDemo>` on the
host's persistent tree: the widget owns rows, scrolling and navigation; the menu only handles its
`SelectionChanged` (detail panel) and `ItemSelected` (launch) events and a few host-level keys.

The split-footer examples use the main screen and have their own terminal host.
Both exit with `q`, Escape or Ctrl+C. The streaming example writes through the
host's explicit stdout writer while the footer alternates text and color. The
PTY gate checks ordering, animation, the bounded scroll region and terminal
restoration, both with and without negotiating focus reporting. See the
[host API](../Bbt.OpenTui/Runtime/README.md#split-footer-and-external-output).

`terminal-controls` changes the cursor shape, blink, color and visibility, the
mouse pointer and terminal title, and sends an explicit background reset. It
shows whether a notification or program status was queued. The PTY gate drives
the same demo with and without capability replies and checks native restoration.

`embedded-terminal` draws known VT output and shows the hex bytes the emulator
would send to a child. Type, paste, or click to inspect input; F2 changes the
grid width to demonstrate reflow. Escape exits. The headless run shows a native
reply to the scripted status query. See the [PTY contract](../native/CONTEXT-EMBEDDED-TERMINAL.md)
for the test that drives a real child.

`plugin-slots` puts a host fallback and ordered contributions in a native status row.
Press M to cycle Append, Replace and SingleWinner; S toggles Sync, E toggles a
failed contribution with a placeholder, and + changes the typed data. The
headless frame shows the fallback, both healthy contributions and the placeholder.

`keymap-core` uses the production keymap host and a keymap-driven textarea.
Tap F2 for a single-stroke command after 400 ms, or twice for the two-stroke
command. F3 arms a timed leader; `s` selects all in the textarea. The `Pending:`
line shows the current prefix. Escape clears a pending sequence or leaves the
screen when none is pending. Unmatched typing and paste still edit the textarea.

`qr-code` previews an editable payload with the optional QR package. F2 changes
the error-correction level, F3 the scale cap, and F4 the quiet zone. Resize the
terminal to see the integer fit or fallback label. The headless path renders
mixed Latin/Kanji text through the same tree.

`--palette-check` displays four reported indexed colors, the current theme and
terminal window pixels. Escape, `q`, or Ctrl+C exits. In `--verify` mode,
`native/verify-host.py` answers the actual terminal probes on a PTY and checks a
late theme change, custom OSC delivery, and private late capability replies.

`--console-overlay` starts with captured stdout, stderr and an `ILogger` message.
Backtick toggles the overlay; `l` logs another entry, `f` demonstrates a final
error frame and `q` exits. Escape blurs the console. Select text with the mouse
and use Ctrl+Shift+C or `[Copy]` to preview it in the scene. The example does not
access the clipboard. See the [console guide](../native/CONTEXT-CONSOLE.md).

`--ssh` opens an application on `127.0.0.1:2222`. Supply an explicit PEM host
private key and an authorized-key file (a single OpenSSH `.pub` file works).
The program prints a `known_hosts` entry to use with the client. The terminal
shows the client dimensions and a per-session keystroke count; `q` ends that
session and Ctrl+C in the sandbox terminal stops the server. See the
[SSH guide](../Bbt.OpenTui.Ssh/README.md#run-the-sandbox-with-openssh).

## Add a demo

`styled-text` ports representative upstream styled lyrics, status, dashboard values and a hyperlink
using immutable typed chunks that wrap as one flow. Space updates values; T toggles native middle
truncation. `text-nodes` ports nested composition and dynamic mutations with inherited colors and
accumulated attributes, Unicode and tab markers. Space changes a leaf, C changes its ancestor color,
and W switches wrapping. Both use the public tree APIs and script their initial updates headlessly.
The [native text slice](../native/CONTEXT-TEXT-NODES.md) checks both demos via the hosted headless
driver and explains the pinned two-cell tab in `text-nodes`.

`box-gallery` ports upstream's [React box example](https://github.com/sst/opentui/blob/4954312d749f71e80664aa8b0e8a75384186eb99/packages/react/examples/box.tsx):
ten labeled cases covering borders, titles, fill, padding, margin, alignment and nesting. Nested flex
rows size every box, so nothing is positioned by coordinates and the grid follows terminal resizes.
All cases fit on one 80×24 screen. Opening it needs at least 74×22; shrinking the terminal further
while it is open clips some cases. Escape or Q returns.

`border-gallery` ports upstream's [React border example](https://github.com/sst/opentui/blob/4954312d749f71e80664aa8b0e8a75384186eb99/packages/react/examples/borders.tsx):
single, double, rounded and heavy borders side by side. Two more rows show selected border sides and
top and bottom titles with each alignment and a title color. The filled content areas show that each
enabled side takes one cell from the content, while titles take none. Opening it needs at least 74×22;
shrinking the terminal further while it is open hides titles and wraps or clips labels that no longer
fit. Escape or Q returns.

`relative-positioning` ports upstream's [relative positioning example](https://github.com/sst/opentui/blob/4954312d749f71e80664aa8b0e8a75384186eb99/packages/examples/src/relative-positioning-demo.ts):
one parent circles with a row of flex children, another moves vertically with text, and a static
parent clips its content for comparison. Only the two parents' percentage insets change, so Yoga
places every child and the motion scales with terminal resizes. +/- changes the speed; Escape or Q
returns. Opening it needs at least 74×22; shrinking the terminal further while it is open lets the
parents overlap. Headless runs advance half a second per frame.

`layout-switching` ports upstream's [layout system example](https://github.com/sst/opentui/blob/4954312d749f71e80664aa8b0e8a75384186eb99/packages/examples/src/simple-layout-example.ts):
one persistent tree of a header, three panels and a footer switches between horizontal, vertical,
centered and three-column layouts by replacing `LayoutOptions` and toggling `Visible`. Each panel
shows its main flex values and size limits, and a box stays anchored to the bottom right.
Space advances, R restarts, P toggles the four-second autoplay, V toggles the overlay, WASD moves it
and Escape or Q returns. Percentages follow terminal resizes, and the overlay is clamped to the new
size. Opening it needs at least 76×20; shrinking the terminal further while it is open clips the
hints. Headless runs show the next layout in each frame, so `--frames 1` to `4` select one.

`nested-z-index` ports upstream's [nested z-index example](https://github.com/sst/opentui/blob/4954312d749f71e80664aa8b0e8a75384186eb99/packages/examples/src/nested-zindex-demo.ts):
three overlapping parents, each with two overlapping boxes, cycle through the original order, C on
top, B on top and equal z-indices. Only the parents' `ZIndex` changes. Child z-indices order boxes
inside their parent, so C1 has the highest child value but still goes under B when B is above C.
Equal parents keep insertion order. +/- changes the speed; Escape or Q returns. Opening it needs at
least 76×22; shrinking the terminal further while it is open clips the scene. Headless runs show the
next phase in each frame, so `--frames 1` to `4` select one.

`custom-renderables` adapts the drawing part of upstream's [React extension example](https://github.com/sst/opentui/blob/4954312d749f71e80664aa8b0e8a75384186eb99/packages/react/examples/extend-example.tsx)
to C# subclasses. `LabelBox` extends `BoxRenderable` with a `Label` property and draws it in
`AfterRender`, which keeps the native fill and border. `Meter` passes `recordSelf: true` and overrides
`RenderSelf` to draw its whole body. Both setters request a frame, native flex layout sizes every
element, and drawing uses `RecordingSurface.Bounds`. Labels stay inside the border: they are shortened
when narrow and omitted when there is no room. Space shows the next state; Escape or Q returns.
Opening it needs at least 60×18; shrinking the terminal further while it is open clips the scene.
Headless runs show the next state in each frame, so `--frames 1` to `3` select one.

`text-selection` spans wrapped Unicode paragraphs, a scrollable viewport and a multiline editor.
Drag across read-only nodes, hold outside the viewport for bounded autoscroll, or click the editor
and use drag/Shift+arrows. A preview uses `RenderContext.Selection.GetSelectedText()` without
clipboard integration. Headless runs construct the same scene and apply a programmatic range.

`unified-and-split-diff` displays a renamed file with two hunks, shared scrolling, and word
wrapping. F2 switches views, PgUp/PgDn or the mouse wheel scroll, and Escape returns.

`text-table` displays styled service status and wrapping Unicode cells. Resize the terminal,
drag across the grid to preview copied text, or use F2 to switch fitters and F3 to switch
between full and content widths. Escape returns to the menu.

`markdown` shows a document with inline styles, links, a quote, a table and a source fence.
Scroll with the mouse wheel, press F2 to append a streamed chunk, F3 to toggle Markdown
markers, and Escape to return to the menu. The headless run shows the same initial document.

`input-form` ports upstream's multi-field input example onto `InputRenderable`: name, email and comment fields,
Tab/Shift+Tab application-owned focus switching, Enter validation, Ctrl+R programmatic reset, and separate
input/commit/activation feedback. Headless runs script edits, invalid/valid submissions and focus commits.
It does not expose a password field: masked/secret input is not implemented.

`scrollbox` ports nested scroll containers with both axes, clickable rows and real draggable
scrollbars. Wheel reports pass to the outer box at an inner boundary; Shift+wheel scrolls
horizontally. Tab switches keyboard focus. `sticky-streaming-log` appends measured text every
half-second; scroll away to stop following and use End to resume. Space pauses generation,
A appends once, C clears, and Escape returns. Both run through the hosted tree/widget API;
headless runs build and render the same widgets without timers or terminal input.

`tab-select` ports upstream's horizontal tab example: Left/Right or [/], Enter activation,
F focus, U underline, P description, S overflow arrows and W wrap. Its content panel is a
sibling owned by the application: `SelectionChanged` switches the preview while `ItemSelected`
updates separate activation status. Headless runs navigate and activate the same public widget.

Create one file under `Demos/`. Discovery is automatic, so there is no list to update.

`slider` ports representative thin/thick horizontal and vertical controls from upstream's slider demo,
including negative ranges and proportional half-cell thumbs. Click/drag or use 1-4 to focus, arrows to
step, Shift+arrows/PageUp/PageDown for ten steps, Home/End for endpoints, and R to reset. Status separates
effective value changes (including programmatic reset) from normally completed pointer gestures.
The port omits upstream's continuously animated sliders; headless runs script the same public operations.

```csharp
namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class MyDemo : IDemo
{
    public string Title => "My demo";
    public string Description => "Shown under the menu list.";

    public void Run(DemoHost host)
    {
        host.Render(buffer =>
        {
            Ui.Chrome(buffer, host, Title, "any key returns to the menu");
            buffer.DrawText("hello", 2, 3, Palette.Text);
        });
        Ui.WaitForExit(host);
    }
}
```

`DemoHost` gives you:

| Member | Purpose |
| --- | --- |
| `Render(draw)` | clears an owned `DemoPaintSurface`, runs `draw` synchronously on the owner in local cells, and waits for native presentation |
| `Render(context)` | presents a caller-owned headless tree at the demo size; interactive trees use `RunTree` |
| `RunTree(build)` | shows a persistent tree on the host's own context until the screen calls `Exit`; see below |
| `Capture()` | immutable `CellFrame` copy of the committed frame |
| `WaitForKey()` / `PollKey()` | blocking and non-blocking input; both return null headlessly |
| `WaitForInput()` | one typed key or logical paste; returns null headlessly or after EOF |
| `NextFrame(delay)` | animation loop: runs until a key arrives, or a fixed budget headlessly |
| `RequireSize(w, h)` | draws a notice and returns false when the terminal is too small |
| `Width` / `Height` / `IsInteractive` / `Capabilities` | current frame size, mode and reported terminal capabilities |

For an animated buffer demo, loop on `NextFrame`. It returns false when a key arrives (or when a
headless budget runs out), and `LastKey` says which key, so a demo can add its own controls
without blocking, as `BouncingBallDemo` does:

```csharp
while (true)
{
    Step();
    host.Render(Draw);
    if (host.NextFrame(TimeSpan.FromMilliseconds(45))) continue;
    if (host.LastKey is not { } key) return;   // headless budget spent
    if (key.Key == "g") gravity = !gravity;
    else return;                                // any other key goes back
}
```

For an animated persistent tree, use the host's [Timeline and shared clock](../Bbt.OpenTui/Runtime/README.md#timeline).
Run `--demo post-processing --interactive` to switch finished-frame effects with
Space. The [post-processing guide](../native/CONTEXT-POST-PROCESSING.md) covers
callback registration, timing and scoped draft access.
Run `--demo timeline --interactive`: Space pauses/resumes the marker, R restarts it,
and Q or Escape returns. The headless check presents the same screen's initial state.

Rules that keep a demo working in both modes:

- Never block on input directly; use `WaitForKey`/`NextFrame` so `--check` and `--demo` finish.
- Branch on `IsInteractive` when a demo is driven by typing, and script the same production
  calls headlessly, as `EditorDemo` does.
- Dispose native resources you create (`using`), including buffers, editors and layout trees.

`RenderablesDemo` constructs nested boxes and wrapped text once. Interactive runs use the
host Session and update through a frame callback; headless runs advance the same properties
and present the caller-owned scene. `DemoPaintSurface` is a custom `BufferedRenderable`
child used by the interactive and headless buffer demos. Its callback may read the owned
surface, not the renderer cells. Use absolute coordinates in `BeforeRender` / `AfterRender`
recordings, but local coordinates in `DrawSurface`. Do not register a paint hook on the root
or dispose or resize an owned surface from a callback. Schedule tree/style changes outside
recording. See the [renderable guide](../Bbt.OpenTui/Renderables/README.md).

Interactive widgets need the host's focus and key routing, so they run with `RunTree`. The build
callback runs on the host UI thread; create nodes with `session.Context` under `session.Screen`,
subscribe host-level keys through `session.KeyDown`, focus a widget, and call `session.Exit()` to
return. The screen and everything under it is disposed afterwards, and event handlers on those
nodes go with it. Headless runs build the same tree on a private context and render it once, so
script the same public calls when `session.IsInteractive` is false, as `SelectDemo` does:

```csharp
public void Run(DemoHost host) => host.RunTree(session =>
{
    SelectRenderable<string> select = new(session.Context)
    {
        Options = [new("One", "First", "1"), new("Two", "Second", "2")],
        Layout = new() { Height = 6 }
    };
    session.Screen.Add(select);
    select.ItemSelected += (_, item) => session.Exit();
    session.KeyDown += (_, key) => { if (key.Key == "q") session.Exit(); };
    select.Focus();
});
```

While a screen is live its keys and pastes go to it, not to `WaitForKey`; Ctrl+C still ends the
session. A key whose `session.KeyDown` handler calls `Exit` does not also reach the focused widget. Keys typed after
`Exit` are queued for a following buffer demo; when another screen follows instead, they are
discarded with any other leftover queued input, so type-ahead never reaches an unrelated demo later.
The build callback and handlers run on the host UI thread, so they must not call `Render`,
`WaitForKey` or `RunTree`: those wait for that same thread.

## Notes on the interactive path

- Interactive sessions use `CliRenderer` for a single raw-byte input source, decoder,
  dispatcher, dimension sampling and native terminal lifetime. There is no `Console.ReadKey`
  reader or startup drain that can discard a user's typing. Ctrl+C is explicit sandbox policy.
- Legacy buffer demos submit drawing through the host's root paint hook and await presentation;
  headless demos keep their explicit native memory-rendering path. Legacy context demos retain
  caller ownership and serialize property changes with completed paint calls.
- `WaitForKey`/`PollKey` return `KeyEventArgs`. The editor uses `WaitForInput`, inserting
  supplementary Unicode text and a bracketed paste in one native editor operation.
- Terminal replies are routed to native capability detection and never become keys.
  `--protocol-check` shows negotiated capabilities, kitty keyboard flags, terminal
  focus and key/mouse events (Escape exits).
- `--demo native-diagnostics --interactive` shows the native overlay, live host and
  native frame counters, and a first-draw marker. Press O to toggle the overlay,
  C to move it, F to force a full output repaint, R to reset the host statistics
  and marker, or Q to exit. Press H to explicitly write the presented hit grid in
  the working directory. The overlay needs at least 42×13 cells; at 80×24 it fits
  alongside the live readouts. See [rendering diagnostics](../Bbt.OpenTui/Runtime/README.md#rendering-diagnostics).

## Verification

`--check` renders every demo headlessly and runs in `dotnet script build.csx -- --test`
and `--ci`, so a broken demo fails the build rather than the terminal. The interactive
menu and editor are also driven in a PTY, checking raw input and terminal restoration,
including Ctrl+C during menu-launched editor/animation demos and same-batch navigation/shutdown.
`menu-select` navigates the menu to the select demo, drives its keys, and returns to a rebuilt menu.
`rendering-diagnostics` checks the real overlay, corner, live counters and hit dump in a PTY.
Repeated early-Ctrl+C checks cover standalone Unicode capture and native diagnostics
queries, including shutdown racing a dispatcher enqueue. Query operations unwind a
normally ended demo instead of returning invented frame/capability data; actual
host failures still propagate.
# Hosted-tree lifecycle check

`dotnet run --project Bbt.OpenTui.Sandbox -- --host-check` runs the production
`CliRenderer` with a native memory backend and a dispatched tree update.
Add `--interactive` to run it in a terminal for two seconds; add `--fail-handler`
to exercise startup-handler failure and terminal restoration. The automated PTY
check lives in `native/verify-host.py` and runs under `build.csx -- --test`.
It also runs `--protocol-check --verify` as a fake kitty-capable terminal: it answers the
startup queries, then checks negotiated kitty press/release, SGR mouse, wheel and focus
events, focus-in mode restoration, and that every mode is reset on exit.
It also runs `--input-check`, a public `CliRenderer`/persistent-tree keyboard and
paste screen, splitting multibyte input and escape delimiters through the real stdin source.
Delayed submission must still validate a committed frame; incorrect screen content is
checked to fail rather than succeeding after cancellation.
