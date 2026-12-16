# Migrate Bbt.OpenTui 0.1 to 0.2

`Bbt.OpenTui` **0.2.0** uses OpenTUI **0.8.4**, commit
`d4a2af24ba50636da5f222367f91746a1bf89644`, checked Context ABI **2**.
Use the matched package, header, binary and corresponding source. The older
0.1.0 assembly remains matched to 0.5.11. Recompile applications against 0.2.

## Runtimes and packaging

- 0.1 shipped only linux-x64/glibc. 0.2 packs native assets for `linux-x64`,
  `linux-arm64`, `linux-musl-x64`, `linux-musl-arm64` and `win-x64` under
  `runtimes/<rid>/native/`. The default CI lane is linux-x64/glibc; win-x64 is
  qualified through `CliRenderer.CreateTerminal`. The glibc assets require
  glibc 2.17 symbols, but the oldest glibc is not runner-tested. Windows ARM64,
  Windows NativeAOT and macOS are not supported.
- The package is no longer RID-agnostic. Project references no longer receive a
  flat `libopentui.so` beside the assembly; the runtime resolves the asset for
  the application's RID. `NativeRuntime` loads only the locked bytes for that RID.
- New dependencies: `Markdig` and `Microsoft.Extensions.Logging.Abstractions`.
- On Windows, `Renderer.CreateTerminal(...)` throws
  `PlatformNotSupportedException`; use `CliRenderer.CreateTerminal`.
  `LayoutTreeOptions.RoundFromAbsoluteEdges = true` also throws there, because
  the pinned DLL lacks that Yoga setter.
- Optional packages, published at the same version as `Bbt.OpenTui`, are new in
  0.2: `Bbt.OpenTui.Testing`, `Bbt.OpenTui.Keymap`, `Bbt.OpenTui.Keymap.Hosting`,
  `Bbt.OpenTui.QrCode`, `Bbt.OpenTui.Ssh`, `Bbt.OpenTui.TreeSitter` (grammars for
  linux-x64 and win-x64) and `Bbt.OpenTui.Fonts.CFonts` (MIT AND GPL-3.0-or-later).
  Use the same version for every `Bbt.OpenTui` package.

## Changed and removed APIs

