# Generated native ABI — #84

Integration-only, **not a usable 0.8 NuGet package**. Exact upstream 0.8.4,
`d4a2af24ba50636da5f222367f91746a1bf89644`, linux-x64/glibc, checked ABI 2.
The public Context owner and legacy wrapper migrations belong to subsequent
issues. No compatibility backend, exception/no-op shim or mock geometry exists.

## Generator decision

Compared **ClangSharpPInvokeGenerator 18.1.0.4** (published, pinned alternative)
with a purpose-built compiler-backed emitter:

| | ClangSharp | Chosen emitter |
| --- | --- | --- |
| C frontend | libclang + libClangSharp native deployment | Same LLVM compiler frontend via its stable C API; small Python `ctypes` adapter |
| Declarations/layout | General-purpose C/C++ binding generator, broad configuration surface | Deliberately narrow normalized typed model; unsupported declarations, attributes, packing, unions, bitfields, conventions and variadics fail closed |
| Context policy | Still needs separate ownership/nullability, version initializer and draw-record policy | Explicit reviewed JSON plus small C# emitter |
| Verification | Still needs actual managed layout, stale-file, loader and real callback/AOT tests | Included, with independent C compiler prototype/constant/layout probes |
| Deployment | .NET tool, libclang and libClangSharp packages/versions must agree | Python standard library, one checksum-pinned libclang runtime, host C compiler |

**Decision:** use the purpose-built emitter. This is not a regex C parser or
hand-calculated layout table. Clang provides canonical types, calling conventions,
array lengths, record sizes/alignments and every field offset. A second C frontend
compiles reconstructed prototypes with `_Static_assert` and
`__builtin_types_compatible_p`, executes `_Generic`/integer constant probes and
independently observes layouts. Negative signed values, unsigned high bits,
aliases and multiplication expressions are compiler-evaluated. Recursive Clang
attribute checks cover fields, typedefs and parameters; compiler preprocessing
also exposes `_Pragma` and pragma-producing macros. Unannotated normalized record
copies are laid out by the C compiler and compared with source sizes, alignments
and offsets, catching unsupported layout attributes even through included types.
Callback fields use fresh, unannotated pointer typedefs reconstructed from their
canonical signatures; original callback aliases cannot carry hidden alignment
into the natural-layout oracle. Included and multilevel callback aliases are
covered by negative tests; callback arrays remain explicitly unsupported.
There is no hand-written layout calculator. ClangSharp would
not remove the project-specific policy/verification work; its broader C++ surface
and second native deployment component do not help this intentionally small C
contract. The alternative was evaluated by published package/API architecture;
we do not claim a comparative ClangSharp runtime benchmark.

Pinned frontend: NuGet `libclang.runtime.linux-x64` **18.1.3.2**, compiler
**18.1.3**, LLVM commit `c13b7485b87909fcf739f62cfa382b55407433c0`.
The installer verifies package SHA-256
`19258e33c2e785c59e6aec7d9851938a4e2c0c4ff27d2a878f43a890c2c2d34e`;
every frontend load also verifies extracted library SHA-256
`e837f01f74f2306a2904394c4641bc64c4ad93a1426e5f7226995030f9f2ce09`.
Installation is explicit and scoped to `/tmp/opencode/opentui-abi-toolchain`,
never a system install or a normal restore/build side effect. `LIBCLANG_PATH`
may name another copy of those **same exact bytes**, not another compiler.
The independent probe uses `CC` (default `cc`), GCC/Clang C11 on linux-x64.
Observed locally with GCC 16.2; Ubuntu CI supplies Clang and system headers.
Compiler version/path, AST IDs and timestamps are not generated inputs.

## Inputs, outputs and publication

- Whole `opentui.h`: **270 functions, 94 complete records / 692 fields, three
  callbacks, 705 macros**, including the 55 directly versioned records.
- `abi-policy.json`: **837 explicit pointer positions**, five fixed-width native
  address fields, and 36 explicitly reviewed enum/flag families. Other macros
  remain typed constants; arbitrary common prefixes do not define an enum.
