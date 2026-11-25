using System.Text;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Runtime;

namespace Bbt.OpenTui.Tests.Harness;

/// <summary>Drives the production host, Context owner, scheduler, input decoder and native scene
/// with a manual clock. There are no wall-clock sleeps, terminal I/O or second runtime: raw bytes, resizes and EOF
/// enter through the host's input-source seam, exactly as a terminal reader delivers them. Call operations from the
/// test, not from UI callbacks, where they run inline and cannot wait for queued work.</summary>
internal sealed class HostedRuntimeDriver : IAsyncDisposable
{
    internal const int DefaultMaxPasses = 20;
    internal static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private readonly DriverInput source = new();
    private Task? run;
    private bool runObserved, disposed;

    internal ManualTimeProvider Clock { get; } = new();
    internal CliRenderer Host { get; }
    /// <summary>The host-created native backend once started. The host disposes it when the run ends.</summary>
    internal Renderer? Backend { get; private set; }
    /// <summary>Every presentation, appended on the owner. Read it through dispatch while running.</summary>
    internal List<FrameRenderedEventArgs> Frames { get; } = [];
    internal List<FrameRenderedEventArgs> Attempts { get; } = [];
    internal bool InputDisposed => source.Disposed;
    internal bool InputRaw => source.Raw;

    /// <param name="terminal">Runs native terminal setup against memory output, so startup queries and
    /// protocol negotiation follow the terminal path without touching a real terminal.</param>
    internal HostedRuntimeDriver(int width = 20, int height = 3, bool terminal = false, TerminalInputOptions? input = null,
        SessionOutput? output = null, SessionOptions? sessionOptions = null, CliRendererOptions? options = null, bool alternateScreen = true)
    {
        options = (options ?? new()) with { TimeProvider = Clock, TargetFps = 10, Input = input ?? options?.Input ?? new() };
        Host = terminal
            ? CliRenderer.CreateTerminal(output ?? SessionOutput.MemoryOutput(), () => source, alternateScreen, options,
                width: width, height: height, sessionOptions: sessionOptions)
            : new(new RenderContext(new NativeSession(width, height, output, sessionOptions, timeProvider: Clock)),
                null, true, options, () => source);
        Host.FrameRendered += (_, frame) => Frames.Add(frame);
        Host.FrameAttempted += (_, frame) => Attempts.Add(frame);
    }

    /// <summary>Starts and drains ready work, but does not wait for blocked frame delivery.</summary>
    internal async Task StartAsync()
    {
        _ = RunAsync();
        await DrainAsync();
    }

    /// <summary>Starts the run without waiting for startup, for tests that block it. Prefer <see cref="StartAsync"/>.</summary>
    internal Task RunAsync() => RunWithCancellationAsync(default);

    internal Task RunWithCancellationAsync(CancellationToken cancellationToken)
    {
        Backend = Host.Backend;
        return run = Host.RunAsync(cancellationToken);
    }

    /// <summary>Runs a callback on the UI thread after previously queued work, then drains the work it caused.
    /// A callback failure is reported here and the host keeps running.</summary>
    internal async Task DispatchAsync(Action action)
    {
        try { await InvokeAsync(action); }
        finally { await DrainAsync(); }
    }

    internal async Task<T> ReadAsync<T>(Func<T> read)
    {
        T value = default!;
        await DispatchAsync(() => value = read());
        return value;
    }

    /// <summary>Delivers raw terminal bytes through the input source, then drains the resulting work. Decoder and
    /// handler failures stop the run, as for a terminal, and are rethrown here.</summary>
    internal async Task InputAsync(ReadOnlyMemory<byte> bytes)
    {
        await EnsureRunningAsync();
        await source.Send(bytes).WaitAsync(Timeout);
        await DrainAsync();
    }

    /// <summary>Delivers the UTF-8 encoding of <paramref name="text"/> as raw terminal bytes.</summary>
    internal Task InputAsync(string text) => InputAsync(Encoding.UTF8.GetBytes(text));

    /// <summary>Routes a copy of a normalized payload like decoded input, with the same failure boundary.</summary>
    internal async Task InputAsync(InputEventArgs input)
    {
        await EnsureRunningAsync();
        Host.Post(() => Host.InjectInput(input));
        await DrainAsync();
    }

    /// <summary>Reports terminal dimensions through the input source, then drains the resize and Resized delivery.</summary>
    internal async Task ResizeAsync(int width, int height)
    {
        await EnsureRunningAsync();
        source.Resize(new(width, height));
        await DrainAsync();
    }

