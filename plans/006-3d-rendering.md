# Decision: application-owned 3D rendering

For [#131], use the existing pixel and image APIs for application-owned
rendering. **Defer a backend-neutral pixel adapter. A full `@opentui/three`
companion is out of scope.** The application chooses the renderer and owns its
scene, camera, and resources. The OpenTUI native scene remains authoritative
for terminal layout, paint order, clipping, scrolling, and hit testing.

## What the pinned release does

OpenTUI **0.8.4** (`d4a2af24`), checked ABI **2**, is the reference.
[`ThreeRenderable`][renderable] is a live-by-default buffered node: it initializes
lazily from a CLI frame callback, skips overlapping draws, and uses terminal
pixel geometry when available to set the perspective camera aspect on resize.
[`ThreeCliRenderer`][wgpu] renders offscreen with Three.js and `bun-webgpu`.
The CPU supersampling mode still renders on the GPU: [`CLICanvas`][canvas]
maps RGBA/BGRA readback and hands 2×2 samples per cell to Core. The default GPU
mode computes glyphs and colors [in WGSL][shader], then maps **48-byte packed
cells** for `drawPackedBuffer`. The `none` mode writes one full block per pixel.
All three modes read back to the CPU.

## Options

- **Full 3D companion — out of scope.** [Upstream's package][three-docs] includes
  Three.js scenes/cameras, textures, sprites and animation, and Rapier/Planck
  physics helpers. It requires Bun ≥1.3.14 and has a separate WebGPU binary
  matrix. Adopting a .NET scene engine would mean supporting backend and driver
  updates, device availability and loss, resize and teardown, and deployment
  modes such as trimming and NativeAOT. The pin illustrates the maintenance
  cost: it hooks Three.js's private `_animation` property and documents a
  destroy-during-init race. The upstream [manifest][manifest] and
  [license][license] identify the package as MIT; retain the required notice if
  reusing upstream code or shaders. Review redistribution terms and notices for
  any chosen backend, transitive native binaries, and bundled assets separately.
- **Backend-neutral pixel adapter — defer.** A small adapter could standardize
  explicit dimensions, row stride, channel order, orientation, alpha/color
  space, and ownership of a completed frame. A software renderer can supply
  host bytes directly; a GPU producer still owns synchronization, mapping and
  readback. `DrawSupersampleBuffer` on `OptimizedBuffer` and `RecordingSurface`
  consumes complete RGBA8/BGRA8 rows at 2×2 per output cell. It treats all of
  the stride as pixels, so strip GPU row padding or clip to the intended cell
  extent when padding cannot enter a visible 2×2 group. Missing samples at an
  odd source edge are transparent. For a higher sampling factor, resolve to
  that grid before submission or use the image path. A producer that computes
  its own cells can use `DrawPackedBuffer`; its 48 bytes per cell exceed the
  16 bytes per cell of tightly packed 2×2 RGBA8 before staging or copies.
  The checked ABI has no GPU resource import; a wrapper would still pay the
  readback and copy costs.
  Owned-buffer calls copy before dispatch; recording calls copy into the
  whole-frame stream, capped at 64 MiB. A helper would mainly coordinate frame
  handoff and format normalization around APIs that already draw the pixels.
- **Application-owned rendering — use now.** For cell output, publish completed
  pixels via `CliRenderer.InvokeAsync`, draw in local cells on the node-owned
  `FrameBufferRenderable.FrameBuffer`, and call `RequestRender`. Use
  `respectAlpha: true` if the surface should blend on composition. A custom
  node can instead record at the origin of `RecordingSurface.Bounds` in
  absolute cells; the surface expires on callback return. For a direct frame
  draft, draw offscreen and compose from a same-Context buffer. For raster
  output with native fit/crop and Kitty, Sixel, or block encoding, bind a
  `NativeImage.FromPixels` result with `ImageRenderable.SetSource`. The image
  API accepts padded rows and copies into straight-alpha sRGB RGBA8.
  `SetSource` retains the image in the same Context; replace the source because
  `UpdatePixels` requires exclusive storage. Raster output follows native
  image limits and terminal capabilities. `CellFrame` exposes image tags
  without the encoded raster or fallback block colors. See the
  [buffer](../native/CONTEXT-BUFFERS.md#drawing-and-color-values-103),
  [paint](../Bbt.OpenTui/Renderables/README.md#custom-painting-and-intrinsic-measurement),
  and [image](../native/CONTEXT-IMAGES.md) contracts.

For animated producers, keep rendering and GPU waits outside owner callbacks;
hand off an owned or exclusively leased completed frame and return it only
after the copying call. Keep one render/readback in flight and at most the
latest ready frame rather than queueing one dispatch per result. Drop stale
results on resize, detach, or shutdown. Size targets from native layout; use
`CliRenderer.Resolution` when available to account for physical cell aspect.
Keep all checked calls on the Context owner through the wrappers. Pace against
delivered frames (`FrameRendered` on the host or `FrameSubmission.Presentation`
for direct submissions); terminal backpressure can delay delivery after dispatch.

## Evidence and reopening criteria

[#103] and [#121] are closed and their APIs are present. The staged Linux
x64/glibc header and library hashes match `native/opentui.lock.json`; the header
also matches the pinned source byte-for-byte. At `a2c311d`, 54 existing tests
across `BufferDrawingTests`, `RecordedPaintTests`, `NativeImageTests`,
`ImageRenderableTests`, and `KittyImageTransportTests` passed. They check cell
glyphs/colors, recorded payload copies and clipping, retained image ownership,
presented hits, and Kitty transport under writer pressure. Sandbox `--check`
passed all 37 headless demos, and `native/verify-images.py` confirmed Kitty
upload/placement, Sixel raster bytes, and terminal restoration. These checks
establish CPU-visible submission and output; GPU behavior and physical terminal
display were not tested.

Revisit a dependency-free adapter when independent producers show the same
integration gap and have a reproducible workload with size, frame-rate, latency,
and memory targets the existing APIs cannot meet cleanly. Any GPU support claim
requires a real offscreen render and readback on the stated device/driver and
runtime matrix (`Bbt.OpenTui` currently ships Linux x64/glibc only): validate
format, color, alpha and orientation, measure copy/allocation cost and delivered
latency, and verify bounded queues under slow output, resize, device loss and
teardown with work in flight. Reconsider an optional full companion only with
demand for a shared scene-level API, an identified maintainer and backend, and
a packaging, licensing, and hardware test plan.

[#131]: https://github.com/moutansos/opentui-dotnet/issues/131
[#103]: https://github.com/moutansos/opentui-dotnet/issues/103
[#121]: https://github.com/moutansos/opentui-dotnet/issues/121
[renderable]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/three/src/ThreeRenderable.ts
[wgpu]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/three/src/WGPURenderer.ts
[canvas]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/three/src/canvas.ts
[shader]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/three/src/shaders/supersampling.wgsl
[three-docs]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/web/src/content/docs/reference/three.mdx
[manifest]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/three/package.json
[license]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/LICENSE
