# Rendering diagnostics — #111

OpenTUI **0.8.4**, `d4a2af24ba50636da5f222367f91746a1bf89644`, checked Context ABI
**2**. See the [runtime API and environment policy](../Bbt.OpenTui/Runtime/README.md#rendering-diagnostics),
[frame contract](CONTEXT-FRAMES.md) and [Session contract](CONTEXT-SESSIONS.md).

## Snapshot sources and exact-pin limits

| API | What it observes |
| --- | --- |
| `NativeSession.GetStats()` | `ot_scene_get_stats` with the generated ABI 2 record. `renderer.zig:completePresentation` publishes count/cells and valid timings. The latest work ticket names a presented scene; skipped, cancelled, failed and snapshot-only split submissions cannot publish scene work. No managed counter substitutes for a native one. |
| `NativeFrameWork` | Visits, geometry, Yoga, feedback, member, cell, row, host request and path fields as exposed by the pin. The header has `hit_cells_*` fields, but the pinned Zig frame-work record does not count them, so the ABI supplies zero. They do not establish that no hits were produced. `Forced` is the native scene's forced-full debug flag; a forced output encode reports `Screen`, even if scene `DamageRows` is zero. Timing values in native microseconds become `TimeSpan`, and validity flags preserve missing render/write timing. |
| `ConfigureDebugOverlay` and host samples | `ot_session_set_debug_overlay`, `ot_session_update_stats` (milliseconds, FPS), `ot_session_update_memory_stats` (32-bit bytes). All are checked calls on the existing owner; no terminal phase transition or output pumping. The pin paints the overlay during encoding, after the checked DONE draft was copied. A second read/lease of encoder cells would taint retention, and no such read is used for frame capture. Overlay sampling leaves native averages intact across host resets; the overlay itself may affect work. |
| `DumpHitGrid()` | `ot_session_dump_hit_grid` uses `Scene.hitToken` after the native presented fence. It supplies one byte per cell plus line breaks, with size bounded by the attached viewport and its Context render-cell limit. The file may show a still-presented token that managed routing would reject. No managed hit grid, output capture or logging is maintained. |
| `NativeDiagnostics.AbiVersion` | The actual version returned by the hash-verified module during loader bootstrap. `Version`, `AssetPath`, and `Sha256` identify the exact binary. |
| `NativeDiagnostics.GetContextLimits(owner)` | Creation-time limits passed to checked `ot_context_create`. The initial object table can grow to the greater of that initial count and 4,194,304, subject to allocation success. The cell limit applies per renderer, not to Context memory. It is a copied configuration snapshot, independent of resource lifetime. |
| `NativeDiagnostics.GetAllocatorStats(owner)` | Exact-pin `getAllocatorStats` from `runtime-abi.zig` (outside `opentui.h`): four `u64` fields, one byte of Zig `bool`, padded to 40 bytes on the packaged linux-x64 ABI. Resolved in the verified module and called via the supplied live Context's owner. The numbers are for the **standalone process allocator** and are normally zero in this host. The release asset does not track requested bytes, so `RequestedBytes` is `null`. `getArenaAllocatedBytes` always returns zero at this pin. No checked API reports the Context's actual allocator usage; the Context uses separate allocation and neither these figures nor .NET GC counts can stand in for it. |

`NativeRenderStats.OutputWriteTime` comes from the ABI's `stdout_write_time`.
`renderer-output.zig:FeedBackend.endFrame` measures enqueue into the native
feed; that timing is published at presentation but excludes output draining,
transport writes and flushes. Use the host's `LastFrameTime` to include the
wait for presentation in a frame's observed duration.

The standalone allocator snapshot traverses Zig allocator bookkeeping without
locking it against native writers. The managed package does not use its sole
allocation path, the standalone span feed (checked Sessions do not use that
legacy export). If embedding a separate native consumer of those exports in the
same process, quiesce its standalone allocator before requesting a snapshot.
The managed host does not install a process-global `setLogCallback` or drain the
existing bounded Context diagnostic queue implicitly. It does not call native
diagnostics from a finalizer or permit those calls from a native callback.

For native crash reports use symbols from the exact release, architecture and
libc; a separately built debug library need not match. On Linux check the ELF
build ID and use the release `.debug` image alongside the library. Report the
version, library hash, ABI, runtime, OS/arch/libc, a reproduction and a native
trace; review crash dumps for application data before sharing.

## Verification

`RenderingDiagnosticsTests` exercise the public API through the same checked
Session and manual-clock headless driver used for hosted frames. They cover a
clean scheduler, an unchanged submission, one-cell retained damage, forced
encoding, bounded/reset samples, blocked presentation, memory event ordering,
native callback admission, overlay bytes vs. capture/hits and grapheme fitting.
`native/FrameVerifier/verify.py` runs those cases and uses separate child processes
to verify environment precedence and that the native hit dump is unchanged while
presentation is blocked, in JIT, trimmed JIT and NativeAOT.
`native/verify-host.py --case rendering-diagnostics` drives the actual
sandbox over a PTY: visible overlay, corner change, toggle, live counters,
explicit hit dump in temporary scratch, and exact termios restoration.