- `yoga-abi.h` / `yoga-policy.json`: separate exact-revision standalone surface,
  **52 functions, two callbacks and one six-float layout record**.
- All generator Python source, target triple and source commit are fingerprinted
  with the header and policies. Reviewed signature fingerprints reject stale
  pointer/callback policies even when pointer positions happen not to move.
  Source-member hashes bind upstream pointer
  metadata and standalone Yoga sources to the independently trusted source
  archive and nested dependency archive, not a local clone or moving branch.
- Outputs in `Bbt.OpenTui/Interop/Generated`: `NativeApi.g.cs`,
  `NativeTypes.g.cs`, `NativeConstants.g.cs`, `NativeLayoutChecks.g.cs`, and
  normalized `abi-model.json`. No path/time/AST identity enters the outputs.

Pin runs generation into an isolated **candidate**, verifies selected Yoga
exports, then includes generated sources in the publication set. No committed
or staged output changes if generation fails. The lock is published last and
records the generated fingerprint and standalone required exports. Existing
archive/header/library trust anchors and strict corruption rejection remain.
`legacy-imports-0.5.11.json` freezes the historical import comparison after the
old declarations are deleted; it is not a current signature table or binding.

Normal native restore does **not** regenerate. Production build/pack and the
standalone verifier run `generate.py --check` before compilation: independently
regenerate in scratch, compare bytes and file set, fail stale without rewriting
committed output. It also checks the **actual header SHA-256**, fresh generated
fingerprint, target and source commit against `opentui.lock.json`: matching
regenerated files alone cannot bless an unrepinned ABI change. Lock validation
applies to `--check`, not pre-publication candidate generation. The check needs the pinned frontend and exact source cache
(populated by explicit pin/native CI); it performs no network access.

## Raw declarations and initialization

Imports are private/internal `LibraryImport` + explicit Cdecl, fixed-width
primitives, pointers and `delegate* unmanaged[Cdecl]`. No automatic bool/string/
array marshalling, `SuppressGCTransition`, public pointer facade or dependencies
on high-level `Color`, `LayoutRect` or editor values. Structs have natural
sequential layout, primitive arrays use fixed buffers and record arrays use
blittable `InlineArray` helpers (`bars[2]` is not a managed array).
`ot_handle` is u64/u32/u32, 16 bytes, alignment 8, offsets 0/8/12.

`Init()` on each of the 55 direct versioned records sets **only** its exact
complete size and generated ABI constant, with all other bytes zero. Nested
output records are not indiscriminately initialized. Each buffer draw record's
initializer sets its embedded header to the **complete operation record size**,
not the header size. Callers still set operation selectors and semantic options;
there are no invented defaults. Scene recording `length` is a different protocol:
the complete record plus payload is rounded to eight bytes. It is not a versioned
record initializer and receives no bogus `struct_size` or default length.

`NativeLayoutChecks.g.cs` checks the **actual production managed types** with
`sizeof`, every `Marshal.OffsetOf`, reference-freedom, actual alignment using
prefix-padding structs, inline-array element stride and all initializer/reserved
bytes. This replaces the partial handwritten `VerifyAbi.csx` / `abi-layout.json`.
Sentinels include lease snapshot 80/8, scroll options 144/4, scroll state 360/8,
diagnostic 4112/4. Both JIT and AOT execute the checks, not just a JSON comparison.

## Pointer, callback and standalone review

Upstream `packages/core/scripts/native-abi-pointers.ts` was reviewed at the pin.
Its TS `buffer`/`ptr` distinctions are **not** C# marshalling instructions. The
committed policy names each pointer/callback position, call borrowing versus
retention, never/always/zero-count nullability, ownership and reviewed creation/
failure obligations. Missing or unused positions fail generation. The one-time
`import-policy.ts <exact-source-root>` aid records the source hash and produces
explicit JSON for review; it is not run in builds. Conservative non-NULL policies
for TS views remain valid C call restrictions, rather than guessing every optional
pointer from a C spelling. Versioned record fields transporting native addresses
remain **ulong**, not nint; their element types and lease-release operations are
explicit. Copying a lease snapshot does not retain storage.

