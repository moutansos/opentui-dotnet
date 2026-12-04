# Native text tables — #118

Target: OpenTUI **0.8.4** (`d4a2af24ba50636da5f222367f91746a1bf89644`), checked
Context ABI 2. The pinned `TextTable.ts`, `text-table-width.ts` and table fixtures define
the width and copy policies. See the [public table guide](../Bbt.OpenTui/Renderables/README.md#styled-text-tables),
[ADR004](../plans/004-native-scene-architecture.md), [text nodes](CONTEXT-TEXT-NODES.md),
[recorded paint](CONTEXT-PAINT-HOOKS.md) and [scene selection](CONTEXT-SELECTION.md).

- Each cell is a private native box and a checked bound text view in the table's Session.
  Native Yoga places rows and cells. A measured leaf in each row supplies the row's
  natural size to Yoga from checked text measurements at the fitted widths, even for a
  measure-only solve. Its provider only reads native state; preparation applies fitted
  widths to the native cell boxes. The managed fitter consumes native display-column measurements
  and supplies a sizing policy; native wrapping and viewport preparation own the text.
- Border spacing and cell padding are native Yoga styles. A scoped `GRID` recording
  uses boundary coordinates observed from the prepared native rows and cells. The scene
  runs the native text bodies and owns clipping, opacity, Z order, and hit eligibility.
  The table reserves its own internal flex direction, wrapping, child alignment and
  overflow styles. Its public layout sets the requested size, placement, margins and
  outer padding. An empty table has no grid and takes up only explicitly reserved space.
  A row keeps its one-column minimum when the outer borders exhaust the width; the
  scene still clips the result to the requested table bounds. During frame preparation,
  the fitted paint budget comes from the native rounded grid extent. A fractional
  placement can change that budget by one cell from the initial measurement; the fit
  feeds back into native row measurement before paint. If `MeasureLayout()` cached a
  row height at a different provisional budget, the next preparation revalidates the
  native measurement even when the rounded width and column placements stay the same.
- `Content` takes immutable `StyledText` cell snapshots. A replacement prepares a
  detached grid before replacing the accepted one. The table also replaces its owned
  views on a wrap-mode change. Either replacement cancels the current gesture, and the
  old grid is detached and its resources are released before notifying selection
  subscribers. Fitter, padding and resize changes preserve completed native ranges;
  active cell projections resolve against the next presentation. The private parts do
  not appear as public children, event targets or writable views. Table reads return
  an empty selection during an accepted replacement or in-progress retirement; previously
  returned snapshots remain valid. A checked hit on any
  visible part resolves to the table; a selection start also requires an actual cell
  box or its text view. Border lines and gaps are ineligible starts.
- Native text views determine cell ranges and copied bytes. A gesture remaining within
  one cell uses the coordinator's native Cell, Word or Line behavior. The accepted
  press retains the anchor cell and native directed offset in a private, unbound view
  of the same document. Scrolling may remove its hit, and reflow may move its glyph;
  neither operation retargets the anchor. Focus still uses presented native hits. After leaving
  that cell the anchor cell is selected in full and other cells use native local Cell
  coordinates. A drag may extend through blank viewport cells; outside the viewport
  and over unrelated nonselectable widgets the coordinator retains its usual scope and
  scroll policy. Table copy omits blank fields, borders and soft-wrap separators. The
  per-cell display-column ranges live on `TextTableRenderable`; the coordinator's
  document-offset `Set` and `Ranges` retain their ordinary text/editor meanings.
- Colors, styles and wrap/fitting options are typed. Nullable selection colors use the
  native text-view defaults, and changing them affects the next projection. Individual
  padding and gap values are bounded, and the full intrinsic width and the maximum
  wrapped height must fit Yoga's exact whole-cell point range. Horizontal point layout
  constraints and the grid width are capped at 16,777,216 cells; if larger percentage-based
  constraints make the outer layout wider, excess width does not extend the grid. Both grid
  axes must also fit the Context's checked grid limit.

`TextTableRenderableTests` use the shared hosted headless driver and the real checked
renderer. The `FrameVerifier` source-links these tests and runs the actual sandbox demo
in JIT, self-contained trimmed JIT and NativeAOT. Run the full gate with
`dotnet script --disable-isolated-load-context build.csx -- --ci`.
