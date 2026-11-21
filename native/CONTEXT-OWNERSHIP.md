# Context ownership foundation — #85

Integration-only, **not a usable NuGet/high-level API migration**. Same exact
0.8.4 commit, generated ABI 2, header and library trust roots as
[the generated ABI slice](GENERATED-ABI.md). No generator, lock, acquisition
policy, legacy test/demo/PTY method or mainline `--ci` semantics changed.

## Public API decision

`ResourceContext` is the explicit standalone, canonical owner for related
buffers/documents/views/styles/media. It creates one real Context immediately
on one persistent background OS thread, without a Session, terminal, hidden Yoga
tree or ambient owner. Defaults: **4,096 initial slots**, **1,000,000 cells per
buffer/renderer**. Both options must be positive. Initial capacity grows; neither
option is a total-memory budget. Raw option initialization uses the exact generated
size/version and zero flags/reserved bytes.
The worker starts with `Thread.UnsafeStart`: it does **not** inherit the caller's
ExecutionContext, AsyncLocal values, ambient correlation or caller culture. Worker
initialization uses process/thread defaults; carry any desired application values
explicitly. Starting an owner does not change the caller's ambient context.

`Invoke` / `InvokeAsync` dispatch whole operations, owner-inline when legal,
FIFO off-owner. Do not hold application locks across synchronous dispatch. Every
synchronous cross-owner call/release/close is rejected (not just a detected cycle).
Coordinate independent owners asynchronously using copied data. Waiting does not
pump the queue recursively. `InvokeAsync` cancellation cancels **waiting**, not
accepted work; admitted work settles before destruction. Do not synchronously
wait on an operation queued to the same owner from its own callback.
Dispatched actions are synchronous: never pass an async-void lambda. Async I/O
coordinates copied results through a later dispatch, not native pointers across await.

`NativeResource.ResourceContext` strongly retains the canonical owner. The base
now uses the complete generated **16-byte** `ot_handle`, including slot zero,
Context identity and generation. This is not a SafeHandle-sized integer or a
legacy uint-ID adapter. Checked wrappers in #86 onwards must take that owner
explicitly. Views retain their document as well; explicit document/native Session
destruction must retire exactly the dependent identities its contract invalidates.
Scene-node creation through the internal factory must pass `owningSession` (the
same exact Session used by the native create); other kinds must not pass that
ownership edge. The ledger stores only its complete Context/slot/generation value,
never a Session wrapper. Successful Session destruction retires exactly that
Session's registered scene nodes, **including detached nodes**, along with the
Session identity. Both explicit resource release and the shutdown participant use
this contract. `RetireSession` is only for **proven successful native Session
destruction**, never a BUSY rejection. No unrelated Session/node, lease, document,
view or buffer is retired. #88/#89 must preserve this explicit creation association;
later document/view wrappers need their own documented invalidation contracts.
The [text slice](CONTEXT-TEXT.md) requires an analogous exact owning document for
`TextView` and `EditorView` registrations. The owner links ledger records, not wrappers;
successful native document destruction retires every child registration without calling
native a second time, and destroying an individual view unlinks only that registration.
Those resources can carry a **weak** ledger reference to wrapper-owned cleanup state. On
successful retirement, this clears managed subscriptions and attached style references, including
on dependent and Context retirement. It cannot keep the graph alive or run application callbacks.
Unexpected stale-handle errors are not suppressed. Native kind/context/generation
validation remains authoritative; no universal borrower-retention rule is assumed.

### Canonical RenderContext handoff (#88 / #89)

The scene-backed RenderContext will expose **the same** `ResourceContext` used by
its Session, nodes, renderer and composable resources. Default convenience
construction owns that one complete group; explicit borrowing does not transfer
ResourceContext ownership, and the borrower must finish Session restoration and
destroy its own group before the external owner is closed. A host borrows this
owner's dispatcher, not another UI thread. Stop keeps the owner/Session/scene
reusable; final owner disposal closes/destroys it. Unrelated borrowed renderer /
scene pairs must reject before execution, never rebind or silently copy handles.

This is the **handoff contract**, not a claim that the old RenderContext has
migrated: its legacy Yoga/layout/paint implementation is untouched and still
incompatible. Adding another Context alongside that Yoga engine would be a false
migration. Actual inert Session/root construction, public ownership constructors
and host integration belong to #88/#89; standalone Yoga remains an independent
config/node owner, not a hidden Context/Session or a hosted layout backend.

## Lifetime, close and callbacks

Ownership graph: facade → NativeContext → owner state; resource → canonical facade
+ finalizable registration. The OS thread targets **only independent owner state**.
The ledger holds handles/kinds/release obligations, never wrappers or registration
tokens. Completed work clears its delegate before sleeping. All completions use
`RunContinuationsAsynchronously`. Finalizers only enqueue the preallocated release
record or set the preallocated close request and wake a Monitor. They never invoke
native/application code, wait for completion, resurrect a facade or truncate a
handle into IntPtr. There is no disposable wake handle for late finalizers to race.

