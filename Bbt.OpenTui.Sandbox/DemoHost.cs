using System.Collections.Concurrent;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Sandbox;

/// <summary>
/// Owns the renderer for a sandbox session and gives demos one API that works both in the
/// terminal and headlessly. Drawing always goes through the production wrappers.
/// </summary>
public sealed class DemoHost : IDisposable
{
    private readonly Renderer? renderer;
    private readonly CliRenderer? runtime;
    private readonly BlockingCollection<InputEventArgs> input = new();
    private readonly Task? run;
    private readonly Task? inputCompletion;
    private Action<OptimizedBuffer>? drawFrame;
    private TaskCompletionSource? presented;
    private TreeSession? tree;
    private bool disposed;
    private int ended;
    private int frameIndex;
    private int framesRemaining;

    private DemoHost(Renderer? renderer, bool interactive, int width, int height, int headlessFrames)
    {
        this.renderer = renderer;
        framesRemaining = headlessFrames;
        IsInteractive = interactive;
        Width = width;
        Height = height;
        renderer?.SetBackground(Palette.Background);
        if (interactive)
        {
            runtime = CliRenderer.CreateTerminal();
            runtime.KeyDown += (_, key) =>
            {
                if (key.Key == "c" && key.Modifiers.HasFlag(KeyModifiers.Control))
                {
                    Volatile.Write(ref ended, 1);
                    runtime.Stop();
                }
                else if (tree is { HasExited: false })
                {
                    tree.Deliver(key);
                    if (tree.HasExited) key.StopPropagation(); // The key that ended the screen is not also a widget action.
                }
                else
                {
                    input.Add(key);
                    // An exited screen stays attached until RunTree tears it down. Keys typed meanwhile
                    // belong to whatever runs next, not to that screen's focused widget.
                    if (tree is not null) key.StopPropagation();
                }
            };
            runtime.Paste += (_, paste) =>
            {
                if (tree is { HasExited: false }) return; // The focused widget of a live screen receives it.
                input.Add(paste);
                if (tree is not null) paste.StopPropagation();
            };
            runtime.Resized += (_, size) => { Width = size.Width; Height = size.Height; };
            // Legacy buffer demos await host commits; the host owns input, dispatch and terminal lifetime.
            // New persistent screens use the same host's public tree/events (see KeyboardScreenCheck).
            runtime.Root.BeforeRender += (_, buffer) =>
            {
                if (drawFrame is null) return; // A tree demo paints the renderables and requests its own frames.
                buffer.Clear(Palette.Background);
                drawFrame(buffer);
            };
            runtime.FrameRendered += (_, frame) =>
            {
                // A persistent-tree screen keeps demand-driven frames; buffer demos present one frame per Render.
                if (frame.Status != FrameStatus.Rendered || tree is not null) return;
                runtime.Pause();
                presented?.TrySetResult();
            };
            run = runtime.RunAsync();
            inputCompletion = CompleteInputAsync();
            try { Dispatch(() => { }); }
            catch { Dispose(); throw; }
        }
    }

    /// <summary>Renders to the real terminal using native output and alternate-screen setup.</summary>
    public static DemoHost CreateTerminal()
    {
        (int width, int height) = TerminalSize();
        return new(null, true, width, height, 0);
    }

    /// <summary>Renders to native memory output: no terminal setup, probing, or console writes.</summary>
    public static DemoHost CreateHeadless(int width, int height, int frames) =>
        new(new Renderer(width, height), false, width, height, Math.Max(frames, 1));

    /// <summary>The interactive host. Null for a headless session, which has no tree or pointer routing.</summary>
    public CliRenderer? Runtime => runtime;
    internal ResourceContext TextResourceOwner => runtime?.Context.ResourceContext ?? renderer!.ResourceContext;

    public bool IsInteractive { get; }
    public bool SessionEnded => Volatile.Read(ref ended) != 0 || run?.IsCompleted == true;
    public int Width { get; private set; }
    public int Height { get; private set; }

    /// <summary>Key that ended the last <see cref="NextFrame"/> loop, when one did.</summary>
    public KeyEventArgs? LastKey { get; private set; }

    /// <summary>Clears the next buffer, runs <paramref name="draw"/>, and commits one native frame.</summary>
    public FrameStatus Render(Action<OptimizedBuffer> draw)
    {
        ArgumentNullException.ThrowIfNull(draw);

        // Memory output remains explicit; interactive output uses the host's tree paint hook.
        if (runtime is not null)
        {
            TaskCompletionSource frame = new(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!Dispatch(() =>
            {
                drawFrame = draw;
                presented = frame;
                runtime.RequestRender();
                runtime.Resume();
            })) return FrameStatus.Skipped;
            Task.WhenAny(frame.Task, run!).GetAwaiter().GetResult();
            if (!frame.Task.IsCompletedSuccessfully) { run!.GetAwaiter().GetResult(); return FrameStatus.Skipped; }
            frameIndex++;
            return FrameStatus.Rendered;
        }
        using (OptimizedBuffer next = renderer!.NextBuffer)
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

        if (runtime is not null) return Render(context.Paint);

        FrameStatus status = context.Render(renderer!, Palette.Background);
        frameIndex++;

        return status;
    }

