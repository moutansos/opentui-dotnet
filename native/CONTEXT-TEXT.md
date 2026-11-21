# Context text and edit resources — #87

Integration slice only. This uses the checked ABI 2 from OpenTUI 0.8.4,
`d4a2af24ba50636da5f222367f91746a1bf89644`. See [ADR004](../plans/004-native-scene-architecture.md)
and [Context ownership](CONTEXT-OWNERSHIP.md). Text/edit widgets, scene-level selection policy,
the complete sandbox and package/consumer cutover still require their own migration.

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
  Views retain their document for GC. Documents retain an attached `SyntaxStyle` because native
  **borrows** the table. Its explicit disposal detaches it from all borrowers; a live view can
  still draw without it. Setting a different table does not rewrite existing numeric highlight IDs:
  clear/reapply those highlights if changing the table should also change the associations.
- Document destruction **natively** destroys all its views. The managed ledger uses the exact
  Context/slot/generation owning edge and retires these children only on successful native deletion
  (or whole-Context close). Parent-first, view-first, and late/finalizer release don't issue a
  second native destroy. Native bindings to destroyed views are cleared without destroying scene
  nodes. Destroying the Session or a node only unbinds; it does not destroy the view/document.
  Native, not a C# binding registry, rejects binding the same view to two nodes. The internal
  bind/unbind seam is for the upcoming widget migration; callers supply the checked node on its
  owner's turn. Standalone `Draw` is a checked native draw, not scene-geometry emulation.
- `EditBuffer.Changed` replaces `NativeEventSink` and its old name/byte payloads. One static Cdecl
  observer is installed per Context. The callback only copies the event selector for the exact
  active edit handle (including generation), inside the native callback phase. No delegates,
  edit resources, or subscriber tables are rooted by that callback. There is no `Drain` API and
  no application code runs in the callback. The owner delivers after native returns, in native
  event order, including separate cursor/content/history-cursor invalidations. Same-document
  reentry executes the edit synchronously and appends notifications behind the current batch;
  independent documents can notify within the reentrant turn. These signals do not snapshot
  the text or caret. Accepted edits are not rolled back if an observer throws; other eligible
  subscribers are attempted and failures surface at the post-native dispatch boundary. Disposal
  or a posted release stops further delivery from the affected resource, but it cannot interrupt
  an executing handler. Already admitted work can settle while Context close rejects new work.
  Do not synchronously join the owner from a handler.

## Native behavior and C# adaptations

| Surface | Contract |
| --- | --- |
| `TextBuffer.Text`, `Append`, `SetStyledText`, `LoadFile` | Checked calls own the copy. `LoadFile` reads UTF-8 bytes (no managed transcoding/BOM stripping) before uploading, like pinned `text-buffer.ts`; invalid input leaves native text unchanged. Plain assignment and styled chunks reject malformed UTF-16; append and editor string inputs retain .NET UTF-8 replacement fallback. Logical line breaks read back as LF. A zero-chunk styled replacement clears text and highlights. |
| Registry | In `context.zig`, `textBufferAppend` flattens native append registrations when out of slots, costing periodic full-document copies (quadratic total bytes for a long steady append stream). Plain/styled replacement reuses the reserved slot and reclaims append allocations; `edit-buffer.zig` reuses the owned replacement slot, or appends to the editor add-buffer for undoable replacement. No managed 255-slot limit or retained UTF-8 inputs; allocator, checked text size and history/storage limits still apply. |
| Links/named styles | `ot_styled_text_chunk` carries checked packed colors, base attributes and URL offsets. Native omits empty or >512 UTF-8-byte URLs and zero-width linked chunks. Styled runs do not write to the attached table. `Cell.LinkId` names a **live, Context-local** URL; copy it with `ResourceContext.GetLinkUrl` while native text/surface retains it. A `CellFrame` does not preserve native ID lifetime, and IDs are not portable across Contexts. Style resolution returns a table token or null, not a color definition. |
| Coordinates | Range, selection, cursor and line-start offsets count display columns plus one per logical newline; global highlights and `TextBuffer.DisplayLength` exclude newlines. Line highlights are line-local columns. Ranges include whole intersected native graphemes. The .NET conversion helpers use `StringInfo` boundaries and a same-Context native **text** prefix (not edit measurement); right-biased reverse snapping is unchanged. Checked editors render C0/DEL as two cells and C1 as four (except tab/CR/LF retain their meaning); standalone text isn't a control-notation estimator for edits. |
| View options and selection | `SetTextAlign` and `SetFirstLineOffset` are native text-view commands; the latter reduces the first wrapped row's budget, not a managed padding transform. Document `Select` is half-open. Local methods use viewport-local cells and virtual rows. Cell occupancy includes both endpoints of a nonzero drag, boundary occupancy excludes the ending boundary, and a stationary cell press copies nothing in either mode. Updates preserve the original native anchor if one exists. The native owner resolves alignment, wrapping and scroll offsets. |
| Edit commands and cursor | `Text` clears history; `ReplaceText` creates an undo point and resets the caret. `GetLineStartOffset` returns 0 for an invalid row, like upstream; `GetTextRangeByCoords` uses logical rows/columns. `LogicalCursor`/`CursorOffset` use edit info without preparing any view. `VisualCursor`, and view observations such as the viewport read, can apply due layout/scroll. `SetCursorByOffset` makes scroll due, rather than promising synchronous view preparation. Editor selection and selected-bytes queries use the dedicated non-preparing calls. |
| Placeholder | `SetPlaceholder(StyledText)` copies text and style, appears only on an empty editor, and `new StyledText()` clears it. The placeholder ABI has no URL span; non-empty links on non-empty placeholder chunks reject explicitly. Line queries may show placeholder rows. |

These decisions use `packages/native/include/opentui.h`, `context.zig`, `context-text-abi.zig`,
`context-editor-abi.zig`, `edit-buffer.zig`, `editor-view.zig`, `text-buffer.zig`,
`text-buffer-view.zig` and `syntax-style.zig`, checked against the pinned Core text, view, edit,
editor and syntax-style TypeScript wrappers. No second layout, hit testing, paint, or history model
is introduced. There is no claim of public wrapper parity for unrelated checked ABI functions
(e.g. the multi-document styled batch, extmarks, or higher widget behaviors).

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

### Observed evidence (2026-11-21)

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
