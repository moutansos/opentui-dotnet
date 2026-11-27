# Foundational renderables

> **Native 0.8 integration:** see [Session-backed scene nodes (#89)](../../native/CONTEXT-SCENE-NODES.md)
> for the production root/box/text setup, checked layout observations, staging,
> and intentional differences. This guide otherwise describes the legacy
> imperative contract, not the current status of hosted/widget migration.

Behavioral reference: upstream OpenTUI [`ac753b48`](https://github.com/sst/opentui/tree/ac753b48d386707a931dcf881d0741905b64b4f9).
Historical native ABI for those legacy sections: OpenTUI 0.5.11 at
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
  layout children to text throw before tree mutation. Inline `TextNode` children use the separate
  content API below, not Yoga children. The root cannot be reparented.
- All managed tree operations are single-application-thread APIs. Native calls are serialized.
  Measurement callbacks cannot mutate or recursively calculate layout. Their exceptions are
  rethrown after returning from native Yoga; a failed measurement remains dirty for retry.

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

On the native 0.8 branch, `BoxRenderable` paints its body in the scene. Set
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

See [the #91 integration contract](../../native/CONTEXT-PAINT-HOOKS.md) for bounds,
failure handling and pinned native/managed differences. Full integration remains gated by #104.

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

### Text coordinates and native ownership

| Unit | Conversion / contract |
| --- | --- |
| C# string | Zero-based UTF-16 code-unit index. `TextCoordinates.Utf16ToUtf8` / `Utf8ToUtf16` reject split scalars and malformed UTF-16/UTF-8. |
| UTF-8 | Byte offset, **not** terminal width. `TextBuffer.ByteSize` includes normalized LF separators. |
| .NET grapheme | `GraphemeToUtf16` / `Utf16ToGrapheme` use `StringInfo` text elements and reject interior indices. The runtime's Unicode segmentation is not assumed to match the native pin. |
| Native range/selection offset | Display columns with one offset per LF. `GetTextRange` returns whole intersecting native clusters. Coordinate helpers use .NET text-element boundaries, but obtain **every width from native prefix measurement**, never .NET width estimates. `Utf16ToDisplayOffset` rejects an interior .NET grapheme; zero-width boundaries share an offset. `DisplayOffsetToUtf16` is right-biased: rounds through a wide/tab cluster and past all zero-width elements at that position, including an all-zero-width document's end. They are not inverses at ambiguous positions. Runtime/native Unicode segmentation may differ; for exact native selection boundaries use native ranges/line information directly. Indices refer to normalized `Text`, not pre-normalization input. |
| Native highlight offset | Display columns **excluding LF**. `DisplayLength` excludes LF; subtract the preceding logical-line count from a range offset when constructing a global highlight. |
| Visual position | Cell row/column after native wrapping; copied line information maps back to source logical lines and document offsets. It is not a string index. |

On the 0.8.4 integration branch, low-level documents take an explicit `ResourceContext`.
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

The `styled-text` and `text-nodes` sandbox demos port representative lyrics/status/dashboard/link
and nested composition/dynamic mutation examples from upstream #52's `4954312d` reference. They use
typed C# chunks instead of tagged template literals; manual updates replace upstream's timed dashboard.
Selectable-text pointer interaction, per-inline events and font modes are not part of the inline
node surface.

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
| Resize, padding, small heights | Each paint uses the current content box. `max(1, height / linesPerItem)` options are visible, centred on the selection. A box shorter than one option shows the selected name and clips the rest. |

Keys reach the select only while it is the focused target, after host and select listeners. `PreventDefault`
on either suppresses navigation and activation; a host `StopPropagation` keeps the key from the select entirely.
Presses and repeats act; releases never do. `MoveUp`, `MoveDown` and `SelectCurrent` are the same operations
for applications and frontends. The background fills the border box (`FocusedBackgroundColor` while focused);
options draw with native text into the content box, inside inherited clip and opacity. Each row is a 1-cell margin,
an optional `▶ ` gutter, the name, then the description line and `ItemSpacing` blank lines. The scroll thumb
uses the last column; upstream leaves the first track row free, and a track shorter than three rows splits every row evenly.
Native text origins are unsigned, so a name or description that starts above or left of the frame is omitted,
while fills are trimmed.

`KeyBindingMap<TAction>` is the shared keybinding-to-action utility for widgets. It takes explicit defaults,
overrides and aliases (`KeyBinding<TAction>(key, modifiers, action)`). Modifiers match exactly; lock keys are
ignored and uppercase letters arrive as the lower-case name plus Shift. An override replaces only the default
with the same chord. Aliases map a name to its canonical `KeyEventArgs.Key` and apply to both bindings and
incoming keys, with one lookup (no chains): `KeyAliases.Default` maps `return` and `kpenter` to `enter`, `esc`
to `escape`, and keypad keys to their main-keyboard names. Custom aliases merge over the defaults; map a name
to itself to disable one. Point a custom alias at a canonical name (`["s"] = "down"`), not at another alias.
`SelectRenderable.DefaultKeyBindings` lists the select's defaults and `KeyMap` the effective map.

Deliberate differences from upstream `Select.ts`/`keybinding.internal.ts` at the #35 reference:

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
- Direct native drawing that honours padding replaces upstream's private frame buffer. The select is a leaf.
- No ASCII `font` option and no public `handleKeyPress`: focused dispatch calls the `OnKeyDown` default, and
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
| Width, padding, resize | `max(1, contentWidth / TabWidth)` complete tab slots, centred on the active index and clamped to the options. When even one slot does not fit, the active tab uses the available width. A trailing partial slot is blank. No stored scroll state and no selection event on resize. |
| Narrow names/descriptions | Cell-width ellipsis truncation uses the pinned native text measurement and .NET whole extended-grapheme cut points. Each label is clipped to its own text slot. Zero/negative text space draws nothing. Only the first physical line is used; tabs become spaces. Standalone clusters measuring zero columns (including format characters and leading combining marks) are omitted for display, without changing options/events; attached accents and ZWJ emoji remain intact. |
| `ShowScrollArrows` | Defaults true. Overlays `‹`/`›` at the first/last content cell only when options are hidden on that side. At width 1, the right arrow wins if both apply. Turning arrows off reclaims those cells, not another tab slot. |
| `ShowUnderline`, `ShowDescription` | Both default true. Intrinsic content height is 1 + underline + description rows (plus Yoga padding). Underline spans the active tab; description spans the strip. Flag changes remeasure the same Yoga leaf. Explicit height/min/max and flex constraints may clip rows; descriptions do not displace the underline. |
| Focus/style | Transparent background, white text, focused background `#1a1a1a`, focused text white, selected background `#334455`, selected text `#ffff00`, selected description `#cccccc`. Background fills the border box; tab drawing stays in the padded content box and honours inherited clipping/opacity. |

`TabSelectAction` and `KeyBindingMap<TabSelectAction>` provide the same default/override/alias conventions
as the list, including exact modifiers, press/repeat-only defaults and host/widget `PreventDefault` interception.
Use `MoveLeft`, `MoveRight`, `SelectCurrent` or the public properties for programmatic operations.

Behavioral reference: upstream [`TabSelect.ts` at 4954312d](https://github.com/sst/opentui/blob/4954312d749f71e80664aa8b0e8a75384186eb99/packages/core/src/renderables/TabSelect.ts).
The native pin is unchanged; existing production text, layout and buffer wrappers suffice.
Deliberate managed differences: one shared typed option/event model instead of `any` and emitter arguments;
effective-change notifications and notifying replacements as for Select; cell-aware, whole-grapheme truncation
instead of UTF-16 substring slicing; padding-aware direct drawing instead of a private frame buffer;
intrinsic height that respects explicit application layout constraints instead of forcing height; no public
`handleKeyPress`, mouse navigation or automatic content ownership. Text starting above/left of the frame is
omitted under the same unsigned-origin convention as Select, while fills are trimmed.
Labels use the existing native text view for both measurement and drawing, with per-slot clips. Standalone
zero-column clusters are filtered for display because the pinned native drawing paths otherwise disagree
with their measured widths. Normalized labels are cached only for the current options and dropped on replacement.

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

## Scrollbox (legacy)

The ScrollBox migration is tracked by #100. The following describes the previous
managed layout contract; the ScrollBox sandbox demos and integration tests are
not part of the native slider/scrollbar verification.

`ScrollBoxRenderable` (#48/#49) is a focusable box with one authoritative tree:
root → `Wrapper` → clipping `Viewport` → translated `Content`. `VerticalScrollBar` is a
root child, and `HorizontalScrollBar` is a wrapper child. Public `Add`, `InsertBefore`,
`Remove`, `Children` and direct lookup refer to logical content; recursive lookup also
finds structural nodes. Removing a structural child explicitly uses its actual parent.
The root always lays out as a row; configure application flow, gaps and content padding
through `Content.Layout`. Root `Layout.Padding` remains outer padding around the structure.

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
| `ScrollTop`, `ScrollLeft`, `ScrollTo`, `ScrollBy` | Integer cell offsets, clamped to content minus viewport. Pre-layout positions are resolved by the first layout. Same-value assignments do not notify. Two-axis calls notify each changed axis in order. |
| `ScrollHeight`, `ScrollWidth` | Last calculated content extents. A geometry pass reads complete Yoga results before walking children, so the position, child `Bounds`, drawing, hit regions and editor cursor use the same translation. |
| `ScrollY` / `ScrollX` | Vertical enabled by default, horizontal disabled. A disabled axis constrains content to the viewport and hides its bar; enabling horizontal scrolling allows explicitly wide content. |
| `VerticalScrollBar`, `HorizontalScrollBar` | Real focusable one-cell gutters, automatically visible when content overflows. Each layout starts from a gutter-free Yoga calculation and adds required automatic gutters until stable, so shrinking content does not retain gutters that create their own overflow. These bounded native-only probes publish no focus/capture transitions; only final visibility is applied. Thumb length is proportional to viewport/content, at least one cell when there is a track. `TrackBounds` / `ThumbBounds` are absolute frame cells. |
| `Visibility` / `Visible` on a bar | `Auto` follows overflow, `Always` reserves a gutter, `Hidden` reserves none. Assigning `Visible` sets explicit control; `ResetVisibilityControl()` restores `Auto`. Disabled axes always hide their bars. |
| Wheel | Uses the shared pointer route and its presented, clipped native hits. A scrollable inner container consumes the whole report, including fractional magnitudes. At its boundary (or on a disabled axis) the report bubbles to the enclosing container; overshoot is not split between containers. Shift swaps axes. Wheel misses fall back to the focused widget. `PreventDefault` suppresses the default scroll. |
| Arrows / `hjkl` | Moves one fifth of the viewport, at least one cell. PageUp/Down moves half a viewport; Home/End goes to the edge. Uses `KeyBindingMap` aliases and exact unmodified chords. Presses/repeats act, releases do not. |
| Nested keyboard scrolling | A focused scrollbox or bar tries its own scrolling, then enclosing scrollboxes only at a boundary. Keys focused on other children stay with that widget: editors never inadvertently scroll an ancestor. Public/host `PreventDefault` suppresses the whole scroll default. |
| Track / thumb | A track press pages half a viewport. A thumb press preserves the grab offset and captures through the existing pointer router, even when the first motion is outside the bar. Release, hide, detach or disposal ends the drag. |
| `ScrollChanged`, bar `PositionChanged` | Typed effective changes after storing state and requesting a render. Reasons distinguish programmatic, wheel, keyboard, thumb, track, layout clamp and sticky following. `IsFollowing` / `HasManualScroll` reflect the new pin state in the callback. Handlers may dispose the widget; the operation and later notifications then stop. |
| `StickyScroll`, `StickyStart` | The optional Top/Bottom/Left/Right start edge is applied initially or when changed/enabled. Only a pinned relevant edge follows growth/resize; explicit manual or programmatic movement away cancels following, including an offset assigned before first layout. Returning to the edge re-engages it. Content that fits still pins the configured edge for later growth. Without `StickyStart`, each axis retains its pinned start/end edge. |
| `ScrollChildIntoView(id)` | Uses the descendant's translated bounds to reveal it by the nearest scroll delta without changing focus. Call after layout. For the pinned editor cursor and native culling rules see [#98](../../native/CONTEXT-EDITORS.md). |

The default acceleration is `LinearScrollAcceleration(1)`: one cell per terminal wheel report,
no time-based acceleration, timers or continuous frames. `MouseEventArgs.ScrollDelta` is a
nonnegative magnitude (terminal decoding supplies 1; normalized input may supply fractions).
Sub-cell remainders accumulate per axis. Direction changes, keyboard/programmatic scrolling,
suspension and boundary handoff discard residuals. `ScrollAcceleration` accepts an
`IScrollAcceleration` policy (`Tick` returns a finite nonnegative multiplier; `Reset` clears
its gesture). `LinearScrollAcceleration(0.5)` deliberately takes two ticks per cell. A custom
time-based policy may use an application-owned `TimeProvider`.

Deliberate differences from upstream `ScrollBox.ts` / `ScrollBar.ts` at
[`4954312d`](https://github.com/sst/opentui/tree/4954312d749f71e80664aa8b0e8a75384186eb99):

- Legacy selection-edge autoscroll is coordinated by `RenderContext.Selection`,
  rather than a separate scrollbox timer. Native wired scrolling and viewport culling are #100.
- No default macOS acceleration; upstream's default linear policy is preserved. Applications
  can supply a policy without introducing another input pipeline or frame loop.
- Nested scrolls hand off only at boundaries instead of moving every ancestor. Keyboard
  defaults remain focused-widget operations rather than general key bubbling.
- Yoga `Overflow.Scroll` is used for the viewport so auto-height streaming text can grow past
  it; the previous `Hidden` mode constrained native text measurement to the viewport height.
- Typed events and exact edge pinning replace emitter callbacks and one-cell sticky tolerances.
  No timer or next-tick layout workaround: gutter resolution uses the existing Yoga tree with at most
  one calculation plus one per automatic bar; normal geometry invalidation retains the bounded follow-up pass.

The `scrollbox` and `sticky-streaming-log` sandbox examples use only public widget operations.
`ScrollBoxRenderableTests` drives the production host with raw/normalized input and a manual
clock, including clipped child hits and native cursor visibility (`Renderer.Cursor`).

## Text selection

The following describes the legacy selection coordinator, **not** the current 0.8 integration.
[#97](../../native/CONTEXT-TEXT-NODES.md) covers explicit native viewport-local selection only.

`RenderContext.Selection` (#53) owns one directed anchor/extent pair. Native text/editor views
project its half-open display-column ranges; they do not maintain another managed range model.
Use the same public coordinator in a synchronous context or on the hosted UI dispatcher:

```csharp
context.Selection.Set(new(firstParagraph, 2), new(lastParagraph, 12));
context.Selection.Changed += (_, change) => UpdateStatus(change.Ranges.Count);
string selected = context.Selection.GetSelectedText(); // Seam for a future clipboard service.
context.Selection.Clear();
```

- Read-only `TextBufferRenderable.Selectable` defaults to true. Left press on its visible padded
  content starts a boundary selection and captures through the existing pointer router. Drag/release
  extends it; a click without movement copies nothing. Public pointer `PreventDefault` suppresses
  the default. Presses on nontext clear selection. Padding, ancestor clips and terminal bounds cannot
  start a text gesture. Other buttons do not change it.
- Endpoints carry widget ownership and native display positions, **not UTF-16/byte/grapheme indices**.
  Mapping uses the existing native visual-line starts/widths, content padding, translated scrollbox
  bounds and editor viewport offsets. Native range extraction includes whole intersecting wide,
  combining and ZWJ clusters, even when a pointer endpoint lies in a continuation cell.
- Read-only multi-node ranges follow **current tree preorder**, not paint Z order or screen position.
  This walks the actual structural tree, including text composed under a scrollbox's public Wrapper/Viewport,
  not only its logical content-child facade. Pointer ownership still follows the presented native paint order;
  capture metadata retains the obscuring owner for selection while ordinary drag/drop hits omit it.
  Extraction preserves each native document's logical newlines, inserts no soft-wrap separators, and
  joins nonempty node ranges with exactly one LF. Reversed drags produce the same text. This deliberate
  deterministic policy differs from upstream's screen-row grouping/concatenation.
- Editors own exclusive local ranges: a gesture beginning in an editor cannot select other widgets.
  Clicking focuses and places its native caret; dragging moves the extent/caret. Textarea Shift-actions
  retain the coordinator's original anchor across expansion, shrinking and reversal. Existing
  `Select`, `ClearSelection` and direct `View.Select`/`ClearSelection` operations join this same path;
  explicit editor selection colors are retained. Native edit/delete selection changes are reconciled
  before layout. Detached/hidden editors retain native local editing/selection; attachment adopts
  that selection when the editor next runs its lifecycle pass. `EditBuffer.DocumentLength` includes logical newline positions;
  `EditorView.GetLogicalLineInfo()` copies all native wrapped lines without exposing borrowed arrays.
- Resize/reflow preserves document offsets rather than screen cells. Content replacement clamps
  offsets, not semantic character identity. Tree insertion/reordering updates intermediate membership.
  Reparenting within the visible tree preserves valid endpoints; hiding, detaching, disposing or
  disabling a selected endpoint clears the whole range. Nonendpoint removal drops that node on
  reconciliation. `Changed` snapshots directed endpoints/ranges after effective range/text changes;
  repainting unchanged content does not notify. Extraction reconciles pending document/tree changes.
- Dragging beyond the nearest scrollable viewport uses the **existing runtime frame scheduler**:
  20 cells/second, elapsed time capped at 100 ms, at most two cells per frame. It handles both axes,
  nested scrollboxes and the editor's own native viewport, remapping the extent after layout.
  Boundary exhaustion, re-entering the viewport, release, capture loss, endpoint removal/hiding and
  host shutdown release the live lease; no independent timer, task or second input pipeline exists.
- Deliberate subset: boundary occupancy for both pointer and keyboard (rather than upstream's
  inclusive pointer cells), exclusive editor ownership, and immediate press capture. Middle-truncated
  text is not selectable because line-info offsets cannot unambiguously map the ellipsis/suffix;
  enabling truncation clears its selection on reconciliation. Double/triple-click word/line expansion,
  rectangular selection, Shift-click extension, per-inline-node ownership and clipboard I/O are deferred.
  Geometry-dependent pointer mapping requires a laid-out frame; programmatic endpoint ranges do not.

The `text-selection` sandbox scene spans wrapped Unicode paragraphs and a scrollable viewport,
plus a multiline editor and selected-text preview. `SelectionTests` uses production native ranges
and `HostedRuntimeDriver` to cover direction, clipping/padding, reflow/mutation, ownership, Unicode,
keyboard/native-view integration, both scroll axes, bounded timing, idle shutdown and removal.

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
| `ShowCursor`, `CursorStyle`, `CursorColor` | Checked native editor options. Blur and hide release native cursor ownership. Plain overflow clips editor cells but does not guarantee a hidden caret at this pin. `PlaceCursor(renderer)` is a compatibility no-op. |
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
undo/redo/submit behavior. On the integration branch run `python3 native/FrameVerifier/verify.py`
for the source-linked suites and real headless Input demo. The full test/sandbox build remains blocked (#104).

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
| `TextRenderable` / `TextBufferRenderable` / `TextNode` | Mutable plain/styled text, inherited inline composition, native wrapping/measurement/truncation/tab indicators, copied line snapshots, native viewport-local selection | One Yoga leaf; no per-inline layout/input/events; see the [scene text guide](../../native/CONTEXT-TEXT-NODES.md) for ABI limits |
| Renderer/context | One authoritative Yoga tree, native text/buffer reuse, headless/terminal synchronous frames; hosted demand scheduling/live leases and terminal-size discovery | Low-level context remains synchronous; hosted callbacks use C# leases and `TimeSpan` |
| Focus | One context target, `Focusable`/`Focused`/`HasFocusedDescendant`, explicit `Focus`/`Blur`, queued revalidation, keyboard/paste routing to the snapshotted target | No automatic Tab traversal. Pointer hit testing, bubbling and drag capture are in the runtime guide; editing defaults belong to the input widgets |
| `EditBufferRenderable` | Bound native editor leaf, wrapping, viewport/caret, logical and visual positions, syntax/highlights, local selection and checked cursor options | See [Edit buffer](#edit-buffer); default keyboard editing belongs to Textarea/Input |
| `InputRenderable` | Single-line textarea specialization, Value/Placeholder, grapheme limits, typed input/commit/Enter events, shared editing and keybindings | See [Single-line input](#single-line-input); validation and Tab traversal are application policy, no secret masking |
| `SelectRenderable`, key bindings | Typed options, selected index, focused/selected colours, descriptions, item spacing, selection indicator, scroll thumb, wrap, fast movement, `SelectionChanged`/`ItemSelected`, defaults/overrides/aliases | See [Select and key bindings](#select-and-key-bindings); no ASCII fonts or `baseCode` matching |
| `TabSelectRenderable` | Horizontal typed options, shared selection/replacement/events, focus styles, underline, description, scroll arrows, wrap, shared keybindings, centred resize-aware window and native cell-width truncation | See [Tab select](#tab-select); panels and content switching are application-owned |
| `SliderRenderable` | Stepped range, both orientations, focus styles, shared keys, captured track/thumb gestures, typed value/completion events, proportional half-cell thumbs | See [Slider](#slider); no continuous/zero step or wheel default |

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

Native additions were checked against `packages/native/src/yoga.zig` and
`text-buffer-view.zig` at the ABI pin. The shared measurement callback uses the exported
`yogaSetMeasureCallback` / `yogaStoreMeasureResult` protocol (cdecl with `uint` modes),
not the unexported native-measure helper. Routing uses weak references, is serialized with
native calls, and is removed when nodes are freed. `TextBufferView.Measure(0, 0)` now exposes
the pin's intrinsic-width mode without allocating a pretend large viewport.
