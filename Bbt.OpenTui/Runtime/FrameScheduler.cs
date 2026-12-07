using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Runtime;

/// <summary>All state belongs to the UI thread; timer callbacks only enqueue generation-checked work.</summary>
internal sealed class FrameScheduler : IDisposable
{
    private readonly RenderContext context;
    private readonly CliRenderer host;
    private readonly TimeProvider clock;
    private readonly AnimationClock animation;
    private readonly TimeSpan interval;
    private readonly Action<Action> deliver;
    private readonly Action<FrameRenderedEventArgs> attempted, presented;
    private readonly Func<bool> stopping;
    private readonly Action applyPendingResize;
    private readonly FrameStatistics statistics;
    private ITimer? timer;
    private double? wakeAt;
    private TaskCompletionSource? idle;
    private long? lastAttempt, lastCallback;
    private TimeSpan? lastPostProcess;
    private ((long Revision, long Request) Paint, ulong Images)? failedPostProcess;
    private long frameId;
    private int generation, interruption;
    private bool scheduled, rendering, publishing, paused, terminalPaused, started, disposed, idleCheckQueued;
    private long repaintVersion, committedRepaint;
    private ulong committedImageDemand;
    private bool ready, initial = true, retrySkipped;
    private ulong? skippedAt;
    private bool splitControlBlocked;
    private VideoRenderable[]? videosToObserve;
    private int nextVideo;
    private IEnumerator<object?>? videoObservation;
    private bool videoObservationQueued;
    private (FrameRenderedEventArgs Attempt, FrameSubmission Submission, Exception? CallbackFailure, long Started, long StatsEpoch)? awaiting;
    private readonly CliRendererOptions options;

    internal FrameScheduler(RenderContext context, CliRenderer host, CliRendererOptions options, Action<Action> deliver,
        Action<FrameRenderedEventArgs> attempted, Action<FrameRenderedEventArgs> presented, Func<bool> stopping, Action applyPendingResize)
    {
        this.context = context;
        this.host = host;
        animation = host.AnimationClock;
        clock = options.TimeProvider;
        statistics = new(clock, options.MaxStatSamples, options.MemorySnapshotInterval);
        interval = TimeSpan.FromSeconds(1d / options.TargetFps);
        this.deliver = deliver;
        this.options = options;
        this.attempted = attempted;
        this.presented = presented;
        this.stopping = stopping;
        this.applyPendingResize = applyPendingResize;
        context.Invalidated += UpdateSchedule;
        context.AttachVideoClock(fps => animation.Register(fps, static (_, _, _, _) => { }));
    }

    private bool Live => started || context.HasLiveUpdatesFor(host);
    private bool Paused => paused || terminalPaused;
    private ((long Revision, long Request) Paint, ulong Images) DemandVersion => (context.PaintDemandVersion, context.Session.ImageDemandVersion);
    private bool FrameDemand => initial || retrySkipped || Live || animation.HasFrameDemand ||
        (failedPostProcess != DemandVersion && (repaintVersion != committedRepaint || context.IsDirty ||
            committedImageDemand != context.Session.ImageDemandVersion || context.Session.ImageUploadsPending != 0));
    private bool AnimationDue => animation.NextTickMilliseconds() <= animation.Now(clock.GetTimestamp()).TotalMilliseconds;
    internal bool IsReady => ready;
    internal bool HasUnpublishedFrame => awaiting is not null;
    internal bool HasDeferredVideoObservation => videosToObserve is not null && !Paused && context.CanObserveVideos;
    internal bool HasFutureAnimationWake => timer is not null && !scheduled && !AnimationDue;
    internal SchedulerState State => new(frameId, context.IsDirty, Live, Paused, scheduled || (wakeAt is not null && AnimationDue),
        awaiting is not null || skippedAt is not null || (ready && context.Session.RendererState.FramePending),
        ready && !Paused && (FrameDemand || AnimationDue), rendering, publishing, HasFutureAnimationWake, HasDeferredVideoObservation);

    internal RendererStats GetStats() => statistics.Snapshot(context.Session.GetStats());