Explicit release and finalization claim the same obligation. Successful native
bulk destruction retires the ledger; late child disposal/finalizers do no P/Invoke.
BUSY release keeps the identity and retry duty. Failed publication immediately
attempts cleanup and preserves **both** the primary and cleanup errors. Independent
cleanup attempts continue after a failure. The only loader lock is private and
module-initialization-only; independent Contexts have no global native-call lock.
Multiple BUSY cleanup results remain a typed retryable Context report, with every
independent owned error preserved in an inner aggregate; non-BUSY cleanup failures
are not silently treated as a retryable close.

States: Starting → Active → Closing / Blocked → NativeDestroyed → ThreadExited.
`Dispose()` closes ordinary admission and makes one immediate close attempt; on
BUSY it throws `NativeContextBusyException` with known observations (and an explicit
unknown-native-blocker fallback), **retaining** the live pointer, control seam and
OS thread. Ordinary children alone do not block native bulk destruction. New
ordinary operations reject; previously accepted operations and their nested calls
settle first. Successful close joins the thread; owner-thread close/join is rejected.

`DisposeAsync()` waits at most five seconds; `CloseAsync(timeout, cancellation)`
uses an explicit finite budget. Timeout/cancellation cancels waiting, not native
ownership. Complete outstanding output/restoration or release leases, then resume
close. Native/application callbacks cannot be interrupted by this timeout; no
thread abort is used. Finalization contains leaks for ordinary/leased graphs but
is **not** a terminal restoration guarantee. Abandoned Sessions needing transport
completion cannot be safely made to disappear by an implicit cancel.
The immediate attempt result and ongoing asynchronous close completion are separate.
BUSY leaves the close generation pending. A later non-BUSY cleanup/pump failure
faults **every existing asynchronous waiter** with the owned error/aggregate,
retains a still-live pointer, and stops automatic retry/timers for that generation.
After explicit control recovery, a new `Dispose`/`CloseAsync` call starts a fresh
generation. Later recovery/success can never turn an earlier failed waiter into
success. Timeout/cancellation cancels only that caller's wait, not the shared
generation or native ownership.

`NativeSessionShutdown` is an **internal state-only participant seam**, not a
transport or public Session. It requests close/restoration and pumps positive
budgets with monotonic u64 nanoseconds (equal allowed, backward rejected). AGAIN
returns through the queue; OUTPUT_PENDING waits for host delivery/ACK; WAIT_UNTIL
uses the native deadline through `TimeProvider` one-shot timers. No fixed 10 ms
polling, automatic ACK, replay or implicit terminal cancellation exists.
Explicit cancel discards output and is never reported as restoration; it does
not release leases. Drop-output preserves a held copied prefix and restoration.
The future transport must update the participant's copied-output/restoration
observations on the owner and call `WakeClose` after delivery/control progress.
After a non-BUSY close-generation failure, `WakeClose` alone does not restart it;
the caller must explicitly request a new close after addressing the reported error.
Clipboard shutdown uses its separate byte-valued domain and bounded scheduled
1–128 ms backoff when native reports pending; it never translates those bytes
as `ot_status`, spins, or frees a busy pointer.
It explicitly begins this independent shutdown even if a lease or Session blocks
native Context destruction before native reaches its own clipboard-cleanup stage.

Callback infrastructure distinguishes measurement, edit-observer and borrowed
writer phases. Measurement admits only explicitly designated header read-only
scene/style/layout/text/provider queries, **no flush (even empty), staging, release
mailbox processing, diagnostics drain or mutation**. Edit observers copy/queue
only; writers borrow bytes for one delivery and cannot mutate the Context.
Callbacks must catch exceptions, provide valid fallback/-1, and capture failures;
the outer boundary rethrows only after native returns, preserving native errors
and multiple callback errors. No native frame is unwound. #89 must preflush all
scenes sharing a Context **before** any measurement-capable operation; this slice
does not implement staging or pretend that a callback can flush it.

## Errors and diagnostics

`NativeException.Error` owns the direct status, operation, optional complete
resource identity, owner/current managed thread IDs, error-query result and copied
`ot_context_error` fields. The last error is a **status record, not a string** and
does not replace the direct status. Unknown statuses remain preserved. Handle
exceptions distinguish stale/wrong kind/wrong Context/wrong Session; wrong-thread
and busy are separate types. Local wrapper disposal throws ObjectDisposedException.

Capture occurs on the owner before cleanup/unrelated calls. Create failure has no
Context error record. Wrong-thread errors never borrow an older owner-thread
record. Restricted callbacks do no error/diagnostic query. Successful destroy is
never followed by a query of its freed pointer. Application diagnostics are not
automatically consumed on errors. Existing artifact Version/AssetPath/Sha256
diagnostics are preserved.

