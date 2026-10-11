using System.Collections.Concurrent;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Runtime;

namespace Bbt.OpenTui;

/// <summary>Hosts one persistent tree on a serialized UI thread. A host can be run once.</summary>
public sealed class CliRenderer : IAsyncDisposable
{
    private readonly object gate = new();
    private readonly BlockingCollection<Work> queue = new();
    private readonly CancellationTokenSource stopping = new();
    private readonly Func<Renderer> createRenderer;
    private readonly Func<IHostInput>? createInput;
    private readonly bool ownsContext, ownsRenderer;
    private readonly CliRendererOptions options;
    private readonly Func<Renderer, bool, FrameStatus> commit;
    private readonly EventHandler<FocusChangedEventArgs> focusChanged;
    private FrameScheduler? scheduler;
    private HostInputDecoder? decoder;
    private ITimer? capabilityTimer;
    private TerminalCapabilities? capabilities;
    private KittyKeyboardFlags negotiatedKitty;
    private bool useMouse, mouseEnabled, restoreModesOnFocus;
    private bool? terminalFocused;
    private PointerRouter? pointers;
    private int receivedInput;
    private TaskCompletionSource? completion;
    private Task? disposal;
    private Renderer? renderer;
    private bool accepting, disposed;
    private int threadId;

    /// <summary>Creates an owned context and memory backend. No terminal operations are performed.</summary>
    public CliRenderer(int width, int height, CliRendererOptions? options = null)
        : this(() => new Renderer(width, height), null, null, true, options) { }

    /// <summary>Supplied resources are borrowed and must outlive the host, including asynchronous shutdown.</summary>
    public CliRenderer(Renderer renderer, RenderContext? context = null, CliRendererOptions? options = null)
        : this(Borrow(renderer), context, null, false, options) { }

