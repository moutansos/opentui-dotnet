namespace Bbt.OpenTui.Tests.Harness;

/// <summary>Deterministic monotonic time. Advance fires due timers synchronously; UI work remains on the production dispatcher.</summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private readonly object gate = new();
    private readonly List<ManualTimer> timers = [];
    private long timestamp;
    private TaskCompletionSource timerChanged = NewSignal();

    internal Task TimerChanged { get { lock (gate) return timerChanged.Task; } }
    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private void SignalTimerChanged()
    {
        timerChanged.TrySetResult();
        timerChanged = NewSignal();
    }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() { lock (gate) return timestamp; }
    internal int PendingTimers { get { lock (gate) return timers.Count(timer => timer.Due is not null); } }
    internal string DescribePendingTimers()
    {
        lock (gate) return string.Join(", ", timers.Where(timer => timer.Due is not null)
            .Select(timer => $"{TimeSpan.FromTicks(timer.Due!.Value - timestamp)} ({timer.StateType})"));
    }

    /// <summary>Time until the earliest pending timer is due, or null when no timer is pending.</summary>
    internal TimeSpan? UntilNextTimer
    {
        get
        {
            lock (gate)
                return timers.Min(timer => timer.Due) is { } due ? TimeSpan.FromTicks(Math.Max(0, due - timestamp)) : null;
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        lock (gate)
        {
            ManualTimer timer = new(this, callback, state);
            timers.Add(timer);
            timer.Change(dueTime, period);
            return timer;
        }
    }

    internal void Advance(TimeSpan amount)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(amount, TimeSpan.Zero);
        List<ManualTimer> due;
        lock (gate)
        {
            timestamp += amount.Ticks;
            due = timers.Where(timer => timer.Due <= timestamp).ToList();
            foreach (ManualTimer timer in due)
                timer.Due = timer.Period == Timeout.InfiniteTimeSpan ? null : timestamp + timer.Period.Ticks;
            if (due.Count != 0) SignalTimerChanged();
        }
        foreach (ManualTimer timer in due) timer.Fire();
    }

    /// <summary>Fault injection for a provider that invokes its one-shot callback before the due timestamp.</summary>
    internal void FireOneShotEarly() => FireOneShotEarly(maximumRemaining: null);

    internal void FireOneShotEarly(TimeSpan? maximumRemaining)
    {
        ManualTimer timer;
        lock (gate)
        {
            timer = timers.Single(timer => timer.Due is { } due &&
                (maximumRemaining is null || due - timestamp <= maximumRemaining.Value.Ticks));
            if (timer.Period != Timeout.InfiniteTimeSpan || timer.Due <= timestamp)
                throw new InvalidOperationException("Expected one pending future one-shot timer.");
            timer.Due = null;
            SignalTimerChanged();
        }
        timer.Fire();
    }

    private sealed class ManualTimer(ManualTimeProvider clock, TimerCallback callback, object? state) : ITimer
    {
        internal long? Due;
        internal TimeSpan Period;
        internal string StateType => state?.GetType().FullName ?? "no state";
        private bool disposed;

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (clock.gate)
            {
                if (disposed) return false;
                long? due = dueTime == Timeout.InfiniteTimeSpan ? null : clock.timestamp + dueTime.Ticks;
                if (due != Due) clock.SignalTimerChanged();
                Due = due;
                Period = period;
                return true;
            }
        }

        internal void Fire() => callback(state);

        public void Dispose()
        {
            lock (clock.gate)
            {
                disposed = true;
                if (Due.HasValue) clock.SignalTimerChanged();
                Due = null;
                clock.timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}