`DrainDiagnostics(0)` peeks queue pressure; up to 64 records are copied in order.
The native contract drops **newest**, with a cumulative saturating dropped count.
Owned records retain raw bytes, flags and replacement-decoded UTF-8 text (native
truncation can split a sequence), plus batch remaining/dropped counts. Copies
survive source mutation and Context disposal. Active callback/operation drains
are forbidden; no borrowed diagnostic pointers escape.

## Focused tests and reproduction

`OwnerVerifier` is nonpackable, with **no ProjectReference** to the broken legacy
package. It source-links the exact production generated ABI, strict loader and
new ownership/error/resource files. Tiny test consumers exercise those production
seams with real native buffers, leases, Sessions, scene measurements and callbacks;
they are not copied owner implementations, compatibility stubs or mock geometry.

```sh
dotnet tool restore
python3 native/AbiGenerator/toolchain.py
dotnet script --disable-isolated-load-context build.csx -- --native-restore --all-rids
dotnet script --disable-isolated-load-context build.csx -- --native-ci
python3 native/OwnerVerifier/verify.py
python3 native/AbiVerifier/verify.py
```

Normal restore never regenerates. Both verifier projects retain the unchanged
lock-bound, nonwriting production ABI check. Each gate builds/runs JIT, trimmed
self-contained JIT and NativeAOT. Large caches and unique verification outputs
live under `/tmp/opencode`; successful owned scratch is deleted, failure diagnostics
are retained. CI adds the honestly named `native-context-owner-contract` gate;
acquisition/raw ABI/main/full-`--ci` gates keep their prior meanings.

Coverage includes startup rejection/worker completion; FIFO/inline/admission/release
races; real thread affinity; slot reuse, stale/kind/context/Session errors; two
Contexts concurrently executing native code while one is held in a real measure
callback; double/late disposal and ordinary-child bulk invalidation; actual
child/whole-graph/leased-graph finalization plus both mailbox orderings; real BUSY
lease release/retry, copied output and memory-transport terminal restoration;
bounded waits/cancellation, explicit cancel/drop-output semantics; native-deadline
timers with a manual clock; real edit/measure/writer callback error/reentry
boundaries; primary plus real native cleanup failure; clipboard service cleanup.
Review regressions additionally cover an inherited `AsyncLocal<Holder>` whose
owner/child references are assigned **after** Context creation; later real copied-
output delivery failure reaching all existing close waiters and surviving recovery;
and exact Session-owned root/detached-node retirement while unrelated resources and
an unrelated lease keep the Context alive. Explicit Session destruction and a real
DONE-qualified stale frame lease also exercise this ownership edge and BUSY rejection.

**Evidence boundaries:** the pinned implementation sanitizes invalid checked scene
measurements **without logging**, although its header says a warning is queued
(`context.zig` sanitization, upstream test “Context scene measure maps invalid host
sizes to zero without a Yoga warning”). No checked diagnostic-injection API exists.
The focused tests therefore prove real empty/pressure drains and separately label
owned-record/UTF-8 conversion tests; they do **not** claim real queue-overflow,
drop-newest ordering or native truncation generation. Likewise, real clipboard
cleanup is tested, but deterministic worker BUSY is not manufactured: backoff-policy
checks are explicitly controller-only. These limits must remain visible in review.

No #86 resource-surface migration, #88 transport, #89 staging/scene/widget work,
parallel geometry authority, legacy compatibility, packaging or full CI is claimed.

## Observed evidence (2026-11-17)

Linux x64, .NET SDK 10.0.114, exact locked native library/header:

- `OwnerVerifier/verify.py`: **167 assertions each** under JIT, trimmed
  self-contained JIT and NativeAOT; zero build/publish warnings. This includes
  multiple real BUSY releases remaining retryable, unexpected stale-release
  reporting, ambient-ExecutionContext graph collection, later asynchronous close
  failures remaining failed after recovery, exact Session-node retirement, and
  both ordinary and DONE-qualified stale leases requiring release.
- Before the grouped review fixes, all three newly added focused regressions
  reproduced their expected failures against the unchanged initial production
  snapshot. The focused selectors are `ambient-context`, `late-close-failure`
  and `session-children`; the normal no-argument gate includes all of them.
- Unchanged `AbiVerifier/verify.py`: full raw resource/callback/Yoga/layout matrix,
  generator negatives/determinism/lock-bound MSBuild regressions, loader rejection
  and unload checks, JIT/trim/AOT all passed with zero warnings.
- Official `--native-restore` and `--native-ci --offline`: strict locked assets restored;
  immutable replay/acquisition checks **155 assertions**, zero fixture HTTP calls.
- Successful unique verification scratch was removed. Failed iteration diagnostics
  were retained; shared caches and unknown trees were not deleted.
- No full legacy package build/test/demo/PTY/consumer pass is asserted. Those
  projects remain intentionally incompatible until their migrations and #104.
