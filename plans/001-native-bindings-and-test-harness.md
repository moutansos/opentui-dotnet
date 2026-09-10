# OpenTUI .NET: pinned native bindings and in-memory test harness

Status: initial linux-x64 implementation delivered. See `native/README.md` for
verification evidence and `native/api-coverage.md` for implemented/deferred exports.

## Goal

Publish a NuGet package that lets C# applications use OpenTUI's native core through
P/Invoke. Mirror the native rendering, buffer, text, editing, and related APIs
where practical, with idiomatic .NET ownership and types. Establish a deterministic
in-memory harness early so regression and integration tests exercise the same
native implementation that consumers receive.

## Decisions

- Use source-generated `[LibraryImport]` P/Invoke against a pinned shared library.
- Ship prebuilt native runtime assets in NuGet; consumers need neither Zig nor a
  JavaScript runtime.
- Keep the managed assembly and its native assets versioned together. Select one
  upstream version per package release; do not promise arbitrary ABI compatibility.
- Use a root `build.csx` helper, following `../gardener/build.csx`: `dotnet-script`
  shebang, pinned `System.CommandLine` reference, typed options, named execution
  stages, streamed subprocess output, and failure propagation.
- Build the public surface around native concepts first: renderer, optimized
  buffer, text buffer/view, edit buffer/editor view, styles, and native layout
  facilities available in the selected version.
- Make an offscreen native buffer and inspectable managed frame snapshots the
  first functional milestone. Add renderer lifecycle integration to the harness
  once its headless behavior has been verified.
- Start with .NET 10, nullable reference types, and NativeAOT-compatible interop.
  Pin the SDK and script tool in repository configuration.
- Use MSTest for tests, with reusable, framework-independent harness code in the
  test project.

## Scope and API philosophy

The managed wrapper should preserve native operations and semantics rather than
create a new rendering engine. Use PascalCase, properties where appropriate,
typed enums, documented coordinate/index units, and deterministic disposal.
Prefer useful native-sized operations such as drawing a text run or composing a
buffer over per-cell interop loops.

Maintain a coverage inventory mapping each native export/group to its managed
counterpart, ownership rules, tests, and status: implemented, deferred, internal,
or unsupported with a reason. Include all exports from the pin in the inventory,
even when a subsystem is outside the initial milestone.

Initial coverage priorities:

1. Native loading, diagnostics, ABI types, colors, attributes, Unicode support.
2. Optimized buffers: creation, clear, dimensions, resize, drawing, composition,
   clipping, opacity, and inspection where supported.
3. Renderer: creation/destruction, current/next buffers, explicit frame rendering,
   resize, background, cursor, and capabilities.
4. Text buffers/views: text, styles, measurement, wrapping, viewport, selection.
5. Edit buffers/editor views: edits, navigation, selections, undo/redo, rendering.
6. Hit-grid operations, native events, and Yoga layout exports when present.
7. Remaining native functionality, prioritized after the core is usable.

TypeScript widgets and reconcilers are separate follow-on work. A native box
drawing operation should be exposed now; recreating the full `BoxRenderable`
property tree and focus behavior is not required to expose that operation.
Images, audio, clipboard, and embedded-terminal functionality should be inventoried
if present, then scheduled explicitly instead of silently claiming full parity.

## Proposed repository structure

```text
plans/
  001-native-bindings-and-test-harness.md
build.csx
global.json
.config/dotnet-tools.json
Directory.Build.props
Directory.Packages.props
Bbt.OpenTui.slnx
native/
  opentui.lock.json
  README.md
  api-coverage.md
Bbt.OpenTui/
  Bbt.OpenTui.csproj
  Interop/                   # Internal ABI declarations, native types, loader
  Rendering/                 # Renderer and optimized buffers
  Text/                      # Text and editor resources
  Layout/                    # Native layout wrappers, when available
Bbt.OpenTui.Tests/
  Bbt.OpenTui.Tests.csproj     # MSTest project
  Harness/
    BufferHarness.cs
    RendererHarness.cs
    FrameSnapshot.cs
  Interop/
  Rendering/
  Text/
  Integration/
  Snapshots/
Bbt.OpenTui.Sandbox/         # Interactive playground; replaced samples/NativePrimitives
.build_output/               # Ignored downloads, extracted assets, packages
```

Use root-level project folders, with `Bbt.OpenTui` as the library's project,
assembly, root namespace, and NuGet package name. Keep interop internal to that
library and the harness in `Bbt.OpenTui.Tests/Harness`. Keep native manifests,
documentation, and related native support files in the simple root `native/`
folder. Package-consumer tests create an isolated temporary consumer project
under `.build_output/` and run it in a separate process against the packed NuGet.

## 1. Select and record the native pin

