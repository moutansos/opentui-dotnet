# Scene selection — #102

`RenderContext.Selection` owns the directed selection and publishes its snapshot.
`CliRenderer.GetSelection`, `ClearSelection`, `StartSelection`, `UpdateSelection`
and `Selection` use the same coordinator. The host API requires the active owner
and rejects suspended, stopping and frame-preparation phases. A standalone
context can select against a completed native presentation. Subscribers see the
same immutable change; a reentrant change supersedes delivery of the old one.

## What ABI 2 exposes

The lock is OpenTUI 0.8.4, `d4a2af24ba50636da5f222367f91746a1bf89644`.
`opentui.h` and `context.zig` define `ot_scene_set_text_selection`,
`ot_scene_get_text_selection` and `ot_scene_get_selected_text` per **owned Text**
node. The implementation obtains `node.scene_node.?.text` or returns
`OT_WRONG_KIND`. It does not accept the scene's `TEXT_VIEW` or `EDITOR` kind.
The bound text and editor leaves therefore use their already-attached checked
`ot_text_buffer_view_*` and `ot_editor_view_*` selection calls. All three paths
read copied native ranges and UTF-8; no managed text is measured or sliced for
native gestures. Editors use the view's caret update, retain click-to-focus and
allow clicks in trailing whitespace. Shift editing and direct editor-view edits
feed the same selection snapshot without rewriting colors on adoption.

- **Gesture coordinates:** the coordinator uses the presented native hit and
  local paint origin. Only a new, fully presented frame makes newly prepared
  geometry usable. Ordinary pointer handlers still see the old presented hit
  while delivery is pending. Accepted content changes invalidate the mapping
  until presentation, including direct edits to an editor's document. This fence
  takes effect before edit subscribers run. A recolor alone leaves mapping valid.
  An active gesture replays its latest coordinate after hosted presentation. A
  final programmatic update waits until its own coordinate resolves; a newer
  request supersedes it even if both coordinates are equal. Standalone contexts
  resolve deferred final updates on the next selection observation after
  presentation. Replacing a gesture clears the old participants first, then
  checks that the hit and its presented mapping still authorize the new start.
  A press is not replayed after pending output.
- **Granularity:** normal presses begin Cell. Repeated taps on the same target
  within 500 ms and within one cell on both axes select Word then Line, using
  the host's clock. As in the pinned `text-buffer-view.zig`, a stationary cell
  press selects no grapheme, native word selection expands to word boundaries,
  and Line expands to the logical line and trims leading/trailing spaces and
  tabs unless the line is all whitespace. Read-only owned Text uses native Cell
  occupancy. Bound text and editor views expose Cell (both occupied endpoint
  graphemes) and Boundary (half-open) occupancy; attached editor widgets default
  to Boundary to preserve caret-swept editor ranges. Setting Boundary on owned
  Text is rejected: `ot_scene_text_selection_options` has no occupancy field.
- **Endpoints:** the scene ABI only reports normalized nonempty ranges; there is
  no query for its stored directed document anchor or a collapsed offset. Read-only
  gestures expose directed local cells and targets in `Gesture` and native
  document ranges in `Ranges`. `Anchor` and `Extent` retain their document-offset
  API for explicit `Set` and editor caret endpoints. `Set` uses the checked
  document-offset API for bound text and editors. For owned Text it can project
  full-document and representable partial ranges using native virtual-row
  observations. Before publishing a partial range, a temporary checked text view
  verifies that the candidate cells reproduce the document-offset range after
  native grapheme snapping. The coordinate-only setter cannot encode every
  half-open range (e.g. an interior one-cell letter of a word or whitespace
  skipped by word wrapping). Partial ranges are also limited by scroll,
  alignment or truncation. An unrepresentable explicit request throws
  `NotSupportedException` with the prior selection and native anchor intact.
  Use a cell gesture or an explicit bound text view in those cases. When an
  existing document selection's contents change, offsets are clamped and
  rechecked; a range that no longer projects is cleared. Replacing a gesture
  participant's document invalidates its stored native anchor. Pointer gestures
  use the native view's alignment, truncation and reflow mapping. On this pin,
  owned text paints from the native node origin despite Yoga padding.

