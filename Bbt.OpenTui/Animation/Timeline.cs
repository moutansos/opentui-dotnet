using Bbt.OpenTui.Runtime;

namespace Bbt.OpenTui.Animation;

/// <summary>A host-owned sequence of numeric property animations, callbacks and nested timelines.
/// Build it while paused, then call Play. All playback and notifications run on the host owner.</summary>
public sealed class Timeline : IDisposable
{
    private readonly CliRenderer host;
    private readonly TimelineOptions options;
    private readonly List<Item> items = [];
    private readonly List<Nested> children = [];
    private AnimationClock.Registration? ticker;
    private Timeline? parent;
    private TimeSpan currentTime;
    private bool playing, complete;
    private volatile bool disposed;
    private long version;

    public Timeline(CliRenderer host, TimelineOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        this.host = host;
        this.options = options ?? new();
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(Duration, TimeSpan.Zero, nameof(TimelineOptions.Duration));
        AnimationTiming.IntervalMilliseconds(Math.Min(FrameRate, host.TargetFps));
    }

    public TimeSpan Duration => options.Duration;
    public double FrameRate => options.FrameRate;
    public TimeSpan CurrentTime => host.Context.Read(() => currentTime);
    public bool IsComplete => host.Context.Read(() => complete);
    public bool IsPlaying => host.Context.Read(() => Playing);
    private bool Playing => playing && (parent?.Playing ?? ticker is { Released: false });

    /// <summary>Interpolates a number from the value read at first activation to <paramref name="to"/>.</summary>
    public Timeline Add(Func<double> get, Action<double> set, double to, AnimationOptions animation, TimeSpan startTime = default) =>
        Change(() => AddTween(get, set, to, animation, startTime, once: false));

    /// <summary>Adds an animation at the current timeline time and removes it when it completes.</summary>
    public Timeline Once(Func<double> get, Action<double> set, double to, AnimationOptions animation) =>
        Change(() => AddTween(get, set, to, animation, currentTime, once: true));

    private void AddTween(Func<double> get, Action<double> set, double to, AnimationOptions animation, TimeSpan startTime, bool once)
    {
        ArgumentNullException.ThrowIfNull(get);
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(animation);
        if (!double.IsFinite(to)) throw new ArgumentOutOfRangeException(nameof(to));
        ArgumentOutOfRangeException.ThrowIfLessThan(startTime, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(animation.Duration, TimeSpan.Zero, nameof(AnimationOptions.Duration));
        ArgumentOutOfRangeException.ThrowIfLessThan(animation.LoopDelay, TimeSpan.Zero, nameof(AnimationOptions.LoopDelay));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(animation.LoopDelay, TimeSpan.MaxValue - animation.Duration, nameof(AnimationOptions.LoopDelay));
        if (animation.Iterations is <= 0) throw new ArgumentOutOfRangeException(nameof(AnimationOptions.Iterations));
        if (!Enum.IsDefined(animation.Easing)) throw new ArgumentOutOfRangeException(nameof(AnimationOptions.Easing));
        items.Add(new Tween(startTime, get, set, to, animation, once));
    }

    public Timeline Call(Action callback, TimeSpan startTime = default) => Change(() =>
    {
        ArgumentNullException.ThrowIfNull(callback);
        ArgumentOutOfRangeException.ThrowIfLessThan(startTime, TimeSpan.Zero);
        items.Add(new ScheduledCallback(startTime, callback));
    });

    /// <summary>Gives this timeline playback control of a child at the specified offset.</summary>
    public Timeline Sync(Timeline child, TimeSpan startTime = default) => Change(() =>
    {
        ArgumentNullException.ThrowIfNull(child);
        ArgumentOutOfRangeException.ThrowIfLessThan(startTime, TimeSpan.Zero);
        if (child.host != host) throw new ArgumentException("Nested timelines must belong to the same host.", nameof(child));
        ObjectDisposedException.ThrowIf(child.disposed, child);
        if (child.parent is not null) throw new InvalidOperationException("This timeline is already nested.");
        for (Timeline? ancestor = this; ancestor is not null; ancestor = ancestor.parent)
            if (ancestor == child) throw new InvalidOperationException("A timeline cannot be nested under itself.");
        child.StopClock();
        child.Reset();
        child.parent = this;
        children.Add(new(child, startTime));
    });

    public Timeline Play() => Change(() =>
    {
        RequireTopLevel();
        if (playing) return;
        if (complete) Reset();
        StartClock();
    });

    public Timeline Pause() => Change(() =>
    {
        RequireTopLevel();
        if (!playing) return;
        StopClock();
        long paused = version;
        NotifyPaused(() => version != paused);
    });

    public Timeline Restart() => Change(() =>
    {
        RequireTopLevel();
        StopClock();
        Reset();
        StartClock();
    });

    private Timeline Change(Action change) => host.MutateRegistration(() =>
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        change();
        return this;
    });