| In 0.1 | In 0.2 |
| --- | --- |
| `new OptimizedBuffer(width, height, respectAlpha?, widthMethod?)`, `new TextBuffer()`, `new EditBuffer(events?)` | Pass the shared `ResourceContext` first. The two document constructors accept an optional `WidthMethod`. Use `host.Context.ResourceContext` or `renderer.ResourceContext` for resources projecting into that group. Views inherit ownership from their document and reject foreign draw destinations. |
| `new NativeEventSink()`, `EditBuffer(sink)`, `NativeEventSink : NativeResource`, `NativeEvent(Name, Data)`, `Drain(): IReadOnlyList<NativeEvent>` | Use `EditBuffer.Changed` or `new NativeEventSink(edit)`, a managed queue for one borrowed document. `Drain()` returns copied `EditChangeKind` values; dispose the sink to unsubscribe. The old string/byte record and unmanaged sink identity are gone. The Context demultiplexes its one native observer by full document identity. |
| `TextBuffer.RegisterStyle(name, style)` | Create `SyntaxStyle(owner)`, `Register` the style, and attach the same table with `SetSyntaxStyle` before using its token. Named style tokens belong to a table, not the document; hyperlinks go in styled chunks. |
| `Renderer : NativeResource` | `Renderer` is a Session facade implementing `IDisposable` and `IAsyncDisposable`. Use its `Session` and `ResourceContext` for checked native capabilities. |
| `Renderer.NextBuffer`, `CurrentBuffer`, `RenderOnce(force?)` | Use `RenderOnce(Action<FrameDrawingSurface>, force?, background?, useMouse?)` or `using var draft = renderer.BeginFrame(...)`; draw via `draft.Surface`, then `Commit`. Use `draft.Capture()`/`CopyTo(sameOwnerBuffer)` for provisional cells and `CaptureFrame()` for presented snapshots. `CaptureEncoderComparison()` explicitly reads native comparison state from a draft. |
| `Renderer.SetBackground(color)` | Pass the background to `BeginFrame`, `RenderOnce`, `RenderContext.Render`, or clear the active drawing surface. Background is a frame option. |
| `Renderer.KittyKeyboardFlags` | Request flags in terminal setup (`CliRendererOptions.Input.KittyKeyboard` or `Renderer.CreateTerminal`/`NativeSession.SetupTerminal`); use `NativeSession.SetKittyKeyboardFlags` for active terminal control and capability/host negotiated flags for observations. |
| `Renderer.AddHitRegion`, `PushHitClip`, `PopHitClip`, `ClearHitClips` | Native nodes and their native layout/clip define hit eligibility. Use `RenderContext.HitTest` for an eligible managed identity, or `Renderer.CheckHit` for the native presented node number. Arbitrary manual hits are removed. |
| `RenderContext.Paint(buffer)` | Retired with the managed traversal. Use `RenderContext.Render()` for scene presentation, or `FrameDraft.CopyTo` for a qualified direct-frame draft and same-Context destination. A plain offscreen buffer has its own drawing APIs. |
| `RenderContext.Render(renderer, ...)` returning `FrameStatus`; independent renderer/context pairing | It returns `FrameSubmission` and rejects a foreign Session, even under the same `ResourceContext`. Use `new Renderer(context.Session)`, or `context.Render()` and `context.Session.CaptureFrame()`. `new CliRenderer(renderer)` uses that renderer's canonical scene. |
| `Renderable.LayoutNode` (protected) and `PublishGeometry(CellRect)` (protected) | The native scene owns layout and geometry. Use `LayoutOptions`, `GetLayout`, `Bounds`, and `GeometryChanged`. A custom leaf may `SetMeasureProvider` and `InvalidateIntrinsicSize`; it cannot manufacture a hosted geometry observation or use standalone Yoga nodes. |
| `BeforeRender`, `AfterRender`, protected `RenderSelf(OptimizedBuffer)` | Hooks take `RecordingSurface`. Custom subclasses opt in with `base(context, recordSelf: true)` or `SetRecordedBody`. The old overrides on `BoxRenderable`, `TextBufferRenderable`, `EditBufferRenderable`, `TextareaRenderable`, `ScrollBarRenderable`, `SliderRenderable`, `SelectRenderable<T>` and `TabSelectRenderable<T>` are retired or use recording. To preserve a built-in body, attach before/after hooks; opting into self replaces it. Root hooks are unsupported: attach a custom child at the required Z order. Use `BufferedRenderable.DrawSurface`/`FrameBufferRenderable` for read-modify-draw. |
| `Renderable.OnGeometryChanged(change)` (protected) and built-in overrides | Subscribe to `GeometryChanged`. Native drives observation refresh. Former `TextBufferRenderable.OnGeometryChanged` and `EditBufferRenderable.OnGeometryChanged`/`OnLifecyclePass` overrides are no longer required; a custom lifecycle override may still request `OnLifecyclePass` work. |
| `TextRenderable : TextBufferRenderable`, old protected `EnsureText`, `InvalidateText`, `OnStyleChanged`, `OnTextMetricsChanged` hooks | `TextRenderable` and `TextBufferRenderable` are separate native leaf kinds with common `TextFlowRenderable`. Use `TextFlowRenderable` or `ILineInfoProvider` for shared observations; use `TextBufferRenderable` to own/bind a `TextBufferView`. Upload through the checked document or set `Content`/`StyledContent`/inline nodes on an owned text leaf. `GetLineInfo` and `GetLogicalLineInfo` are inherited; `Selectable` is shared by `Renderable`. Both text kinds still reject layout children. |
| `EditBufferRenderable.ContentBox(...)` (protected), `PlaceCursor(Renderer)` | Viewport and cursor are native. Inspect `View`/`Bounds`, configure the cursor with `ShowCursor`, `CursorStyle`, `CursorColor`, and allow native focus and frames to place it. `ReplaceText` is now public and undoable. |
| `ScrollBoxRenderable.Wrapper`, `.Viewport`, `.Content` as `BoxRenderable`, `.HorizontalScrollBar`/`.VerticalScrollBar` as `ScrollBarRenderable` | Use typed `ScrollBoxWrapper`, `ScrollBoxViewport`, `ScrollBoxContent`, `ScrollBoxBar` facades for native options and observations. They are not nodes or independent disposal/focus/paint targets. `Add`/`InsertBefore`/`Remove`, child lookup, and `Children` still operate on content; these methods use the shared tree API. `ScrollChildIntoView(string)` additionally accepts alignment/inset, with a renderable overload. |
| `LayoutTree`, `LayoutNode`, typed `LayoutOptions.Apply/Calculate` | Original standalone methods remain. Each tree owns its config, thread and detached nodes. Measured and dirtied callbacks run there; read-only queries are permitted, while nested solve, mutation and disposal are rejected. A managed provider failure invalidates its fallback so the same provider can retry. Added typed config, direction, `Display.Contents`, baseline/containing-block flags and computed margin/border. Checked depth and native failure restrictions apply. |

