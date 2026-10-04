using System.Text;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Runtime;

namespace Bbt.OpenTui.Tests.Harness;

/// <summary>Drives the production host, dispatcher, scheduler, input decoder, tree, Yoga and native memory renderer
/// with a manual clock. There are no wall-clock sleeps, terminal I/O or second runtime: raw bytes, resizes and EOF
/// enter through the host's input-source seam, exactly as a terminal reader delivers them.</summary>
internal sealed class HostedRuntimeDriver : IAsyncDisposable
{
    internal const int DefaultMaxPasses = 20;
    internal static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private readonly DriverInput source = new();
    private Task? run;
    private bool runObserved;

    internal ManualTimeProvider Clock { get; } = new();
    internal CliRenderer Host { get; }
    /// <summary>The host-created native backend once started. The host disposes it when the run ends.</summary>
    internal Renderer? Backend { get; private set; }
    /// <summary>Every commit attempt, appended on the UI thread. Read it through dispatch while running.</summary>
    internal List<FrameRenderedEventArgs> Frames { get; } = [];
    internal bool InputDisposed => source.Disposed;

    /// <param name="terminal">Runs native terminal setup against memory output, so startup queries and
    /// protocol negotiation follow the terminal path without touching a real terminal.</param>
    internal HostedRuntimeDriver(int width = 20, int height = 3, Func<Renderer, bool, FrameStatus>? commit = null,
        bool terminal = false, TerminalInputOptions? input = null)
    {
        input ??= new();
        Host = new(() => Backend = terminal ? Renderer.CreateMemoryTerminal(width, height, input.KittyKeyboard) : new(width, height),
            null, () => source, true, new() { TimeProvider = Clock, TargetFps = 10, Input = input }, commit);
        Host.FrameRendered += (_, frame) => Frames.Add(frame);
    }

    /// <summary>Starts the run and returns after startup, the initial Resized event and the initial frame.</summary>
    internal async Task StartAsync()
    {
        run = Host.RunAsync();
        await DispatchAsync(() => { });
    }

    /// <summary>Runs a callback on the UI thread after previously queued work. Its failure is reported here and the
    /// host keeps running. If the host stops instead, a run failure is rethrown rather than reported as cancellation.</summary>
    internal async Task DispatchAsync(Action action)
    {
        Task invocation;
        try { invocation = Host.InvokeAsync(action); }
        catch (InvalidOperationException) when (run is not null) { await JoinAsync(); throw; }
        try { await invocation.WaitAsync(Timeout); }
        catch (OperationCanceledException) when (invocation.IsCanceled && run is not null) { await JoinAsync(); throw; }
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
        EnsureRunning();
        source.Send(bytes);
        await BarrierAsync();
    }

    /// <summary>Delivers the UTF-8 encoding of <paramref name="text"/> as raw terminal bytes.</summary>
    internal Task InputAsync(string text) => InputAsync(Encoding.UTF8.GetBytes(text));

    /// <summary>Routes a copy of a normalized payload like decoded input, with the same failure boundary.</summary>
    internal async Task InputAsync(InputEventArgs input)
    {
        EnsureRunning();
        Host.Post(() => Host.InjectInput(input));
        await BarrierAsync();
    }

    /// <summary>Reports terminal dimensions through the input source, then drains the resize and Resized delivery.</summary>
    internal async Task ResizeAsync(int width, int height)
    {
        EnsureRunning();
        source.Resize(new(width, height));
        await BarrierAsync();
    }

    /// <summary>Ends input like terminal EOF: queued bytes are decoded, pending input resolves, and the host stops.
    /// Returns once the run has completed, rethrowing its failure.</summary>
    internal async Task EndInputAsync()
    {
        EnsureRunning();
        source.End();
        await JoinAsync();
    }

    /// <summary>Advances the manual clock on the UI thread, firing due timers, then drains the work they queued.</summary>
    internal async Task AdvanceAsync(TimeSpan? amount = null)
    {
        await DispatchAsync(() => Clock.Advance(amount ?? FrameInterval));
        await BarrierAsync();
    }

