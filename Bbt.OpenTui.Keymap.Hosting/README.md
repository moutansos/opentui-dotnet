# Bbt.OpenTui.Keymap.Hosting

Use this optional package to connect `Bbt.OpenTui.Keymap` to a running
`CliRenderer`. It brings the matching `Bbt.OpenTui` renderer and standalone
keymap packages. Runtime support follows `Bbt.OpenTui` (Linux x64/glibc for
0.2.0). The renderer and the standalone engine have no dependency on this
package.

Create `OpenTuiKeymap` on the renderer owner (for example in `InvokeAsync`).
Its `Keymap` has the default parser and enabled/metadata fields. Other addons
are opt-in. The following program uses `Bbt.OpenTui.Testing` 0.2.0 and sends
bytes through the same renderer and focused widget used in a terminal:

<!-- package-verifier-sample -->
```csharp
using Bbt.OpenTui.Keymap;
using Bbt.OpenTui.Keymap.Hosting;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Testing;

await using var test = await TestRenderer.CreateAsync();
OpenTuiKeymap shortcuts = null!;
TextareaRenderable editor = null!;
await test.DispatchAsync(() =>
{
    shortcuts = new(test.Renderer);
    shortcuts.Keymap.RegisterTimedLeader(new("f3"));
    editor = new(test.Renderer.Context) { Text = "abc" };
    test.Renderer.Root.Add(editor);
    editor.Focus();
    editor.GotoBufferEnd();
    shortcuts.RegisterTextarea(editor,
        [KeymapBinding<Renderable, OpenTuiKeymapEvent>.FromText("<leader>h", "input.buffer.home")]);
});

await test.Keyboard.PressKeyAsync("f3");
if (await test.ReadAsync(() => shortcuts.Keymap.GetGraphSnapshot().PendingSequence?.ToString()) != "f3")
    throw new Exception("Leader did not become pending");
await test.Keyboard.TypeTextAsync("hX");
await test.Keyboard.PressKeyAsync("end");
await test.Keyboard.PressKeyAsync("backspace");
if (await test.ReadAsync(() => editor.Text) != "Xab") throw new Exception("Editor bindings failed");
Console.WriteLine("OK");
```

## Renderer and editor behavior

- The adapter observes normalized presses, repeats and releases before host
  `KeyDown`/`KeyUp` and focused widget delivery. The keymap event wraps the same
  `KeyEventArgs` (`Original`), so cancellation affects the original route.
  Console-overlay focus keeps keyboard input in the console and clears any
  pending keymap sequence. Renderer raw handlers and `ExitOnCtrlC` retain their
  earlier positions in the input path. Release reports need Kitty event types
  or typed injection; legacy bytes do not report releases.
- Focus and parent traversal use the actual renderable tree. Retiring a target
  removes its layers, including detached and custom-recording retirements.
  Normal renderer shutdown disposes the keymap and its registrations on the
  owner. Dispose `OpenTuiKeymap` yourself when the shortcut lifetime is shorter
  than the renderer's. The facade uses the renderer clock unless you pass
  `KeymapOptions`; it posts timer and reactive work to the owner. For a bare
  engine, construct `Keymap<Renderable, OpenTuiKeymapEvent>` with an
  `OpenTuiKeymapHost` on the same owner and install the features you need.
- `baseLayoutFallback: true` adds the pinned Kitty base-layout rule: when the
  typed name is one non-ASCII scalar or the base character is a digit, try the
  base character after all direct matches. This covers Ctrl+ㅊ on the QWERTY C
  key and Ctrl+& on an AZERTY digit row. Dvorak's ASCII Ctrl+J stays Ctrl+J.
- `RegisterTextarea(editor)` registers an exact-focus layer using the editor's
  current effective map, including `KeyBindings` and `KeyAliasMap`. Overrides
  are tried first. Dispose the registration to restore the widget's mapped
  shortcuts; re-register to pick up a changed widget map. Unmatched text and
  paste still go to the widget. `Traits.Suspend` keeps its existing managed
  behavior for typing and keyboard actions. Other textareas and single-line
  `InputRenderable` widgets continue using their own maps.
- `RegisterEditBufferCommands()` adds global `input.*` commands that follow the
  live focused editor on programmatic dispatch, including `InputRenderable`
  and a plain `EditBufferRenderable`. Keyboard commands only edit the original
  event target while it is still eligible and focused. Submit is available only on textarea/input widgets;
  their normal validation still applies. `CreateTextareaBindings()` returns
  bindings without taking over a widget. `EditBufferCommandOptions` can replace
  command names and descriptions by `TextareaAction`, change the group or
  category, and add `fineGroup` metadata.

## Differences from OpenTUI 0.8.4

Compared to [`opentui.ts`], [`base-layout.ts`] and [`edit-buffer-bindings.ts`] at
`d4a2af24ba50636da5f222367f91746a1bf89644`:

- `OpenTuiKeymap` and `OpenTuiKeymapHost` are the typed facade and bare host. The
  engine does not expose a raw-input subscription; raw terminal hooks belong
  to `CliRenderer`. Base-layout fallback is configured when creating the host.
  Managed `Alt` (Alt/Option) and Kitty `Meta` are distinct; the adapter reports
  `Meta`, `Super`, and `Hyper` as unknown unless Kitty support is known.
- The helper manages an explicitly selected textarea rather than a global
  layer that suspends whichever textarea currently has focus. It uses a lease
  for mapped shortcuts rather than rewriting `Traits.Suspend`. Built-in and
  keymap shortcuts use the same managed editing actions and checked native
  document. Global editing command registrations are ordinary layers with
  ordinary precedence rather than first-registration-wins shared resources.
- Generated shortcuts follow .NET's widget defaults (including distinct
  Alt/Meta mappings and keypad aliases), not a second copy of the TypeScript
  table. They snapshot the source map at registration.

[`opentui.ts`]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/keymap/src/opentui.ts
[`base-layout.ts`]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/keymap/src/addons/opentui/base-layout.ts
[`edit-buffer-bindings.ts`]: https://github.com/anomalyco/opentui/blob/d4a2af24ba50636da5f222367f91746a1bf89644/packages/keymap/src/addons/opentui/edit-buffer-bindings.ts
