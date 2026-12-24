using System.Text;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Runtime;

namespace Bbt.OpenTui.Testing;

/// <summary>Drives the production host, Context owner, scheduler, input decoder and native scene
/// with a manual clock by default. There are no wall-clock sleeps, terminal I/O or second runtime: raw bytes, resizes and EOF
/// enter through the host's input-source seam, exactly as a terminal reader delivers them. Call operations from the
/// test, not from UI callbacks, where they run inline and cannot wait for queued work.</summary>
internal sealed class HostedRuntimeDriver : IAsyncDisposable
{
    internal const int DefaultMaxPasses = 20;
    internal static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private readonly DriverInput source = new();
    private readonly ManualTimeProvider clock = new();
    private readonly bool recordHistory, trackVisualChanges, verifyTimerDisposal, realTime;
    private Task? run;
    private bool runObserved, disposed;
    private int attempts;
    private long presentations, lastChangedPresentation;

    /// <summary>The manual clock that drives the host. Real-time drivers reject it: advancing it would not drive frames.</summary>
    internal ManualTimeProvider Clock => realTime
        ? throw new InvalidOperationException("A real-time driver uses system pacing; its manual clock does not drive the host.")
        : clock;
    internal CliRenderer Host { get; }
    /// <summary>The canonical backend exposed to the test once started. The host disposes this facade at stop.</summary>
    internal Renderer? Backend { get; private set; }
    /// <summary>Every presentation, appended on the owner. Read it through dispatch while running.</summary>
    internal List<FrameRenderedEventArgs> Frames { get; } = [];
    internal List<FrameRenderedEventArgs> Attempts { get; } = [];
    internal bool InputDisposed => source.Disposed;
    internal bool InputRaw => source.Raw;
    // Optional input-source seam for tests of in-progress EOF/cancellation teardown. Set before RunAsync.
    internal Task? InputExitGate { set => source.ExitGate = value; }
    internal Action? InputCancellation { set => source.OnInputCancellation = value; }
    internal Action? DisconnectCancellation { set => source.OnDisconnectCancellation = value; }

