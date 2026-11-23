using Bbt.OpenTui.Input;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Runtime;

namespace Bbt.OpenTui;

/// <summary>Hosts one persistent tree on a serialized UI thread. A host can be run once.</summary>
public sealed class CliRenderer : IAsyncDisposable
{
    private readonly object gate = new();
    private readonly CancellationTokenSource stopping = new();
    private readonly Func<IHostInput>? createInput;
    private readonly bool ownsContext, ownsRenderer;
    private readonly CliRendererOptions options;
    private readonly EventHandler<FocusChangedEventArgs> focusChanged;
    private readonly Action outputObserver;
    private readonly bool? setupAlternateScreen;
    private readonly bool terminalDimensions;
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
    private readonly Renderer renderer;
    private bool accepting, disposed;
    private bool acquired, finished, pulseQueued, initialStarted, terminalSetupRequested;
    private IHostInput? input;
    private TerminalSize? pendingResize;
    private Task? inputTask;
    private CancellationTokenRegistration cancellationRegistration;
    private NativeOwnerState Owner => Context.ResourceContext.Native.State;

    /// <summary>Creates an owned context and memory backend. No terminal operations are performed.</summary>
    public CliRenderer(int width, int height, CliRendererOptions? options = null)
        : this(CreateScene(width, height, options), null, true, options) { }

    /// <summary>Supplied resources are borrowed and must outlive the host, including asynchronous shutdown.</summary>
    public CliRenderer(Renderer renderer, RenderContext? context = null, CliRendererOptions? options = null)
        : this(context ?? throw new ArgumentNullException(nameof(context), "Supply the render context for the renderer's exact Session."), renderer, false, options) { }

    private static RenderContext CreateScene(int width, int height, CliRendererOptions? options, SessionOutput? output = null)
    {
        var settings = Validate(options);
        return new(new NativeSession(width, height, output, timeProvider: settings.TimeProvider));
    }