    /// <summary>A UI-thread snapshot of pending work, taken after previously queued work.</summary>
    internal Task<DriverState> StateAsync() => ReadAsync(() =>
    {
        (SchedulerState scheduler, int queued) = Host.PendingWork;
        return new DriverState(scheduler, queued, Clock.PendingTimers, Clock.UntilNextTimer);
    });

    /// <summary>Drains queued work and advances the manual clock to each next due timer until no dispatcher work,
    /// scheduled or requested frame, or timer remains. Returns the frame attempts made. A live loop, or work still
    /// pending after <paramref name="maxPasses"/> passes, throws <see cref="TimeoutException"/> with diagnostics.</summary>
    internal async Task<int> RunUntilIdleAsync(int maxPasses = DefaultMaxPasses)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxPasses);
        DriverState state = await StateAsync();
        long first = state.Scheduler.FrameId;
        for (int pass = 0; !state.IsIdle; pass++)
        {
            if (pass == maxPasses)
            {
                string frame = (await CaptureAsync()).ToPlainText(trimTrailingSpaces: true);
                throw new TimeoutException($"The host was not idle after {maxPasses} passes: {state}\nLast committed frame:\n{frame}");
            }
            // Queued work drains before the next snapshot; otherwise move time to the next due timer.
            if (state.QueuedWork == 0 && state.NextTimer is { } due) await AdvanceAsync(due);
            state = await StateAsync();
        }
        return checked((int)(state.Scheduler.FrameId - first));
    }

    /// <summary>Copies the last committed frame. It does not paint pending changes; see <see cref="RunUntilIdleAsync"/>.</summary>
    internal Task<FrameSnapshot> CaptureAsync() => ReadAsync(() => new FrameSnapshot(Host.CaptureFrame()));

    /// <summary>Stops the host and joins its run, rethrowing a run failure.</summary>
    internal Task StopAsync()
    {
        Host.Stop();
        return JoinAsync();
    }

    private async Task JoinAsync()
    {
        runObserved = true;
        await (run ?? throw new InvalidOperationException("The driver was not started.")).WaitAsync(Timeout);
    }

    // Waits for previously queued work. A normal stop drains it too; a failed run rethrows its failure.
    private async Task BarrierAsync()
    {
        try { await DispatchAsync(() => { }); }
        catch (Exception error) when (error is OperationCanceledException or InvalidOperationException && run is { IsCompletedSuccessfully: true }) { }
    }

    private void EnsureRunning()
    {
        if (run is null || run.IsCompleted) throw new InvalidOperationException("The driver's host is not running.");
    }

    /// <summary>Stops, joins and disposes the host and its owned context. A run failure that the test did not
    /// observe through dispatch, input, EOF or <see cref="StopAsync"/> is rethrown.</summary>
    public async ValueTask DisposeAsync()
    {
        Host.Stop();
        try { if (run is not null) await run.WaitAsync(Timeout); }
        catch when (runObserved && run!.IsFaulted) { }
        finally { await Host.DisposeAsync(); }
    }

    // The host's run-scoped input source: the seam the terminal reader uses.
    private sealed class DriverInput : IHostInput
    {
        private readonly TaskCompletionSource eof = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Action<ReadOnlyMemory<byte>>? input;
        private Action<TerminalSize>? resize;
        internal bool Disposed { get; private set; }

        public Task RunAsync(Action<ReadOnlyMemory<byte>> input, Action<TerminalSize> resize, CancellationToken cancellationToken)
        {
            this.input = input;
            this.resize = resize;
            return eof.Task.WaitAsync(cancellationToken);
        }

        internal void Send(ReadOnlyMemory<byte> bytes) => input!(bytes);
        internal void Resize(TerminalSize size) => resize!(size);
        internal void End() => eof.TrySetResult();
        public void Dispose() => Disposed = true;
    }
}

/// <summary>Pending host work observed on the UI thread. Idle means no queued dispatcher work, no scheduled or
/// requested frame (a paused host requests none) and no pending timer, including input and capability timeouts.</summary>
internal readonly record struct DriverState(SchedulerState Scheduler, int QueuedWork, int PendingTimers, TimeSpan? NextTimer)
{
    internal bool IsIdle => Scheduler.IsIdle && QueuedWork == 0 && PendingTimers == 0;
}