    /// <param name="terminal">Runs native terminal setup against memory output, so startup queries and
    /// protocol negotiation follow the terminal path without touching a real terminal.</param>
    /// <param name="borrowedScene">Optional reusable memory scene; the new host supplies its own clock and input.</param>
    /// <param name="recordHistory">Append every presentation to <see cref="Frames"/> and every attempt to <see cref="Attempts"/>.</param>
    /// <param name="trackVisualChanges">Track presentations that update native cells, as <see cref="WaitForVisualIdleAsync"/> requires.</param>
    /// <param name="verifyTimerDisposal">Require every manual-clock timer to be disposed when the driver is disposed
    /// (real-time drivers have none). Disable only when the caller may own timers on <see cref="Clock"/>.</param>
    /// <param name="realTime">Use system pacing for native media with its own wall clock. Await events; manual-clock
    /// operations (<see cref="Clock"/>, <see cref="AdvanceAsync"/> and the idle and wait drivers) are rejected.</param>
    internal HostedRuntimeDriver(int width = 20, int height = 3, bool terminal = false, TerminalInputOptions? input = null,
        SessionOutput? output = null, SessionOptions? sessionOptions = null, CliRendererOptions? options = null, bool alternateScreen = true,
        SceneTestMode sceneMode = SceneTestMode.Verify, RenderContext? borrowedScene = null, int targetFps = 10,
        bool headlessKittyInput = false, bool recordHistory = true, bool trackVisualChanges = false,
        bool verifyTimerDisposal = true, bool realTime = false)
    {
        if (!Enum.IsDefined(sceneMode)) throw new ArgumentOutOfRangeException(nameof(sceneMode));
        if (borrowedScene is not null && (terminal || output is not null || sessionOptions is not null))
            throw new ArgumentException("Supply a borrowed memory scene or select Session creation options.", nameof(borrowedScene));
        if (headlessKittyInput && terminal) throw new ArgumentException("A terminal test negotiates Kitty input over the wire.", nameof(headlessKittyInput));
        TimeProvider timeProvider = realTime ? TimeProvider.System : clock;
        options = (options ?? new()) with { TimeProvider = timeProvider, TargetFps = targetFps, Input = input ?? options?.Input ?? new() };
        this.recordHistory = recordHistory;
        this.trackVisualChanges = trackVisualChanges;
        this.verifyTimerDisposal = verifyTimerDisposal;
        this.realTime = realTime;
        Host = borrowedScene is not null ? new(borrowedScene, null, false, options, () => source, headlessKittyInput: headlessKittyInput)
            : terminal
            ? CliRenderer.CreateTerminal(output ?? SessionOutput.MemoryOutput(), () => source, alternateScreen, options,
                width: width, height: height, sessionOptions: sessionOptions)
            : new(new RenderContext(new NativeSession(width, height, output, sessionOptions, timeProvider: timeProvider)),
                null, true, options, () => source, headlessKittyInput: headlessKittyInput);
        try { sceneMode.Apply(Host.Context.Session); }
        catch (Exception primary)
        {
            try { Host.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
            throw;
        }
        Host.FrameRendered += (_, frame) =>
        {
            presentations++;
            if (recordHistory) Frames.Add(frame);
            if (trackVisualChanges && (presentations == 1 || Host.GetNativeStats().CellsUpdated != 0)) lastChangedPresentation = presentations;
        };
        Host.FrameAttempted += (_, frame) =>
        {
            attempts++;
            if (recordHistory) Attempts.Add(frame);
        };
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
    internal Task AdvanceAsync(TimeSpan? amount = null)
    {
        ManualTimeProvider manual = Clock;
        return DispatchAsync(() => manual.Advance(amount ?? FrameInterval));
    }

    /// <summary>A FIFO snapshot after draining ready work; never joins teardown, advances time or waits for output.</summary>
    internal async Task<DriverState> StateAsync()
    {
        return (await DrainAsync(joinOnStop: false)).State;
    }

    /// <summary>Drives queued owner work and due timers, not transport or implicit paints. Reports a live loop,
    /// a blocked transport, or any other work that cannot reach quiescence in the given pass budget.</summary>
    internal async Task<int> RunUntilIdleAsync(int maxPasses = DefaultMaxPasses)
    {
        int first = 0;
        Observation settled = await DriveAsync(maxPasses, sample: observation => first = observation.Attempts);
        return settled.Attempts - first;
    }

    internal async Task<FrameSnapshot> RenderOnceAsync(int maxPasses)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxPasses);
        RequireManualClock();
        long first = 0;
        await InvokeAsync(() =>
        {
            first = presentations;
            Host.RequestRender();
        });
        Observation result = await DriveAsync(maxPasses, (observation, _) => Task.FromResult(observation.Presentations > first));
        if (result.Presentations <= first || result.Presented is null) throw NotIdle("(requested frame did not present)", result);
        return new(result.Presented);
    }

