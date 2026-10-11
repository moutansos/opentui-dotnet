# Foundational renderables

Behavioral reference: upstream OpenTUI [`ac753b48`](https://github.com/sst/opentui/tree/ac753b48d386707a931dcf881d0741905b64b4f9).
Native ABI: the unchanged `native/opentui.lock.json` pin, OpenTUI 0.5.11 at
`6b9863ea7c5fae22bfebb23c242ddcc4c2b0aa0e`. This is a functional subset, not full upstream class parity.

The [imperative API decision](../../plans/003-imperative-api-contract.md) specifies
how this tree composes with `CliRenderer`, its ownership/lifetime contract, and
proposed input/focus APIs against the later fixed behavioral reference for #35.
The APIs below describe the implemented foundational subset.

## Example

```csharp
using Bbt.OpenTui;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

using var renderer = new Renderer(60, 16); // Or Renderer.CreateTerminal(60, 16).
using var context = new RenderContext();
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
context.Render(renderer, Color.Black);

text.Content = "Updated without individual repaint calls.";
panel.Layout = panel.Layout with { Width = LayoutValue.Percent(75) };
renderer.Resize(80, 24);
context.Render(renderer, Color.Black);
Console.WriteLine(renderer.CaptureFrame().ToPlainText(trimTrailingSpaces: true));
```

## Tree and ownership contracts

- A `RenderContext` owns one `LayoutTree`, its `Root`, and **all** renderables constructed
  with that context, including detached nodes. It does not own the renderer.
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
  children to text throw before tree mutation. The root cannot be reparented.
- All managed tree operations are single-application-thread APIs. Native calls are serialized.
  Measurement callbacks cannot mutate or recursively calculate layout. Their exceptions are
  rethrown after returning from native Yoga; a failed measurement remains dirty for retry.

## Layout, drawing, and invalidation

`LayoutOptions` is an immutable, complete style: use `with` to change one property. Assigning
a new default style resets previous values. Width/height/basis accept `LayoutValue.Points`,
`Percent`, `Auto`, and `Undefined`; numbers implicitly become points. Min/max dimensions,
padding, and gaps reject auto. Margins and insets allow negative values. `LayoutEdges`
specifies physical left/top/right/bottom, or `new(value)` sets all four.

Yoga is the sole layout authority. Its native points become rounded terminal-cell `Bounds`
(`X`, `Y`, `Width`, `Height`), available after painting. They are absolute frame coordinates,
not UTF-16 indices or percentages. The context root's width/height are set from the supplied
buffer every frame; put constrained or positioned layouts beneath that root. Box borders
reserve one cell per enabled side, in addition to padding. Text uses native computed padding
and native measurement, then updates its native viewport to the resulting content bounds.

`Visible = false` removes the subtree from layout and painting. Stable ascending `ZIndex`
controls painting without rearranging Yoga children. `Opacity` is clamped to 0–1 (nonfinite
values throw) and multiplies through descendants. `Overflow.Hidden` clips the node and its
descendants to its border box; zero-size hidden nodes paint nothing. Text always clips to
its content viewport. Clip and opacity stacks restore in `finally`, including when hooks fail.

`BeforeRender` and `AfterRender` are drawing events surrounding the node's own drawing,
before its children. Their buffer is frame-scoped: do not retain/dispose it, commit or resize
its renderer, or leave custom drawing stacks unbalanced. Tree/style mutations and recursive
context rendering during a hook throw; call `RequestRender` to retain invalidation for the
next frame instead. `RenderSelf` is the corresponding subclass drawing hook.

Content/style/tree mutations set context-wide `IsDirty` (also exposed on renderables).
`Paint(buffer)` runs the frame phases below without clearing or committing. `Render(renderer, ... )`
clears, paints, and commits, obtaining a fresh borrowed buffer each time. Both always perform
a synchronous pass, including when clean, so external buffer/renderer resizing is reflected
on the next call. Successful painting clears invalidation unless a hook requested another
pass; failures and skipped commits leave it dirty. When hosted by `CliRenderer`,
invalidation automatically schedules paced frames and skipped-commit retries.
`node.RequestLive()` and `node.AddFrameCallback(Action<TimeSpan>)` return independent
disposable leases, active while attached and effectively visible. Frame callbacks
run before layout and may mutate properties. Hidden/detached subtrees suspend their
leases, showing/reattaching restores them, and disposal releases them permanently.
See the [runtime scheduling contract](../Runtime/README.md#demand-driven-frames-and-animation).

## Lifecycle and geometry phases

Every `Paint`/`Render` pass uses one order: pre-layout lifecycle passes, Yoga calculation,
geometry synchronization, then paint. There is no second layout engine.

| Phase | What runs | What may change |
| --- | --- | --- |
| Update | `OnLifecyclePass` for nodes registered with `RegisterLifecycle`, in registration order, while attached and effectively visible | Content that measurement reads. A disposed, detached, hidden or unregistered node is skipped, including one removed earlier in the same pass. |
| Layout | One Yoga calculation from the root at the buffer size | Computed layout only. Measurement callbacks still cannot mutate the tree. |
| Geometry | `Bounds` is refreshed top-down. A changed border box calls `OnGeometryChanged`, then `GeometryChanged` | Layout-dependent native viewports. `TextRenderable` sets its content viewport here, so `RenderSelf` only draws. One `RequestRender` during this phase schedules a second update/layout/geometry pass; a request during that follow-up stays dirty for the next frame. |
| Paint | Existing `BeforeRender`, `RenderSelf`, `AfterRender` and children | Drawing only. Tree, style and layout mutation still throws. `RequestRender` retains another frame. |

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

## Upstream parity

| Area | Implemented | Deliberate differences / deferred |
| --- | --- | --- |
| `BaseRenderable` | Stable ID/number, parent/ordered children, direct and descendant lookup, invalidation | Immutable IDs; duplicate IDs return first match; no EventEmitter |
| Tree lifecycle | Add/insert/remove/reparent, typed attach/detach/show/hide/dispose notifications, pre-layout passes, geometry synchronization, one bounded follow-up, one registration cleanup path, paint-order hit regions clipped by ancestor overflow | Invalid operations throw rather than warn; context owns detached nodes; no separate nonrecursive destroy |
| `Renderable` | Visibility, z-index, opacity, computed bounds, before/after drawing hooks | Context-wide dirty state; drawing hooks cannot mutate tree/style; explicit synchronous rendering |
| Dimensions | Points, percent, auto, min/max, flex basis | Min/max auto rejected; no intrinsic keyword dimensions or CSS strings |
| Flex layout | Four directions, grow/shrink, wrapping/reverse wrapping, item/self/content alignment, justification | No baseline callback; invalid alignment/property combinations throw |
| Edges/layout | Relative/absolute positions, physical insets, padding, margins, all/row/column gaps | No logical start/end edges, RTL, aspect ratio, or configurable box sizing |
| Overflow | Visible and hidden clipping, including descendants and zero-size bounds | `scroll` omitted until scrolling/input behavior is implemented; hidden clips self as well as children |
| `BoxRenderable` | Transparent default background, optional fill, single/double/rounded/heavy borders, individual sides, border/title colors, top/bottom titles and alignment | No custom border character arrays or focus-dependent border color |
| `TextRenderable` | Mutable plain text, foreground/background/attributes, none/character/word wrapping, native intrinsic/constrained measurement, viewport resizing, wide/grapheme text | Leaf only; no styled text chunks, text-node composition, truncation, tab indicators, or renderable selection |
| Renderer/context | One authoritative Yoga tree, native text/buffer reuse, headless/terminal synchronous frames; hosted demand scheduling/live leases and terminal-size discovery | Low-level context remains synchronous; hosted callbacks use C# leases and `TimeSpan` |
| Focus | One context target, `Focusable`/`Focused`/`HasFocusedDescendant`, explicit `Focus`/`Blur`, queued revalidation, keyboard/paste routing to the snapshotted target | No automatic Tab traversal. Pointer hit testing, bubbling and drag capture are in the runtime guide; editing defaults belong to the input widgets |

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
clipping/opacity and borrowed frame lifetime. Run:

```sh
dotnet script build.csx -- --test
dotnet run --project Bbt.OpenTui.Sandbox -- --demo persistent-renderable-tree --frames 5
```

Native additions were checked against `packages/native/src/yoga.zig` and
`text-buffer-view.zig` at the ABI pin. The shared measurement callback uses the exported
`yogaSetMeasureCallback` / `yogaStoreMeasureResult` protocol (cdecl with `uint` modes),
not the unexported native-measure helper. Routing uses weak references, is serialized with
native calls, and is removed when nodes are freed. `TextBufferView.Measure(0, 0)` now exposes
the pin's intrinsic-width mode without allocating a pretend large viewport.
