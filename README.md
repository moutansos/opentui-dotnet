# Bbt.OpenTui

Pinned native OpenTUI rendering and editing for .NET 10. Package version `0.1.0`
binds OpenTUI `0.5.11`, commit `6b9863ea7c5fae22bfebb23c242ddcc4c2b0aa0e`.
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

Install SDK **10.0.112**, then:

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

### Running over mosh

Use the compatibility profile when emoji shift text or break the right side of boxes:

```sh
dotnet run --project Bbt.OpenTui.Sandbox -- --mosh
```

For library applications:

```csharp
using var renderer = Renderer.CreateTerminal(80, 24, alternateScreen: true, moshCompatibility: true);
```

Mosh and the renderer can disagree about the number of cells in an emoji sequence.
This profile emits absolute cursor positions after graphemes, keeping following text
and borders at their intended columns. It uses the pinned engine's conservative
screen-compatible output profile, disables graphics/explicit-width protocols, and
retains Unicode layout widths for text, editors and offscreen buffers. Emoji appearance
still depends on the terminal. Selection is explicit because mosh commonly presents
itself as `xterm-256color`, without a reliable mosh-specific environment marker.

## Persistent UI trees

`RenderContext`, `Renderable`, `BoxRenderable`, and `TextRenderable` provide a persistent
UI tree with native Yoga layout, wrapped text measurement, clipping, and inherited opacity.
Update properties and call `context.Render(renderer)` to paint synchronously in headless
or terminal mode. See the [API example, ownership rules, and upstream parity table](Bbt.OpenTui/Renderables/README.md).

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
  UTF-8 storage until replacement/disposal; its native registry permits 255 chunks
  between replacements. Assigning `Text` resets that registry.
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
  styles, selection and editing. `LayoutTree` owns Yoga nodes, including detached nodes,
  with typed layout options and measurement callbacks. A
  `NativeEventSink` can be passed to an editor to queue native events for explicit
  draining. `Renderer.CreateTerminal` opts into terminal output/setup; the
  sandbox menu uses it.

## Harness

Reusable assertion-framework-independent helpers live in
`Bbt.OpenTui.Tests/Harness`. `BufferHarness.Draw` and
`RendererHarness.RenderOnce` invoke the production wrappers. `FrameSnapshot`
offers cell/row/region access, structured serialization, and coordinate diffs.
Golden updates are manual; tests do not rewrite expected output.

## Native upgrades

```sh
dotnet script build.csx -- --native-pin 0.5.11 --rid linux-x64
```

Pinning requires network access and `nm` (binutils) for the binary inventory. It
checks matching npm source commits and exact versions, hashes source/artifacts,
reports export changes, stages assets, and replaces the complete lock. Review
signatures, color representations, ownership and callbacks at that exact commit;
update wrappers, tests and the coverage inventory together. Successful acquisition
does not establish ABI compatibility. Run CI and inspect golden differences before
publishing a matched managed/native release. See [native notes](native/README.md)
and the exhaustive [export inventory](native/api-coverage.md).
