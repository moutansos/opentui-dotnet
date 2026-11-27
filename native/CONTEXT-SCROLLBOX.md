# Native scroll box — #100

OpenTUI **0.8.4**, commit `d4a2af24ba50636da5f222367f91746a1bf89644`, checked
Context ABI 2. The public API and migration examples are in the
[renderables guide](../Bbt.OpenTui/Renderables/README.md#scrollbox). See
[ADR004](../plans/004-native-scene-architecture.md), the [frame driver](CONTEXT-FRAMES.md),
[scene nodes](CONTEXT-SCENE-NODES.md), [interaction](CONTEXT-INTERACTION.md) and
[standalone controls](CONTEXT-SLIDERS.md) for ownership and admission.

## Tree, geometry and admission

- At this pin there is no distinct create-node kind named `OT_SCENE_SCROLL`.
  `ot_scene_set_scroll` configures an empty `OT_SCENE_BOX` before the managed
  object is registered. Native keeps the viewport and content Yoga nodes, scroll
  range/offset, clip, fills, gutters, paint and hits. Only application children are
  scene children, and their logical parent is the `ScrollBoxRenderable`.
- `Wrapper`, `Viewport`, `Content` and the two bars give typed configuration and
  observations. The content facade delegates tree operations to the box. A part
  cannot be moved, focused, subscribed to ordinary renderable hooks, captured or
  disposed independently. Owned bars cannot override native metrics, thumb
  sizing, or arbitrary track layout. `Layout` fixes the outer flow as a row;
  `Content.Layout` stages checked `OT_STYLE_CONTENT` records. Root padding
  forwards to the content, since native reserves the outer padding for gutters.
  Actual viewport padding is configured separately in whole cells. Colors and
  bar options use a complete checked scroll-options replacement; each arrow
  uses its own copied `ot_scene_set_scroll_arrow` replacement.
- `get_scroll` observations contain offsets and limits, content/viewport and
  bar geometry including native half-cell thumb extent. Facades project those
  observations to cell rectangles. They never solve layout or add hit regions.
  The input router verifies the box's presented native hit before interpreting
  a left press as a bar interaction. The ABI reports track/arrow geometry from
  the most recent preparation; there are no separate presented part tokens or
  per-part focus/capture identities. Track paging, thumb grabs and repeats use the
  shared router. Layout-driven loss of a bar, eligibility changes, accepted
  geometry changes to the bars, or capture loss end its gesture. The standalone
  `ScrollBarRenderable` retains its own native slider/arrow children and lifetime.
  Viewport padding changes invalidate in-flight grabs. While a gesture is held,
  a single explicit `LAYOUT` request per rendered attempt also checks native bar
  visibility and range: changes to those fields alone need not emit `SCROLL`.
- For an ordinary box, `SetCullingViewport` binds another box or root in the same
  scene with checked `ot_scene_set_viewport`. Clear/rebind before destroying a
  viewport; the native reference is borrowed. A native scroll node already owns
  its own viewport and rejects that call. `ViewportCulling` is its native culling
  option. Filtering begins at 16 direct children at this pin; clipping and hits
  stay native regardless of culling.
- The DONE sweep tracks ordinary nodes and explicit geometry subscribers.
  Unsubscribed scroll descendants read native paint bounds on demand, so a
  completed scroll does not read every row back through managed code; native may
  return its solved fallback when a child was outside the last paint membership.
  In that case a direct bounds observation can see accepted composition before
  the next paint. It is not a presentation fence. Explicit subscriptions still
  receive the normal preparation/completion observations and cost host work.
  The eager sweep visits only live entries even after a detached batch attaches,
  and moving into an ordinary subtree preserves the old native observation until
  the next geometry pass.
- Checked option/reveal/scroll calls run on the Context owner. They flush preceding
  property records before issuing a mutation or dependent read, except in the
  admitted read-only callbacks. A failed preflush preserves its accepted prefix;
  the synchronous scroll that was waiting on it is not applied. `SCROLL` uses
  the production frame/request path with exact Session/root/node/generation
  validation and acknowledgement. The hook is registered while a listener,
  after-layout callback, deferred reveal or bar gesture needs it. A scroll box without these
  can use the low-level hook-free paint path. Release and finalization do not
  deliver scroll notifications.

## Native scrolling policy and limits

- Programmatic positions and deltas use `ot_scene_scroll_to(REAPPLY)`, so queued
  positions apply to the last prepared range immediately and reapply as part of
  the native frame solve. `int.MaxValue` is an explicit end. In `scene.zig`, a
  finite positive target at/beyond the last max becomes an end target once the
  axis reports any content extent, **including a previously fitted range**.
  A newly revealed finite position can instead be selected against the finished
  range using `AfterLayout`. An explicit zero before a far-following view's first
  solve retains the start intent (the pin otherwise drops the unchanged stuck
  target); a relative request can supersede that zero before layout.
- The ABI follows **one explicit axis edge**. `StickyStart = null` leaves following
  off even if `StickyScroll` is true. A change of follow edge reevaluates `stuck`;
  it does not jump from the middle to that edge. An explicit move resticks at the
  edge or when the range is at most one cell. A layout-only clamp on shrink does
  not reactivate an already manual view. An end request can restick it. Native
  inset bars start solving with their previous gutters; contents that only fit
  without a pre-existing gutter can retain that gutter. This also affects
  wrapped text. Overlay bars avoid this feedback, or set visibility explicitly.
- `ot_scene_scroll_request` handles anchors, reveal and layout requests. The
  target must be a descendant in the same scene. Native holds anchor geometry
  across solves, including for a newly laid-out target. The checked report has
  no anchor-active bit or pending targets. An accepted tree move that takes the
  target out of the subtree issues a checked null anchor request. For programmatic
  scrolls, the wrapper tracks only accepted `REAPPLY` command targets using the
  pinned `scrollTo`/`aim` rules and checked offset/range. Native tests both
  targets for an end before dropping any satisfied sticky target, including an
  untouched end on the other axis or a call with zero deltas on both axes. An
  anchor established after an end request remains held until another such scroll
  call consumes or replaces it; reaching `DONE` expires pending targets even if
  the draft is cancelled. Bounds, offsets, layout and anchor geometry remain
  native observations.
  A release action for an older anchor cannot release a replacement. Reveal uses the requested nearest/start/end
  alignment and inset. The pin can drop an unchanged stuck reveal, or consume
  its frame window while the target is hidden. The wrapper retains the latest
  accepted intent through a visible `LAYOUT` ticket and reissues the checked
  native reveal before user layout callbacks. A later move/reveal supersedes it;
  the retry respects current membership and held anchors. `AfterLayout` waits while hidden/detached; it is once per
  registration, and requests added during native preparation wait for a later
  attempt. If a ticket was consumed before callback delivery on a cancelled or
  failed attempt, the still-pending callbacks are rearmed for a visible attempt.
- The ABI's notification bits distinguish offset, content and viewport changes,
  and a layout callback ticket. They do not include the source of an offset
  change. Immediate movement reports the C# source (including wheel, keyboard,
  arrow, thumb and track). Native-driven movement is classified per axis as
  `Sticky` on the configured following axis when native reports it stuck, or
  `Layout` otherwise. The ABI cannot distinguish a clamp, anchor adjustment or
  reapply that lands on the same configured edge. A mixed box event exposes
  each reason separately and uses `Layout` for the aggregate. Reentry retires
  older deliveries on changed axes; other accepted axis notifications still run
  if a listener throws. Cells/hits are still published at presentation.
