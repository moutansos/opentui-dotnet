# Standalone Context buffers and drawing — #86 / #103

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
and RGB/indexed/default intent metadata. Draws pass packed `Color` words unchanged.
Noncanonical packed inputs reject. Direct attributes
accept only low-eight style bits; capture preserves the **whole u32**, including
native hyperlink bits, which are not reusable direct-draw inputs.

Omitted text background omits `HAS_BACKGROUND`; explicit transparent background
sets it with all four words. Native text blending can make their **results equal
on an opaque background**, but they differ over translucent cells. RespectAlpha
primarily belongs to the **source** in composition: a full-opacity source without
it can copy a translucent cell. No managed destination-based blend approximation.

Width methods map directly to native 0/1/**2 (NoZwj)**/3. Text draws use native
encoding/segmentation. See [drawing and color values](#drawing-and-color-values-103)
for checked reusable glyphs and additional drawing operations.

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

`Opacity` queries the native effective value, including all accepted pushes.
ABI 2 has no checked getter for the current clip or either stack's depth. A
recording has the prepared `Clip` and `InheritedOpacity` supplied by its slot;
those values are the inheritance floor and are not readbacks after custom pushes.
Recording a native opacity query yields no result to the hook, so it is omitted.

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
All failures release, including checked/allocation failures and stale
storage; primary and cleanup failures are both retained.

`Capture` reports checked native placement tags through `Cell.IsImage` (#121).
Both capture and `GetText` use the native resolved glyph, which may be a space
before encoding; see [image capture](CONTEXT-IMAGES.md#scene-and-capture). `GetText(false)` preserves
spaces without separators; `GetText(true)` appends **LF after every row, including
the last**, preserving the old public contract. `CellFrame.ToPlainText()` instead
joins rows with no final LF.

`CellFrame` stores native version, native **asset RID** (not a distro RID such as
arch-x64), and actual width method at capture. `FrameSnapshot` serializes these
owned values with `Utf8JsonWriter` (no reflection-dependent anonymous objects),
restores them on deserialize, and diffs them as well as every cell/color/attribute.
An old 0.5.11 snapshot can no longer falsely pass by dropping metadata.

## Drawing and color values (#103)

```csharp
Color ink = Color.FromIndex(196, Color.Parse("#b03229"));
Color paper = Color.DefaultBackground();
source.SetCell(0, 0, new System.Text.Rune('A'), ink, paper, TextAttributes.Bold);
source.DrawTextFit("界 and a label", 1, 0, 5, ink, paper, ellipsis: true);
using EncodedUnicode glyphs = source.EncodeUnicode("e\u0301界");
source.DrawChar(glyphs, glyphIndex: 1, x: 0, y: 1, foreground: ink, background: paper);
destination.Compose(source, 1, 1, sourceY: 1, sourceWidth: 2, sourceHeight: 1);
```

- `Color.Parse` uses the existing case-insensitive OpenTUI name palette or hex.
  `FromHex` accepts 3/4/6/8 ASCII digits in RGB(A) order, optionally with `#`.
  Invalid input throws `FormatException`, consistent with `FromName`. `ToHex`
  formats only the low-byte snapshot, omitting opaque alpha. Hex cannot retain
  palette/default metadata; copy `Color` or serialize all four packed words.
- `FromIndex` accepts 0–255 with the pinned ANSI-16/cube/grayscale snapshot, or
  a supplied `Color` snapshot including alpha. `DefaultForeground` and
  `DefaultBackground` default to opaque white and black snapshots, respectively.
  Both use the same checked default intent; the output channel selects 39 or 49.
  The encoder uses the index when the terminal supports ANSI-256. Native mixing
  and color matrices can produce ordinary RGB. `FromValues` rounds normalized
  channels to nearest byte (halves up), clamps finite values and maps nonfinite
  values to zero. `FromHsv` takes degrees, wraps finite hue in either direction,
  and rejects nonfinite hue. Saturation, value and optional alpha are normalized.
- `SetCell` overwrites without blending or applying opacity; all scalar cell
  methods honor the checked native clip and replace controls with a space. The
  API takes `Rune` rather than silently selecting the first scalar of a string.
  `SetCellWithAlphaBlending` and scalar `DrawChar` use their native selectors.
  A scalar draw writes one cell; use `DrawText` or indexed `EncodedUnicode`
  glyphs for wide or combining text. `EncodeUnicode` uses the buffer's width
  method, and copies only glyph widths out of its separate checked resource.
  Both colors are required for `DrawChar`. The glyph index is not a UTF-16,
  display-cell or byte index. Native clips encoded glyphs as a whole and retains
  cells' pooled content independently of the encoding resource. Prepare the
  resource before recording; a recording roots it through playback or abort.
- `DrawTextFit` takes display columns from the original signed position,
  supports native ellipsis and uses the same optional background and attribute
  semantics as `DrawText`. Negative width rejects; zero draws nothing. Native
  fits only whole glyphs and applies the clip separately. Existing option-widget
  labels still use an explicit transparent background and skip disjoint rows.
- `DrawGrid` takes increasing signed column and row offsets including each
  trailing border, not widths/heights. At most `RenderCellsMax + 1` offsets per
  axis are allowed; fewer than two on either axis draws nothing. `BorderStyle`
  selects the existing box glyphs. A custom set is exactly eleven runes, in
  box order, and native checks single-cell widths (or zero). Inner and outer
  borders can be selected independently.
- `DrawPackedBuffer` consumes native-endian **48-byte** cells: BG then FG, four
  normalized `float` channels each, u32 character, twelve padding bytes. Width
  and height are source cells. Entire extra cells are ignored; an incomplete
  cell rejects. The pin handles fallback glyphs and clamps finite visible color
  samples. `DrawSupersampleBuffer` groups 2×2 BGRA/RGBA bytes into each destination
  cell. A positive row stride divisible by four defines the source width,
  including padding. Missing samples at odd edges are transparent.
  `DrawGrayscaleBuffer` uses one float per source sample; `supersampled: true`
  averages 2×2 groups and ignores incomplete groups. Optional colors are
  packed `Color` values. Packed and grayscale draws reject nonfinite **visible**
  samples before changing cells; clipped or unused samples keep the pin's
  behavior. Managed code checks dimensions, counts and record sizes; the native
  code still decides which samples can affect the destination.
- `ApplyColorMatrix` borrows sixteen finite coefficients in row-major RGBA
  order and a finite strength (not limited to [0,1]). Foreground, background
  or both is explicit.
  Omitted mask means uniform application; an empty mask selects no cells.
  Mask coordinates and weights are float triples and native skips invalid
  entries and incomplete triples. Native truncates positive fractional coordinates
  toward zero and applies repeated coordinates in order. The number of triples
  is capped by the Context's cell limit. Both overloads ignore clip and opacity, and a transform
  writes RGB snapshots to affected channels.
- `GetSpanLines` groups the existing owned resolved-cell capture per row,
  comparing full packed foreground/background and low-eight style bits.
  Continuations contribute width without contributing text; image cells use
  the native fallback as in `GetText`. Use `Capture` for full attributes and
  continuation identities. No scoped lease or native pointer leaves the owner.
- `SetRespectAlpha` controls how an owned buffer blends **as a composition
  source**. With alpha mode off, at full opacity native can copy translucent
  cells as-is. With it on, native blends; opacity, image and clipping decisions
  remain native. Checked ABI 2 has no readback for this setting and rejects
  changing it on a Session or during recording.
- `Compose` uses the same checked cropped draw record on an owned buffer,
  a `RecordingSurface`, and the exact `FrameDraft.Surface` ticket. Omitted
  extents take the remaining source; explicit zero draws nothing. Overlong
  extents clamp to the source, signed destination origins clip, and source
  coordinates are nonnegative. The original three-argument frame overload
  still composes the whole source. Other added paint methods are on the owned
  and recording surfaces; for direct drafts draw to a same-Context offscreen
  buffer first and compose it using the draft ticket. See [post-processing](CONTEXT-POST-PROCESSING.md)
  for frame-qualified draft color reads, writes and intent-preserving matrices.

Span inputs are copied before owner dispatch for offscreen drawing, and into
the owned, checked recording stream for playback. Draw methods share managed
record/validation code where applicable; pixel blending, clipping, glyph
selection and matrix application use the checked native calls. See
[recording limits and playback](CONTEXT-PAINT-HOOKS.md#frame-and-callback-contracts).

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
real linked attributes, real image-tag capture, exact text separators, atomic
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

### #103 verification

`FrameVerifier` source-links `BufferDrawingTests` and `RecordedPaintTests`. The
new cases cover checked output in `BufferHarness`, narrow source/destination
regions, nested stacks, alpha mode, masked and uniform effects, rejection without
changing cells, recorded payload copies, same-Context glyph ownership, real
focus/recording reentry and a playback failure followed by a successful frame.
The ANSI test captures an actual presented frame, JSON-round-trips the four
packed words, reconstructs the cells in a buffer, and composes a cropped region
into a second Session's DONE draft. Both Sessions use explicit color capability
hints. The second presentation has equal cells and emitted bytes, including
`SGR 38;5;196` / `49` and `SGR 39` / `48;5;25` with deliberately different RGB
snapshots.

```sh
python3 native/FrameVerifier/verify.py
python3 native/BufferVerifier/verify.py
python3 native/SessionVerifier/verify.py
python3 native/SceneVerifier/verify.py
python3 native/TextVerifier/verify.py
python3 native/OwnerVerifier/verify.py
python3 native/AbiVerifier/verify.py
dotnet script --disable-isolated-load-context build.csx -- --native-ci --offline
```

The focused verification uses the lock-matched Linux x64/glibc release library
and .NET SDK 10.0.114. The reviewed source HEAD is `d4a2af24ba50636da5f222367f91746a1bf89644`;
its header matches the acquired asset. Logs are in `/tmp/opencode/issue103/`.

- `frame-final.log`: **601 cases per mode** in JIT, trimmed self-contained JIT
  and NativeAOT, including eight new cases and the existing headless/PTY checks
  (Drag and Selection demos, host transport, terminal lifecycle, parser startup
  and sandbox menu/editor paths).
- `buffer.log` (**589 assertions**), `session.log` (**177 assertions** plus PTYs),
  `scene.log` (**48 cases**), `text.log` (**38 cases**), `owner.log` (**169
  assertions**) and `abi.log`: all passed their JIT/trimmed JIT/NativeAOT gates.
- `native-ci.log`: **155 acquisition assertions**, zero fixture HTTP requests,
  locked asset/source/header/export verification and the ABI 2 smoke passed.

Both `dotnet build Bbt.OpenTui.Tests -c Release` and `dotnet build Bbt.OpenTui.Sandbox -c Release`
still fail in the library with two existing `CS0246` errors for `YogaDimension`
(`Bbt.OpenTui/Layout/LayoutTree.cs:256` and `:361`). The source-linked frame
gate exercises real sandbox and terminal/PTY scenarios; full test execution,
sandbox `--check`, package consumers and full `--ci` remain #104 scope.
