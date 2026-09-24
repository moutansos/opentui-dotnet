# Example parity audit

## Scope and evidence

- Local baseline: `82d66edc561c9dfc9bbbe6f0582bb4782bfc5166`, with the current working tree inspected.
- Native ABI pin: OpenTUI **0.5.11**, `6b9863ea7c5fae22bfebb23c242ddcc4c2b0aa0e`.
- Upstream inspected: [sst/opentui at `4954312d`](https://github.com/sst/opentui/tree/4954312d749f71e80664aa8b0e8a75384186eb99), the fetched HEAD.
- Also compared the native pin and our renderable behavioral reference, `ac753b48d386707a931dcf881d0741905b64b4f9`.
- All three upstream revisions have the same example-file inventory. Between the native pin and inspected HEAD, only `packages/examples/src/index.ts` and `mouse-interaction-demo.ts` differ within the four example directories below.
- Inspected local demo implementations, public drawing/text/layout/renderable APIs, upstream catalogs and dependencies, and the implementations of proposed near-term ports.
- Ran `dotnet run --project Bbt.OpenTui.Sandbox -- --check --frames 5`: **12/12 demos passed**, against native 0.5.11, at the default 80×24.
- Upstream examples were source-audited, not executed. Portability recommendations are API/dependency assessments, not completed or runtime-verified ports.

“Port now” means translating the example to C# and using the existing `DemoHost` loop/input conventions, without adding library APIs or changing the native pin. It does not mean importing TypeScript or JSX directly. “Adaptation” means explicitly changing or reducing the feature being demonstrated.

## Executive conclusion

We have a functional native rendering/editing foundation and a small persistent UI tree. Our examples mostly demonstrate low-level capabilities; upstream mostly demonstrates reusable UI components and application behavior.

**Five additional close visual/behavioral ports are immediately justified:** nested z-index, relative positioning, layout switching, the React box gallery, and the React border gallery. A custom-renderable example is also practical as an idiomatic C# adaptation. Existing opacity coverage can now be upgraded to use persistent renderables.

The largest remaining gap is **managed interaction and widgets**, followed by **rich text/documents**. It is not primarily a need to upgrade the native binary. Some smaller gaps are already-exported native functions awaiting managed wrappers.

## Inventory

Count menu entries rather than TypeScript files, which also include helpers, build scripts, plugins, and repros.

| Suite | Catalogued examples | Notes |
| --- | ---: | --- |
| Our sandbox | 12 | Automatically discovered `IDemo` implementations |
| Upstream main examples | 69 | 57 regular entries plus 12 optional 3D/physics entries |
| Upstream React | 15 | Entries in `packages/react/examples/index.tsx` |
| Upstream Solid | 21 | Entries in `packages/solid/examples/components/ExampleSelector.tsx` |
| Upstream SSH | 9 source entry files | Server/transport integrations rather than additional rendering primitives |

These are not mutually exclusive feature counts: React and Solid repeat many core examples. Their hooks, reconciliation, batching, and external JSX plugin semantics are separate framework features.

Upstream main catalog: **9 layout**, **10 input/editing**, **4 scrolling**, **15 text/documents**, **6 rendering/effects**, **3 runtime/tooling**, **10 terminal/native**, **12 3D/physics**.

### What our 12 demos actually cover

| Local file under `Bbt.OpenTui.Sandbox/Demos/` | Coverage | Closest upstream overlap / remaining gap |
| --- | --- | --- |
| `BoxesDemo.cs` | Nested imperative boxes, offscreen buffer composition | Part of framebuffer/box examples; no border-style or layout gallery |
| `BouncingBallDemo.cs` | Seeded animation, half-block drawing, simple gravity | Demonstrates animation primitives, not Rapier/Planck or GPU sprite parity |
| `ClipOpacityDemo.cs` | Animated scissor rectangle and buffer opacity stack | Useful rendering subset; no interaction or renderable clipping showcase |
| `NestedOpacityDemo.cs` | Four opacity toggles, animated fades, multiplied parent/child opacity | Strong overlap with core `opacity-example.ts`, but drawn with buffer stacks |
| `CounterDemo.cs` | Timed text updates | Visual port of React counter; no React state/reconciliation claim |
| `EditorDemo.cs` | Native editing, wrapping, cursor movement, undo/redo, queued native events | Subset of editor/textarea: no reusable textarea widget, selection routing, clipboard, gutters, or focus |
| `LayoutDemo.cs` | Native Yoga layout, percentage/fixed dimensions | Recreates a layout tree each frame; only one simple panel arrangement |
| `RenderablesDemo.cs` | Persistent boxes/text, mutable properties, wrapping, percentage layout, inherited opacity | Only current demo directly teaching the persistent renderable API |
| `TextStylesDemo.cs` | Attributes and RGB gradients via independent draw calls | Not styled chunks flowing/wrapping inside one text node |
| `UnicodeDemo.cs` | CJK, combining and ZWJ text, immutable cell inspection | No draggable Unicode backgrounds, selection, or wide-grapheme overlay scenario |
| `GlyphWidthDemo.cs` | Cell-width inspection of selected glyphs | Useful .NET/native diagnostic rather than a full upstream UI demo |
| `DiagnosticsDemo.cs` | Native pin, asset, RID, reported capabilities | Does not perform terminal capability negotiation |

## Additional examples we can port now

Upstream core paths below are relative to `packages/examples/src/`.

| Priority | Source | Why it fits current APIs | Porting work / value |
| --- | --- | --- | --- |
| 1 | `nested-zindex-demo.ts` | `Renderable.ZIndex`, ordered children, absolute positioning, visibility, mutable titles | Animate group ordering using `DemoHost.NextFrame`. Demonstrates parent stacking and stable sibling order, currently invisible in the sandbox |
| 2 | `relative-positioning-demo.ts` | `LayoutOptions.Position`, physical insets, flex children, clipping, min sizes | Update parent insets before each render. Demonstrates children moving with parents without manual coordinate propagation |
| 3 | `simple-layout-example.ts` | Flex direction/basis/grow/shrink, min/max dimensions, visibility, absolute right/bottom anchors | Port horizontal/vertical/centered/three-column modes, keyboard movement, visibility and autoplay. Much richer than our existing flex demo |
| 4 | `packages/react/examples/box.tsx` | Boxes/text, title color, transparent borders, padding, margins, alignment, nesting | Translate JSX to an owned `RenderContext` tree; use a grid or paging to fit a normal terminal |
| 5 | `packages/react/examples/borders.tsx` | All four border styles already exposed | Small gallery; can also demonstrate existing individual sides, bottom titles, and title alignment |

These require normal host translation: explicit synchronous rendering instead of upstream scheduling, `ConsoleKeyInfo` controls instead of upstream key events, deterministic headless phases, and context disposal. The positioning examples use larger fixed coordinates upstream, so adapt the arrangement or declare a minimum terminal size.

### Existing coverage worth upgrading

`opacity-example.ts` and React `opacity.tsx` are already substantially represented by `NestedOpacityDemo`. Rebuild or supplement that demo using real `BoxRenderable.Opacity` and parent/child ownership, retaining the controls. Our current persistent-tree example has only a fixed nested opacity value; the four-panel opacity demo still uses immediate-mode stacks.

### Useful adaptations supported today

| Source / idea | Supported adaptation | What would differ from upstream |
| --- | --- | --- |
| React `extend-example.tsx` | Subclass `BoxRenderable`, override `RenderSelf`, draw a label using computed `Bounds`, invalidate after property changes | Demonstrates C# extensibility; no JSX component registration or reconciler |
| `wide-grapheme-overlay-demo.ts` | CJK/emoji backdrop, translucent boxes, dimming scrim, z-index changes; move boxes with keys or scripted animation | Mouse dragging and selection omitted; replace styled header with plain text or separate labels |
| `transparency-demo.ts` | Alpha-blended panels over text with keyboard movement and manually selected colors | No mouse drag, automatic theme/palette detection, or renderable selection |
| `framebuffer-demo.ts` | Multiple owned `OptimizedBuffer`s, movement, resizing, alpha composition and cropped views via destination clipping plus offset composition | No ready-made `FrameBufferRenderable` or ASCII font renderer. A demo-local renderable can own a buffer; full font showcase needs more work |
| `text-wrap.ts` | Compare no/character/word wrapping on Unicode text; resize width; inspect native measurements and virtual lines | Full source also uses input/scroll widgets, text nodes, file editing and mouse events |
| Solid minimal textarea | Prompt-style editor driven directly by `EditBuffer`/`EditorView`, with application-level submit handling | No reusable focused textarea, placeholder/cursor styling, or upstream keybinding semantics |

Do not count these as complete upstream example parity. In particular, simple frame interpolation can show animated properties, but does not implement upstream's timeline sequencing, easing, nested timelines, or lifecycle engine.

## Full main-catalog disposition

This table accounts for all 69 main-catalog entries. Grouped rows share the same blocking subsystem; the number column counts menu entries, not files or missing APIs.

| Category / upstream entries | Count | Current disposition |
| --- | ---: | --- |
| Layout: Layout System, Nested Z-Index, Relative Positioning | 3 | Port now |
| Layout: Input & Select Layout | 1 | Needs input/select widgets and focus routing |
| Layout: OpenTUI Demo | 1 | Can extract box/text/layout scenes; full example includes a custom tab controller and custom border characters |
| Layout: Split Footer Image, Split Footer Streaming, Split Mode | 3 | Needs split-output/scrollback host; image and document scenes have additional dependencies |
| Layout: VNode Composition | 1 | Basic tree nesting works; VNode factories, delegation/style composition, input and mouse behavior absent |
| Input: ASCII Font Selection | 1 | Needs font rendering plus selection |
| Input: Editor | 1 | Native editing subset exists; textarea widget, advanced navigation/selection, clipboard, gutter and event integration absent |
| Input: Extmarks | 1 | Needs extmark controller, styling/highlight integration, editor behavior |
| Input: Input, Select, Slider, Tab Select | 4 | Needs reusable widgets and input/focus dispatch; slider also uses mouse interaction |
| Input: Keymap | 1 | Needs command/keymap dispatch and interactive widget integration |
| Input: Mouse Interaction, Text Selection | 2 | Needs mouse parsing, hit dispatch, drag/capture and selection coordination |
| Scroll: ScrollBox, Scrollbox Mouse Test, Scrollbox Overlay Hit Test, Sticky Scroll | 4 | Needs scroll containers, offsets, scrollbars, wheel/key handling, clipping/hit integration and sticky policies |
| Text: ASCII Font | 1 | Needs managed font data/rendering; not a native ABI upgrade |
| Text: Code, Diff, HAST Syntax Highlighting, Markdown, Markdown Code Block Renderer | 5 | Needs styled text/highlights, document renderables and parsing/theme integrations; some also need scrolling/gutters |
| Text: Full Unicode | 1 | Native grapheme rendering supported; complete example adds dragging, styled content and a vignette effect |
| Text: Link | 1 | Link allocation/attributes and rich-text inheritance unbound; example also has mouse handling |
| Text: QR Code | 1 | Needs QR encoder/intrinsic renderable; full lab additionally needs textarea/select/scroll widgets |
| Text: Styled Text, TextNode | 2 | Needs chunked styles and text-node composition |
| Text: Text Truncation | 1 | Native truncate export exists but is unbound; full scene also uses styled text |
| Text: Text Wrap | 1 | Wrapping subset available; full interactive lab needs text nodes and widgets |
| Text: TextTable | 1 | Needs table layout/renderable, styled cells, selection and scrolling |
| Text: Wide Grapheme Overlay | 1 | Keyboard/scripted visual adaptation now; full mouse interaction absent |
| Rendering: Framebuffer | 1 | Broad drawing/composition subset available; font and framebuffer-renderable conveniences missing |
| Rendering: Grayscale Buffer | 1 | Two relevant native drawing exports are unbound |
| Rendering: Native Image Lab | 1 | Image loading, renderable/transport and snapshot semantics absent |
| Rendering: Opacity | 1 | Substantially covered; persistent-tree version possible now |
| Rendering: Timeline | 1 | Needs managed timeline/easing/sequencing engine |
| Rendering: Transparency | 1 | Alpha rendering supported; mouse, theme/palette and selection portions absent |
| Runtime: Console | 1 | Needs console capture/overlay service and interaction |
| Runtime: Core Plugin Slots | 1 | Needs registry, slot ownership/caching and plugin lifecycle/error model |
| Runtime: Live State Management | 1 | Needs live-request scheduling/lifecycle semantics; manual animation is not equivalent |
| Terminal: Embedded Terminal | 1 | Needs native emulator bindings, PTY integration and input/resize/scrollback handling |
| Terminal: Audio Capture, Audio Streaming, Audio | 3 | Native audio service wrappers absent; example controls add widget dependencies |
| Terminal: Clipboard & Paste | 1 | Clipboard services, paste decoding/routing and textarea integration absent |
| Terminal: Focus Restore, Keypress Debug | 2 | Needs raw input/protocol parsing, terminal focus/capability events; full debug UI also scrolls |
| Terminal: Notification | 1 | Needs terminal notification/capability APIs plus interactive UI |
| Terminal: Terminal Palette | 1 | Needs query/reply handling, palette cache and interactive widgets |
| Terminal: Terminal Title | 1 | Small native wrapper/host-access gap |
| 3D: Draggable ThreeRenderable, Fractal Shader, Golden Star, Magick Arena, Physics Planck, Physics Rapier, Phong Lighting, Shader Cube, Sprite Animation, Sprite Particles, Static Sprite, Texture Loading | 12 | Requires substantial GPU/3D/sprite/physics integrations and assets; not enabled by existing buffer APIs alone |

The separate `pcm-playback.ts` utility is not a menu entry and is likewise blocked by audio wrappers. The `xterm-web-demo` server is a transport/browser integration, not an additional managed drawing demo.

## Framework and transport gap

### React

- **Close ports now:** box and border galleries.
- **Already represented visually:** counter and opacity.
- **C# adaptation now:** custom renderable from `extend-example.tsx`.
- **Blocked by shared missing features:** basic input form, animation timeline, ASCII font, rich text, scroll, line numbers, diff, keymap.
- **Framework-specific:** synchronous flush versus batched reconciliation and external React plugin slots. Recreating their screenshots would not demonstrate those behaviors.
- Additional non-menu files such as `hooks-demo.tsx` and `plugin-slots-errors.tsx` teach framework APIs we do not expose.

### Solid

The 21 menu entries predominantly exercise the same missing interaction/document layer: input, autocomplete, textarea, selection, tabs, scroll, custom scroll acceleration, code/diff/gutters, rich text/truncation, and keymaps. Session streaming depends on scrollbox/sticky behavior. Its animation scene also depends on split mode. Plugin slots and extension registration include Solid-specific semantics. The minimal textarea and custom drawing portions can be adapted, but would not establish Solid API parity. Standalone repro files are not counted as separate feature demos.

### SSH

Nine entry files cover minimal/imperative apps, authentication, authorized keys, middleware, lifecycle and React/Solid server apps. Porting them requires an SSH session/transport host and an output/input abstraction suitable for remote terminals. The existing memory renderer is useful infrastructure, but its cell snapshot API is not a complete SSH ANSI transport.

## Small additions with good example payoff

| Addition | Evidence in current native coverage | What it unlocks |
| --- | --- | --- |
| Grayscale drawing and supersampling | `bufferDrawGrayscaleBuffer`, `bufferDrawGrayscaleBufferSupersampled` are deferred in `native/api-coverage.md` | A close port of the grayscale pattern comparison; use existing frame loops and direct buffer drawing |
| Native text truncation | `textBufferViewSetTruncate` is deferred | Unicode-aware truncation demo; exact rich-text source also needs chunk styles |
| Terminal title wrapper | `setTerminalTitle` is deferred | Simple standalone terminal-title demo; decide title restoration and headless behavior and expose a route through the host |
| Styled text and highlight support | `textBufferSetStyledText` and highlight operations are deferred | Styled-text demos and a foundation for text nodes, code, tables and markdown; composition/inheritance still require managed work |
| Link allocation/attributes | `linkAlloc`, `linkGetUrl`, `attributesWithLink`, `attributesGetLinkId` are deferred | OSC 8 link drawing; full link demo additionally needs rich text and interaction |
| Richer editor view/navigation | Visual-cursor and other editor-view operations remain deferred | Better editing demos and the foundation for a reusable textarea with correct wrapped cursor behavior |

These exports are present at our existing pin. Each addition still needs ownership/ABI review and focused behavior verification; no native-version upgrade is implied.

## Existing sandbox audit findings

1. **The showcase underrepresents the library we already have.** Only `RenderablesDemo.cs` builds a persistent tree. Z-index, visibility, multiple flex arrangements, individual border sides, title alignment/bottom titles, subclass rendering, tree insertion/reparenting and hooks lack dedicated examples despite existing APIs.
2. **The add-a-demo instructions are broken.** `Bbt.OpenTui.Sandbox/README.md:24-29` declares `MyDemo : IDemo` but uses `override` for interface members. Those modifiers do not compile. Root README, `Demo.cs` comments and CLI help still tell users to derive from a nonexistent `Demo` class. Existing implementations correctly use ordinary public interface members.
3. **`--check` is a smoke test, not a parity test.** `Program.cs:61-76` accepts any nonempty final frame. Chrome or a minimum-size notice can satisfy it, and it does not check expected colors, bounds, text, toggles, mouse behavior or terminal restoration. For future ports, script important states and add assertions where they verify meaningful behavior, especially layering, wrapping and clipping.
4. **Resize handling is uneven.** The host discovers resize only during render/size checks. Static demos block on `WaitForKey` after drawing, so do not redraw just because the window resized. `EditorDemo.cs:23-25` fixes viewport dimensions at startup and never updates them. Some demos calculate geometry from cached host dimensions before `Render` synchronizes them.
5. **Terminal capabilities are not negotiated.** `DemoHost.DrainInput` discards startup replies; `processCapabilityResponse` is unbound. Diagnostics reports the resulting unset values. Palette/theme/notification demonstrations need a real query/reply path.
6. **String fitting is not cell-aware.** `Ui.Fit` slices UTF-16 code units. It is not an implementation of upstream's grapheme/display-width-aware truncation and can split a surrogate pair or grapheme if used with arbitrary Unicode content.
7. **Editor behavior is a deliberately small subset.** Its headless script exercises insertion, one cursor move and undo/redo, while interactive input inserts `ConsoleKeyInfo.KeyChar` values. It does not demonstrate paste protocols, selection, multi-widget focus, advanced keybindings, or a visually positioned wrapped cursor.
8. **The menu is bespoke.** It has basic keyboard navigation and manual list scrolling. Upstream's catalog uses reusable input/select widgets with filtering, categories and shared event handling. Improving catalog filtering is feasible locally, but the reusable widget layer is the broader gap.

## Recommended sequence

1. **Showcase current capability:** add the five close ports, with deterministic headless transitions. Add the C# custom-renderable adaptation and upgrade opacity to a persistent-tree example. Correct the demo-authoring instructions alongside that work.
2. **Add a focused rendering stress example:** keyboard/scripted wide-grapheme overlays, combining Unicode, alpha, clipping and z-index in one scene.
3. **Take small binding wins if useful:** grayscale drawing, native truncation, terminal title; then styled chunks and richer editor view support.
4. **Build shared input/focus and reusable widgets:** input/textarea, select/tab select, mouse routing and scrollbox. This enables whole categories of examples rather than accumulating demo-local implementations.
5. **Build rich documents on that foundation:** text-node composition, links, highlighted code, gutters, tables, diff and markdown.
6. **Treat media, split-output hosting, SSH, GPU/physics and framework reconciliation as separate larger capabilities.** They have dependencies beyond the rendering primitives shown in our current sandbox.

## Reference entry points

- [Upstream main catalog](https://github.com/sst/opentui/blob/4954312d749f71e80664aa8b0e8a75384186eb99/packages/examples/src/index.ts)
- [Upstream React catalog](https://github.com/sst/opentui/blob/4954312d749f71e80664aa8b0e8a75384186eb99/packages/react/examples/index.tsx)
- [Upstream Solid catalog](https://github.com/sst/opentui/blob/4954312d749f71e80664aa8b0e8a75384186eb99/packages/solid/examples/components/ExampleSelector.tsx)
- [Upstream SSH examples](https://github.com/sst/opentui/tree/4954312d749f71e80664aa8b0e8a75384186eb99/packages/ssh/examples)
- [Managed renderable contracts and parity](../Bbt.OpenTui/Renderables/README.md)
- [Native export coverage](../native/api-coverage.md)
- [Sandbox host and authoring guide](../Bbt.OpenTui.Sandbox/README.md)
