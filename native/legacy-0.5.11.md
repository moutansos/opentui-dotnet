# Native contract and coverage

**Historical 0.5.11 audit, not the 0.8.4 ABI contract.** Preserved for migration
comparison. Its `VerifyAbi.csx` / `abi-layout.json` evidence and production-wrapper
results apply only to the legacy line (those files were replaced by #84's
whole-header compiler checks). See [current native notes](README.md),
[generated ABI checks](GENERATED-ABI.md) and [ADR004](../plans/004-native-scene-architecture.md).

## Pin and supported matrix

The source of truth is `opentui.lock.json`: upstream **0.5.11**, source commit
`6b9863ea7c5fae22bfebb23c242ddcc4c2b0aa0e`. Both npm `@opentui/core` and
`@opentui/core-linux-x64` metadata report that commit. Source was acquired from
the exact codeload revision, not a local checkout or upstream main. The lock
records source SHA-256, npm archive SHA-512, library SHA-256 and every ELF export.
There is no native version-reporting export; diagnostics report the embedded pin
whose asset hash is verified before loading. Symbol checks alone are not an ABI
compatibility claim.

| RID | Package status | Runtime verification |
| --- | --- | --- |
| linux-x64 (glibc) | included | Ubuntu 24.04 x64; offscreen, memory renderer, package, trimmed self-contained, single-file, NativeAOT |
| linux-arm64, osx-x64, osx-arm64, win-x64, win-arm64 | deferred | official packages exist; suitable runners not yet verified |
| linux-musl-x64, linux-musl-arm64 | deferred | official packages exist; suitable runners not yet verified |

ELF symbol versions require glibc >= 2.17. `libc`, `libm`, `libpthread`, `libdl`
and `librt`, plus the glibc dynamic loader, are system dependencies. No companion shared libraries are bundled.
The official prebuild contains Yoga, image, audio and terminal code. The exact
source requires Zig >= 0.16.0; complete compiler/build flags are not published in
npm metadata. Native license notices are in `notices/` and included in the NuGet.

## ABI and lifetime audit

The authoritative files are under `packages/native/src/` in the pinned source:

| Contract | Source and managed representation |
| --- | --- |
| Calling convention | `lib.zig` exported C functions, `[LibraryImport]` + explicit Cdecl |
| Handles | `handles.zig`: generation-tagged `u32`, invalid 0; `ResourceHandle` stores this ID, not an address |
| Bool and lengths | Zig `bool` crosses as one byte; strings use `u32` UTF-8 byte lengths; capabilities strings have `usize` lengths (`nuint`) |
| Color | `ansi.zig`: `[4]u16`, size 8/alignment 2. Low bytes are RGBA8; high bytes preserve palette/default metadata |
| Attributes | `ansi.zig`: low eight style bits; remaining bits can encode links, preserved by snapshots |
| Graphemes | `grapheme.zig`: high flags distinguish start/continuation/image; right extent is bits 28–29, pool ID is never a code point |
| Text | `text-buffer.zig` borrowed memory (`owned=false`) retains pinned append arrays through replacement/destruction. Replacement clears the rope/highlights and replaces managed-owned slots with empty spans before unpinning; append reuses those IDs through `textBufferAppendFromMemId`. Plain `Text` replacement uses a default-style `textBufferSetStyledText` chunk to reclaim the rope arena: `Clear` + `Append` leaks old arena allocations. Never reset a registry that has held views: `text-buffer-view.zig:init` retains its `...` chunk in that registry. A no-view empty replacement may safely reset it to recover append capacity. There are 255 shared lifetime slots (append high-water mark, one per view, one for plain/styled copied replacement); exhausted registration throws rather than silently dropping text. |
| Styled text | `textBufferSetStyledText(u32,?[*]const StyledChunk,u32) void` synchronously copies text/colors/links. `StyledChunk` is pointer, usize, optional color pointer x2, u32 attributes, optional link pointer, usize (56 bytes on x64). Empty input is cleared explicitly because the export returns early for count zero. Each managed TextBuffer exclusively owns/attaches a syntax registry; destroy text before registry, including finalization. Native chunk names are reused; public registered styles use a separate name prefix and owner-checked tokens. |
| Text highlights/lines | `ExternalHighlight` has u32 start/end/style, u8 priority, u16 reference (size 16, reference offset 14). Highlight offsets exclude newlines; selection/range offsets include them. `ExternalLineInfo` has four borrowed u32 pointer/length pairs and a maximum-width u32 (size 64). Copy all arrays under the native gate; expose document offsets, widths, source lines and wrap indices, never pointers. Truncation and tab indicators use native view operations. Production `StyledTextTests` and hosted `StyledTextRenderableTests` cover replacement, Unicode, reflow and lifetime behavior. |
| Editing | `edit-buffer.zig`: copied UTF-8; logical rows/display columns. Views are native owned children, destroyed by parent teardown |
| Input length integration | `lib.zig:editBufferGetTextRange(u32,u32,u32,?[*]u8,u32) u32` copies a display-column range into caller-owned UTF-8 storage, including whole graphemes intersecting the range. Unlike the comment in `edit-buffer.zig`, the pinned binary includes a wide cluster when the range starts inside it. `editBufferClearHistory(u32) void` drops undo/redo without moving the caret. Both use the existing pin and are exercised through production wrappers in `InputRenderableTests`. |
| Reusable editor replacement | The pin's `editBufferSetText` allocates a registry slot per replacement and silently stops storing text when its 255 slots fill. `EditBuffer.Text` instead retains one pinned UTF-8 array in a reusable borrowed slot: `textBufferRegisterMemBuffer(u32,?[*]const u8,u32,bool) u16` returns the slot or `0xffff`; `textBufferReplaceMemBuffer(u32,u8,?[*]const u8,u32,bool) bool` swaps it. Clear history and the document through `editBufferClear(u32) void` before reusing the slot, then `editBufferSetTextFromMem(u32,u8) void` resets the editor's add-buffer length/caret. Never reset/clear the whole text registry: that would free the editor's private AddBuffer pointer. Retained memory is unpinned only after native references are replaced or the editor is destroyed, including SafeHandle finalization. Replacement normalizes CRLF/CR to LF as native does, verifies read-back and throws on native failure. Tests cover mixed newlines, hundreds of replacements, GC compaction, subsequent insertion/history and live view identity. |
| Renderer buffers | Borrowed IDs; independent destroy is prohibited. Managed access invalidates at commit/resize/disposal |
| Cursor snapshot | `lib.zig:getCursorState(u32,*ExternalCursorState) void` fills `u32 x,y`, three `u8` fields (visible/style/blinking), one padding byte, then four `f32` RGBA channels (size 28, color offset 12). `Renderer.Cursor` exposes native one-based position/visibility; tests check layout and native round-trip plus editor visibility inside/outside scrolled clips. The native pin is unchanged. |
| Yoga | `yoga.zig`: actual pointers, C enum `u32`, float dimensions. `LayoutTree` owns nodes recursively; node wrappers retain the tree |
| Events | `event-bus.zig`: C callback `(u8*,u32,u8*,u32)`. Rooted delegate copies bytes, queues events and contains exceptions; sink destroy disconnects editors before releasing delegate |

