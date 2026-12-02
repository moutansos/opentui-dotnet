# Decision: native Tree-sitter and optional grammars

Tracks [#114](https://github.com/moutansos/opentui-dotnet/issues/114). The source
reference is OpenTUI 0.8.4, `d4a2af24ba50636da5f222367f91746a1bf89644`.
[ADR004](004-native-scene-architecture.md) and the
[text contract](../native/CONTEXT-TEXT.md) still govern rendering and editor
resources. This decision introduces a separate parsing API; capture offsets
refer to source text and carry no OpenTUI handles, cell positions, or layout.

## Options and measured cost

**Choose Tree-sitter C 0.25.10** (the same engine version pinned by upstream's
`web-tree-sitter` dependency). Build the engine and the six native grammar
entry points into one stripped shared object per supported RID. The optional
`Bbt.OpenTui.TreeSitter` package carries this object, seven embedded queries,
the managed client, and the source and license notices. It references the
matching core package; the core has no reverse dependency or additional files.

Measurements on Linux x64 (glibc, GCC 16.2.1, `-O2`, .NET SDK 10.0.114):

| Candidate/artifact | Uncompressed bytes | Deflated bytes |
| --- | ---: | ---: |
| Native C engine and six grammar entry points, `libbbt-opentui-tree-sitter.so` | 4,979,696 | 644,730 |
| Six exact upstream WASM grammar files plus `web-tree-sitter` 0.25.10 engine WASM | 5,016,025 | 585,846 |
| Wasmtime NuGet 44.0.0, its `runtimes/linux-x64/native/libwasmtime.so` alone | 25,167,952 | 9,132,703 |
| Wasmtime NuGet 44.0.0, complete published package | 127,277,856 | 48,600,406 (actual `.nupkg`) |

The first two deflated columns sum entry payloads produced by Python's
`zipfile` with `ZIP_DEFLATED`; the Wasmtime single-RID numbers come directly
from the published archive's ZIP directory. The 35,631 bytes of query source
are shared by both designs. The optional native NuGet measured about 0.69 MiB,
including the managed client and documentation. A core-only pack and the
solution pack on the same checkout had identical contents for all 31 payload
entries (including the core DLL, native image and NuGet dependency metadata).

- **NativeAOT:** the C binding uses source-generated static P/Invokes and
  runtime-selected, hash-verified native images with no managed code generation.
  The package verifier runs clean JIT, trimmed, trimmed single-file and
  NativeAOT consumers. An embedded WASM engine could also be called from an
  AOT application, but its own interpreter, JIT or precompilation strategy and
  host integration would need AOT and executable-memory-policy verification.
- **RID coverage:** this release supports `linux-x64` with glibc, matching
  core. The C source is portable; each added RID needs a newly built/pinned
  image and runtime coverage. WASM grammar payloads would be shared across
  RIDs; Wasmtime's measured package already ships six desktop/server RID
  images (Linux, macOS and Windows, x64 and arm64), which would not extend
  core's supported RIDs. Its runtime cost is separate from the grammar bytes.
- **Grammar availability:** all six OpenTUI defaults have matching C source
  releases. Other C grammars need a compatible generated library for the
  consumer's RID and a compatible query. Reusing WASM artifacts would broaden
  access to prebuilt grammar modules and offer a sandbox boundary, but the
  exact upstream modules are Emscripten `dylink.0` side modules. They import
  a shared memory/table and host functions; the engine also imports parser,
  query and progress callbacks. A bare WASM engine does not supply that loader
  or the `web-tree-sitter` query/predicate behavior. Integrating the C engine's
  WASM store or another smaller interpreter was not prototyped; the Wasmtime
  measurement is a representative option, not a minimum WASM implementation.

## Provenance and distribution

[Source pins](../native/tree-sitter/sources.lock.json) identify the exact source
archives and SHA-256 for the C engine, JavaScript 0.25.0, TypeScript/TSX 0.23.2,
Markdown/Markdown-inline 0.5.1 and Zig 1.1.2. These versions come from the
pinned upstream `parsers-config.ts`, with native sources built from their
release commits. The `.scm` files are byte copies of the pinned OpenTUI asset
tree with independent digests. Several of their origin comments refer to
mutable branches; the OpenTUI commit, rather than those URLs, pins the bytes.
The MIT grammar and OpenTUI notices and the Apache-2.0 nvim-treesitter notice
ship in the optional package. The DLL embeds the digest of its native image;
the client checks that digest before loading it.

`python3 native/tree-sitter/build.py` is the explicit repository restore/build
step. It caches source archives in `.build_output/tree-sitter/sources` and can
reuse generated output for local builds and tests. `build.csx --pack` and
`--ci` rebuild before using the native image. The NuGet pack target compiles a
second time from the source archives in a different clean directory and
compares the two ELF files byte-for-byte. `-ffile-prefix-map` removes scratch
paths from C assertions. Each clean build independently checks the source
archives against the committed digests; the comparison is offline and fails
on missing/corrupt sources or a stale/modified image or sidecar. The guarantee
is reproducibility with the same compiler and linker, not across toolchains.
The second clean build supplies a private pack snapshot. Normal Pack compiles
against that snapshot's checksum, including incremental builds with outdated
digest timestamps. Before NuGet archives either artifact, the pack target
checks the embedded resource in the exact selected DLL and stages its verified
bytes next to the ELF. `--no-build` rejects a stale DLL; a later replacement of
the shared ELF, sidecar or DLL cannot change the archive. Direct `dotnet pack`
uses the prepared source cache. Installed applications do not download anything. See the
[package guide](../Bbt.OpenTui.TreeSitter/README.md) for trusted user asset paths,
hashes, provenance and library lifetime.

## Query and client contract

`TreeSitterClient` serializes its own C calls, prepares immutable UTF-16 capture
snapshots, and posts publication to the supplied `ResourceContext`. The worker
never waits for the Context, so a callback may submit new work or join parser
disposal. OpenTUI work still runs on the Context owner. There is no global
worker or parser registry. Canonical and alias names share one namespace within
each client. Upstream's line-delta messages become complete
versioned snapshots: the client edits a copy of the last accepted tree, passes
it to the next parse, and exchanges the retained tree only after queries finish.
It reruns queries on the whole tree and reparses injections. No incremental
query cost or recursive injection graph is promised.

The upstream worker exposes overlapping, duplicate and zero-width captures and
evaluates text predicates and the bundled subset of `#lua-match?`. A Lua
predicate that cannot be translated, including an invalid translated regex,
is ignored as in upstream; an invalid regular `#match?` still fails. The .NET
client also copies conceal metadata. Fenced Markdown captures use the fence
label, the registered file type resolver and explicit mappings. Registered
queries can use `@injection.content` with `@injection.language`,
`#set! injection.language`, or a configured node mapping. Injections are one
level deep, and Neovim's combined/range-offset directives and assertions about
editor-local state are not executed. Unregistered types return `HasParser ==
false`; bad assets or queries fault their tasks. When the pinned Markdown
grammar needs a synthetic trailing LF to recognize a closing fence, captures
are clamped to the actual source length.

## Reproduction

The [snapshots](../Bbt.OpenTui.Tests/Fixtures/tree-sitter-opentui-0.8.4.json)
come from the actual upstream worker using `getParsers()` and `web-tree-sitter`
0.25.10. They use ten source cases from upstream `client.test.ts` (163
captures), including TypeScript declarations and predicate cases, Markdown
with fenced TypeScript/TSX, Markdown-inline conceal, JSX/TSX and Zig. The
[local-query fixture](../Bbt.OpenTui.Tests/Fixtures/tree-sitter-local-opentui-0.8.4.json)
also uses the 12 Lua cases from upstream's local parser test. To replay,
make `web-tree-sitter@0.25.10` and `string-width@7.2.0` resolvable from the
upstream 0.8.4 checkout, then run:

```sh
bun native/tree-sitter/verify-upstream.ts /tmp/opencode/opentui-upstream-0.8.4 /tmp/opencode/upstream-tree-sitter-parity
dotnet test Bbt.OpenTui.Tests -c Release --filter FullyQualifiedName~TreeSitterTests
python3 native/TextVerifier/verify.py
dotnet script --disable-isolated-load-context build.csx -- --native-ci --offline
dotnet script --disable-isolated-load-context build.csx -- --ci
```

The managed parity test compares the entire ordered capture sequence, normalizing
only the one synthetic EOF offset. Headless coverage applies a capture through
the checked native text API and inspects the presented cell, compares Unicode
incremental results to a fresh parse, and exercises callback thread affinity,
cancellation, reentry, owner shutdown and registration replacement/integrity,
including a retained `NODELETE` module with the same export name as its successor.
The full `--ci` run also checks both package contents and clean restore,
including local grammar registration in trimmed and NativeAOT consumers.
It also exercises normal incremental Pack and `--no-build` with a stale DLL and
uses an MSBuild target to deterministically replace the shared ELF, sidecar and
DLL after validation but before NuGet writes the package.
