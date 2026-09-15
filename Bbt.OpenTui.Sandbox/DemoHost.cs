using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui.Sandbox;

/// <summary>
/// Owns the renderer for a sandbox session and gives demos one API that works both in the
/// terminal and headlessly. Drawing always goes through the production wrappers.
/// </summary>
public sealed class DemoHost : IDisposable
{
    private readonly Renderer renderer;
    private int frameIndex;
    private int framesRemaining;

    private DemoHost(Renderer renderer, bool interactive, int width, int height, int headlessFrames)
    {
        this.renderer = renderer;
        framesRemaining = headlessFrames;
        IsInteractive = interactive;
        Width = width;
        Height = height;
        renderer.SetBackground(Palette.Background);
    }

    /// <summary>Renders to the real terminal using native output and alternate-screen setup.</summary>
    public static DemoHost CreateTerminal(bool moshCompatibility = false)
    {
        var (width, height) = TerminalSize();
        var renderer = Renderer.CreateTerminal(width, height, alternateScreen: true, moshCompatibility: moshCompatibility);
        var host = new DemoHost(renderer, true, width, height, 0);
        host.DrainInput();
        return host;
    }

    /// <summary>Renders to native memory output: no terminal setup, probing, or console writes.</summary>
    public static DemoHost CreateHeadless(int width, int height, int frames) =>
        new(new Renderer(width, height), false, width, height, Math.Max(frames, 1));

    public bool IsInteractive { get; }
    public int Width { get; private set; }
    public int Height { get; private set; }

    /// <summary>Key that ended the last <see cref="NextFrame"/> loop, when one did.</summary>
    public ConsoleKeyInfo? LastKey { get; private set; }

    /// <summary>Clears the next buffer, runs <paramref name="draw"/>, and commits one native frame.</summary>
    public FrameStatus Render(Action<OptimizedBuffer> draw)
    {
        ArgumentNullException.ThrowIfNull(draw);
        SyncSize();
        using (var next = renderer.NextBuffer)
        {
            next.Clear(Palette.Background);
            draw(next);
        }
        frameIndex++;
        return renderer.RenderOnce();
    }

    /// <summary>Hosts a caller-owned persistent tree. Dispose its context when the demo ends.</summary>
    public FrameStatus Render(RenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        SyncSize();
        var status = context.Render(renderer, Palette.Background);
        frameIndex++;
        return status;
    }

    /// <summary>Immutable copy of the last committed frame.</summary>
    public CellFrame Capture() => renderer.CaptureFrame();

    public TerminalCapabilities Capabilities => renderer.Capabilities;

    /// <summary>Blocks for a key in the terminal; returns null headlessly so demos fall through.</summary>
    public ConsoleKeyInfo? WaitForKey()
    {
        if (!IsInteractive) return null;
        LastKey = Console.ReadKey(intercept: true);
        return LastKey;
    }

    /// <summary>Returns a pending key without blocking, or null when nothing is buffered.</summary>
    public ConsoleKeyInfo? PollKey()
    {
        if (!IsInteractive || !Console.KeyAvailable) return null;
        LastKey = Console.ReadKey(intercept: true);
        return LastKey;
    }

    /// <summary>
    /// Animation loop primitive: <c>while (host.NextFrame(delay)) host.Render(...)</c>.
    /// Interactive runs continue until a key arrives; headless runs use a fixed frame budget.
    /// </summary>
    public bool NextFrame(TimeSpan delay)
    {
        // Headless runs stop after a fixed budget so a demo loop can never hang a build.
        if (!IsInteractive) return framesRemaining-- > 0;
        if (frameIndex > 0) Thread.Sleep(delay);
        return PollKey() is null;
    }

    /// <summary>Renders a notice and returns false when the terminal is too small for a demo.</summary>
    public bool RequireSize(int width, int height)
    {
        SyncSize();
        if (Width >= width && Height >= height) return true;
        Render(buffer =>
        {
            buffer.DrawText("Terminal too small", 0, 0, Palette.Warning, attributes: TextAttributes.Bold);
            buffer.DrawText($"needs {width}x{height}, have {Width}x{Height}", 0, Math.Min(1, Height - 1), Palette.Muted);
        });
        return false;
    }

    /// <summary>
    /// Discards terminal replies to the native capability queries sent during setup, so they are
    /// not mistaken for keystrokes. Called once per terminal session; the pin has no managed
    /// input dispatch yet.
    /// </summary>
    public void DrainInput()
    {
        if (!IsInteractive) return;
        var deadline = DateTime.UtcNow.AddMilliseconds(180);
        while (DateTime.UtcNow < deadline)
        {
            while (Console.KeyAvailable) Console.ReadKey(intercept: true);
            Thread.Sleep(15);
        }
        LastKey = null;
    }

    private void SyncSize()
    {
        if (!IsInteractive) return;
        var (width, height) = TerminalSize();
        if (width == Width && height == Height) return;
        renderer.Resize(width, height);
        Width = width;
        Height = height;
    }

    private static (int Width, int Height) TerminalSize()
    {
        // The library never discovers ambient console dimensions; the host supplies them.
        try { return (Math.Clamp(Console.WindowWidth, 20, 400), Math.Clamp(Console.WindowHeight, 8, 200)); }
        catch (IOException) { return (80, 24); }
    }

    public void Dispose() => renderer.Dispose();
}
