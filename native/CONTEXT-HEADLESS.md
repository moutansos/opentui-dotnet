# Deterministic Context/Session harness — #95

This test slice targets OpenTUI **0.8.4**, commit
`d4a2af24ba50636da5f222367f91746a1bf89644`, checked ABI 2. See the
[runtime guide](../Bbt.OpenTui/Runtime/README.md#deterministic-headless-driver) for
an example, [ADR004](../plans/004-native-scene-architecture.md) for ownership, and
the [#93 terminal lifecycle](../Bbt.OpenTui/Runtime/README.md#terminal-lifecycle-and-test-seams)
and [#94 input](CONTEXT-INPUT.md) guides for the input boundary. No
second layout, paint, hit model, or Session pump was added.

Since #125, the driver, clock and frame snapshot live in
[`Bbt.OpenTui.Testing`](../Bbt.OpenTui.Testing/README.md). The package's public
`TestRenderer` uses the same driver as the repository tests. `FrameVerifier`
source-links the package's driver and the production host so the checked paths
and existing transport/teardown probes still run together under JIT, trim and AOT.

## What to assert

- `HostedRuntimeDriver` drives the real host and its canonical memory Session.
  Use `DispatchAsync`/`ReadAsync` for owner-side state and compound mutations;
  `InputAsync` and `ResizeAsync` use the production input seam. `Attempts` records
  commits, `Frames` records actual presentations. Use `RunUntilIdleAsync` for
  finite work with the manual clock, or `AdvanceAsync` for a deliberate step in
  an animation. A future shared animation alarm is ignored by `RunUntilIdleAsync`,
  as by the host's `IdleAsync`; a due ticker or a paced one-shot frame is real work.
  A quiescence sample describes what had been admitted by that owner turn, not
  future I/O or externally posted work.
- `CaptureAsync` reads an already-owned `CellFrame` at one FIFO observation. If a
  frame's bytes have reached their endpoint, later blocked bytes do not hide it.
  A pending draft, a skipped/failed encode and encoder `CURRENT` cannot publish
  it. No initial presentation means no snapshot. After a normal stop capture
  rejects; it reports an already-settled run failure if available. Capture never
  joins a stopping run, even when rejected or canceled. Keep the previously returned
  snapshot if you need it after stop. The JSON keeps resolved UTF-8, dimensions,
  native version, asset RID, width method, continuations, packed colors and full
  attributes. It does not keep live link URLs, native addresses or image pixels.
- `RendererHarness` drives direct, checked DONE drafts, not hosted callbacks; its
  `RenderOnce(draw)` waits for the memory presentation, not just admission.
  `BufferHarness` owns a Context or borrows the exact supplied one. `Draw` and
  its capture are one owner operation; `CaptureFrame` on an offscreen buffer is
  just a checked copy, not a presentation. Compose only within the same Context.

## What native verification covers

As in pinned Core `packages/core/src/testing/test-renderer.ts`, the hosted and
direct renderer harnesses set `OT_SCENE_DEBUG_VERIFY` before the first frame by
default. `Retained` disables verification; `FullFrame` selects the distinct
`OT_SCENE_DEBUG_FULL_FRAME` mode. Use this only as a control, not as evidence
that retention was verified. According to pinned `opentui.h` and
`scene.zig:paintPlanned`, VERIFY checks reused preparation and, on a native paint
skip or band repaint, checks retained rows and compares cells and hits against a
scratch full repaint. A mismatch propagates through the checked frame step as
`OT_INTERNAL_ERROR`. An error setting the flag fails harness construction; it
does not silently turn verification off. A full paint (e.g. first frame, resize, tainted draft, image
or non-local recording) does not run that scratch paint comparison. Direct
post-DONE drawing is outside it. Image snapshot capture is unsupported; no
managed fallback comparison or release-to-release stats promise is made.

The ABI exports `ot_scene_get_stats` for the **last presented scene work**; it
has no verification counter/flag readback. A nonzero matching `work_frame_id`,
zero `full_path_reasons`, and `damage_rows` of 0 or 1 in the six-row fixture
demonstrate, respectively, the unchanged retained or changed band path under
VERIFY. They do not quantify the scratch work: verification leaves the counts
unchanged. Forcing full work reports `FORCED` and six damaged rows in that same
fixture. `damage_rows == height` alone does not distinguish full-path paint
from a retained path with damage on every row; some reason bits (e.g. SCREEN)
can also come from encoding. Cancelled, failed and output-skipped commits leave
those presented work counts unchanged.

Pinned `context.zig:sceneFrameAcquireBufferLease` taints a frame even when a
consumer only reads the planes. Leasing NEXT before every commit therefore
prevents retention from being exercised on the next frame. Use the exact DONE
ticket with `ot_scene_frame_copy_buffer` into a temporary, same-sized,
same-Context buffer instead (`session.zig:copySceneFrame`); lease **only that
copy**, release it and the scratch buffer before submitting, then publish the
owned cells at the native frame-count endpoint. This uses one additional
temporary native buffer allocation/slot, not an extra renderer or scene.
Explicit `CaptureEncoderComparison` remains a frame-qualified, retention-tainting
diagnostic, never the source for a presented snapshot.

## Reproduce the checks

```sh
dotnet script --disable-isolated-load-context build.csx -- --native-ci --offline
python3 native/FrameVerifier/verify.py
python3 native/SessionVerifier/verify.py
python3 native/BufferVerifier/verify.py
```

`FrameVerifier` source-links the actual `HeadlessDriverTests` (including both
input failure data rows), not a simulated runtime. To iterate on just those
methods after acquiring the pinned asset, build and run:

```sh
scratch=$(mktemp -d /tmp/opencode/headless-95.XXXXXXXX)
dotnet build native/FrameVerifier -c Release --artifacts-path "$scratch/build" --output "$scratch/jit"
"$scratch/jit/FrameVerifier" Headless/ --report
```

The matrix also runs the existing real-TTY isolation, actual sandbox drag,
host diagnostic (`cancel`, `fail`, `input`, `input-delayed`, `input-invalid`,
`protocol`), terminal lifecycle and parser-startup PTY checks. This is not the
full sandbox suite. Full project builds still reach the known unmigrated
`YogaDimension` and renderable override errors; the full test/sandbox/package
gate remains #104, unchanged.

The [#99 control fixtures](CONTEXT-SLIDERS.md) source-link the slider and scrollbar
tests and sandbox slider demo into the same `FrameVerifier`; filter `Slider/` or
`ScrollBar/` for a focused JIT run.
The [#100 scroll fixtures](CONTEXT-SCROLLBOX.md) source-link `ScrollBoxRenderableTests`,
`ScrollLifecycleTests` and both scroll box sandbox demos. Filter `ScrollBox/`.
The [#101 option fixtures](CONTEXT-OPTION-WIDGETS.md) source-link all of
`SelectRenderableTests` and `TabSelectRenderableTests`, both demos, and the actual
sandbox picker for the PTY cases. Filter `Select/` to run the option cases.
The [#103 drawing fixtures](CONTEXT-BUFFERS.md#drawing-and-color-values-103) run
`BufferDrawingTests` through the shared `BufferHarness` (filter `BufferDrawing/`)
and additional `RecordedPaintTests` through a real native scene and Session.
The [#109 animation fixtures](../Bbt.OpenTui/Runtime/README.md#shared-animation-clock)
source-link `AnimationTests` (filter `Animation/` or `Timeline/`) and run the
Timeline sandbox example headlessly and through a real PTY.

## Observed on Linux x64/glibc, .NET SDK 10.0.114

- The unchanged FrameVerifier gate passed **250 cases per mode**, including
  **19 `HeadlessDriverTests` cases**, on JIT, trimmed self-contained JIT and
  NativeAOT, with real TTY/PTY checks in all three modes. An earlier trimmed
  PTY keyboard run observed literal `B` instead of the fragmented Shift+Down;
  the unchanged gate passed on a full rerun, and the two keyboard PTY cases
  also passed against the `a958634` trimmed baseline. No PTY assertion changed.
- The retained-path assertion initially observed six damaged rows rather than
  one with the original pre-commit lease. With the checked offscreen copy, the
  same fixture shows a one-row band, then a zero-row retained paint skip. No
  snapshot golden or pinned native asset changed.
- JIT, trimmed self-contained JIT and NativeAOT passed the Session (177
  assertions), buffer (589 assertions), owner (169 assertions) and scene (48
  cases) verifiers. The Session gate also exercised untouched stdin and actual
  PTY output/restoration and transport failure. Offline native CI verified ABI
  2 and the immutable asset/header/source set, with 155 acquisition assertions
  and zero fixture HTTP requests.
- Local verifier logs and full-build failure diagnostics are in
  `/tmp/opencode/issue95/`.

### Idle review follow-up

`StateAsync` observes a stopping host without joining or driving its native
restore deadlines. `StopAsync` and `JoinAsync` still drive those deadlines.
The idle wait keeps the run's completion in the wait set when the FIFO sample
says it is still ending, even if the run completes before that wait is built.
Known output failure is not writable pressure: it follows the run's error
boundary after cleanup, whereas an accepted write/flush still holds the lease
and requires real transport progress.

The review probes against `0e41177` demonstrated the missed shutdown wakeup,
the misleading blocked-output error in place of the writer failure, and a
passive state read that incorrectly consumed both 10 ms restore deadlines.
The maintained regressions gate real reader retirement and Stream flush; they
use no sleeps or simulated frame outcomes.

After the fixes, the unchanged FrameVerifier matrix passed **254 cases per
mode**, including **23 `HeadlessDriverTests` cases**, on JIT, trimmed JIT and
NativeAOT, with the real TTY/PTY checks. The focused JIT cases also passed 20
consecutive runs, and SessionVerifier passed 177 assertions per mode with its
isolation and real PTY checks. Logs: `/tmp/opencode/issue95-idle-followup/`.

### Capture rejection follow-up

The two stop regressions fail against `d043a1a` with the tests alone: both
rejected admission and a capture canceled before its FIFO turn move the
manual clock from 0 to 20 ms. With passive rejection, neither path advances
time or releases the input lease. Explicit join still performs restoration
and releases input; capture after the joined stop still rejects.

FrameVerifier passed 255 cases per mode (24 headless) in JIT, trimmed JIT and
NativeAOT, with the unchanged real TTY/PTY checks. Both stop paths also passed
20 consecutive focused JIT runs. Logs: `/tmp/opencode/issue95-passive-capture/`.