## Threading, output and frame behavior

- Toolkit operations and notifications marshal to one dedicated Context owner,
  including setup and after a run. Use a single logical setup caller and
  `Post`/`InvokeAsync` for compound operations and custom state. `Children` is a
  copied membership snapshot. A caller must not hold a lock needed by the owner;
  owner callbacks cannot synchronously join shutdown or another native owner.
- Native resources exist at construction. Pre-cancelled/unused hosts still do
  not start input, terminal setup or paint. Stop joins input and frees execution
  ownership. Memory/borrowed scenes retain their Session; a new host can reuse it.
  An owned terminal run that acquired setup closes its Session before releasing
  the input lease, after native restoration is delivered or the transport is
  cancelled. It cannot be rehosted after close. Use `SuspendAsync`/`ResumeAsync`
  for in-run terminal transitions. Bare `Pause`/`Resume` only change pacing.
- `FrameStatus.Rendered` and `.Skipped` retain their values; `.Pending` and
  `.Failed` are new. `FrameAttempted` reports commit admission/outcome, including
  pending or failed/skipped attempts. `FrameRendered` only reports accepted
  presentation after delivery. Dispatch completion, `DONE`, encoder `CURRENT`
  and queue admission are not presentation fences. No initial capture exists
  before presentation; failed/skipped/cancelled attempts keep the prior snapshot
  and hits. A skipped commit requires a new draft after pressure clears.
- A `DONE` ticket, scoped storage lease and output ticket have distinct lifetimes.
  Copy cells before releasing the lease; do not retain a draft surface after its
  ticket is consumed. Recording also cannot read capture, mutate tree/resources
  directly, or draw through root. `RecordingSurface.RequestRetirement` can
  defer same-Session subtree or same-Context compose-buffer retirement; accepted
  destruction survives later failure and notifications run after draft handling.
- Native determines when to update or solve. `OnLifecyclePass` may follow a Yoga
  solve; update, resize, layout and scroll may repeat within positive bounded
  native rounds (one update per node per attempt). There is no fixed one-follow-up
  solve or cross-node callback order. Staged requested styles read back immediately;
  geometry comes from checked completed native observations. A rejected stage
  keeps the accepted prefix and `RetryProperties` is explicit recovery.
- Hits follow native presented paint order and clipping, with managed eligibility
  and capture policy. An invalid old top hit is not replaced by managed search
  under it. Ordinary capture may request hit exclusion; selection capture keeps
  the owner eligible. `GetLinkIdAt`/`GetLinkAt` read encoder `CURRENT` and link
  IDs are Context-local; resolve URLs while a native resource retains the ID.
- Terminal capability packets, setup/close/suspend, mouse and focus restore are
  ordered through native output. Parser default remains Managed; Native and Shadow
  are explicit, with documented differences in [input](native/CONTEXT-INPUT.md).
  `SetCursor`/`Cursor` remain available and use checked one-based coordinates;
  the pin clamps below 1 and rejects coordinates above 65,536.
