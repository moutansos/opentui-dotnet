using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Runtime;

/// <summary>All state belongs to the UI thread; timer callbacks only enqueue generation-checked work.</summary>
internal sealed class FrameScheduler : IDisposable
{
    private readonly RenderContext context;
    private readonly TimeProvider clock;
    private readonly TimeSpan interval;
    private readonly Action<Action> deliver;
    private readonly Action<FrameRenderedEventArgs> attempted, presented;
    private readonly Func<bool> stopping;
    private ITimer? timer;
    private long? lastAttempt, lastCallback;
    private long frameId;
    private int generation, interruption;
    private bool scheduled, rendering, paused, started, disposed;
    private long repaintVersion, committedRepaint;
    private bool ready, initial = true, retrySkipped;
    private ulong? skippedAt;
    private (FrameRenderedEventArgs Attempt, FrameSubmission Submission)? awaiting;
    private readonly CliRendererOptions options;

    internal FrameScheduler(RenderContext context, CliRendererOptions options, Action<Action> deliver,
        Action<FrameRenderedEventArgs> attempted, Action<FrameRenderedEventArgs> presented, Func<bool> stopping)
    {
        this.context = context;
        clock = options.TimeProvider;
        interval = TimeSpan.FromSeconds(1d / options.TargetFps);
        this.deliver = deliver;
        this.options = options;
        this.attempted = attempted;
        this.presented = presented;
        this.stopping = stopping;
        context.Invalidated += UpdateSchedule;
    }

    private bool Live => started || context.HasLiveUpdates;
    internal SchedulerState State => new(frameId, context.IsDirty, Live, paused, scheduled,
        awaiting is not null || skippedAt is not null || (ready && context.Session.RendererState.FramePending));

    internal void RenderInitial()
    {
        ready = true;
        if (!paused && !stopping() && !context.Session.RendererState.FramePending)
            RenderFrame();
        else UpdateSchedule();
    }

    internal void OutputProgress()
    {
        if (disposed || stopping()) return;
        if (context.Session.OutputFailure is { } failure)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        ObjectDisposedException.ThrowIf(context.Session.IsDestroyed || context.Session.State != SessionState.Open, context.Session);
        if (awaiting is { } pending && pending.Submission.Presentation.IsCompleted)
        {
            awaiting = null;
            if (pending.Submission.Presentation.GetAwaiter().GetResult() is not null)
                presented(new(pending.Attempt.FrameId, pending.Attempt.Elapsed, FrameStatus.Rendered));
        }
        if (skippedAt is { } version && version != context.Session.DeliveryVersion) skippedAt = null;
        UpdateSchedule();
    }

    /// <summary>Marks the tree dirty and forces the next committed frame to repaint every cell.</summary>
    internal void RequestFullRepaint()
    {
        repaintVersion++;
        context.RequestRender();
    }

    internal void Start()
    {
        started = true;
        Resume();
    }

    internal void Pause()
    {
        interruption++;
        paused = true;
        // Pause/resume can happen inside an active frame, when UpdateSchedule is guarded.
        lastCallback = null;
        UpdateSchedule();
    }

    internal void Resume()
    {
        paused = false;
        UpdateSchedule();
    }

    internal void UpdateSchedule()
    {
        if (disposed || rendering || !ready || stopping()) return;
        bool live = Live;
        if (!live || paused) lastCallback = null;
        if (paused || awaiting is not null || skippedAt is not null || context.Session.RendererState.FramePending ||
            (!initial && !retrySkipped && !context.IsDirty && !live))
        {
            CancelScheduled();
            return;
        }
        if (scheduled) return;

        TimeSpan delay = lastAttempt is { } previous
            ? interval - clock.GetElapsedTime(previous, clock.GetTimestamp()) : TimeSpan.Zero;
        int ticket = ++generation;
        scheduled = true;
        if (delay <= TimeSpan.Zero) deliver(() => Tick(ticket));
        // System timers have millisecond granularity; round up rather than spin on an early sub-ms wakeup.
        else timer = clock.CreateTimer(_ => deliver(() => Tick(ticket)), null,
            TimeSpan.FromMilliseconds(Math.Ceiling(delay.TotalMilliseconds)), Timeout.InfiniteTimeSpan);
    }

    private void Tick(int ticket)
    {
        if (disposed || ticket != generation) return;
        scheduled = false;
        timer?.Dispose();
        timer = null;
        if (lastAttempt is { } previous && clock.GetElapsedTime(previous, clock.GetTimestamp()) < interval)
        {
            UpdateSchedule();
            return;
        }
        if (!paused && !stopping() && awaiting is null && skippedAt is null && !context.Session.RendererState.FramePending &&
            (initial || retrySkipped || context.IsDirty || Live)) RenderFrame();
        else UpdateSchedule();
    }

    private void RenderFrame()
    {
        rendering = true;
        long now = clock.GetTimestamp();
        TimeSpan elapsed = lastCallback is { } previous ? clock.GetElapsedTime(previous, now) : TimeSpan.Zero;
        lastAttempt = lastCallback = now;
        int active = interruption;
        bool Interrupted() => interruption != active || paused || stopping();
        try
        {
            long repaint = repaintVersion;
            FrameSubmission? submission = context.RenderAttempt(null, repaint != committedRepaint, useMouse: true, Interrupted,
                options.MaxLayoutRounds, options.MaxHostRequests, () => context.InvokeFrameCallbacks(elapsed, Interrupted));
            if (submission is null) return;
            FrameRenderedEventArgs frame = new(++frameId, elapsed, submission.Status);
            switch (submission.Status)
            {
                case FrameStatus.Pending or FrameStatus.Rendered:
                    initial = retrySkipped = false;
                    committedRepaint = repaint;
                    awaiting = (frame, submission);
                    break;
                case FrameStatus.Skipped:
                    retrySkipped = true;
                    // A full ordinary queue can only improve after actual transport progress.
                    skippedAt = context.Session.DeliveryVersion;
                    break;
            }
            attempted(frame);
            if (submission.Status == FrameStatus.Failed) throw new InvalidOperationException("Native frame commit failed; no output was accepted.");
            OutputProgress();
        }
        finally
        {
            rendering = false;
            UpdateSchedule();
        }
    }

    private void CancelScheduled()
    {
        ++generation;
        scheduled = false;
        timer?.Dispose();
        timer = null;
    }

    public void Dispose()
    {
        disposed = true;
        context.Invalidated -= UpdateSchedule;
        CancelScheduled();
    }
}

/// <summary>UI-thread scheduler snapshot for diagnostics and the deterministic headless driver.
/// <paramref name="HasScheduledFrame"/> covers both a pending pacing timer and an already queued tick.</summary>
internal readonly record struct SchedulerState(long FrameId, bool IsDirty, bool IsLive, bool IsPaused, bool HasScheduledFrame, bool WaitingForOutput)
{
    /// <summary>No frame attempt is scheduled or requested. Paused hosts are idle even when dirty or live.</summary>
    internal bool IsIdle => !WaitingForOutput && !HasScheduledFrame && (IsPaused || !(IsDirty || IsLive));
}