    private static CliRendererOptions Validate(CliRendererOptions? options)
    {
        options ??= new();
        ArgumentNullException.ThrowIfNull(options.TimeProvider);
        ArgumentNullException.ThrowIfNull(options.Input);
        options.Input.Validate();
        ArgumentOutOfRangeException.ThrowIfLessThan(options.TargetFps, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.TargetFps, 1000);
        ArgumentOutOfRangeException.ThrowIfZero(options.MaxLayoutRounds);
        ArgumentOutOfRangeException.ThrowIfZero(options.MaxHostRequests);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.MaxLayoutRounds, NativeSession.DefaultLayoutRounds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.MaxHostRequests, NativeSession.DefaultHostRequests);
        return options;
    }

    internal CliRenderer(RenderContext context, Renderer? renderer, bool ownsContext, CliRendererOptions? options,
        Func<IHostInput>? createInput = null, bool? setupAlternateScreen = null, bool terminalDimensions = false)
    {
        this.options = Validate(options);
        if (setupAlternateScreen is not null && !ownsContext)
            throw new ArgumentException("Terminal setup requires the host to own the scene's Session.", nameof(ownsContext));
        if (renderer is not null && !ReferenceEquals(context.Session, renderer.Session))
            throw new InvalidOperationException("Renderer and scene must share the same Session.");
        this.renderer = renderer ?? new(context.Session);
        ownsRenderer = renderer is null;
        this.createInput = createInput;
        this.setupAlternateScreen = setupAlternateScreen;
        this.terminalDimensions = terminalDimensions;
        useMouse = this.options.Input.UseMouse;
        this.ownsContext = ownsContext;
        Context = context;
        focusChanged = (_, change) =>
            Context.NotifyFocusSubscribers(this, FocusChanged, change, change.Current, () => stopping.IsCancellationRequested);
        outputObserver = QueueOutputPulse;
    }

    /// <summary>Defers terminal setup until RunAsync. The native backend owns ANSI setup/restoration;
    /// the managed input source owns stdin raw mode. Supported on Linux x64.</summary>
    public static CliRenderer CreateTerminal(bool alternateScreen = true, CliRendererOptions? options = null) =>
        new(CreateScene(1, 1, options, SessionOutput.StandardOutput()), null, true, options,
            () => new TerminalInput(options?.TimeProvider ?? TimeProvider.System), alternateScreen, terminalDimensions: true);

    public RenderContext Context { get; }
    internal Renderer Backend => renderer;
    public Renderable Root => Context.Root;
    /// <summary>The context's single focused renderable, or null. Not terminal window focus.</summary>
    public Renderable? Focused => Context.Focused;
    public bool CheckAccess() => Context.ResourceContext.CheckAccess();
    public void VerifyAccess()
    {
        if (!CheckAccess() || !acquired) throw new InvalidOperationException("This operation requires the owner during an active host run.");
        Owner.VerifyOperation(NativeOperation.Mutation);
    }

    /// <summary>Delivered on the UI thread after the backend is resized, before the next paint.
    /// Includes initial dimensions. Handler failures stop the host and fault RunAsync.</summary>
    public event EventHandler<TerminalSize>? Resized;
    /// <summary>Delivered on the Context owner at the frame's actual presentation endpoint.</summary>
    public event EventHandler<FrameRenderedEventArgs>? FrameRendered;
    /// <summary>Delivered on the Context owner after native commit, including Pending, Skipped and Failed.
    /// A preparation cancelled or failed before commit does not raise this event.</summary>
    public event EventHandler<FrameRenderedEventArgs>? FrameAttempted;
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
            return (scheduler!.State, Owner.PendingWorkCount);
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
        if (reply.Kind == TerminalReplyKind.Other) return;
        renderer.ProcessCapabilityResponse(reply.Bytes);
        TerminalCapabilities? previous = capabilities;
        RefreshProtocols();
        if (capabilities == previous) return;
        scheduler?.RequestFullRepaint(); // Detected output features (sync, explicit width…) change the encoding.
        CapabilitiesChanged?.Invoke(this, capabilities!);
    }

    private void RefreshProtocols()
    {
        capabilities = renderer.Capabilities;
        // Native pushes kitty flags itself once support is detected; legacy terminals keep modifyOtherKeys.
        negotiatedKitty = capabilities.KittyKeyboard ? (KittyKeyboardFlags)capabilities.KittyKeyboardFlags : KittyKeyboardFlags.None;
        decoder!.Parser.KittyKeyboard = negotiatedKitty != KittyKeyboardFlags.None;
    }

    private void StartProtocols()
    {
        // A borrowed renderer keeps its own flags, and its startup queries were answered (or not) before this run.
        RefreshProtocols();
        ApplyMouse();
        if (setupAlternateScreen is null || options.Input.CapabilityTimeout <= TimeSpan.Zero) return;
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
        if (!acquired || Context.Session.TerminalState != TerminalState.Active || useMouse == mouseEnabled) return;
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
            VerifyCallbackAdmission();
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
        if (pointers is null) return;
        scheduler!.PublishDuePresentation();
        if (stopping.IsCancellationRequested || !useMouse || !Context.Session.AcceptsSceneOperations) return;
        pointers.Dispatch(this, mouse, Mouse);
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
        VerifyCallbackAdmission();
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (completion is not null) throw new InvalidOperationException("A host can only run once.");
            if (!Context.Session.TryAcquireHost()) throw new InvalidOperationException("The Session already has an active host.");
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            accepting = true;
            PostInternal(() => Initialize(cancellationToken));
            return completion.Task;
        }
    }

    /// <summary>Queues a synchronous callback. An unhandled exception stops the host.</summary>
    public void Post(Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        VerifyCallbackAdmission();
        lock (gate) { VerifyAccepting(); PostInternal(callback); }
    }

    /// <summary>Queues a synchronous callback and observes its failure without stopping the host.
    /// Perform asynchronous work outside the dispatcher, then dispatch the resulting tree mutation.</summary>
    public Task InvokeAsync(Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        VerifyCallbackAdmission();
        bool inline = CheckAccess();
        lock (gate)
        {
            VerifyAccepting();
            if (!inline)
            {
                CancellationToken token = stopping.Token;
                TaskCompletionSource result = new(TaskCreationOptions.RunContinuationsAsynchronously);
                Task turn = Owner.InvokeAsync(NativeOperation.Mutation, _ =>
                {
                    if (token.IsCancellationRequested) result.TrySetCanceled(token);
                    else callback();
                    return 0;
                }, defer: true);
                // Native owner work faults on exceptions (including a user-thrown OCE).
                // A discarded host invocation, on the other hand, must be a cancelled task.
                _ = CompleteInvocationAsync(turn, result);
                return result.Task;
            }
        }
        return Context.ResourceContext.InvokeAsync(callback);
    }

    private static async Task CompleteInvocationAsync(Task turn, TaskCompletionSource result)
    {
        try
        {
            await turn.ConfigureAwait(false);
            result.TrySetResult();
        }
        catch (Exception error) { result.TrySetException(error); }
    }

    private void VerifyAccepting()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!accepting) throw new InvalidOperationException("The host is not running.");
    }

    private static void VerifyCallbackAdmission() => NativeOwnerState.Current?.VerifyOperation(NativeOperation.Mutation);

    private void Deliver(Action callback)
    {
        lock (gate)
            if (accepting) PostInternal(callback);
    }

    private void PostInternal(Action callback, bool cleanup = false)
    {
        try
        {
            // Always FIFO, even if called by an owner timer/output notification or another callback.
            _ = Owner.InvokeAsync(cleanup ? NativeOperation.Control : NativeOperation.Mutation, _ =>
            {
                try { if (cleanup || !stopping.IsCancellationRequested) callback(); }
                catch (Exception error) { Finish(error); }
                return 0;
            }, control: cleanup, defer: true);
        }
        catch (ObjectDisposedException error)
        {
            accepting = false;
            if (!cleanup) PostInternal(() => Finish(error), cleanup: true);
            else
            {
                // No owner remains. Do not run managed scene cleanup off-thread.
                Context.Session.ReleaseHost();
                completion!.TrySetException(error);
            }
        }
    }

    /// <summary>Requests shutdown without disposing the context. Safe from any thread, including callbacks.</summary>
    public void Stop()
    {
        VerifyCallbackAdmission();
        RequestStop();
    }

    private void RequestStop()
    {
        lock (gate)
        {
            if (!accepting) return;
            accepting = false;
        }
        Exception? failure = null;
        try { stopping.Cancel(); }
        catch (Exception error) { failure = error; }
        lock (gate) PostInternal(() => Finish(failure), cleanup: true);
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
        return Context.Mutate(() =>
        {
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (completion is not null && !accepting) throw new InvalidOperationException("The host is stopping or stopped.");
                return Context.RegisterLive(null, callback, host: this);
            }
        });
    }

    /// <summary>Marks the tree dirty on the UI thread, coalescing mutations into a paced frame.</summary>
    public void RequestRender()
    {
        if (!CheckAccess() || !acquired) throw new InvalidOperationException("This operation requires the owner during an active host run.");
        Context.RequestRender();
    }

    /// <summary>Requests a resize. During preparation or pending presentation, only the latest size
    /// is applied, after the active work and before the next frame.</summary>
    public void Resize(int width, int height)
    {
        VerifyAccess();
        OptimizedBuffer.Dimensions(width, height);
        pendingResize = new(width, height);
        ApplyPendingResize();
    }

    private void ApplyPendingResize()
    {
        if (pendingResize is not { } size || !initialStarted || stopping.IsCancellationRequested ||
            Context.Session.PreparingScene || scheduler!.HasUnpublishedFrame ||
            Context.Session.RendererState.FramePending) return;
        pendingResize = null;
        renderer.Resize(size.Width, size.Height);
        Context.RequestRender();
        Resized?.Invoke(this, size);
    }

    /// <summary>Returns the last delivered native frame. Call through InvokeAsync while running.</summary>
    public CellFrame CaptureFrame() { VerifyAccess(); return renderer.CaptureFrame(); }

    /// <summary>Native backend capability snapshot. Requires UI access during a run.</summary>
    public TerminalCapabilities Capabilities { get { VerifyAccess(); return renderer!.Capabilities; } }

    private void Initialize(CancellationToken cancellationToken)
    {
        cancellationRegistration = cancellationToken.UnsafeRegister(static self => ((CliRenderer)self!).RequestStop(), this);
        if (stopping.IsCancellationRequested) return;
        Context.Session.RequireNoRetainedDraft();
        acquired = true;
        Context.WidgetFocusChanged += focusChanged;
        decoder = new(options.Input, options.TimeProvider, Deliver, DispatchInput, () => stopping.IsCancellationRequested);
        pointers = new(Context, () => stopping.IsCancellationRequested);
        Context.HoverReleased += pointers.HoverEnded;
        scheduler = new(Context, this, options, Deliver, frame => FrameAttempted?.Invoke(this, frame), frame =>
        {
            if (!Context.Session.IsDestroyed && Context.Session.OutputFailure is null) pointers.Recheck();
            FrameRendered?.Invoke(this, frame);
        }, () => stopping.IsCancellationRequested, ApplyPendingResize);
        Context.Session.ObserveOutput(outputObserver);
        input = createInput?.Invoke();
        if (input is not null)
            inputTask = ObserveInputAsync(input.RunAsync(bytes =>
            {
                byte[] copy = bytes.ToArray();
                if (copy.Length > 0) Interlocked.Increment(ref receivedInput);
                Deliver(() => InjectInput(copy));
            }, size => Deliver(() => Resize(size.Width, size.Height)), stopping.Token));
        if (stopping.IsCancellationRequested) return;
        if (terminalDimensions)
        {
            TerminalSize size = TerminalInput.GetSize();
            if (Context.Session.RendererState.FramePending) pendingResize = size;
            else renderer.Resize(size.Width, size.Height);
        }
        if (setupAlternateScreen is { } alternate)
        {
            Context.Session.SetupTerminal(alternate ? TerminalOptions.AlternateScreen : TerminalOptions.None,
                (uint)options.Input.KittyKeyboard);
            terminalSetupRequested = true;
        }
        OnOutputProgress();
    }

    private void QueueOutputPulse()
    {
        if (pulseQueued || !acquired || stopping.IsCancellationRequested) return;
        pulseQueued = true;
        Deliver(() => { pulseQueued = false; OnOutputProgress(); });
    }

    private void OnOutputProgress()
    {
        if (initialStarted) { scheduler!.OutputProgress(); return; }
        scheduler!.OutputProgress(); // Expose native output errors during setup as well.
        if (Context.Session.TerminalState != TerminalState.Uninitialized && !Context.Session.TerminalReady.IsCompletedSuccessfully) return;
        initialStarted = true;
        StartProtocols();
        RendererState size = Context.Session.RendererState;
        if (pendingResize.HasValue && !size.FramePending) ApplyPendingResize();
        else Resized?.Invoke(this, new(size.Width, size.Height));
        scheduler.RenderInitial();
    }

    private void Finish(Exception? primary = null)
    {
        if (finished) return;
        finished = true;
        lock (gate) accepting = false;
        List<Exception> errors = primary is null ? [] : [primary];
        RenderContext.TryCleanup(stopping.Cancel, errors);
        cancellationRegistration.Unregister();
        RenderContext.TryCleanup(() => capabilityTimer?.Dispose(), errors);
        RenderContext.TryCleanup(() => decoder?.Dispose(), errors);
        RenderContext.TryCleanup(() => scheduler?.Dispose(), errors);
        pendingResize = null;
        if (acquired)
        {
            RenderContext.TryCleanup(() => Context.Session.ObserveOutput(null), errors);
            Context.WidgetFocusChanged -= focusChanged;
            if (pointers is not null) Context.HoverReleased -= pointers.HoverEnded;
            pointers = null;
            RenderContext.TryCleanup(() => Context.SetCaptured(null), errors);
            if (mouseEnabled && setupAlternateScreen is null)
                RenderContext.TryCleanup(renderer.DisableMouse, errors);
            acquired = false;
        }
        RenderContext.TryCleanup(() => Context.ReleaseLive(this), errors);
        if (ownsRenderer) RenderContext.TryCleanup(renderer.Dispose, errors); // This facade only borrows the Session.
        if (!terminalSetupRequested) Context.Session.ReleaseHost();
        _ = FinishTransportAsync(errors);
    }

    private async Task FinishTransportAsync(List<Exception> errors)
    {
        try { if (inputTask is not null) await inputTask.ConfigureAwait(false); }
        catch (Exception error) { if (!errors.Contains(error)) errors.Add(error); }
        // The legacy terminal adapter is disposal-only: no suspended native Session reuse (#93).
        if (ownsContext && terminalSetupRequested)
        {
            try { await Task.Run(Context.Dispose).ConfigureAwait(false); }
            catch (Exception error)
            {
                errors.Add(error);
                if (!Context.Session.IsDestroyed)
                {
                    // An expired graceful wait does not own the right to release the terminal.
                    // Cancel on the owner; wait for any accepted Stream I/O before giving up stdin.
                    try { await Context.Session.AbandonTransportAndWaitAsync().ConfigureAwait(false); }
                    catch (Exception cleanup) { errors.Add(cleanup); }
                }
            }
        }
        RenderContext.TryCleanup(ReleaseInputWhenSafe, errors);
        if (errors.Count == 0) completion!.TrySetResult();
        else completion!.TrySetException(errors);
    }

    private void ReleaseInputWhenSafe()
    {
        if (terminalSetupRequested && !Context.Session.IsDestroyed) return;
        try { Interlocked.Exchange(ref input, null)?.Dispose(); }
        finally { if (terminalSetupRequested) Context.Session.ReleaseHost(); }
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
        if (NativeOwnerState.Current is not null) throw new InvalidOperationException("Call Stop in a UI callback and await disposal outside it.");
        lock (gate)
        {
            disposed = true;
            return new(disposal ??= Task.Run(DisposeCoreAsync));
        }
    }

    private async Task DisposeCoreAsync()
    {
        Stop();
        if (completion is not null)
        {
            try { await completion.Task.ConfigureAwait(false); } catch { /* Observed by RunAsync's caller. */ }
        }
        else if (!Context.IsDisposed) Context.Mutate(() => Context.ReleaseLive(this));
        if (ownsContext)
        {
            try { Context.Dispose(); }
            finally { ReleaseInputWhenSafe(); }
        }
        stopping.Dispose();
    }
}

/// <summary>Terminal dimensions in cells.</summary>
public readonly record struct TerminalSize(int Width, int Height);
