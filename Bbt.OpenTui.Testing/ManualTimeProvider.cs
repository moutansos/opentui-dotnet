using System.Runtime.ExceptionServices;

namespace Bbt.OpenTui.Testing;

/// <summary>Deterministic monotonic time. Advance fires due timers synchronously; UI work remains on the production dispatcher.</summary>
public sealed class ManualTimeProvider : TimeProvider
{
    private readonly object gate = new();
    private readonly List<ManualTimer> timers = [];
    private long timestamp;
    private int timersFired;
    private TaskCompletionSource timerChanged = NewSignal();

    internal Task TimerChanged { get { lock (gate) return timerChanged.Task; } }
    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private void SignalTimerChanged()
    {
        timerChanged.TrySetResult();
        timerChanged = NewSignal();
    }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(GetTimestamp());
    internal Action? BeforeTimestamp { get; set; }
    public override long GetTimestamp()
    {
        BeforeTimestamp?.Invoke();
        lock (gate) return timestamp;
    }
    /// <summary>Number of armed timers, including a timer already due but not yet fired.</summary>
    public int PendingTimers => SampleTimers().Count;
    internal int TimersFired => Volatile.Read(ref timersFired);
    internal string DescribePendingTimers()
    {
        lock (gate) return string.Join(", ", timers.Where(timer => timer.Due is not null)
            .Select(timer => $"{TimeSpan.FromTicks(timer.Due!.Value - timestamp)} ({timer.StateType})"));
    }

    /// <summary>Time until the earliest pending timer is due, or null when no timer is pending.</summary>
    internal (int Count, TimeSpan? Delay) SampleTimers()
    {
        lock (gate)
        {
            int count = 0;
            long next = long.MaxValue;
            foreach (ManualTimer timer in timers)
                if (timer.Due is { } due) { count++; next = Math.Min(next, due); }
            return (count, count != 0 ? TimeSpan.FromTicks(Math.Max(0, next - timestamp)) : null);
        }
    }

    /// <summary>Time to the next armed timer, zero if already due, or null if none are armed.</summary>
    public TimeSpan? UntilNextTimer => SampleTimers().Delay;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        lock (gate)
        {
            ManualTimer timer = new(this, callback, state);
            timer.Change(dueTime, period);
            timers.Add(timer);
            return timer;
        }
    }

    /// <summary>Moves time forward, then invokes due callbacks once in registration order on the calling thread.
    /// Reports one callback failure directly or multiple failures as an <see cref="AggregateException"/> after the batch.</summary>
    public void Advance(TimeSpan amount)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(amount, TimeSpan.Zero);
        List<ManualTimer> due;
        lock (gate)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan(amount.Ticks, (DateTimeOffset.MaxValue - DateTimeOffset.UnixEpoch).Ticks - timestamp, nameof(amount));
            timestamp += amount.Ticks;
            due = timers.Where(timer => timer.Due <= timestamp).ToList();
            foreach (ManualTimer timer in due)
                timer.Due = timer.Period == Timeout.InfiniteTimeSpan ? null : SaturatingAdd(timestamp, timer.Period.Ticks);
            if (due.Count != 0) SignalTimerChanged();
        }

        // The due batch is already disarmed or rearmed. Do not lose any of those firings on an exception.
        List<Exception>? failures = null;
        foreach (ManualTimer timer in due)
        {
            try { timer.Fire(); }
            catch (Exception error) { (failures ??= []).Add(error); }
        }
        if (failures is null) return;
        if (failures.Count == 1) ExceptionDispatchInfo.Throw(failures[0]);
        throw new AggregateException(failures);
    }

    private static long SaturatingAdd(long ticks, long delay) => delay > long.MaxValue - ticks ? long.MaxValue : ticks + delay;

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
                if (dueTime < TimeSpan.Zero && dueTime != Timeout.InfiniteTimeSpan)
                    throw new ArgumentOutOfRangeException(nameof(dueTime));
                if (period < TimeSpan.Zero && period != Timeout.InfiniteTimeSpan)
                    throw new ArgumentOutOfRangeException(nameof(period));
                long? due = dueTime == Timeout.InfiniteTimeSpan ? null : SaturatingAdd(clock.timestamp, dueTime.Ticks);
                if (due != Due) clock.SignalTimerChanged();
                Due = due;
                Period = period == TimeSpan.Zero ? Timeout.InfiniteTimeSpan : period;
                return true;
            }
        }

        internal void Fire()
        {
            Interlocked.Increment(ref clock.timersFired);
            callback(state);
        }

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
