# Decision: native scene architecture, owner thread and 0.8 parity scope

Tracks [#82](https://github.com/moutansos/opentui-dotnet/issues/82), stage E1 of
[#74](https://github.com/moutansos/opentui-dotnet/issues/74).

**Status: accepted architecture.** The prototype and delivery stages below
record the decision that led to the **0.2.0 / OpenTUI 0.8.4** cutover (#104).
The [imperative contract](003-imperative-api-contract.md) and
[managed parity table](../Bbt.OpenTui/Renderables/README.md#upstream-parity)
describe actual behavior; this ADR also includes later scope.

## 1. Reference and decision

Use OpenTUI **0.8.4**, commit
[`d4a2af24ba50636da5f222367f91746a1bf89644`](https://github.com/anomalyco/opentui/tree/d4a2af24ba50636da5f222367f91746a1bf89644),
and its experimental **checked `ot_*` Context ABI version 2**. All source paths
in the scope tables are relative to that revision, not upstream `main`.

This is a **rebase**, not a binary bump. Of the legacy exports this repository
binds, only Yoga functions survive. Renderer, buffer and text/editor entry points
have been replaced by checked Context-qualified handles. Native now owns the
retained scene, Yoga layout, paint order, geometry preparation, clipping,
scrolling, hit testing, cells and output publication. Keeping the old managed
traversal would create a second renderer and lose the target's semantics.

Reference contracts reviewed locally:

- `packages/native/include/opentui.h`: exact record layouts, statuses, phases,
  callbacks, resource retention and thread rules; the binding authority.
- `packages/native/src/opentui.zig`: public native module groups.
- `packages/web/src/content/docs/native/{overview,resources,frames,core,host-io-time}.mdx`:
  ownership, recorded hooks, staged writes and transport completion.
- `packages/core/src/{NativeScene,NativeSession,Renderable,renderer,zig}.ts`:
  integration precedent, not a requirement to reproduce JavaScript APIs.
- `packages/core/package.json`, `src/index.ts`, `src/lib/index.ts`,
  `src/renderables/index.ts`, `src/testing.ts`, and companion package exports:
  scope authority in section 7. Release notes for 0.6, 0.7 and 0.8 describe why
  the legacy model cannot simply be relinked.

**Rejected:** add enough legacy compatibility exports, continue managed hosted
Yoga/paint/hit traversal, or support selectable old/new production backends. Each
duplicates policy and expands the migration instead of adopting the scene.
**Rejected:** use unreleased upstream `main` or its Rust binding as the binary
reference. Rust's generated-sys / safe-native / framework layering is useful
precedent, but the exact 0.8.4 header and library must agree.

## 2. Layering and the single authority

```text
Application / future frontend: application state, typed events, commands
  CliRenderer: input, managed scheduling, transport, run/stop/join
    RenderContext: identity, logical children, focus, selection/event policy
      NativeContextOwner: one persistent OS Thread + dispatcher + release mailbox
        checked generated ABI -> safe native resources/tickets/leases
          Context -> Session -> native scene root / nodes / renderer
```

The UI thread **is** the Context owner thread. A host borrows the context's
dispatcher; it must not create another UI thread. Managed children are an
identity/event/navigation index, not a second geometry, paint-order or visibility
engine. Native observations supply bounds, effective geometry and hit eligibility.
Built-in bodies and measurement remain native. Managed widgets compose native
nodes or record custom drawing; they never walk the tree to paint built-ins.
Standalone `LayoutTree`/`LayoutNode` remain a separate native Yoga utility (section
5), never a layout backend or node mapping for a hosted scene. Keeping that
isolated capability does not introduce a second hosted layout authority.

Generate private, width-correct C declarations/constants/layout assertions from
the pinned header (#84); put checked ownership/status translation in a safe
native layer and application policy above it. Use C# records/options, typed
handles, delegates/events, `IDisposable`/`IAsyncDisposable`, cancellation tokens
and tasks rather than public pointers, `EventEmitter`, promises or JS FFI types.
The prototype's hand-written declarations are **not** production bindings.
Standalone Yoga declarations require separate reviewed bridge/header metadata
from the same revision: they are not declared or stabilized by `opentui.h` and
must not be inferred from its Context ABI version (see section 5).

Introduce an explicit public standalone resource owner (`ResourceContext`, name
to be finalized with #84's API) and expose the scene's canonical owner from
`RenderContext`. Related buffers, views, styles and media use that shared owner.
For example, standalone buffer/document construction takes the owner explicitly;
views inherit it from their document. Retire composable resource constructors
that silently allocate an unrelated Context per object. Renderer/context
convenience construction may create one complete owned resource group, never an
ambient process-wide owner or an independent owner for each child resource.

## 3. Threading: create once, marshal, never transfer

The C Context accepts calls only on its **creating operating-system thread**,
including error queries and destruction (`OT_WRONG_THREAD`). A global lock or a
managed thread ID alone does not satisfy that contract. An `async` method,
`Task.Run`, or arbitrary synchronization context is not an OS-thread guarantee.

**Choose a context-owned dedicated `Thread`.** Start it when the native resource
owner is created, and create the native Context there. Every native operation,
including lazy resources, diagnostics, callbacks, leases, output acknowledgements
and disposal, goes through this owner. Off-owner synchronous calls enqueue and
wait; calls already on the owner run inline subject to phase/reentrancy checks.
No native handle escapes to a worker. Independent Contexts can have independent
threads, but handles and pooled references cannot cross them or native images.

### Preserve setup then Run

- `new RenderContext()` creates its native owner, inert memory Session/renderer
  and root immediately, using a minimal positive size until sized by a host.
  Explicit-size construction uses those dimensions. Creating these resources
  does not acquire terminal modes, read input, start pacing or paint a frame.
- Before/after a run, one logical application caller can use ordinary constructors,
  properties, tree operations and disposal synchronously. Framework-owned state
  changes/reads and any resulting notifications marshal as one owner operation;
  their completion is acknowledged before the setter/method returns. Therefore
  setup remains `new BoxRenderable(context)` / `Root.Add(...)`, then `RunAsync`.
- **Deliberate difference from 003:** setup/after-run notifications execute on
  the owner, not the setup caller. Custom constructors and arbitrary custom
  fields are not magically marshaled: keep setup single-caller, and put operations
  needing callbacks/atomicity on the context dispatcher. Never hold an application
  lock across a synchronous call if an owner callback could acquire that lock.
- `RunAsync` acquires exclusive execution synchronously as today, then starts the
  host loop on the **existing** owner. Checked tree operations retain #89's owner
  dispatch bridge; use `Post`/`InvokeAsync` for compound operations and application
  state, not implicit permission for racing producers to mutate custom widget state.
  `CheckAccess` identifies the owner/UI thread. Pre-run host `Post`/`InvokeAsync`
  continue to reject; the synchronous setup bridge is a different mechanism.
- Preserve FIFO posts, owner-inline invocations, synchronous callbacks,
  cancellation/discard of unexecuted work, one run per host, and the error
  boundaries from 003. The queue must not be pumped recursively while waiting.
  No `async void`; asynchronous I/O returns copied data via dispatch.

**Rejected alternatives:**

| Alternative | Reason rejected |
| --- | --- |
| Create on setup caller, serialize under the existing native global lock, then run on another thread | Serialized wrong-thread calls still fail, including teardown. |
| Create/transfer on a thread-pool worker or rely on `await` affinity | Continuations need not use the creating OS thread; the C API has no ownership-transfer operation. |
| Lazy materialization at `RunAsync` | Native editor/text queries, measurement, focus setup, standalone resources and pre-run capture need real resources. Replaying a shadow tree adds a second state authority and delays failures. |
| Require all callers to build/run/dispose on an externally supplied thread | Breaks normal setup-then-run and safe async shutdown; a future opt-in host integration cannot be the default. |
| Marshal native calls only, but leave framework state/events simultaneously on arbitrary callers | Races native publication with identity/focus/callback state and does not preserve one serialized UI execution model. |

### Lifetime, finalization and shutdown

The owner thread outlives runs and native children. A Session owns **all** its
scene nodes, including detached nodes; a Context owns resources and Sessions.
Managed recursive subtree `Dispose` stays recursive: explicitly destroy descendants
before the node, because native node destruction alone detaches surviving children.
`Remove` detaches without ownership transfer. Reject cycles, cross-context/Session
moves and invalid indices before logical mutation; publish tree changes only
after native acceptance. Native handles include Context, slot and generation;
copies neither retain resources nor make stale identities reusable.

Resources retain their canonical Context owner, not an originating node/host.
Views retain their managed document owner; native document destruction invalidates
dependent views. Node/view bindings are not ownership transfers and one view has
at most one placement. Surface/image bindings have their documented native
retention. Do not infer one universal retention rule for every resource kind.

`Dispose` from an allowed non-owner caller queues teardown; `DisposeAsync` joins
it. The host's thread-safe disposal requests stop, drains/cancels work, restores
terminal/input state and only then releases owned resources. A UI callback may
request stop but must not synchronously join itself or await its own shutdown.
Disposal is idempotent and new submissions fail once teardown begins. Explicit
cleanup attempts every independent release and aggregates errors; no failure
permits use of a successfully destroyed pointer.

A `SafeHandle.ReleaseHandle`/finalizer must **not** P/Invoke. It may post an opaque
release token to an independent owner-state mailbox; it cannot call user code,
wait, or resurrect the facade. The thread/mailbox must not strongly root the
public finalizable facade. Owner-state reference/release accounting keeps the
Context and native image alive until all accepted releases finish. On shutdown,
close admission, finish accepted work, revoke drafts, release every lease, drain
graceful Session restoration (or cancel on transport loss), destroy Sessions and
then the Context **on the owner**, then stop/join the thread. `OT_CONTEXT_BUSY`
does not destroy the owner: retry using scheduled pump turns, including clipboard
worker completion, while retaining the pointer and library. Do not spin or free
a busy pointer. Finalization is best-effort leak containment, not a terminal
restoration guarantee. These paths need production failure-injection tests.

**Rejected:** native destruction on the finalizer thread, a finalizer that blocks
on UI work, unloading with releases/leases outstanding, or making `Stop` kill the
owner thread. The prototype proves explicit non-owner disposal, not finalization.

## 4. Contract mapping and deliberate changes

The following overrides only conflicting parts of [003](003-imperative-api-contract.md).
It is a migration contract, not a description of the current implementation.

| Existing contract | Native-scene decision |
| --- | --- |
| Immutable `LayoutOptions` is authoritative **requested style** | Keep one immutable C# value. Validate the entire replacement first; stage ordered `OT_SCENE_PROPERTY_STYLE` records, including resets for values omitted from a fresh record. Normalize edge/shorthand ordering deterministically; do not reorder overlapping layout writes. Use typed units/enums and explicit scene content-style flags for scroll content. Convenience setters replace `Layout`, never another field. |
| Style/paint mutation and getters | Requested-style getters see staged values immediately. Outside native callbacks, flush before dependent checked reads and each frame step. **Before entering any measurement-capable native operation (including frame steps and `ot_scene_measure_layout`), flush staged writes for every scene sharing that Context:** a provider in scene A may query scene B. Measurement callback reentry itself permits only the header's read-only scene style/layout/text/provider queries: never flush (even an empty stream), stage/apply writes or otherwise mutate native/managed scene state. Capture callback errors and rethrow only after native returns. `ot_scene_flush` has a bounded **accepted prefix**, not transaction rollback; remove acknowledged records only. Preserve order across chunk limits. An unexpected rejection reports the accepted count and faults the scene's staging pipeline until explicit correction/disposal, rather than painting a silently divergent suffix. Geometry is always a native completed observation, never recomputed from requested style. |
| `Bounds`, Yoga rounding and viewport synchronization | Map native public/paint layout observations to absolute half-open cell rectangles; do not retain the old managed rounding/translation algorithm. Queries do not run Yoga. Screen/viewport/scroll geometry is native; logical UTF-16, UTF-8 byte, grapheme and display-column units stay distinct as in 003. |
| Pre-layout lifecycle and frame callbacks | Run host frame callbacks once before starting a frame attempt; retain synchronous callbacks and `TimeProvider` pacing/live leases. `UPDATE` requests drive native-selected node lifecycle work at most once per node per attempt. Unlike 003, native Yoga may already have solved before `UPDATE`; do not promise a managed pre-Yoga traversal or cross-node update/resize ordering. Keep attachment/focus cleanup synchronous at accepted managed mutations. |
| Geometry notifications | `RESIZE` carries native node dimensions; root `LAYOUT_CHANGED` follows an actual native solve. Refresh native geometry observations at these preparation boundaries. For changes with no preparation request (for example a translation without a solve), synchronize at `DONE`; a mutation from that notification affects a later frame. Do not promise cross-node order. Layout-dependent editor/text viewport refresh is native, not a managed geometry setter loop. Use `SCROLL` requests for settled native scroll observations/layout requests in the scroll slice. Exact requests and nonzero increasing hook generations must be preserved. |
| Bounded follow-up geometry work | Drive `ot_scene_frame_step_with_geometry` through requests until `DONE`. Native handles repeated preparation and limits it; replace the managed “one follow-up solve” algorithm. Choose positive bounded defaults (8 layout rounds, 65,536 host requests, matching Core) with test overrides; keep them fixed within an attempt. `OT_LAYOUT_LIMIT`/`OT_FRAME_REQUEST_LIMIT` fail/cancel before paint, do not clear dirtiness or roll back accepted mutations. |
| `BeforeRender` → `RenderSelf` → `AfterRender` | Register native hook flags and answer one `RECORD` request with ordered slot/phase commands. Slots supply prepared geometry, inherited clip and opacity; native plays before/self/after before descendants. Self replaces the native body only when registered. Built-ins without custom hooks have no managed paint visit. A missing phase draws nothing. Root paint hooks are unsupported. |
| Hook buffer access | Replace the hook parameter with a scoped **recording drawing interface**, not a framebuffer. It cannot read/capture cells, expose planes, resize/dispose/commit a renderer or recursively render. For read-modify-draw use an owned offscreen buffer, read it in a checked lease, then record composition. Recording resources stay alive through playback. Enforce native command/text/recording bounds. This is a deliberate source break for hooks that read `OptimizedBuffer`. |
| Mutation during paint | Keep the stricter managed 003 rule: no direct tree/style/property/disposal mutation during recording, even though native allows some changes with mixed same/next-frame effects. `RequestRender` schedules a later frame. **#91 exception:** a scoped recording may request retirement of a live non-root subtree in the exact Session or a live independently owned same-Context compose buffer. Hooks queue intent only. Once recording and preflush succeed, the owner performs checked destruction before playback, without user callbacks; native skips the stale identities. Accepted retirements are permanent even if the batch or frame later fails. Deliver cleanup and notifications after the draft is consumed by commit or cancelled; reentrant focus requests cannot overtake the disposed focus loss. Report notification errors without undoing accepted commits or suppressing their presentation observations. Preparation callbacks may mutate. Measurement callbacks allow only the header's read-only queries (no retirement); never let a managed exception unwind through native frames. Capture errors, return a valid fallback, then throw at the managed boundary and cancel the attempt. |
| Managed presented hit grid | Remove it. `ot_scene_hit_test` walks the **presented native hit list**, not candidate layout or a pending draft. Managed code maps nonrecycled node numbers to identities and applies existing target eligibility, capture, focus and bubbling/default policy. A detached/disposed target cannot receive input even if its old presented token exists. A failed/skipped/canceled frame does not publish new hits. |
| Link lookup (#92) | `GetLinkIdAt` and `GetLinkAt` follow checked `ot_session_get_link_id`, which observes encoder **CURRENT**, not presentation. `GetLinkAt` copies the URL on owner in the same operation; IDs alone do not retain link lifetime. Do not synthesize a presented URL layer from the snapshot or hit data. See [interaction](../native/CONTEXT-INTERACTION.md). |
| `FrameStatus.Rendered` / `Skipped` | Map explicitly: `OT_RENDER_PRESENTED` → `Rendered`; `PENDING` → new `Pending`; `SKIPPED` → `Skipped`; `FAILED` → new `Failed`. Do not cast native numeric values (legacy `Skipped=1` differs). Check `ot_status` separately. `OT_OK` consumes a draft for **every outcome**; an error status preserves it. Never replay a consumed ticket. Skipped retains dirtiness and needs a fresh draft after pressure drains; failed encoding/oversize must surface, not busy-retry forever. |
| Commit/frame events (#90 resolution) | `FrameAttempted` is the typed commit-attempt observation with the four outcomes. `FrameRendered` is delivered on the owner at the accepted frame's presentation endpoint, with the same attempt ID and `Rendered` status; it is not signaled for skipped/failed or merely pending commits. The low-level `FrameSubmission.Presentation` is the awaitable fence. Input/hit/capture publication waits for delivery acknowledgement, not queue empty. A callback failure retains the existing host/dispatch error boundary. |
| Borrowed renderer buffers / capture | A `DONE` **frame ticket** authorizes draft access; a checked **lease** pins storage; an **output ticket** acknowledges copied transport bytes. These are different capabilities. Preserve whole tickets, including reserved/identity/dimension fields. Release all leases in `finally`, including stale leases; qualified leases block commit. Never expose a reusable naked renderer pointer or a lease across `await`. |
| Last committed frame capture | Keep an owned snapshot of the candidate draft before commit and publish that copy only at presentation completion. `CURRENT` is encoder comparison state, not a guaranteed last-presented frame; `NEXT` is cleared after encoding. `CaptureFrame` returns the last **presented** owned copy, surviving mutation/shutdown, not a live native plane or an implicit paint. Memory output acknowledges delivery synchronously through the same production seam. |
| Output, input and time | Session owns ordered output/control queues and setup/suspend/close phases. Host owns transport and input modes. A copied ticket completes only after its bytes reach the transport, not merely enqueue; acknowledgements marshal to owner. Pump with monotonic nanoseconds and bounded work; schedule deadlines without native sleeps. Evaluate checked input-feed records through #94's opt-in/shadow rollout, copying borrowed payload spans and preserving bounded single logical paste, cancellation and routing rules. Keep one active event-dispatch pipeline; shadow parsing must not deliver duplicate events. |

**Rejected:** translate lifecycle phases by reproducing the old managed layout
loop, allow hooks to inspect an unpainted frame, publish hits/capture on `DONE`,
cast old frame statuses, or treat native output admission as transport delivery.
The prototype directly checks the qualified-lease commit barrier and delayed hit
publication; the remaining phase/Unicode/input rules require production tests.

Existing root-hook consumers (including sandbox `DemoHost`'s root `BeforeRender`)
must move to an explicit custom child recording surface at the appropriate
paint position during integration. Do not silently drop the hook or implement a
managed root-paint exception; root itself cannot register native paint phases.

Input decoding follows [#94](https://github.com/moutansos/opentui-dotnet/issues/94):
introduce `ot_session_input_feed` / `expect` / `reset` behind an option and shadow
mode, retaining the managed parser for comparison. Run both parsers through
`TerminalInputParserTests` and `TerminalProtocolParserTests`, classify shadow
differences, and use that evidence to decide the default and any managed-parser
removal. This ADR does not make either decision in advance. Shadow results are
comparison evidence only, never a second event-delivery path. The prohibition on
parallel layout/paint/hit authorities does not prohibit staged parser evaluation.
The [#94 implementation evidence](../native/CONTEXT-INPUT.md) records the decision
to keep Managed as the default and retain the experimental checked path.

## 5. Public low-level APIs and resource compatibility

| Surface | Decision and rejected alternative |
| --- | --- |
| `Rendering.Renderer` | Retain as an explicit Context/Session-backed output facade, not an independent legacy renderer pointer or second host. Standalone construction creates its own owner/Session; hosted construction uses the scene's canonical owner/Session. Expose safe frame/outcome/capture/drawing operations. Reject concurrent hosted use and foreign resources. Never silently copy handles between unrelated renderer/context constructors. |
| Borrowed `CliRenderer(renderer, context)` | Retain borrowing only when both facades identify the **same** native owner/Session, checked before execution. Add an explicit same-owner construction/factory path. Unrelated pairs now fail; `CliRenderer(renderer)` can use the renderer's canonical scene context. Borrowed owners must outlive host shutdown. Rejected: rebinding a live scene to a different Session or secretly transferring resource ownership. |
| `LayoutTree` / `LayoutNode` | Remove them as the host's layout authority, but **retain the isolated standalone native Yoga API** through the exact-revision `yoga*` / `otYoga*` bridge, with reviewed signatures/ownership and owner-thread calls. Preserve typed `Apply`/`Calculate`, freely styled roots, computed padding, floating-point border dimensions and measured leaves. Raw pointers stay private; standalone nodes cannot attach/map to or calculate a hosted scene. Rejected: a scene-only substitute that loses standalone capabilities, or one additional Yoga tree/node per hosted renderable. See the standalone contract below. |
| `NativeEventSink` | Adapt to an owned managed queue/subscription facade over the Context's single `ot_context_set_edit_event_callback`, demultiplexed by checked resource identity. Copy payloads during the callback, retain callback delegates, defer application delivery until native returns, and clear subscriptions before resource destruction. No process-global unmanaged sink pointer, native calls from GC, or second editor event pipeline. |
| `RenderContext.Paint(OptimizedBuffer)` | Retire this arbitrary destination traversal API in 0.2. Use `Render(contextSession)`/one-frame scene execution for presentation, or paint a draft and `ot_scene_frame_copy_buffer` into a **same-Context** owned offscreen target before cancel/commit. A convenience replacement must follow that path and reject foreign owners. Rejected: emulating the old call with managed recursive drawing or a silent cross-Context cell copy containing pooled IDs. |
| `OptimizedBuffer`, documents/views, styles, image/media resources | Keep safe standalone APIs with an explicit shared `ResourceContext`, owner-marshaled calls and scoped leases; remove ownerless constructors that would allocate an unrelated Context per resource. Composing/binding requires the same Context. Where native supplies an explicit clone operation (images), use it rather than copying opaque IDs. |

### Standalone Yoga is not a scene facade

`LayoutTree` owns a dedicated owner-thread dispatcher, an explicit native Yoga
config and all its nodes (including detached nodes), not a hidden memory Session
or a checked Context scene. Use the same owner-thread/release-mailbox discipline
as other native owners for creation, style/geometry queries, calculation, callback
registration and node/config destruction; finalizers only post releases, never
P/Invoke. Never use a process-global default
config/callback router as its ownership model. Keep raw pointers private and
reject cross-tree nodes; no API imports a scene's internal Yoga pointer or maps
standalone nodes to renderables. Hosted `RenderContext` allocates no parallel
`LayoutTree` and never calls the standalone `Calculate` for scene layout.

Retain the existing typed complete `LayoutOptions.Apply` validation/reset rules,
point/percent/auto sizing, explicit root styles, fractional `SetBorder` values,
six floating-point computed layout values, `GetComputedPadding`, child ordering/
reparent/detach, recursive node disposal and tree-owned detached-node cleanup.
Measured leaves retain dirtying/provider-clear invalidation, rooted callback
lifetimes without permanently rooting abandoned wrappers, and exception capture/
rethrow after native returns with recoverable cached measurement state. Callback
application reentry is read-only; mutation, nested calculation and disposal are
rejected. Supplying the measurement result follows the reviewed bridge callback
protocol, not a scene mutation/flush. The broader upstream Yoga configuration,
style and computed-edge capabilities remain in scope as safe typed standalone
APIs: config web defaults, point-scale/rounding, errata and experimental features;
`Display.Contents`; reference-baseline/containing-block flags; dirtied callbacks;
and computed margin/padding/border queries. Preserve each operation's native
semantics/configuration rather than imposing scene restrictions. This does not
expose public raw pointers or promise identical JS names.

Evidence for this distinction is source/contract inspection, **not a new runtime
test**: `Bbt.OpenTui/Layout/LayoutTree.cs` exposes root styling, floating-point
`SetBorder`, `GetComputedPadding`, typed `Apply` and `Calculate`;
`LayoutOptions.cs` defines complete replacement/reset validation.
`Bbt.OpenTui.Tests/Interop/LayoutAndEventTests.cs` covers row/column percentage
layout and lifetime; `LayoutMutationTests.cs` covers detached ownership/reparent/
cycles, measured leaves, callback GC/errors/reentry/recovery, typed validation,
auto resets, provider clearing and abandoned-tree collection. Existing tests do
not exhaust computed-padding/fractional-border behavior: add focused preservation
checks for those and styled roots during integration, rather than claiming parity
from the ordinary scene prototype.

At the pinned upstream revision, `packages/core/src/yoga.ts` exposes independent
Config/Node APIs, including computed padding/border, floating-point border styles,
root calculation, config rounding and measurement. The declarations/implementations
are in `packages/native/src/yoga-bridge.h`, `yoga-vocabulary.h`, `yoga.zig` and the
revision's Yoga headers. In contrast, the checked scene header exposes border
width as read-only style, derives border layout widths from paint sides, and
provides scene layout observations rather than every computed Yoga edge; it also
rejects `Display.Contents`. Its
renderer-sized root and `ot_scene_measure_layout` do not preserve the standalone
contract merely by wrapping them in `LayoutTree` names.

#84 must separately review and inventory/generate the chosen standalone bridge
signatures, record/callback layouts, config/node retention and mutation/error
rules against these exact-revision sources. Prefer the pinned `yoga*Checked`
operations in `src/yoga.zig`, backed by the reviewed `otYoga*` exception-catching
bridge, wherever those operations exist; their pointer ownership
and unsigned Yoga status family are **not** Context-qualified `ot_handle` or
negative `ot_status` semantics. Verify exported symbols, callbacks, invalidation,
failure cleanup and AOT calling conventions with dedicated tests. Do not reuse
0.5.11 declarations or treat the 270-function `opentui.h` audit as covering this
separate surface. No standalone binding change is implemented by this ADR.

### Stop does not destroy a reusable memory or borrowed scene

The scene belongs to its Session, so an owned backend can no longer be destroyed
at run completion while retaining that scene. **Deliberate lifetime change from
003:** keep the Context/Session/renderer until owning-context disposal; stop ends
host execution and restores the terminal/input lease. For a terminal Session,
suspend and pump restoration at stop; final disposal closes/pumps (or cancels on
lost transport) before destruction. Memory Sessions remain open. Native resource
allocation at construction is no longer deferred to `RunAsync`, but terminal mode
acquisition still is. Rehosting a stopped tree uses its original Session/backend
and may resume it; a new transport/foreign backend requires a new scene populated
by application code, not a hidden managed-tree replay. Terminal setup must precede
the first accepted frame: a Session already used for memory rendering cannot be
silently converted into a newly setup terminal Session. Cancellation is not a
claim that terminal restoration succeeded.

The #90 frame slice implements reusable memory/borrowed scene scheduling. #93
adds explicit terminal suspend/resume **within** a run. As a deliberate difference
from the terminal rehosting target above, an owned `CreateTerminal` run is final:
`RunAsync` awaits `ot_session_close` delivery/retirement before releasing the
input lease. This follows #93's explicit close-before-run-completion contract;
it does not claim that a closed native scene can be resumed by another host.

## 6. Delivery, release and experimental ABI policy

1. Land this documentation/prototype independently; leave production 0.5.11
   pin, native assets, wrappers and tests untouched.
2. Stage E (acquisition/generated ABI/safe resource/frame foundation), F (scene
   and host integration) and G (widgets/parity/validation) on **`native-0.8`**.
   Individual issue branches integrate there, not as half-migrations into `main`.
   Do not ship two binaries as a compatibility workaround.
3. Each slice runs its own generated-layout/signature/export checks and focused
   observable tests against real native resources. Once a production seam exists,
   tests use those wrappers and the shared headless driver, not this prototype or
   mock geometry. Record exactly which slice checks pass and which legacy tests
   still fail because of the intentional integration incompatibility. Never
   delete/skip legacy tests or label that state a passing full CI. Retain a green
   legacy `main` while integration is incomplete.
4. [#104](https://github.com/moutansos/opentui-dotnet/issues/104) is the **mainline
   cutover gate**: the affected existing tests and sandbox/PTY behavior, full
   `dotnet script build.csx -- --ci`, acquisition corruption/offline checks,
   packaging/consumer, trimming/single-file and NativeAOT validation must pass
   against the matching target. Review intentional golden/API differences and
   update guides/examples/coverage. Keep scope follow-ups explicitly tracked,
   without advertising unimplemented rows. No broken production migration merges
   into `main` before this gate.

**Release the cutover as `0.2.0`**, with migration notes for hooks, owner matching,
low-level painting, thread notifications, Session lifetime and frame outcomes.
This is a pre-1.0 breaking minor, not a patch to 0.1.0; 1.0 would incorrectly
suggest settled native ABI/platform/parity guarantees. Integration prereleases
may use `0.2.0-preview.N`; keep 0.1 releases on their matched legacy line.

Every later native bump pins **exact version + source commit + header/library
hashes per RID** and checks the runtime ABI version. ABI `2` does not promise
backward compatibility: exact record sizes, enum values, signatures, callback and
retention metadata, output semantics and exported groups must be reviewed and
regenerated together. Run real resources/Unicode, phase, hit, error/disposal,
terminal restoration, package and AOT checks. Additions with proven unchanged
managed contracts may be a patch; any managed breaking change requires the next
minor while pre-1.0. ABI-version changes are re-evaluations, not an allowlist edit.
Reject unmatched libraries clearly; no floating npm range, ABI-only acceptance,
system-library fallback or “same major” assumption.

#83 must also make the production **redistribution decision**: the 0.8.4 binary
statically links a decode-only LGPL FFmpeg build. Review
`packages/native/src/vendor/ffmpeg/README.md`, `scripts/build-ffmpeg.ts`, pinned
sources/configuration and relink requirements; preserve required licenses and
provide the corresponding source/relink mechanism appropriate to the package.
Copying an MIT notice or only the experiment's notices is not a compliance plan.
This ADR neither ships that binary nor settles #83's packaging work.

## 7. Exhaustive upstream group scope

**In scope** means a migration/parity objective, **adapted** means the same
capability through idiomatic managed ownership/policy rather than JS/Zig API
identity, **excluded** means intentionally not supported, and **deferred** means
an explicit later decision. None means implemented by #82. Platform-dependent
capabilities need their own runtime evidence; the initial supported platform
remains linux-x64/glibc, not every upstream optional package RID.

### 7.1 Checked native header: all 270 functions

These mutually exclusive prefix groups cover every function declared in the
pinned `opentui.h` and every `ot_*` symbol in the acquired library. Counts are
checked by [audit-exports.py](prototypes/native-scene/audit-exports.py).
Constants, records and callbacks belong to their corresponding operation group;
recording/staging operations are included under scene/buffer, not omitted because
they are data rather than independent function exports.

| Checked export group (count) | Scope | Managed direction |
| --- | --- | --- |
| `ot_context_*` (7) | Adapted | Context owner, ABI/status/diagnostics/link queries and one edit callback. |
| `ot_scene_*` (54) | In scope | Root/box/text/text-view/editor/custom/image/video/slider/arrow nodes; move/destroy; styles/flush/paint; hooks/measure/geometry; native scroll/focus/hits; tickets, recordings, draft effects/copy/commit and diagnostics. |
| `ot_session_*` (50) | Adapted | Session/renderer lifetime, normal/split/detached output, screen/control/palette/capabilities, image transport, terminal setup/suspend/close/pump, input feed, ordered output tickets/drains and stats. |
| `ot_buffer_*` (20) | Adapted | Owned buffers and all checked draw/grid/packed/supersample/grayscale/composition, stacks, color matrices, leases/resolved text; frame-qualified drawing where required. |
| `ot_unicode_*` (3) | Adapted | Context-owned encoded Unicode resources; no exposed cross-Context pooled IDs. |
| `ot_text_buffer_*` (25) | In scope | Documents and views, styled batches/defaults/highlights, wrapping, selection, range/line queries, measurement. |
| `ot_edit_*` (19) | In scope | Editable documents, commands/history/cursors/ranges/defaults/highlights and standalone text measurement. |
| `ot_editor_view_*` (16) | In scope | Views, viewport/caret/selection/replacement, styles and placeholder. |
| `ot_syntax_style_*` (5) | In scope | Context-local syntax styles and lookup. |
| `ot_embedded_terminal_*` (15) | In scope | Embedded terminal resources, encoding, selection, response drains and native composition; not a new host renderer. |
| `ot_image_*` (17) | In scope | Inspect/decode/pixels, transforms/crop/compose/clone/retain, PNG/pixel copies and exclusive pixel leases. |
| `ot_video_*` (11) | In scope | Native video node/player controls/state/errors, with separately tested media/platform availability. |
| `ot_audio_*` (9) | In scope | Context-owned basic audio engine/load/play/mix and teardown. |
| `ot_terminal_*` (1) | Adapted | Best-effort process-input flush after restoration; not per-Context ownership. |
| `ot_clipboard_*` (18) | Adapted | Native host clipboard service/operations, bounded copied results, cancellation/shutdown; separate from Session OSC52. |

### 7.2 Other native and direct Zig export groups

Not every exported ELF implementation symbol is a supported binding contract.
The acquired linux-x64 image has 1,939 defined dynamic symbols; the groups below
account for the remaining 1,669 as well as the direct Zig module surface.

| Export group | Scope | Decision |
| --- | --- | --- |
| `YG*` (158), `yoga*` / `otYoga*` (124); Zig `yoga_c`, `yoga` | Adapted | Preserve safe standalone `LayoutTree`/`LayoutNode`, configuration, typed style/calculation, floating-point geometry/borders, computed edges and measurement through the separately reviewed exact-revision Yoga bridge (section 5). No public raw pointers or hosted scene-node mapping; surviving exports are not stabilized by Context ABI v2. |
| `audio*` / `createAudioEngine` (42) | Adapted | Core audio streaming, groups/voices, tap/capture and device selection remain in scope even where absent from checked header. Inventory/generate their separate signatures/lifetime metadata; isolate raw engine ownership behind the owner thread. Never substitute unchecked raw engines for checked handles. |
| `*NativeSpanFeed`, `stream*` (13) | Excluded | Standalone feed and its wrapper are not the Session output path. No parallel output subsystem. |
| `getBuildOptions`, `getAllocatorStats`, `getArenaAllocatedBytes`, `setLogCallback` (4) | Adapted | Build/runtime diagnostics; process allocator statistics do not include Context memory. Native logging must not unwind managed exceptions. |
| `imageRetainIccCache`, `imageReleaseIccCache` (2) | Adapted | Image implementation/cache lifetime when required internally; no arbitrary public raw cache handle. |
| `imageTestFailIccProfileCopyAllocationOnce` (1) | Excluded | Upstream native test hook, not a consumer API. Use appropriate production test seams. |
| Miniaudio `ma_*` (1,168), C++/Yoga/runtime implementation symbols (157) | Excluded | Transitive implementation/linker exports, not additional public OpenTUI capabilities. Do not generate bindings by blindly accepting every `nm` symbol. |
| Zig `abi`, `context`, `session`, `native_renderable`, `renderer` / `Context`, `Session`, `NativeRenderable`, `CliRenderer` | Adapted | Checked C equivalent, not borrowing raw Zig allocators, renderer objects or `Context.raw()` pointers. |
| Zig `ansi`, `buffer`, `text_buffer`, `text_buffer_view`, `image`, `audio`; `RGBA`, `TextAttributes`, `rgbColor`, `OptimizedBuffer`, `UnifiedTextBuffer`/`View` | In scope | Typed values/resources through the checked/safe managed layer (raw audio exceptions above). |
| Zig `GraphemePool`, `LinkPool`, `LinkTracker` | Adapted | Context-owned internals; expose resolved text/links, not cross-owner pool identity manipulation. |

### 7.3 Core root exports and reexported library groups

This table covers `packages/core/src/index.ts` and every group reexported by its
`lib/index.ts`; renderables and subpaths have their own tables below.

| Core source/export group | Scope | Managed direction |
| --- | --- | --- |
| `Renderable.ts`, `types.ts`, `utils.ts`, `renderer.ts` | Adapted | Persistent identity/tree, typed options/coordinates, host, dispatch, scheduling and output; native scene is the only renderer. |
| `buffer.ts`, `session-buffer.ts` | Adapted | Owned offscreen drawing; Session/frame capabilities and scoped leases, not raw long-lived planes. |
| `text-buffer.ts`, `text-buffer-view.ts`, `edit-buffer.ts`, `editor-view.ts`, `syntax-style.ts` | In scope | Safe text/edit/style resources and native observations. |
| `post/effects.ts`, `post/filters.ts`, `post/matrices.ts` | Adapted | Effects on a qualified finished draft or owned buffer, not reads from recording hooks. |
| `animation/Timeline.ts` (`Timeline`, factories/engine, easing/options) | Adapted | Monotonic managed scheduling and explicit live ownership; no second scene/layout engine. |
| `plugins/types.ts`, `plugins/registry.ts`, `plugins/core-slot.ts` | Adapted | Typed plugin/slot registries, contributions, lifecycle/ownership/error reporting on existing renderables. **Not** the excluded runtime module loader. |
| `NativeSession.ts` | Adapted | Safe Session/output machinery, detached surfaces share canonical Context, not a second application host. |
| `NativeSpanFeed.ts` and its exported handler types | Excluded | Standalone span-feed wrapper and transport API. |
| `audio.ts`, `audio-stream/demuxer.ts`, `audio-stream/icy/demuxer.ts` | In scope | Basic and streaming audio, demuxer extension contract and ICY metadata/demux behavior. |
| `image.ts` | In scope | Native images/transforms/decode/pixel lifecycle and safe factories. |
| Explicit names/types from `zig.ts` (`FFIRenderLib`, `RenderLib`, native enums/status/error, constants, resource/Session/frame/clipboard/audio/image/video/Yoga records) | Adapted | Checked generated internals + safe typed managed equivalents; no public Bun/Node pointer facade or arbitrary dynamic native-library override. Span-feed types remain excluded. |
| `console.ts` | Adapted | Console capture/debug overlay/logging and owned teardown, not global unbounded interception. |
| `resolveBundledFilePath` from `platform/runtime.ts` | Adapted | .NET resource/asset resolution; no JS loader dependency. |
| `Yoga` namespace from `yoga.ts`; `lib/yoga.options.ts` | Adapted | Typed style vocabulary and isolated standalone native Yoga configuration/nodes/calculation/measurement/computed-edge APIs through section 5's bridge. Never a hosted layout backend or public raw scene-Yoga access. |
| `lib/border.ts`, `lib/RGBA.ts`, `lib/ascii.font.ts` | In scope | Border/color metadata and ASCII font data/measurement, native drawing. |
| `lib/KeyHandler.ts`, `lib/parse.keypress.ts`, `lib/parse.mouse.ts`, `lib/stdin-parser.ts`, `lib/paste.ts` | Adapted | Typed keyboard/pointer/paste events, limits/timeouts and cancellation. Evaluate the native input-feed adapter alongside the retained managed parser under #94's option/shadow mode; default selection and parser removal depend on classified test/shadow evidence. Only the selected parser supplies the active event-dispatch pipeline. |
| `lib/clock.ts`, `lib/scroll-acceleration.ts` | Adapted | `TimeProvider`/manual clock and input-side scroll policy; native computes scrolling geometry. |
| `lib/styled-text.ts`, `lib/hast-styled-text.ts`, `lib/tree-sitter-styled-text.ts`, `lib/detect-links.ts` | Adapted | Typed rich text, parsing/highlight/link conversion into native documents; not HTML/JS object requirements. |
| `lib/selection.ts`, `lib/extmarks.ts` | Adapted | Managed selection policy and document marks; native coordinates/selected bytes remain authoritative. |
| `lib/tree-sitter/index.ts` | Adapted | Parser/client/highlighting/assets/extensions through managed services; native scene/editor resources handle display. |
| `lib/env.ts`, `lib/data-paths.ts`, `lib/terminal-palette.ts`, `lib/clipboard.ts` | Adapted | Explicit host environment/data paths, palette and clipboard services; no implicit Bun/Node global state. |

### 7.4 Every renderable export group

Paths are under `packages/core/src/renderables/`. Generic option values and typed
managed events from 003 remain deliberate adaptations for all option widgets.

| Export(s) | Scope | Direction |
| --- | --- | --- |
| `Box`, `Text`, `TextNode`, `TextBufferRenderable` | In scope | Native box/text/view, inline rich content flattened into one native flow. |
| `EditBufferRenderable`, `Textarea`, `Input` | In scope | Native document/view/editor nodes; managed key/default/value/commit policy. |
| `Select`, `TabSelect` | Adapted | Typed `TValue` options/events, native nodes/text and geometry. |
| `ScrollBox` (including bar/content/viewport/wrapper exports), `ScrollBar`, `Slider` | In scope | Native scroll/slider geometry and requests; managed input policy and capture only. |
| `Code`, `Markdown`, `Diff`, `LineNumberRenderable`, `TextTable` | In scope | Parsing/highlighting/content composition on native scene/text resources; no managed layout/paint replica. |
| `ASCIIFont`, `FrameBuffer` | In scope | Font data/recorded or owned-surface drawing, checked buffer composition. |
| `Image`, `Video` | In scope | Native resource/node capabilities with media/transport/platform checks. |
| `EmbeddedTerminal` | In scope | Native terminal emulator resource composed in the existing scene. |
| `TimeToFirstDraw` | Adapted | Native presentation endpoint timing, not just paint/commit admission. |
| `composition/constructs`, `composition/VRenderable`, `composition/vnode` (`h()`, VNode helpers) | Excluded | Imperative constructors/tree operations are canonical. Present in 0.8.4, removed on upstream `main`; no managed reconciler requirement. |

### 7.5 Core package subpaths and companion packages

All `exports` entries in the pinned package manifests are accounted for here,
including auxiliary/test/runtime entrypoints. “Adapted” does not require a package
with the same JavaScript import name.

| Package / entrypoint group | Scope | Direction |
| --- | --- | --- |
| `@opentui/core` `.` | As above | All groups above, with the named exclusions only. |
| Core `./testing`: test renderer, mock keys/mouse/tree-sitter client, capabilities, spies, `ManualClock`, recorder/recorded frames | Adapted | Extend the production headless driver and owned snapshots; fake input/clock/parser services are acceptable, fake layout/hits/paint are not. |
| Core `./yoga` | Adapted | Preserve the standalone native Yoga capabilities through safe typed `LayoutTree`/`LayoutNode` and configuration APIs, with separate bridge metadata/ownership checks; not a restricted scene-backed substitute. |
| Core `./tree-sitter/update-assets`, `./parser.worker` | Adapted | Managed asset-update tooling and parser worker/cancellation service, no worker JS runtime. |
| Core `./node-assets` | Adapted | Equivalent packaged/parser asset discovery; exclude Node-specific module implementation, not asset capability. |
| Core `./runtime-plugin`, `./runtime-plugin-support`, `./runtime-plugin-support/configure`; Bun/Node plugin loading and platform FFI shims | Excluded | No runtime JS import interception, Bun plugins, `node:ffi`/`bun:ffi` portability layer or runtime module registry loading. Core typed plugin/slot behavior above stays in scope. |
| `@opentui/keymap` `.`, `./extras`, `./extras/graph`, `./addons`, `./addons/opentui`, `./opentui`, `./testing` | Adapted | Commands/bindings/layers/chords, dispatch/interception/disambiguation, metadata/extensions, graph/lookup/formatting, universal/OpenTUI addons and test tools as typed C#. Integrate with one existing focus/input dispatcher. |
| Keymap `./html` | Adapted | Host-neutral key-name/modifier normalization, capability metadata and host-adapter contract; actual DOM `KeyboardEvent`/`MutationObserver` integration is browser-specific and not a .NET terminal API. No browser host support claim. |
| Keymap `./react`, `./solid`, `./runtime-modules` | Excluded | Framework bindings and JS runtime module loader, not the keymap engine. |
| [`@opentui/qrcode` `.`](https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/qrcode/src/index.ts) | In scope | Implemented in [Bbt.OpenTui.QrCode](../Bbt.OpenTui.QrCode/README.md): managed Model 2 encoder/data and native-scene QR renderable. |
| QRCode `./react`, `./solid` | Excluded | Framework adapters only. |
| `@opentui/ssh` `.` (errors, logging, server/builder/config, authentication/policy/middleware/handoff/session types) | Adapted | Idiomatic .NET SSH transport/authentication/cancellation and backpressure, native Session output completion and per-connection ownership. `ssh2`/Node streams are not dependencies. |
| `@opentui/react`, `@opentui/solid` and their JSX/reconciler/framework-specific exports | Excluded | No React/Solid runtime or package parity. Future frontends use the same managed scene primitives, never another layout/hit/paint authority. |
| `@opentui/three` `.` | Deferred [#131](https://github.com/moutansos/opentui-dotnet/issues/131) | 3D/WebGPU/physics integration is not decided or silently included by this ADR. |
| Three `./runtime-modules` | Excluded | JS runtime module loading regardless of the later 3D decision. |
| `packages/web` site and web UI; `packages/examples` app runners/build/publish scripts | Excluded | No site or JS application distribution port; examples remain behavioral references and managed sandbox scenarios, not a second frontend. |
| `@opentui/native` private build package; Core per-platform optional binary packages | Adapted | Exact native artifact/source/provenance/license acquisition and supported-RID packaging, not a Bun/Node distribution dependency or implicit eight-platform support. |

## 8. Verification evidence and handoff

The [prototype README](prototypes/native-scene/README.md) records prerequisites,
exact acquisition/audit/run commands, hashes and observed output. It validates a
real Context, Session, root, box and text, 100 captured cells, lease-blocked commit,
ordered memory output acknowledgement, presented hits, and all native destruction
on the creating OS thread, with setup/run/disposal invoked by a non-owner caller.
The matching npm artifact is available: no fallback/stub library was used.

The header's 270 checked declarations match the acquired library exactly. The
prototype compiles separate C layout assertions and C# layout checks, queries
ABI version 2, and performs no managed layout, hit-grid or paint traversal. It is
excluded from the solution and production build/package discovery. It does not
establish terminal/media behavior, finalization, arbitrary callbacks, full Unicode
parity, NativeAOT compatibility of future bindings or other RID support.

Parent-session baseline on unchanged production 0.5.11 (2026-11-16):
`dotnet script build.csx -- --test` passed 327 tests, 22 sandbox demos and host PTY
restoration cases; `dotnet script --disable-isolated-load-context build.csx -- --ci`
also passed package/acquisition/consumer/trimmed/single-file/NativeAOT checks with
zero warnings. This is **legacy baseline**
evidence, not a 0.8 migration test result. No production behavior changed here.

Subsequent issues must promote these observations into real production-wrapper/
headless-driver tests, including callback reentry/errors, phase/request limits,
staged accepted-prefix failures, disposal of detached resources, busy-owner
shutdown/finalizer mailbox, cross-owner rejection, stale handles/tickets/leases,
presentation under backpressure, Unicode cells and terminal restoration. Keep
per-slice results truthful until #104's complete cutover gate passes.
