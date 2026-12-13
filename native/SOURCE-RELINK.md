# Corresponding source and modified-library relinking

The package locks OpenTUI **0.8.4**, commit
`d4a2af24ba50636da5f222367f91746a1bf89644`, with checked ABI 2. The same source
bundle covers the official `linux-x64`, `linux-arm64`, `linux-musl-x64`,
`linux-musl-arm64`, and `win-x64` libraries. This is incompatible with the old 0.5.11 managed
bindings. Each public release publishes the matched managed packages with this
bundle; see the distribution decision below.

## Distribution decision

The official library statically includes a decode-only **FFmpeg 9.0.2** build,
LGPL-2.1-or-later, and **zlib 1.3.2**. GPL, version3 and nonfree components are
disabled. The FFmpeg source is unmodified; OpenTUI integrates through
`packages/native/src/video-shim.c`. The Linux builder changes generated
`config.h` to disable HAVE_SYSCTL. All other build flags, patches and dependency
sources are preserved in the exact upstream source, including its nested
`packages/native/src/vendor/zig-deps.tar.gz` (Yoga, Unicode, Ghostty and related
vendored dependencies). NASM 3.02 is a build tool, not linked into the library.

The NuGet carries all 15 notices, the matched public header, native lock,
`SOURCE-BUNDLE.json` and this guide. **Notices or bare source URLs alone are not
our corresponding-source distribution mechanism.** `--native-pin 0.8.4` generates
`.build_output/source/opentui-0.8.4-corresponding-source.tar`: the complete pinned
OpenTUI source archive (including nested dependencies and build scripts), original
FFmpeg/zlib/NASM source archives, this guide and a deterministic member manifest.
The lock records the bundle and manifest hashes/lengths. Nothing depends on an
expiring CI artifact. No source archives or native binaries are committed to git.

Each `v<version>` GitHub Release of this repository attaches this verified
bundle, the native lock, `SOURCE-BUNDLE.json`, this guide and `SHA256SUMS` as
**durable assets of the same public release** as the packages. Keep them for at
least as long as the binaries are distributed and the applicable LGPL source
availability period; nuget.org can only unlist a version, so never delete the
assets of a version that was pushed there. The release page links directly to
the bundle, and the packaged README links to that release, so nuget.org copies
point to the same source. Keep the same source available alongside any other
mirrored binary. `.github/workflows/release.yml` refuses publication when the
recorded source bundle is absent or fails verification against the lock and
`SOURCE-BUNDLE.json`, and it publishes the release before pushing any package.
Retain this obligation in any downstream redistribution.

## Obtain, inspect and rebuild

Regenerate the exact materials online (Python/Zig/Bun are not needed to acquire):

```sh
dotnet tool restore
dotnet script build.csx -- --native-pin 0.8.4 --rid linux-x64
dotnet script build.csx -- --native-ci --offline
```

Verify the bundle's SHA-256/length against `opentui.lock.json`, then verify its
members against `SOURCE-BUNDLE.json`. Extract the trusted source archives into
a development directory. The manifest also records exact build-input hashes,
including `.zig-version`, `build.zig`, `build.zig.zon`, `bun.lock`, native package
scripts, `build-ffmpeg.ts`, dependency preparation scripts and `video-shim.c`.
The official package is not an attestation of bit-identical rebuilds; rebuilding
with modified sources is expressly intended and will change its hash.

On a POSIX build host install **Zig 0.17.0**, Bun compatible with the pinned
package's engine requirement, make, a POSIX shell and standard C build tools.
Unpack the OpenTUI archive, retaining its directory structure. Place the original
source archives from the bundle in these upstream builder cache locations:

```text
packages/native/.cache/ffmpeg/downloads/ffmpeg-9.0.2.tar.xz
packages/native/.cache/ffmpeg/downloads/zlib-1.3.2.tar.gz
packages/native/.cache/ffmpeg/downloads/nasm-3.02.tar.xz
```

From the OpenTUI source root, prepare the embedded Zig dependencies. Then from
`packages/native` prepare the FFmpeg prefixes and relink the target libraries:

```sh
sh packages/native/scripts/prepare-zig-deps.sh
cd packages/native
for target in x86_64-linux aarch64-linux x86_64-linux-musl aarch64-linux-musl; do
  bun scripts/build-ffmpeg.ts --target="$target"
done
for target in x86_64-linux-gnu.2.17 aarch64-linux-gnu.2.17 x86_64-linux-musl aarch64-linux-musl; do
  zig build -Doptimize=ReleaseFast -Dlibrary-target="$target" -Drequire-video
done
```

For a single library select the corresponding target below. Also prepare the
build host's musl prefix (`x86_64-linux-musl` or `aarch64-linux-musl` on Linux):
the pinned `build.zig` configures native test modules unconditionally and checks
their video dependencies even for a library-only build with `-Drequire-video`.

| NuGet RID | FFmpeg prefix and OpenTUI output directory | Zig library target |
| --- | --- | --- |
| `linux-x64` | `x86_64-linux` | `x86_64-linux-gnu.2.17` |
| `linux-arm64` | `aarch64-linux` | `aarch64-linux-gnu.2.17` |
| `linux-musl-x64` | `x86_64-linux-musl` | `x86_64-linux-musl` |
| `linux-musl-arm64` | `aarch64-linux-musl` | `aarch64-linux-musl` |
| `win-x64` | `x86_64-windows` | `x86_64-windows-gnu` |

For Windows x64, cross-build from the same POSIX host after preparing its
Linux musl FFmpeg prefix:

```sh
bun scripts/build-ffmpeg.ts --target=x86_64-windows
zig build -Doptimize=ReleaseFast -Dlibrary-target=x86_64-windows-gnu -Drequire-video
```

The Windows target uses Zig's MinGW toolchain and links the Windows `bcrypt`
system library for FFmpeg. The rebuilt DLL is under
`packages/native/lib/x86_64-windows/opentui.dll`. A modified build does not
retain the upstream DLL's signature; record the bytes and provenance of the
modified build rather than claiming it is the official signed binary.

These commands describe the pinned build inputs and target mappings. They do
not claim a source rebuild has been run here.

`build-ffmpeg.ts` is the authoritative configuration: static/PIC, mov demuxer,
H.264/AAC decoders/parsers, file protocol, swscale/swresample, zlib, no network,
no GPL/nonfree/version3, GNU libc **2.17** for the glibc targets, Zig cc/ar/ranlib, x86 SIMD via
the bundled NASM source build. Its build revision is `6-zig-0.17.0`; `objects.txt`
enumerates objects used when linking OpenTUI. The native build installs the
shared library/header under `packages/native/lib/<output-directory>/`. Consult the
bundled upstream README and builder for any additional host prerequisites.

For a modified FFmpeg, let the builder verify/unpack the original sources first,
then modify `packages/native/.cache/ffmpeg/sources/ffmpeg-9.0.2`. Remove only the
affected target's generated build/prefix marker or increment its BUILD_REVISION so it
rebuilds; preserve your modified source. The builder checks the original download
hash but does not overwrite an existing extracted source directory. Keep GPL/
nonfree disabled unless you deliberately undertake the resulting additional
license obligations. Relink the whole OpenTUI library against the modified
objects using the commands above. You need no unpublished proprietary object
files from this project. Follow the included LGPL terms, including permission
for reverse engineering needed to debug your modifications.

## Use a modified library with strict managed verification

An arbitrary drop-in `.so` is **not** accepted: `NativeRuntime` embeds the native
lock and verifies the library's SHA-256 before loading. Do not weaken ordinary
restore/pin verification or falsify the official npm provenance. Instead fork
the matched managed release's source, give the modified distribution a distinct
package/release identity, stage your rebuilt library with the matching header,
and explicitly update the fork's lock artifact hash/length, provenance and source
bundle to describe **your** build. Update its reviewed acquisition recipe (the
official recipe intentionally refuses replacement hashes), regenerate its
inventory, then rebuild/repack the managed assembly so its embedded lock matches.
Run the full matched-release CI, package and AOT checks before use/distribution.
This is a documented downstream rebuild path, not an official-pin override flag.

Acquisition and release verification check source materials, package contents
and asset checksums only. They do not claim that a source rebuild, media
playback or LGPL legal review has happened. Resolve any additional distribution
obligations before tagging a release.