Measure and edit callbacks are retained until replacement/clear or owning
node/Context destruction; the writer and user data are borrowed **only for one
drain**. Callback exceptions never cross native frames: the verifier captures
them, provides finite nonnegative measurement fallback or writer `-1`, and
reports after native return. Production safe subscription/resource ownership is
later work; these declarations do not pretend to implement it.

Standalone review covers exact `src/yoga.zig`, `yoga-bridge.h/.cpp`,
`yoga-vocabulary.h`, public Yoga headers and Core `src/yoga.ts`, with member
hashes and explicit source declarations in `yoga-policy.json`. The generator
audits reviewed Zig signature widths against the compiler-normalized metadata,
and compiles the layout/status/rounding declaration against the **actual** bridge
and Yoga headers. Config/node/style/layout/measurement/dirtying/calculation and
configuration operations use `yoga*Checked` wrappers where available. Status is
**unsigned 0..6**, not negative `ot_status`; raw `otYogaConfigCreate` does not
create Zig bookkeeping and is never imported. Callbacks are config-local;
`yogaStoreMeasureResult` takes **(config, width, height)**. No gone
`yogaSetMeasureCallback`, default-config ownership, test hooks, va_list logging
or blindly imported transitive `YG*` exports. The one direct rounding operation
has no checked wrapper; callers must use it only on an idle, owned config.

Standalone mutation/error rules are not Context rules: configs retain their
nodes and reject free while any are live; nodes must be freed/detached through
the Zig-aware operations. Checked placement bounds cycles/depth and measured
parents. Calculation guards active roots against nested solve/mutation and a
native solve failure poisons the affected tree: only allowed teardown remains.
Busy/rejected operations do not authorize freeing a still-live pointer. Pure
unchecked getters still require a valid owned pointer; “Checked” is not forged-
pointer validation. Callback registration is owned by its measure-pointer
identity; clearing a different identity fails and clearing is not idempotent.
Future safe wrappers must enforce owner-thread, same-owner placement and
read-only application callback reentry, retain state until successful clear,
and report captured host errors after return. This slice does not infer a
universal invalidation/retention rule or expose scene-internal Yoga pointers.

There were **no legacy managed audio imports** to preserve. The nine checked
`ot_audio_*` declarations are generated from the whole header. Broader raw audio
has Context-qualified inputs/different returns and requires #123's separate audit;
this slice neither invents unchanged signatures nor substitutes raw engines.

## Loader and focused verification

The production loader still selects and SHA-256 verifies the exact locked asset,
with no system-library fallback or ABI-only acceptance. Before publishing the
resolver, it calls `ot_context_abi_version` by Cdecl function pointer from that
exact module, compares with the **generated** constant, checks all required
exports and frees rejected modules. Generated imports use that loader. A wrong
version gives the expected/actual values and exact path before resources exist.

`AbiVerifier` is **nonpackable and has no ProjectReference** to `Bbt.OpenTui`:
it source-links the exact production generated files and loader, embeds the same
lock and copies the same staged library. This is an ABI consumer, **not** a NuGet
consumer or an alternative binding/loader. On one dedicated synchronous `Thread`
it creates/destroys actual resources and tests:

- scalar version; Context and buffer options/handles; real leased cell/color
  planes; lease-busy Context rejection; complete clear-draw header;
- editor observer identity/events and clear; UTF-8 record output;
- Session memory output, writer user data, exact bytes and partial delivery;
- custom leaf measurement driving queried native geometry and provider clear;
- standalone config/node measurement result protocol, styled-root fractional
  border/padding geometry, dirty callback,
  config-busy rejection, callback clear and node-before-config teardown;
- managed exception capture in each callback shape, valid fallback/writer -1 and
  reporting only after return; deterministic independent cleanup attempts.

