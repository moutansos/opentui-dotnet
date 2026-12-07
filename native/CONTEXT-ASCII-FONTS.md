# Bitmap fonts — #120

Targets OpenTUI **0.8.4**, `d4a2af24ba50636da5f222367f91746a1bf89644`, with
the existing checked Context ABI 2. See [widget usage](../Bbt.OpenTui/Renderables/README.md#bitmap-fonts),
[recorded paint](CONTEXT-PAINT-HOOKS.md) and [selection](CONTEXT-SELECTION.md).

Core renders an explicit, immutable `ASCIIFontFace` supplied by the application.
The optional [Bbt.OpenTui.Fonts.CFonts](../Bbt.OpenTui.Fonts.CFonts/README.md)
package embeds the exact pinned JSON for JIT, trim and AOT and carries its
editable form, GPL license text and [notice](../Bbt.OpenTui.Fonts.CFonts/Fonts/NOTICE.md)
under `Fonts/`. It depends on the exact matching core package. The core license
expression is `MIT AND LGPL-2.1-or-later`, covering the managed code and native
FFmpeg, and the companion's is `MIT AND GPL-3.0-or-later`.

## Paint and measurement

- The upstream `lib/ascii.font.ts` draws each non-space glyph cell with native
  scalar alpha blending. Measurement sums glyph widths plus the face's numeric
  letterspacing (except after the last unit); an unknown UTF-16 unit advances by
  the face's space width alone. Like the pin, the port does not draw the font's
  `letterspace` artwork. A supported space glyph can itself have ink (e.g. Grid).
  Color tags choose palette bands; missing bands fall back to band 1.
- `ASCIIFont.Draw` uses the checked draw operation on the buffer owner for the
  whole call. `ASCIIFontRenderable` is a measured, buffered custom leaf: it clears
  its local surface, draws ink during preparation, and lets native compose it.
  Positive prepared sizes allocate or resize the surface; normal checked buffer
  size and frame limits apply. Ordinary `Layout` constraints remain in force
  instead of forcing the measured width and height on every source change.
  Drawing and hit testing use native placement, ancestor clips, z-order and
  opacity. Use a padded parent to inset artwork; it starts at the native paint
  origin. Node-owned surface release follows the normal buffered retirement path.

## Source selection

The coordinator admits presses against presented native hits and routes drag and
capture. The font maps local bitmap columns (including the following inter-letter
gap) to occupied source units. The map uses the same advance as the draw and
groups .NET text elements for copy, including surrogate, combining and ZWJ
sequences, without changing the pin's UTF-16-based bitmap spacing. A stationary
Cell press is empty, and a drag includes both occupied ends. Unlike the pinned
ASCII helper's cell-only projection, Word and Line use the scene text gesture
conventions: pinned word separators (so slash stays in words), source CR/LF
line boundaries, and trimming only spaces and tabs on a nonblank line. Source
line breaks do not create another bitmap row. The copy preserves the original
string, including its line endings.

Custom copy joins the coordinator's structural sequence and does not add native
document `Ranges` or support `SelectionCoordinator.Set` endpoints. `Selection`
on the font reports its own half-open UTF-16 offsets. `Text` or `Font` replacement
ends the current gesture projection and fences stale hits until presentation,
even when another participant's hook edits a newly admitted endpoint before its
first projection. Reordering participants can change the structural edges of an
existing gesture using its admitted bitmap cells while new hits are pending.
Color and highlight changes preserve the selected source. Selection background
covers only the chosen bitmap columns and height; selected ink is drawn once
over that fill. No highlight is painted by default.

## Select

`SelectRenderable<T>.Font` is a mutable nullable face. The existing recorded
Select body uses the shared bitmap operation within the native paint slot. Its
name height, optional description row and spacing drive the existing centered
window and scroll thumb. Color selection/focus, key navigation, activation events
and native hit identity stay the same; a mouse hit is routed to Select and is
not a new option-activation gesture. The recorded clip and reserved thumb cell
bound ink emission. The managed small-height Select policy still shows the
clipped selected item rather than requiring an entire option row to fit.

## Reference evidence

[`ascii-font-0.8.4.json`](../Bbt.OpenTui.Tests/Snapshots/ascii-font-0.8.4.json)
contains character rows and ink-band rows captured from the pinned TS renderables
with the exact locked native library. For each face, use upstream
`measureText` for the dimensions of `OPEN` and `a I!?éZ`, then construct a
`createTestRenderer` of that size, add `ASCIIFontRenderable` with
`color: ['#ff0000', '#00ff00']` and `backgroundColor: '#112233'`, and call
`renderOnce()`. `captureCharFrame()` supplies each full row; `captureSpans()`
supplies band `1` (red) or `2` (green) on ink, with blanks represented by spaces.
The Select fixture uses a 14×8 focused Tiny select, one spacing row, and `Hi` /
`Alpha`, `Go` / `Beta` options. The `OPEN` Tiny and Block rows also appear in the
[pinned component docs](https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/web/src/content/docs/components/ascii-font.mdx).

`ASCIIFontRenderableTests` compares these snapshots with frames from the shared
headless driver and exercises checked buffer draws, selection, presentation,
retirement and Select. The FrameVerifier runs the same cases and the actual
sandbox demo under JIT, trimmed JIT and NativeAOT. The package verifier checks
the separated assets, licenses and dependencies, then exercises a custom face
from the core package and the pinned frames from the companion package.
