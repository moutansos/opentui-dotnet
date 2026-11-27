# Native scene editors — #98

OpenTUI **0.8.4**, `d4a2af24ba50636da5f222367f91746a1bf89644`, checked ABI 2.
See [ADR004](../plans/004-native-scene-architecture.md), [text resources](CONTEXT-TEXT.md),
[scene nodes](CONTEXT-SCENE-NODES.md), [interaction](CONTEXT-INTERACTION.md) and
[headless](CONTEXT-HEADLESS.md). No native pin, ABI or generated imports changed.

## Ownership, editing and options

- All three renderables use `OT_SCENE_EDITOR`. The owned `EditBuffer` uses the
  Session's width method, and the owned `EditorView` is bound with
  `ot_scene_set_editor_view`. The node, view, options and built-in initialization
  are accepted before scene registration; failure retires the unpublished node,
  then releases the document (which owns the view in the ledger), without invoking
  a subclass's cleanup. Ordinary and recorded destruction unbind the node first.
  Borrowed `Buffer`/`View` references are the exact underlying resources; direct
  resource disposal is not a widget operation. Direct content/caret edits schedule
  the widget through the post-native observer. After direct style/view writes call
  `RequestRender()` to schedule the host. The scene chooses viewport dimensions.
- No managed `RenderSelf`, measure provider, frame update, clip walk, cursor
  geometry calculation or viewport resize loop. Geometry follows the pin's
  **border box** for the editor viewport and body origin, like text; use a padded
  parent to inset the body. `PlaceCursor` remains a no-op compatibility call.
  `ShowCursor`, `CursorStyle` (shape and blink) and `CursorColor` write the complete
  checked `ot_scene_editor_options` record before publishing requested state. The
  focused native editor selects the text mouse pointer; the pin does not reset it
  automatically on blur. Focused document colors are C# policy: the checked editor
  options record has no focused foreground/background fields.