    /// <summary>Ends input like terminal EOF: queued bytes are decoded, pending input resolves, and the host stops.
    /// Returns once the run has completed, rethrowing its failure.</summary>
    internal async Task EndInputAsync()
    {
        await EnsureRunningAsync();
        source.End();
        await JoinAsync();
    }

    /// <summary>Advances the manual clock on the UI thread, firing due timers, then drains the work they queued.</summary>
    internal Task AdvanceAsync(TimeSpan? amount = null) => DispatchAsync(() => Clock.Advance(amount ?? FrameInterval));

    /// <summary>A UI-thread snapshot of pending work, taken once the dispatcher is quiescent.</summary>
    internal async Task<DriverState> StateAsync()
    {
        await DrainAsync();
        DriverState state = default;
        await InvokeAsync(() =>
        {
            (SchedulerState scheduler, int queued) = Host.PendingWork;
            state = new(scheduler, queued, Clock.PendingTimers, Clock.UntilNextTimer);
        });
        return state;
    }

    /// <summary>Advances the manual clock to each next due timer, draining the resulting work, until no dispatcher
    /// work, scheduled or requested frame, or timer remains. Returns the frame attempts made. A host that stops
    /// normally on the way is idle. A live loop, or work still pending after <paramref name="maxPasses"/> passes,
    /// throws <see cref="TimeoutException"/> with diagnostics.</summary>
    internal async Task<int> RunUntilIdleAsync(int maxPasses = DefaultMaxPasses)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxPasses);
        long? first = null;
        try
        {
            DriverState state = await StateAsync();
            first = state.Scheduler.FrameId;
            for (int pass = 0; !state.IsIdle; pass++)
            {
                if (pass == maxPasses)
                {
                    string frame = await ReadAsync(() => Host.Context.Session.RendererState.PresentedFrames == 0
                        ? "(none)" : Host.CaptureFrame().ToPlainText(trimTrailingSpaces: true));
                    throw new TimeoutException($"The host was not idle after {maxPasses} passes: {state}\nLast presented frame:\n{frame}");
                }
                if (state.NextTimer is { } due) await AdvanceAsync(due);
                state = await StateAsync();
            }
            return checked((int)(state.Scheduler.FrameId - first.Value));
        }
        // Attempts is complete once the run has ended. If no initial snapshot was
        // available, there is no dispatched work left for this call to advance.
        catch (Exception error) when (StoppedNormally(error)) { return first is { } id ? checked((int)(Attempts.Count - id)) : 0; }
    }

    /// <summary>Copies the last committed frame. It does not paint pending changes; see <see cref="RunUntilIdleAsync"/>.</summary>
    internal Task<FrameSnapshot> CaptureAsync() => ReadAsync(() => new FrameSnapshot(Host.CaptureFrame()));

    /// <summary>Stops the host and joins its run, rethrowing a run failure.</summary>
    internal Task StopAsync()
    {
        Host.Stop();
        return JoinAsync();
    }

    internal async Task JoinAsync()
    {
        Task activeRun = run ?? throw new InvalidOperationException("The driver was not started.");
        try { await AwaitShutdownAsync(activeRun); runObserved = true; }
        catch (Exception error) when (ReferenceEquals(error, activeRun.Exception?.InnerException))
        { runObserved = true; throw; }
    }

    internal Task SettleTerminalTransitionAsync(Task transition) => AwaitShutdownAsync(transition);

    internal async Task WaitForTimerDisposalsAsync()
    {
        // Framework timeout promises can wake their awaiters before disposing their timer.
        // Observe only disposal; never advance time to make a still-armed timer disappear.
        using CancellationTokenSource bound = new(Timeout);
        try
        {
            while (true)
            {
                Task changed = Clock.TimerChanged;
                if (Clock.PendingTimers == 0) return;
                await changed.WaitAsync(bound.Token);
            }
        }
        catch (OperationCanceledException) when (bound.IsCancellationRequested)
        {
            throw new TimeoutException($"Timers remained armed after shutdown: {Clock.DescribePendingTimers()}");
        }
    }

    private async Task AwaitShutdownAsync(Task completion)
    {
        using CancellationTokenSource bound = new(Timeout);
        try { await DriveCloseDeadlinesAsync(completion, bound.Token); }
        catch (OperationCanceledException error) when (error.CancellationToken == bound.Token)
        { throw new TimeoutException("Owner shutdown did not settle within the harness wait budget.", error); }
    }

    private async Task DriveCloseDeadlinesAsync(Task completion, CancellationToken cancellation)
    {
        NativeSession session = Host.Context.Session;
        int advances = 0;
        while (!completion.IsCompleted && !session.IsDestroyed)
        {
            // Acquire the signal before the FIFO snapshot so a newly armed timer can't be missed.
            Task changed = Clock.TimerChanged;
            bool advanced;
            try
            {
                advanced = await session.ResourceContext.Native.ControlAsync(_ => session.Control(state =>
                {
                    if (cancellation.IsCancellationRequested) return false; // An admitted turn can run after the test stops waiting.
                    if (state.LifecyclePumpDelay is not { } delay) return false;
                    if (++advances > DefaultMaxPasses) throw new TimeoutException("Native terminal work is still scheduling deadlines.");
                    Clock.Advance(delay);
                    return true;
                })).WaitAsync(cancellation);
            }
            catch (ObjectDisposedException) when (session.IsDestroyed) { break; }
            if (!advanced) await Task.WhenAny(changed, completion).WaitAsync(cancellation);
        }
        await completion.WaitAsync(cancellation);
    }

    // When the host stops instead of running the callback, rethrows a run failure rather than a cancellation.
    private async Task InvokeAsync(Action action)
    {
        Task invocation;
        try { invocation = Host.InvokeAsync(action); }
        catch (InvalidOperationException) when (run is not null) { await JoinAsync(); throw; }
        try { await invocation.WaitAsync(Timeout); }
        catch (OperationCanceledException) when (invocation.IsCanceled && run is not null) { await JoinAsync(); throw; }
    }

    // Waits until no dispatcher work is queued, including work queued by earlier work, such as an already due frame.
    // Only manual clock advances release timed work, so every operation ends at the same deterministic point.
    private async Task DrainAsync()
    {
        try
        {
            int queued = 1;
            for (int pass = 0; queued > 0; pass++)
            {
                if (pass == DefaultMaxPasses) throw new TimeoutException($"Dispatcher work was still queued after {DefaultMaxPasses} passes.");
                await InvokeAsync(() => queued = Host.PendingWork.QueuedWork);
            }
        }
        catch (Exception error) when (StoppedNormally(error)) { }
    }

    private bool StoppedNormally(Exception error) =>
        error is OperationCanceledException or InvalidOperationException && run is { IsCompletedSuccessfully: true };

    private Task EnsureRunningAsync() =>
        run is null ? throw new InvalidOperationException("The driver was not started.") : InvokeAsync(() => { });

    /// <summary>Stops, joins and disposes the host and its owned context; repeated calls do nothing. Rethrows a run
    /// failure that the test did not observe through an operation or <see cref="StopAsync"/>.</summary>
    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        Host.Stop();
        Exception? primary = null;
        try { if (run is not null) await AwaitShutdownAsync(run); }
        catch (Exception error)
        {
            if (ReferenceEquals(error, run?.Exception?.InnerException))
            {
                // Awaiting a run reports only its first failure; preserve any independent cleanup failures.
                if (run!.Exception!.InnerExceptions.Count > 1) primary = run.Exception;
                else if (!runObserved) primary = error;
            }
            else primary = error; // The harness wait itself failed. It is not an observed run failure.
        }
        try { await AwaitShutdownAsync(Host.DisposeAsync().AsTask()); }
        catch (Exception cleanup) when (primary is not null) { throw new AggregateException(primary, cleanup); }
        if (primary is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(primary).Throw();
    }

    // The host's run-scoped input source: the seam the terminal reader uses.
    private sealed class DriverInput : IHostInput
    {
        private readonly TaskCompletionSource eof = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Func<ReadOnlyMemory<byte>, Task>? input;
        private Action<TerminalSize>? resize;
        internal bool Disposed { get; private set; }
        internal bool Raw { get; private set; }

        public void EnterRawMode() => Raw = true;
        public void LeaveRawMode() => Raw = false;

        public Task RunAsync(Func<ReadOnlyMemory<byte>, Task> input, Action<TerminalSize> resize, CancellationToken cancellationToken)
        {
            this.input = input;
            this.resize = resize;
            return eof.Task.WaitAsync(cancellationToken);
        }

        internal Task Send(ReadOnlyMemory<byte> bytes) => input!(bytes);
        internal void Resize(TerminalSize size) => resize!(size);
        internal void End() => eof.TrySetResult();
        public void Dispose() { LeaveRawMode(); Disposed = true; }
    }
}

/// <summary>Pending host work observed on the UI thread. Idle means no queued dispatcher work, no scheduled or
/// requested frame (a paused host requests none) and no pending timer, including input and capability timeouts.</summary>
internal readonly record struct DriverState(SchedulerState Scheduler, int QueuedWork, int PendingTimers, TimeSpan? NextTimer)
{
    internal bool IsIdle => Scheduler.IsIdle && QueuedWork == 0 && PendingTimers == 0;
}
