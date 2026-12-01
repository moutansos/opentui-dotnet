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
    private readonly RenderContext? headless;
    private readonly DemoPaintSurface paintSurface;
    private readonly CliRenderer? runtime;
    private readonly BlockingCollection<InputEventArgs> input = new();
    private readonly Task? run;
    private readonly Task? inputCompletion;
    private CellFrame? lastHeadlessFrame;
    private TaskCompletionSource? presented;
    private long drawingAttempt;
    private TreeSession? tree;
    private bool disposed;
    private int ended;
    private int frameIndex;
    private int framesRemaining;

    private DemoHost(bool interactive, int width, int height, int headlessFrames)
    {
        framesRemaining = headlessFrames;
        IsInteractive = interactive;
        Width = width;
        Height = height;
        if (interactive)
        {
            runtime = CliRenderer.CreateTerminal();
            paintSurface = new(runtime.Context, Palette.Background);
            runtime.Root.Add(paintSurface);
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
            runtime.FrameAttempted += (_, frame) =>
            {
                if (presented is not null && frame.Status is FrameStatus.Rendered or FrameStatus.Pending)
                    drawingAttempt = frame.FrameId;
            };
            runtime.FrameRendered += (_, frame) =>
            {
                // A persistent-tree screen keeps demand-driven frames; buffer demos present one frame per Render.
                if (frame.Status != FrameStatus.Rendered || tree is not null) return;
                // The initial blank frame (or a preceding tree) may still be in flight when the
                // drawing is installed. Only its own later attempt can complete the drawing.
                TaskCompletionSource? drawing = presented;
                if (drawing is not null && frame.FrameId != drawingAttempt) return;
                presented = null;
                runtime.Pause();
                drawing?.TrySetResult();
            };
            run = runtime.RunAsync();
            inputCompletion = CompleteInputAsync();
            try { Dispatch(() => { }); }
            catch { Dispose(); throw; }
        }
        else
        {
            headless = new(width, height);
            paintSurface = new(headless, Palette.Background);
            headless.Root.Add(paintSurface);
        }
    }

    /// <summary>Renders to the real terminal using native output and alternate-screen setup.</summary>
    public static DemoHost CreateTerminal()
    {
        (int width, int height) = TerminalSize();
        return new(true, width, height, 0);
    }

    /// <summary>Renders to native memory output: no terminal setup, probing, or console writes.</summary>
    public static DemoHost CreateHeadless(int width, int height, int frames) =>
        new(false, width, height, Math.Max(frames, 1));

    /// <summary>The interactive host. Null for a headless session, which has no tree or pointer routing.</summary>
    public CliRenderer? Runtime => runtime;
    internal ResourceContext TextResourceOwner => runtime?.Context.ResourceContext ?? headless!.ResourceContext;

    public bool IsInteractive { get; }
    public bool SessionEnded => Volatile.Read(ref ended) != 0 || run?.IsCompleted == true;
    public int Width { get; private set; }
    public int Height { get; private set; }

    /// <summary>Key that ended the last <see cref="NextFrame"/> loop, when one did.</summary>
    public KeyEventArgs? LastKey { get; private set; }

    /// <summary>Draws into the demo's owned surface and waits for native presentation.</summary>
    public FrameStatus Render(Action<OptimizedBuffer> draw)
    {
        ArgumentNullException.ThrowIfNull(draw);

        // Both paths use the native scene and an owned child surface.
        if (runtime is not null)
        {
            TaskCompletionSource frame = new(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!Dispatch(() =>
            {
                paintSurface.SetDrawing(draw);
                presented = frame;
                drawingAttempt = 0;
                runtime.RequestRender();
                runtime.Resume();
            })) return FrameStatus.Skipped;
            Task.WhenAny(frame.Task, run!).GetAwaiter().GetResult();
            if (!frame.Task.IsCompletedSuccessfully) { run!.GetAwaiter().GetResult(); return FrameStatus.Skipped; }
            frameIndex++;
            return FrameStatus.Rendered;
        }
        paintSurface.SetDrawing(draw);
        return PresentHeadless(headless!);
    }

    /// <summary>Presents a caller-owned headless tree. For an interactive tree use RunTree.</summary>
    public FrameStatus Render(RenderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (runtime is not null) throw new InvalidOperationException("Interactive trees must use the host's Session via RunTree.");
        context.Session.ResizeRenderer(Width, Height);
        return PresentHeadless(context);
    }

    private FrameStatus PresentHeadless(RenderContext context)
    {
        FrameSubmission attempt = context.Render(Palette.Background);
        if (attempt.Presentation.GetAwaiter().GetResult() is { } frame) lastHeadlessFrame = frame;
        frameIndex++;
        return attempt.Status;
    }

    /// <summary>
    /// Shows a persistent tree until it calls <see cref="TreeSession.Exit"/> or the session ends, then disposes it.
    /// In the terminal the tree is built on the host's own context and UI thread, so the host routes keys, focus and
    /// paced frames to it. Headless runs build it on a private context and render one frame without input.
    /// The build callback and the tree's handlers run on the UI thread: never call <see cref="Render(Action{OptimizedBuffer})"/>,
    /// <see cref="WaitForKey"/> or <see cref="RunTree"/> from them, since those block on that same thread.
    /// </summary>
    public void RunTree(Action<TreeSession> build, Action<FrameDrawingSurface, TimeSpan>? postProcess = null)
    {
        ArgumentNullException.ThrowIfNull(build);
        if (runtime is null)
        {
            using RenderContext context = new(Width, Height);
            TreeSession headless = new(context, interactive: false);
            context.Root.Add(headless.Screen);
            build(headless);
            if (postProcess is null) Render(context);
            else
            {
                lastHeadlessFrame = PresentProcessedHeadlessFrame(context, postProcess).GetAwaiter().GetResult();
                frameIndex++;
            }
            return;
        }

        TreeSession? session = null;
        bool registered = false;
        try
        {
            if (!Dispatch(() =>
            {
                // Input queued for buffer demos is stale once a screen takes over; never hand it to a later demo.
                while (input.TryTake(out _)) { }
                session = new(runtime.Context, interactive: true);
                paintSurface.SetDrawing(null);
                tree = session;
                runtime.Root.Add(session.Screen);
                build(session);
                if (postProcess is not null)
                {
                    runtime.AddPostProcess(postProcess);
                    registered = true;
                }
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
                    if (registered) runtime.RemovePostProcess(postProcess!);
                    ending.Screen.Dispose();
                });
        }
        if (SessionEnded) run!.GetAwaiter().GetResult();
    }

    private static async Task<CellFrame> PresentProcessedHeadlessFrame(RenderContext context, Action<FrameDrawingSurface, TimeSpan> postProcess)
    {
        using Renderer backend = new(context.Session);
        await using CliRenderer memory = new(backend, context);
        memory.AddPostProcess(postProcess);
        memory.PostProcessFailed += (_, error) => throw new InvalidOperationException("The demo effect failed.", error);
        memory.FrameRendered += (_, _) => memory.Stop();
        await memory.RunAsync().ConfigureAwait(false);
        return backend.CaptureFrame();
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
        if (runtime is null) return lastHeadlessFrame ?? throw new InvalidOperationException("No frame was presented.");
        CellFrame? frame = null;
        if (!Dispatch(() => frame = runtime.CaptureFrame())) throw new DemoSessionEndedException();
        return frame!;
    }

    public TerminalCapabilities Capabilities
    {
        get
        {
            if (runtime is null) return headless!.Session.Capabilities;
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
        finally { headless?.Dispose(); input.Dispose(); }
    }
}

// Read operations cannot invent a frame/capability result after shutdown. Unwind the
// active demo through a dedicated signal, caught only by the sandbox session runners.
internal sealed class DemoSessionEndedException : Exception;
