# Bbt.OpenTui

> **`native-0.8` integration work:** this branch pins the 0.8.4 native library and
> matching header, but managed wrappers are still the incompatible legacy API.
> #84's raw bindings are generated and ABI/AOT verified; gone legacy imports are
> removed, so the public-wrapper projects intentionally do not compile yet.
> Do not publish/use this intermediate package. Main remains on 0.5.11 until
> #104's full cutover gate. See [acquisition status and checks](native/README.md).
> For the independently compilable ABI slice see [generated ABI checks](native/GENERATED-ABI.md).
> #85 adds the [Context ownership foundation and focused real-native checks](native/CONTEXT-OWNERSHIP.md), not migrated resource/widget APIs.
> #86 adds [standalone Context-owned buffers and lease-backed capture](native/CONTEXT-BUFFERS.md), verified separately from the unfinished high-level library.
> The API descriptions below describe the legacy implementation, not completed
> 0.8 migration support.

Pinned native OpenTUI rendering and editing for .NET 10. The published/legacy
`0.1.0` line binds OpenTUI `0.5.11`, commit `6b9863ea7c5fae22bfebb23c242ddcc4c2b0aa0e`.
The native library is shipped with the managed assembly; consumers need no Zig,
JavaScript, Bun, or npm installation.

```csharp
using Bbt.OpenTui;
using Bbt.OpenTui.Rendering;

using var buffer = new OptimizedBuffer(20, 4);
buffer.Clear(Color.Black);
buffer.DrawText("Hello 👋", 1, 1, Color.White);
var frame = buffer.Capture();
Console.WriteLine(frame.GetText(1, 1, 8));
```

## Build

Install SDK **10.0.114** or a newer .NET 10 feature band, then:

```sh
dotnet tool restore
dotnet script build.csx -- --native-restore
dotnet script build.csx -- --build
dotnet script build.csx -- --test
dotnet script build.csx -- --pack
dotnet script build.csx -- --ci
dotnet run --project Bbt.OpenTui.Sandbox
```

`--rid linux-x64` selects a locked asset; `--all-rids` restores the complete
declared matrix. Restore verifies SHA-512 archives and SHA-256 libraries and can
reuse staged files or archives offline. Corrupt cached/staged files fail clearly;
remove the named corrupt file before retrying. Plain `dotnet build` requires
staged assets and does not download native binaries. Pack verifies every declared
RID and runs isolated package consumption and publish checks.

Pack/CI verification needs clang and zlib development headers for NativeAOT,
and Python 3 for the pseudo-terminal checks (Ubuntu: `clang zlib1g-dev python3`).

## Sandbox

`Bbt.OpenTui.Sandbox` is an interactive console playground: a menu of demos covering
drawing, bouncing balls, live counters, Unicode cell inspection, glyph widths, clipping
and opacity, editable wrapped text, native flex layout, and diagnostics. Adding a file
under `Bbt.OpenTui.Sandbox/Demos/` that derives from `Demo` is enough for it to appear.
It also runs headlessly
(`--list`, `--demo <id>`, `--check`), so demos are verified in `--test` and `--ci`.
See [the sandbox guide](Bbt.OpenTui.Sandbox/README.md).

## Persistent UI trees

The [imperative API decision](plans/003-imperative-api-contract.md) defines ownership,
dispatch, proposed typed input/focus contracts, and the supported upstream subset.
Its [proposed application examples](plans/examples/imperative-api.md) illustrate a
static screen, focused form, and custom renderable, with availability marked explicitly.

The [native scene migration design](plans/004-native-scene-architecture.md) records
the planned OpenTUI 0.8.4 architecture, threading and parity scope, with an isolated
native prototype. Native 0.8.4 acquisition is staged on this integration branch;
the architecture/bindings migration is **not implemented in the package**. Main
remains pinned to 0.5.11 until the validated integration cutover.

`CliRenderer` hosts a persistent tree with serialized `Post`/`InvokeAsync` dispatch,
async cancellation/shutdown, demand-driven frame scheduling, live animation callbacks,
and explicit owned/borrowed resource rules. Static scenes remain idle; mutations
coalesce at the configured target FPS. Use
`new CliRenderer(width, height)` for memory output or `CliRenderer.CreateTerminal()`
for terminal output. See the [host lifecycle and example](Bbt.OpenTui/Runtime/README.md).
The same host delivers typed `KeyDown`/`KeyUp` and `Paste` events through an
incremental UTF-8/escape decoder, with bounded buffering, explicit Escape timeout,
one logical bracketed paste, and deterministic EOF/cancellation behavior. Terminal
replies are fed to native capability detection; negotiated kitty keyboard events
(repeat/release), SGR/X10 mouse reports and terminal focus arrive as typed `Mouse` and
`TerminalFocusChanged` events. `--protocol-check` in the sandbox shows live negotiation.

