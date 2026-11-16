# Isolated native scene / owner-thread experiment (#82)

This is **not** a public binding or part of the solution, production build,
package, or native pin. It references no production project. The small P/Invoke
subset is disposable evidence for [ADR 004](../../004-native-scene-architecture.md),
not the generator or wrapper design for #84. Only linux-x64/glibc is tested.

## Reproduce

Prerequisites: .NET 10 SDK, Python 3, `git`, `cc`, `nm`, and network access to npm.
Run from the repository root. The provided checkout can be reused; otherwise:

```sh
git clone https://github.com/anomalyco/opentui.git /tmp/opencode/opentui-upstream-0.8.4
git -C /tmp/opencode/opentui-upstream-0.8.4 checkout --detach d4a2af24ba50636da5f222367f91746a1bf89644
```

```sh
python3 plans/prototypes/native-scene/acquire.py /tmp/opencode/opentui-upstream-0.8.4 /tmp/opencode/issue-82-native-scene
python3 plans/prototypes/native-scene/audit-exports.py /tmp/opencode/issue-82-native-scene
dotnet run --project plans/prototypes/native-scene/NativeScenePrototype.csproj -- /tmp/opencode/issue-82-native-scene/libopentui.so
```

Release validation also passed with zero warnings/errors:

```sh
dotnet build plans/prototypes/native-scene/NativeScenePrototype.csproj -c Release
dotnet run --project plans/prototypes/native-scene/NativeScenePrototype.csproj -c Release --no-build -- /tmp/opencode/issue-82-native-scene/libopentui.so
git diff --check
```

Acquisition checks the registry version's exact `gitHead`, URL and pinned SHA-512;
verifies the archive; compares its shipped header **byte-for-byte** to the clean
header in the pinned source commit; and compiles C static layout assertions.
It saves the archive, header, library, notices and `acquisition.json` only under
`/tmp/opencode`. Repeated runs reuse the archive after verifying it. Registry
metadata still requires network access. A corrupt cache fails, never silently
redownloads. C# independently checks the corresponding record sizes/offsets and
queries ABI version 2 from the loaded library. `audit-exports.py` checks all 270
checked header declarations against that actual shared library and the ADR counts.

## Observed result (2026-11-16)

```text
caller OS thread=2712283; owner OS thread=2712290
┌──────────┐
│Hello     │
└──────────┘


PASS: 100 asserted cells; 368 output bytes; hit published only after delivery
PASS: 34 checked ABI calls on one owner OS thread, including node/Session/Context destruction
```

The displayed excerpt omits trailing spaces: assertions include all 20 columns
and all five rows, including both blank rows. OS thread numbers vary by run.

Artifact SHA-256:

- Header: `fc4890b313b4dc16a964e48688f60582fd74ddb74c760bcbba88b8c070132edb`
- Library: `11236ed3b21d3e7ea3d3f41d84ffdfc6b1082c41f8cb413438b15b9ed8af683f`

The calling thread constructs the facade, separately calls setup and one hosted
frame operation, and disposes it twice. A persistent `Thread` creates the Context,
Session, root, box and label; attaches the native renderer without terminal setup;
performs native layout/paint; obtains a frame-qualified NEXT lease; resolves/copies
cells; releases the lease; commits; writes copied output to a real `MemoryStream`;
acknowledges delivery; and destroys all nodes, Session and Context before joining.
Every checked result is audited against the owner OS thread ID. No sleeps, mock
tree, managed layout/paint traversal, terminal writes, or legacy library are used.

Additional assertions check that nested owner dispatch runs inline, Context
destruction returns `OT_CONTEXT_BUSY` with a live lease and leaves it usable,
commit returns `OT_FRAME_BUSY` with that qualified lease, and the native hit test
is zero before commit and immediately after a `PENDING` commit (before any output
read/write/acknowledgement), then identifies the label after output acknowledgement.
This is an ordinary frame, not an image,
media, terminal setup, callback, failure-injection, finalizer or throughput test.
The prototype explicitly cancels before teardown, also abandoning a draft after
an assertion failure. It is not a general busy-owner retry implementation; that
shutdown/finalization machinery and production NativeAOT/callback generation must
be tested in #84 onwards.

The npm binary statically includes FFmpeg. Copying these experiment notices is
**not** evidence of sufficient redistribution/relink compliance. #83 must resolve
LGPL source/configuration/relink packaging before a production asset is shipped.
