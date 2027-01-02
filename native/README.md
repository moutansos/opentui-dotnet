# Native 0.8.4 acquisition and generated ABI contract

The `Bbt.OpenTui` **0.2.0** line uses OpenTUI **0.8.4** at
`d4a2af24ba50636da5f222367f91746a1bf89644`, checked Context ABI **2**.
The [migration guide](../MIGRATION-0.2.md) covers changes from the matched
0.1.0/0.5.11 line. [ADR004](../plans/004-native-scene-architecture.md) records
the architecture and later scope; the [managed parity table](../Bbt.OpenTui/Renderables/README.md#upstream-parity)
lists the implemented subset. See the focused contracts for [ownership](CONTEXT-OWNERSHIP.md),
[buffers](CONTEXT-BUFFERS.md), [documents](CONTEXT-TEXT.md), [Sessions](CONTEXT-SESSIONS.md),
[frames](CONTEXT-FRAMES.md), [input](CONTEXT-INPUT.md), [interaction](CONTEXT-INTERACTION.md),
[scene nodes](CONTEXT-SCENE-NODES.md), [text](CONTEXT-TEXT-NODES.md), [text tables](CONTEXT-TEXT-TABLE.md), [editors](CONTEXT-EDITORS.md),
[headless testing](CONTEXT-HEADLESS.md) and [rendering diagnostics](CONTEXT-DIAGNOSTICS.md).

## Exact artifacts and provenance

`opentui.lock.json` schema **2** (not the ABI version) locks:

- Core and platform package identity, exact version and identical source commit;
  archive URLs/SHA-512 and immutable metadata-receipt hash.
- Baseline `linux-x64` library: **8,524,432 bytes**,
  `11236ed3b21d3e7ea3d3f41d84ffdfc6b1082c41f8cb413438b15b9ed8af683f`.
- Header: **186,273 bytes**,
  `fc4890b313b4dc16a964e48688f60582fd74ddb74c760bcbba88b8c070132edb`.
  The package header must equal the exact source header byte-for-byte.
- Complete source archive, nested Zig dependency archive, all 15 notices and
  their exact source member hashes/lengths (including derived miniaudio text).
- The baseline's **1,939** actual ELF exports, **270** checked header functions with their
  individual return types, and **344** real legacy/standalone symbols (including
  upstream Yoga C exports), separately from transitive implementation symbols.
- Corresponding-source bundle, member manifest, build inputs and relink guide.

The 14 surviving old imported Yoga names are **not compatibility evidence**.
For example, `yogaStoreMeasureResult` now takes a config argument; old global
callback registration disappeared. `yoga*Checked` config bookkeeping and raw
`otYoga*` pointers are not interchangeable. #84 separately reviews/generates 52
standalone operations; see [GENERATED-ABI.md](GENERATED-ABI.md). `LayoutTree`
uses that separate bridge through an owned config, owner thread, detached-node
ledger and config-local callbacks. Clipboard domain codes and ABI-version
queries are not `ot_status`. The [export inventory](api-coverage.md) records
binary and declaration provenance; managed coverage is tracked separately.

The lock and core package contain the pinned `linux-x64`, `linux-arm64`,
`linux-musl-x64`, and `linux-musl-arm64` binaries. The ELF records check machine,
libc dependencies and export inventory. Both glibc binaries have a highest
import requirement of GLIBC_2.17; that is not proof of runtime compatibility on
the oldest glibc. No companion shared libraries are bundled with core; FFmpeg,
zlib, Yoga, image/terminal and audio code are linked into OpenTUI.

The `win-x64` lock entry identifies the official PE DLL, including machine,
imports and the exact export inventory. It includes all 270 checked functions.
The pinned DLL lacks a standalone Yoga rounding setter: the default relative
rounding works, and explicitly requesting `RoundFromAbsoluteEdges` throws on
Windows. The native scene still owns its layout. Windows ARM64 is not packaged.

## Restore, explicit pin and offline replay

```sh
dotnet tool restore
python3 native/AbiGenerator/toolchain.py
dotnet script --disable-isolated-load-context build.csx -- --native-pin 0.8.4 --rid linux-x64
dotnet script --disable-isolated-load-context build.csx -- --native-restore
dotnet script --disable-isolated-load-context build.csx -- --native-restore --offline
dotnet script --disable-isolated-load-context build.csx -- --native-pin 0.8.4 --rid linux-x64 --offline
dotnet script --disable-isolated-load-context build.csx -- --native-ci --offline
```

Acquisition needs .NET 10 and `nm`/`readelf` (binutils). Explicit pin, immutable
pin verification and build-time ABI checks additionally need Python and a C11
compiler. `build.csx` installs the pinned libclang frontend for those commands;
see the [toolchain decision and commands](GENERATED-ABI.md). Direct generator
and verifier runs still need `python3 native/AbiGenerator/toolchain.py` first.
Ordinary restore needs no compiler, **never regenerates** and **never requests metadata**.
It stages the host or requested `--rid` and the canonical `linux-x64` header.
`--all-rids` stages every locked binary.
It validates the whole staged library/header and notice/guide/manifest set, not
just the .so. Missing staged/header/notice files are reconstructed from locked
archives; corrupt existing files fail without silent repair. Missing committed
guide/manifest files must be recovered from version control. Cache files are
named by SHA-512 (npm) or independently pinned SHA-256 (source); a corrupt cache
is rejected, never hashed and trusted as its own provenance or redownloaded.

Explicit pin supports only this reviewed recipe. First discovery validates core
and platform metadata, both archive manifests, the trusted exact source hash,
source/package header equality, dependencies, notices and actual symbols **before
publishing outputs**, including candidate binding generation; the lock is published last. Successful discovery is cached
as an immutable canonical receipt. Its SHA-256 and **both npm archive SHA-512
integrities are reviewed constants in the acquisition recipe**, independently of
any prior lock. First online discovery and cached replay must match those anchors,
including with a legacy or absent lock; there is no trust-on-first-use path.
Subsequent pins replay the receipt cache-first, including without `--offline`;
poisoned caches fail without HTTP fallback. Cold online discovery does not
authorize replacement code, notices, a new commit or a replacement official
binary. There is no floating range or automatic upgrade.
With `--offline`, missing cache diagnostics identify the exact missing path/URL
and **zero HTTP calls** are allowed. It does not turn dotnet-script's own tool/
NuGet bootstrap into an offline installer; restore the .NET tool beforehand.

Source archives may contain legitimate symlinks: only selected regular members
are read, never followed or extracted using archive-controlled paths. Platform
archives reject links and other nonregular members. Traversal, aliases,
duplicates, linked destinations and stale/unlisted notices are rejected.
Outputs use ordinal sorting and normalized source-bundle tar metadata; repeat
pins are byte-identical without timestamps, machine paths or prior-pin diffs.
Explicit pin prints ordinal-sorted added/removed exports and old/new header
SHA-256 values, explicitly marking historical locks without a header. These
review diagnostics are never included in generated lock/inventory/bundle files.
`NativeVersion.props` is generated from the root lock version, avoiding ambiguous
regex matches on nested package versions.

## Qualify a Linux package

Keep checked ABI generation and managed source builds on the x64/glibc build
host. Build the test assembly with the chosen Tree-sitter payloads, and run it
using the target .NET runtime with a matching C compiler for the local-grammar
fixture. Run the sandbox and the terminal PTY checks there as well. For
emulated ARM64 runs, run one guest at a time so competing guests do not cause
false PTY timeouts. An ELF inspection or a successful NuGet restore cannot
substitute for those runtime checks.

Core packs all locked RIDs. The optional [Tree-sitter build](../Bbt.OpenTui.TreeSitter/README.md)
selects its RIDs via `TreeSitterRids`; set the same value for the build, pack and
package verification. Each selected target needs a matching C compiler. To
verify the exact published core asset for every RID from a single host, run:

```sh
dotnet run --project native/PackageVerifier -- --publish-routes .build_output/packages/Bbt.OpenTui.0.2.0.nupkg .
```

The full verifier executes the consumers for the runtime on which it runs. To
cross-publish and verify under emulation from the build host, use:

```sh
dotnet run --project native/PackageVerifier -- --emulate linux-arm64 /path/to/launcher .
```

The launcher takes the consumer path followed by its arguments. For a `.dll`,
it invokes the target .NET muxer; for an apphost it executes the target binary
with its target libc and runtime dependencies. NativeAOT cross-publish also
needs a target linker and any target development libraries required by the SDK.
The verifier checks the actual runtime RID and locked bytes, and tests rejection
of missing and wrong-RID artifacts. The self-hosted default CI lane remains
x64/glibc.

## Licensing and corresponding source

The package carries exactly 15 notice files under `native/notices/`, explicitly
listed in the project and hashed with origins in the lock. `FFMPEG-SOURCE.md`,
`LICENSE-FFMPEG` and `LICENSE-ZLIB` are included without rewriting upstream text.
The managed assembly remains MIT; the NuGet license expression also declares
LGPL-2.1-or-later for the bundled FFmpeg, and individual notices retain the native
dependencies' additional terms.
Read [SOURCE-RELINK.md](SOURCE-RELINK.md) for the LGPL distribution decision,
complete source-bundle contents, exact configuration/toolchain references and
how to rebuild/repackage a modified binary under strict managed hash checking.

Pin, native CI, `--pack` and full CI produce or verify the **51,120,128-byte**
corresponding-source bundle in `.build_output/source`, outside git and NuGet.
`SOURCE-BUNDLE.json` records each bundled archive and critical source input.
Acquisition checks the exact materials; it does not build FFmpeg or test playback.

## Honest validation gates

`--native-ci` is the acquisition gate: complete restore,
immutable input/source-bundle verification without changing committed outputs,
fixture tests, read-only ELF/header/dependency/inventory checks and an isolated
`ot_context_abi_version` load/query (2).

### GitHub Actions

The workflows use the repository's `self-hosted`, `Linux`, `X64`, `homelab`
runner. PR jobs accept only source branches in this repository. That check lives
in the workflow files, which a fork PR can change, so the repository must also
require approval before workflows run for outside contributors (**Settings →
Actions → General → Fork pull request workflows**). Use a dedicated runner
account or VM; repository writers can execute code on that runner.
Provision Linux x64/glibc with Git, Python 3.12+, `clang`, `build-essential`,
`binutils`, `openssh-client`, and `zlib1g-dev`. The runner account must be able to write its tool
cache and `/tmp/opencode`. The workflow restores the SDK and tools and reuses
source downloads from the runner's tool cache. The acquisition and Tree-sitter
scripts still checksum the cached sources. Jobs do not install system packages.

| Check | When it runs | Coverage |
| --- | --- | --- |
| `quick` | Same-repository non-draft PR revisions and pushes to `main` | Release solution build and the complete managed/native-backed test suite |
| `verify` | Apply `ci:full` to a non-draft PR, or dispatch **OpenTUI CI** manually | Full `--ci`: tests, sandbox, real PTYs, acquisition, reproducible packaging and JIT/trim/single-file/AOT package consumers |
| `native-contracts` | Apply `ci:native` to a non-draft PR, dispatch **Extended native contracts**, or wait for the weekly run on `main` | Online/offline acquisition and all seven focused source-linked verifier matrices |
| `release` | Push a `v<version>` tag on `main` | Full `--ci` on the tagged commit, then the GitHub Release and nuget.org push (see [publishing a release](#publishing-a-release)) |

Before merging, apply `ci:full` after review and check successful `verify` on
the exact PR revision being merged. Reapply the label after code changes or a
base update; keeping a label on the PR does not schedule a new full run. Use
`ci:native` as well for changes to the ABI, native pin, or low-level wrappers.
Superseded quick jobs on the same PR are canceled. Main does not repeat the full
matrix on every merge. For internal download testing, manually dispatch full CI
on `main` with `upload_packages` enabled to retain the verified packages and
corresponding native source for seven days.

### Local verification

Full `dotnet script build.csx -- --ci` includes the production solution, tests,
sandbox `--check`/`--host-check`, and `verify-host.py`. It builds a fresh NuGet
package, checks the selected DLL's embedded lock, the nuspec, native payload,
notices and guide, requires the exact asset paths and the repository URL and
commit of the source checkout, and rejects tampered/stale package contents. It also
verifies the managed-only `Bbt.OpenTui.Testing` package, its notices, provenance
and exact main dependency. The isolated consumer restores both packages from the
local feed, compiles the runnable Testing readme example, and runs framework-dependent JIT, trimmed
self-contained, trimmed single-file and NativeAOT, including missing/corrupt
library negatives and `verify-headless.py` on a real PTY. The eight focused gates
are acquisition plus `AbiVerifier`, `OwnerVerifier`, `BufferVerifier`,
`TextVerifier`, `SessionVerifier`, `SceneVerifier` and `FrameVerifier`.
Each focused consumer runs JIT, trimmed JIT and NativeAOT; the Session and frame
gates add transport, input and host PTY coverage.

`VerifyAbi.csx` and `abi-layout.json` have been replaced by whole-header
compiler-derived checks of actual generated managed types. The [legacy audit](legacy-0.5.11.md)
is historical comparison only, not runnable current-schema verification.

## Matched release inputs

Every public release attaches these files to its GitHub Release, following
[SOURCE-RELINK.md](SOURCE-RELINK.md) and ADR004's version policy. Every packable
project in `Bbt.OpenTui.slnx` is published at the same version:

| Input | Release asset (local path) |
| --- | --- |
| Assembly and matching native binaries, header and notices | `Bbt.OpenTui.<version>.nupkg` (`.build_output/packages/`) |
| Companion packages: Testing, Keymap, Keymap.Hosting, QrCode, Ssh, TreeSitter and Fonts.CFonts | `Bbt.OpenTui.<Name>.<version>.nupkg` (`.build_output/packages/`) |
| OpenTUI, FFmpeg, zlib and build-tool sources, plus relink inputs | `opentui-0.8.4-corresponding-source.tar` (`.build_output/source/`) |
| Immutable version, commit, library/header and source checksums | `opentui.lock.json` (`native/`) |
| Source member manifest and relink instructions | `SOURCE-BUNDLE.json`, `SOURCE-RELINK.md` (`native/`, also in the package) |
| Managed breaking changes | `MIGRATION-0.2.md` (also in the package) |
| SHA-256 of every asset above | `SHA256SUMS` |

`.github/scripts/release-assets.py` stages and checks these files. It checks
the bundle's size and SHA-256 against `sourceBundle` in the lock, each bundle
member against `SOURCE-BUNDLE.json`, the committed guide and manifest, the core
package's embedded lock, guide and migration note, each nuspec's version and
repository commit, and the packaged README's link to the release. The source
bundle stays on the same public download page as the binaries.

### Publishing a release

One-time setup:

1. In the repository, create a `release` environment (**Settings →
   Environments**). Add yourself as a required reviewer and allow only `v*` tags
   to deploy. Add an environment variable `NUGET_USER` with your nuget.org
   profile name (not your email address).
2. On nuget.org, open **Trusted Publishing** and add a policy for repository
   owner `moutansos`, repository `opentui-dotnet`, workflow file `release.yml`
   and environment `release`. No API key is stored in GitHub.

For each release:

1. In a PR, set the same `<Version>` in every packable project and update the
   release link and install version in the root `README.md`, which is the core
   package's nuget.org readme. Update the migration note for any breaking
   change. Merge after `ci:full` passes.
2. Tag the merged commit on `main` and push the tag:

   ```sh
   git tag -a v0.2.0 -m "Bbt.OpenTui 0.2.0"
   git push origin v0.2.0
   ```

3. The **Release** workflow refuses tags that are not on `main` or whose version
   differs from any project. It runs full `--ci` on the tagged commit, requires
   a clean checkout afterwards, then stages and verifies the assets.
4. Approve the `release` deployment. The publish job verifies the assets again
   against the tagged checkout, publishes the GitHub Release with the
   corresponding source, and only then pushes the packages to nuget.org. A rerun
   keeps an already published release if its `SHA256SUMS` matches, and the push
   skips versions already on nuget.org.

To check a release candidate locally, build from a clean checkout and stage
the assets into an empty directory:

```sh
test -z "$(git status --porcelain)" && git rev-parse --verify 'HEAD^{commit}'
dotnet script build.csx -- --ci
python3 .github/scripts/release-assets.py stage --version 0.2.0 --commit "$(git rev-parse HEAD)" --dir /tmp/opencode/release
test -z "$(git status --porcelain)"
```

The package verifier checks the nuspec against the checkout's `HEAD`. Testing
from a dirty checkout still exercises the build, but the package can then name
a commit that does not contain its source changes.

## #83 reproduction evidence

Historical #83 commands/evidence (before #84's intentional compile break):

```sh
dotnet script --disable-isolated-load-context native/AcquisitionTests.csx -- --cold-online
dotnet script --disable-isolated-load-context build.csx -- --native-ci
dotnet script --disable-isolated-load-context build.csx -- --native-ci --offline
dotnet pack Bbt.OpenTui -c Release -o .build_output/packages
dotnet run --project native/PackageVerifier -c Release -- --contents-tests .build_output/packages/Bbt.OpenTui.0.1.0.nupkg .
dotnet run --project plans/prototypes/native-scene/NativeScenePrototype.csproj -c Release -- .build_output/native/0.8.4/linux-x64/libopentui.so
git diff --check
```

After `dotnet tool restore`, the first `--cold-online` command also works from a
clean checkout with **no repository native cache**: it bootstraps a cold isolated
pin before running offline fixtures against that isolated cache. Without the flag,
fixtures use the already acquired repository cache and give an explicit bootstrap
command if it is missing. New acquisition/package-test scratch lives only in
unique task-owned directories under `/tmp/opencode`, removed on success. Failures
retain their directory and print its path; `--keep-scratch` explicitly retains a
successful acquisition run for diagnostics. No old consumer/test trees are pruned.

Observed on the development linux-x64 runner: real cold discovery acquired all
materials with **8 HTTP requests**; warm offline restore/repin made **zero further
requests**, with byte-identical lock/inventory/manifest/version props. Offline
fixtures use a throwing HTTP handler even for cache-first non-offline calls.
The original x64 source bundle was **51,118,592 bytes**. Package contents/tampering
checks passed, including the actual selected DLL's embedded lock. The independent
scene prototype passed **100 cell assertions / 368 memory-output bytes / 34
owner-thread checked ABI calls** against the newly staged library.

A valid-library/missing-header plain-build probe failed with the intended
“Matching OpenTUI header missing” diagnostic. The existing production test
`BufferTests.DrawAndCaptureExactColors` failed with `EntryPointNotFoundException`
for `createOptimizedBuffer`, as expected for the unmigrated legacy wrappers.
That failure is recorded, not skipped or counted as acquisition success. Full
runtime CI and media/rebuild/platform validation are not claimed by this slice.
