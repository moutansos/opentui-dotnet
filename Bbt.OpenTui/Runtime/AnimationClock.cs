using Bbt.OpenTui.Animation;
using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui.Runtime;

/// <summary>Host-owned registrations and due times. FrameScheduler alone arms timers and runs callbacks.</summary>
internal sealed class AnimationClock(RenderContext context, TimeProvider clock, Action changed)
{
    internal delegate void TickCallback(TimeSpan elapsed, long ticks, TimeSpan time, Func<bool> interrupted);

    private readonly List<Ticker> tickers = [];
    private readonly List<FrameRequest> requests = [];
    private readonly Dictionary<Renderable, Ticker> nodes = [];
    private TimeSpan time;
    private long? lastResume;
    private TimeSpan? lastFrame;

    internal TimeSpan Now(long timestamp) => lastResume is { } start ? time + clock.GetElapsedTime(start, timestamp) : time;
    private TimeSpan Now() => Now(clock.GetTimestamp());

    internal void Resume() => lastResume ??= clock.GetTimestamp();

    internal void Pause()
    {
        time = Now();
        lastResume = null;
        lastFrame = null;
    }

    internal bool HasFrameDemand => requests.Count != 0 || tickers.Exists(ticker => ticker.EveryFrame);
    internal bool HasObservedNodes => nodes.Count != 0;

    internal double NextTickMilliseconds()
    {
        double fastest = 0;
        foreach (Ticker ticker in tickers)
            if (ticker.IsEligible) fastest = Math.Max(fastest, ticker.Fps);

        double due = double.PositiveInfinity;
        foreach (Ticker ticker in tickers)
        {
            if (!ticker.IsEligible || ticker.EveryFrame) continue;
            double late = ticker.Fps == fastest ? 0 : ticker.Window;
            due = Math.Min(due, ticker.Next * ticker.Interval + late);
        }
        return due;
    }

    internal Registration Register(double fps, TickCallback callback, TimeSpan? tolerance = null, bool everyFrame = false)
    {
        double interval = AnimationTiming.IntervalMilliseconds(fps);
        if (tolerance is { } limit && (limit < TimeSpan.Zero || limit.TotalMilliseconds >= interval))
            throw new ArgumentOutOfRangeException(nameof(tolerance), "Tolerance must be nonnegative and less than the interval.");
        Ticker ticker = AddTicker(fps, interval, tolerance, callback, everyFrame);
        NotifyAdded(ticker);
        return ticker;
    }

    internal IDisposable RequestFrame(Action<TimeSpan> callback)
    {
        FrameRequest request = new(this, callback);
        requests.Add(request);
        NotifyAdded(request);
        return request;
    }

    private void NotifyAdded(Registration item)
    {
        try { changed(); }
        catch { Retire(item); throw; }
    }

    internal void CancelFrame(IDisposable request)
    {
        if (request is not FrameRequest frame || frame.Owner != this)
            throw new ArgumentException("The request must be an animation frame from this host.", nameof(request));
        frame.Dispose();
    }

    private Ticker AddTicker(double fps, double interval, TimeSpan? tolerance, TickCallback callback, bool everyFrame,
        Renderable? node = null)
    {
        Ticker ticker = new(this, fps, interval, Math.Max(1, tolerance?.TotalMilliseconds ?? interval / 2),
            Now(), callback, everyFrame, node);
        tickers.Add(ticker);
        return ticker;
    }

    // UPDATE requests supply the node list. No geometry, clip, or paint-order inference is needed.
    internal void ObserveNodes(HashSet<Renderable> observed)
    {
        foreach ((Renderable node, Ticker ticker) in nodes.ToArray())
        {
            if (ticker.IsEligible && observed.Remove(node)) continue;
            nodes.Remove(node);
            Retire(ticker);
        }
        foreach (Renderable node in observed)
        {
            if (!node.IsEffectivelyVisibleCore || node.AnimationFpsCore is not { } fps) continue;
            double interval = AnimationTiming.IntervalMilliseconds(fps);
            nodes.Add(node, AddTicker(fps, interval, null,
                (elapsed, ticks, now, _) => node.RunAnimationTick(elapsed, ticks, now), false, node));
        }
    }

    internal void RunFrame(TimeSpan now, Func<bool> interrupted)
    {
        TimeSpan frameElapsed = now - (lastFrame ?? now);
        lastFrame = now;
        FrameRequest[] pending = requests.ToArray();
        foreach (Ticker ticker in tickers.ToArray())
        {
            if (interrupted()) return;
            if (ticker.IsEligible) ticker.Run(now, interrupted);
        }
        foreach (FrameRequest request in pending)
        {
            if (interrupted()) return;
            if (request.Released) continue;
            Action<TimeSpan> callback = request.Callback!;
            Retire(request);
            callback(frameElapsed);
        }
    }

    internal void Clear()
    {
        foreach (Ticker ticker in tickers) ticker.Clear();
        foreach (FrameRequest request in requests) request.Clear();
        tickers.Clear();
        requests.Clear();
        nodes.Clear();
    }

    private void Release(Registration item)
    {
        if (item.Released || context.IsDisposed) return;
        try
        {
            context.MutateCleanup(() =>
            {
                if (item.Released) return;
                Retire(item);
                changed();
            });
        }
        catch (ObjectDisposedException) when (item.Released || context.IsDisposed) { }
    }

    private void Retire(Registration item)
    {
        item.Clear();
        if (item is Ticker ticker) tickers.Remove(ticker);
        else requests.Remove((FrameRequest)item);
    }

    internal abstract class Registration(AnimationClock owner) : IDisposable
    {
        private volatile bool released;
        internal AnimationClock Owner { get; } = owner;
        internal bool Released => released;
        internal virtual void Clear() => released = true;
        public void Dispose() => Owner.Release(this);
    }

    private sealed class FrameRequest(AnimationClock owner, Action<TimeSpan> callback) : Registration(owner)
    {
        internal Action<TimeSpan>? Callback { get; private set; } = callback;
        internal override void Clear() { Callback = null; base.Clear(); }
    }

    private sealed class Ticker(AnimationClock owner, double fps, double interval, double window, TimeSpan registered,
        TickCallback callback, bool everyFrame, Renderable? node) : Registration(owner)
    {
        private TickCallback? callback = callback;
        private TimeSpan last = registered;
        internal double Fps { get; } = fps;
        internal double Interval { get; } = interval;
        internal double Window { get; } = window;
        internal double Next { get; private set; } = Math.Floor((registered.TotalMilliseconds + window) / interval) + 1;
        internal bool EveryFrame { get; } = everyFrame;
        internal bool IsEligible => !Released && (node is null || (node.AnimationFpsCore == Fps && node.IsEffectivelyVisibleCore));

        internal void Run(TimeSpan now, Func<bool> interrupted)
        {
            double reached = Math.Floor((now.TotalMilliseconds + Window) / Interval);
            if (!EveryFrame && reached < Next) return;
            double count = reached - Next + 1;
            long ticks = EveryFrame ? 1 : count >= long.MaxValue ? long.MaxValue : (long)count;
            Next = reached + 1;
            TimeSpan elapsed = now - last;
            last = now;
            callback!(elapsed, ticks, now, interrupted);
        }

        internal override void Clear() { callback = null; base.Clear(); }
    }
}
