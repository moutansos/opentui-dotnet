using Bbt.OpenTui.Interop;

namespace Bbt.OpenTui;

public sealed partial class CliRenderer
{
    internal Runtime.AnimationClock AnimationClock { get; }
    internal int TargetFps => options.TargetFps;
    internal bool HasFutureAnimationWake => acquired && scheduler?.HasFutureAnimationWake == true;

    /// <summary>Subscribes to the shared animation clock. The callback receives elapsed active time since its
    /// last tick, the number of due ticks covered, and the host's active clock time. All callbacks run on the owner.
    /// Tolerance defaults to half the interval; dispose the lease to unsubscribe.</summary>
    public IDisposable OnAnimationTick(double fps, Action<TimeSpan, long, TimeSpan> callback, TimeSpan? tolerance = null)
    {
        ArgumentNullException.ThrowIfNull(callback);
        return MutateRegistration(() => AnimationClock.Register(fps, (elapsed, ticks, now, _) => callback(elapsed, ticks, now), tolerance));
    }

    /// <summary>Requests one paced frame and runs the callback before native preparation. The argument is
    /// active elapsed time since the previous frame attempt (zero on the first attempt or after resume).</summary>
    public IDisposable RequestAnimationFrame(Action<TimeSpan> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        return MutateRegistration(() => AnimationClock.RequestFrame(callback));
    }

    /// <summary>Cancels a one-shot request from this host. Disposing the request has the same effect.</summary>
    public void CancelAnimationFrame(IDisposable request)
    {
        ArgumentNullException.ThrowIfNull(request);
        AnimationClock.CancelFrame(request);
    }

    /// <summary>Waits for current frame work to settle, including pending presentation. Future animation deadlines
    /// do not prevent idle. Cancellation cancels only the wait. Await outside synchronous owner callbacks.</summary>
    public Task IdleAsync(CancellationToken cancellationToken = default)
    {
        VerifyCallbackAdmission();
        if (cancellationToken.IsCancellationRequested) return Task.FromCanceled(cancellationToken);
        lock (gate)
        {
            if (completion is null) return Task.CompletedTask;
            Task run = completion.Task;
            if (!accepting) return run.WaitAsync(cancellationToken);
            Task<Task> request = Owner.InvokeAsync(NativeOperation.Mutation, _ =>
                stopping.IsCancellationRequested ? run : scheduler!.WaitForIdle(), defer: true);
            return AwaitIdleAsync(request, run, cancellationToken);
        }
    }

    private async Task AwaitIdleAsync(Task<Task> request, Task run, CancellationToken cancellationToken)
    {
        try
        {
            Task idle = await request.WaitAsync(cancellationToken).ConfigureAwait(false);
            await idle.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ObjectDisposedException) when (stopping.IsCancellationRequested)
        { /* A queued observation can lose owner admission during teardown. */ }
        if (stopping.IsCancellationRequested) await run.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    internal T MutateRegistration<T>(Func<T> action) => Context.Mutate(() =>
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (completion is not null && !accepting) throw new InvalidOperationException("The host is stopping or stopped.");
        }
        return action();
    });
}
