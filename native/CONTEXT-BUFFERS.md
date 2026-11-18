# Standalone Context buffers — #86

Integration-only, **not full high-level library/package compatibility**. Uses the
same exact OpenTUI **0.8.4**, commit `d4a2af24ba50636da5f222367f91746a1bf89644`,
generated ABI 2 and unchanged header/library/source/hash/fingerprint trust roots
as #84/#85. The local reviewed source is `/tmp/opencode/opentui-upstream-0.8.4`
(its HEAD was verified against that exact commit).

## Public ownership and drawing

```csharp
using ResourceContext owner = new();
using OptimizedBuffer source = new(owner, 8, 2);
using OptimizedBuffer destination = new(owner, 16, 4);
source.Clear(Color.Black);
source.DrawText("é界👩‍💻", 0, 0, Color.White);
destination.Clear(Color.Black);
destination.Compose(source, 1, 1);
CellFrame saved = destination.Capture(); // Owned cells, survives both resources and owner.
```

There is no ambient owner, owner-per-buffer, old uint constructor or borrowed
renderer adapter. `NativeResource` retains the explicit canonical owner and the
complete 16-byte identity, including valid slot zero. Create, registration and
publication of construction state share `NativeContext.CreateResource`'s one
operation and failure-cleanup boundary. Every buffer operation/property checks
lifetime on the owner. Dimensions cache **only native-accepted** sizes; there is
no nonexistent native dimensions getter. Native owns allocation, geometry,
segmentation, clipping, cell/pool/link references and blending.

Clear/fill/text/box/compose pass a **single complete initialized generated draw
record** to `ot_buffer_draw`, with the proper selector and NULL frame authority.
No scene batches/recordings/flush or frame-status translation is involved.
Composition rejects self/foreign/disposed sources before destination mutation;
same-owner native composition retains pooled references without copying raw IDs.
Optional source extents mean the remaining source; **explicit zero draws nothing**.

Signed origins clip natively (a glyph starting left of zero is skipped whole).
Negative rectangle extents reject; zero fill/box/compose extents draw nothing.
Clip zero extents instead push a real empty entry. Signed endpoints use checked
arithmetic. Buffer dimensions must be positive, have a checked managed cell
product, and satisfy the owner's native per-buffer cell limit.

Each text/top title/bottom title independently allows **65,536 UTF-8 bytes**,
including the exact limit. Byte counts are checked before byte-array allocation
or any draw; both titles are checked before either allocation. No chunk splitting
changes clusters/atomicity. Unpaired .NET surrogates deliberately use UTF-8
replacement fallback. Owned byte arrays are prepared before dispatch and pinned
only inside the owner operation. Native allocation failures during box title
drawing can partially modify that draft; this is not an allocation rollback claim.

`Color` remains four packed ushorts (8 bytes, alignment 2), including palette-slot
and RGB/indexed/default intent metadata. Draws neither normalize to floats nor
strip invalid metadata. Native rejects noncanonical inputs. Direct attributes
accept only low-eight style bits; capture preserves the **whole u32**, including
native hyperlink bits, which are not reusable direct-draw inputs.

Omitted text background omits `HAS_BACKGROUND`; explicit transparent background
sets it with all four words. Native text blending can make their **results equal
on an opaque background**, but they differ over translucent cells. RespectAlpha
primarily belongs to the **source** in composition: a full-opacity source without
it can copy a translucent cell. No managed destination-based blend approximation.

Width methods map directly to native 0/1/**2 (NoZwj)**/3. Text draws already use
native encoding/segmentation. This slice adds **no preencoded resource surface**;
it does not expose pool IDs or pretend UTF-16 indices are glyph indices. Future
preencoded drawing must use real `ot_unicode_create/get/destroy`, an explicit
owner, glyph indices, and both required colors, not reuse DrawText's optional
background contract. Other checked buffer capabilities are not claimed merely
because the whole header is generated.

## Stacks, resize and atomic scopes

Every stack selector supplies initialized input **and** output float pointers:
the exact implementation requires both even for clip/pop/get (more restrictive
than the header prose). Native intersects clips, multiplies opacity, clamps
finite opacity to [0,1], allows 256 entries, preserves failed pushes, and makes
empty pops no-ops. `ClearClips` / `ClearOpacity` explicitly clear their stacks.
Clear ignores clip/opacity but **does not reset** them. Same-size resize preserves
cells; successful size-changing resize clears to **opaque black**, with stacks
still present. Failed resize preserves cells and cached accepted dimensions.

