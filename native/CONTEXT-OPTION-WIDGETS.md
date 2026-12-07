# Recorded Select and TabSelect — #101

Target: OpenTUI **0.8.4** (`d4a2af24ba50636da5f222367f91746a1bf89644`),
checked Context ABI 2. See the [widget guide](../Bbt.OpenTui/Renderables/README.md#select-and-key-bindings),
[recording contract](CONTEXT-PAINT-HOOKS.md), and [host test driver](CONTEXT-HEADLESS.md).

- Both option widgets are focusable custom scene leaves. `RenderSelf` reads the
  recording slot's prepared paint bounds and managed state, and emits bounded fill
  and text records. The widget arranges only its own rows or tab slots; the native
  scene supplies layout, clipping, opacity, z-order and hit geometry. Select has
  no intrinsic size. TabSelect's Yoga provider requests one row plus its optional
  underline and description; toggling them invalidates intrinsic measurement.
  Explicit height and flex constraints remain in force.
- The pin's paint slot and `ot_scene_get_layout` expose the border box but no
  computed padding. Widget padding still participates in Yoga sizing; to inset
  the artwork, put the widget in a native padded parent. Absolute signed draws
  use native clipping: visible glyphs can survive a negative left origin, and a
  partially clipped wide glyph does not draw. Select reserves the thumb cell on
  its row before fitting the text, even when the selected row carries the thumb.
  TabSelect uses that same native clip to bound the amount of underline text it
  generates for a logical tab wider than the viewport.
- The generated `ot_buffer_draw_text_record.max_width` / `OT_BUFFER_DRAW_FIT_ELLIPSIS`
  fields are the same ones used by the pinned Core `drawTextFit`. Native
  `buffer.zig:TextRow` handles fit, zero-width clusters and wide glyphs during
  playback with the active render buffer's width method. This removes the old
  `TextBufferView`, managed cell-width search and zero-width filtering/cache.
  TabSelect still takes the first physical line and maps tabs to one space, and
  selected values/events still carry the original strings. Both widgets retain
  their shared C# window/selection, key maps and reentrant event delivery.
- Select records only the item rows intersecting the native slot clip. Both
  widgets reject wholly disjoint fitted labels before reading or encoding their
  contents. A partial intersection never changes the recorded origin or the
  fitting width, so the native renderer still chooses what remains visible.
- An option can be longer than the 65,536-byte checked draw limit. For an
  intersecting row, encoding examines a bounded UTF-16 prefix. Only when the
  encoded label would exceed the draw limit does it cut that prefix at a .NET
  extended-grapheme boundary, reserving an ellipsis for TabSelect. This is a
  byte-budget policy, independent of native glyph-width fitting. If a long run of
  zero-column clusters uses the byte budget, later visible text can be omitted.
  The original option data is never replaced by this presentation prefix.
- The two demos continue to update focus status on normal focus changes and
  skip the `Disposed` loss during tree teardown. `DemoHost` completes a buffer
  demo draw when its own accepted attempt is presented. Delivery of an earlier
  frame can otherwise pause the host before a newly installed draw runs.

## Verification

```sh
python3 native/FrameVerifier/verify.py
```

The JIT/trim/AOT matrix runs the two actual test classes (including data rows)
on `HostedRuntimeDriver`, both source-linked sandbox option demos headlessly,
and `verify-host.py` against the actual `Menu`, `DemoHost`, `TreeSession`, and
catalogued demo sources under a real PTY. The verifier explicitly lists four
linked demos for trim/AOT; the full sandbox keeps its existing catalog and CLI.
The focused PTY path covers menu input and Ctrl+C, numeric launches of the
editor and animation, the Select demo's keyboard flow and return to a rebuilt
menu, editor paste/exit, and termios and alternate-screen restoration. Use
`--case` to select these when calling
`verify-host.py` with `--executable-arg=--sandbox` on the verifier binary. Its
default case selection remains the full sandbox gate.

The native VERIFY cases exercise a two-row damage band after option replacement
and a zero-damage retained paint with unchanged cells and published hit identity.
Unicode fixtures cover a wide glyph at the Select thumb and ancestor clip,
standalone zero-width clusters, and different TabSelect fit results under
explicit native Unicode and wcwidth render-buffer configuration.

On Linux x64/glibc, .NET SDK 10.0.114, the initial matrix passed **511 cases per
mode**: 25 Select and 27 TabSelect test cases, both sandbox option demos, and
457 prior frame cases. The focused menu and direct-editor PTY checks passed in
all three modes. A NativeAOT direct-editor check also passed ten consecutive
runs after the `DemoHost` fix; before the fix, the terminal showed only the
initial blank frame. Logs are under `/tmp/opencode/issue101/`.

The three review regressions failed with tests linked against `eed0713`: a
1,050-row Select clipped to five rows exceeded the 64 MiB recording limit;
visible and wholly clipped 65,537-byte TabSelect labels exceeded the per-draw
limit. After culling and bounding the paint text, FrameVerifier passed **514
cases per mode** (26 Select, 29 TabSelect, both option demos and the prior cases)
in JIT, trimmed JIT and NativeAOT, with the same PTY checks. SceneVerifier passed
**48 cases per mode**. The review tests check zero retained damage after changing
a fully clipped option, show the long label after revealing it, and cover a
combining cluster that straddles the byte cutoff. Logs:
`/tmp/opencode/issue101-review-fix/` and
`/tmp/opencode/issue101-review-fix-baseline.dzCDm8iF/results.log`.

Full `dotnet build Bbt.OpenTui.Tests` and `dotnet build Bbt.OpenTui.Sandbox`
still stop in `Layout/LayoutTree.cs` (`YogaDimension`, CS0246), after checking
270 imports and 94 records. The full test assembly, full sandbox `--check`,
package/consumer and #104 cutover gate are separate from the results above.
The Select `font` option landed in [#120](CONTEXT-ASCII-FONTS.md#select).
