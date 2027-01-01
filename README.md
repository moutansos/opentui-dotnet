# Bbt.OpenTui

Native terminal rendering and editing for .NET 10. The `0.2.0` line pairs the
managed package with OpenTUI **0.8.4**, commit
[`d4a2af24ba50636da5f222367f91746a1bf89644`](https://github.com/anomalyco/opentui/tree/d4a2af24ba50636da5f222367f91746a1bf89644),
checked Context ABI **2**. The package contains the matched Linux x64 and ARM64
libraries for both glibc and musl, plus the Windows x64 DLL. Consumers need no
Zig, Bun, npm or system OpenTUI install. The native
ABI is experimental; exact version, source, header and binary identity matter.
See the [0.1 → 0.2 migration guide](MIGRATION-0.2.md).

```sh
dotnet add package Bbt.OpenTui --version 0.2.0
```

Packages are published on nuget.org and attached to the
[v0.2.0 GitHub Release](https://github.com/moutansos/opentui-dotnet/releases/tag/v0.2.0).
Use the same version for every `Bbt.OpenTui` package.

The native libraries statically include FFmpeg (LGPL-2.1-or-later) and zlib.
The complete corresponding source for those binaries, with rebuild and relink
instructions, is an asset of the same release.

```csharp
using Bbt.OpenTui;
using Bbt.OpenTui.Rendering;

using var owner = new ResourceContext();
using var buffer = new OptimizedBuffer(owner, 20, 4);
buffer.Clear(Color.Black);
buffer.DrawText("Hello 👋", 1, 1, Color.White);
Console.WriteLine(buffer.Capture().GetText(1, 1, 8));
```

## Application UI

Use `CliRenderer.CreateTerminal()` for an interactive terminal or
`new CliRenderer(width, height)` for memory output. Build a persistent tree with
`host.Context` and `host.Root.Add(...)`. `RunAsync`, `Post`, `InvokeAsync`, live
frame leases and `Stop` run through the Context's dedicated owner thread. The
native scene owns layout, clipping, paint order, scroll geometry and presented
hits; managed renderables supply identity, typed events and application policy.

```csharp
using Bbt.OpenTui;
using Bbt.OpenTui.Renderables;

await using var host = CliRenderer.CreateTerminal();
host.Root.Add(new TextRenderable(host.Context) { Content = "Hello 界 — press q to exit" });
host.KeyDown += (_, key) => { if (key.Key == "q") host.Stop(); };
await host.RunAsync();
```

- [Runtime guide](Bbt.OpenTui/Runtime/README.md): owner dispatch, terminal
  lifecycle, [split footer and scrollback](Bbt.OpenTui/Runtime/README.md#split-footer-and-external-output),
  protocol negotiation, focus, pointer capture and deterministic
  headless testing. The managed parser is the default; checked native and
  shadow modes are explicit options.
- [Animation and Timeline](Bbt.OpenTui/Runtime/README.md#shared-animation-clock):
  shared rate-based ticks, one-shot frame requests, idle waits and numeric interpolation.
- [Post-processing](native/CONTEXT-POST-PROCESSING.md): finished-frame callbacks,
  color matrices, filters and animated effects.
- [Rendering diagnostics](Bbt.OpenTui/Runtime/README.md#rendering-diagnostics):
  frame-work counters, scheduler state, memory snapshots and the native overlay.
- [Console overlay](native/CONTEXT-CONSOLE.md): capture `Console.Out`, `Console.Error`
  and `ILogger` in the terminal, with scrolling, selection and failure diagnostics.
- [Palette and theme](Bbt.OpenTui/Runtime/README.md#palette-theme-pixel-resolution-and-raw-input):
  terminal colors, theme changes, pixel resolution and raw input subscriptions.
- [Native images](native/CONTEXT-IMAGES.md): decode, transform and display images
  using Kitty, Sixel or Unicode blocks, with checked Kitty transport status.
- [Native video](native/CONTEXT-VIDEO.md): play H.264 video with optional AAC audio
  through the native scene.
- [Embedded terminal](native/CONTEXT-EMBEDDED-TERMINAL.md): render VT output and route
  keys, mouse, paste and replies to an application-owned PTY.
- [Native audio](native/CONTEXT-AUDIO.md): loaded sounds, playback and device-free mixing,
  with a managed ICY stream demuxer and the pinned ABI's media limits.
- [Clipboard guide](native/CONTEXT-CLIPBOARD.md): explicit host clipboard access,
  OSC 52 writes and clears, and selection and textarea examples.
- [Renderable guide and upstream parity](Bbt.OpenTui/Renderables/README.md#upstream-parity):
  boxes, owned and bound text, inline styles, editor/textarea/input, scrollboxes,
  sliders, typed option widgets, selection and custom drawing.
- [Syntax-highlighted code](Bbt.OpenTui/Renderables/README.md#syntax-highlighted-code): native
  text-view wrapping and selection with optional packaged Tree-sitter grammars.
- [Unified and split diffs](Bbt.OpenTui/Renderables/README.md#unified-and-split-diffs):
  aligned wrapping, patch line numbers and signs, and optional linked scrolling and highlighting.
- [Plugin slots](Bbt.OpenTui/Renderables/README.md#plugin-slots): typed contributions,
  ordered native scene mounts and plugin lifecycle.
- [Imperative contract](plans/003-imperative-api-contract.md) and
  [architecture/roadmap](plans/004-native-scene-architecture.md): supported
  behavior and intended later scope.

## Low-level resources and frames

- Use one explicit `ResourceContext` for composable buffers, documents, views,
  syntax styles, images, audio engines, and Session groups. Dispose borrowers before the owner. Views
  inherit their document's owner. Native calls, including finalizer-requested
  releases, run on the owning OS thread. Captured `CellFrame` values own their data.
- `RenderContext.Render()` and `Renderer.RenderOnce(draw)` return a
  `FrameSubmission`. Its `Presentation` is the delivery fence. Capture reads
  the last presented frame, not provisional drawing or encoder comparison cells.
  Draw directly into a `FrameDraft.Surface`, or compose a same-Context offscreen
  buffer. Managed paint hooks record scoped commands via `RecordingSurface`.
- Drawing uses zero-based terminal cells. Text positions explicitly distinguish
  UTF-16 indices, UTF-8 bytes, graphemes and native display columns. The
  [buffer](native/CONTEXT-BUFFERS.md) and [text](native/CONTEXT-TEXT.md) guides
  describe color intent, leases, selection, style and link lifetime.
- Standalone `LayoutTree` still computes independent Yoga geometry, with its own
  config, measured leaves and floating-point edges. Hosted tree nodes have no
  standalone Yoga handle; use `LayoutOptions` and `GetLayout` for scene geometry.

## Bitmap fonts

`ASCIIFontRenderable` and `SelectRenderable<T>.Font` accept explicit immutable
faces. Supply your own glyphs with `ASCIIFontFace`, or install the optional
[Bbt.OpenTui.Fonts.CFonts](Bbt.OpenTui.Fonts.CFonts/README.md) package for the
seven cfonts faces used by OpenTUI 0.8.4.

## QR codes

The optional [`Bbt.OpenTui.QrCode`](Bbt.OpenTui.QrCode/README.md) package adds a
Model 2 encoder with mixed modes and pinned Shift-JIS data, SVG and terminal
output, and a native-scene half-block `QRCodeRenderable`.

## Testing applications

[`Bbt.OpenTui.Testing`](Bbt.OpenTui.Testing/README.md) provides a deterministic
test renderer, manual clock, keyboard and mouse input, frame snapshots and a
recorder. The guide includes a runnable application test that needs no terminal
or assertion framework. Use the same version of Testing and `Bbt.OpenTui`.

## Layered keyboard shortcuts

The optional [`Bbt.OpenTui.Keymap`](Bbt.OpenTui.Keymap/README.md) package adds
focus-scoped bindings, key sequences, a command catalog, and opt-in keyboard
addons. [`Bbt.OpenTui.Keymap.Hosting`](Bbt.OpenTui.Keymap.Hosting/README.md)
connects it to `CliRenderer` and lets keymap layers drive textarea shortcuts.

## Serve an application over SSH

[`Bbt.OpenTui.Ssh`](Bbt.OpenTui.Ssh/README.md) is an optional .NET 10 host for
interactive SSH clients. It gives each authenticated connection its own native
renderer and Context, with PTY resize and checked terminal input.

## Build and verify

Use SDK **10.0.114** (see `global.json`), Python 3.11+, binutils, a C11 compiler
and NativeAOT linker/zlib development prerequisites (Ubuntu: `clang zlib1g-dev`).
The Linux test suite also runs the OpenSSH client (`openssh-client`).

```sh
dotnet tool restore
dotnet script build.csx -- --ci
dotnet script build.csx -- --run  # interactive sandbox menu
dotnet run --project Bbt.OpenTui.Sandbox -- --list
dotnet run --project Bbt.OpenTui.Sandbox -- --check
```

`build.csx` installs the pinned libclang frontend before `--build`, `--run`, `--test`,
`--pack`, `--ci`, `--native-pin`, and `--native-ci`. Run
`python3 native/AbiGenerator/toolchain.py` yourself only when invoking the
generator or native verifiers directly.

`--ci` builds and tests the production solution, runs every sandbox demo and the
real host PTY checks, verifies acquisition and corresponding source, then packs
and runs isolated JIT, trimmed, single-file and NativeAOT consumers. The eight
focused native gates cover additional ABI, ownership, buffer, resource, Session,
scene and frame behavior. [Native build and release details](native/README.md)
document the exact inputs, [Linux runtime qualification](native/README.md#qualify-a-linux-package),
and corresponding-source bundle. The glibc assets import symbols through glibc
2.17, but the oldest runtime has not been runner-tested.

On Windows x64 use `CliRenderer.CreateTerminal` for hosted console I/O. The
[Windows console guide](native/WindowsConsoleVerifier/README.md) covers the
ConPTY checks, terminal behavior, and current platform limits. Windows ARM64
and Windows NativeAOT are not qualified.