`RenderContext`, `Renderable`, `BoxRenderable`, and `TextRenderable` provide a persistent
UI tree with native Yoga layout, wrapped text measurement, clipping, and inherited opacity.
`TextRenderable` also accepts typed `StyledContent` and nested inline `TextNode` content as one
native-measured flow. See the [styled text and coordinate contract](Bbt.OpenTui/Renderables/README.md#styled-text-and-inline-nodes)
and the sandbox's `styled-text` / `text-nodes` demos.
Update properties and call `context.Render(renderer)` to paint synchronously in headless
or terminal mode. See the [API example, ownership rules, and upstream parity table](Bbt.OpenTui/Renderables/README.md).
`SelectRenderable<TValue>` adds a focusable, keyboard-driven list with typed option values and
separate `SelectionChanged`/`ItemSelected` events; `KeyBindingMap<TAction>` is the shared
default/override/alias key map for widgets. The sandbox menu is built with it.
`TabSelectRenderable<TValue>` uses the same options and event policy for horizontal tabs,
with Unicode-aware truncation and a resize-aware window. The sandbox's `tab-select` demo
shows keyboard navigation and application-controlled content switching; see the [tab contract](Bbt.OpenTui/Renderables/README.md#tab-select).
`InputRenderable` specializes `TextareaRenderable` for one-line forms with grapheme-safe length limits,
placeholder/focus styling and distinct typed edit, commit and Enter events. The sandbox's `input-form` demo
shows explicit focus switching and application validation; see the [input contract](Bbt.OpenTui/Renderables/README.md#single-line-input).
`ScrollBoxRenderable` and `ScrollBarRenderable` add nested wheel/key scrolling, captured thumb
dragging and edge-pinned streaming follow using that same input/tree/layout pipeline. See the
[scrolling contract](Bbt.OpenTui/Renderables/README.md#scrollbox-and-scrollbars) and the sandbox's
`scrollbox` / `sticky-streaming-log` examples.
`SliderRenderable` adds stepped horizontal/vertical ranges, shared keyboard bindings and captured
pointer dragging with half-cell thumbs. See the [slider contract](Bbt.OpenTui/Renderables/README.md#slider)
and the sandbox's `slider` demo.
`RenderContext.Selection` coordinates directed text ranges, native selected-text extraction and
bounded drag autoscroll across wrapped text and scrollboxes, with an exclusive editor-local path.
See the [selection contract](Bbt.OpenTui/Renderables/README.md#text-selection) and the `text-selection` demo.

The supported matrix is **linux-x64 / glibc**, currently the only runtime-tested
platform. ELF imports require glibc 2.17 or newer; that oldest runtime is not yet
runner-tested. ARM64, macOS, Windows and musl are not advertised by this package.

## Ownership, coordinates and frames

- Dispose buffers, renderers, text buffers/views, and edit buffers/editor views.
  Views retain their owner. Disposing an owner invalidates dependent access.
- Renderer buffers are borrowed. They are invalid after render, resize or owner
  disposal; obtain a fresh view each frame. Resize them through the renderer.
- Calls are serialized around native global state. A drawing callback is not a
  transaction across multiple threads; use resources from one application thread.
- Cell coordinates are zero-based, dimensions are terminal cells. Text selection
  offsets and editor columns use native display columns, not C# string indices.
  Editor UTF-8 inputs are copied synchronously. Text-buffer append retains pinned
  UTF-8 storage until replacement/disposal; replacement reuses its own slots without invalidating
  live views. Its native registry has 255 shared lifetime slots, also used by views and styled text.
- `Color` preserves all four native `ushort` components, including palette intent
  metadata. Display channels are 8-bit values; no float precision is discarded.
- `Capture()` copies cells and resolves native graphemes. Continuation cells have
  empty text and `IsContinuation = true`. Captures survive mutation and disposal.
  `ToPlainText()` preserves trailing spaces unless explicitly told to trim them.
- `RenderOnce` returns `FrameStatus`; a skipped frame is native backpressure, not an error.
- `Renderer` currently uses native **memory output**, explicit dimensions and
  synchronous commits. It never calls terminal setup or starts a scheduler.
  Capture the current buffer after committing; the next buffer has been reset.
- `TextBuffer`/`TextBufferView` and `EditBuffer`/`EditorView` provide native wrapping,
  styles, selection and editing. `EditBufferRenderable` owns one of each, sizes the viewport
  from Yoga layout and scrolls the caret with focus. `LayoutTree` owns Yoga nodes, including detached nodes,
  with typed layout options and measurement callbacks. A
  `NativeEventSink` can be passed to an editor to queue native events for explicit
  draining. `Renderer.CreateTerminal` opts into terminal output/setup; the
  sandbox menu uses it.

## Harness

Reusable assertion-framework-independent helpers live in
`Bbt.OpenTui.Tests/Harness`. `BufferHarness.Draw` and
`RendererHarness.RenderOnce` invoke the production wrappers. `FrameSnapshot`
offers cell/row/region access, structured serialization, and coordinate diffs.
`HostedRuntimeDriver` runs the production `CliRenderer` headlessly with explicit
dimensions and a manual clock. It covers raw and normalized input, resize, EOF,
bounded run-until-idle, and frame capture without sleeps; see the
[headless driver guide](Bbt.OpenTui/Runtime/README.md#deterministic-headless-driver).
Golden updates are manual; tests do not rewrite expected output.

## Native upgrades

```sh
dotnet script build.csx -- --native-pin 0.8.4 --rid linux-x64
```

Pinning requires network access and `nm` (binutils) for the binary inventory. It
checks matching npm source commits and exact versions, hashes source/artifacts,
reports export changes, stages assets, and replaces the complete lock. Review
signatures, color representations, ownership and callbacks at that exact commit;
update wrappers, tests and the coverage inventory together. Successful acquisition
does not establish ABI compatibility. Run CI and inspect golden differences before
publishing a matched managed/native release. See [native notes](native/README.md)
and the exhaustive [export inventory](native/api-coverage.md).
