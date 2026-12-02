# Native scene text — #97

Target: OpenTUI **0.8.4**, `d4a2af24ba50636da5f222367f91746a1bf89644`, checked
Context ABI 2. See [ADR004](../plans/004-native-scene-architecture.md), [scene
nodes](CONTEXT-SCENE-NODES.md), [text resources](CONTEXT-TEXT.md) and [headless](CONTEXT-HEADLESS.md).

```csharp
using Bbt.OpenTui.Text;
using static Bbt.OpenTui.Text.StyledText;

TextRenderable text = new(context)
{
    StyledContent = Compose($"{Bold(Fg("brightCyan", "Ready"))} · {Link("https://opentui.com", "docs")}"),
    TextAlign = TextAlign.Center,
};
context.Root.Add(text);

using TextBuffer document = new(context.ResourceContext, context.Session.WidthMethod) { Text = "one\ntwo" };
using TextBufferView view = document.CreateView();
using TextBufferRenderable bound = new(context, view) { WrapMode = WrapMode.Word };
context.Root.Add(bound);
// After a completed layout, extents use the observed native viewport:
ILineInfoProvider gutterSource = bound;
IReadOnlyList<uint> sources = gutterSource.GetLineSources(0, 8);
```

## Ownership, options and observations

- `TextRenderable` uses `OT_SCENE_TEXT`: one native Yoga leaf, document and view.
  `TextBufferRenderable` uses `OT_SCENE_TEXT_VIEW`: the public constructor borrows
  the supplied `TextBufferView` from the exact Context. Binding does not reset compatible options.
  Native rejects multiple bindings, including across Sessions. The protected
  constructor for subclasses creates/owns a document and view, and starts with word
  wrap. Deleting a bound node or its Session unbinds but does not dispose a borrowed
  view; disposing the view or document also unbinds the node and retires the view's
  registration as applicable. Explicit reads requiring a retired view reject;
  the surviving node has no text body. Node teardown releases an owned document's
  view through its checked owning edge. Binding and private resource setup finish
  before publishing the node to the scene. A rejected constructor retires the fresh
  node and releases resources acquired for it, without calling subclass cleanup.
  The original error is preserved; independent cleanup failures are reported with it.
  No finalizer calls native.
- `TextFlowRenderable` is the common scene-text surface. `TextAlign`, `WrapMode`,
  `Truncate`, tab markers and styling all use checked native operations. The bound
  facade reflects the accepted public document/view options, including direct writes
  to those resources, and document defaults apply across views. When editing a
  public document/view **directly**, group writes in a UI-owner turn and call
  `RequestRender()` on the relevant host/node to schedule delivery; native invalidation
  is not a managed frame-queue notification. Facade writes schedule the frame.
- Natural size, wrapping and truncation are native. Scene preparation chooses
  the viewport from the **border box**, and paint starts at its origin. To inset
  text, wrap it in a padded `BoxRenderable`; do not set padding on the text
  itself expecting the painted content origin to move. `Truncate` is native middle
  truncation (`...`); use `WrapMode.None` for a one-row preview. `TabIndicator`
  accepts a `Rune?` (zero/null hides it); an optional tab color can be reset through
  `SetTabIndicatorColor(null)`.
- The ABI has no arbitrary-width measure or tab-width setter for **owned scene
  text**. Its tab width is two, and its size can be observed under an actual scene
  constraint (`Bounds` after a completed layout, or a checked layout observation).
  Use a **bound view** when custom `TabWidth` or `MeasureText(width, height)` is
  required. Bound measurement calls the checked view API; zero width is intrinsic,
  and the pinned native measurement currently ignores height. No second view or
  temporary document is used to approximate owned layout.