    private static Func<Renderer> Borrow(Renderer renderer)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        return () => renderer;
    }

    internal CliRenderer(Func<Renderer> createRenderer, RenderContext? context,
        Func<IHostInput>? createInput, bool ownsRenderer, CliRendererOptions? options = null,
        Func<Renderer, bool, FrameStatus>? commit = null)
    {
        this.options = options ?? new();
        ArgumentNullException.ThrowIfNull(this.options.TimeProvider);
        ArgumentNullException.ThrowIfNull(this.options.Input);
        this.options.Input.Validate();
        ArgumentOutOfRangeException.ThrowIfLessThan(this.options.TargetFps, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(this.options.TargetFps, 1000);
        this.commit = commit ?? (static (backend, force) => backend.RenderOnce(force));
        this.createRenderer = createRenderer;
        this.createInput = createInput;
        this.ownsRenderer = ownsRenderer;
        useMouse = this.options.Input.UseMouse;
        ownsContext = context is null;
        Context = context ?? new RenderContext();
        focusChanged = (_, change) => FocusChanged?.Invoke(this, change);
        Context.WidgetFocusChanged += focusChanged;
    }

    /// <summary>Defers terminal setup until RunAsync. The native backend owns ANSI setup/restoration;
    /// the managed input source owns stdin raw mode. Supported on Linux x64.</summary>
    public static CliRenderer CreateTerminal(bool alternateScreen = true, CliRendererOptions? options = null) => new(() =>
    {
        TerminalSize size = TerminalInput.GetSize();
        return Renderer.CreateTerminal(size.Width, size.Height, alternateScreen, options?.Input.KittyKeyboard ?? new TerminalInputOptions().KittyKeyboard);
    }, null, () => new TerminalInput(options?.TimeProvider ?? TimeProvider.System), true, options);

    public RenderContext Context { get; }
    public Renderable Root => Context.Root;
    /// <summary>The context's single focused renderable, or null. Not terminal window focus.</summary>
    public Renderable? Focused => Context.Focused;
    public bool CheckAccess() => Environment.CurrentManagedThreadId == Volatile.Read(ref threadId);
    public void VerifyAccess()
    {
        if (!CheckAccess()) throw new InvalidOperationException("This operation requires the host UI thread.");
    }

    /// <summary>Delivered on the UI thread after the backend is resized, before the next paint.
    /// Includes initial dimensions. Handler failures stop the host and fault RunAsync.</summary>
    public event EventHandler<TerminalSize>? Resized;
    /// <summary>Delivered on the UI thread after each scheduled native commit attempt. Does not request continuous frames.</summary>
    public event EventHandler<FrameRenderedEventArgs>? FrameRendered;
    /// <summary>Normalized presses/repeats, on the UI thread. PreventDefault does not stop listeners.</summary>
    public event EventHandler<KeyEventArgs>? KeyDown;
    /// <summary>Normalized releases: kitty keyboard with EventTypes negotiated, or injected events. Legacy bytes cannot report releases.</summary>
    public event EventHandler<KeyEventArgs>? KeyUp;
    /// <summary>One logical bracketed paste, including complete Unicode text.</summary>
    public event EventHandler<PasteEventArgs>? Paste;
    /// <summary>Terminal mouse reports, on the UI thread, while <see cref="UseMouse"/> is true.</summary>
    public event EventHandler<MouseEventArgs>? Mouse;
    /// <summary>Terminal window focus changes (DEC mode 1004), deduplicated. Not widget focus.</summary>
    public event EventHandler<TerminalFocusEventArgs>? TerminalFocusChanged;
    /// <summary>The tree's focused renderable changed. Raised after the previous node's blur and the new node's focus notification.</summary>
    public event EventHandler<FocusChangedEventArgs>? FocusChanged;
    /// <summary>Raised on the UI thread when a processed terminal reply changes the native capability snapshot.</summary>
    public event EventHandler<TerminalCapabilities>? CapabilitiesChanged;
    internal event Action<ReadOnlyMemory<byte>>? InputReceived;

    internal void InjectInput(ReadOnlyMemory<byte> bytes)
    {
        VerifyAccess();
        InputReceived?.Invoke(bytes);
        decoder!.Feed(bytes.Span);
    }

    internal void InjectInput(InputEventArgs input)
    {
        VerifyAccess();
        DispatchInput(input.Copy());
    }

    internal void CompleteInput() { VerifyAccess(); decoder!.Complete(); }

    /// <summary>Pending frame work and dispatcher items queued behind the current callback. UI thread only while running.</summary>
    internal (SchedulerState Scheduler, int QueuedWork) PendingWork
    {
        get
        {
            VerifyAccess();
            return (scheduler!.State, queue.Count);
        }
    }

    private void DispatchInput(InputEventArgs input)
    {
        if (stopping.IsCancellationRequested) return;
        switch (input)
        {
            case KeyEventArgs key: NotifyInput(key.Kind == KeyEventKind.Release ? KeyUp : KeyDown, key); break;
            case PasteEventArgs paste: NotifyInput(Paste, paste); break;
            case MouseEventArgs mouse: if (useMouse) RoutePointer(mouse); break;
            case TerminalFocusEventArgs focus: ChangeTerminalFocus(focus); break;
            case TerminalReplyEventArgs reply: ProcessReply(reply); break;
        }
    }

    private void ChangeTerminalFocus(TerminalFocusEventArgs focus)
    {
        // Some terminals drop DEC private modes while unfocused; re-send them when focus returns.
        if (!focus.IsFocused) restoreModesOnFocus = true;
        else if (restoreModesOnFocus)
        {
            restoreModesOnFocus = false;
            renderer?.RestoreTerminalModes();
        }
        if (terminalFocused == focus.IsFocused) return;
        terminalFocused = focus.IsFocused;
        NotifyInput(TerminalFocusChanged, focus);
    }

    private void ProcessReply(TerminalReplyEventArgs reply)
    {
        if (reply.Kind == TerminalReplyKind.Other || renderer is null) return;
        renderer.ProcessCapabilityResponse(reply.Bytes);
        TerminalCapabilities? previous = capabilities;
        RefreshProtocols();
        if (capabilities == previous) return;
        scheduler?.RequestFullRepaint(); // Detected output features (sync, explicit width…) change the encoding.
        CapabilitiesChanged?.Invoke(this, capabilities!);
    }

    private void RefreshProtocols()
    {
        capabilities = renderer!.Capabilities;
        // Native pushes kitty flags itself once support is detected; legacy terminals keep modifyOtherKeys.
        negotiatedKitty = capabilities.KittyKeyboard ? renderer.KittyKeyboardFlags : KittyKeyboardFlags.None;
        decoder!.Parser.KittyKeyboard = negotiatedKitty != KittyKeyboardFlags.None;
    }

    private void StartProtocols()
    {
        // A borrowed renderer keeps its own flags, and its startup queries were answered (or not) before this run.
        if (ownsRenderer) renderer!.KittyKeyboardFlags = options.Input.KittyKeyboard;
        RefreshProtocols();
        ApplyMouse();
        if (!ownsRenderer || !renderer!.TerminalSetup || options.Input.CapabilityTimeout <= TimeSpan.Zero) return;
        // Native setup sends one cursor query plus two explicit-width probes. The pin has no environment map,
        // so the OPENTUI_FORCE_EXPLICIT_WIDTH override that skips the probes cannot apply.
        decoder!.Parser.ExpectedCursorReports = 3;
        decoder.ReplyTimeout = ReplyTimeout;
        capabilityTimer = options.TimeProvider.CreateTimer(_ => Deliver(() =>
        {
            if (decoder is null) return;
            decoder.Parser.ExpectedCursorReports = 0;
            decoder.ReplyTimeout = TimeSpan.Zero;
        }), null, options.Input.CapabilityTimeout, Timeout.InfiniteTimeSpan);
    }

    internal static readonly TimeSpan ReplyTimeout = TimeSpan.FromMilliseconds(500);

    private void ApplyMouse()
    {
        if (renderer is null || useMouse == mouseEnabled) return;
        if (useMouse) renderer.EnableMouse(options.Input.MouseMovement);
        else
        {
            renderer.DisableMouse();
            decoder?.Parser.ResetMouse();
        }
        mouseEnabled = useMouse;
    }

    /// <summary>Requests mouse reporting. Initially <c>options.Input.UseMouse</c>. Set before RunAsync or on the UI thread.
    /// Disabling also clears the decoder's pressed-button state; reports already in flight are discarded.</summary>
    public bool UseMouse
    {
        get => Volatile.Read(ref useMouse);
        set
        {
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (completion is null) { useMouse = value; return; }
            }
            VerifyAccess();
            useMouse = value;
            ApplyMouse();
        }
    }

    /// <summary>The renderer's requested kitty flags once native reports support, otherwise None (legacy/modifyOtherKeys).
    /// Only available on the UI thread while running.</summary>
    public KittyKeyboardFlags NegotiatedKittyKeyboard { get { VerifyAccess(); return negotiatedKitty; } }

    /// <summary>Last reported terminal focus, or null before any focus report. Only available on the UI thread while running.</summary>
    public bool? TerminalFocused { get { VerifyAccess(); return terminalFocused; } }

    private void RoutePointer(MouseEventArgs mouse)
    {
        if (pointers is null || renderer is null) return;
        // Hits come from the grid committed with the previous frame, so a mutation in this handler
        // is visible to the next report rather than to the report that caused it.
        Context.BindHits(renderer);
        try { pointers.Dispatch(mouse, Mouse); }
        finally { Context.BindHits(null); }
    }

    private void NotifyInput<T>(EventHandler<T>? handlers, T input) where T : InputEventArgs
    {
        // Keyboard and paste freeze their target and its listener list at entry. A focus change
        // during delivery never receives this event, and PreventDefault does not skip listeners.
        Renderable? target = input is KeyEventArgs or PasteEventArgs ? EligibleFocus() : null;
        Delegate[]? widgetHandlers = target?.CaptureInputHandlers(input);
        input.Target = target;
        try
        {
            if (handlers is not null)
            {
                foreach (EventHandler<T> handler in handlers.GetInvocationList())
                {
                    handler(this, input);
                    if (input.PropagationStopped || stopping.IsCancellationRequested) return;
                }
            }
            if (target is not null && ReferenceEquals(Context.Focused, target) && target.IsFocusEligible)
                target.DeliverInput(input, widgetHandlers, () => stopping.IsCancellationRequested);
        }
        finally
        {
            input.CurrentTarget = null;
        }
    }

    private Renderable? EligibleFocus()
    {
        Renderable? target = Context.Focused;
        return target is not null && target.IsFocusEligible ? target : null;
    }

    /// <summary>Runs until Stop or cancellation. Cancellation is a normal stop. Startup, Post,
    /// input and rendering failures fault the returned task after shutdown has completed.</summary>
    public Task RunAsync(CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (completion is not null) throw new InvalidOperationException("A host can only run once.");
            Context.AcquireExecution(CheckAccess);
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            accepting = true;
            try
            {
                new Thread(() => Run(cancellationToken)) { IsBackground = true, Name = "OpenTUI UI" }.Start();
            }
            catch (Exception error)
            {
                accepting = false;
                Context.ReleaseExecution();
                completion.SetException(error);
            }
            return completion.Task;
        }
    }

    /// <summary>Queues a synchronous callback. An unhandled exception stops the host.</summary>
    public void Post(Action callback) => Enqueue(new(callback ?? throw new ArgumentNullException(nameof(callback)), null));

    /// <summary>Queues a synchronous callback and observes its failure without stopping the host.
    /// Perform asynchronous work outside the dispatcher, then dispatch the resulting tree mutation.</summary>
    public Task InvokeAsync(Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        if (CheckAccess())
        {
            try { callback(); return Task.CompletedTask; }
            catch (Exception error) { return Task.FromException(error); }
        }
        TaskCompletionSource result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(new(callback, result));
        return result.Task;
    }

    private void Enqueue(Work work)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!accepting) throw new InvalidOperationException("The host is not running.");
            queue.Add(work);
        }
    }

    private void Deliver(Action callback)
    {
        lock (gate)
            if (accepting && !stopping.IsCancellationRequested) queue.Add(new(callback, null));
    }

    /// <summary>Requests shutdown without disposing the context. Safe from any thread, including callbacks.</summary>
    public void Stop()
    {
        lock (gate)
        {
            if (completion is null || completion.Task.IsCompleted) return;
            accepting = false;
            stopping.Cancel();
        }
    }

    /// <summary>Starts continuous frames within the active run and resumes paused scheduling. Requires UI access.</summary>
    public void Start() { VerifyAccess(); scheduler!.Start(); }

    /// <summary>Suspends automatic frames and frame callbacks, retaining dirty state and live registrations. Dispatch and input continue.</summary>
    public void Pause() { VerifyAccess(); scheduler!.Pause(); }

    /// <summary>Resumes the previous demand-driven or explicitly started mode. Paused time is excluded from callback elapsed time.</summary>
    public void Resume() { VerifyAccess(); scheduler!.Resume(); }

    /// <summary>Requests continuous frames until the lease is disposed. Use before RunAsync or on the UI thread.</summary>
    public IDisposable RequestLive() => RegisterLive(null);

    /// <summary>Registers a synchronous pre-layout callback and requests live frames until its lease is disposed.
    /// The first callback after idle/resume receives zero elapsed time. Use before RunAsync or on the UI thread.</summary>
    public IDisposable AddFrameCallback(Action<TimeSpan> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        return RegisterLive(callback);
    }

    private IDisposable RegisterLive(Action<TimeSpan>? callback)
    {
        Context.CheckMutable();
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (completion is not null && !accepting) throw new InvalidOperationException("The host is stopping or stopped.");
            return Context.RegisterLive(null, callback, this);
        }
    }

    /// <summary>Marks the tree dirty on the UI thread, coalescing mutations into a paced frame.</summary>
    public void RequestRender() { VerifyAccess(); Context.RequestRender(); }

    public void Resize(int width, int height)
    {
        VerifyAccess();
        renderer!.Resize(width, height);
        Context.RequestRender();
        Resized?.Invoke(this, new(width, height));
    }

    /// <summary>Copies the last committed native frame. Call through InvokeAsync while running.</summary>
    public CellFrame CaptureFrame() { VerifyAccess(); return renderer!.CaptureFrame(); }

    /// <summary>Native backend capability snapshot. Requires UI access during a run.</summary>
    public TerminalCapabilities Capabilities { get { VerifyAccess(); return renderer!.Capabilities; } }

    private void Run(CancellationToken cancellationToken)
    {
        Volatile.Write(ref threadId, Environment.CurrentManagedThreadId);
        List<Exception> errors = [];
        IHostInput? input = null;
        Task? inputTask = null;
        using CancellationTokenRegistration registration = cancellationToken.Register(Stop);
        try
        {
            if (!stopping.IsCancellationRequested)
            {
                decoder = new(options.Input, options.TimeProvider, Deliver, DispatchInput, () => stopping.IsCancellationRequested);
                input = createInput?.Invoke();
                if (input is not null)
                    inputTask = ObserveInputAsync(input.RunAsync(
                        bytes =>
                        {
                            byte[] copy = bytes.ToArray();
                            if (copy.Length > 0) Interlocked.Increment(ref receivedInput);
                            Deliver(() => InjectInput(copy));
                        },
                        size => Deliver(() => Resize(size.Width, size.Height)), stopping.Token));

                stopping.Token.ThrowIfCancellationRequested();
                renderer = createRenderer();
                StartProtocols();
                pointers = new(Context, () => stopping.IsCancellationRequested);
                Context.PointerReleased += () => pointers.CaptureEnded();
                Context.HoverReleased += node => pointers.HoverEnded(node);
                scheduler = new(Context, options, Deliver,
                    force => Context.Render(renderer, null, force, commit),
                    frame =>
                    {
                        if (frame.Status == FrameStatus.Rendered) pointers.Recheck();
                        FrameRendered?.Invoke(this, frame);
                    }, () => stopping.IsCancellationRequested);
                using (OptimizedBuffer buffer = renderer.NextBuffer)
                    Resized?.Invoke(this, new(buffer.Width, buffer.Height));
                scheduler.RenderInitial();

                foreach (Work work in queue.GetConsumingEnumerable(stopping.Token))
                {
                    if (stopping.IsCancellationRequested)
                    {
                        work.Completion?.SetCanceled();
                        break;
                    }
                    try { work.Callback(); work.Completion?.SetResult(); }
                    catch (Exception error) when (work.Completion is not null) { work.Completion.SetException(error); }
                    if (stopping.IsCancellationRequested) break;
                    scheduler.UpdateSchedule();
                }
            }
        }
        catch (OperationCanceledException error) when (stopping.IsCancellationRequested && error.CancellationToken == stopping.Token) { }
        catch (Exception error) { errors.Add(error); }
        finally
        {
            Stop();
            capabilityTimer?.Dispose();
            capabilityTimer = null;
            decoder?.Dispose();
            decoder = null;
            scheduler?.Dispose();
            scheduler = null;
            Context.ReleaseLive(this);
            if (inputTask is not null)
            {
                try { inputTask.GetAwaiter().GetResult(); }
                catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
                catch (Exception error) { if (!errors.Contains(error)) errors.Add(error); }
            }
            // Keep the input source's terminal lease until native ANSI restoration finishes.
            // Otherwise a new host can set up the terminal before this renderer tears it down.
            // Owned native renderers reset every terminal mode on disposal; a borrowed one outlives this run.
            try { if (!ownsRenderer && mouseEnabled) renderer?.DisableMouse(); } catch (Exception error) { errors.Add(error); }
            try { if (ownsRenderer) renderer?.Dispose(); } catch (Exception error) { errors.Add(error); }
            try { input?.Dispose(); } catch (Exception error) { errors.Add(error); }
            renderer = null;
            while (queue.TryTake(out Work? pending)) pending.Completion?.SetCanceled();
            Context.ReleaseExecution();
            Volatile.Write(ref threadId, 0);
            if (errors.Count == 0) completion!.SetResult();
            else completion!.SetException(errors);
        }
    }

    private async Task ObserveInputAsync(Task inputTask)
    {
        try
        {
            await inputTask.ConfigureAwait(false);
            // Preserve already queued bytes and flush incomplete input on the UI thread before EOF stops.
            // Empty immediate EOF still avoids creating a terminal backend.
            if (Volatile.Read(ref receivedInput) == 0) Stop();
            else Deliver(() => { CompleteInput(); Stop(); });
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        catch (Exception error)
        {
            // Joining this task also joins failure notification; no detached continuation can
            // access the queue or cancellation source after disposal.
            Stop();
            if (error is OperationCanceledException)
                throw new IOException("The input source canceled unexpectedly.", error);
            throw;
        }
    }

    /// <summary>Stops and joins input/UI execution, then disposes owned resources. Call outside UI callbacks.
    /// RunAsync remains the observer of run failures; disposal is idempotent.</summary>
    public ValueTask DisposeAsync()
    {
        if (CheckAccess()) throw new InvalidOperationException("Call Stop in a UI callback and await disposal outside it.");
        lock (gate)
        {
            disposed = true;
            return new(disposal ??= DisposeCoreAsync());
        }
    }

    private async Task DisposeCoreAsync()
    {
        Stop();
        if (completion is not null)
        {
            try { await completion.Task.ConfigureAwait(false); } catch { /* Observed by RunAsync's caller. */ }
        }
        else Context.ReleaseLive(this);
        Context.WidgetFocusChanged -= focusChanged;
        if (ownsContext) Context.Dispose();
        queue.Dispose();
        stopping.Dispose();
    }

    private sealed record Work(Action Callback, TaskCompletionSource? Completion);
}

/// <summary>Terminal dimensions in cells.</summary>
public readonly record struct TerminalSize(int Width, int Height);