`VerifyAbi.csx` extracts the exact standalone declarations from the hashed source
archive and invokes Zig to check sizes/offsets against `abi-layout.json`:

```sh
dotnet script native/VerifyAbi.csx
```

This upgrade-time layout probe was run with Zig 0.15.2 on x64; it compiles only
the extracted ABI declarations, not the upstream implementation requiring 0.16.
Normal tests compare the checked native-derived data with managed sizes/offsets
and exercise the actual published binary. NativeAOT consumer tests exercise
the delegate callback as well as scalar, string, pointer and output-struct calls.

All wrappers and finalizer release operations share one lock. This protects
global handle, grapheme and link pools and prevents native pointer copies from
racing with mutation. Native modules and global pools remain process-lifetime.
No managed handler is called from a native event callback; applications drain
events on their dispatch thread. Do not infer per-resource allocation leaks from
the arena's retained capacity. Allocator diagnostics are deferred.

## Unicode inspection

The pin exports `bufferWriteResolvedChars`, but no per-pool-ID resolver. Inspection
copies scalar cells directly and resolves each packed cluster by composing its
complete native cell span into a scratch native buffer, then calling the native
resolver. This preserves cluster boundaries without assuming .NET and native
Unicode segmentation agree, and without accessing private pool layouts.
It adds inspection-only interop cost per complex cluster; drawing remains a
native-sized text-run operation. Continuations preserve colors/attributes and
have empty text. Image-cell inspection explicitly throws until image snapshot
semantics are implemented. Tests cover combining sequences, ZWJ emoji, CJK,
continuations, edge clipping, ownership, and a reviewed structured golden.

## Headless renderer findings

`lib.zig:createRenderer` selects **bufferedDestinationKind=1 (memory)**,
remoteMode=1 (local), feed=null. There is no legacy testing flag in this pin.
`Renderer` supplies dimensions, disables native output threading and never calls
`setupTerminal`. `Terminal.init` receives no environment map; environment
overrides return immediately. Native shutdown returns before restoring terminal
state when `terminalSetup` is false, and destroy uses flush_input=false.

The renderer copies completed data into current and resets next. Tests verify
consecutive/unchanged/forced frames, hit-grid commits and resize. Package smoke
processes run with redirected stdin/out/err and bogus ambient dimensions and
require exactly `OK` on stdout, empty stderr. `verify-headless.py` repeats the
packaged NativeAOT scenario with a pseudo-TTY available under two TERM values
and asserts unchanged terminal modes. A syscall trace on this runner showed
only .NET startup TCGETS reads, no terminal-setting ioctls and no native writes.

ANSI output validation is separate from cell correctness. The explicit
`Renderer.CreateTerminal` opt-in is a minimal terminal lifecycle host; exercise it
manually with `dotnet run --project Bbt.OpenTui.Sandbox`. Full ANSI diff
correctness and terminal interoperability are follow-on tests.

## Coverage and next work

`api-coverage.md` inventories every dynamic symbol, including transitive
C/C++ dependency symbols marked internal. Implemented groups have behavior
tests in the named test directories; internal dependency exports are not public
OpenTUI operations. Remaining native exports are deliberately deferred:

1. Extend core convenience operations: richer cursor/navigation, shared syntax registries,
   complete renderer
   capabilities and diagnostics, clip/hit-grid stack convenience methods.
2. Expand Yoga styles, native text measurement hooks, and callback integration
   after the initial owned tree is usable. Global layout callbacks remain unbound.
3. Image decoding/composition/transport and snapshot representation, including
   licenses and platform behavior verification.
4. Audio device/mixer/stream services, clipboard async services and OSC52,
   embedded-terminal emulation, and native span feeds with explicit cancellation
   and lifetime contracts.
5. Additional RIDs only after actual runner verification; TypeScript widgets and
   reconcilers remain a separate managed UI-layer project.

Milestones 1–3 are covered by native tests; milestone 4 has the styled, wrapped,
editable scenario, basic Yoga, events/hit grids and imperative sample. Milestone 5
delivers and verifies the Linux package. This is an initial native surface, not
full export parity; the inventory records the remaining work explicitly.
