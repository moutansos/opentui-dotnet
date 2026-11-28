# Decision: imperative application API and compatibility contract

Tracks [#35](https://github.com/moutansos/opentui-dotnet/issues/35), updated at the
[#104](https://github.com/moutansos/opentui-dotnet/issues/104) cutover. This is the
managed contract for 0.2, with [ADR004](004-native-scene-architecture.md) governing
native ownership, architecture and later parity scope. The
[runtime](../Bbt.OpenTui/Runtime/README.md) and
[renderable](../Bbt.OpenTui/Renderables/README.md) guides contain current examples;
the original [design examples](examples/imperative-api.md) are historical.

## 1. Reference and boundaries

The fixed behavioral reference and native pin are OpenTUI **0.8.4**, commit
[`d4a2af24ba50636da5f222367f91746a1bf89644`](https://github.com/anomalyco/opentui/tree/d4a2af24ba50636da5f222367f91746a1bf89644),
checked Context ABI **2**. The matching header and source are binding authority;
Core's `Renderable.ts`, `renderer.ts`, `NativeScene.ts`, `NativeSession.ts`,
`lib/KeyHandler.ts` and individual widgets are behavioral references. The managed
library is imperative, with typed C# events, tasks and explicit ownership.
See the [migration guide](../MIGRATION-0.2.md) for the 0.5.11 comparison.

## 2. One application model

```text
CliRenderer: scheduling, input policy, transport and shutdown
  RenderContext: persistent identities, logical children, focus and event policy
    ResourceContext: one dedicated native owner and dispatcher
      NativeSession: native scene, layout, clipping, paint, scroll and presented hits
```

`host.Root` is `host.Context.Root`. Construct widgets with the same `RenderContext`,
then attach using `Add` or `InsertBefore`. Mutate properties and request invalidation
on retained identities. Custom wrappers can use `Mutate`/`Read`, derive from
`Renderable` and opt into `RenderSelf(RecordingSurface)` for custom bodies. The
native scene remains the sole layout and rendering authority. A frontend must use
the same tree, dispatcher, focus and input behavior. Standalone `LayoutTree` owns
an isolated native Yoga config and cannot attach to a scene.

## 3. Ownership and lifetime

| Resource or operation | Ownership and observable effect |
| --- | --- |
| `new CliRenderer(width, height)` or `CreateTerminal()` | Constructs one owned Context/Session/scene. Terminal mode setup, input and initial rendering wait for the run. |
| `new CliRenderer(renderer, context)` | Borrows both, requiring exact Session identity. A `Renderer(context.Session)` borrows the matching backend. |
| `new CliRenderer(renderer)` | Uses the renderer's canonical scene, also borrowed. |
| `Add` / `InsertBefore` | Attach/reorder/reparent within the scene. Ownership does not transfer. Invalid indices, cycles and foreign contexts fail before logical mutation. |
| `Remove` / `Dispose` | Remove detaches; the scene still owns detached nodes. Renderable disposal recursively destroys a subtree, invalidates its identity and releases registrations. |
| Documents, style tables, buffers and views | Explicit same-Context ownership; dependent views retain their document. Dispose borrowers before their owner. |
| Drawing capabilities | Recording slots and drafts are bounded capabilities. Copies of presented pixels/text/color are owned snapshots and survive native retirement. |

The host runs once. `RunAsync` acquires execution before returning, so dispatch
can be submitted immediately. `Post`/`InvokeAsync` reject before a run and after
shutdown. `Stop` is thread-safe and nonblocking; calls before a run are a no-op.
Stopping cancels unstarted invocations, discards unexecuted posts and joins input.
`DisposeAsync` stops/joins and releases owned resources; it also works before
startup and is idempotent. Observe failures on `RunAsync`.

An owned terminal run waits for native close/restoration delivery before releasing
the raw input lease, or cancels on lost transport. Suspend/resume within an active
run is explicit. A stopped memory/borrowed scene can be reused with the same Session;
the owned terminal run is final once it has acquired native terminal setup. Keep
borrowed resources alive through shutdown; concurrent low-level frame submission
against an active host is rejected.

## 4. Dispatcher and callback contract

The persistent Context owner is the UI thread, including setup and after-run
toolkit notifications. Framework calls marshal accepted reads/mutations together
with their synchronous notifications. Use one logical caller during setup and
dispatch compound operations and custom application state; arbitrary custom
fields and constructors are not marshaled automatically. Do not hold application
locks across synchronous dispatch. `Children` is a membership snapshot.

`Post` is FIFO, including on the owner. `InvokeAsync` queues off-owner and runs
inline on-owner. A failed invocation faults its task; an unhandled post or runtime
event/input/startup/paint failure faults the run after cleanup. Accepted changes
are nontransactional, and separate cleanup failures are retained. Callbacks
are synchronous: perform async I/O separately, dispatch copied results, and
join shutdown outside callbacks. Owner callbacks may call `Stop`.

`CheckAccess` describes the persistent owner; host controls such as `Resize` and
`CaptureFrame` also require a run. Invocation completion acknowledges execution,
not presentation. Capture returns the last presented frame; await the
presentation endpoint when asserting the result of an update.

## 5. Layout, coordinates and frame phases

`LayoutOptions` is one immutable complete requested style. Using `with` copies
unchanged fields; a fresh value resets omitted settings. Native properties flush
in order with accepted-prefix error reporting. The renderer sizes the root. Use
`GetLayout` for checked native observations, `MeasureLayout` for an explicit solve
and `Bounds` for the absolute completed paint box. Getters do not run Yoga.

| Quantity | Unit and origin |
| --- | --- |
| Scene bounds, drawing and pointer position | Zero-based terminal cells; X right, Y down. Bounds are half-open absolute frame rectangles. `LocalPosition` is relative to the recipient. Scroll offsets name content cells. |
| Terminal cursor controls | One-based terminal coordinates at the checked Session boundary. |
| Layout style and standalone Yoga | Points, percentages, auto or undefined where allowed; standalone geometry and computed edges retain their floating-point values. |
| Text | Managed UTF-16 strings and native UTF-8 bytes are different from extended grapheme clusters and display columns. |
| Editor and selection | Logical row and display column, flattened native display offsets and separately viewport-relative visual cursor/rows. Ranges are half-open. Input length counts grapheme clusters. |

Host frame callbacks and live leases drive invalidation before an attempt. Native
frame steps choose `UPDATE`, `RESIZE`, `LAYOUT_CHANGED` and `SCROLL` work; Yoga may
already have solved before updates. Updates run at most once per node per attempt.
Additional rounds run within fixed limits; callback order across nodes is not
promised. Preparation can mutate; measurement allows only reviewed read-only
queries with callback failure reported after native returns.

During `RECORD`, slots expose prepared bounds, inherited clip and opacity. Native
plays before/self/after per node before descendants. Direct mutation, disposal,
readback and recursive rendering are forbidden in recording. `RequestRender`
targets a future frame; checked scoped retirement may remove a live same-Session
node or an independently owned same-Context compose buffer with cleanup after
the attempt. Use an owned surface for read-modify-draw.

`DONE` produces a draft but does not publish hits or capture. `FrameAttempted`
observes the typed commit result (`Rendered`, `Pending`, `Skipped`, `Failed`);
`FrameRendered` observes presentation only. `FrameSubmission.Presentation` waits
for output acknowledgement. Skipped/failed/cancelled drafts do not replace
presented observations. `RenderContext.Paint` has no arbitrary buffer traversal
replacement; use a Session frame and qualified drawing/copy operations.

## 6. Typed events, focus and defaults

Publish typed `EventHandler<T>` payloads, with the publisher as sender. Handlers
are synchronous on the owner in subscription order. State notifications carry
snapshots; input events carry a snapshotted target and independent, monotonic
`PreventDefault` and `StopPropagation` decisions. Paste uses owned bytes and text,
including one logical bracketed paste; legacy terminals cannot synthesize key-up.

1. Snapshot keyboard/paste listeners and the original focused identity at entry.
   Run host handlers first, then the original target if still eligible and focused.
   Keyboard/paste does not bubble to ancestors. Pointer events use the presented
   native hit result or capture and may bubble through ancestors.
2. Revalidate after each callback. A changed focus does not reroute the in-flight
   event. Detached/disposed/hidden identities may not receive later delivery.
3. Execute default actions only for an eligible target whose stage was reached,
   unless prevented. Stopping propagation does not prevent a default already
   reached; preventing default does not suppress user listeners.

Focus moves synchronously on the owner. Hiding, detaching, disposal and becoming
unfocusable clear eligibility and registrations. Reattachment does not restore
focus. The state is stored before blur commit, `LostFocus`, `GotFocus`, then host
`FocusChanged`. Reentrant transitions wait and revalidate. Disposal does not
submit or blur-commit a form. `InputRenderable` normalizes one line, truncates at
grapheme boundaries and exposes `ValueChanged`, `ValueCommitted`, `Submitted`.
Enter commits changes before submission; ordinary blur commits changes without
a minimum-length gate. Select and TabSelect have separate effective-change and
activation events with typed option values. Tab traversal is application policy.

## 7. Supported subset

See the maintained [upstream parity table](../Bbt.OpenTui/Renderables/README.md#upstream-parity)
for implemented, deferred and excluded surfaces. In particular: the managed
terminal parser remains default after [comparison](../native/CONTEXT-INPUT.md),
standalone Yoga is independent of hosted layout, and the pinned editor caret
clipping limit ([#156](https://github.com/moutansos/opentui-dotnet/issues/156))
is distinct from clipping cells and hits.

## 8. Verification

Use the production wrappers and shared `HostedRuntimeDriver` to assert geometry,
input and presentation with a manual clock. `dotnet script build.csx -- --ci`
also exercises the production sandbox, terminal PTY and the actual package in
JIT, trimmed, single-file and NativeAOT configurations. See the
[native guide](../native/README.md) for acquisition, focused gates and release
checks. Follow ADR004 for exact-pin or public contract changes.

### Legacy test contract replacements

The full suite keeps assertions at the production boundary. These earlier
integration changes replaced tests of superseded mechanisms; the linked
contracts give the reason and the corresponding native-observation coverage.

| Superseded assertions | Replacement and evidence |
| --- | --- |
| Managed update-before-Yoga order, fixed follow-up and synthetic skipped commits | [#90](../native/CONTEXT-FRAMES.md#tests-and-limits): `LifecycleTests` asserts native preparation and layout limits, `FrameSchedulingTests` drives real output pressure, dirty retry and callback order. |
| Readable borrowed hook framebuffer; manual hit regions and presented managed grid | [#91](../native/CONTEXT-PAINT-HOOKS.md) checks expiring recordings, unchanged presentation on failure and `BufferedRenderable` readback in `RecordedPaintTests`; [#92](../native/CONTEXT-INTERACTION.md) checks resize, skipped commits and presented native hits through `PointerRoutingTests`/`RendererTests`. |
| Old string/byte event sink and faults in its private lock; retained UTF-8, 255-slot exhaustion and document-local style IDs | [#87](../native/CONTEXT-TEXT.md) covers callback copy, failures, reentry, release and GC in `EditEventTests`/`TextRetirementTests`; `LayoutAndEventTests` exercises the typed optional sink. `TextTests` checks copied bytes under compaction; `StyledTextTests` checks native append flattening, live view ellipses and style-table identity. |
| RSS as an assertion about empty rope retention | [#147](../native/CONTEXT-TEXT.md#empty-replacement-retention-147): `EmptyReplacementsClearHighlightsAndKeepTheViewUsable` keeps paint/retention-observable behavior, and the isolated C allocation probe includes an actual failing negative control. |
| Managed text/editor padding, tab measurement and lifecycle event drains; old per-column split of an editor emoji | [#97](../native/CONTEXT-TEXT-NODES.md) uses native origin/padded-parent/cell and tab reflow assertions; [#98](../native/CONTEXT-EDITORS.md) observes owner-turn notifications, final constrained values and rejection/redo through the actual native grapheme boundaries. |
| Managed slider/offscreen or option text fitting | [#99](../native/CONTEXT-SLIDERS.md) checks native half-cell, opacity and clipping in `SliderRenderableTests`; [#101](../native/CONTEXT-OPTION-WIDGETS.md) checks native signed clipping, parent padding, wide glyph fit, windowing and opacity in the two option test suites. |
| Scrollbox surrogate part reparent/disposal, artificial two-axis following and managed gutter probes | [#100](../native/CONTEXT-SCROLLBOX.md#native-scrolling-policy-and-limits): parts are native observations; tests cover typed parts/real content membership, one-axis following on growth/resize, current-viewport gutters, focus/capture and disposal. The pinned previous-gutter behavior is explicit. |
| Text selection projected through managed padding and scroll part nodes | [#102](../native/CONTEXT-SELECTION.md) observes native continuation cells/ranges at the actual paint origin, plus traversal, culling and offset tests through the native scroll subtree. |
| Deferred backend factory, root paint callback, and dispatcher-return-as-capture tests | [#104](https://github.com/moutansos/opentui-dotnet/issues/104) uses the production input seam, a custom child hook and presentation completion, retaining startup/reader/restore/failure/boundary checks in `CliRendererTests`. The [migration note](../MIGRATION-0.2.md#pinned-limit-and-test-baselines) records the golden and padding evidence. |