    internal void ResetStats() => statistics.Reset();

    internal void UpdateNativeOverlay(bool includeMemory = true)
    {
        context.Session.UpdateOverlayStats(statistics.LastFrameTime, statistics.FramesPerSecond, statistics.LastCallbackTime);
        if (!includeMemory) return;
        ManagedMemorySnapshot? memory = statistics.Memory;
        context.Session.UpdateOverlayMemory((uint)Math.Min(memory?.HeapUsedBytes ?? 0, uint.MaxValue),
            (uint)Math.Min(memory?.HeapCommittedBytes ?? 0, uint.MaxValue));
    }

    private bool CanUpdateOverlay() => context.Session.AcceptsSceneOperations && context.Session.OutputFailure is null &&
        context.Session.DebugOverlay.Enabled && context.Session.State == SessionState.Open;

    internal Task WaitForIdle() => IsIdle ? Task.CompletedTask : (idle ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;

    private bool IsIdle => ready && !rendering && !publishing && State.IsIdle;

    internal void RenderInitial()
    {
        ready = true;
        if (!Paused) animation.Resume();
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
                try
                {
                    ManagedMemorySnapshot? memory = null;
                    if (pending.StatsEpoch == statistics.Epoch)
                        memory = statistics.Presented(pending.Started);
                    presented(new(pending.Attempt.FrameId, pending.Attempt.Elapsed, FrameStatus.Rendered));
                    if (!stopping() && pending.StatsEpoch == statistics.Epoch)
                    {
                        if (CanUpdateOverlay()) UpdateNativeOverlay(includeMemory: memory is not null);
                        if (memory is not null) host.PublishMemorySnapshot(memory);
                    }
                }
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

    /// <summary>Re-arms still-held work when a later control changes the conditions of a failed draft.</summary>
    internal void RetryFailedPostProcess()
    {
        if (failedPostProcess == DemandVersion) context.RequestRender();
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
        animation.Pause();
        // Pause/resume can happen inside an active frame, when UpdateSchedule is guarded.
        lastCallback = null;
        UpdateSchedule();
    }

    internal void Resume()
    {
        paused = false;
        if (ready && !Paused) animation.Resume();
        UpdateSchedule();
    }

    internal void SetTerminalPaused(bool value)
    {
        interruption++;
        terminalPaused = value;
        if (Paused) animation.Pause();
        else if (ready) animation.Resume();
        lastCallback = null;
        UpdateSchedule();
    }

    internal void UpdateSchedule()
    {
        if (disposed || rendering || !ready || stopping() || host.TryStopOnTerminalCancellation()) return;
        if (HasDeferredVideoObservation)
        {
            // A frame listener may interrupt after paint without leaving any demand to paint again.
            // Finish those observations in their own owner turn before trying another frame.
            CancelScheduled();
            if (!publishing && !videoObservationQueued)
            {
                videoObservationQueued = true;
                deliver(ResumeVideoObservation);
            }
            return;
        }
        bool live = Live;
        if (!live || Paused) lastCallback = null;
        if (Paused || awaiting is not null || skippedAt is not null || context.Session.RendererState.FramePending)
        {
            CancelScheduled();
            ResolveIdle();
            return;
        }

        long timestamp = clock.GetTimestamp();
        double now = animation.Now(timestamp).TotalMilliseconds;
        double animationDue = animation.NextTickMilliseconds();
        bool demand = FrameDemand;
        if (!demand && double.IsPositiveInfinity(animationDue))
        {
            CancelScheduled();
            ResolveIdle();
            return;
        }
        double pacing = lastAttempt is { } previous ? (interval - clock.GetElapsedTime(previous, timestamp)).TotalMilliseconds : 0;
        double delay = Math.Max(0, Math.Max(pacing, demand ? 0 : animationDue - now));
        double deadline = now + delay;
        // A future animation timer is an alarm, not yet scheduled frame work. An ordinary
        // invalidation can pull its deadline forward, and canceling demand may move it back.
        scheduled = demand || animationDue <= now;
        if (wakeAt is { } existing && (Math.Abs(existing - deadline) < 0.001 || (delay == 0 && existing <= now && timer is null)))
        {
            ResolveIdle();
            return;
        }
        timer?.Dispose();
        timer = null;
        int ticket = ++generation;
        wakeAt = deadline;
        try
        {
            if (delay == 0) deliver(() => Tick(ticket));
            // Round up to system timer granularity, and revisit very distant deadlines before the timer's range limit.
            else timer = clock.CreateTimer(_ => deliver(() => Tick(ticket)), null,
                TimeSpan.FromMilliseconds(Math.Min(Math.Ceiling(delay), uint.MaxValue - 1d)), Timeout.InfiniteTimeSpan);
        }
        catch { CancelScheduled(); throw; }
        ResolveIdle();
    }

    private void ResolveIdle()
    {
        if (idle is null || idleCheckQueued || !IsIdle) return;
        idleCheckQueued = true;
        // A compound owner operation can release the last lease and request another frame before returning.
        deliver(() =>
        {
            idleCheckQueued = false;
            if (disposed || !IsIdle) return;
            idle?.TrySetResult();
            idle = null;
        });
    }

    private void Tick(int ticket)
    {
        if (disposed || ticket != generation || stopping() || host.TryStopOnTerminalCancellation()) return;
        CancelScheduled();
        if (lastAttempt is { } previous && clock.GetElapsedTime(previous, clock.GetTimestamp()) < interval)
        {
            UpdateSchedule();
            return;
        }
        if (!Paused && !stopping() && awaiting is null && skippedAt is null && !context.Session.RendererState.FramePending &&
            (FrameDemand || AnimationDue)) RenderFrame();
        else UpdateSchedule();
    }

    private bool Interrupted(int active) => interruption != active || Paused || stopping() || host.TryStopOnTerminalCancellation();

    private void ObserveVideosAfterFrame(int active)
    {
        videosToObserve = context.SnapshotVideos();
        nextVideo = 0;
        ObservePendingVideos(active);
    }

    private void ObservePendingVideos(int active)
    {
        while (videosToObserve is { } videos && nextVideo < videos.Length && context.CanObserveVideos)
        {
            if (Interrupted(active)) return;
            videoObservation ??= videos[nextVideo].ObservePlayback();
            if (videoObservation?.MoveNext() == true) continue;
            videoObservation?.Dispose();
            videoObservation = null;
            nextVideo++;
        }
        ClearVideoObservation();
    }

    private void ClearVideoObservation()
    {
        videoObservation?.Dispose();
        videoObservation = null;
        videosToObserve = null;
    }

    private void ResumeVideoObservation()
    {
        try { if (!disposed) ObservePendingVideos(interruption); }
        finally { videoObservationQueued = false; }
        UpdateSchedule();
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
        Dictionary<Renderable, ulong>? animated = null;
        bool WasInterrupted() => Interrupted(active);
        void ObserveAnimationNodes()
        {
            if (animated is not null || animation.HasObservedNodes) animation.ObserveNodes(animated);
        }
        try
        {
            // A queued tick can see a foreign presentation settle before its output pulse runs.
            applyPendingResize();
            if (WasInterrupted()) return;
            bool split = host.ScreenMode == ScreenMode.SplitFooter;
            if (split && !host.PrepareSplitFrame())
            {
                skippedAt = context.Session.DeliveryVersion;
                splitControlBlocked = true;
                return;
            }
            long now = clock.GetTimestamp();
            long statsEpoch = statistics.Epoch;
            statistics.Attempted(now);
            TimeSpan elapsed = lastCallback is { } previous ? clock.GetElapsedTime(previous, now) : TimeSpan.Zero;
            lastAttempt = lastCallback = now;
            long repaint = repaintVersion;
            ulong imageDemand = context.Session.ImageDemandVersion;
            bool force = repaint != committedRepaint;
            TimeSpan animationTime = animation.Now(now);
            Exception? retirementError = null;
            void ReportCleanup(Exception error) => retirementError = Combine(retirementError, error);
            FrameSubmission? submission = context.RenderAttempt(null, force, useMouse: true, WasInterrupted,
                options.MaxLayoutRounds, options.MaxHostRequests, RunCallbacks,
                ReportCleanup, split ? frame => host.SubmitSplitFrame(frame, force, ReportCleanup) : null,
                node => (animated ??= new(ReferenceEqualityComparer.Instance))[node] = node.AnimationRateVersion,
                ApplyPostProcesses);
            if (submission is null)
            {
                // Pause can abandon a native request without any transport notification.
                // The ticket has now been cancelled; apply the queued size even if paused.
                // The host discards it if this interruption was a stop instead.
                applyPendingResize();
                ObserveVideosAfterFrame(active);
                return;
            }
            ObserveAnimationNodes();
            FrameRenderedEventArgs frame = new(++frameId, elapsed, submission.Status);
            switch (submission.Status)
            {
                case FrameStatus.Pending or FrameStatus.Rendered:
                    initial = retrySkipped = false;
                    failedPostProcess = null;
                    committedRepaint = repaint;
                    committedImageDemand = imageDemand;
                    awaiting = (frame, submission, retirementError, now, statsEpoch);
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
            ObserveVideosAfterFrame(active);

            void RunCallbacks()
            {
                long started = clock.GetTimestamp();
                context.InvokeFrameCallbacks(host, elapsed, WasInterrupted, () => animation.RunFrame(animationTime, WasInterrupted));
                if (statsEpoch == statistics.Epoch) statistics.LastCallbackTime = clock.GetElapsedTime(started);
            }

            void ApplyPostProcesses(FrameDraft draft)
            {
                if (host.HasPostProcesses)
                {
                    TimeSpan delta = lastPostProcess is { } previousPaint ? animationTime - previousPaint : TimeSpan.Zero;
                    lastPostProcess = animationTime;
                    host.InvokePostProcesses(draft, delta, WasInterrupted);
                }
                else lastPostProcess = null;
                if (!WasInterrupted()) host.ConsoleOverlay?.Paint(draft.Surface, host.Width, host.Height);
            }
        }
        catch (PostProcessCallbackException error)
        {
            // Keep the failed scene dirty, without retrying requests made by the rejected attempt itself.
            // Later invalidate/resize/removal signals and the failure handler can still re-arm work.
            initial = retrySkipped = false;
            failedPostProcess = DemandVersion;
            // Native completed preparation and painting. Enroll the same UPDATE observations as
            // a committed attempt, while still checking each node's current rate and visibility.
            ObserveAnimationNodes();
            host.ReportPostProcessFailure(error.InnerException!);
            applyPendingResize();
            ObserveVideosAfterFrame(active);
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
        wakeAt = null;
        timer?.Dispose();
        timer = null;
    }

    public void Dispose()
    {
        disposed = true;
        context.Invalidated -= UpdateSchedule;
        context.DetachVideoClock();
        ClearVideoObservation();
        Exception? failure = awaiting?.CallbackFailure;
        awaiting = null;
        CancelScheduled();
        idle?.TrySetResult(); // IdleAsync joins run teardown if this wait was interrupted by stop.
        idle = null;
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static Exception Combine(Exception? first, Exception second) =>
        first is null || ReferenceEquals(first, second) ? second : new AggregateException(first, second);
}

/// <summary>UI-thread scheduler snapshot for diagnostics and the deterministic headless driver.
/// <paramref name="HasScheduledFrame"/> covers both a pending pacing timer and an already queued tick.</summary>
public readonly record struct SchedulerState(long FrameId, bool IsDirty, bool IsLive, bool IsPaused,
    bool HasScheduledFrame, bool WaitingForOutput, bool HasFrameDemand, bool IsRendering, bool IsPublishing,
    bool HasFutureAnimationWake, bool HasDeferredHostWork = false)
{
    /// <summary>No due frame work or deferred host work. Future animation wakes and unrelated output may remain.</summary>
    public bool IsIdle => !IsRendering && !IsPublishing && !WaitingForOutput && !HasScheduledFrame && !HasFrameDemand && !HasDeferredHostWork;
}
