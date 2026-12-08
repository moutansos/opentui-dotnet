# Foundational renderables

Behavioral reference: OpenTUI **0.8.4** at
[`d4a2af24`](https://github.com/anomalyco/opentui/tree/d4a2af24ba50636da5f222367f91746a1bf89644),
checked Context ABI **2**. See [the scene contract](../../native/CONTEXT-SCENE-NODES.md)
for staged properties and native layout observations, the
[imperative API contract](../../plans/003-imperative-api-contract.md) for host composition,
and the [migration guide](../../MIGRATION-0.2.md) for legacy API changes.

## Example

```csharp
using Bbt.OpenTui;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

using var context = new RenderContext(60, 16);
using var renderer = new Renderer(context.Session); // Borrow the exact Session.
context.Root.Layout = new() { Padding = new(1) };
var panel = new BoxRenderable(context, "panel")
{
    BorderStyle = BorderStyle.Rounded,
    Title = " Hello ",
    BackgroundColor = Color.Rgb(20, 25, 35),
    Layout = new() { Width = LayoutValue.Percent(100), FlexGrow = 1, Padding = new(1), Overflow = Overflow.Hidden }
};
var text = new TextRenderable(context, "message")
{
    Content = "A persistent box with native word wrapping. Unicode: 界 e\u0301 👩‍💻.",
    Foreground = Color.White
};
context.Root.Add(panel);
panel.Add(text);
await context.Render(renderer, Color.Black).Presentation;

text.Content = "Updated without individual repaint calls.";
panel.Layout = panel.Layout with { Width = LayoutValue.Percent(75) };
renderer.Resize(80, 24);
await context.Render(renderer, Color.Black).Presentation;
Console.WriteLine(renderer.CaptureFrame().ToPlainText(trimTrailingSpaces: true));
```

## Tree and ownership contracts

- A `RenderContext` owns the managed identities for its Session's native scene,
  including `Root` and detached nodes. Its `ResourceContext` owns the native
  Context and thread shared by the Session and related resources.
- `Add(child, index?)` inserts in layout order, reparents within the context, and moves an
  existing child. Index identifies the child to insert before; the count appends.
  `InsertBefore(child, null)` appends; inserting before itself is a no-op.
- `Remove(child)` detaches without disposing and clears its subtree's computed bounds.
  It returns false for non-members. A detached subtree can be reattached in the same context.
- `Dispose()` on a renderable recursively detaches and disposes its children and native
  resources. It is idempotent. Context disposal also frees detached resources.
- IDs are immutable and need not be unique. `GetRenderable(id)` returns the first matching
  **direct child** in layout order. `FindDescendantById(id)` searches depth-first in layout
  order, excluding the receiver. Identity, reparenting, and removal use object references.
- Invalid indices/anchors, cycles, cross-context reparenting, disposed elements, and adding
  layout children to text throw before tree mutation. Inline `TextNode` children use the separate
  content API below, not Yoga children. The root cannot be reparented.
- Framework tree operations and their resulting notifications marshal synchronously to the
  Context owner. Use one logical application caller during setup and the host dispatcher for
  compound/custom state operations. Measurement callbacks are read-only and report errors
  after the native stack has returned.

## Plugin slots

The application defines its Core slot names, the data each slot receives, and
one shared host context. Create the scene's default registry with
`CoreSlots.CreateRegistry`, or use `SlotRegistry<TContext>.Create` with a key for
an independent registry. Reusing a live `(scene, key)` requires the same host
context object and generic type. The scene closes its registries; a shorter-lived
application feature can dispose its registry explicitly.

```csharp
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Plugins;
using Bbt.OpenTui.Renderables;

using var scene = new RenderContext(40, 4);
var status = new SlotKey<int>("status");
var app = new AppContext("Dashboard");
var registry = CoreSlots.CreateRegistry(scene, app);
using var clock = registry.Register(new SlotPlugin<AppContext>("clock") { Order = -10 }
    .Add(status, (host, count) => new TextRenderable(scene) { Content = $"{host.Name}: {count}" }));

var slot = new SlotRenderable<AppContext, int>(scene, registry, status, 0,
    fallback: () => [new TextRenderable(scene) { Content = "Ready" }],
    failurePlaceholder: (failure, _) => [new TextRenderable(scene) { Content = $"{failure.PluginId} unavailable" }],
    layout: new() { Height = 1, FlexDirection = FlexDirection.Row, Gap = 1, Overflow = Overflow.Hidden });
scene.Root.Add(slot);
slot.Data = 1;
slot.Mode = SlotMode.Replace;

record AppContext(string Name);
```

- **Append** places fallback before all output. **Replace** places all output
  and uses fallback when there is none. **SingleWinner** evaluates only the first
  contribution and uses fallback if it has no output. A failure placeholder is
  output. Lower `Order` comes first; ties follow the order registration began.
  `UpdateOrder` rearranges retained children in layout order without remounting
  them. Overlap still follows the native scene's z-index and attachment order.
  `Resolve` returns an ordered snapshot of plugin IDs and callbacks for manual use.
- `Register` runs `Setup` and returns a disposal lease tied to that specific
  registration. Live or pending duplicate IDs throw. Reusing an ID waits for the
  removed registration's nodes to leave their mounts and for its `Dispose` to
  finish before the new `Setup` runs. That order holds inside a batch and when
  callbacks replace a registration reentrantly. A pending replacement is absent
  from `Resolve`; cancelling it before setup runs needs no disposal.
- If setup fails, the registry runs `Dispose` as rollback and releases the ID
  before publishing the setup failure. A `PluginFailed` handler can then register
  a replacement if the ID is free. `Clear`, `Unregister`, and registry disposal
  release plugins after their mounts process the removals. `Batch` coalesces mount
  updates and `Changed` events; a batched replacement does not mount an interim
  fallback. Registry lifecycle callbacks can call `MeasureLayout` between those
  updates under the scene's ordinary admission rules. Disposing slots, including
  slots being retired by a composite parent, process removals without rendering
  or activating new contributions.
- A plain renderer transfers its returned subtree to the slot. The slot disposes
  it on replacement, deactivation or mount destruction. A `CoreManagedSlot`
  lends its node: `OnActivate` runs after placement, `OnDeactivate` after normal
  detachment, and `OnDispose` when that mount's contribution is removed or the
  mount is destroyed. A previously selected managed contribution still gets
  `OnDispose` if removed while inactive. The plugin releases its borrowed nodes
  and may return the same node on reactivation. Scene shutdown retires all nodes,
  attached or detached; managed hooks run during teardown and must not depend on
  placing or reusing nodes from the closing scene.
- Return one synchronous, live, detached `Renderable` from the same scene for
  each contribution and mount. A contribution may return its own retained node
  when data changes. Registrations can share a callback across mounts; each
  simultaneous mount needs its own node. Slot children are visible through the
  ordinary tree API and their properties can change, but the slot controls
  their placement and disposal while mounted. The native scene handles layout,
  paint order, clipping and hits as for any other renderable subtree.
- `PluginFailed` and bounded `PluginErrors` report callback exceptions with
  phase, source, slot and plugin ID where applicable. A failing placeholder is
  reported separately; other contributions still run. A placeholder factory can
  return its contribution's retained placeholder when rendering fails again.
  Fallback and placeholder factories return arrays, including `[]` for no output.
  The slot disposes every
  valid node it accepted from an invalid array and leaves foreign or already
  owned nodes alone. A factory that throws before returning is responsible for
  any nodes it allocated and did not return. A host fallback failure surfaces
  directly during construction or a slot setter/`Refresh`, and is reported as
  `Reconcile` during registry-driven refresh. Observer exceptions do not stop
  dispatch or cleanup. The history capacity is set on first registry creation.

The .NET API uses typed keys and host context, synchronous delegates, disposal
leases, and scene-owned registries in place of the upstream mapped types and
renderer-key store. A key's name and data type define its identity. Assignment
to `Data` reevaluates selected renderers even if the same object is assigned;
`Refresh` alone keeps cached output. Registry callbacks, automatic refresh
and cleanup run on the Context owner. Run a callback obtained from `Resolve`
through the application's owner dispatcher if it requires owner-only state.
Dispose a slot (or its ancestor) outside paint recording so borrowed nodes can
be detached and their lifecycle callbacks can run. Assembly loading is application policy.

Behavior references at OpenTUI 0.8.4 (`d4a2af24`), checked ABI 2:
[registry], [types], [Core slots], [slot guide], [Core guide], [registry tests],
and [Core mount tests]. `PluginSlotTests` and the source-linked `FrameVerifier`
check ownership, replacement, callback failures, native presented cells and hits.

```sh
dotnet test Bbt.OpenTui.Tests -c Release --filter FullyQualifiedName~PluginSlotTests
dotnet run --project native/FrameVerifier -c Release -- PluginSlots --report
dotnet run --project Bbt.OpenTui.Sandbox -c Release -- --demo plugin-slots --interactive
```

[registry]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/core/src/plugins/registry.ts
[types]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/core/src/plugins/types.ts
[Core slots]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/core/src/plugins/core-slot.ts
[slot guide]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/web/src/content/docs/plugins/slots.mdx
[Core guide]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/web/src/content/docs/plugins/core.mdx
[registry tests]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/core/src/tests/renderer.slot-registry.test.ts
[Core mount tests]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/core/src/tests/renderer.core-slot-binding.test.ts

## Layout, drawing, and invalidation

`LayoutOptions` is an immutable, complete style: use `with` to change one property. Assigning
a new default style resets previous values. Width/height/basis accept `LayoutValue.Points`,
`Percent`, `Auto`, and `Undefined`; numbers implicitly become points. Min/max dimensions,
padding, and gaps reject auto. Margins and insets allow negative values. `LayoutEdges`
specifies physical left/top/right/bottom, or `new(value)` sets all four.

Yoga in the native scene is the sole layout authority. `Bounds` caches completed native
paint geometry in absolute frame cells, not UTF-16 indices or percentages. `GetLayout`
reads the native observation without solving, and `MeasureLayout` explicitly solves without
painting. The renderer sizes the root; put constrained or positioned layouts beneath it.
Native borders reserve one cell per enabled side. Use an enclosing padded box to inset the
pinned native text viewport.

`Visible = false` removes the subtree from layout and painting. Stable ascending `ZIndex`
controls painting without rearranging Yoga children. `Opacity` is clamped to 0–1 (nonfinite
values throw) and multiplies through descendants. `Overflow.Hidden` clips the node and its
descendants to its border box; zero-size hidden nodes paint nothing. Text always clips to
its content viewport. Clip and opacity stacks restore in `finally`, including when hooks fail.
`Overflow.Scroll` uses the same drawing/hit clipping but lets Yoga measure unbounded content
along the flex main axis. It does not create offsets by itself; `ScrollBoxRenderable` supplies those.

### Native box options

`BoxRenderable` paints its body in the scene. Set
`Border` to select the sides, `Title`/`BottomTitle` to label their respective
edges, and `ShouldFill` to control the interior fill. Set `Focusable = true`
and `FocusedBorderColor` to style the focus path without a managed paint hook.
`TitleColor = null` follows the current border color.

To override glyphs, import `System.Text` and assign an eleven-rune
`BorderCharacters` value. For example, with `Border = BorderSides.All`:

```csharp
panel.CustomBorderChars = new(new('+'), new('+'), new('+'), new('+'),
    new('-'), new('|'), new('+'), new('+'), new('+'), new('+'), new('+'));
panel.FocusedBorderColor = Color.Rgb(0, 170, 255);
```

Use a space rune for a blank cell; use `CustomBorderChars = null` to restore
the built-in style. Each scalar must pass native one-cell validation. See the
[native box contract](../../native/CONTEXT-SCENE-NODES.md#native-boxes-96)
for resets, validation, and deliberate C# differences from TypeScript.

### Custom painting and intrinsic measurement

`BeforeRender` and `AfterRender` take a **write-only `RecordingSurface`**, not
`OptimizedBuffer`. For a subclass body, opt in with `base(context, recordSelf: true)`
and override `RenderSelf(RecordingSurface)` (or call protected `SetRecordedBody` when
deliberately replacing a built-in body). No opt-in or reflection is needed for the events.
Native orders those phases around the body, all before descendants. A childless
example with custom measurement:

```csharp
sealed class Rule : Renderable
{
    private int columns;

    public Rule(RenderContext context, int columns) : base(context, recordSelf: true)
    {
        this.columns = Math.Max(0, columns);
        Layout = Layout with { AlignSelf = Align.FlexStart };
        SetMeasureProvider((_, _, _, _) => new(this.columns, 1));
    }

    public void SetColumns(int value) => Mutate(() =>
    {
        columns = Math.Max(0, value);
        InvalidateIntrinsicSize();
    });

    protected override void RenderSelf(RecordingSurface surface)
    {
        CellRect prepared = surface.Bounds;
        surface.DrawText(new string('-', prepared.Width), prepared.X, prepared.Y, Color.White);
    }
}
```

- Draw in absolute frame cells using `surface.Bounds`, not potentially older node `Bounds`.
  The slot supplies its native clip and opacity. Custom stacks cannot remove the inherited
  entry and are reset between phases. `Clear` and color matrices explicitly affect the
  entire frame, independent of the slot clip/opacity.
  See [buffer drawing and color values](../../native/CONTEXT-BUFFERS.md#drawing-and-color-values-103)
  for cells, glyphs, fitted text, grids, pixels and cropped composition. `Clip` and
  `InheritedOpacity` describe the slot's initial state; they do not read back custom pushes.
- The root does not accept paint hooks. Attach a custom child at the required paint order.
  A recording cannot read or borrow any frame plane and expires on return from that phase.
  Use `BufferedRenderable.DrawSurface(OptimizedBuffer)` to draw/read an owned local surface
  in preparation. It resizes to positive native layout dimensions and is composed by native
  as the node's body, not its whole subtree. `FrameBufferRenderable` additionally supplies
  an initially sized surface you can draw into before attachment. The node owns that buffer;
  do not resize or dispose a borrowed reference to it. Call `RequestRender` after editing it
  outside preparation. Use an explicit same-Context offscreen buffer plus `Compose` when
  a recording needs a copy of an existing surface.
- Direct tree, style, resource writes, disposal and nested rendering reject during recording.
  Prepare mutations before recording; `RequestRender` schedules a later frame. To remove a
  node or independently owned composition source from **this** frame, call
  `surface.RequestRetirement(nodeOrBuffer)`. The request does not dispose in the hook.
  A node must be non-root in the same Session; a buffer must be live, independently owned in
  the same Context, not a node surface. Later phases of pending nodes and later compositions
  of pending buffers are skipped. If recording aborts before applying requests, they are
  dropped; once accepted, retirement survives any later failure. Cleanup and notifications
  run on the owner after commit or cancellation. Those callbacks see the retired topology;
  a notification mutation affects later frames, not the painted draft. Refocus requests
  wait for the disposed focus loss. In hosted callbacks, use `CliRenderer.Resize` to defer
  resizing until publication. A callback failure does not undo an accepted commit.
- A custom measure provider runs synchronously on the owner *inside* native Yoga. It is a
  leaf-only provider; return finite nonnegative sizes in cells. Completed layout, scene
  style/text/provider queries are read-only and do not flush. Production flushes all open
  scenes sharing the owner before any measurement-capable native call. Recursive measure,
  mutation, `RequestRender` and disposal are forbidden during measurement. Exceptions are
  captured and rethrown only after the native call returns. `SetMeasureProvider(null)` clears
  the provider; it does not restore an overridden built-in provider. `RequestRender` alone
  does not invalidate Yoga's measurement cache; use `InvalidateIntrinsicSize`.

Content/style/tree mutations set context-wide `IsDirty` (also exposed on renderables).
`Render()` attempts one frame and returns `FrameSubmission`; await `Presentation` for an
owned copy of delivered cells. `Render(renderer, ...)` requires the exact same Session.
There is no `Paint(buffer)` traversal. Successful presentation clears captured invalidation;
requests made from hooks affect a later frame, and failures and skipped commits stay dirty.
When hosted by `CliRenderer`,
invalidation automatically schedules paced frames and skipped-commit retries.
`node.RequestLive()` and `node.AddFrameCallback(Action<TimeSpan>)` return independent
disposable leases, active while attached and effectively visible. Frame callbacks
run before layout and may mutate properties. Hidden/detached subtrees suspend their
leases, showing/reattaching restores them, and disposal releases them permanently.
See the [runtime scheduling contract](../Runtime/README.md#demand-driven-frames-and-animation).

## Lifecycle and geometry phases

Native drives one layout/paint model. Host frame callbacks run before the attempt; within
the attempt native selects work and can require additional preparation rounds.

| Phase | What runs | What may change |
| --- | --- | --- |
| Preparation | Native `UPDATE`, `RESIZE` and root `LAYOUT_CHANGED` requests. `OnLifecyclePass` is selected at most once per attempt, possibly after Yoga has solved. No cross-node callback order is promised. | Geometry/preparation callbacks may mutate; native decides whether to solve or prepare again within fixed bounds. Custom owned surfaces redraw here. |
| Recording | One `RECORD` request, then `BeforeRender`, recorded self (if opted in), and `AfterRender` for native-selected slots, in paint order. | Drawing only; `RequestRender` retains another frame. Native plays the recording at each node's paint position. |
| Draft/presentation | `DONE` synchronizes remaining native geometry; commit and output delivery then complete. | Geometry handlers at `DONE` affect later frames. Capture and hits publish at the presentation endpoint, not at `DONE`. |

See [the recording contract](../../native/CONTEXT-PAINT-HOOKS.md) for bounds,
failure handling and pinned native/managed differences.

`IsEffectivelyVisible` means attached to `Context.Root` and `Visible` through every ancestor.
Opacity and clipping do not change it. `AttachmentChanged` reports the node, its previous and
new parent, and why the transition happened: inserted, reparented, removed, shown, hidden,
carried by an ancestor, or disposed. Notifications run after the tree mutation. Hiding does
not detach a node, and reattachment does not restore anything automatically.

`RegisterCleanup` is the one cleanup path for capture and other eligibility-bound state owned by a
widget. The action runs once when the node stops being effectively visible, including when an
ancestor is hidden or detached. Showing or reattaching re-arms it without running it. Disposal
runs it once more when it was armed, then drops it. Disposing the returned registration removes
it early. The context also reaches registrations of detached nodes when it is disposed.
Focus uses the same eligibility rule but its own transition queue; see the
[runtime focus contract](../Runtime/README.md#focus-and-keyboardpaste-dispatch).

## Styled text and inline nodes

`TextRenderable` and `TextBufferRenderable` share `TextFlowRenderable`. The former is an owned
native text node; the latter can bind an explicit same-Context public `TextBufferView`. The native
scene owns measurement, wrapping, truncation and drawing; each renderable is one Yoga leaf.
See [the scene text guide](../../native/CONTEXT-TEXT-NODES.md) for ownership, line/scroll coordinates,
selection, and migration differences from the legacy implementation.

```csharp
using Bbt.OpenTui.Text;
using static Bbt.OpenTui.Text.StyledText;

var flow = new TextRenderable(context) { Attributes = TextAttributes.Bold };
var sentence = flow.Add("Inherited blue ", new TextStyle(Color.Rgb(80, 150, 255)));
var emphasis = sentence.Add("and italic", new TextStyle(Attributes: TextAttributes.Italic));
flow.Add(" in one wrapped paragraph. 界 e\u0301 👩‍💻");
panel.Add(flow);
emphasis.Text = "changed incrementally";

// Or replace the same authoritative inline tree with an immutable chunk snapshot:
flow.StyledContent = Compose($"Normal {Link("https://opentui.com", Fg("brightBlue", "link"))}");
```

- `TextNode.Text` precedes its ordered `Children`. `Add(string, style)` returns a new node;
  `Add(node, index?)`, `InsertBefore`, `Remove` and `Clear` support identity-preserving mutation.
  Colors/links inherit when null; attributes combine with bitwise OR. There is no attribute-unset
  or explicit link-reset sentinel. Chunk boundaries may divide graphemes, but not surrogate pairs;
  native lays out the concatenation. Style ranges use native independently measured chunk widths.
- `TextNode` is context-bound inline content, deliberately **not** `BaseRenderable`/`Renderable`:
  no Yoga node, independent hit target, focus, bounds or global renderable lookup. `TextNode` on the
  flow exposes its owned root; its typed `Children` is the authoritative content tree. Unlike
  upstream's string/node union, every inline child is a typed node, optionally containing text.
- Attached mutations flush earlier staged scene properties and upload immediately. The managed
  tree is published only after checked native acceptance. Native replacement still rebuilds the
  complete flow, not a rope diff; style-only identical-byte changes do not dirty Yoga.
- Attached inline nodes are recursively disposed with their owning flow. `Remove`, `Clear`,
  `Content = ...` and `StyledContent = ...` **detach**, not dispose, previous inline children;
  dispose retained detached nodes yourself before disposing the context. Inline roots cannot
  be moved or independently disposed. Moves/cycles/invalid indices are validated before mutation.
  The context tracks layout renderables, not detached managed-only inline nodes.
- Unlike upstream's competing manual-content/child-content modes, there is one content tree:
  `Content` reads concatenated text and assignment replaces it; `StyledContent` reads a resolved
  immutable snapshot and assignment replaces it. Later `Add` always appends to that tree.
- `Truncate` enables native middle truncation (`...`, not U+2026); use `WrapMode.None` for a
  single-line preview. `TabIndicator` is a nullable Unicode scalar and `TabIndicatorColor` styles it.
  Owned scene text has a fixed two-cell tab; use a bound view for custom `TabWidth` or arbitrary-width
  `MeasureText`. Native preparation sets text viewport size from the border box; use a padded parent
  to inset text. Line observations use display columns and virtual rows, not UTF-16 indices.
- `MeasureText` uses native dimensions (width zero means intrinsic). `GetLineInfo` copies
  viewport-visible visual lines; `GetLogicalLineInfo` copies **all visual lines**, despite upstream's
  name. Each snapshot contains the document-global start offset, width, logical source line and
  wrap index. Copies survive mutation and disposal; no native array pointer escapes the lock.

### Syntax-highlighted code

`CodeRenderable` owns one native text buffer and view. It supports the same native wrapping,
scrolling, line observations and selection as the other text renderables. For a built-in
parser, install the matching [optional Tree-sitter package](../../Bbt.OpenTui.TreeSitter/README.md):

```csharp
using Bbt.OpenTui;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Text;
using Bbt.OpenTui.TreeSitter;

using RenderContext scene = new(48, 8);
await using TreeSitterClient client = new(scene.ResourceContext);
using SyntaxStyle syntax = SyntaxStyle.FromTheme([
    new(["keyword"], new(Color.Rgb(255, 145, 125), Attributes: TextAttributes.Bold)),
    new(["string"], new(Color.Rgb(155, 210, 250))),
], scene.ResourceContext);
using CodeRenderable code = new(scene)
{
    Content = "const greeting = \"hello\";",
    Filetype = "typescript",
    SyntaxStyle = syntax,
    Highlighter = client,
    Streaming = true,
    DrawUnstyledText = false,
};
scene.Root.Add(code);
await code.HighlightingDone;
await scene.Render().Presentation;
```

- `Highlighter` is an explicit, borrowed `ICodeHighlighter`; `TreeSitterClient` implements it.
  The core package has no parser, bundled grammar or global client. The highlighter and optional
  `SyntaxStyle` must share the renderable's `ResourceContext`; callers dispose them. Missing
  highlighters or file types show plain text immediately, regardless of `DrawUnstyledText`.
  Unsupported types, parse failures and hook failures also settle to plain text.
- Changing the source, file type, theme, base group, visibility options (`Conceal`,
  `DrawUnstyledText`, `Streaming`), highlighter or hooks supersedes the old request. Use
  `RefreshHighlighting()` after changing definitions in place or changing a client registry.
  Requests use complete snapshots, like the pinned `Code.ts`. Changes in one owner turn launch
  only the latest snapshot on a deferred turn, even when hidden, detached or culled. A superseded
  parser cannot hold up newer work; there is no dependency on a future native `UPDATE` hook.
- `DrawUnstyledText` defaults to `true`: new source can paint in the document's default style
  while pending. With `false`, the native view measures the source but gates its paint. In
  streaming mode a settled view keeps painting its previous document until the
  highlight arrives, as long as the native scene reaches it. For an omitted block, the updated
  source is measured immediately and cannot paint until it settles. The paint gate does not
  change native hit membership. `HighlightingDone` waits for application, supersession or native
  node retirement, including direct Context shutdown. Use the normal presentation fence to
  observe a delivered frame.
- `OnHighlight` and `OnChunks` are ordered, cancellable `ValueTask` hooks. Each invocation
  starts on the owner, outside native callbacks. After an asynchronous wait, application code
  that needs owner affinity should explicitly dispatch again. Return `null` to keep the input.
  Hooks receive immutable snapshots and half-open UTF-16 ranges in `Content`; chunk ranges
  describe the generated chunks before any hook rewrite. Reentry or disposal prevents stale
  results from entering later stages or writing to the native view.
- `BaseHighlight` names an optional initial style group. More-specific captures overlay
  less-specific ones; equal-specificity captures apply in query/hook order. `Conceal` defaults
  to `true`; it applies capture conceal metadata and `conceal.*` groups. Generated ranges snap
  outward to .NET text elements. A nested whitespace skip leaves a surviving outer replacement
  and its source range intact. Whitespace skipped after a replacement stays outside its range.
  Existing `StyledText` rules apply to hook-supplied chunks, including links. Use `Content` to
  update the source; the renderable controls view text.
- `PlainText`, selected bytes and line information refer to the actual native document. Unlike
  pinned `Code.ts`, logical line numbers aren't remapped to raw source after conceal or a hook
  rewrites text. Use the chunk hook's source ranges for source offsets. The upstream internal
  `initialStyledText` / `updateStreamingPreview` path isn't part of this API.

### Line-number gutter

```csharp
var editor = new TextareaRenderable(context)
{
    Text = "This line wraps in the available space.\nThe next logical line gets a new number.",
    Layout = new() { FlexGrow = 1, FlexShrink = 1, Height = 5 },
};
var numbered = new LineNumberRenderable(context, editor)
{
    Layout = new() { Width = 30 },
    GutterLayout = new(MinWidth: 4, PaddingRight: 1),
    LineNumberOffset = 19,
};
numbered.SetLineSign(1, new(Before: "▶", BeforeColor: Color.Parse("brightCyan")));
numbered.SetLineColor(1, Color.FromHex("#385672"));
panel.Add(numbered);
```

- Wrap one same-scene renderable implementing `ILineInfoProvider`, including `TextRenderable`,
  `TextBufferRenderable`, `CodeRenderable`, and `EditBufferRenderable`/`TextareaRenderable`.
  Pass it to the constructor or add it to an empty wrapper. `Target`, `Children`, and lookups expose
  the application child; the native gutter spacer is private. `Remove`, `ClearTarget` and native
  reparenting detach the target without disposing it; disposing the wrapper disposes its attached
  target. Adding a second child or a non-provider throws. A detached wrapper retains its settings.
- Keys for line colors, signs, hidden numbers and explicit numbers are zero-based logical rows.
  The default display is `logical row + 1 + LineNumberOffset`; a remap replaces it outright.
  `HideLineNumbers` hides only the number, while `ShowLineNumbers = false` collapses the whole
  gutter and keeps content backgrounds. Visibility settings work before a target is set.
  The collection properties take owned immutable snapshots; assign a new collection to replace one.
  Use `SetLineColor`/`ClearLineColor` and `SetLineSign`/`ClearLineSign` for individual rows.
- The number and signs paint only on native `WrapIndex == 0`, even when the top visible row starts
  partway through a wrapped line. Decorations follow native vertical offsets and the accepted paint
  rectangle through ancestor scrolling, clipping and resize. Use viewport-local target coordinates
  for selection: gutter cells hit the wrapper, text cells hit the target, and the wrapper does not
  take focus or enter a selection by default. Background decoration paints underneath the target, so
  its own opaque backgrounds and native selection colors take precedence.
  A target retired during recorded paint loses its decorations in that same presentation;
  the surviving wrapper's own paint handlers still run in native order.
- Width reserves the longest logical number (including a minus sign), configured minimum/padding, and
  additional sign columns. Soft-wrap rows do not inflate digit count. Signs are measured by checked
  native Unicode widths, fit within the accepted native gutter, and respect its clip. A sign text may
  be up to 65,536 UTF-8 bytes. Gutter dimensions are nonnegative whole cells; requested total width
  saturates at 16,777,216, the largest consecutive whole-cell range representable in Yoga's float style.
- The wrapper is always a clipped native flex row. Its explicit height, padding and parent constraints
  apply; the target drives natural height and retains its own layout options. Use `FlexGrow = 1` and
  `FlexShrink = 1` on a target that should fill the space remaining beside the gutter. A custom
  provider reports layout of rows painted from its native border-box origin. Custom provider changes
  and direct borrowed-view writes should call `RequestRender()` when they do not already schedule a
  frame. The next frame observes the accepted view and can reflow the gutter when digit count changes.
  The gutter numbers the active editor view, including a multiline placeholder while it is displayed.
  `EditBufferRenderable.LineCount` still reports the editable document's count; the `ILineInfoProvider`
  count reports the active view's unwrapped rows. The checked viewport-row query includes wrap indices;
  an arbitrary off-viewport query must copy the whole native list because ABI 2 has no editor start-row parameter.

The [pinned upstream gutter](https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/core/src/renderables/LineNumberRenderable.ts)
uses mutable JS maps, overrides requested height and ignores initial gutter visibility. The managed
API uses typed colors, immutable layout and collection replacements, preserves requested height,
honors initial visibility, and clips decorations to accepted native child geometry. The sandbox
`line-numbers` demo shows both a code view and a textarea.

### Unified and split diffs

```csharp
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Text;

var diff = new DiffRenderable(context)
{
    Patch = """
        --- a/app.ts
        +++ b/app.ts
        @@ -12,2 +12,2 @@
        -const greeting = "Welcome to the workspace";
        +const greeting = "Hello, 世界";
         print(greeting);
        """,
    View = DiffView.Split,
    SyncScroll = true,
    WrapMode = WrapMode.Word,
    Layout = new() { Height = 8 },
    Colors = new() { Added = new(Content: Color.Parse("#163b2a")) },
};
context.Root.Add(diff);
```

- The viewer uses a built-in, dependency-free C# unified-patch parser in place of upstream's
  `diff`/`parsePatch`. It reads the first file, supports headerless hunks, Git rename metadata, GNU
  recursive `diff -ru` file preambles, jsdiff `Index:`/underline headers, LF and CRLF, omitted or
  zero counts, and `\ No newline at end of file` markers. GNU `Only in <directory>: <name>`
  status lines outside hunks are skipped. A no-newline marker annotates
  a line without adding a row. `OldPath` and `NewPath` are informational header values (rename
  names take precedence, Git quoting is preserved). A rename without hunks or a binary patch
  has no code rows. The widget never opens a path or applies a patch.
- Malformed hunk ranges, counts or headers set `ParseError` and show a diagnostic followed by
  the patch as plain text. Control characters other than tabs and line breaks display as `�`.
  An empty patch clears the panes. Combined merge diffs and email patch envelopes are outside
  this parser's unified-file format.
- Unified is the default. Removed rows keep their old line numbers; added and context rows show
  new numbers. Split pairs runs of changes in order and retains old and new numbers respectively.
  Native views resolve wrapping at the actual pane widths. The shorter line gets blank padding
  in its native document; those rows have no line number or sign and can appear in native selection.
  `GetHunkRowOffsets(side)` returns zero-based visual rows after a prepared frame.
- Use `Colors` to set content and gutter backgrounds separately for each line kind, plus sign
  colors and the common gutter colors. `GutterLayout` adjusts width and padding;
  `ShowLineNumbers = false` hides the gutter and its signs while retaining content colors.
  Signs and numbers appear once per logical line, including when the text wraps.
- Mouse wheel scrolls the pane under the pointer; Shift+wheel scrolls horizontally when wrapping
  is off. Enable `SyncScroll` to copy the active pane's accepted offsets to the other pane on
  wheel input or a `ScrollTo(x, y, side)` call. Each native view clamps to its own extent; horizontal
  offsets can differ. `GetScrollOffset(side)` reads the accepted offset in display columns and
  virtual rows. Replacing `Patch` or switching views rebuilds panes and starts them at the top.
- Optional highlighting uses `Filetype`, a borrowed same-Context `ICodeHighlighter` (such as
  `TreeSitterClient`) and a borrowed `SyntaxStyle`. Without a usable highlighter the diff remains
  readable in plain text. `Conceal` defaults to `false`; when enabled, concealment preserves
  logical line breaks so patch numbers and sides stay aligned. `HighlightingDone` waits for
  the current highlight requests, and the next prepared frame reflects the result. Dispose the
  diff to retire the panes and pending requests; it does not dispose the theme or highlighter.

The [pinned upstream Diff](https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/core/src/renderables/Diff.ts)
uses string options, a fallback syntax style and pane-local line-color overrides. This API uses
typed view, wrap and color settings, defaults to plain text without a parser, and exposes styling
by patch line kind. The code views and gutters are owned parts of the diff. They can be inspected
through scene children and hits; configure, scroll, or dispose the diff through its public API.
Its panes do not expose mutable native views. Text remains selectable through the scene.
The sandbox demo is `unified-and-split-diff`.

### Styled text tables

```csharp
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.Text.StyledText;

var table = new TextTableRenderable(context)
{
    Layout = new() { Width = LayoutValue.Percent(100) },
    ColumnWidthMode = TextTableColumnWidthMode.Content,
    BorderStyle = BorderStyle.Rounded,
    CellPaddingX = 1,
    Content =
    [
        [new(Bold("Service")), new(Bold("Status"))],
        [new("Worker"), Compose($"{Fg("brightGreen", "Ready")} · 東京 e\u0301")],
    ],
};
context.Root.Add(table);
```

- Assign `Content` to replace the rows. The table takes a read-only snapshot, pads ragged
  rows to the longest row, and treats null cells and rows as empty. Header styling is up
  to the caller. `Foreground`, `Background` and `Attributes` supply cell defaults;
  `BackgroundColor` fills the table's layout box, including space outside a content-width grid.
- `ColumnWidthMode.Full` (default) spreads extra width evenly, with earlier columns taking
  any remainder. `Content` keeps extra space outside the grid. `WrapMode.Word` (default)
  and `Character` fit narrow widths using the `Proportional` or `Balanced` `ColumnFitter`.
  `None` preserves intrinsic widths. Columns keep at least one text cell plus padding;
  if they still overflow, native scene clipping applies. A `ScrollBoxRenderable` can
  expose the table's wrapped height inside a smaller vertical viewport. Grid widths
  and point-based horizontal size constraints cap at 16,777,216 cells.
- `Border` controls separators. `OuterBorder` follows it until changed independently;
  assigning the current value is a no-op, and `ResetOuterBorder()` resumes following.
  `ShowBorders = false` hides glyphs while preserving their space. `ColumnGap` applies
  when inner separators are disabled. `CellPadding`, `CellPaddingX` and `CellPaddingY`
  are whole-cell counts per side and clamp negative values to zero.
- Drag within one cell for a partial selection. A vertical drag staying in one column
  locks that column; moving across columns selects a grid region. Scrolling and reflow
  keep the original native anchor even when it leaves the viewport. `GetSelectedText()`
  joins nonempty cells with tabs and rows with LF, preserving logical line breaks inside
  cells. `GetCellSelections()` reports each half-open native display-column range with its
  zero-based row and column; `GetSelection()` returns the first. The shared selection
  coordinator treats the table's text as one formatted contribution.

See [native table behavior and adaptations](../../native/CONTEXT-TEXT-TABLE.md) and the
`text-table` sandbox demo.

### Streaming Markdown

````csharp
using Bbt.OpenTui.Renderables;

var document = new MarkdownRenderable(context)
{
    Options = new()
    {
        Streaming = true,
        TableOptions = new() { Style = MarkdownTableStyle.Columns },
        CodeBlockRenderers = new Dictionary<string, MarkdownNodeRenderer>
        {
            ["status"] = (node, ctx) => new TextRenderable(ctx.Context) { Content = $"Status: {node.Text}" },
        },
    },
    Content = "# Build report\n\nWaiting for **results**…",
};
context.Root.Add(document);
document.Content += "\n\n```status\nready\n```";
document.Streaming = false;
````

- Headings and prose use `TextRenderable`; lists and quotes group native children in
  boxes, rules use native borders, fenced or indented code uses `CodeRenderable`, and
  GFM pipe tables use `TextTableRenderable`. Text and table cells participate in normal
  native selection. List markers are a nonselectable gutter; copy follows the shared
  selection coordinator's tree order. Grid tables default to full width; `Columns`
  defaults to intrinsic widths and a two-cell gap. Padding, fitting, wrap, borders,
  border color and selection are configurable through `Options.TableOptions`. An
  explicit outer border is visible even when inner borders are disabled. Header-only
  tables display as tables. GFM rows may omit trailing cells or contain just one
  cell without pipes; excess cells are ignored and `\|` inside table code spans
  displays as `|`. A lone `|` in a table displays an empty row, as in the pin.
  Markdown alignment marker columns currently use the text table's left alignment.
- `Options.Conceal` defaults to `true`. It hides recognized inline delimiters and
  heading markers; list/quote gutters and rules stay structural. With concealment off,
  display recognized inline syntax and canonical heading markers. `Options.ConcealCode`
  defaults to `false` and controls capture concealment inside code, independent of the
  surrounding markup. `Options.SyntaxStyle` and `Options.Highlighter` are optional,
  borrowed same-Context resources. Markdown styles include `default`, `markup.heading.1`
  (and other levels), `markup.strong`, `markup.italic`, `markup.strikethrough`,
  `markup.raw`, `markup.list`, `markup.quote`, `markup.link.label`, `markup.link.url`
  and `conceal`; groups fall back through their intermediate scopes. After updating a
  theme in place, call `RefreshStyles()`.
- Supported absolute HTTP(S) and mail links are native hyperlinks. Concealed explicit
  links include a readable destination when the terminal cannot present OSC 8 or a
  destination cannot be attached. Images show their alt text and use the enclosing
  link when linked, or their own supported URL when standalone. HTML blocks and
  inline tags are recognized and displayed literally, including Markdown markers
  or links inside them. Parsing never runs HTML, opens a link, reads a referenced file, or
  downloads an image or grammar. Unsupported schemes remain text. Terminal control
  characters in display text are replaced before uploading.
- Use `Content += chunk` while `Streaming` is on. The whole source is parsed at each
  change, so a later reference definition, Setext underline, fence continuation or
  table row can revise an earlier interpretation. Unchanged blocks at the same source
  position keep their native identities, resources and selection; a normal append
  only replaces the changing tail or adds a new block. There is no irrevocable
  scrollback stable count. Turning streaming off finalizes the streaming settings of
  code blocks; `Content` always uses the same grammar, even for an unclosed fence.
- `Options.RenderNode` runs for top-level blocks. Return `null` to try the language map
  for a fenced block, then the built-in renderer. `Options.CodeBlockRenderers` also
  applies to nested fences; map keys and fence info strings share
  `CodeFileTypes.FromInfoString` (for example, `.TSX title=Button` → `typescriptreact`).
  Each map assignment is snapshotted. The callback receives a parser-neutral
  `MarkdownNode` and the requested options. `DefaultRender()` creates one default node
  per block attempt; use it synchronously in the callback. An unused default is
  disposed. Return a live, detached, unowned renderable from the same scene. Markdown
  owns its placement and disposal, while custom widgets continue to manage their own
  state and layout. The default code block's native view stays private, including
  during the callback and when the default is wrapped in a custom widget. Wrappers
  containing a built-in default cannot be detached, moved, or retired independently
  of the Markdown block. During the callback a default is reserved for that render
  attempt. You can put it in detached wrappers, but neither it nor a wrapper
  containing it can be attached to the scene, disposed, or adopted by a different
  composite during that attempt. A custom result transfers only after unused defaults
  have been disposed and the result is still detached and unowned. A rejected result
  stays with its caller or the parent that accepted it during cleanup.
  Unrelated custom children, including a separate nested Markdown document, remain mutable. `Children`
  exposes block identities for observation; configure built-in blocks through Markdown.
- Updates and callbacks run on the Context owner. An invalid render result or callback
  failure during preparation leaves the accepted document intact. Selection and
  lifecycle notifications see only the committed tree. A rejected replacement sends
  no staged attachment notifications; after commit, retired block disposal notifications
  precede new block attachment notifications. Notification failures are reported with
  the accepted document still installed. Reentrant document updates and
  nested layout or rendering during an update are rejected. A callback retains ownership
  of any custom nodes it does not return.

**Parser decision for #119.** The pinned [OpenTUI Markdown implementation](https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/core/src/renderables/Markdown.ts)
uses `marked` for tokenizing and Tree-sitter for many inline paint paths. OpenTUI 0.8.4's
checked ABI has no `ot_markdown_*` parser. The core library uses **Markdig 1.6.0**
(BSD-2-Clause) with CommonMark, pipe tables, autolinks, strikethrough and task lists.
It builds native scene nodes directly from the AST without an HTML renderer, JavaScript,
or an optional Tree-sitter grammar. The tradeoffs are one managed package dependency,
an O(document) parse per edit, and Markdig's grammar and styling differences from
`marked` and Tree-sitter. C# always exposes top-level blocks, uses native rich text
for ordinary prose, renders task markers as `[x]`/`[ ]`, and can recursively compose
quote contents. Built-in changed blocks are replaced synchronously, rather than
coalescing ordinary text or mutating a changed block's old wrapper in place.

A later native parser requires a matched native source/header/library bump and checked
owner-thread wrappers for its parser resources and snapshots. Replace the Markdig AST
adapter and its inline/block projection when the new native token model covers source
ranges, link references, nested blocks and table cells. Keep the public hook descriptors,
native scene composition and identity policy. Replay the pinned snapshot, append-boundary,
ownership and AOT tests before removing the managed dependency.

`MarkdownRenderableTests` compares frames, block roles and geometry with the pinned
headless renderer, checks character-by-character appends against fresh renders,
and counts native block replacements across a long stream. The frame verifier and
package consumer run the core path in JIT, trimmed JIT and NativeAOT. Try the sandbox
`markdown` demo to append chunks and toggle syntax markers.

### Text coordinates and native ownership

| Unit | Conversion / contract |
| --- | --- |
| C# string | Zero-based UTF-16 code-unit index. `TextCoordinates.Utf16ToUtf8` / `Utf8ToUtf16` reject split scalars and malformed UTF-16/UTF-8. |
| UTF-8 | Byte offset, **not** terminal width. `TextBuffer.ByteSize` includes normalized LF separators. |
| .NET grapheme | `GraphemeToUtf16` / `Utf16ToGrapheme` use `StringInfo` text elements and reject interior indices. The runtime's Unicode segmentation is not assumed to match the native pin. |
| Native range/selection offset | Display columns with one offset per LF. `GetTextRange` returns whole intersecting native clusters. Coordinate helpers use .NET text-element boundaries, but obtain **every width from native prefix measurement**, never .NET width estimates. `Utf16ToDisplayOffset` rejects an interior .NET grapheme; zero-width boundaries share an offset. `DisplayOffsetToUtf16` is right-biased: rounds through a wide/tab cluster and past all zero-width elements at that position, including an all-zero-width document's end. They are not inverses at ambiguous positions. Runtime/native Unicode segmentation may differ; for exact native selection boundaries use native ranges/line information directly. Indices refer to normalized `Text`, not pre-normalization input. |
| Native highlight offset | Display columns **excluding LF**. `DisplayLength` excludes LF; subtract the preceding logical-line count from a range offset when constructing a global highlight. |
| Visual position | Cell row/column after native wrapping; copied line information maps back to source logical lines and document offsets. It is not a string index. |

Low-level documents take an explicit `ResourceContext`.
Views retain their document; destroying the document destroys its dependent views. Native scenes
bind each view to at most one node. Drawing into an owned `OptimizedBuffer` requires the same Context.
`Append`, `Text` replacement and `SetStyledText` copy inputs. Empty styled replacements clear the
document. There is no managed pin, reserved append slot or 255-operation ceiling.

Attach a `SyntaxStyle` to one or more same-Context documents and use its `Register`/`Resolve`
tokens with `AddHighlight` (global) or `AddLineHighlight` (line-local). Priority defaults to 2,
above styled runs' native priority 1. `GetLineHighlights` copies line-local spans including styled
runs. `RemoveHighlights(reference)`, `ClearLineHighlights` and `ClearHighlights` act on native
records. Plain replacement, file load and `Clear()` on a `TextBuffer` clear highlights;
replacing an `EditBuffer` retains named highlights on rows that still exist. Named style tokens survive. Low-level
highlight offsets are fixed columns: reapply highlights if tab-width changes affect them.
See the [Context text guide](../../native/CONTEXT-TEXT.md) for viewport-local selection, links,
editor notifications, history and exact pin differences.

### Syntax themes, extmarks and bare links

```csharp
using SyntaxStyle theme = SyntaxStyle.FromTheme([
    new(["markup.link.label"], new(Color.Rgb(100, 150, 255), Attributes: TextAttributes.Underline)),
    new(["tag"], new(Color.Rgb(220, 170, 60), Attributes: TextAttributes.Bold)),
], context.ResourceContext);

using TextareaRenderable editor = new(context) { Text = "To: [Ada]", SyntaxStyle = theme };
uint mention = editor.Extmarks.RegisterType("mention");
editor.Extmarks.Create(new(4, 9, Virtual: true, Style: theme.Resolve("tag.mention"), TypeId: mention));

using TextRenderable docs = new(context)
{
    StyledContent = new StyledText("See https://opentui.com/docs.").DetectLinks(theme),
};
```

`FromStyles` takes named `SyntaxStyleDefinition` values; `FromTheme` applies each token to its
listed scopes and the last declaration of a scope wins. `Resolve` and `GetStyle` first check the
exact name, then the root before the **first** dot: `markup.link.label` falls back to `markup`,
even if `markup.link` exists. `ResolveExact` is available for exact-only token lookup. `MergeStyles`
applies definitions left to right. A later specified color overrides an earlier one, and
`ClearAttributes` explicitly turns off individual flags. `Register` accepts the existing
`TextStyle`; flags present on it are added when merging.

`EditBuffer.Extmarks`, `EditorView.Extmarks` and `EditBufferRenderable.Extmarks` give access to the
same controller for a document. Ranges are half-open native display offsets including logical
newlines. Use `GetAtOffset`, `GetVirtual` or `GetAllForTypeId` to query them. Virtual marks refer to
real text; supported caret commands can skip them, and Backspace/Delete at the appropriate edge
can remove their entire range in one native undo step. See the
[editing and lifetime details](../../native/CONTEXT-TEXT.md#experimental-extmarks).

`StyledText.DetectLinks` finds visible bare HTTP(S) URLs across chunks. It leaves existing linked
chunks intact, keeps chunk colors and attributes unless the optional link-label theme overlays
them, and keeps terminal punctuation outside the link. The native text resource holds the actual
link. Markdown source highlights, concealed delimiters, and the upstream HAST helper are outside
this API. No current .NET consumer requires a HAST-to-styled-text adapter.

The `styled-text` and `text-nodes` sandbox demos port representative lyrics/status/dashboard/link
and nested composition/dynamic mutation examples from upstream #52's `4954312d` reference. They use
typed C# chunks instead of tagged template literals; manual updates replace upstream's timed dashboard.
Selectable-text pointer interaction, per-inline events and font modes are not part of the inline
node surface.

## Bitmap fonts

Use `ASCIIFontRenderable` for short banners and headings. Give the label an
immutable `ASCIIFontFace`. The optional
[`Bbt.OpenTui.Fonts.CFonts`](../../Bbt.OpenTui.Fonts.CFonts/README.md) package
provides `CFonts.Tiny`, `Block`, `Shade`, `Slick`, `Huge`, `Grid`, and `Pallet`
from OpenTUI 0.8.4.

```csharp
using Bbt.OpenTui.Fonts;

ASCIIFontRenderable banner = new(host.Context, CFonts.Block, "banner")
{
    Text = "OPEN",
    Colors = [Color.Parse("#8be9fd"), Color.Parse("#ff79c6")],
    SelectionBackground = Color.Parse("#264f78"),
    SelectionForeground = Color.White,
};
host.Root.Add(banner);
```

`Colors` is an owned palette in band order; missing bands use the first color.
The defaults are white ink, transparent background, and source text
selection enabled without highlight colors. The checked measure provider supplies
intrinsic dimensions (at least one column for empty text); normal `Layout` width,
height, flex and positioning still apply. The native-sized `Surface` becomes
available during preparation. Use `ASCIIFont.MeasureText` to get unclipped cell
dimensions and `ASCIIFont.Draw` for ink-only drawing into an existing owned buffer.
The latter defaults to a black background on ink cells, and does not fill gaps.

To use your own data from core, supply glyph rows with a common height and a
space glyph. For example:

```csharp
ASCIIFontFace face = new(height: 2, letterSpacing: 1, new Dictionary<char, string[]>
{
    [' '] = ["   ", "   "],
    ['A'] = [" # ", "###"],
});
banner.Font = face;
```

The pinned glyph run is case-insensitive and does not wrap. Unsupported UTF-16
units (including newline controls) advance by the face's space width without
drawing the space glyph or adding letterspacing. Selection uses the same column
advances but copies the original case, punctuation, whitespace and Unicode text;
a grapheme such as an emoji sequence stays whole. Drag or use the scene's Cell,
Word and Line gestures. `banner.Selection` reports half-open UTF-16 offsets;
`GetSelectedText()` and the scene coordinator report the copy. Changing `Text`
or `Font` invalidates the gesture; recoloring preserves it. See the
[paint, selection and font provenance notes](../../native/CONTEXT-ASCII-FONTS.md).

Run `dotnet run --project Bbt.OpenTui.Sandbox -- --demo ascii-font --interactive`
to switch between faces, drag-select the banner, and toggle the Select's bitmap labels.

## Select and key bindings

`SelectRenderable<TValue>` (#44) is a focusable list with one selected index. Options are immutable
`SelectOption<TValue>(Name, Description, Value)` records, so events hand back the application's typed value.

```csharp
SelectRenderable<string> pages = new(host.Context, "pages")
{
    Options =
    [
        new("Home", "Navigate to the home page", "home"),
        new("Settings", "Configure application preferences", "settings"),
    ],
    SelectedIndex = 1,                                  // After Options: assignment clamps to the options present.
    ShowScrollIndicator = true,
    KeyBindings = [new("space", SelectAction.SelectCurrent)],
    Layout = new() { Width = 40, Height = 10 }          // No intrinsic size, as upstream.
};
host.Root.Add(pages);
pages.SelectionChanged += (_, change) => status.Content = $"Moved to {change.Option?.Name}";
pages.ItemSelected += (_, item) => Open(item.Option.Value); // string, no cast.
pages.Focus();
```

| Operation | Observable result |
| --- | --- |
| Up/`k`, Down/`j` | Moves one option. At an end it stays, or with `WrapSelection` jumps to the other end. |
| Shift+Up/Down | Moves `FastScrollStep` (5) options with the same end rule: overshooting jumps to the opposite end rather than wrapping modulo. |
| Enter, Linefeed (keypad Enter through aliases) | `ItemSelected` with the selected index and option. The selection does not change. |
| `SelectedIndex = n` | Clamps into range (0 when empty). `SelectionChanged` carries previous index, index and option when the index changes. |
| `Options = list` | Stores an owned read-only copy. A still-valid index is kept, otherwise it clamps. `SelectionChanged` is raised when the index or the selected option changes (`PreviousIndex == Index` for the latter); an equal option at the same index raises nothing. |
| No options | Index 0, `SelectedOption` null. Movement and `SelectCurrent` do nothing. |
| Resize and small heights | Each paint uses the native paint bounds. `max(1, height / linesPerItem)` options are visible, centred on the selection. A box shorter than one option shows the selected name and clips the rest. |

Keys reach the select only while it is the focused target, after host and select listeners. `PreventDefault`
on either suppresses navigation and activation; a host `StopPropagation` keeps the key from the select entirely.
Presses and repeats act; releases never do. `MoveUp`, `MoveDown` and `SelectCurrent` are the same operations
for applications and frontends. The background fills the border box (`FocusedBackgroundColor` while focused);
options record fitted native text into the same bounds, inside native inherited clip and opacity. Each row is a 1-cell margin,
an optional `▶ ` gutter, the name, then the description line and `ItemSpacing` blank lines. The scroll thumb
uses the last column; text on that row stops before the thumb. Upstream leaves the first track row free, and a
track shorter than three rows splits every row evenly. Text and fills with signed origins are clipped by native;
a wide glyph is drawn only if all its cells fit. Set `Font = CFonts.Tiny`
(or another bitmap face) to draw names in that face. The name uses the face's
height, followed by the optional one-row description and `ItemSpacing`.
Descriptions, gutter and thumb stay normal terminal text. Setting `Font = null`
restores ordinary text names without changing the selected option or input policy.

`KeyBindingMap<TAction>` is the shared keybinding-to-action utility for widgets. It takes explicit defaults,
overrides and aliases (`KeyBinding<TAction>(key, modifiers, action)`). Modifiers match exactly; lock keys are
ignored and uppercase letters arrive as the lower-case name plus Shift. An override replaces only the default
with the same chord. Aliases map a name to its canonical `KeyEventArgs.Key` and apply to both bindings and
incoming keys, with one lookup (no chains): `KeyAliases.Default` maps `return` and `kpenter` to `enter`, `esc`
to `escape`, and keypad keys to their main-keyboard names. Custom aliases merge over the defaults; map a name
to itself to disable one. Point a custom alias at a canonical name (`["s"] = "down"`), not at another alias.
`SelectRenderable.DefaultKeyBindings` lists the select's defaults and `KeyMap` the effective map.

Deliberate differences from upstream [OpenTUI 0.8.4 `Select.ts`](https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/core/src/renderables/Select.ts):

- Typed generic values instead of `value?: any`, and C# events with payload objects instead of emitter arguments.
- `SelectionChanged` reports effective changes: upstream also emits for a blocked move, and emits nothing when
  replacing options changes the selection. One clamping, notifying `SelectedIndex` replaces upstream's
  `setSelectedIndex` (ignores invalid indices, always emits) plus its silent clamping setter.
- Keys are named as the managed decoder names them (`enter`, not `return`). Upstream aliases only expand binding
  names; here they also canonicalize incoming keys, so keypad keys match main-keyboard bindings and a custom alias
  such as `["s"] = "down"` makes S navigate. Upstream's `{ enter: "return" }` example has no managed equivalent.
- Modifiers match exactly over Shift, Alt, Control, Super, Hyper and Meta. Upstream compares ctrl, shift, meta
  (its Alt) and super only. Kitty base-layout (`baseCode`) matching is unavailable because base-layout codes are
  not exposed.
- A box shorter than one option shows the clipped selected name; upstream draws nothing. The scroll thumb stays
  inside the box at every height, and movement on an empty list stays at 0 instead of reaching -1.
- The select is a leaf with a recorded body. Its own `Layout.Padding` participates in Yoga sizing,
  but the pinned ABI supplies border-box paint bounds without computed padding. To inset a widget's paint,
  place it inside a padded `BoxRenderable`; Yoga positions the actual child.
- No public `handleKeyPress`: focused dispatch calls the `OnKeyDown` default, and
  applications call `MoveUp`, `MoveDown` and `SelectCurrent` directly.

## Tab select

`TabSelectRenderable<TValue>` (#50) is a focusable horizontal strip. It reuses `SelectOption<TValue>`,
`SelectionChangedEventArgs<TValue>`, `ItemSelectedEventArgs<TValue>` and the list's shared index/replacement
policy, not a second focus or input system. `SelectedIndex` identifies the **active/highlighted** tab;
`ItemSelected` is a separate activation. The widget is a leaf and never creates, owns or switches content panels.

```csharp
TabSelectRenderable<string> tabs = new(host.Context, "tabs")
{
    Options = [new("Home", "Welcome", "home"), new("Settings", "Preferences", "settings")],
    TabWidth = 12,
    Layout = new() { Width = LayoutValue.Percent(100), FlexShrink = 0 }
};
TextRenderable content = new(host.Context) { Content = "Home" };
host.Root.Add(tabs);
host.Root.Add(content); // A sibling, not a child of the strip.
tabs.SelectionChanged += (_, change) => content.Content = change.Option?.Value ?? "No page";
tabs.ItemSelected += (_, item) => Open(item.Option.Value); // Application activation policy.
tabs.Focus();
```

| Operation | Observable result |
| --- | --- |
| Left/`[`, Right/`]` | Moves one tab, stopping at ends unless `WrapSelection` is true. Blocked moves and wrapping a single option do not notify. |
| Enter, Linefeed, keypad Enter | `ItemSelected` with an immutable index/option snapshot; does not change the active option. |
| `Options`, `SelectedIndex`, `SelectedOption` | Same owned-copy, clamping, empty (index 0/null), value-equality and effective-change rules as Select. Replacement notifies even when only the selected option changes. Set Options before SelectedIndex in initializers. |
| `SelectionChanged` | Runs synchronously after state storage and render invalidation, never implicitly activates. Reentrant callbacks retain their payload snapshots. Disposal stops later listeners. |
| `TabWidth` | Positive cell count, default 20. A tab reserves one cell on each side of its name. Invalid widths throw without mutation. |
| Width and resize | `max(1, paintWidth / TabWidth)` complete tab slots, centred on the active index and clamped to the options. When even one slot does not fit, the active tab uses the available width. A trailing partial slot is blank. No stored scroll state and no selection event on resize. |
| Narrow names/descriptions | Native fitted text chooses the ellipsis and cuts on whole glyphs using the render buffer's width method. Zero/negative text space draws nothing. Only the first physical line is used; tabs become single spaces. Native skips standalone zero-column clusters; attached accents and ZWJ emoji follow the active native width method. Rendering leaves the option strings intact. |
| `ShowScrollArrows` | Defaults true. Overlays `‹`/`›` at the first/last content cell only when options are hidden on that side. At width 1, the right arrow wins if both apply. Turning arrows off reclaims those cells, not another tab slot. |
| `ShowUnderline`, `ShowDescription` | Both default true. Intrinsic content height is 1 + underline + description rows (plus Yoga padding). Underline spans the active tab; description spans the strip. Flag changes remeasure the same Yoga leaf. Explicit height/min/max and flex constraints may clip rows; descriptions do not displace the underline. |
| Focus/style | Transparent background, white text, focused background `#1a1a1a`, focused text white, selected background `#334455`, selected text `#ffff00`, selected description `#cccccc`. Background and tabs draw into the border box, with native inherited clipping/opacity. Use a padded parent for an inset. |

`TabSelectAction` and `KeyBindingMap<TabSelectAction>` provide the same default/override/alias conventions
as the list, including exact modifiers, press/repeat-only defaults and host/widget `PreventDefault` interception.
Use `MoveLeft`, `MoveRight`, `SelectCurrent` or the public properties for programmatic operations.

Behavioral reference: upstream [OpenTUI 0.8.4 `TabSelect.ts`](https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/core/src/renderables/TabSelect.ts).
Deliberate managed differences: one shared typed option/event model instead of `any` and emitter arguments;
effective-change notifications and notifying replacements as for Select; first-line and single-space tab policy;
native intrinsic measurement that respects explicit application layout constraints instead of forcing height;
no public `handleKeyPress`, mouse navigation or automatic content ownership. Both widgets marshal programmatic
changes and synchronous events to the Context owner. Labels wholly outside the native recording clip cost no
text encoding; partially visible labels retain their full slot width and origin for native fitting. If a label
exceeds the native 65,536 UTF-8 byte limit, only its paint representation is shortened at a .NET extended
grapheme boundary. TabSelect reserves space for an ellipsis in that bounded prefix; Select clips without a
marker. Glyphs beyond the byte budget are not displayed even if earlier zero-width clusters leave room in the
slot. Options and events retain the entire original strings.

The `tab-select` sandbox demo ports upstream's F/U/P/S/W controls and keyboard strip, adding an
application-owned content panel updated on `SelectionChanged` and independent activation status.
`TabSelectRenderableTests` drive raw/normalized input, events, replacement, empty/single options, wrap,
resize, narrow widths, Unicode, clipping, opacity and content switching through `HostedRuntimeDriver`.

## Slider

`SliderRenderable` is a focusable leaf backed by the native `OT_SCENE_SLIDER` body.
The [native controls guide](../../native/CONTEXT-SLIDERS.md) describes the 0.8.4 observations and limits.

```csharp
SliderRenderable volume = new(host.Context, SliderOrientation.Horizontal, "volume")
{
    Min = -10, Max = 10, Step = .5, Value = 0,
    ViewportSize = 1, // Proportional thumb size, NOT the value step.
    Layout = new() { Width = 40, Height = 1 }
};
host.Root.Add(volume);
volume.ValueChanged += (_, change) => status.Content = $"{change.Value}: {change.Reason}";
volume.DragCompleted += (_, drag) => Save(drag.Value);
volume.Focus();
```

| Operation | Observable result |
| --- | --- |
| `Min`, `Max`, `SetRange(min, max)` | Defaults 0..100. Finite bounds, ordered with a finite span; invalid changes throw without mutation. `SetRange` changes both atomically. Equal bounds are supported. Range changes clamp/re-snap the current value with reason `Range`. Set the range before Value in an initializer. |
| `Step`, `Value` | Positive finite step, default 1. Value is finite, clamped and rounded to the nearest `Min + n * Step`, ties towards Max (one-ULP tolerance below half-step boundaries accounts for decimal division noise). Both endpoints remain assignable even when Max is off-grid. Step changes re-snap with reason `Step`. Floating-point arithmetic is used; steps finer than representable precision can be no-ops. |
| `Increase(largeStep: false)`, `Decrease(...)` | One step, or ten when requested, with programmatic reason. Decreasing from an off-grid Max visits the preceding grid point first. |
| Left/Up, Right/Down | Decrease/increase one step, **in either orientation**. Values increase left-to-right or top-to-bottom as upstream's pointer control does. Shift+arrows and PageUp/PageDown move ten steps; Home/End reach exact endpoints. Press/repeat only, exact modifiers, shared keypad aliases. |
| `KeyBindings`, `KeyAliasMap`, `KeyMap` | Owned immutable binding/alias copies with the same defaults/override/alias conventions as Select. Host/widget `PreventDefault` intercepts default input; Tab focus traversal remains application policy. |
| `ValueChanged` | Synchronous effective changes only, after state storage and render invalidation. Payload snapshots previous/current value and `Programmatic`, `Keyboard`, `Pointer`, `Range` or `Step` reason. No-op assignments, blocked keys, focus and layout do not notify. Reentrant edits retain original payloads; disposal stops later listeners. |
| Left-pointer press | Focuses then captures immediately, so even the first motion outside the track stays on the slider. Thumb presses preserve the half-cell grab offset. Track presses jump to a clamped stepped value; the first/last cell reaches Min/Max. Public pointer handlers can prevent the default. Other buttons and wheel do not change the slider. |
| Drag/release | Uses left-button drag reports and the current track/range/step, clamping outside bounds. Left (or unidentified X10) release applies its final position even without a motion report, then raises `DragCompleted` once, before PointerUp when capture generates DragEnd. Other button releases do not move the value, complete the gesture or release capture. A click without axis motion leaves the value unchanged; completion still reports it. Programmatic/key updates never complete a drag. |
| Cancellation | Hide, detach, making the slider unfocusable, disposal, and host suspension/stop cancel capture without completion. A focus callback that changes eligibility cannot resurrect the old press. Preventing release defaults can suppress completion, but shared capture-loss cleanup still forgets the gesture. |
| Layout/resize | Horizontal defaults to height 1; vertical defaults to width 1. `TrackBounds` and enclosing `ThumbBounds` are absolute cells. The body uses its full paint box; put padding on a parent to inset it. Zero-sized tracks draw nothing, a single cell supports half-cell movement, and a collapsed range fills the track. Resize changes geometry; active drag offsets clamp to the resized thumb. |
| `ViewportSize` / rendering | Positive finite size, default 10, controlling thumb proportion `viewport / (range + viewport)`; native paint uses at least one range unit and one half-cell. Thumb glyphs are `█`, `▌`/`▐` or `▀`/`▄`. Default background is `#252527`, foreground `#9a9ea3`; focused background matches and focused foreground is white. Native paint owns clipping and opacity, including reapplying the background under a blended thumb. |

Behavioral reference: [`Slider.ts` at the 0.8.4 pin](https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/core/src/renderables/Slider.ts).
Managed additions: validated ordered bounds and
positive step/viewport; explicit atomic range replacement; keyboard/focus styling, stepped values,
typed reasoned change and completion events; immediate capture/cleanup and
last-cell endpoint access. Upstream is continuous and mouse-only, has an `onChange` callback plus emitter,
does not distinguish drag completion, and requires a pointer coordinate beyond the last cell for direct Max.
`ViewportSize` is stored as a positive size rather than upstream's setter-only range clamp. It defaults
to 10 for the default range and does not automatically change with range updates. No reverse direction,
wheel default, text labels, automatic Tab traversal or continuous/zero step is provided.

The `slider` sandbox port contains thin/thick horizontal and vertical examples, including negative ranges,
with 1-4 focus and R reset. `SliderRenderableTests` drives production native buffers and the shared
`HostedRuntimeDriver` through rounding, endpoints, keys/interception, raw pointer input, outside drag,
completion/cancellation, range/step/viewport changes, resize, tiny tracks, focus, clipping and opacity.

## Scrollbar

```csharp
ScrollBarRenderable bar = new(host.Context, ScrollOrientation.Horizontal)
{
    Layout = new() { Width = 24, Height = 1 },
    ScrollSize = 100, ViewportSize = 20, ScrollPosition = 15,
    ShowArrows = true, ScrollStep = 3,
    TrackOptions = new() { ForegroundColor = Color.Rgb(130, 150, 200) }
};
host.Root.Add(bar);
```

The native slider track and arrows are private parts of the scrollbar. `HitTest`,
focus, pointer events and capture address the scrollbar. `TrackBounds` excludes the
arrow slots and `ThumbBounds` encloses the native half-cells. `TrackColor` and
`ThumbColor` remain aliases for the track appearance colors. Set `TrackOptions`,
`StartArrowOptions` or `EndArrowOptions` to `null` to reset that appearance.

- `ShowArrows` defaults to false. With arrows shown, a left press focuses the bar,
  captures, and changes position by one `ScrollStep` with reason `Arrow`. Holding
  repeats after 500 ms and every 200 ms on the host clock. Each repeat reads the
  latest step and position; clamping at an endpoint produces no event. `ArrowRepeatEnabled = false`
  keeps the immediate step and cancels any pending repeat. Turning repeat back on
  takes effect at the next press.
- The track pages by half the viewport on a press outside the thumb. On the thumb,
  dragging preserves the grab offset. Keyboard directional keys and `hjkl` retain
  the existing one-fifth viewport policy, with PageUp/PageDown and Home/End.
- `Auto` visibility follows overflow, `Always` reserves space, and `Hidden` does
  not. Assigning `Visible` overrides automatic visibility; `ResetVisibilityControl()`
  restores it. See the [native controls guide](../../native/CONTEXT-SLIDERS.md) for
  the ABI's geometry, capture and sizing limits.

## Scrollbox

`ScrollBoxRenderable` is a focusable box with native scrolling, clipping and bars.
Application children have the **scroll box itself as `Parent`**. `Wrapper`,
`Viewport`, `Content` and the two bars are typed facades over its native-owned
parts. They have no independent IDs, focus, scene hooks or lifetime. Use
`box.Add` or `box.Content.Add` for children (both address the same tree);
place fixed headers and footers alongside the scroll box in a layout container.

```csharp
ScrollBoxRenderable logBox = new(host.Context, "log")
{
    StickyScroll = true,
    StickyStart = StickyEdge.Bottom,
    Layout = new() { Width = LayoutValue.Percent(100), Height = 12 }
};
TextRenderable log = new(host.Context) { Layout = new() { FlexShrink = 0 } };
logBox.Add(log);
host.Root.Add(logBox);
logBox.Focus();
log.Content = "first line\nsecond line"; // Future appended lines follow only while the bottom is pinned.
logBox.ScrollChanged += (_, change) => Console.Error.WriteLine($"{change.Position}: {change.Reason}");
```

| Operation | Observable result |
| --- | --- |
| `ScrollTop`, `ScrollLeft`, `ScrollTo`, `ScrollBy` | Whole-cell offsets; native applies requests to the last prepared range immediately and reapplies them after layout. A positive request at or beyond the prior end can mean the new end; use `int.MaxValue` to request the end explicitly, or `AfterLayout` for a finite offset against the new range. |
| `ScrollHeight`, `ScrollWidth` | Native content extents from preparation. Bars expose the native range (`Maximum`), viewport size excluding viewport padding, and absolute track, thumb and arrow bounds. |
| Layout and part options | `ScrollY` defaults to true, `ScrollX` to false. A disabled axis caps content size at the viewport and hides its bar. Configure flow/gaps and padding through `Content.Layout`; the root's `Layout.Padding` is forwarded to content as a fallback. `Viewport.Options` sets whole-cell viewport padding and its fill. `Wrapper.BackgroundColor` and `Content.BackgroundColor` set native fills. |
| Bar options | `Auto` shows when the current viewport overflows. `Always` shows even when it fits, `Hidden` reserves no gutter. `Options` includes overlay/inset, thickness, gap, arrows and colors. `StartArrowOptions` and `EndArrowOptions` independently replace one glyph and its colors. An owned bar's range and thumb sizing are read-only; standalone `ScrollBarRenderable` is still independently configurable. |
| Wheel and keys | The innermost scroller that can move claims a wheel report, including fractional reports. Ancestor listeners still receive it; only a later report at the edge falls back. Shift swaps axes. Unmodified directional keys and `hjkl` move one fifth of the viewport (at least one cell), PageUp/Down half, and Home/End to the edge. The focused scroll box tries its ancestors at a boundary. |
| Bar interaction | A track press pages half a viewport. A thumb drag retains the grab offset. Arrow press uses `ScrollStep` and repeats after 500 ms, then every 200 ms on the host clock if enabled. Native bar hits and shared focus/capture identify the box. |
| `ScrollChanged`, bar `PositionChanged` | Only movement notifies. A two-axis move raises one box event with `HorizontalReason` and `VerticalReason`, then separate bar events. `Reason` is `Layout` when the two axis reasons differ. A reentrant move supersedes older notification on the affected axis only. Immediate commands carry their C# input reason; native preparation infers `Sticky` only for the active following axis, otherwise `Layout`. |
| `StickyScroll`, `StickyStart` | Choose one enabled Top/Bottom/Left/Right edge. Null disables following. Native follows while stuck (a range of at most one cell counts as stuck when evaluated). Manual movement away pauses following; an explicit move back re-engages it. Changing the follow edge reevaluates the current position. |
| `ScrollChildIntoView(id or node, align, inset)` | Reveals a descendant with nearest, start or end alignment and a cell inset, without changing focus. The latest request is retried from native geometry after visible layout even if it could not move immediately; an accepted explicit scroll supersedes the retry. |
| `Anchor(node)` / `AfterLayout(callback)` | An anchor preserves the descendant's viewport position across solves. Invoke the returned action to release it. A replacement anchor, taking the target out of the subtree, or a programmatic request that reaches the native end also releases it. `AfterLayout` runs once on the owner after a visible native layout, before paint. Registration during native preparation waits for a later frame. |
| `ViewportCulling` | Defaults to true. Culling bounds native preparation and updates; native clipping still applies when culling is disabled. Ordinary boxes can bind an explicit `SetCullingViewport` separately. |

`LinearScrollAcceleration(1)` is the default. Use `LinearScrollAcceleration(0.5)`
for two ticks per cell, or opt into `MacOSScrollAcceleration` with a `TimeProvider`
for monotonic burst acceleration. Direction reversal, other scrolling inputs,
boundary handoff and input suspension discard fractional wheel state.

The `scrollbox` and `sticky-streaming-log` examples run on the same native scene.
See [the native scroll box guide](../../native/CONTEXT-SCROLLBOX.md) for pinned
behavior, lifecycle details and verification.

## Text selection

`RenderContext.Selection` owns one selection. `CliRenderer` delegates its selection
methods and event to this same coordinator. On the hosted UI dispatcher:

```csharp
host.Selection += (_, change) => UpdateStatus(change.SelectedText);
// Starting at the presented hit for firstParagraph, in screen cells:
if (host.StartSelection(firstParagraph, startCell))
    host.UpdateSelection(focusCell, finishDragging: true);
string selected = host.GetSelection()?.SelectedText ?? "";
host.ClearSelection();
```

- Native read-only text and editors are selectable by default. Left drag selects;
  double-click selects a native word, triple-click a logical line. A single
  stationary cell press copies nothing. A nonselectable left press clears.
- Read-only scopes follow current structural tree preorder between the two
  endpoints. Copy joins nonempty contributions by LF, without inserting soft
  wrap separators. Editors own separate, exclusive ranges and their native caret
  follows the gesture. Frame callbacks extend drags along native scroll edges.
- `context.Selection.Set` takes half-open display-column offsets, including one
  position per logical newline. Bound text and editors support document offsets
  directly. Owned Text's coordinate-only API can express only certain offset
  ranges; use a gesture for other ranges. `GetSelection` reports directed local
  cells in `Gesture` and the native half-open offsets in `Ranges` when available.
- Custom widgets opt in via `Selectable` and implement `ShouldStartSelection`,
  `OnSelectionChanged`, `HasSelection` and `GetSelectedText`. The `text-selection`
  sandbox demonstrates this with a custom badge.

See [scene selection](../../native/CONTEXT-SELECTION.md) for occupancy, scope,
copy order, native ABI constraints and callback rules.

## Edit buffer

`EditBufferRenderable` is a native editor leaf, owning one checked `EditBuffer` and one bound `EditorView`.
Native owns measurement, viewport size, drawing, scrolling and caret placement. The base does not handle
keyboard editing; `TextareaRenderable` and `InputRenderable` own their keymaps, and Input owns its
grapheme limit and value/commit policy. See [#98](../../native/CONTEXT-EDITORS.md) for pin details.

```csharp
EditBufferRenderable editor = new(host.Context, "editor")
{
    Text = "Wide clusters such as 界 and wrapped words stay in one edit buffer.",
    WrapMode = WrapMode.Word,          // None, Character or Word. Word is the default.
    ScrollMargin = 0.2f,               // Fraction of the viewport kept clear around the caret. Native clamps to 0–0.5.
    CursorStyle = new(EditorCursorShape.Line), CursorColor = Color.White,
    Layout = new() { Width = LayoutValue.Percent(100), Height = 8 }
};
host.Root.Add(editor);
editor.Changed += (_, change) => { /* Content or Cursor, after the completed edit. */ };
editor.Focus();
editor.InsertText("more");             // Public editing. A focused descendant calls these; there is no key default here.
```

| Operation | Observable result |
| --- | --- |
| Layout | Native uses the border box for viewport size and paint origin. Use a padded parent to inset the body. |
| `Text`, `ReplaceText`, `InsertText`, `NewLine`, `Backspace`, `Delete` | Edit the native document; `Text` resets history, while `ReplaceText` preserves an undo point. Insertion/deletion acts on the native selection. |
| `MoveLeft`, `MoveRight` | One grapheme. `界` is one step and two columns. |
| `MoveUp`, `MoveDown`, `MoveToLineStart`, `MoveToLineEnd` | One wrapped visual line, or an edge of the current wrapped line. The viewport scrolls to keep the caret inside `ScrollMargin`. |
| `LogicalCursor`, `CursorOffset`, `LineCount`, `GotoLine`, `GetTextRangeByCoords` | Zero-based logical rows, display columns and flattened offsets. None needs view layout. |
| `VisualCursor` | Viewport-relative visual row and column (row 0 is the first visible line), plus the logical position and offset. Reading it also scrolls the caret into view. |
| `Changed` | Post-native signal on the owner, coalesced per widget operation (content wins); no lifecycle drain. Direct `Buffer` edits notify too. `Buffer.Changed` supplies the raw resource order. |
| `ShowCursor`, `CursorStyle`, `CursorColor` | Checked native editor options. Blur and hide release native cursor ownership. Plain overflow clips cells and hits; a caret can remain visible when its editor stays in the paint list ([#156](https://github.com/moutansos/opentui-dotnet/issues/156)). |
| `SyntaxStyle`, highlights, `TabIndicator`, `TabIndicatorColor`, `SelectionOccupancy` | Checked text/edit resource options. `ScrollY` observes the native viewport. `ScrollSpeed` adjusts wheel sensitivity. |
| Disposal | Unbinds via node retirement, then releases the owned editor document and dependent view. |

`Buffer` and `View` expose the same native editor for operations this layer does not wrap. The viewport size is
owned by layout: set `WrapMode` and `ScrollMargin` on the renderable. A definite width measures as that width, so a
percent-sized editor wraps instead of stretching to its longest line. `EditorView.Measure(0, …)` still reports the
intrinsic unwrapped width.

Offsets are native display columns in the buffer's flattened text, never UTF-16 indexes or UTF-8 byte counts.
`EditBuffer.TryOffsetToPosition` returns false past the buffer; `PositionToOffset` returns 0 for a position that is
not in it. `EditorView.Selection` is the half-open display-column range, or null when there is none.

Textarea's `StyledPlaceholder` accepts immutable chunks; plain `Placeholder` continues to use
`PlaceholderColor`. Both use the same native editor view and share its wrap mode. `Traits.Suspend`
disables default key actions without blocking explicit edits or paste. Textarea adds Meta+Backspace
and Linefeed; legacy Alt bindings stay for terminals reporting Alt instead of Kitty Meta. Keyboard
selection is local to the editor; pointer-to-caret and cross-widget selection remain #102 work.

## Single-line input

`InputRenderable` (#47) specializes `TextareaRenderable`: the same native edit buffer/view, editing actions,
selection, undo/redo, key map and focus pipeline, with one-row layout, no wrapping and no inserted newlines.
Behavioral reference: [`Input.ts` at the 0.8.4 pin](https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/core/src/renderables/Input.ts).

```csharp
InputRenderable name = new(host.Context, "name", new()
{
    Value = "Ada 👩‍💻", Placeholder = "Your name", MinLength = 2, MaxLength = 50,
    FocusedBackgroundColor = Color.Rgb(35, 55, 75)
}) { Layout = new() { Width = 40 } };
host.Root.Add(name);
name.InputChanged += (_, edit) => status.Content = $"Editing: {edit.Value}";
name.ValueCommitted += (_, commit) => SaveDraft(commit.Value);
name.EnterPressed += (_, enter) => ValidateAndSubmit(enter.Value); // Application policy, not widget validation.
name.Focus();
```

| Operation | Observable result |
| --- | --- |
| Construction | Empty value/placeholder, `MinLength = 0`, `MaxLength = 1000`. Initial value is normalized/truncated, with the caret at the native line end; no typed input event. |
| `Value` / inherited `Text` assignment | Normalize, truncate at a whole grapheme, replace the document, clear selection/undo history and move the caret to its native line end. One synchronous `InputChanged` for an effective replacement. Assigning the same normalized value does nothing, including to selection/caret/history. `InitialValue` assignment is ignored; use `Value`. |
| Typing / `InsertText` / paste | Remove CR, LF, VT, FF, NEL and Unicode line/paragraph separators (no spaces inserted). Paste also strips ANSI CSI/OSC/control-string sequences. Normalized-empty or rejected text leaves the selection intact. Paste is one insertion, never synthetic keys. |
| Selection replacement | Limit the complete native result, not the pre-deletion length or lossy display-column range text. A full input can replace a selection or accept a combining/ZWJ continuation that extends an existing grapheme. Only a whole-grapheme prefix of inserted text is accepted. Bounded trials in the same native editor are undone before callbacks if oversized, preserving unselected zero-column suffixes and valid undo history. A rejected nonempty operation replaces the native redo branch; widget `Redo()` stops at that operation's history boundary, exposing neither trial insertions nor temporary selection deletions. Earlier valid edits can still be undone/redone. Normalized-empty input does not touch history. |
| Length units | **.NET `StringInfo` extended grapheme clusters**, not UTF-16 units, Unicode scalars, UTF-8 bytes, or terminal cells. `e\u0301`, `👩‍💻`, `🇨🇦`, `👍🏽` each count as one. Boundaries follow the installed .NET Unicode data, which need not match native display segmentation. Caret/selection offsets still use native display columns. |
| `MinLength`, `MaxLength` | Inclusive, nonnegative, with `MinLength <= MaxLength`; invalid updates throw without mutation. Zero maximum permits only empty text. Minimum blocks Submit only, not deletion/replacement or blur commit. Reducing maximum truncates the existing value if necessary and clears undo/redo history even if the current value fits, preventing history from restoring an oversized value. |
| Segmentation-changing edits | Native may split a ZWJ sequence across insertions and allow a caret/delete inside one .NET grapheme. Every completed widget edit, including deletion/undo/redo, is normalized and truncated before observers run. If repairing such a native intermediate is necessary, selection/history are cleared and the caret is clamped to the repaired line. This exceptional repair may discard a suffix rather than expose an oversized value. |
| Enter / Linefeed / keypad Enter / `Submit()` | Below minimum returns false with no commit or activation. Otherwise a changed value emits `ValueCommitted`, then every activation emits `EnterPressed`, then inherited `Submitted`. Enter does not insert a newline. |
| Focus / blur | Focus records the current value as the session's baseline. Switching fields, explicit blur, hiding or detaching commits a changed value before `LostFocus`, even below minimum. No duplicate commit after Enter. Disposal and becoming unfocusable do not commit. Calling Blur while unfocused does nothing. |
| Events | `InputChanged`, `ValueCommitted`, `EnterPressed` carry immutable value snapshots and run synchronously on the UI thread. Effective delete/undo/redo edits notify; caret movement and no-ops do not. Reentrant handlers may edit again; each payload keeps its original value. `InputChanged` runs after caret/selection/constraint updates and before inherited `Changed`, including when hidden/detached. Disposal stops later handlers/activation. Inherited `Changed` is still the coalesced, drained native signal and may classify caret-only movement as content. |
| Layout / styling | Height/min/max height fixed to one; vertical padding and flex grow/shrink disabled. Width, positioning and margins remain configurable; use a padded parent to inset painting. Wrapping stays None even through base references. Plain placeholder and opacity are native; focus colors follow context transitions. |

`KeyBindings` and `KeyAliasMap` use `TextareaAction` and retain input Enter defaults when replaced. An application
can override Enter or bind Submit elsewhere; a binding to Newline is a no-op. `NewLine()` also does nothing through
an editor base reference. Widget/host `PreventDefault` suppresses default editing, paste and activation. Tab traversal
is deliberately application-owned. See `Bbt.OpenTui.Sandbox/Demos/InputDemo.cs` for a port of upstream's multi-field
form with Tab/Shift+Tab focus switching, application validation, typed edit/commit/activation and programmatic reset.
It omits upstream's password-labelled field: masked/secret input is **not** supported.

Deliberate upstream differences: grapheme-safe limits instead of JavaScript UTF-16 substring truncation; effective
change notifications instead of input events for no-op deletes; selection-aware limits; consistent normalization
before truncation; all Unicode line separators removed; validated limit setters; reducing maximum clears history;
post-edit repair for native/.NET segmentation differences; and the context-wide hide/detach commit policy.
Length calculation checks the complete native insertion result so zero-column format characters are not silently
omitted or reconstructed at guessed boundaries. Rejected paste candidate checks are bounded by available grapheme
capacity plus the two splice boundaries, not the configured maximum. The low-level `Buffer`/`View` escape hatches bypass widget constraints
and synchronous typed input notifications: use widget operations for constrained input. They expose the same native
editor, not a second engine. Custom validation and secret masking remain application policy.

`InputRenderableTests` covers raw and normalized input through `HostedRuntimeDriver`, multi-field focus/application
validation, placeholder/focus frames, resize/horizontal scrolling, programmatic replacement, event order/no-ops,
native range/history wrappers and Unicode boundaries. It also checks shared textarea multiline editing/selection/paste/
undo/redo/submit behavior. `python3 native/FrameVerifier/verify.py` also checks the
production wrappers and headless Input demo in JIT, trimmed and NativeAOT modes.

## Upstream parity

This table describes the managed subset of the pinned **0.8.4** release. The
[export inventory](../../native/api-coverage.md) counts binary symbols and the
[ADR004 scope tables](../../plans/004-native-scene-architecture.md#7-exhaustive-upstream-group-scope)
also include future work. Neither inventory implies managed support for every export.

| Upstream area | 0.2 managed coverage | Limits / follow-up |
| --- | --- | --- |
| Context, Session, renderer, run loop | Context-owned checked resources; memory, terminal and low-level writer/stream output; delivery fences, start/stop, pause and terminal suspend/resume; pacing and live leases; [split footer](../Runtime/README.md#split-footer-and-external-output) and [terminal controls](../Runtime/README.md#terminal-controls) | One host per Session at a time. Other renderer services are [H](https://github.com/moutansos/opentui-dotnet/issues/77) follow-ups. |
| Scene lifecycle, layout and hit testing | Native Yoga and paint geometry; staged typed size/flex/edges/gap/overflow; stable identity and tree ordering; native clip, z/opacity, hooks and presented hits | No hosted `LayoutNode`, CSS strings, logical edge/RTL style facade, baseline callback or hosted `Display.Contents`. |
| Standalone Yoga | Isolated `LayoutTree` config/nodes, styled roots, measurement/dirtied callbacks, fractional borders and computed margin/padding/border | Native Yoga status and depth limits apply. No public pointers, hosted attachment or scene-node mapping. |
| Box and custom bodies, buffers | Native borders, focus color, titles and custom runes; scoped recording, offscreen composition, framebuffer renderable, checked cells/glyphs/text/pixel/grid and matrix drawing | Recording has no framebuffer reads or root slot; offscreen resources and leases are checked and Context-local. |
| Text, styled content, syntax | Owned and bound native text leaves, inline flow, wrapping/alignment/truncation, tab indicators, copied line info, links, syntax tables and highlights | No scene child per inline span. For visual padding wrap a native text leaf in a padded Box. Rich parsers, themes and extmarks are [I](https://github.com/moutansos/opentui-dotnet/issues/78) work. |
| Editor, Textarea, Input | Native editor view/caret/wrapping, history and local selection; typed editing keys, single-line normalization, grapheme limits and commit/submit events | Tab traversal and validation are application policy. Caret overflow limit [#156](https://github.com/moutansos/opentui-dotnet/issues/156) applies at this pin. |
| Focus, keyboard/paste, mouse and selection | Owner-thread typed events; managed parser by default, opt-in checked native and shadow paths; presented target routing, capture, coordinated text/editor ranges | Independent propagation/default cancellation and snapshot-at-entry; legacy terminals have no reliable key release. See [runtime](../Runtime/README.md). |
| ScrollBox, bars, sliders | Native viewport, content, geometry, bars, arrows, culling and edge follow; managed wheel/key/drag policy, anchor/into-view controls, native proportional half-cells | ScrollBox part facades are configuration/observations, not separate tree identities. See [scroll limits](../../native/CONTEXT-SCROLLBOX.md#native-scrolling-policy-and-limits). |
| Select, TabSelect | Native recorded rendering and width-aware label fit; optional bitmap names on Select; typed options/bindings, focus, windowing, navigation and activation | Panels are application-owned. No `baseCode` alias matching. |
| Code | Native text view, async syntax highlighting, concealment and hooks | [Explicit parser, owner dispatch and rendered-document line info](#syntax-highlighted-code). |
| LineNumber | Native flex gutter for text, code and editors with wrapped row decoration | [Typed options, accepted layout and native row observations](#line-number-gutter). |
| Diff | Implemented | [Unified and split diffs](#unified-and-split-diffs). |
| TextTable | Native measured styled cells, wrapping, fitted columns, grid borders and copy | [Styled text tables](#styled-text-tables). |
| Markdown | Native text, structured boxes, code and tables with retained streamed block identities | [Streaming Markdown](#streaming-markdown). |
| ASCII fonts | Seven bundled single/multi-color faces, owned-buffer draws and selectable bitmap banners | [Single-run text and source copy](#bitmap-fonts). |
| Images | Native image source, fit, crop, Kitty, Sixel and block fallback | [Image resources, widget and transport](../../native/CONTEXT-IMAGES.md). |
| Video | Local H.264/AAC playback, fit, crop, seek and UI-thread playback events | [Video controls, clock and lifetime](../../native/CONTEXT-VIDEO.md). |
| Audio | Loaded sounds, native mixing and managed ICY demuxing | [Checked audio limits](../../native/CONTEXT-AUDIO.md); stream playback and capture remain in [#123](https://github.com/moutansos/opentui-dotnet/issues/123). |
| Embedded terminal | Native VT cells and scrollback, selection, checked input encoders and owner-thread data/resize/compose events | [App-owned PTY and pinned ABI limits](../../native/CONTEXT-EMBEDDED-TERMINAL.md). |
| Core plugin slots | Scene-scoped typed registry, ordered modes, retained mounts, lifecycle and failure placeholders | [Managed ownership and application-defined slots](#plugin-slots). Assembly loading is application policy. |
| [`@opentui/qrcode`](https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/qrcode/src/index.ts), [QR component](https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/web/src/content/docs/components/qr-code.mdx), [encoder reference](https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/web/src/content/docs/reference/qr-encoder.mdx) | [Optional QR Code package](../../Bbt.OpenTui.QrCode/README.md): Model 2 matrices, mixed modes, pinned Shift-JIS, SVG/terminal and an intrinsically measured native-scene half-block leaf | Printable ASCII fallback; no JSX adapters or decoder. [Pinned source and fixture provenance](../../Bbt.OpenTui.QrCode/NOTICE.md). |
| Core testing, timeline, keymap and SSH | [Testing package](../../Bbt.OpenTui.Testing/README.md), [shared clock and timelines](../Runtime/README.md#shared-animation-clock), and widget key overrides | Companion ports are tracked in [H](https://github.com/moutansos/opentui-dotnet/issues/77) and [K](https://github.com/moutansos/opentui-dotnet/issues/80). |
| Platform and JS-specific exports | linux-x64/glibc, C# imperative API | Other RIDs are [L](https://github.com/moutansos/opentui-dotnet/issues/81) work. React/Solid, JS module loading and reconciliation are excluded; 3D decision is [#131](https://github.com/moutansos/opentui-dotnet/issues/131). |

Defaults follow upstream where exposed: column direction, no wrap for flex containers,
stretch items, start justification/content alignment, relative positioning, visible overflow,
zero grow, shrink zero for explicit point width/height and one otherwise, visibility true,
opacity one, and z-index zero. Boxes default to no border, single style, white border,
transparent background, fill enabled, left-aligned titles. Setting border style/color enables
all sides when no border is present; set `Border` last to choose a subset. Text defaults to
empty content, white foreground, transparent background, no attributes, and word wrapping.

## Verification

`RenderableTests`, `LifecycleTests` and `LayoutMutationTests` exercise production native layout/drawing,
mutation atomicity, ownership, callback GC/error paths, resize, Unicode, paint order,
clipping/opacity and borrowed frame lifetime. `SelectRenderableTests` drive the select through the
headless host with raw terminal bytes: navigation, selection versus activation, default interception,
option replacement, scrolling at small heights, resize and a port of upstream's select-demo key flow.
`KeyBindingTests` cover overrides, modifiers and aliases. `EditBufferRenderableTests` and the editor cases in
`TextTests` drive the native editor through layout, resize, focus, wrapping, scrolling and disposal. Run:

```sh
dotnet script build.csx -- --test
dotnet run --project Bbt.OpenTui.Sandbox -- --demo persistent-renderable-tree --frames 5
dotnet run --project Bbt.OpenTui.Sandbox -- --demo select-menu --interactive
dotnet run --project Bbt.OpenTui.Sandbox -- --demo tab-select --interactive
```

Standalone `LayoutTree` uses the reviewed [Yoga bridge](../../native/GENERATED-ABI.md#pointer-callback-and-standalone-review),
including a config-local result protocol and owner-thread release. `LayoutTreeOptions`
sets web defaults, point scale, errata and rounding origin before creating the root;
zero point scale preserves fractional geometry. Read-only Yoga queries are permitted
from measure/dirtied callbacks; mutation, nested solves and disposal are rejected.
A failed managed measure invalidates its fallback measurement for retry. Hosted
measurement instead uses the checked scene ABI. `TextBufferView.Measure(0, 0)` queries
the pin's intrinsic-width mode without allocating an artificial viewport.
