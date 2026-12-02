# Context text and edit resources — #87

Integration slice only. This uses the checked ABI 2 from OpenTUI 0.8.4,
`d4a2af24ba50636da5f222367f91746a1bf89644`. See [ADR004](../plans/004-native-scene-architecture.md)
and [Context ownership](CONTEXT-OWNERSHIP.md). Native scene text and view binding are covered
in [#97](CONTEXT-TEXT-NODES.md) and editor widgets in [#98](CONTEXT-EDITORS.md).
Cross-widget selection policy, the complete sandbox and package/consumer cutover
still require their own migration.

```csharp
using ResourceContext owner = new();
using SyntaxStyle styles = new(owner);
using TextBuffer text = new(owner) { Text = "a界\nbc" };
using TextBufferView view = text.CreateView();
text.SetSyntaxStyle(styles);
text.AddLineHighlight(0, 1, 3, styles.Register("accent", new(Color.Rgb(60, 220, 100))));
view.SetViewport(0, 0, 8, 2);
using OptimizedBuffer surface = new(owner, 8, 2);
surface.Clear(Color.Black);
view.Draw(surface);
CellFrame frame = surface.Capture();

using EditBuffer edit = new(owner);
using EditorView editor = edit.CreateView(8, 2);
edit.Changed += (_, kind) => UpdateStatus(kind); // Context owner, after native returns
edit.ReplaceText("hello\nworld");                // creates an undo point
uint offset = editor.CursorOffset;               // no view layout
VisualCursor cursor = editor.VisualCursor;       // may lay out and scroll
```

## Ownership and events

- `TextBuffer`, `TextBufferView`, `EditBuffer`, `EditorView`, and `SyntaxStyle` are
  checked `NativeResource`s. Constructors take the canonical `ResourceContext`; creating
  a view goes through its document. No ambient owner, hidden Session, or raw pointer escapes.
  Views retain their document for GC. A live document retains an attached `SyntaxStyle` because
  native **borrows** the table; successful document or Context retirement drops the reference even
  if the disposed document wrapper is kept alive. Explicit style disposal detaches it from all
  borrowers and releases its managed scope definitions even if a token still retains the table;
  a live view can still draw without it. Setting a different table does not rewrite existing numeric highlight IDs:
  clear/reapply those highlights if changing the table should also change the associations.
- Document destruction **natively** destroys all its views. The managed ledger uses the exact
  Context/slot/generation owning edge and retires these children only on successful native deletion
  (or whole-Context close). Parent-first, view-first, and late/finalizer release don't issue a
  second native destroy. Native bindings to destroyed views are cleared without destroying scene
  nodes. Destroying the Session or a node only unbinds; it does not destroy the view/document.
  Native, not a C# binding registry, rejects binding the same view to two nodes. The internal
  bind/unbind seam is used by scene text and available for editor migration; callers supply the checked node on its
  owner's turn. Standalone `Draw` is a checked native draw, not scene-geometry emulation.
  For scene text only, the accepted node/view identity lets the public view apply the
  [bound horizontal-offset rule](CONTEXT-TEXT-NODES.md#ownership-options-and-observations).
  It does not take ownership or add a binding authority; standalone view options are unchanged.
- `EditBuffer.Changed` replaces the old unmanaged sink and its name/byte payloads.
  At cutover, `new NativeEventSink(edit)` provides an optional managed queue over this typed event.
  One static Cdecl
  observer is installed per Context. The callback only copies the event selector for the exact
  active edit handle (including generation), inside the native callback phase. No delegates,
  edit resources, or subscriber tables are rooted by that callback, and no application code runs
  in it. The owner delivers after native returns, in native
  event order, including separate cursor/content/history-cursor invalidations. Same-document
  reentry executes the edit synchronously and appends notifications behind the current batch;
  independent documents can notify within the reentrant turn. These signals do not snapshot
  the text or caret. Accepted edits are not rolled back if an observer throws; other eligible
  subscribers are attempted and failures surface at the post-native dispatch boundary. Disposal
  or a posted release stops further delivery from the affected resource, but it cannot interrupt
  an executing handler. The ledger weakly tracks wrapper-owned lifetime state. On successful
  retirement it drops delegate references (also for view selection handlers retired through their
  document) without invoking user code. A BUSY release/close does not retire still-live records.
  Adding a subscriber after release has been requested or after retirement throws
  `ObjectDisposedException`; removing remains harmless. Already admitted work can settle while
  Context close rejects new work. Do not synchronously join the owner from a handler.

## Native behavior and C# adaptations

| Surface | Contract |
| --- | --- |
| `TextBuffer.Text`, `Append`, `SetStyledText`, `LoadFile` | Checked calls own the copy. `LoadFile` reads UTF-8 bytes (no managed transcoding/BOM stripping) before uploading, like pinned `text-buffer.ts`. Plain assignment and file load preserve the C# replace-and-clear contract: only after the checked upload succeeds, the wrapper clears highlights on the same owner turn. I/O or a rejected upload leaves text/highlights unchanged. Plain assignment and styled chunks reject malformed UTF-16; append and editor string inputs retain .NET UTF-8 replacement fallback. Logical line breaks read back as LF. Styled replacement discards old highlights and installs new runs; zero chunks clears both. |
| `TextBuffer.Clear()` | Shorthand for assigning empty `Text`; it releases old append storage and clears all highlights, without resetting the view or attached style table. This deliberately does not call checked `clear(reset=0)`, which preserves highlight records and keeps old append registrations, or expose the native storage-reset mode. |
| Registry | In `context.zig`, `textBufferAppend` flattens native append registrations when out of slots, costing periodic full-document copies (quadratic total bytes for a long steady append stream). Plain/styled replacement reuses the reserved slot and reclaims append allocations; `edit-buffer.zig` reuses the owned replacement slot, or appends to the editor add-buffer for undoable replacement. No managed 255-slot limit or retained UTF-8 inputs; allocator, checked text size and history/storage limits still apply. |
| Links/named styles | `ot_styled_text_chunk` carries checked packed colors, base attributes and URL offsets. Native omits empty or >512 UTF-8-byte URLs and zero-width linked chunks. Styled runs do not write to the attached table. `Cell.LinkId` names a **live, Context-local** URL; copy it with `ResourceContext.GetLinkUrl` while native text/surface retains it. A `CellFrame` does not preserve native ID lifetime, and IDs are not portable across Contexts. Style resolution returns a table token or null, not a color definition. |
| Coordinates | Range, selection, cursor and line-start offsets count display columns plus one per logical newline; global highlights and `TextBuffer.DisplayLength` exclude newlines. Line highlights are line-local columns. Ranges include whole intersected native graphemes. The .NET conversion helpers use `StringInfo` boundaries and a same-Context native **text** prefix (not edit measurement); right-biased reverse snapping is unchanged. Checked editors render C0/DEL as two cells and C1 as four (except tab/CR/LF retain their meaning); standalone text isn't a control-notation estimator for edits. |
| View options and selection | `SetTextAlign` and `SetFirstLineOffset` are native text-view commands; the latter reduces the first wrapped row's budget, not a managed padding transform. Document `Select` is half-open. Existing explicit-`Color` selection and text-view tab-color method groups still bind; nullable overloads add omitted selection colors and tab-color reset. Local methods use viewport-local cells and virtual rows. Cell occupancy includes both endpoints of a nonzero drag, boundary occupancy excludes the ending boundary, and a stationary cell press copies nothing in either mode. Updates preserve the original native anchor if one exists. The native owner resolves alignment, wrapping and scroll offsets. |
| Edit commands and cursor | `Text` clears history; `ReplaceText` creates an undo point. Both reset the caret and, unlike `TextBuffer.Text`, retain native named highlights on surviving logical rows at their existing columns. This follows the checked editor replacement implementation; the older C# editor exposed no public named highlights, and its underlying clear/set-from-memory sequence did not explicitly clear user highlights. Call `ClearHighlights()` when the editing application wants to discard them. `GetLineStartOffset` returns 0 for an invalid row; `GetTextRangeByCoords` uses logical rows/columns. `LogicalCursor`/`CursorOffset` use edit info without preparing any view. `VisualCursor`, and view observations such as the viewport read, can apply due layout/scroll. `SetCursorByOffset` makes scroll due, rather than promising synchronous view preparation. Editor selection and selected-bytes queries use the dedicated non-preparing calls. |
| Placeholder | `SetPlaceholder(StyledText)` copies text and style. Native shows it when the edit document's display extent is zero (including text such as U+200B); a logical newline contributes extent. `new StyledText()` clears the placeholder. Line queries can show placeholder rows, and selection can copy placeholder bytes without inserting them into the edit document. The ABI has no URL span; non-empty links on non-empty placeholder chunks reject explicitly. |

These decisions use `packages/native/include/opentui.h`, `context.zig`, `context-text-abi.zig`,
`context-editor-abi.zig`, `edit-buffer.zig`, `editor-view.zig`, `text-buffer.zig`,
`text-buffer-view.zig` and `syntax-style.zig`, checked against the pinned Core text, view, edit,
editor and syntax-style TypeScript wrappers. No second layout, hit testing, paint, or history model
is introduced. There is no claim of public wrapper parity for unrelated checked ABI functions
(e.g. the multi-document styled batch or higher widget behaviors).

## Experimental extmarks

The OpenTUI 0.8.4 checked ABI has no extmark handle, splice notification, or history-root query.
Its TypeScript controller simulates marks by wrapping public calls. In C#, the lazy controller is
owned by the edit **document** and is shared by all its views. Disposing a view leaves the marks
available elsewhere; disposing the document retires the controller. Its operations use the same
Context owner as text and selection. Query results are copied; `Data` and `Metadata` retain the
application's object references. Type 0 is untyped, other types are registered per document, and
overlapping lookups return marks in ID order. IDs aren't reused when undo restores a snapshot.

- Inserts at a mark's start move it; inserts strictly inside extend it; inserts at its end
  are outside. Deletion trims overlaps and removes fully consumed marks using the deleted range,
  even if a Unicode join gives the document back the same number of cells. Suffix offsets shift
  by the native net width change. Point marks have no occupied cells. Native text, caret stops,
  history and selection remain authoritative.
- ABI 2 has no arbitrary-offset cursor-unit query. Forward Delete and virtual left exits
  use checked range copies and native measurement to resolve their boundaries without moving
  the live caret. The range reader copies whole graphemes even under `WcWidth`, where the
  editor moves by Unicode scalar; those widths are measured individually. Delete therefore
  preserves the native preferred column in its undo checkpoint, even after vertical motion
  has clamped or snapped the visible column.
- A selected replacement uses the ABI's two committed history-step bits. It measures the
  surviving native prefix and suffix together to estimate the intermediate width when both
  steps commit, because that temporary root is not readable. This copies the two surviving
  ranges only for a marked document and a nonempty replacement. The simulation cannot track
  individual byte identities in graphemes that join/resegment at an edit, or precisely recover
  all byte boundaries for partial cursor units and separate zero-width spans. Use whole native
  caret stops as edit and virtual-mark boundaries.
- Mark snapshots attach to accepted native history steps before public edit, selection and
  widget observers run. No-op insertion/deletion and rejected edits don't advance them. Undoing past the first
  observed step has no older mark snapshot; redoing to a tracked step restores its snapshot.
  Setting `Text` clears marks and history, `ReplaceText` clears marks with an undo point, and
  `Clear()` follows the native clear without making a separate undo point. `ClearHistory()`
  retains current marks. Changing tab width clamps the numeric mark offsets to the new end
  and discards the saved mark snapshots; native text history remains available.
- Horizontal caret commands, `SetCursorByOffset`, and visual up/down can skip virtual ranges.
  Coordinate setters, native pointer/selection projection, and explicit selection extension
  still use native stops. View-aware movement honors that view's active selection; direct
  buffer commands have no view selection context. Backspace at a virtual range's end and
  Delete at its start remove the first eligible range in ID order. A leftward correction uses
  the previous checked caret stop from the mark's start, including when a wide cell or tab
  precedes it. A down movement follows overlapping marks and takes their right exit if the left
  exit would return to or behind its origin. Corrections may add a raw cursor invalidation in
  the same batch; reading boundaries does not change caret, selection or history state.
- Styled marks use checked editor highlights. A typed style token must belong to the attached
  table. A different or disposed table does not apply an old mark's token. The controller reserves
  one unused native highlight reference after its first styled mark; raw line/range additions
  and removal by reference can't use that reference. Reprojection leaves manual highlights
  intact. Explicit raw line/all clearing removes the painted highlights, and subsequent mark
  reprojection can paint them again. To remove the marks as well, use the controller.

## Bare links

`StyledText.DetectLinks` accepts visible chunks instead of Markdown source ranges or highlight
groups. It uses the pinned bare HTTP(S) matching and punctuation rules, including balanced
parentheses, and preserves already-linked spans. The `markup.link.label` definition, if supplied,
overlays colors and adds attributes to the detected chunks. Visible text and existing URL escapes
stay intact. Before passing a target to native, the common styled-chunk encoder percent-escapes
C0, DEL and C1 controls for OSC 8; native still owns link IDs, URL length limits and paint.
The HAST-to-styled-text helper is out of scope for #113; no .NET consumer needs it.

## Reproduction

```sh
dotnet tool restore
python3 native/AbiGenerator/toolchain.py
dotnet script --disable-isolated-load-context build.csx -- --native-restore --all-rids
python3 native/TextVerifier/verify.py
python3 native/OwnerVerifier/verify.py
python3 native/BufferVerifier/verify.py
python3 native/SceneVerifier/verify.py
python3 native/SessionVerifier/verify.py
python3 native/FrameVerifier/verify.py
python3 native/AbiVerifier/verify.py
dotnet script --disable-isolated-load-context build.csx -- --native-ci --offline
```

`native-context-text-contract` links the exact production wrappers plus the complete `TextTests`
and `StyledTextTests` suites, low-level tests moved from the input suite, and new Context text/edit
cases. The old sink-only tests (reflecting into a borrowed-pointer/native-string callback and its
private queue lock) are replaced by checked observer, reentry, error, disposal and GC tests.
Scene cases use the shared `SceneHarness` and real native views/nodes. The verifier runs JIT,
trimmed self-contained JIT and NativeAOT, plus the shared real-TTY headless check, without
claiming a public assembly or demo/consumer pass.

### Empty replacement retention (#147)

The old 64 MiB process RSS assertion intermittently reported about 83 MB of growth
on unchanged native/text code. Those samples could not distinguish retained ropes
from managed heap, dispatch, and other process memory. The exact runner RSS source
was not established.

The managed test reseeds and verifies a real painted highlight before **each** empty
replacement (`Text = ""`, `Clear()`, zero styled chunks, and one empty styled chunk).
It checks the empty document, highlight queries, and paint, then appends and draws
truncated text through the same live view. These checks run under JIT, trim, and AOT.

`native/TextVerifier/verify.py` also builds a standalone C probe against the restored
ABI header and a hash-checked copy of the locked 0.8.4 ABI 2 library. Each of the three
ABI call shapes runs in a fresh process on one thread, with one Context, document and
view alive throughout sampling. Both plain managed forms use the same native calls.
The managed encoder drops empty styled chunks; the C probe additionally passes one
empty chunk directly through the ABI. After 256 warm-up calls, the probe samples
after each batch of 1,000 until it reaches 100,000 empty-on-empty replacements.
The 8 KiB budget permits small fixed allocator bookkeeping changes, not sustained
retention: a typical leaked empty rope arena block on every call exceeds it within the
first batch. This bounds retained memory, not allocation churn, and does not use process
RSS or the .NET runtime.

Coverage is **Linux x64 with glibc 2.33+** (`mallinfo2`), specifically the locked npm
release build. The probe needs a C compiler (`cc`, or set `CC`) and glibc headers.
At this pin, `context-abi.zig` selects `std.heap.c_allocator` for the
non-debug, non-test build with `gpa_safe_stats` off. `context.zig` passes it into
`UnifiedTextBuffer`; the plain/styled replacement arenas in `text-buffer.zig` use it as
their backing allocator. Thus `mallinfo2().uordblks` counts live glibc heap chunks and
`hblkhd` covers glibc's malloc-managed mmap chunks. The probe sums only positive changes
in these two counters; it disables glibc tcache and excludes inherited allocator/loader
overrides. It does not cover direct mmap, other allocators, or the debug/test Context
allocator. Upstream `getArenaAllocatedBytes` and `getAllocatorStats` don't measure
these Context arenas.

The negative control builds the same probe with a test-only glibc `free` interposer.
It withholds frees only during the checked empty replacement calls, including retirement
of the old rope arena's backing chunks. It also retains any temporary libc allocations
freed within those calls, so the control is not a count of rope chunks. The gate requires
the same retained-growth check to fail on every path; a setup failure, ABI error or crash
does not count. The normal probe has no interposer. The text workflow still uses the
existing native restore and header checks; the separate large plain-replacement test
and #104's full build/consumer gates are unchanged.

On host glibc 2.44 and Ubuntu 24.04's glibc 2.39, all three locked-library paths had
0 bytes of sampled growth. With the control enabled, the same processes retained
about 352 KB (plain), 672 KB (zero chunks), and 784 KB (one empty chunk) after the
first 1,000 calls and failed the 8 KiB budget. Separately, a scratch ReleaseFast
rebuild that omitted only the retired rope arena's deinit on empty replacement
failed the normal, non-interposed probe on every path (+176,000 bytes after 1,000
calls). The rebuilt library is not used by CI or by the managed tests.

### Observed evidence from #87 (2026-11-21)

Linux x64/glibc, SDK 10.0.114, locked 0.8.4: **30 text cases per mode**, no build/publish
warnings, and real headless TTY isolation in all three modes. Over 600 plain appends, 300
styled replacements with a view, 1,000 large plain replacements, 300,000 empty replacements,
and hundreds of edit replacements (including interleaved insert/undo) ran through the production
wrappers. The event regressions exercise an actual checked callback with a deliberately mismatched
capture identity, not a simulated native provider. Lazy cursor preparation is verified by the
checked call paths and observable logical/visual results; the pinned library exposes no layout-work
counter in this ABI. See `/tmp/opencode/issue87-text-final.log`.

The affected Owner (167 assertions), Buffer (589), Scene (46 cases), Session (177), Frame (57)
and ABI verifier gates also passed JIT, trimmed JIT and NativeAOT, including their respective
headless, stdin-isolation, PTY and ABI checks. `--native-ci --offline` passed with 155 acquisition
assertions, zero fixture HTTP requests, verified locked assets and ABI smoke. Logs are
`/tmp/opencode/issue87-<VerifierName>.log` and `/tmp/opencode/issue87-native-ci.log`.

`dotnet build Bbt.OpenTui.Tests -c Release --artifacts-path <scratch>` and the same command
for `Bbt.OpenTui.Sandbox` passed ABI generation checks but failed full library compilation:
standalone `YogaDimension` and deferred widgets still using legacy overrides and the old editor
sink. Full tests, sandbox runtime/demos, package consumer and full `--ci` were not runnable on
this integration state; [#104](https://github.com/moutansos/opentui-dotnet/issues/104) remains the
cutover gate. The focused text gate neither replaces nor relaxes it.

### PR #145 review follow-up

The focused gate passed **38 cases per mode** under JIT, trimmed JIT and NativeAOT, with
the same headless checks (`/tmp/opencode/issue87-review-text-final.log`). New cases observe
highlight queries and actual paint directly after plain replacement, file load, and clear, and
verify that rejected file loads keep the old text and paint. They cover editor highlight retention,
zero-extent placeholder paint and copy, and the original explicit-color method groups. Retained
disposed wrappers are kept alive across compacting collections to verify subscriber and style
release, including actual BUSY Context close and retry; an abandoned syntax table's native handle
is observed stale after its owner processes the finalizer release.

The three new `TextBuffer` replacement/clear cases fail against untouched `2f97c10`: both
nonempty replacements still paint red, and `Clear()` still reports a highlight. The edit and
placeholder cases pass there as native behavior controls (`/tmp/opencode/issue87-review-baseline-sdI37v/cases.log`).

The existing Owner, Buffer, Scene, Session and Frame gates passed again in all three modes
(`/tmp/opencode/issue87-review-<VerifierName>.log`). The independent parity and lifecycle probes
were also rebuilt against the corrected wrappers and run under JIT; lifecycle passed all 16 cases,
including the original 64 release races, and the parity output confirms both text and editor
highlight behaviors. Logs are under `/tmp/opencode/issue87-review-rerun-x4xMGs/`. No additional
full-library, package, sandbox, or cutover pass is claimed.
