using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Runtime;

/// <summary>All state belongs to the UI thread; timer callbacks only enqueue generation-checked work.</summary>
internal sealed class FrameScheduler : IDisposable
{
    private readonly RenderContext context;
    private readonly CliRenderer host;
    private readonly TimeProvider clock;
    private readonly TimeSpan interval;
    private readonly Action<Action> deliver;
    private readonly Action<FrameRenderedEventArgs> attempted, presented;
    private readonly Func<bool> stopping;
    private readonly Action applyPendingResize;
    private ITimer? timer;
    private long? lastAttempt, lastCallback;
    private long frameId;
    private int generation, interruption;
    private bool scheduled, rendering, publishing, paused, terminalPaused, started, disposed;
    private long repaintVersion, committedRepaint;
    private bool ready, initial = true, retrySkipped;
    private ulong? skippedAt;
    private bool splitControlBlocked;
    private (FrameRenderedEventArgs Attempt, FrameSubmission Submission, Exception? CallbackFailure)? awaiting;
    private readonly CliRendererOptions options;

    internal FrameScheduler(RenderContext context, CliRenderer host, CliRendererOptions options, Action<Action> deliver,
        Action<FrameRenderedEventArgs> attempted, Action<FrameRenderedEventArgs> presented, Func<bool> stopping, Action applyPendingResize)
    {
        this.context = context;
        this.host = host;
        clock = options.TimeProvider;
        interval = TimeSpan.FromSeconds(1d / options.TargetFps);
        this.deliver = deliver;
        this.options = options;
        this.attempted = attempted;
        this.presented = presented;
        this.stopping = stopping;
        this.applyPendingResize = applyPendingResize;
        context.Invalidated += UpdateSchedule;
    }

    private bool Live => started || context.HasLiveUpdatesFor(host);
    private bool Paused => paused || terminalPaused;
    internal bool HasUnpublishedFrame => awaiting is not null;
    internal SchedulerState State => new(frameId, context.IsDirty, Live, Paused, scheduled,
        awaiting is not null || skippedAt is not null || (ready && context.Session.RendererState.FramePending),
        ready && !Paused && (initial || retrySkipped || context.IsDirty || Live));

    internal void RenderInitial()
    {
        ready = true;
        if (!Paused && !stopping() && !host.TryStopOnTerminalCancellation() && !context.Session.RendererState.FramePending)
            RenderFrame();
        else UpdateSchedule();
    }

    // Output progress and its host notification are separate owner turns. Before using new
    // hits, publish a due frame. Before routing ANY input after known transport loss, run the
    // same progress path: preserve a delivered frame, then throw to abort the input batch.
    // Never wait for output or recursively publish a frame from one of its callbacks.
    internal bool CanDispatchInput(bool publishDuePresentation = false)
    {
        if (disposed || publishing || stopping() || host.TryStopOnTerminalCancellation()) return false;
        if (publishDuePresentation && awaiting is { } pending && pending.Submission.Presentation.IsCompletedSuccessfully &&
            pending.Submission.Presentation.Result is not null)
            OutputProgress();
        if (context.Session.OutputFailure is not null || !context.Session.AcceptsSceneOperations)
            OutputProgress();
        return !stopping();
    }