- Wheel acceleration and fractional remainders belong to the innermost eligible
  scroller. Shift swaps axes; the existing pointer pipeline runs ancestor
  listeners, but only the first scroller that can move consumes default scroll.
  A subsequent report at an edge may move an ancestor. macOS-style acceleration
  is opt-in, uses monotonic time and does not create timers. Arrow repeat uses
  the host's lifetime-bound `TimeProvider` as in #99.
- Cursor placement remains native. The scrolled-editor fixture exercises a
  genuinely culled member and an unclipped native cursor while visible. It
  preserves focus when the editor goes out of view. It does not implement
  selection-click caret placement or the [#156](https://github.com/moutansos/opentui-dotnet/issues/156)
  behavior outside native culling.

## Verification

```sh
python3 native/FrameVerifier/verify.py
python3 native/SceneVerifier/verify.py
dotnet script --disable-isolated-load-context build.csx -- --native-ci --offline
```

`FrameVerifier` source-links `ScrollBoxRenderableTests` and
`ScrollLifecycleTests` and runs the actual scroll box and sticky log sandbox
entry points headlessly. Filter `ScrollBox/` for the focused cases. The
1,000-row sticky append batch-creates the detached rows and then attaches them.
Appending creates one native host request and visits and reads exactly two active
eager bounds entries (the root and box). It verifies the newly appended text, its native
hit identity and on-demand bounds, and the exact sticky position/reason. The
driver default compares retained native paths with scratch repaint where
applicable; input and arrow-repeat tests use a manual clock.

Full test and sandbox builds still stop at the outstanding standalone Yoga,
Select and TabSelect compilation errors. Full library/test/sandbox, packaging
and release validation remain [#104](https://github.com/moutansos/opentui-dotnet/issues/104).

Observed on Linux x64/glibc with .NET SDK 10.0.114: `FrameVerifier` ran **457**
cases per mode, including **72** scroll cases (two source-linked demos), in JIT,
trimmed self-contained JIT and NativeAOT, with the real TTY/PTY suite in all
three modes. `SceneVerifier` ran **48** cases and its real TTY test per mode.
Offline native CI passed **155** acquisition assertions and the locked ABI 2
smoke check. The Session (**177** assertions), owner (**169**), buffer (**589**),
text (**38** cases) and ABI verifiers passed their respective three-mode gates.
Anchor re-review: four tests-only cases against `1ea862f` reproduced both release
paths with hidden and same-turn visible reveals; the still-held replacement
control passed there and on the fix. Logs: `/tmp/opencode/issue100-anchor-fix/`.
The pending-end re-review added ten cases. Against `720d160`, both cross-axis
writes, both all-zero writes, and the fractional request that only rounds to
the end failed; the five held-anchor controls passed. Logs:
`/tmp/opencode/issue100-pending-anchor/`.
Earlier follow-up logs: `/tmp/opencode/issue100-review-fixes/`. Initial and other
prior gate results: `/tmp/opencode/issue100/`.