Choose an exact published version with downloadable native artifacts and matching
source. Investigate official platform npm packages first; do not assume GitHub
releases carry the necessary binaries. If the chosen version has no suitable
prebuilt artifact, arrange a reproducible artifact build from its exact commit
before making it the default pin.

The checked-in `native/opentui.lock.json` is the source of truth for:

- Lock schema version and exact upstream version.
- Matching source commit and source provenance.
- Per-RID artifact identity, exact URL, archive integrity, library member path,
  extracted library SHA-256, and destination filename.
- Known companion native dependencies and their checksums, if any.
- Build/toolchain metadata when available, OS/libc minimums, license locations,
  and the required export inventory associated with the bindings.

Never resolve `latest`, branches, or floating version ranges during ordinary
restore/build. Native downloads and extracted files are ignored build outputs;
commit the pin, provenance, coverage inventory, and applicable notices.

Start development on `linux-x64`. Expand to `linux-arm64`, macOS x64/ARM64,
Windows x64/ARM64, and Linux musl only as artifact availability and runner
verification permit. Publish a precise supported-RID matrix.

### Important source boundary

Do not use any locally discovered OpenTUI checkout: it is outdated. Obtain source
from upstream at the exact revision matching the selected published binary.
That revision governs signatures, resource representations, color layouts,
ownership, testing behavior, and source paths. Moving upstream `main` may inform
version selection, but is not the binding contract for a different release.

## 2. Version acquisition helper

Implement these proposed commands in `build.csx`:

```sh
dotnet tool restore
dotnet script build.csx -- --native-restore
dotnet script build.csx -- --native-restore --rid linux-x64
dotnet script build.csx -- --native-restore --all-rids
dotnet script build.csx -- --native-pin <exact-version> --rid linux-x64
dotnet script build.csx -- --build
dotnet script build.csx -- --test
dotnet script build.csx -- --pack
dotnet script build.csx -- --ci
```

`--native-restore` reads the existing lock without changing it. Default to the
host RID and distinguish glibc from musl. Cache by artifact identity and checksum;
revalidate cached content and support offline reuse when all assets are present.
Download to temporary files, validate integrity, extract the listed members, and
atomically install them under `.build_output/native/<version>/<rid>/`.

`--native-pin` is an explicit update operation. Resolve the supplied exact version,
obtain matching source metadata, acquire artifacts, and write a complete new lock
only after success. Existing RID entries must not be left pointing at an older
version. Report changed artifacts and exports; binding compatibility is established
by the subsequent ABI and integration tests, not by successful download alone.

Script requirements:

- Anchor paths to the repository/script location, not the caller's directory.
- Validate incompatible options and return nonzero on failure.
- Extract archives without allowing members to escape the extraction directory.
- Keep acquisition logic in C# using HTTP/archive APIs where practical; avoid a
  runtime npm/Bun dependency solely for downloading a platform package.
- Follow Gardener's stage/command organization while using argument lists for
  subprocesses and concurrently draining their output streams.
- Build/test stages restore the required locked assets; pack/CI verify all assets
  for the declared package RID matrix. Never silently publish a partial matrix.
- Plain `dotnet build` uses staged assets and gives an actionable missing-asset
  error. It does not select versions or introduce hidden network acquisition.

## 3. Interop and resource ownership

Audit native exports and associated structs from the selected source revision.
Use its TypeScript FFI declarations as a cross-check, not the sole authority.
Record calling conventions, bool widths, signedness, `usize` versus fixed-width
lengths, nullability, packing, callback signatures, and string ownership.

Use `[LibraryImport]` with explicit entry points and the correct unmanaged calling
convention. Hide unsafe pointers and raw IDs behind managed resource wrappers.
Use `SafeHandle` where appropriate, respecting the selected ABI's invalid-handle
values and any thread-affine cleanup requirements. For borrowed renderer buffers
and text views, retain the owner and never independently destroy the borrowed
resource. Invalidate access after owner disposal, resize, or any operation that
invalidates native storage.

Define UTF-8 conversion and retention per API. Temporary pinned storage is valid
only when the native function consumes it synchronously; retained memory needs
an explicit longer lifetime. Document byte offsets, grapheme positions, and cell
coordinates separately. Do not use `string.Length` as display width.

Native callbacks must remain rooted until unregistered, contain managed
exceptions, and dispatch appropriately. Begin with serialized access to resources;
do not claim thread safety without native evidence and tests. Account for
process-global native pools, logging callbacks, and layout hooks.

The loader resolves packaged/staged assets for the supported RID, not an arbitrary
system `opentui` library. Embed expected version/artifact metadata, validate the
selected asset identity once at load, and check required symbols before use.
Use native version reporting if the pin provides it; otherwise do not pretend an
export check alone proves ABI compatibility. Keep the module loaded while any
resources or callbacks can reference it.

## 4. In-memory harness design

### BufferHarness: first vertical slice