- Terminal hosts also query pixel resolution at startup, after a cell-size
  change and on resume, and query theme colors on resume. Startup waits for the
  OSC 10/11 color replies even when `CapabilityTimeout <= 0`. See the
  [palette and theme services](Bbt.OpenTui/Runtime/README.md#palette-theme-pixel-resolution-and-raw-input).
- Every `CliRenderer` reads `OTUI_SHOW_STATS`: `true`, `1`, `on` or `yes` shows
  the native stats overlay, and any other set value hides it, including on a
  borrowed renderer. `CliRendererOptions.DebugOverlayEnabled` takes precedence.
- Key releases are delivered to the new `protected virtual Renderable.OnKeyUp`,
  never to `OnKeyDown`. A subclass that already declares `OnKeyUp(KeyEventArgs)`
  now hides it and gets a compiler warning; rename it or mark it `override`.

## Layout, drawing and widget behavior

- Scene bounds use native pixel-to-cell projection, not independent managed
  offset/size rounding. Native text and editor bodies paint from their border
  box even when their own padding affects Yoga size. Use a padded parent for a
  visual inset. Native box borders reserve one cell for each enabled side and
  now support checked single-cell custom runes and focused border color.
- Buffers submit checked records with bounded dimensions/payloads and canonical
  color-intent lanes. Unsupported/noncanonical inputs can fail before a draw is
  accepted. Owned capture copies resolved text/cells; continuations are still
  empty text and do not count as an extra character in `GetText`. Indexed/default
  intent stays distinct from RGB. See [drawing and color](native/CONTEXT-BUFFERS.md#drawing-and-color-values-103).
- `OptimizedBuffer.Capture()` and `FrameDraft.CaptureEncoderComparison()` no
  longer throw `NotSupportedException` for image cells. They return those cells
  with `Cell.IsImage` set and the native glyph, often a space, as text. Pixel
  data is not copied.
- Text uploads own copied bytes: no retained managed pins or process-wide 255
  slot registry. Plain and styled input reject malformed UTF-16; append/edit
  retain .NET replacement fallback. `LoadFile` uploads UTF-8 bytes without BOM
  stripping. Text replacement clears highlights; editor replacement preserves
  surviving named highlight rows until explicitly cleared. `Text` resets edit
  history; `ReplaceText` keeps an undo point. Line breaks normalize to LF. Range,
  selection, highlight and position units differ; see [text coordinates](native/CONTEXT-TEXT.md#native-behavior-and-c-adaptations).
- Views attached once per Session scene use native prepared viewport, caret and
  selection mapping. Disposing a document invalidates its views; binding a view
  does not transfer ownership. Edit notifications are ordered post-native
  invalidations, not text snapshots or a per-frame queue. Widget notifications
  coalesce logical operations and run before any subsequent frame; raw edits do
  not replay on attach/show. Placeholder visibility follows zero display extent,
  not just an empty managed string. Placeholder links are unsupported. Native
  rejoins pinned graphemes (e.g. `👩` + `‍💻`), and zero-width range boundaries have
  the [documented limits](native/CONTEXT-EDITORS.md#ownership-editing-and-options).
- Word wrapping, painted tabs/markers, fitted text and clipped wide glyphs use
  native width and clip handling. Select and TabSelect keep typed values and
  key/event policy; oversized recorded labels use a bounded grapheme prefix.
  Native border-box art for option widgets can be inset by a padded parent.
- ScrollBox uses native offsets, bars, arrows, visibility and culling. Following
  requires one explicit enabled-axis edge (`StickyStart = null` follows neither);
  an offset at the prepared end may retain end intent on reflow, and a shrink
  clamp does not automatically re-enable manual follow. Native bar gutters may
  retain prior layout; overlay avoids that feedback. Culling starts at 16 direct
  children. `ScrollChanged` can deliver each axis's reason separately. See the
  [native scroll policy](native/CONTEXT-SCROLLBOX.md#native-scrolling-policy-and-limits).
- Coordinated selection uses presented hits and prepared native mappings. Pending
  or stale geometry cannot start a new selection, and a participating view's
  local write relinquishes the shared projection. Owned Text supports Cell
  occupancy; bound text/editors can use Boundary. An explicit partial owned-Text
  range that cannot be represented by checked cell endpoints throws without
  changing selection; use a bound view in that case. Directed gesture cells and
  normalized native document ranges are distinct. Copy uses structural preorder
  and joins non-empty portions by LF. See [scene selection](native/CONTEXT-SELECTION.md).

### Pinned limit and test baselines

- [#156](https://github.com/moutansos/opentui-dotnet/issues/156): overflow clips
  editor cells and hits, but the native caret can remain visible if the editor
  stays in paint membership. A fully culled editor loses its visible caret without
  losing focus. `ShowCursor = false` is an unconditional explicit option.
- No committed golden snapshot was changed at #104. The branch's `unicode.json`
  differs from 0.1 only in its `NativeVersion` field (`0.5.11` → `0.8.4`); cell
  text, colors, attributes and continuation flags are unchanged. The legacy text-padding
  test now checks the same visual inset through a padded box. The existing
  native text test separately asserts direct Text padding affects Yoga size,
  while paint remains at the node origin ([#97 evidence](native/CONTEXT-TEXT-NODES.md)).
  Old startup/dispatch tests observe terminal restoration and input teardown or
  `FrameRendered`, replacing deferred-backend and FIFO-equals-present assumptions
  ([#90](native/CONTEXT-FRAMES.md), [#93](native/CONTEXT-SESSIONS.md)). Cursor ABI
  assertions cover the checked state/update records and real round trip in
  place of the removed 0.5.11 struct; all generated layouts are still checked.

See the [runtime guide](Bbt.OpenTui/Runtime/README.md),
[renderable parity table](Bbt.OpenTui/Renderables/README.md#upstream-parity) and
[matched release inputs](native/README.md#matched-release-inputs) for the full
supported subset, test commands and source provenance.