    private void RequireTopLevel()
    {
        if (parent is not null) throw new InvalidOperationException("Playback of this timeline is controlled by its parent.");
    }

    private void StartClock()
    {
        bool everyFrame = FrameRate >= host.TargetFps;
        ticker = host.AnimationClock.Register(everyFrame ? host.TargetFps : FrameRate,
            (elapsed, _, _, interrupted) => Advance(elapsed, interrupted), everyFrame: everyFrame);
        playing = true;
        version++;
    }

    private void StopClock()
    {
        playing = false;
        version++;
        AnimationClock.Registration? lease = ticker;
        ticker = null;
        lease?.Dispose();
    }

    private void NotifyPaused(Func<bool> interrupted)
    {
        foreach (Nested nested in children.ToArray())
        {
            if (interrupted()) return;
            if (nested.Child.playing) nested.Child.NotifyPaused(interrupted);
        }
        if (!interrupted() && !disposed) options.OnPause?.Invoke();
    }

    private void Reset()
    {
        currentTime = TimeSpan.Zero;
        complete = playing = false;
        version++;
        ResetItems();
    }

    private void ResetItems()
    {
        foreach (Nested entry in children)
        {
            entry.Started = false;
            entry.Child.Reset();
        }
        foreach (Item item in items) item.Reset();
    }

    private void Advance(TimeSpan elapsed, Func<bool> interrupted)
    {
        if (!playing || interrupted()) return;
        long activeVersion = version;
        bool Interrupted() => version != activeVersion || interrupted();
        Nested[] nested = children.ToArray();
        Item[] entries = items.ToArray();
        try
        {
            TimeSpan remaining = Duration - currentTime;
            Evaluate(elapsed < remaining ? elapsed : remaining);
            if (Interrupted() || currentTime < Duration) return;
            if (!options.Loop)
            {
                complete = true;
                StopClock();
                options.OnComplete?.Invoke();
                return;
            }
            TimeSpan overshoot = TimeSpan.FromTicks((elapsed - remaining).Ticks % Duration.Ticks);
            ResetItems();
            currentTime = TimeSpan.Zero;
            if (overshoot > TimeSpan.Zero) Evaluate(overshoot);
        }
        finally { items.RemoveAll(item => item.Retired); }

        void Evaluate(TimeSpan delta)
        {
            currentTime += delta;
            foreach (Nested entry in nested)
            {
                if (Interrupted()) return;
                if (entry.Child.disposed || currentTime < entry.Start) continue;
                TimeSpan childDelta = delta;
                if (!entry.Started)
                {
                    entry.Started = entry.Child.playing = true;
                    childDelta = currentTime - entry.Start;
                }
                entry.Child.Advance(childDelta, Interrupted);
            }
            foreach (Item item in entries)
            {
                if (Interrupted()) return;
                if (!item.Retired && currentTime >= item.Start) item.Evaluate(currentTime, delta, Interrupted);
            }
        }
    }

    public void Dispose()
    {
        if (disposed || host.Context.IsDisposed) return;
        try { host.Context.MutateCleanup(Retire); }
        catch (ObjectDisposedException) when (disposed || host.Context.IsDisposed) { }
    }