The verifier's lease scope always attempts release and preserves both a primary
body failure and a cleanup failure. `--cleanup-self-test` exercises that two-failure
path with managed exceptions only; no native release fault injection is claimed.

Separate-process loader negatives embed **test-only** locks matching tiny C
fixtures for wrong ABI/missing exports, plus a strict checksum rejection. Fixture
destructors prove rejected modules are freed before the managed failure boundary;
there is no production hash/path/manifest override. Generator negatives cover
unsupported unions/packing/bitfields/conventions/variadics, field/array/callback
changes, missing/stale/unused policy, aliases/high-bit/expression macros and non-writing
stale detection. Isolated fixtures run the exact production MSBuild check target,
including regeneration of an unrepinned 24-byte `ot_handle`, lock identity drift,
and fresh generation before a lock is published. Every variant of the real consumer runs as JIT, trimmed
self-contained JIT and NativeAOT, with actual callbacks in each.

## Reproduction (no home-directory build trees)

Prerequisites: .NET SDK from `global.json`, Python 3.11+, linux-x64 C11 compiler /
system headers, binutils; NativeAOT's linker/zlib development prerequisites.
No Bun or Zig is needed for generation/checks (Bun is only the review aid).

```sh
dotnet tool restore
python3 native/AbiGenerator/toolchain.py
dotnet script --disable-isolated-load-context build.csx -- --native-pin 0.8.4 --offline
python3 native/AbiGenerator/generate.py --check
python3 native/AbiGenerator/tests.py
python3 native/AbiVerifier/verify.py
dotnet script --disable-isolated-load-context build.csx -- --native-ci --offline
dotnet script --disable-isolated-load-context native/AcquisitionTests.csx -- --cold-online
```

Omit `--offline` on the first pin to acquire the reviewed cache. The supported pin
flow publishes generated sources together with their lock fingerprint; direct
generator writes are for explicit review/test work and require repinning before
commit. `verify.py` builds/publishes to a unique
`/tmp/opencode/opentui-abi-verification-*` directory, deletes successful owned
scratch and retains/prints failure diagnostics. Large NuGet/AOT caches default to
`/tmp/opencode/opentui-abi-nuget*`, not the home directory. Never delete unknown old trees.
For a single JIT run use `dotnet run --project native/AbiVerifier -c Release
--artifacts-path /tmp/opencode/opentui-abi-jit`.

Integration CI has separately named **acquisition** and **generated ABI** gates.
Full `--ci`, all legacy test methods/demos/PTYS and the default package consumer
remain intact. Gone imports have been removed, so unmigrated public wrappers
intentionally fail compilation. Fresh-pack contents proof introduced in #83 is
therefore held for #104 alongside complete package/runtime compatibility, not
replaced with a stub DLL or advertised as a pass. Do not publish this branch.

## Observed #84 evidence (2026-11-17)

Linux x64, SDK 10.0.114, Python 3.14.8, GCC 16.2, pinned libclang above:

- Explicit offline pin and independent `--check`: deterministic committed model
  and generated sources; all compiler/generator negative tests passed.
- `verify.py`: JIT, trimmed self-contained JIT and NativeAOT all passed real
  resources/callbacks, every managed layout/initializer check and isolated loader
  negatives, with zero build/publish warnings. Successful owned scratch removed.
- `--native-ci --offline`: **155 assertions**, zero fixture HTTP calls, immutable
  generated/source-bundle replay and read-only ELF/header/version verification.
- `AcquisitionTests.csx -- --cold-online`: **163 assertions**, eight cold pin HTTP
  requests, two cold locked-restore archive requests, no warm/offline requests;
  byte-identical generated/locked results and successful scratch cleanup.
- Production `dotnet build Bbt.OpenTui -c Release` reached and passed the ABI
  stale check, then failed in unmigrated `LayoutTree` on retired handwritten
  `YogaDimension` vocabulary. This is the intentional integration break, not a
  passing legacy build/test/package claim. Full cutover verification is #104.