Individual push/draw/pop calls are not a cross-thread transaction. Use one
`owner.Invoke` or `WithClip` / `WithOpacity` for an atomic multi-command scope.
The scoped helpers push successfully before entering try/finally, always pop,
and aggregate a primary drawing failure with a cleanup failure. They do not
maintain cross-thread managed scope tracking. `BufferHarness.Draw` dispatches its
**whole callback plus capture** as one operation on the same canonical owner.

## Capture and text

One synchronous owner mutation operation acquires an initialized checked lease,
immediately assumes finally-release responsibility, queries exact resolved UTF-8
size with no row breaks, allocates exact bytes and **one byte length per cell**,
writes through the same lease, and partitions exclusively by native lengths.
Checked dimensions/indices/byte totals are verified; foreground/background packed
words and complete u32 attributes are copied to owned cells. Continuations have
empty text and retain their own native colors/attributes. No borrowed pointer,
rented storage, managed grapheme segmentation or scratch composition buffer escapes.

A lease pins storage, not immutable contents. Drawing may mutate it without
generation change; resize/destroy can stale it while its storage still needs
release. Capture never yields, awaits or runs an application callback with the
lease held. Acquisition is a mutation and rejects measurement callback reentry.
All failures release, including checked/allocation/image rejection and stale
storage; primary and cleanup failures are both retained.