Own a real native optimized buffer of explicitly specified dimensions. Expose
the production drawing API to a test callback and capture a managed snapshot
after drawing. All rendering passes through production wrappers and P/Invoke.
The harness must not substitute a managed mock renderer.

`FrameSnapshot` is an immutable copy with:

- Width, height, and zero-based cell access (`frame[x, y]`).
- Resolved grapheme text, foreground/background color, style attributes, and
  wide-character continuation information where represented by the native core.
- Row/region access and plain-text formatting with explicit trailing-space rules.
- Structured serialization and coordinate-based frame diffs.

Never expose raw grapheme-pool IDs as if they were Unicode code points. Verify how
the pin encodes and resolves graphemes and wide-cell markers. If an existing
export cannot resolve them, record that as an ABI gap and address it before
claiming Unicode-complete snapshots. Do not guess private native struct layouts
to bypass missing accessors.

Capture colors at the native representation's precision; separate convenient
display formatting from values used in assertions. Copy borrowed memory while
the resource is valid and quiescent. Snapshots must remain usable after later
frames, resize, and disposal.

### RendererHarness: native frame lifecycle integration

Use the pin's headless/testing renderer facilities when verified. Explicitly
disable automatic frame scheduling, rendering threads, terminal probing, raw
mode, alternate-screen entry, and ambient console dimension discovery.

Expose `RenderOnce`, `Resize`, and `CaptureFrame` with documented behavior:

1. Obtain the next native buffer and apply the defined frame-clear policy.
2. Execute production drawing operations.
3. Run the native frame commit/render operation in headless mode.
4. Capture the completed frame from the correct native buffer, as established by
   the selected implementation's swap/copy/reset semantics.

Verify that completed-frame capture does not accidentally read a cleared next
buffer. Test consecutive frames and resize transitions explicitly.

Inspect the upstream testing helper and native renderer at the selected pin to
establish the supported headless entry points. A testing flag alone is not proof
of cross-platform isolation: validate output, cleanup, and environment behavior
for the actual binary. If it cannot provide terminal-free renderer execution, retain the
fully functional offscreen buffer harness and document the renderer integration
gap; resolve it through a suitable upstream version or a narrowly scoped upstream
change rather than silently invoking a real terminal.

The primary inspection target is the native cell buffer, not decoded ANSI output.
ANSI diff/output correctness is a separate integration concern and requires an
actual native output capture mechanism or isolated terminal-process tests.

When managed input dispatch or scheduling is added, extend the harness with
synthetic input and a controllable clock routed through production entry points.
Avoid sleeps and wall-clock-dependent tests. These facilities are not prerequisites
for testing native drawing and editing operations directly.

### Proposed test-facing API

```csharp
using var harness = new BufferHarness(width: 20, height: 4);

FrameSnapshot frame = harness.Draw(buffer =>
{
    buffer.Clear(Color.Black);
    buffer.DrawText("Hello", x: 1, y: 1, foreground: Color.White);
});

Assert.AreEqual("Hello", frame.GetText(x: 1, y: 1, width: 5));
Assert.AreEqual(Color.White, frame[1, 1].Foreground);
```

Names are provisional. Keep core harness operations independent of MSTest so
consumers can use their preferred assertion framework.

## 5. Regression and integration coverage

Add tests alongside each feature, emphasizing observable native behavior:

- ABI/load smoke: expected artifact and exports; representative scalar, struct,
  string, and callback crossings. Validate sizes/offsets against native-derived
  layout data, using a small verification probe if the pin lacks introspection.
- Buffers: dimensions, clear/fill, text, borders, composition, clipping, opacity,
  resize, and meaningful boundary cases supported by the contract.
- Unicode: combining marks, emoji/ZWJ sequences, wide characters, continuation
  cells, clipping at edges, and UTF-8 range conversions.
- Snapshot ownership: captures survive mutation, subsequent frames, resize, and
  disposal; native borrowed views reject invalid access.
- Renderer: completed current/next frame behavior, forced/unchanged frames,
  partial updates, resize, and creation/destruction without a TTY.
- Text/editing: wrapping and measurement, viewport changes, selection, editing,
  cursor positions, undo/redo, and rendering edited content into native buffers.
- Lifetime: repeated create/use/dispose, dependent resource order, disposed access,
  and callback teardown. Use native allocation diagnostics where available without
  treating intentionally retained global pools as per-object leaks.
- Packaging: install the packed NuGet into an isolated consumer process, load its
  runtime asset, draw and inspect a frame, then test RID publish and NativeAOT.

Use small structured golden frames for representative integration scenarios,
alongside targeted assertions. Include dimensions, spaces, colors, attributes,
and Unicode markers in readable diffs. Record native version, RID, and deterministic
capability/width settings in failure artifacts. Snapshot updates must be explicit;
test execution must never rewrite expected results automatically.

