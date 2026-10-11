using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui.Sandbox;

/// <summary>
/// One persistent-tree screen shown by <see cref="DemoHost.RunTree"/>. Build nodes with <see cref="Context"/> under
/// <see cref="Screen"/>; the screen and everything under it is disposed when the session ends. In the terminal, the
/// build callback and every event run on the host UI thread.
/// </summary>
public sealed class TreeSession
{
    private readonly TaskCompletionSource exited = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal TreeSession(RenderContext context, bool interactive)
    {
        Context = context;
        IsInteractive = interactive;
        Screen = new BoxRenderable(context, "screen")
        {
            BackgroundColor = Palette.Background,
            Layout = new() { Width = LayoutValue.Percent(100), Height = LayoutValue.Percent(100) }
        };
    }

    public RenderContext Context { get; }

    /// <summary>A full-size container attached to the root, filled with the sandbox background.</summary>
    public BoxRenderable Screen { get; }

    /// <summary>False for headless runs, which build and render once without input.</summary>
    public bool IsInteractive { get; }

    /// <summary>Host-level keys during this session, before the focused widget receives them. Ctrl+C never arrives here:
    /// it ends the sandbox session.</summary>
    public event EventHandler<KeyEventArgs>? KeyDown;

    internal bool HasExited => exited.Task.IsCompleted;
    internal Task Completion => exited.Task;

    /// <summary>Ends the screen and returns control to the caller of <see cref="DemoHost.RunTree"/>. Idempotent.</summary>
    public void Exit() => exited.TrySetResult();

    internal void Deliver(KeyEventArgs key) => KeyDown?.Invoke(this, key);
}
