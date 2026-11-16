# Decision: imperative application API and compatibility contract

Tracks [#35](https://github.com/moutansos/opentui-dotnet/issues/35), stage A,
delivery milestone 1 (hosted tree).

**Status: accepted design; partially implemented.** This document specifies the
contract for subsequent runtime/widget issues. **Proposed** below means a design
commitment, not an API available in the package. The
[illustrative examples](examples/imperative-api.md) are proposed application
examples; their compiling sandbox counterparts belong to the implementation issues.
The [runtime guide](../Bbt.OpenTui/Runtime/README.md) and
[renderable guide](../Bbt.OpenTui/Renderables/README.md) describe today's APIs.

**Migration supersession:** [004: native scene architecture](004-native-scene-architecture.md)
supersedes this decision **only where it conflicts with the planned 0.8.4 rebase**:
the 0.5.11 reference as a migration target (§1), hosted managed layout/paint ownership
(§2/§5), backend allocation/run-end disposal and unrestricted renderer/context
pairing (§3), caller-thread setup notifications (§3/§4/§6), the managed follow-up
layout/hit-grid algorithm and readable framebuffer paint hooks (§5/§6), and
low-level API/subset exclusions (§7). Production remains on 0.5.11 until the
integration cutover; historical “implemented” statements below describe that line.
Persistent identity/tree construction, detach versus recursive disposal, typed
options/events, focus/default-cancellation ordering, coordinate units, synchronous
callback error boundaries, single-run dispatch and explicit shutdown/join remain
in force unless 004 names a deliberate change. This document and its examples
are not globally withdrawn or evidence that 0.8 migration is implemented.
Standalone `LayoutTree`/`LayoutNode` capabilities remain preserved through 004's
isolated, separately reviewed native Yoga bridge; only their role as the hosted
scene's layout authority is superseded, not the standalone API contract.

## 1. Reference and boundaries

The fixed behavioral reference for this decision is OpenTUI
[`4954312d749f71e80664aa8b0e8a75384186eb99`](https://github.com/sst/opentui/tree/4954312d749f71e80664aa8b0e8a75384186eb99),
specifically [types.ts](https://github.com/sst/opentui/blob/4954312d749f71e80664aa8b0e8a75384186eb99/packages/core/src/types.ts),
[renderer.ts](https://github.com/sst/opentui/blob/4954312d749f71e80664aa8b0e8a75384186eb99/packages/core/src/renderer.ts),
[Renderable.ts](https://github.com/sst/opentui/blob/4954312d749f71e80664aa8b0e8a75384186eb99/packages/core/src/Renderable.ts),
[KeyHandler.ts](https://github.com/sst/opentui/blob/4954312d749f71e80664aa8b0e8a75384186eb99/packages/core/src/lib/KeyHandler.ts),
and [Input.ts](https://github.com/sst/opentui/blob/4954312d749f71e80664aa8b0e8a75384186eb99/packages/core/src/renderables/Input.ts).
This is a source comparison, not a claim that upstream examples were executed.

The **native ABI pin remains OpenTUI 0.5.11**, commit
`6b9863ea7c5fae22bfebb23c242ddcc4c2b0aa0e`, in
[`native/opentui.lock.json`](../native/opentui.lock.json). The earlier foundational
renderable comparison used `ac753b48d386707a931dcf881d0741905b64b4f9`.
Neither behavioral reference upgrades the binary. Bind missing operations against
the native pin, update the export inventory and wrapper verification when needed,
and record unavailable operations explicitly.

## 2. One application model

```text
CliRenderer (application host: lifetime, UI dispatch, input, scheduling)
  Context -> RenderContext (owns renderables and one LayoutTree/Yoga model)
    Root -> persistent Renderable tree
  backend -> Rendering.Renderer (native output, buffers, commit)
```

- **Implemented:** `CliRenderer.Root` is exactly `CliRenderer.Context.Root`.
  `Rendering.Renderer` remains the low-level native backend; `RenderContext`
  remains the tree/layout owner. A context has at most one executing host.
- Construct from a host using `new BoxRenderable(host.Context, "panel")`,
  `new TextRenderable(host.Context)` or `new CustomWidget(host.Context)`.
  This is the canonical construction convenience for built-ins and custom widgets;
  no host constructor overload or implicit context allocation is required.
- Constructors register resources with the context, but do not attach them.
  `host.Root.Add(panel)` and `panel.Add(child)` establish the tree. Applications
  mutate properties, call `Focus()`/`Blur()` (**implemented**, #42), and request redraw via
  `RequestRender()`. They do not recreate a render tree for each frame.
- A future frontend uses these same public constructors, tree operations,
  properties, subscriptions and disposal. It may retain application state or diff
  descriptions, but must not create another authoritative renderable tree, layout
  cache, focus manager, input reader or dispatcher.
- Custom widgets derive from `Renderable` (or an appropriate built-in), use
  `Check()`/`CheckMutable()` and `Set(ref field, value)` for state, and override
  `RenderSelf(OptimizedBuffer)` and `DisposeResources()` as needed. Proposed input
  defaults use protected `OnKeyDown(KeyEventArgs)` and `OnPaste(PasteEventArgs)`
  overrides after public handlers (**implemented**, #42); built-ins use the same hooks. Applications
  and frontend adapters do not need internal registration APIs.

## 3. Ownership and lifetime

These resource rules preserve the implemented host/tree contract.

| Resource or operation | Ownership and observable effect |
| --- | --- |
| `new CliRenderer(width, height)` / `CreateTerminal()` | Host creates and owns its context; backend creation is deferred to `RunAsync`. Terminal construction does not acquire terminal modes. |
| `new CliRenderer(renderer, context)` | Both supplied objects are borrowed. Caller keeps them alive and exclusively available through run shutdown and host disposal. There is no implicit ownership transfer. |
| `new CliRenderer(renderer)` | Backend is borrowed; omitted context is created and owned by the host. |
| Owned backend | Disposed when the run ends, including startup/input/paint failures; never created if an unused host is disposed. |
| Owned context | Disposed by `DisposeAsync`, not by `Stop` or normal run completion. Owns root, Yoga nodes and every registered renderable, including detached nodes. |
| `Add` / `InsertBefore` | Attach/reorder/reparent within the same context. They do not transfer resource ownership. Invalid indices, cycles and cross-context moves throw before mutation. |
| `Remove` | Detaches without disposal; clears computed bounds. The same subtree may be reattached to its context. Returns false for a non-child. |
| Renderable `Dispose()` | Idempotent recursive subtree disposal, detach and native-resource cleanup. The node cannot subsequently be reused. |
| Custom resources | A widget disposes resources it creates in `DisposeResources`; supplied resources are borrowed unless an explicit API says otherwise. Context cleanup reaches detached custom widgets too. |
| Frame buffer passed to hooks | Borrowed for that pass only. Do not retain, dispose, resize or commit it. Copies returned by capture own their data and survive shutdown. |

Declare supplied resources outside the host's `await using` scope so disposal
occurs in host, context, backend order (see the static-screen example). A caller
must not dispose a borrowed context/backend while the host uses it. Concurrent
low-level rendering against a hosted context/backend is unsupported.

### Host states

1. **Created:** set up the tree on one application thread. `Post`/`InvokeAsync`
   reject queued work before a run. `Stop()` is a no-op here.
2. **Running:** `RunAsync(token)` acquires context execution before returning its
   task; dispatch may be submitted immediately. Startup, initial `Resized`, initial
   layout/paint and then queued work execute on the UI thread. Only one run is
   allowed per host, including after failed startup.
3. **Stopping:** `Stop()` is safe from any thread, including callbacks. It requests
   shutdown without waiting. Cancellation and input EOF also request normal stop.
   Queued invocations that do not execute are canceled; queued posts are discarded;
   new queued work is rejected. An already executing callback finishes.
4. **Stopped:** awaiting the run joins input/UI execution, disposes an owned
   backend, restores owned terminal modes and releases context execution. The
   context remains available on the caller's application thread. To run that tree
   again, use a new host and an available backend while its owner stays alive.
5. **Disposed:** `DisposeAsync()` is idempotent stop/join plus owned-context cleanup,
   and is valid before startup. Borrowed resources survive. The host cannot run or
   accept queued work again. Disposing the host that owns a context invalidates
   all its nodes, attached or detached.

Always observe `RunAsync` for run/cleanup failures; `DisposeAsync` joins a failed
run without rethrowing that run failure. Await shutdown outside UI callbacks.
Callbacks call `Stop`, never synchronously wait for the run or dispose the host.
Owned terminal shutdown joins input, disposes the native backend (ANSI restoration),
then restores raw input mode/releases the terminal lease. `RunAsync` completes
only after cleanup; cancellation is successful completion unless cleanup fails.

## 4. Dispatcher and callback contract

- Before/after execution, one caller-controlled application thread may access the
  context. During execution, construction, reads, property mutation, tree changes,
  subscriptions, focus and node disposal belong to the host UI thread. Retained
  child collections and custom fields are not thread-safe snapshots.
- `CheckAccess()`/`VerifyAccess()` describe the active UI thread, not permission to
  queue work. `Stop`, `Post` and `InvokeAsync` can be called from other threads;
  host `RequestRender`, `Resize` and `CaptureFrame` require UI access. Before
  startup use `node.RequestRender()` or `context.RequestRender()`.
- `Post(Action)` always queues in FIFO enqueue order, even on the UI thread.
  `InvokeAsync(Action)` queues off-thread and runs inline on the UI thread.
  A callback is synchronous and nontransactional; an exception does not roll back
  changes it already made. FIFO does not impose an ordering between racing producers.
- An `InvokeAsync` callback failure faults its returned task and leaves the host
  running. Unhandled `Post`, runtime-delivered event, startup, input and paint
  failures stop the run and fault `RunAsync` after cleanup. Multiple cleanup failures
  are retained on that task. Events raised synchronously by a dispatched mutation
  follow that dispatch's error boundary; notification delivery stops at an exception.
- No `async void` handlers or implicit async event processing. There is no proposed
  `Post(Func<Task>)`/`InvokeAsync(Func<Task>)` contract here. The application owns and
  awaits async I/O, catches its failures there, then dispatches results. Observe both
  the application work and run tasks, and cancel/join owned work during shutdown.
- Invocation completion acknowledges execution, **not presentation**. A capture
  returns the last committed frame, not a promise to paint first. A3 coalesces dirty
  state into paced frames; use `FrameRendered` commit observation and the manual-clock
  headless driver rather than timing sleeps or dispatch barriers as presentation fences.

The native global lock serializes ABI access; it is not the managed UI dispatcher.

## 5. Layout, coordinates and frame phases

**Implemented:** `LayoutOptions` is the authoritative immutable style. Assigning
`node.Layout = node.Layout with { Width = 20 }` updates the same Yoga node and
invalidates the context. Assigning a fresh style resets previous values. Any future
upstream-like `Width`, `Height`, `Padding`, etc. convenience property must read
`Layout` and replace it with `Layout with { ... }`; it must not store a second value
or bypass validation/invalidation. Root dimensions come from the backend each frame.

| Quantity | Unit and origin |
| --- | --- |
| Backend dimensions, buffer drawing, `CellRect Bounds` | Terminal cells, zero-based top-left, X right/Y down; bounds are absolute frame coordinates after layout, not parent-local. Rectangles cover `[X, X + Width)` and `[Y, Y + Height)`. |
| Yoga layout | Floating-point points (one point maps to one cell) or explicit percent/auto/undefined. Bounds round computed offsets/sizes as documented by the existing tree; do not use `Bounds` as writable style. |
| Proposed pointer payload | `Position`: absolute frame cells; `LocalPosition`: relative to the current recipient's border-box origin. Decode terminal one-based coordinates once at input ingress. Scroll offsets are separately named content-cell coordinates. |
| Text strings | Managed UTF-16 values encoded as UTF-8 at the native boundary. Neither a C# string index nor UTF-8 byte count is a display-column offset. |
| `EditBuffer.Cursor` | Zero-based logical row and native display column. `LogicalCursor` adds the flattened display-column offset; `VisualCursor` is the viewport-relative wrapped position. |
| Existing text/editor selection offsets | Half-open native display-column offsets in the buffer's flattened text coordinate space. Use native mapping for logical/visual rows and grapheme boundaries, not `string.Length` arithmetic. |
| Proposed input length constraints | `MinLength`/`MaxLength` count extended grapheme clusters (C# text elements), not UTF-16 units, bytes or display cells. Truncation keeps whole clusters. Native cursor/selection offsets retain their display-column units. |

For example, `界` occupies two cells but one scalar/text element; `e\u0301` is
two UTF-16 units but one text element and usually one cell. Width comes from the
native width method. Unit conversions must be explicit; do not slice a string
with an editor column. #45–#47 must verify Unicode mapping at the pinned backend.

**Implemented painting:** mutations mark dirty; `RequestRender` requests work, not
an immediate recursive frame. Low-level `Context.Paint`/`Render` are synchronous
passes. `BeforeRender` → `RenderSelf` → `AfterRender` runs for the node before its
children, with inherited clip/opacity; `AfterRender` does not mean after descendants
or presentation. Tree/style mutation and recursive rendering are prohibited during
paint. `RequestRender` during paint preserves invalidation for another pass.

**Implemented frame phases (#37/#41):** dispatched updates/input → pre-layout lifecycle
passes → Yoga layout → geometry/viewport synchronization → paint → native commit.
The hit grid built during paint is implemented (#43). Layout-dependent viewports synchronize
in the geometry phase, before paint and before input or cursor consumers can observe
the frame; `RenderSelf` only draws. `TextRenderable` sets its native content viewport
there. Geometry callbacks may invalidate one follow-up layout/geometry pass in the
same frame. A request made during that follow-up stays dirty for a later frame;
there is no recursive layout or unbounded synchronous fixed-point loop. Paint remains
mutation-free. Skipped commits retain dirtiness for a scheduled retry. **Implemented
in A3 (#37):** pre-layout frame callbacks, live leases, monotonic-clock pacing, commit
observation and a deterministic production-host driver. **Implemented in A5 (#40):**
that driver delivers input, resize and EOF through the host's input-source seam and
detects bounded idle versus live loops. See the runtime guide for control and lease
ownership, and the renderable guide for the lifecycle phase contract.

## 6. Typed events and focus (proposed unless marked implemented)

New public events use PascalCase `EventHandler<TPayload>` with a typed payload,
not string event names, `object[]`, or a public EventEmitter. `sender` is the
publisher. Payload data is read-only; only input cancellation flags may change
during dispatch. Handlers run synchronously on the UI thread in subscription order.
Notification events cannot cancel state changes that have already occurred.

| Publisher / event | Payload contract |
| --- | --- |
| Host `Resized` (**implemented**) | `TerminalSize(Width, Height)` in cells; initially and after backend resize, before painting. |
| Renderable `BeforeRender`, `AfterRender` (**implemented**) | Existing `Action<Renderable, OptimizedBuffer>` signatures remain frame-scoped drawing hooks. |
| Host and renderable `KeyDown`, `KeyUp` | `KeyEventArgs`: normalized `Key` string (e.g. `"tab"`, `"enter"`, `"escape"`), typed modifier flags, event kind (press/repeat/release), text when provided, raw sequence and protocol source. Optional protocol fields remain optional; legacy terminals cannot synthesize reliable key releases. |
| Host and renderable `Paste` | `PasteEventArgs`: owned read-only raw UTF-8 bytes, decoded `Text`, optional protocol metadata; one paste is not a series of synthetic keys. |
| Host `FocusChanged` (**implemented**, #42) | `FocusChangedEventArgs`: nullable `Previous`/`Current` renderable references and typed reason (`Explicit`, `Hidden`, `Detached`, `Disposed`, `Unfocusable`). Terminal focus is a separate signal, not widget focus. |
| Renderable `GotFocus`, `LostFocus` (**implemented**, #42) | Same focus transition payload. `Focused` remains a read-only boolean property, avoiding a property/event naming collision. |
| Input `ValueChanged` | `ValueChangedEventArgs`: `OldValue`, `Value`, typed origin (user edit, paste, programmatic, undo/redo). Only effective value changes notify. |
| Input `ValueCommitted` | `ValueCommittedEventArgs`: previous committed value, `Value`, reason (`Blur` or `Submit`). A changed commit baseline is stored before notification. |
| Input `Submitted` | `SubmitEventArgs.Value`: accepted value snapshot. Enter commits changed value first, then notifies submission even if unchanged. |
| Renderable `AttachmentChanged`, `GeometryChanged` (**implemented**, #41) | `AttachmentChangedEventArgs` identifies the node, previous/new parent, typed reason and attachment/effective visibility. `GeometryChangedEventArgs` carries the previous and new absolute `CellRect`. |
| Select `SelectionChanged` (**implemented**, #44) | `SelectionChangedEventArgs<TValue>`: `PreviousIndex`, `Index` and the nullable typed `Option`. Raised after the state is stored, when navigation, assignment or option replacement changes the index or the selected option. Only effective changes notify. |
| Select `ItemSelected` (**implemented**, #44) | `ItemSelectedEventArgs<TValue>`: `Index` and the typed `Option` that was activated. Activation never changes the selection, so the two events stay distinct. |

**Typed option values (resolved for #44):** a select is generic over its option value,
`SelectRenderable<TValue>` with immutable `SelectOption<TValue>(Name, Description, Value)` records,
instead of upstream's untyped `value?: any`. Applications choose `TValue` (an id string, an enum, a
domain object); events and `SelectedOption` return it without casts. Later option-bearing widgets
(#50) follow the same shape. Shared widget key handling uses `KeyBindingMap<TAction>` with explicit
defaults, overrides and aliases rather than string-named actions.

Input payloads additionally expose nullable `Target`, `CurrentTarget`,
`DefaultPrevented`, `PropagationStopped`, `PreventDefault()` and
`StopPropagation()`. Target is the initial focused node (or pointer hit/capture
target); current target is the publisher currently receiving the event. Flags are
monotonic for that dispatch; changing a retained payload after dispatch has no effect.
The bytes/value data may be retained, but renderable references can later be disposed.

**Implemented in A4a (#38):** host `KeyDown`, `KeyUp`, `Paste`, typed legacy
payloads and independent cancellation flags, incremental UTF-8/escape parsing and
bracketed paste, bounded buffering and deterministic EOF/timeout/cancellation.
Host listeners snapshot at entry. Legacy bytes cannot report releases; normalized
test injection can. **Implemented in B2 (#42):** one focused target, keyboard/paste
routing and default hooks. See the [focus contract](../Bbt.OpenTui/Runtime/README.md#focus-and-keyboardpaste-dispatch).

### Keyboard/paste ordering and cancellation

1. Snapshot the initial focus target and the host/target listener lists at dispatch
   entry. Run global host handlers first, in subscription order.
2. If propagation continues and the original target is still eligible and still
   focused, run its public handlers. Keyboard/paste does not additionally bubble
   through ancestors in this subset.
3. Revalidate after every callback. If the original target is no longer focused,
   attached, effectively visible or alive, skip its remaining delivery/default.
   A new focus target never receives the same in-flight event. Subscription changes
   take effect on the next event; snapshotted listeners remain subject to eligibility.
4. Run the original target's default action only if its stage was reached, it is
   still eligible/focused, and `DefaultPrevented` is false. `KeyUp` has no text-edit
   default. Value notifications caused by an action run after its state mutation,
   before the next input event or frame.

`PreventDefault()` suppresses built-in/custom default actions but allows remaining
user listeners and target delivery. `StopPropagation()` stops subsequent listeners
and routing stages but does not itself cancel a default at a target already reached.
Thus a global stop prevents reaching the widget at all, while a target handler that
wants both effects calls both methods. Pointer routing preserves the distinction: a stop ends the
ancestor walk, and a default already reached still runs unless `PreventDefault` was also called.

**Deliberate managed differences:** at the reference revision, global
`preventDefault` also skips internal renderable handlers, and their snapshot is
taken *after* global handlers. We instead separate cancellation from user observation
and freeze the target at dispatch entry. This makes focus-changing shortcuts and
validation deterministic without accidentally delivering a key to a newly focused
field. Upstream handler logging/continuation is replaced by the error boundaries in
section 4. These are explicit adaptations, not claims of exact event-loop parity.

### Focus transitions and field commits

**Implemented in B2 (#42).** One context owns one focused target, exposed by the host; nodes expose
  `Focusable`, `Focused`, `HasFocusedDescendant`, `Focus()` and `Blur()`.
  `Focus()` is a no-op when already focused or ineligible (not focusable, detached,
  effectively hidden); disposed-node access follows existing throwing semantics.
  `Blur()` on an unfocused live node is a no-op. Focus may be established on an
  attached tree before `RunAsync` and is delivered on the caller's application
  thread then, like other setup mutations.
- Eligibility includes ancestor visibility and attachment to `Context.Root`.
  Hiding/detaching/disposing a focused subtree clears focus and relevant input,
  capture and live registrations. Remove does not remove the context's ownership.
  Reattachment does not automatically restore focus. Tab traversal is explicit
  application policy; it is not imposed on editors.
- For a normal A → B transition, commit the focus state/ancestor flags atomically,
  then deliver A's blur value commit (if changed), A's `LostFocus`, B's `GotFocus`,
  and host `FocusChanged`. All observe the updated focus state. Focus requests
  made inside these notifications are queued until this transition finishes and
  are revalidated before the next transition. Ineligible/disposed recipients are
  skipped, and pending transitions never deliver to disposed nodes.
- Focus cleanup on disposal/shutdown releases registrations without treating
  teardown as form submission or a blur value commit. Ordinary explicit blur,
  hide and detach commit changed field values. #41/#42 must test reentrant
  removal/disposal, not just direct focus calls.
- #47's input maps upstream `input`/`change`/`enter` to
  `ValueChanged`/`ValueCommitted`/`Submitted`. Programmatic `Value` replacement
  normalizes a single-line value, moves the cursor to its end and emits a change
  if effective text differs; it does not submit. Focus establishes the commit
  baseline. Enter enforces minimum length, commits if changed, then submits;
  blur commits changed text without requiring minimum length. Newlines are stripped
  and maximum length truncates at a text-element boundary for initial values,
  replacement and paste. Notifications carry snapshots, not a live `Value` getter;
  reentrant edits are separate changes. If a commit handler disposes the field,
  subsequent submission is skipped. Broader validation remains application code.

## 7. Supported subset against the fixed behavioral reference

“Implemented” describes the current repository; “proposed” requires the linked
implementation work. No row promises full parity with upstream's entire class.

| Upstream surface / behavior | Managed subset and status | Adaptation / remaining work |
| --- | --- | --- |
| `CliRenderer`, `root.add`, render context | **Implemented:** composed host, `Root.Add`, persistent context/tree | Upstream renderer implements its context interface; managed host exposes the existing owned/borrowed `Context`. |
| Tree identity, add/remove/destroy | **Implemented:** ordered insert/reparent/remove, recursive `Dispose` | Immutable IDs; reference identity; duplicate-ID lookup returns first match. Remove detaches; context retains ownership; invalid operations throw. No separate nonrecursive destroy. |
| Layout and style setters | **Implemented:** typed `LayoutOptions`, Yoga, box/text properties | One style authority; no CSS strings, logical edges/RTL, baseline callbacks or aspect ratio. Any future aliases forward to `Layout`. |
| Paint hooks, visibility, z-index, opacity | **Implemented:** frame-scoped hooks, inherited clipping/opacity, stable paint order | Paint cannot mutate tree/style; `AfterRender` is before children. Full foundational subset is in the renderable guide. |
| `requestRender`, live requests, frame events | **Implemented:** coalesced/paced invalidation, disposable live leases and pre-layout callbacks, typed `FrameRendered`, pause/resume, skipped-commit retry | One target FPS cap, synchronous callbacks, monotonic `TimeProvider`; node leases suspend while hidden/detached. `Start` requests continuous frames; `Stop` retains single-run shutdown semantics. |
| Renderer stop/destroy and terminal setup | **Implemented:** inert construction, one `RunAsync`, `Stop`, `DisposeAsync` | Explicit async join, deterministic ownership, one managed UI thread. No restart of the same host or automatic Ctrl+C policy. |
| Key/paste decoding and terminal negotiation | **Implemented:** #38 legacy UTF-8/CSI/SS3 keys, modifiers, typed host events and one logical bracketed paste; #39 native capability negotiation, kitty keyboard/modifyOtherKeys, host-level mouse and terminal focus events | Bounded buffering, owned payloads, explicit Escape timeout and EOF/cancellation behavior; enhanced keys only after negotiation. No synthetic legacy releases or automatic Ctrl+C policy. |
| Focus and input interception | **Implemented (#42, #43):** one focused target, queued transitions, keyboard/paste snapshot routing, default hooks, and pointer bubbling with drag capture | Snapshot-at-entry and independent default cancellation; explicit Tab policy and fail-fast runtime event errors. `Unfocusable` is an additional clear reason. A wheel that misses the tree goes to the focused node. |
| Lifecycle/layout notifications, hit routing | **Implemented (#41, #43):** attach/detach/show/hide/dispose notifications, pre-layout lifecycle passes, one bounded geometry follow-up, one registration cleanup path, and a hit grid published with the presented frame | No second widget layout engine. Hit testing consumes the geometry snapshot rather than duplicating layout. A skipped commit keeps the previous grid. |
| Select and widget key bindings | **Implemented (#44):** `SelectRenderable<TValue>`, typed options and events, keyboard defaults, `KeyBindingMap<TAction>` defaults/overrides/aliases | Effective-change `SelectionChanged`, one clamping `SelectedIndex`, no ASCII fonts or kitty base-layout matching; see the [renderable guide](../Bbt.OpenTui/Renderables/README.md#select-and-key-bindings). |
| Editor, textarea, input | **Partial:** #45 implemented, #46/#47 proposed | `EditBufferRenderable` owns one native `EditBuffer`/`EditorView`, synchronizes its viewport from layout and drains content/cursor events. Textarea and input add keyboard defaults, grapheme-counted limits and commit/submit. |
| Scroll, tabs, sliders | **Proposed:** #48–#51 | Geometry/input contracts extend the same tree; no current widget parity claim. |
| Styled text and cross-renderable selection | **Proposed:** #52/#53 | Current `TextRenderable` is plain-text-only; native text/edit primitives are not a complete rich-widget API. |
| JS EventEmitter, promises, React/Solid adapters | **Unsupported as APIs:** C# events, tasks and imperative primitives instead | Frontends may translate operations; no JSX/runtime dependency or public string event bus. |
| Images, debug overlay, external-output modes, full upstream terminal API | **Outside this contract** | Only the documented native/managed subset and Linux x64 terminal host are supported. New upstream features do not implicitly become managed guarantees. |

## 8. Implementation and verification handoff

- #36 supplies the existing lifecycle/dispatch rules; #37/#40 supply deterministic
  scheduling/commit observation and the production headless driver.
- #41/#42 turn the phase/focus/event ordering above into observable-behavior tests:
  listener order, both cancellation flags, focus change during global/target
  delivery, hide/detach/dispose during callbacks, and cleanup of registrations.
- #44–#47 turn the focused form into a compiling example, verifying actual
  native editor operations, programmatic replacement, commit/submission ordering,
  and wide/combining/emoji input limits and cursor units.
- #28 and runtime follow-ups can promote the static/custom examples to sandbox
  checks. Assert captured cells, ownership after stop/disposal and hook ordering
  through public operations, using production native wrappers and #40's shared
  `HostedRuntimeDriver`. Avoid duplicate mock trees or timer-dependent tests.
- This decision adds documentation only. Changes to shared rendering/widget
  behavior in later issues must run affected tests and sandbox/PTY checks. Keep
  the status table, examples and current API guides synchronized as proposals land.