- `LineCount`, `GotoLine` and `GetTextRangeByCoords` use zero-based **logical** rows
  and native display columns. `Text` clears undo/redo; `ReplaceText` is undoable.
  `CursorOffset` uses edit info, not visual layout. `VisualCursor` and `ScrollY`
  can settle native preparation and a due scroll. Style tables, global and
  line-local highlights, tab marker/color, and `SelectionOccupancy` go through
  the checked resources. Widget keyboard selection stores an anchor only; the
  selected range, appearance, grapheme boundaries and deletion are native. No
  cross-widget selection, click-to-caret default or drag autoscroll is added here
  (#102). Upstream `ScrollSpeed` controls drag autoscroll; the C# adaptation uses
  it for native viewport wheel motion (16 = reported delta, zero disables it).
  Vertical wheel movement uses native extents and the checked move-caret option.
  Wrapped editors scroll vertically only. At this pin `makeCursorVisible` only
  moves the caret between rows; horizontal caret following can undo part or all
  of a requested offset. The horizontal path uses the same checked follow-caret
  preparation as paint and consumes the wheel only on an observed change of X;
  at a boundary or when native cancels the motion, the ancestor default remains
  available. `Traits` is immutable application
  capture/status metadata with `TraitsChanged`; `Suspend` disables default key
  actions, not paste or explicit editing. Capture flags don't intercept host keys.
- Textarea plain and immutable styled placeholders use `ot_editor_view_set_placeholder`.
  The pin switches the view to the placeholder at **zero native display extent**,
  not just empty string, and wraps it with the editor's mode. `PlaceholderColor`
  applies only to plain text. An accepted insertion clears a placeholder-only
  range so the next edit doesn't replace newly entered text. Styled chunks are
  checked (no links). Input keeps a
  plain, normalized one-row placeholder. Textarea Enter/Linefeed insert a line,
  Meta+Enter submits, and Meta+Backspace deletes backward by word. The normalized
  `return`/`kpenter` aliases map to `enter`; Input maps unmodified Enter/Linefeed
  to submit. The six legacy Alt chords (A/E, Shift+A/E, left/right) stay because
  the managed parser reports legacy Escape-prefixed chords as `Alt`, while `Meta`
  is a separate Kitty modifier. Custom aliases, overrides and `PreventDefault`
  still work; application Tab traversal and Textarea's existing paste policy stay.
  Input retains ANSI filtering using a linear scan, avoiding a runtime regex
  dependency in the trimmed/AOT widget path.
- `EditBuffer.Changed` retains the original #87 ordered native notifications. The
  facade coalesces content/caret signals per completed widget operation (content
  wins), using the same post-native queue. Direct `Buffer` edits notify immediately
  on that owner turn. Unlike the old lifecycle drain, attaching, showing or painting
  cannot replay an edit. `InputChanged` reports the final constrained value/caret
  first; raw resource notifications are deferred for a multi-call widget edit,
  so subscribers cannot see an oversized trial or temporary selection deletion.
  Raw signals are invalidations, not snapshots or a count of effective edits.
  A reentrant edit from `InputChanged` adds its own facade notification behind
  the completed outer edit; raw events retain their native order. Accepted focus
  updates effective document colors and installs the incoming Input baseline
  before any focus notification or a previous Input's commit. For derived Inputs
  the baseline uses the same public `Value` projection as commit. The getter
  runs before accepting the gain; the target is revalidated afterward. When a
  getter latched an outgoing loss, the prepared baseline survives that loss's
  commit. Commit still precedes `LostFocus`/`GotFocus`; an exception follows the
  existing focus dispatch boundary without undoing accepted state. Both active and inactive color pairs
  are validated against canonical packed ABI metadata before publication.
- Input retains `StringInfo` grapheme limits, line-separator normalization and
  the rejected-history boundary. The checked pin rejoins `👩` + `‍💻` into a
  two-cell cluster; the legacy range `[2,4)` is now empty, not an independently
  editable continuation. For a full display range, `extractTextBetweenOffsets`
  starts at the first nonzero-weight leaf (`findByWeight(0)`) and stops once it
  reaches the last display column. It copies one contiguous sequence of stored
  bytes, including interior zero-column chunks, and can omit separate chunks at
  **both** ends. The checked header returns copied text and display positions,
  with no byte offsets for that range. Input requires a unique ordinal match of
  the nonempty checked copy in the complete original text before recovering the
  bytes after it. A missing or ambiguous match leaves native behavior in place;
  the wrapper does not choose an occurrence by guessing from display columns.
  This proof runs before a partial suffix edit: the terminal rope split uses
  left bias and consumes all zero-weight leaves there. A different chunk becoming terminal
  after deletion does not imply that the old tail survived. At-caret deletions
  use the same preservation for a partial suffix. Backspace queries native
  `PREV_CHAR`; when a forward delete may reach a proven tail, the pin's checked
  `MOVE_RIGHT` provides its cursor-unit boundary. The temporary caret move and
  restoration run inside the owner capture without publishing probe events,
  editing history, or preparing the view. A range starting at zero keeps native
  full-delete semantics. The policy does not infer byte positions from display
  columns or apply to direct `Buffer` edits. A pure deletion is one checked undo
  checkpoint; replacement remains two.
  For a rejected insertion at the terminal boundary it can likewise try before
  that proven tail (one checked undo point).
  This bounded one-row exception does not guess a UTF-16 splice index from a cell
  offset; other edits still use the native caret/selection and history.

## Cursor clipping limit

`scene.zig:planPaint` picks a focused *paint member*; `maintainCursor` adds the
viewport-relative caret to its scene origin and makes it visible, but never tests
the member's clip, viewport bounds or the caret cell. `paintMember` separately
intersects paint and hits with the clip. The locked-library case with an editor at
column 20 and an `Overflow.Hidden` parent of width 8 delivers no editor cells or
hits there, but returns cursor visible at terminal column **21**. This also means a
partially visible editor's clipped caret is not guaranteed hidden. A native scroll
box with enabled culling and at least 16 structural children drops a fully culled
editor from membership: the gate observes the visible translated caret, then hidden
cursor and no editor hit outside the scroll clip, with focus and typing retained.
The header documents that fewer than 16 children bypass ordinary overlap filtering.
RECORD paint slots expose an inherited clip for participating hooks, but this pin
has no general hook-free checked per-caret clipping solution. Plain overflow and
small/partially visible scroll cases do not meet that part of the original cursor
acceptance. `ShowCursor = false` is an explicit unconditional cursor option;
these widgets add neither a recording hook for clipping nor a managed clip chain.

## Layout evidence and verification

`python3 native/FrameVerifier/verify.py` source-links the actual
`EditBufferRenderableTests` and `InputRenderableTests`, the shared hosted driver,
and the actual `InputDemo` headless form. The 10,000-line test types three keys in
the middle of a word-wrapped document, waits for each presented frame, and checks
native caret/ranges and cells. Last-presented stats show native view preparation,
three damaged rows under VERIFY, no full-path reason and zero host requests. Those
are scene work counts, **not** logical text lines laid out. In the hot insert,
delete and logical-movement paths there is no visual cursor, visual line info,
measurement or viewport read. Visual motions and checked selection mapping can
prepare layout as required by the native command.

`text-buffer-view.zig:updateVirtualLines` compares persistent rope baselines;
`layOutChange` reflows only the changed range, shifts cached following offsets,
and can fall back to full layout on initial layout, width/mode/metrics changes,
arena reclamation or a replaced document. This is not a claim that every native
cost is constant. `text-work.zig` counters compile out of the release library and
are not in the ABI. On the exact archived pinned Zig source,
`zig build test -Dtest-filter='text work:' --summary all` passed 17 matching native
tests plus six utility tests. The unmodified 10,000-line editor test checks no
layout on insert and one changed line on paint; the pinned scene measure/paint
test checks one changed line and zero measuring passes. A separate scratch Zig
fixture mirrors the hosted dimensions/word wrap and three 10,000-line edits
at row 5000: for **each** character the native counters observed 0 layouts/0 lines
at insert, then 1 layout/1 line, 4,999 cached lines shifted and 0 measurement
passes/lines for its frame. Only the test fixture was added to that source copy;
the managed gate still runs the hash-locked release library. Logs in
`/tmp/opencode/issue98/{pinned-work-direct,pinned-hosted-checked-shape}.log`.

Observed on Linux x64/glibc, SDK 10.0.114, locked release asset:

- FrameVerifier: **314 cases per mode** in JIT, trimmed JIT and NativeAOT,
  including **35 editor/demo cases**, headless TTY isolation, Drag demo PTY,
  host transport, terminal lifecycle and parser-startup PTY checks.
- Scene (**48** cases), Text (**38**), Session (**177** assertions), Owner
  (**169**), Buffer (**589**) and ABI verifiers passed all three modes. Native
  offline CI passed **155** acquisition assertions, zero fixture HTTP requests
  and ABI 2 smoke. Logs are in `/tmp/opencode/issue98/`.

Full test and sandbox builds still stop after ABI validation at standalone
`YogaDimension` and old scroll, slider and select overrides. The focused checks
do not substitute for full assembly, full sandbox, packaging or #104 cutover.

### PR #155 review regressions

The six follow-up cases failed with the same tests linked against untouched
`92c2e63`: placeholder selection, unselected terminal bytes on deletion,
cancelled horizontal wheel defaults, reentrant edit notifications, focus state
inside a throwing commit and invalid inactive colors. FrameVerifier passed
**320 cases per mode**, including **41 editor/demo cases**. Scene (**48**), Text
(**38**) and Session (**177** assertions) also passed JIT, trimmed JIT and
NativeAOT. Logs: `/tmp/opencode/issue98-review-fixes/`.

The next four regressions also failed against untouched `25a36f1`: the
projected-value baseline and pre-gain reentry, the two-invisible-chunk selection
and replacement, and terminal at-caret deletion in both directions. The new
cases cover case-only projected edits, mutation from an outgoing commit, actual
native caret boundaries (including a wide final grapheme), history, and raw
event order. FrameVerifier passed **324 cases per mode**, including **45
editor/demo cases** and the existing TTY/PTY checks. Scene (**48**) and Text
(**38**) also passed JIT, trimmed JIT and NativeAOT. Logs:
`/tmp/opencode/issue98-second-fixes/`.

The mixed-edge deletion and replacement cases failed against untouched
`b32b0b7`. They exercise separate leading and trailing chunks (including
identical and repeated characters), a retained interior chunk, a leading-only
control, grapheme-limited replacement and combining insertion, with checked
undo/redo. FrameVerifier passed **326 cases per mode**, including **47
editor/demo cases** and the existing TTY/PTY checks, in JIT, trimmed JIT and
NativeAOT. Logs: `/tmp/opencode/issue98-third-fixes/`.