- `Content` remains the original concatenated inline string; `PlainText` is
  the native document copy and normalizes CR/LF/CRLF to LF. `TextLength` is the
  total **unwrapped display columns** including expanded tabs, excluding logical
  line breaks. It is not UTF-16, bytes, scalar count or grapheme count. Logical
  `LineCount` includes the empty trailing row after a final newline. `VirtualLineCount`
  includes all wrapped rows, not merely viewport-visible rows. `TextLineInfo`
  starts are document-global columns with **one position per logical newline**;
  widths and starts are not shifted by alignment or scroll and describe logical
  line layout, not the replacement ellipsis cells. `SourceLine` and `WrapIndex`
  are zero-based. All queries return owned copies and never solve Yoga; view queries
  may prepare native line data at the current viewport. Owned text uses the Session's
  width method at node creation; a bound view uses its document's width method.
  `GetLogicalLineInfo()` reads all virtual rows. `GetLineInfo()` reads the visible
  window (for owned text, from the observed paint height and accepted vertical offset). The [gutter](../Bbt.OpenTui/Renderables/README.md#line-number-gutter)
  uses `ILineInfoProvider`: `GetLineInfo(startLine, lineCount)` and `GetLineSources(startLine, lineCount)` index **virtual**
  rows independent of scrolling, requires nonnegative arguments, and copies only
  the bounded window; zero count or a start past the end returns empty.
- `ScrollWidth` is the longest unwrapped line in display columns; `ScrollHeight`
  is the total virtual row count. `MaxScrollX/Y` are nonnegative extents minus
  observed viewport size, within the ABI coordinate limits. Horizontal facade
  scroll is disabled for wrapping or truncation, which also resets the horizontal
  offset on transition. Values are accepted logical positions (`double`); native
  paint truncates fractions toward zero. Setters clamp against the current native
  observation, reject nonfinite input, and don't cause a solve. Set after a prepared
  frame for current wrap metrics; `MeasureLayout()` alone only solves Yoga. A resize
  or content edit doesn't automatically reapply an accepted offset: use `ScrollTo`
  to clamp both axes again. For a bound
  view, ABI 2 has no offset-only command: the wrapper sends the current copied
  `PAINT` dimensions along with offsets and native remains responsible for sizing
  on scene preparation. At this pin, native paint applies `viewport.x` even when
  wrapping, while wrapped local selection ignores it. A scene-bound view therefore
  requires `X = 0` when wrapped or truncated. Direct `SetWrapMode`, `SetTruncate`,
  `SetViewport`, and initial binding reject incompatible combinations with
  `InvalidOperationException` before submitting a native mutation; reset X first.
  Standalone view behavior is unchanged. This policy follows the accepted binding's
  exact checked identity, including unbind, replacement and node/Session retirement.
  Compatible repeated bound mode writes are no-ops, including direct writes.
  The facade clears X **before** enabling wrap or truncation, on one owner turn.
  ABI 2 requires separate calls: a rejected offset record does not change the mode;
  an accepted offset remains applied if a later command fails. There is no cached
  geometry or viewport-resize loop.
- `SelectionBackground`/`SelectionForeground` are typed nullable colors for
  the next explicit local set/update. A null background selects native reverse
  colors and ignores `SelectionForeground` on both paths; `Color.Transparent`
  is an explicit background, not this reverse-color request. Changing those values
  alone does not remap/recolor an active range. ABI 2 has no color-only operation
  for owned text, and replaying
  local coordinates after scrolling could move the focus endpoint. Coordinates
  to `SetLocalSelection` / `UpdateLocalSelection` are viewport-local cell columns
  and virtual rows; native handles alignment, wrap and scroll. Cell occupancy
  includes the endpoints of a nonstationary drag; a stationary cell press copies
  nothing but can store an anchor. The reported range is half-open and counts each
  newline as one position. UTF-8 extraction includes native grapheme boundaries.
  `UpdateLocalSelection` retains the document anchor. Text leaves do not add a focus
  scope or auto-claim input; standard `Focusable`/focus, presented hits and scoped
  #91 recording hooks remain unchanged. [Scene selection](CONTEXT-SELECTION.md)
  describes the later cross-widget and editor input integration.

## Styled edits and native invalidation

`Compose` is an interpolated string handler: literals and ordinary formatted values
become plain chunks; interpolation of `StyledChunk` or `StyledText` retains styles.
`Bold`, `WithAttributes`, `Fg`, `Bg` and `Link` return new chunks and can be nested.
`Color.FromName` is the shared **named-color-only** part of #103 needed here: exact
pinned Core palette names/aliases, ordinal case-insensitive in effect, true transparent
alpha, no ANSI intent inference or unknown-name fallback. It throws for unknown names.
Hex/ANSI/default intent/HSV and drawing expansion remain #103. No second palette or
native ABI change is needed.

Inline nodes remain owned content/style metadata, not scene children. #89 staged
property flush, native acceptance before tree publication, destination-first cross-flow
uploads and compensation/retry remain in place. Attached edits upload synchronously;
`TextNode.IsDirty` is a detached chunk-cache observation, not a delayed frame upload.
Native prepares the concatenation as one flow even when a cluster crosses chunks.
Styled highlight ranges retain pinned independently measured chunk widths (the presence
of a combining mark at a boundary need not allocate a separate styled cell). #87 link
and range lifetime rules still apply.

Pinned `context.zig:sceneSetText{,Options}`, `textResent`, `textResourceChanged`,
`textBufferSet{Text,StyledText,Defaults}` and `textViewCommand` distinguish preparation
from Yoga. Paint choices (colors, attributes, alignment, selection, scroll, truncation,
tab indicator) don't dirty Yoga; wrap and tab **width** can. Styled replacement with
identical stored bytes can rebuild the rope and prepare a view, but does not dirty Yoga.
Native compares the input registration (`holdsBytes`), not semantic equality, and uses
byte size/count (including normalized newline effects). **Different bytes**, including
equal-width `old` → `new`, invalidate the native measure leaf. The checked ABI has no
size-equivalence hint. The gate asserts that real distinction using last-presented
`yoga_solves`, damage bands under VERIFY, and actual styled cells; it does not promise
zero preparation work or infer it from unchanged dimensions. No managed width estimator
or geometry cache is used to suppress an ABI-required solve.

## Comparison and verifier

`python3 native/FrameVerifier/verify.py` runs the six source-linked
`StyledTextRenderableTests`, focused facade cases, and both actual sandbox demo builders
via the shared hosted driver (VERIFY) and actual `DemoHost.Run` (native headless). The
demo checks cover initial frame equality between those two paths and scripted updates and
truncation. The existing Unicode golden remains unchanged. The old text-on-padding test
uses a padded parent instead; the old custom owned-tab test is split into native owned-tab
wrap/marker and bound-view tab-width coverage.

At 80×24, comparing all 1,920 captured cells (UTF-8, foreground/background packed
channels, attributes including link bits and continuation flags) against legacy `main`
`f8ab1c8` with its matched 0.5.11 library, **styled-text** is cell-identical. In **text-nodes**
only row 8 (zero-based) differs: the tab marker stays in column 1, the `return` shifts
from column 5 to column 3, and columns 40–41 become unstyled background. The changed
39 cells are all on that row; no other visual change was observed. The demo retains the
single inline flow rather than faking four-cell tabs with spaces or creating a second
view. Logs and captures: `/tmp/opencode/issue97/demo-cells-diff.log` and
`{legacy,native}-*` in that directory. Use `FrameVerifier --text-demo-snapshot <demo>`
to dump the real headless sandbox snapshot for comparison.

## Observed results

Linux x64/glibc, SDK 10.0.114, locked 0.8.4 ABI 2:

- **275** FrameVerifier cases per mode (JIT, trimmed self-contained JIT, NativeAOT),
  including six source-linked `StyledTextRenderableTests`, five facade cases, two
  sandbox demo checks and unchanged Unicode golden checks. Real headless TTY,
  sandbox drag PTY, host transport, terminal lifecycle and parser startup checks
  passed in all three modes. `FrameVerifier-release.log`.
- **48** SceneVerifier cases and **38** TextVerifier cases per mode, plus headless
  TTY isolation. The three locked-library empty replacement probes each completed
  100,000 operations at zero retained growth; all three negative controls failed
  the 8 KiB budget as required. `SceneVerifier-release.log`, `TextVerifier-release.log`.
- Buffer (**589**), Owner (**169**), Session (**177**) assertions per mode;
  Session also passed real output PTY and untouched-stdin checks. The ABI gate
  passed its 270 functions/94 records, standalone Yoga/callback and loader-negative
  checks. `BufferVerifier.log`, `OwnerVerifier.log`, `SessionVerifier.log`, `AbiVerifier.log`.
- Offline acquisition/ABI-version smoke passed: **155** acquisition assertions,
  zero fixture HTTP calls. `native-ci.log`.

Logs above are in `/tmp/opencode/issue97/`. Full `Bbt.OpenTui.Tests` and
`Bbt.OpenTui.Sandbox` builds reached generated ABI validation and stopped in library
compilation at the pre-existing `YogaDimension`/`NativeEventSink` types and unmigrated
editor/scroll/select/slider overrides (`full-Tests.log`, `full-Sandbox.log`). The full
test assembly, full sandbox/interactive text-demo PTY, `--ci`, package and consumer
gates were not run; #104 remains unchanged. This focused gate does not substitute for them.

### PR #154 ownership review follow-up

Four added FrameVerifier regressions reproduce against `f8fcfbe`: incompatible
preconfigured offsets were accepted, an invalid offset reset still changed the mode,
and both duplicate borrowed binding and owned setup failure invoked subclass cleanup.
The fixed tests use native paint/selection, a real checked viewport rejection, a real
duplicate `OT_CONTEXT_BUSY` bind and a staged-property rejection. They also verify
retained zero Yoga work for repeated valid modes and compare native reverse-color cells
on both text kinds. The TextVerifier binding case covers restriction removal on
explicit unbind, replacement, and Session retirement. No allocator or cleanup fault
injection is claimed.

JIT, trimmed self-contained JIT, and NativeAOT each passed **279** FrameVerifier,
**48** SceneVerifier, and **38** TextVerifier cases on the locked pin. The final
matrix passed all applicable TTY/PTY checks; one earlier NativeAOT host protocol
PTY run failed and passed on retry with the same binary. Session (**177**), Owner
(**169**), and Buffer (**589**) assertions per mode, the ABI gate, and offline
native CI (**155** acquisition assertions, zero fixture HTTP requests) also passed.
Logs: `/tmp/opencode/issue97-review-fix/`.