    internal Task WaitForVisualIdleAsync(int quietFrames, int maxPasses)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(quietFrames, 1);
        if (!trackVisualChanges) throw new InvalidOperationException("Visual idle requires a driver created with trackVisualChanges.");
        long first = 0;
        return DriveAsync(maxPasses, (observation, _) => Task.FromResult(
            observation.Presentations - Math.Max(first, observation.LastChangedPresentation) >= quietFrames),
            sample: observation => first = observation.Presentations);
    }

    internal async Task WaitForAsync(Func<bool> predicate, int maxPasses)
    {
        bool matched = false;
        Observation result = await DriveAsync(maxPasses, async (observation, token) =>
        {
            if (!observation.State.Ending)
                await InvokeAsync(() =>
                {
                    if (!token.IsCancellationRequested) matched = predicate();
                }).WaitAsync(token);
            return matched;
        });
        if (!matched) throw NotIdle("(became idle before the predicate matched)", result);
    }

    internal async Task<FrameSnapshot> WaitForFrameAsync(Func<FrameSnapshot, bool> predicate, int maxPasses)
    {
        FrameSnapshot? matched = null;
        CellFrame? previous = null;
        Observation result = await DriveAsync(maxPasses, (observation, _) =>
        {
            if (observation.Presented is { } cells && !ReferenceEquals(previous, cells))
            {
                previous = cells;
                FrameSnapshot frame = new(cells);
                if (predicate(frame)) matched = frame;
            }
            return Task.FromResult(matched is not null);
        });
        return matched ?? throw NotIdle("(became idle before the frame predicate matched)", result);
    }

    private async Task<Observation> DriveAsync(int maxPasses, Func<Observation, CancellationToken, Task<bool>>? stop = null,
        Action<Observation>? sample = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxPasses);
        RequireManualClock();
        Task activeRun = RequireRun();
        using CancellationTokenSource bound = new(Timeout);
        DriverState last = default;
        try
        {
            Observation observed = await ObserveAsync(activeRun, bound.Token);
            sample?.Invoke(observed);
            int advances = 0, readyPasses = 0, settlingPasses = 0;
            while (true)
            {
                last = observed.State;
                if (stop is not null && !last.Ending && last.QueuedWork == 0 && !last.OwnerMaintenance && !last.OutputFailed &&
                    await stop(observed, bound.Token)) return observed;
                if (last.IsIdle) return observed;
                if (last.QueuedWork != 0 || last.OwnerMaintenance)
                {
                    if (readyPasses++ == maxPasses) throw NotIdle($"after {maxPasses} passes (owner work still queued)", observed);
                    if (last.QueuedWork == 0) await observed.NextOwnerTurn.WaitAsync(bound.Token);
                }
                else if ((last.Ending ? last.PumpDeadline : last.NextTimer) is not null)
                {
                    if (advances == maxPasses) throw NotIdle($"after {maxPasses} passes", observed);
                    Observation step = await ObserveAsync(activeRun, bound.Token, advance: true);
                    if (step.Advanced) { advances++; readyPasses = 0; }
                    else if (readyPasses++ == maxPasses) throw NotIdle($"after {maxPasses} passes (work changed before advancing)", step);
                }
                else if (last.PendingOutput)
                    throw NotIdle(last.OutputFailed ? "(failed transport still owns an in-flight write)" :
                        "(blocked output; transport must make progress)", observed);
                else if (last.OutputFailed && activeRun.IsCompletedSuccessfully)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(observed.OutputFailure!).Throw();
                else if (last.OutputFailed || last.FinishingTransition || (last.Ending && (last.EndingRun || last.PendingTimers != 0)))
                {
                    if (settlingPasses++ == maxPasses) throw NotIdle($"after {maxPasses} passes (teardown still settling)", observed);
                    // Finishing an input lease/Context is asynchronous. Never advance a close
                    // timeout to make a blocked transport appear idle or released.
                    // Use the sampled state: completion between the FIFO sample and here is
                    // itself progress, including completion with an error. Only an already
                    // sampled stopped run should wait on timer disposal without the run task.
                    Task[] progress = last.Ending && !last.EndingRun
                        ? [observed.NextOwnerTurn, observed.TimerChanged]
                        : [observed.NextOwnerTurn, observed.TimerChanged, activeRun];
                    await Task.WhenAny(progress).WaitAsync(bound.Token);
                }
                else throw NotIdle("(no runnable work or deadline)", observed);
                observed = await ObserveAsync(activeRun, bound.Token);
            }
        }
        catch (OperationCanceledException error) when (error.CancellationToken == bound.Token)
        { throw new TimeoutException($"The host was not idle within the owner wait budget: {last}", error); }
    }

    /// <summary>One FIFO read of the owned last-presented copy. No paint, lease, pump, clock advance or shutdown join.</summary>
    internal async Task<FrameSnapshot> CaptureAsync()
    {
        FrameSnapshot? frame = null;
        await InvokeAsync(() => frame = new(Host.CaptureFrame()), joinOnRejection: false);
        return frame!;
    }

    /// <summary>Stops the host and joins its run, rethrowing a run failure.</summary>
    internal Task StopAsync()
    {
        Host.Stop();
        return JoinAsync();
    }

    internal async Task JoinAsync()
    {
        Task activeRun = RequireRun();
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
                Task changed = clock.TimerChanged;
                if (clock.PendingTimers == 0) return;
                await changed.WaitAsync(bound.Token);
            }
        }
        catch (OperationCanceledException) when (bound.IsCancellationRequested)
        {
            throw new TimeoutException($"Timers remained armed after shutdown: {clock.DescribePendingTimers()}");
        }
    }

    private async Task AwaitShutdownAsync(Task completion)
    {
        using CancellationTokenSource bound = new(Timeout);
        try
        {
            if (realTime) await completion.WaitAsync(bound.Token);
            else await DriveCloseDeadlinesAsync(completion, bound.Token);
        }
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
            Task changed = clock.TimerChanged;
            bool advanced;
            try
            {
                advanced = await session.ResourceContext.Native.ControlAsync(_ => session.Control(state =>
                {
                    if (cancellation.IsCancellationRequested) return false; // An admitted turn can run after the test stops waiting.
                    if (state.LifecyclePumpDelay is not { } delay) return false;
                    if (++advances > DefaultMaxPasses) throw new TimeoutException("Native terminal work is still scheduling deadlines.");
                    clock.Advance(delay);
                    return true;
                })).WaitAsync(cancellation);
            }
            catch (ObjectDisposedException) when (session.IsDestroyed) { break; }
            if (!advanced) await Task.WhenAny(changed, completion).WaitAsync(cancellation);
        }
        await completion.WaitAsync(cancellation);
    }

    // Commands can join a stop to report its failure. Passive capture only observes an already settled run.
    private async Task InvokeAsync(Action action, bool joinOnRejection = true)
    {
        Task? activeRun = run;
        Task invocation;
        try { invocation = Host.InvokeAsync(action); }
        catch (InvalidOperationException) when (activeRun is not null)
        {
            await ObserveRejectionAsync(activeRun);
            throw;
        }
        try { await invocation.WaitAsync(Timeout); }
        catch (OperationCanceledException) when (invocation.IsCanceled && activeRun is not null)
        {
            await ObserveRejectionAsync(activeRun);
            throw;
        }

        Task ObserveRejectionAsync(Task rejectedRun) => joinOnRejection ? JoinAsync() : RethrowCompletedRunFailureAsync(rejectedRun);
    }

    private readonly record struct Observation(DriverState State, int Attempts, CellFrame? Presented, Task NextOwnerTurn, Task TimerChanged,
        Exception? OutputFailure = null, bool Advanced = false, long Presentations = 0, long LastChangedPresentation = 0);

    private async Task RethrowCompletedRunFailureAsync(Task activeRun)
    {
        if (!activeRun.IsCompleted || activeRun.IsCompletedSuccessfully) return;
        if (activeRun.IsFaulted) runObserved = true;
        await activeRun; // Already settled: never drive a native deadline from an observation.
    }

    private async Task<Observation> ObserveAsync(Task activeRun, CancellationToken cancellation, bool advance = false)
    {
        await RethrowCompletedRunFailureAsync(activeRun);
        NativeSession session = Host.Context.Session;
        NativeContext owner = session.ResourceContext.Native;
        Task changed = clock.TimerChanged; // Subscribe before sampling; don't miss a concurrent teardown rearm.
        Observation observed;
        try
        {
            observed = await owner.ControlAsync(state =>
            {
                (SchedulerState scheduler, bool ending, bool deferred, bool transition) = Host.PendingWork;
                (bool pending, bool inFlight, TimeSpan? pump, SessionPumpStatus status, Exception? failure) = session.OutputWork;
                (int timers, TimeSpan? due) = clock.SampleTimers();
                (int queued, bool maintenance, Task nextTurn) = state.ObserveQueuedWork();
                TimeSpan? next = pump is { } deadline && (due is null || deadline < due) ? deadline : due;
                bool endingRun = ending && !activeRun.IsCompleted;
                DriverState snapshot = new(scheduler, queued, maintenance, timers, next, pending, inFlight, failure is not null, pump, status,
                    ending, endingRun, deferred, transition, Host.HasFutureAnimationWake);
                TimeSpan? delay = advance && !cancellation.IsCancellationRequested && queued == 0 && !maintenance
                    ? ending ? pump : next : null;
                if (delay is { } amount) clock.Advance(amount);
                return new Observation(snapshot, attempts, session.PresentedFrame, nextTurn, changed, failure, delay.HasValue,
                    presentations, lastChangedPresentation);
            }).WaitAsync(cancellation);
        }
        catch (ObjectDisposedException) when (owner.State.IsNativeDestroyed)
        {
            (int timers, TimeSpan? due) = clock.SampleTimers();
            DriverState retired = new(default, 0, false, timers, due, false, false, false, null,
                SessionPumpStatus.Closed, true, !activeRun.IsCompleted, false, false, false);
            observed = new(retired, attempts, null, changed, changed);
        }
        await RethrowCompletedRunFailureAsync(activeRun);
        return observed;
    }

    // Only drains ready work. The same observation tracks ordinary FIFO work as well as
    // owner maintenance, without racing a release or close by repeatedly enqueueing probes.
    private async Task<Observation> DrainAsync(bool joinOnStop = true)
    {
        Task activeRun = RequireRun();
        using CancellationTokenSource bound = new(Timeout);
        try
        {
            for (int pass = 0; ; pass++)
            {
                Observation observed = await ObserveAsync(activeRun, bound.Token);
                if (joinOnStop && observed.State.Ending)
                {
                    await JoinAsync();
                    return await ObserveAsync(activeRun, bound.Token);
                }
                if (observed.State.QueuedWork == 0 && !observed.State.OwnerMaintenance) return observed;
                if (pass == DefaultMaxPasses)
                    throw new TimeoutException($"Owner work was still queued after {DefaultMaxPasses} passes: {observed.State}");
                if (observed.State.QueuedWork == 0) await observed.NextOwnerTurn.WaitAsync(bound.Token);
            }
        }
        catch (OperationCanceledException error) when (error.CancellationToken == bound.Token)
        { throw new TimeoutException("Ready owner work did not settle within the harness wait budget.", error); }
    }

    private static TimeoutException NotIdle(string reason, Observation observed) => new(
        $"The host was not idle {reason}: {observed.State}\nLast presented frame:\n" +
        (observed.Presented?.ToPlainText(trimTrailingSpaces: true) ?? "(none)"));

    private Task RequireRun() => run ?? throw new InvalidOperationException("The driver was not started.");

    private void RequireManualClock()
    {
        if (realTime) throw new InvalidOperationException("A real-time driver cannot drive manual deadlines; await the host's events instead.");
    }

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
        try
        {
            await AwaitShutdownAsync(Host.DisposeAsync().AsTask());
            if (verifyTimerDisposal) await WaitForTimerDisposalsAsync();
        }
        catch (Exception cleanup) when (primary is not null) { throw new AggregateException(primary, cleanup); }
        if (primary is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(primary).Throw();
    }

    // The host's run-scoped input source: the seam the terminal reader uses.
    private sealed class DriverInput : IHostInput
    {
        private readonly TaskCompletionSource eof = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Func<ReadOnlyMemory<byte>, Task>? input;
        private Func<TerminalSize, Action?, Task>? resize;
        internal Task? ExitGate { get; set; }
        internal Action? OnInputCancellation { get; set; }
        internal Action? OnDisconnectCancellation { get; set; }
        internal bool Disposed { get; private set; }
        internal bool Raw { get; private set; }

        public void EnterRawMode() => Raw = true;
        public void LeaveRawMode() => Raw = false;

        public Task RunAsync(Func<ReadOnlyMemory<byte>, Task> input, Func<TerminalSize, Action?, Task> resize, CancellationToken cancellationToken)
        {
            this.input = input;
            this.resize = resize;
            Task reading = OnInputCancellation is { } onCancel ? WaitForSignalAsync(eof.Task, onCancel, cancellationToken) : eof.Task.WaitAsync(cancellationToken);
            return ExitGate is { } gate ? WaitForExitAsync(reading, gate) : reading;
        }

        public Task? WatchDisconnectAsync(CancellationToken cancellationToken) =>
            OnDisconnectCancellation is { } onCancel ? WaitForSignalAsync(null, onCancel, cancellationToken) : null;

        private static async Task WaitForSignalAsync(Task? signal, Action onCancel, CancellationToken cancellationToken)
        {
            TaskCompletionSource cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = cancellationToken.UnsafeRegister(_ =>
            {
                try { onCancel(); }
                finally { cancelled.TrySetCanceled(cancellationToken); }
            }, null);
            await (signal is null ? cancelled.Task : Task.WhenAny(signal, cancelled.Task).Unwrap()).ConfigureAwait(false);
        }

        private static async Task WaitForExitAsync(Task reading, Task gate)
        {
            try { await reading.ConfigureAwait(false); }
            finally { await gate.ConfigureAwait(false); }
        }

        internal Task Send(ReadOnlyMemory<byte> bytes) => input!(bytes);
        internal void Resize(TerminalSize size) => _ = resize!(size, null);
        internal void End() => eof.TrySetResult();
        public void Dispose() { LeaveRawMode(); Disposed = true; }
    }
}

/// <summary>Pending work sampled on the Context owner; capture of presented cells is independent of idle.</summary>
internal readonly record struct DriverState(SchedulerState Scheduler, int QueuedWork, bool OwnerMaintenance,
    int PendingTimers, TimeSpan? NextTimer, bool PendingOutput, bool InFlightOutput, bool OutputFailed, TimeSpan? PumpDeadline,
    SessionPumpStatus LastPump, bool Ending, bool EndingRun, bool DeferredHostWork, bool FinishingTransition, bool FutureAnimationWake)
{
    internal bool IsIdle => Scheduler.IsIdle && QueuedWork == 0 && !OwnerMaintenance &&
        PendingTimers <= (FutureAnimationWake ? 1 : 0) && !PendingOutput && !OutputFailed && PumpDeadline is null && !EndingRun && !DeferredHostWork;
}