## Scope, order and lifecycle

OpenTUI's pinned `renderer.ts` expands a selection container through ancestry,
walks viewport-overlapping children, then `lib/selection.ts` assembles output by
screen row (concatenating segments sharing a row). C# keeps its structural
tree-preorder policy, including scrollbox content. A drag spans the selectable
nodes between its two native-hit endpoints; intermediate nodes contribute their
document span. Copy joins nonempty contributions by LF, including siblings on the
same screen row, independently of drag direction, scroll or Z order. Native
bytes preserve logical newlines and do not include soft-wrap separators. Editors
are exclusive. A read-only drag off a selectable hit retains its last eligible
endpoint; beside an associated scroll viewport, it can sample the viewport edge
through native hit testing. For nested scrollboxes the sampling and autoscroll
edges use the intersection of the relevant native scroll viewports. The ABI
exposes neither an effective per-node clip rect nor a global text-selection
query, so arbitrary blank positions do not pick the nearest widget.

Custom renderables opt in with `Selectable` and can implement
`ShouldStartSelection`, `OnSelectionChanged`, `HasSelection` and
`GetSelectedText`. A local portion has cell or document-edge points. A touched
live participant receives `null` when removed from the scope. Hooks run on the
owner outside native callbacks; they can change the tree, but nested selection
commands from a hook are rejected, including selection, occupancy, and
delete/replace-selection writes through a bound text or editor view. While an
editor is projected, its document also rejects content, caret and viewport
mutations from selection hooks, including writes through another view of that
document. Editor widget commands that couple editing or caret motion to
selection check before either step. Cleanup may still edit a prospective editor
before its new projection; an accepted edit fences the old hit before the
start is revalidated. Unrelated standalone documents, paint-only styling, and
callbacks on the published `Selection` event retain their usual admission.
Hiding, detaching, disposing, or disabling an endpoint cancels its gesture even
if it is restored in the same callback.
Custom contributors provide copied text without a native document range.
[`ASCIIFontRenderable`](CONTEXT-ASCII-FONTS.md#source-selection) maps occupied
bitmap columns to the original text elements, with local UTF-16 copy offsets.
[`TextTableRenderable`](CONTEXT-TEXT-TABLE.md) contributes one tab/newline-delimited
block and reports its native cell ranges through `GetCellSelections()`. A drag
anchored in the table can continue through blank viewport cells while it stays
in the table's selection scope.

Explicit text-leaf `SetLocalSelection`, `UpdateLocalSelection` and `ClearSelection`
are local operations. An accepted local write to a participating leaf ends the
shared selection and leaves the caller's local result intact. Retiring a widget
or Session clears its borrowed view projection only if it still owns the last
selection write. Direct writes to a participating borrowed view also relinquish
the shared selection in the accepting owner turn, even when idle and even at
identical offsets. They retain their native local result, and previously returned
copy snapshots stay immutable. Reading the hosted selection does not reconcile
or write native ranges. Bound text and editor occupancy changes preserve the
shared gesture and adopt the updated range or caret already computed by native.

Selection uses the shared pointer capture to route drag/release defaults, while
keeping its owner in the native hit grid so overlapping selectable nodes remain
resolved by native order and clipping. Control capture still requests native
hit exclusion. Pointer `PreventDefault` suppresses selection start or extent
movement, and release still ends the gesture. Drag autoscroll uses existing
frame callbacks at 20 cells/s, limited to two cells per frame. It stops when no
axis can scroll, on release/capture loss, endpoint ineligibility or host stop.

`SelectionTests` runs in the production source-linked `FrameVerifier`, using the
shared headless driver against the locked library. The sandbox `text-selection`
demo paints a recorded custom badge and includes its text in the copy preview.
It uses the [checked clipboard service](CONTEXT-CLIPBOARD.md) for explicit Alt+C
copy and Alt+V paste into the focused textarea.
