# Sandbox

An interactive playground for the pinned native engine. Every demo draws through the same
public wrappers a consumer would use.

```sh
dotnet run --project Bbt.OpenTui.Sandbox                       # interactive menu
dotnet run --project Bbt.OpenTui.Sandbox -- --mosh             # emoji/border compatibility over mosh
dotnet run --project Bbt.OpenTui.Sandbox -- --list             # demo ids
dotnet run --project Bbt.OpenTui.Sandbox -- --demo native-flex-layout --frames 5
dotnet run --project Bbt.OpenTui.Sandbox -- --demo persistent-renderable-tree --frames 5
dotnet run --project Bbt.OpenTui.Sandbox -- --demo editable-wrapped-text --interactive
dotnet run --project Bbt.OpenTui.Sandbox -- --check            # render every demo headlessly
```

Menu keys: `↑`/`↓` or `j`/`k` move, `enter` runs, `1`-`9` jump straight to a demo, `q` quits.

`--mosh` also works with `--demo <id> --interactive`. It explicitly positions the
cursor after graphemes so emoji width differences do not shift subsequent text or
box borders. It applies only to terminal rendering; see the [profile details](../README.md#running-over-mosh).

## Add a demo

Create one file under `Demos/`. Discovery is automatic, so there is no list to update.

```csharp
namespace Bbt.OpenTui.Sandbox.Demos;

public sealed class MyDemo : Demo
{
    public override string Title => "My demo";
    public override string Description => "Shown under the menu list.";

    public override void Run(DemoHost host)
    {
        host.Render(buffer =>
        {
            Ui.Chrome(buffer, host, Title, "any key returns to the menu");
            buffer.DrawText("hello", 2, 3, Palette.Text);
        });
        Ui.WaitForExit(host);
    }
}
```

`DemoHost` gives you:

| Member | Purpose |
| --- | --- |
| `Render(draw)` | clears the next buffer, runs `draw`, commits one native frame |
| `Render(context)` | lays out and paints a persistent renderable tree, including terminal resize; the demo owns/disposes the context |
| `Capture()` | immutable `CellFrame` copy of the committed frame |
| `WaitForKey()` / `PollKey()` | blocking and non-blocking input; both return null headlessly |
| `NextFrame(delay)` | animation loop: runs until a key arrives, or a fixed budget headlessly |
| `RequireSize(w, h)` | draws a notice and returns false when the terminal is too small |
| `Width` / `Height` / `IsInteractive` / `Capabilities` | current frame size, mode and reported terminal capabilities |

For an animated demo, loop on `NextFrame`. It returns false when a key arrives (or when a
headless budget runs out), and `LastKey` says which key, so a demo can add its own controls
without blocking, as `BouncingBallDemo` does:

```csharp
while (true)
{
    Step();
    host.Render(Draw);
    if (host.NextFrame(TimeSpan.FromMilliseconds(45))) continue;
    if (host.LastKey is not { } key) return;   // headless budget spent
    if (key.KeyChar == 'g') gravity = !gravity;
    else return;                                // any other key goes back
}
```

Rules that keep a demo working in both modes:

- Never block on input directly; use `WaitForKey`/`NextFrame` so `--check` and `--demo` finish.
- Branch on `IsInteractive` when a demo is driven by typing, and script the same production
  calls headlessly, as `EditorDemo` does.
- Dispose native resources you create (`using`), including buffers, editors and layout trees.

`RenderablesDemo` constructs nested boxes and wrapped text once, updates properties in its
frame loop, and calls `host.Render(context)`. Its `using var context = new RenderContext()`
disposes the whole tree when the demo ends. See the [renderable API and parity guide](../Bbt.OpenTui/Renderables/README.md).

## Notes on the interactive path

- The sandbox supplies terminal dimensions from `Console`; the library never discovers them.
  Resizing the window is picked up on the next frame.
- Native terminal setup emits capability queries. Nothing consumes the replies yet, so
  `DemoHost.DrainInput` discards them once at startup instead of treating them as keystrokes.
  Reported capabilities therefore reflect native defaults or the selected compatibility profile,
  rather than negotiated terminal replies.
- Input uses `System.Console`; the pin has no managed input dispatch. The native side only
  writes ANSI, so the two do not fight over terminal modes.

## Verification

`--check` renders every demo headlessly and runs in `dotnet script build.csx -- --test`
and `--ci`, so a broken demo fails the build rather than the terminal. The interactive
menu itself — key handling, alternate screen, terminal restoration on exit — is verified
by running it. Check those by hand after changing `Menu`, `DemoHost`, or the terminal
lifecycle.