`Capture` continues rejecting real image-tagged cells: native quadrant/text
fallback is not a faithful image snapshot (#121). `GetText` explicitly permits
that native fallback. Both use the same capture core. `GetText(false)` preserves
spaces without separators; `GetText(true)` appends **LF after every row, including
the last**, preserving the old public contract. `CellFrame.ToPlainText()` instead
joins rows with no final LF.

`CellFrame` stores native version, native **asset RID** (not a distro RID such as
arch-x64), and actual width method at capture. `FrameSnapshot` serializes these
owned values with `Utf8JsonWriter` (no reflection-dependent anonymous objects),
restores them on deserialize, and diffs them as well as every cell/color/attribute.
An old 0.5.11 snapshot can no longer falsely pass by dropping metadata.

## Manually reviewed Unicode evidence

`BufferVerifier --observe` prints actual cells but **never writes expected files**.
The four-cell `Snapshots/unicode.json` was compared against the real 0.8.4 frame:

| Cell | Text / continuation | Foreground | Background | Attributes |
| --- | --- | --- | --- | --- |
| 0 | `A`, false | 255,255,255,255 | 0,0,0,255 | 1 |
| 1 | `界`, false | 255,255,255,255 | 0,0,0,255 | 0 |
| 2 | empty, true | 255,255,255,255 | 0,0,0,255 | 0 |
| 3 | space, false | 255,255,255,255 | 0,0,0,255 | 0 |

**Every cell and all packed words/attributes are unchanged.** The only golden
edit is `NativeVersion: 0.5.11 → 0.8.4`; RID `linux-x64`, width method `Unicode`,
and 4×1 dimensions are unchanged. This is provenance review, not auto-rebaseline.

Additional independently explicit per-cell Unicode assertions (also retained in
the original `GoldenTests`) were manually reviewed from actual 0.8.4 output:

- Columns 0/1: plain/VS15 `‼`, column 2 VS16 `‼️`, column 3 continuation.
- Columns 4/5: plain/VS15 `☢`, column 6 VS16 `☢️`, column 7 continuation.
- Columns 8/9: plain/VS15 `🖥`, column 10 VS16 `🖥️`, column 11 continuation.
- Columns 12/13: plain/VS15 `🗑`, column 14 VS16 `🗑️`, column 15 continuation.
- Column 16 `界`, 17 continuation; 18 `é`; 19 `👩‍💻`, 20 continuation;
  21 `👨‍👩‍👧‍👦`, 22 continuation; columns 23–25 ordinary spaces.
- All those cells have white foreground, opaque-black background, zero attributes.
- Eight ZWJ-joined women: WcWidth resolves **one 16-cell cluster** (15 empty
  continuations), Unicode/UnicodeWide one 2-cell cluster, NoZwj eight 2-cell
  clusters. Nine women: WcWidth falls back to **18 ordinary spaces**, Unicode/
  UnicodeWide remain 2 cells, NoZwj gives nine 2-cell clusters. These observations
  explicitly test beyond the old two-bit extent assumption.
- Actual `a\tB` plus C0/C1/DEL controls then `C` resolves to `a  BC`: two spaces
  for that native tab and no cells for those controls. Right-aligned box titles
  retain native's one-cell inset (`└───B─┘` in width 7).

## Verification and boundaries

```sh
dotnet tool restore
python3 native/AbiGenerator/toolchain.py
dotnet script --disable-isolated-load-context build.csx -- --native-restore --all-rids
dotnet script --disable-isolated-load-context build.csx -- --native-ci --offline
python3 native/BufferVerifier/verify.py
python3 native/OwnerVerifier/verify.py
python3 native/AbiVerifier/verify.py
```

`BufferVerifier` source-links **exact production** owner/generated ABI/strict
loader/buffer/capture/value files and the **shared** harness/snapshot files, with
no ProjectReference to the intentionally broken high-level assembly. It mirrors
every original BufferTests assertion; those original tests retain all assertions
and now construct buffers with an explicit canonical owner. It checks the
structured golden, metadata, reviewed Unicode, same/foreign/self/disposed source
composition, 64 KiB limits for text and each title, intent/alpha, signed/whole-wide
clipping, empty/deep/nested stacks, exception-safe scopes, resize acceptance,
real linked attributes, real image rejection, exact text separators, atomic
harness capture, 4,200 repeated captures and post-disposal owned data.

The internal deterministic failure seam injects a **managed** exception after
real lease acquisition, verifies a real duplicate-release native cleanup error
is aggregated, and resizes leased storage to exercise real STALE_LEASE release.
Successful owner shutdown then proves no blocking leases remain. This is **not
native allocator fault injection**, nor a total-allocation/memory accounting claim.
The measurement-phase check in this verifier is controller-only; #85's unchanged
OwnerVerifier retains the real native callback/reentry coverage.

During implementation, the trimmed gate caught loss of the primary error in a
catch nested lexically inside `finally`. Inspection of pre-/post-trim exception
tables showed ILLink removed that nested cleanup catch. Cleanup aggregation now
lives in a separate method called by the finally; trimming is **not disabled**
and the real duplicate-release failure assertion is **not weakened**. The initial
failed run and emitted-EH inspection are retained under `/tmp/opencode` for review.

The focused gate runs JIT, self-contained trimmed JIT and NativeAOT and has its
own honestly named `native-standalone-buffer-contract` workflow. Existing owner,
raw ABI/generator, acquisition, main workflow and full `--ci` meanings remain
unchanged. No borrowed Session/frame adapters (#88/#90), recorded hooks (#91),
renderer shim, document migration (#87), legacy tests/demos/PTY deletion, package
consumer migration or full-library compatibility is claimed. Those await their
own slices and #104.

### Observed results (2026-11-18)

Linux x64, .NET SDK 10.0.114, exact locked native 0.8.4:

- `BufferVerifier/verify.py`: **589 assertions each** in JIT, trimmed
  self-contained JIT and NativeAOT. All builds/publishes completed without warnings.
  Final log: `/tmp/opencode/issue86-buffer-verification-final2.log`.
- Unchanged `OwnerVerifier/verify.py`: **167 assertions each**, all three modes,
  no warnings. Log: `/tmp/opencode/issue86-owner-verification.log`.
- Unchanged `AbiVerifier/verify.py`: generator negative/determinism/lock-bound
  MSBuild regressions; all 94 header records plus standalone Yoga layout; raw
  resource/callback/lease matrix; loader rejection/unload fixtures; JIT/trim/AOT
  all passed without warnings. Log: `/tmp/opencode/issue86-abi-verification.log`.
- Official `--native-ci --offline`: complete locked asset restore, immutable
  source replay, **155 acquisition assertions**, zero fixture HTTP requests,
  read-only assets/exports/dependencies/source verification and ABI 2 smoke passed.
  Log: `/tmp/opencode/issue86-native-ci.log`.
- `git diff --check` passed. No lock/generated ABI/loader/acquisition/owner changes;
  no commit, staging, push or forge operation. Successful unique verifier scratch
  was removed by the existing verifier convention; failed diagnostics remain.
- No full legacy assembly/test/demo/PTY/package-consumer or full `--ci` pass is
  asserted. The original BufferTests/GoldenTests are adapted and preserved; their
  behavior is exercised by the source-linked verifier until the complete library
  can compile at the later integration gates.