    private void Retire()
    {
        if (disposed) return;
        StopClock();
        disposed = true;
        parent?.children.RemoveAll(entry => entry.Child == this);
        parent = null;
        foreach (Nested entry in children.ToArray()) entry.Child.Retire();
        items.Clear();
    }

    private sealed class Nested(Timeline child, TimeSpan start)
    {
        internal Timeline Child { get; } = child;
        internal TimeSpan Start { get; } = start;
        internal bool Started { get; set; }
    }

    private abstract class Item(TimeSpan start)
    {
        internal TimeSpan Start { get; } = start;
        internal bool Retired { get; private protected set; }
        internal abstract void Reset();
        internal abstract void Evaluate(TimeSpan currentTime, TimeSpan elapsed, Func<bool> interrupted);
    }

    private sealed class ScheduledCallback(TimeSpan start, Action callback) : Item(start)
    {
        private bool executed;
        internal override void Reset() => executed = false;

        internal override void Evaluate(TimeSpan currentTime, TimeSpan elapsed, Func<bool> interrupted)
        {
            if (executed) return;
            executed = true;
            callback();
        }
    }

    private sealed class Tween(TimeSpan start, Func<double> get, Action<double> set, double to, AnimationOptions animation, bool once)
        : Item(start)
    {
        private double? initial;
        private bool started, completed;
        private long lastCycle;
        private readonly long cycleDuration = (animation.Duration + animation.LoopDelay).Ticks;

        internal override void Reset()
        {
            started = completed = false;
            lastCycle = 0;
        }

        internal override void Evaluate(TimeSpan currentTime, TimeSpan elapsed, Func<bool> interrupted)
        {
            if (completed) return;
            if (!started)
            {
                if (initial is null)
                {
                    double value = get();
                    if (interrupted()) return;
                    if (!double.IsFinite(value)) throw new InvalidOperationException("An animation's initial value must be finite.");
                    initial = value;
                }
                started = true;
                animation.OnStart?.Invoke();
                if (interrupted()) return;
            }

            long time = (currentTime - Start).Ticks;
            long duration = animation.Duration.Ticks;
            long cycle = duration == 0 ? 0 : time / cycleDuration;
            long offset = duration == 0 ? 0 : time % cycleDuration;
            long? last = animation.Iterations - 1L;
            bool pastLast = last is { } end && cycle > end;
            bool final = duration == 0 || pastLast || (cycle == last && offset >= duration);

            // A tick can land in the final cycle's trailing time and still observe its loop transition.
            if (!pastLast && cycle > lastCycle)
            {
                lastCycle = cycle;
                animation.OnLoop?.Invoke();
                if (interrupted()) return;
            }

            if (final)
            {
                cycle = duration == 0 ? 0 : last!.Value;
                offset = duration;
            }
            else if (offset == 0 && cycle > 0)
            {
                // Paint the previous endpoint at the exact cycle boundary.
                cycle--;
                offset = duration;
            }

            double progress = EasingCurves.Evaluate(animation.Easing, duration == 0 ? 1 : (double)offset / duration);
            double assignment = animation.Alternate && cycle % 2 != 0 ? 1 - progress : progress;
            set(Interpolate(initial!.Value, to, assignment));
            if (interrupted()) return;
            animation.OnUpdate?.Invoke(new(currentTime, elapsed, progress));
            if (interrupted() || !final) return;
            completed = true;
            Retired = once;
            animation.OnComplete?.Invoke();
        }

        private static double Interpolate(double from, double to, double progress)
        {
            if (progress == 0) return from;
            if (progress == 1) return to;
            double change = to - from;
            // Forming the slope can overflow across opposite extreme endpoints. Their weighted
            // sum is safe within the range. A fused calculation preserves representable overshoot.
            return double.IsFinite(change) ? Math.FusedMultiplyAdd(change, progress, from) : double.Lerp(from, to, progress);
        }
    }
}