    /// <summary>
    /// Shows a persistent tree until it calls <see cref="TreeSession.Exit"/> or the session ends, then disposes it.
    /// In the terminal the tree is built on the host's own context and UI thread, so the host routes keys, focus and
    /// paced frames to it. Headless runs build it on a private context and render one frame without input.
    /// The build callback and the tree's handlers run on the UI thread: never call <see cref="Render(Action{OptimizedBuffer})"/>,
    /// <see cref="WaitForKey"/> or <see cref="RunTree"/> from them, since those block on that same thread.
    /// </summary>
    public void RunTree(Action<TreeSession> build)
    {
        ArgumentNullException.ThrowIfNull(build);
        if (runtime is null)
        {
            using RenderContext context = new();
            TreeSession headless = new(context, interactive: false);
            context.Root.Add(headless.Screen);
            build(headless);
            Render(context);
            return;
        }

        TreeSession? session = null;
        try
        {
            if (!Dispatch(() =>
            {
                // Input queued for buffer demos is stale once a screen takes over; never hand it to a later demo.
                while (input.TryTake(out _)) { }
                session = new(runtime.Context, interactive: true);
                drawFrame = null;
                tree = session;
                runtime.Root.Add(session.Screen);
                build(session);
                runtime.Resume();
            })) return;
            Task.WhenAny(session!.Completion, run!).GetAwaiter().GetResult();
        }
        finally
        {
            // Pausing keeps the emptied root from flashing before the next screen or buffer frame.
            if (session is { } ending)
                Dispatch(() =>
                {
                    tree = null;
                    runtime.Pause();
                    ending.Screen.Dispose();
                });
        }
        if (SessionEnded) run!.GetAwaiter().GetResult();
    }

    // All interactive operations share one shutdown boundary. A rejected/canceled enqueue
    // is normal only if the run itself completed normally; real run/callback failures survive.
    private bool Dispatch(Action action)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (SessionEnded) { run!.GetAwaiter().GetResult(); return false; }
        Task invocation;
        try { invocation = runtime!.InvokeAsync(action); }
        catch (InvalidOperationException)
        {
            run!.GetAwaiter().GetResult();
            return false;
        }
        try { invocation.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) when (invocation.IsCanceled)
        {
            run!.GetAwaiter().GetResult();
            return false;
        }
        return true;
    }

    /// <summary>Immutable copy of the last committed frame.</summary>
    public CellFrame Capture()
    {
        if (runtime is null) return renderer!.CaptureFrame();
        CellFrame? frame = null;
        if (!Dispatch(() => frame = runtime.CaptureFrame())) throw new DemoSessionEndedException();
        return frame!;
    }

    public TerminalCapabilities Capabilities
    {
        get
        {
            if (runtime is null) return renderer!.Capabilities;
            TerminalCapabilities? capabilities = null;
            if (!Dispatch(() => capabilities = runtime.Capabilities)) throw new DemoSessionEndedException();
            return capabilities!;
        }
    }

    /// <summary>Blocks for a key in the terminal; returns null headlessly so demos fall through.</summary>
    public KeyEventArgs? WaitForKey()
    {
        while (WaitForInput() is { } next)
            if (next is KeyEventArgs key) return LastKey = key;
        return null;
    }

    public InputEventArgs? WaitForInput()
    {
        if (!IsInteractive) return null;
        if (SessionEnded) { run!.GetAwaiter().GetResult(); return null; }
        try { return input.Take(); }
        catch (InvalidOperationException) { run!.GetAwaiter().GetResult(); return null; }
    }

    /// <summary>Returns a pending key without blocking, or null when nothing is buffered.</summary>
    public KeyEventArgs? PollKey()
    {
        if (!IsInteractive) return null;
        if (SessionEnded) { run!.GetAwaiter().GetResult(); LastKey = null; return null; }
        while (input.TryTake(out InputEventArgs? next))
            if (next is KeyEventArgs key) return LastKey = key;
        if (input.IsCompleted) LastKey = null;
        return null;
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

        return PollKey() is null && !SessionEnded && !input.IsCompleted;
    }

    /// <summary>Renders a notice and returns false when the terminal is too small for a demo.</summary>
    public bool RequireSize(int width, int height)
    {
        if (Width >= width && Height >= height) return true;

        Render(buffer =>
        {
            buffer.DrawText("Terminal too small", 0, 0, Palette.Warning, attributes: TextAttributes.Bold);
            buffer.DrawText($"needs {width}x{height}, have {Width}x{Height}", 0, Math.Min(1, Height - 1), Palette.Muted);
        });

        return false;
    }

    private async Task CompleteInputAsync()
    {
        try { await run!; }
        catch { /* The blocking consumer/disposal observes the run failure. */ }
        finally { input.CompleteAdding(); }
    }

    private static (int Width, int Height) TerminalSize()
    {
        // Initial fallback only; CliRenderer supplies live dimensions after terminal startup.
        try
        {
            return (Math.Clamp(Console.WindowWidth, 20, 400), Math.Clamp(Console.WindowHeight, 8, 200));
        }
        catch (IOException)
        {
            return (80, 24);
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try
        {
            if (runtime is not null)
            {
                runtime.Stop();
                runtime.DisposeAsync().AsTask().GetAwaiter().GetResult();
                inputCompletion!.GetAwaiter().GetResult();
                run!.GetAwaiter().GetResult();
            }
        }
        finally { renderer?.Dispose(); input.Dispose(); }
    }
}

// Read operations cannot invent a frame/capability result after shutdown. Unwind the
// active demo through a dedicated signal, caught only by the sandbox session runners.
internal sealed class DemoSessionEndedException : Exception;
