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
    private readonly Func<bool, FrameStatus> render;
    private readonly Action<FrameRenderedEventArgs> completed;
    private readonly Func<bool> stopping;
    private ITimer? timer;
    private long? lastAttempt, lastCallback;
    private long frameId;
    private int generation;
    private bool scheduled, rendering, paused, started, disposed, fullRepaint;

    internal FrameScheduler(RenderContext context, CliRendererOptions options, Action<Action> deliver,
        Func<bool, FrameStatus> render, Action<FrameRenderedEventArgs> completed, Func<bool> stopping)
    {
        this.context = context;
        clock = options.TimeProvider;
        interval = TimeSpan.FromSeconds(1d / options.TargetFps);
        this.deliver = deliver;
        this.render = render;
        this.completed = completed;
        this.stopping = stopping;
        context.Invalidated += UpdateSchedule;
    }

    internal SchedulerState State => new(frameId, context.IsDirty, started || context.HasLiveUpdates, paused, scheduled);

    internal void RenderInitial()
    {
        CancelScheduled();
        RenderFrame(true);
    }

    /// <summary>Marks the tree dirty and forces the next committed frame to repaint every cell.</summary>
    internal void RequestFullRepaint()
    {
        fullRepaint = true;
        context.RequestRender();
    }

    internal void Start()
    {
        started = true;
        Resume();
    }

    internal void Pause()
    {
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
        if (disposed || rendering) return;
        bool live = started || context.HasLiveUpdates;
        if (!live || paused) lastCallback = null;
        if (paused || stopping() || (!context.IsDirty && !live))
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
        if (!paused && !stopping() && (context.IsDirty || started || context.HasLiveUpdates)) RenderFrame(false);
        else UpdateSchedule();
    }

    private void RenderFrame(bool force)
    {
        rendering = true;
        long now = clock.GetTimestamp();
        TimeSpan elapsed = lastCallback is { } previous ? clock.GetElapsedTime(previous, now) : TimeSpan.Zero;
        lastAttempt = lastCallback = now;
        try
        {
            context.InvokeFrameCallbacks(elapsed, () => paused || stopping());
            if (paused || stopping()) return;
            FrameStatus status = render(force || fullRepaint);
            if (status == FrameStatus.Rendered) fullRepaint = false;
            completed(new(++frameId, elapsed, status));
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
internal readonly record struct SchedulerState(long FrameId, bool IsDirty, bool IsLive, bool IsPaused, bool HasScheduledFrame)
{
    /// <summary>No frame attempt is scheduled or requested. Paused hosts are idle even when dirty or live.</summary>
    internal bool IsIdle => !HasScheduledFrame && (IsPaused || !(IsDirty || IsLive));
}