Native integration tests require the locked binary and fail when it is missing on
a supported runner. Serialize tests touching native global state; expand parallel
execution only after isolation is demonstrated. Run separate processes when
testing loader failures or different native versions.

## 6. NuGet and release verification

Set `<AssemblyName>Bbt.OpenTui</AssemblyName>` in `Bbt.OpenTui.csproj` so the
managed DLL output is explicitly `Bbt.OpenTui.dll`. Package it and the supported
native assets under standard paths:

```text
lib/net10.0/Bbt.OpenTui.dll
runtimes/linux-x64/native/libopentui.so
runtimes/osx-arm64/native/libopentui.dylib
runtimes/win-x64/native/opentui.dll
```

Use the actual platform filenames and include needed companion libraries. Add
license/third-party notices and native provenance metadata. A .NET package version
identifies the managed API release; expose its exact upstream native version in
diagnostics and document the relationship.

Verify development builds, consumption from a local NuGet feed, RID-specific
self-contained publish, trimming, single-file native extraction, and NativeAOT.
Test each advertised RID on a suitable runner; cross-compilation alone is not a
runtime compatibility check. Account for extracted native paths in the loader.

## Implementation sequence and acceptance criteria

### Milestone 1 — Reproducible foundation

- Scaffold solution, `Bbt.OpenTui`, `Bbt.OpenTui.Tests` with its harness folder,
  and SDK/tool pins.
- Select the initial native version and record artifact/source provenance.
- Implement script restore/pin/build/test stages and deterministic asset staging.
- Establish ABI inventory and native load diagnostics.

Done when a clean checkout can restore the locked host artifact, build, and run
an ABI/load smoke test; repeat restore reuses verified files, and a mismatched
artifact produces a clear failure.

### Milestone 2 — Native offscreen rendering and inspection

- Implement owned buffers, basic drawing, color/attributes, and Unicode decoding.
- Implement `BufferHarness`, immutable snapshots, row/cell inspection, and diffs.
- Add focused drawing, Unicode, and snapshot-lifetime tests.

Done when tests draw and inspect real native cells without a TTY, demonstrate
wide/combined character handling, and detect an intentional rendering regression.

### Milestone 3 — Renderer lifecycle harness

- Bind renderer creation, buffers, rendering, resize, and disposal.
- Verify native testing-mode isolation and frame lifecycle semantics.
- Implement deterministic `RendererHarness` and multi-frame integration tests.

Done when frame progression and resize are testable in redirected/headless test
processes with no terminal-mode changes or native output leaking to the console.
If the pin cannot meet this, document and resolve that blocker before declaring
renderer integration complete.

### Milestone 4 — Core surface expansion

- Add text buffers/views, editing, styles, clipping/composition, and hit grids.
- Bind native layout facilities where the pin supports them.
- Add behavior tests and update the export coverage inventory for each group.
- Add an interactive sandbox (`Bbt.OpenTui.Sandbox`) and a minimal terminal lifecycle host.

Done when a styled, wrapped, editable text scenario can be exercised and inspected
through the harness, with coverage and intentional deviations documented.

### Milestone 5 — Packaged delivery

- Implement pack/CI stages and supported-RID verification.
- Pack `Bbt.OpenTui`, notices, metadata, and required native assets.
- Run isolated package-consumer, publish, and NativeAOT smoke tests.
- Document installation, script commands, public APIs, ownership/indexing rules,
  supported platforms, harness usage, and native upgrade procedure.

Done when a separate application consumes the NuGet package and renders through
the pinned native engine without a Zig/JavaScript toolchain or repository checkout.

## Native upgrade procedure

1. Run the explicit pin command for an exact candidate version.
2. Review artifact/source changes and diff native exports, structs, ownership,
   callbacks, and build dependencies against the previous pin.
3. Adapt interop and wrappers; update the coverage inventory.
4. Run ABI, in-memory regression, renderer integration, and package-consumer tests
   across the supported matrix.
5. Investigate frame differences before explicitly updating any golden results.
6. Commit the lock, bindings, tests, and release notes together; publish matched
   managed/native assets.

## Questions to settle during the first milestone

- Which exact published version has the best combination of source provenance,
  native artifact availability, inspection exports, and usable headless mode?
- Which RIDs can be tested for the first package release?
- Does that version expose complete grapheme decoding and native layout through
  its ABI, or do these require narrowly scoped upstream additions?
- What native global state and thread-affine cleanup rules constrain harness
  isolation and resource disposal?

## References

- `../gardener/build.csx`: script structure and command/stage conventions.
- [Upstream OpenTUI](https://github.com/anomalyco/opentui): obtain FFI declarations,
  native exports/build files, struct definitions, and testing helpers **at the
  selected pin**. These are the binding and artifact authority; resolve their
  paths from that revision rather than from a local checkout.