    internal void OutputProgress()
    {
        if (disposed || stopping()) return;
        Exception? callbackError = null;
        Exception? retirementError = null;
        if (awaiting is { } pending && pending.Submission.Presentation.IsCompleted)
        {
            // An earlier pump turn may have completed this fence before a later turn failed.
            // Preserve that ordering even when both progress notifications coalesce.
            // Keep the resize barrier up through the callbacks so every listener sees the
            // delivered viewport and its hits, even if one of them requests a resize.
            if (pending.Submission.Presentation.IsCompletedSuccessfully && pending.Submission.Presentation.Result is not null)
            {
                publishing = true;
                try { presented(new(pending.Attempt.FrameId, pending.Attempt.Elapsed, FrameStatus.Rendered)); }
                catch (Exception error) { callbackError = error; }
                finally { publishing = false; }
            }
            else if (pending.Submission.Presentation.IsFaulted)
                callbackError = pending.Submission.Presentation.Exception!.InnerException;
            retirementError = pending.CallbackFailure;
            awaiting = null;
        }
        if (context.Session.OutputFailure is { } failure && !ReferenceEquals(failure, callbackError))
            callbackError = Combine(callbackError, failure);
        if (retirementError is not null) callbackError = Combine(callbackError, retirementError);
        if (callbackError is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(callbackError).Throw();
        if (stopping() || host.TryStopOnTerminalCancellation()) return;
        ObjectDisposedException.ThrowIf(!context.Session.AcceptsSceneOperations || context.Session.State != SessionState.Open, context.Session);
        if (skippedAt is { } version && (version != context.Session.DeliveryVersion || (splitControlBlocked && context.Session.OutputIdle)))
        { skippedAt = null; splitControlBlocked = false; }
        applyPendingResize();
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

    internal void SetTerminalPaused(bool value)
    {
        interruption++;
        terminalPaused = value;
        lastCallback = null;
        UpdateSchedule();
    }

    internal void UpdateSchedule()
    {
        if (disposed || rendering || !ready || stopping() || host.TryStopOnTerminalCancellation()) return;
        bool live = Live;
        if (!live || Paused) lastCallback = null;
        if (Paused || awaiting is not null || skippedAt is not null || context.Session.RendererState.FramePending ||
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
        if (disposed || ticket != generation || stopping() || host.TryStopOnTerminalCancellation()) return;
        scheduled = false;
        timer?.Dispose();
        timer = null;
        if (lastAttempt is { } previous && clock.GetElapsedTime(previous, clock.GetTimestamp()) < interval)
        {
            UpdateSchedule();
            return;
        }
        if (!Paused && !stopping() && awaiting is null && skippedAt is null && !context.Session.RendererState.FramePending &&
            (initial || retrySkipped || context.IsDirty || Live)) RenderFrame();
        else UpdateSchedule();
    }

    private void RenderFrame()
    {
        // A control write can fail after this frame was scheduled, but before the host's
        // progress callback. Preserve the actual transport error and any delivered endpoint.
        if (context.Session.OutputFailure is not null || !context.Session.AcceptsSceneOperations)
        {
            OutputProgress();
            return;
        }
        rendering = true;
        int active = interruption;
        bool Interrupted() => interruption != active || Paused || stopping() || host.TryStopOnTerminalCancellation();
        try
        {
            // A queued tick can see a foreign presentation settle before its output pulse runs.
            applyPendingResize();
            if (Interrupted()) return;
            bool split = host.ScreenMode == ScreenMode.SplitFooter;
            if (split && !host.PrepareSplitFrame())
            {
                skippedAt = context.Session.DeliveryVersion;
                splitControlBlocked = true;
                return;
            }
            long now = clock.GetTimestamp();
            TimeSpan elapsed = lastCallback is { } previous ? clock.GetElapsedTime(previous, now) : TimeSpan.Zero;
            lastAttempt = lastCallback = now;
            long repaint = repaintVersion;
            bool force = repaint != committedRepaint;
            Exception? retirementError = null;
            void ReportCleanup(Exception error) => retirementError = Combine(retirementError, error);
            FrameSubmission? submission = context.RenderAttempt(null, force, useMouse: true, Interrupted,
                options.MaxLayoutRounds, options.MaxHostRequests, () => context.InvokeFrameCallbacks(host, elapsed, Interrupted),
                ReportCleanup, split ? frame => host.SubmitSplitFrame(frame, force, ReportCleanup) : null);
            if (submission is null)
            {
                // Pause can abandon a native request without any transport notification.
                // The ticket has now been cancelled; apply the queued size even if paused.
                // The host discards it if this interruption was a stop instead.
                applyPendingResize();
                return;
            }
            FrameRenderedEventArgs frame = new(++frameId, elapsed, submission.Status);
            switch (submission.Status)
            {
                case FrameStatus.Pending or FrameStatus.Rendered:
                    initial = retrySkipped = false;
                    committedRepaint = repaint;
                    awaiting = (frame, submission, retirementError);
                    retirementError = null; // Report at the endpoint, or at teardown if it never settles.
                    break;
                case FrameStatus.Skipped:
                    retrySkipped = true;
                    // A full ordinary queue can only improve after actual transport progress.
                    skippedAt = context.Session.DeliveryVersion;
                    break;
            }
            try { attempted(frame); }
            catch (Exception error) when (retirementError is not null) { throw new AggregateException(error, retirementError); }
            if (submission.Status == FrameStatus.Failed)
                throw Combine(retirementError, new InvalidOperationException("Native frame commit failed; no output was accepted."));
            if (retirementError is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(retirementError).Throw();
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
        Exception? failure = awaiting?.CallbackFailure;
        awaiting = null;
        CancelScheduled();
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static Exception Combine(Exception? first, Exception second) =>
        first is null || ReferenceEquals(first, second) ? second : new AggregateException(first, second);
}

/// <summary>UI-thread scheduler snapshot for diagnostics and the deterministic headless driver.
/// <paramref name="HasScheduledFrame"/> covers both a pending pacing timer and an already queued tick.</summary>
internal readonly record struct SchedulerState(long FrameId, bool IsDirty, bool IsLive, bool IsPaused,
    bool HasScheduledFrame, bool WaitingForOutput, bool HasFrameDemand)
{
    /// <summary>No frame attempt is scheduled or requested. Paused hosts are idle even when dirty or live.</summary>
    internal bool IsIdle => !WaitingForOutput && !HasScheduledFrame && !HasFrameDemand;
}
