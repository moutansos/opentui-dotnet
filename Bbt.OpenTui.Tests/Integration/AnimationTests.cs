using Bbt.OpenTui.Animation;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class AnimationTests
{
    private static TimeSpan Ms(double milliseconds) => TimeSpan.FromMilliseconds(milliseconds);
    private static Task Idle(CliRenderer host) => host.IdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

    [TestMethod]
    public async Task ThreeRatesShareTheFastestFramesAndRemainIdleBetweenTicks()
    {
        await using HostedRuntimeDriver driver = new(targetFps: 60);
        CliRenderer host = driver.Host;
        TextRenderable text = new(host.Context) { Content = "0" };
        host.Root.Add(text);
        List<(TimeSpan Elapsed, long Ticks, TimeSpan Time)> fast = [], medium = [], slow = [];
        using IDisposable a = host.OnAnimationTick(20, (elapsed, ticks, time) =>
        {
            Assert.IsTrue(host.CheckAccess());
            fast.Add((elapsed, ticks, time));
            text.Content = fast.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            host.RequestRender();
        });
        using IDisposable b = host.OnAnimationTick(12.5, (elapsed, ticks, time) => medium.Add((elapsed, ticks, time)));
        using IDisposable c = host.OnAnimationTick(10, (elapsed, ticks, time) => slow.Add((elapsed, ticks, time)));
        await driver.StartAsync();
        for (int step = 1; step <= 200; step++) await driver.AdvanceAsync(Ms(5));

        Assert.AreEqual(21, driver.Attempts.Count, "One initial attempt and twenty animation attempts in a second.");
        Assert.AreEqual(21, driver.Frames.Count);
        CollectionAssert.AreEqual(Enumerable.Range(1, 20).Select(index => (Ms(50), 1L, Ms(index * 50))).ToArray(), fast);
        Assert.AreEqual(13, medium.Count); // 1040 ms is in the default window of the frame at 1000 ms.
        Assert.AreEqual(10, slow.Count);
        Assert.IsTrue(medium.Concat(slow).All(tick => tick.Time.Ticks % Ms(50).Ticks == 0 && tick.Ticks == 1));
        Assert.AreEqual("20", (await driver.CaptureAsync()).GetText(0, 0, 2));
        Assert.AreEqual(1, driver.Clock.PendingTimers);
        await Idle(host);
        Assert.AreEqual(0, await driver.RunUntilIdleAsync());
        Assert.AreEqual(Ms(1000), driver.Clock.GetElapsedTime(0, driver.Clock.GetTimestamp()));

        a.Dispose(); b.Dispose(); c.Dispose();
        await driver.AdvanceAsync(TimeSpan.FromHours(1));
        Assert.AreEqual(21, driver.Attempts.Count);
        Assert.AreEqual(0, driver.Clock.PendingTimers);
    }

    [TestMethod]
    [DataRow(18d, 13_750, 248L, 84)]
    [DataRow(23d, 2_500, 58L, 66)]
    [DataRow(33d, 612_500, 20_213L, 46)]
    public async Task LateTickCoversExactPinnedToleranceBoundary(double fps, int milliseconds, long ticks, int nextDelay)
    {
        await using HostedRuntimeDriver driver = new(targetFps: 60);
        CliRenderer host = driver.Host;
        List<(TimeSpan Elapsed, long Count, TimeSpan Time)> observed = [], enrolledAtBoundary = [];
        using IDisposable ticker = host.OnAnimationTick(fps, (elapsed, count, time) => observed.Add((elapsed, count, time)));
        await driver.StartAsync();
        TimeSpan boundary = Ms(milliseconds);
        IDisposable? next = null;
        await driver.DispatchAsync(() =>
        {
            driver.Clock.Advance(boundary);
            next = host.OnAnimationTick(fps, (elapsed, count, time) => enrolledAtBoundary.Add((elapsed, count, time)));
        });
        using IDisposable enrollment = next!;
        Assert.AreEqual((boundary, ticks, boundary), observed.Single());
        Assert.AreEqual(0, enrolledAtBoundary.Count, "Enrollment at the exact boundary starts beyond the current window.");
        Assert.AreEqual(2, driver.Attempts.Count, "A long stall coalesces into one attempt.");
        await Idle(host);

        Assert.AreEqual(Ms(nextDelay), driver.Clock.UntilNextTimer);
        await driver.AdvanceAsync(Ms(nextDelay));
        var expected = (Ms(nextDelay), 1L, boundary + Ms(nextDelay));
        Assert.AreEqual(expected, observed[^1]);
        Assert.AreEqual(expected, enrolledAtBoundary.Single());
        Assert.AreEqual(3, driver.Attempts.Count);
    }

    [TestMethod]
    public async Task FractionalIntervalCanWakeOnAnExactMillisecondDeadline()
    {
        await using HostedRuntimeDriver driver = new(targetFps: 60);
        await driver.StartAsync();
        await driver.AdvanceAsync(Ms(950));
        List<TimeSpan> observed = [];
        using IDisposable ticker = driver.Host.OnAnimationTick(15, (_, _, time) => observed.Add(time));
        Assert.AreEqual(Ms(50), driver.Clock.UntilNextTimer);
        await driver.AdvanceAsync(Ms(49));
        Assert.AreEqual(1, driver.Attempts.Count);
        await driver.AdvanceAsync(Ms(1));
        Assert.AreEqual(Ms(1000), observed.Single());
        Assert.AreEqual(2, driver.Attempts.Count);
    }

    [TestMethod]
    public async Task AnEarlyWakeDoesNotPaintAndOrdinaryFramesCanRunDueTicks()
    {
        await using HostedRuntimeDriver driver = new(targetFps: 60);
        CliRenderer host = driver.Host;
        List<TimeSpan> times = [];
        using IDisposable ticker = host.OnAnimationTick(10, (_, _, time) => times.Add(time), tolerance: TimeSpan.Zero);
        await driver.StartAsync();
        await driver.AdvanceAsync(Ms(98));
        await driver.DispatchAsync(() => driver.Clock.FireOneShotEarly());
        Assert.AreEqual(1, driver.Attempts.Count);
        Assert.AreEqual(Ms(2), driver.Clock.UntilNextTimer);

        await driver.AdvanceAsync(Ms(1));
        using IDisposable request = host.RequestAnimationFrame(_ => { });
        await Idle(host);
        CollectionAssert.AreEqual(new[] { Ms(99) }, times); // The due window retains at least 1 ms of slack.
        await driver.AdvanceAsync(Ms(1));
        Assert.AreEqual(2, driver.Attempts.Count);
        Assert.AreEqual(Ms(100), driver.Clock.UntilNextTimer);
    }

    [TestMethod]
    public async Task FrameRequestsAreCancelableOneShotAndNewRegistrationsWaitForTheNextFrame()
    {
        await using HostedRuntimeDriver driver = new();
        CliRenderer host = driver.Host;
        List<string> order = [];
        IDisposable? canceledInCallback = null;
        IDisposable? legacy = null;
        using IDisposable first = host.RequestAnimationFrame(elapsed =>
        {
            Assert.AreEqual(TimeSpan.Zero, elapsed);
            order.Add("first");
            host.CancelAnimationFrame(canceledInCallback!);
            host.RequestAnimationFrame(next => { Assert.AreEqual(Ms(100), next); order.Add("next"); });
            legacy = host.AddFrameCallback(delta => { Assert.AreEqual(TimeSpan.Zero, delta); order.Add("legacy"); legacy!.Dispose(); });
        });
        canceledInCallback = host.RequestAnimationFrame(_ => Assert.Fail("A preceding callback canceled this request."));
        IDisposable canceledBeforeRun = host.RequestAnimationFrame(_ => Assert.Fail("Disposed before startup."));
        canceledBeforeRun.Dispose();
        using IDisposable existing = host.AddFrameCallback(_ => order.Add("existing"));
        await driver.StartAsync();
        CollectionAssert.AreEqual(new[] { "first", "existing" }, order);
        existing.Dispose();
        // Release and reacquire ordinary live demand so its elapsed contract still resets on idle.
        legacy!.Dispose();
        legacy = host.AddFrameCallback(delta => { Assert.AreEqual(TimeSpan.Zero, delta); order.Add("legacy"); legacy!.Dispose(); });
        await driver.AdvanceAsync();
        await Idle(host);
        CollectionAssert.AreEqual(new[] { "first", "existing", "next", "legacy" }, order);
        host.CancelAnimationFrame(first);
        host.CancelAnimationFrame(canceledInCallback);

        IDisposable abandoned = host.RequestAnimationFrame(_ => Assert.Fail("Canceled before the paced frame."));
        using CancellationTokenSource cancel = new();
        Task pending = host.IdleAsync(cancel.Token);
        await driver.DispatchAsync(() => Assert.IsFalse(pending.IsCompleted));
        cancel.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => pending);
        host.CancelAnimationFrame(abandoned);
        await Idle(host);
        Assert.AreEqual(0, driver.Clock.PendingTimers);
    }

    [TestMethod]
    public async Task TicksRespectBackpressureFrameCapAndHostPause()
    {
        bool writable = false;
        await using HostedRuntimeDriver driver = new(output: SessionOutput.ToWriter(bytes => writable ? bytes.Length : 0));
        CliRenderer host = driver.Host;
        TextRenderable text = new(host.Context) { Content = "initial" };
        host.Root.Add(text);
        List<(TimeSpan Elapsed, long Count)> ticks = [];
        using IDisposable ticker = host.OnAnimationTick(40, (elapsed, count, _) =>
        {
            ticks.Add((elapsed, count));
            text.Content = "ticked";
        });
        await driver.StartAsync();
        Task idle = host.IdleAsync();
        await driver.AdvanceAsync(Ms(350));
        Assert.IsFalse(idle.IsCompleted);
        Assert.AreEqual(FrameStatus.Pending, driver.Attempts.Single().Status);
        Assert.AreEqual(0, ticks.Count);
        Assert.AreEqual(0, driver.Clock.PendingTimers);
        await driver.DispatchAsync(() => { writable = true; host.Context.Session.NotifyWritable(); });
        await idle.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual((Ms(350), 14L), ticks.Single());
        await driver.DispatchAsync(host.Pause);
        await driver.AdvanceAsync(TimeSpan.FromHours(1));
        Assert.AreEqual(2, driver.Attempts.Count);
        Assert.AreEqual(0, driver.Clock.PendingTimers);
        await driver.DispatchAsync(host.Resume);
        await driver.AdvanceAsync(Ms(25));
        Assert.AreEqual((Ms(25), 1L), ticks[^1]);
        Assert.AreEqual(3, driver.Attempts.Count);
        await driver.AdvanceAsync(Ms(25));
        Assert.AreEqual(3, driver.Attempts.Count);
        await driver.AdvanceAsync(Ms(75));
        Assert.AreEqual((Ms(100), 4L), ticks[^1]);
    }

    [TestMethod]
    public async Task NodesFollowNativeScrollCullingAndDoNotReplaceLifecycleUpdates()
    {
        await using HostedRuntimeDriver driver = new(20, 6);
        RenderContext context = driver.Host.Context;
        ScrollBoxRenderable scroll = new(context) { Layout = new() { Width = 12, Height = 4 } };
        TickingNode text = new(context) { AnimationFps = 5, Layout = new() { Height = 1, FlexShrink = 0 } };
        for (int row = 0; row < 16; row++)
            scroll.Add(new TextRenderable(context) { Content = "spacer", Layout = new() { Height = 1, FlexShrink = 0 } });
        scroll.Add(text);
        context.Root.Add(scroll);
        await driver.StartAsync();
        Assert.AreEqual(0L, text.Ticks);
        Assert.AreEqual(0, driver.Clock.PendingTimers);
        await driver.DispatchAsync(() => scroll.ScrollTop = 16);
        await driver.AdvanceAsync();
        Assert.IsTrue(text.Updates > 0);
        Assert.AreEqual(1, driver.Clock.PendingTimers);
        await driver.AdvanceAsync(Ms(300));
        Assert.AreEqual(1L, text.Ticks);
        await driver.DispatchAsync(() => scroll.ScrollTop = 0);
        await driver.AdvanceAsync();
        await Idle(driver.Host);
        Assert.AreEqual(0, driver.Clock.PendingTimers);
        long culled = text.Ticks;
        await driver.AdvanceAsync(Ms(500));
        Assert.AreEqual(culled, text.Ticks);

        await driver.DispatchAsync(() => scroll.ScrollTop = 16);
        await driver.RunUntilIdleAsync();
        await driver.AdvanceAsync(Ms(300));
        Assert.IsGreaterThan(culled, text.Ticks);
        int updated = text.Updates;
        await driver.DispatchAsync(() => text.AnimationFps = null);
        await driver.RunUntilIdleAsync();
        Assert.IsGreaterThan(updated, text.Updates);
        Assert.AreEqual(0, driver.Clock.PendingTimers);
    }

    [TestMethod]
    public async Task SameRateReplacementCannotUseThePreviouslyObservedTicker()
    {
        await using HostedRuntimeDriver driver = new();
        CliRenderer host = driver.Host;
        TickingNode node = new(host.Context) { AnimationFps = 5 };
        host.Root.Add(node);
        using IDisposable earlier = host.OnAnimationTick(5, (_, _, time) =>
        {
            if (time != Ms(200)) return;
            node.AnimationFps = null;
            node.AnimationFps = 5;
        });
        await driver.StartAsync();
        await driver.AdvanceAsync(Ms(200));
        Assert.AreEqual(0L, node.Ticks);
        Assert.AreEqual(2, node.Updates, "Native UPDATE can now observe the replacement.");
        await driver.AdvanceAsync(Ms(200));
        Assert.AreEqual((Ms(200), 1L, Ms(400)), node.LastTick);
        Assert.AreEqual(3, driver.Attempts.Count);
    }

    [TestMethod]
    public async Task RateChangedInsideNativeUpdateRequiresANewObservation()
    {
        await using HostedRuntimeDriver driver = new();
        CliRenderer host = driver.Host;
        TickingNode node = new(host.Context) { AnimationFps = 5 };
        node.LifecyclePass = () =>
        {
            if (node.Updates != 1) return;
            node.AnimationFps = null;
            node.AnimationFps = 5;
        };
        host.Root.Add(node);
        await driver.StartAsync();
        await driver.AdvanceAsync(); // The next UPDATE observes the new rate at 100 ms.
        Assert.AreEqual(2, node.Updates);
        Assert.AreEqual(Ms(300), driver.Clock.UntilNextTimer);
        await driver.AdvanceAsync(Ms(100));
        Assert.AreEqual(0L, node.Ticks);
        Assert.AreEqual(2, driver.Attempts.Count);
        await driver.AdvanceAsync(Ms(200));
        Assert.AreEqual((Ms(300), 1L, Ms(400)), node.LastTick);
    }

    [TestMethod]
    public async Task EqualRenderablesKeepDistinctNativeTickerIdentities()
    {
        await using HostedRuntimeDriver driver = new();
        CliRenderer host = driver.Host;
        EqualTickingNode left = new(host.Context) { AnimationFps = 5 };
        EqualTickingNode right = new(host.Context) { AnimationFps = 5 };
        host.Root.Add(left);
        host.Root.Add(right);
        Assert.IsTrue(left.Equals(right));
        Assert.AreNotEqual(left.NativeNumber, right.NativeNumber);
        await driver.StartAsync();
        await driver.AdvanceAsync(Ms(200));
        Assert.AreEqual((Ms(200), 1L, Ms(200)), left.LastTick);
        Assert.AreEqual((Ms(200), 1L, Ms(200)), right.LastTick);
        await driver.DispatchAsync(() => left.AnimationFps = null);
        await driver.AdvanceAsync(Ms(200));
        Assert.AreEqual(1L, left.Ticks);
        Assert.AreEqual((Ms(200), 1L, Ms(400)), right.LastTick);
        Assert.AreEqual(2L, right.Ticks);
    }

    private class TickingNode : Renderable
    {
        internal TickingNode(RenderContext context) : base(context) => RegisterLifecycle();
        internal long Ticks { get; private set; }
        internal int Updates { get; private set; }
        internal (TimeSpan, long, TimeSpan) LastTick { get; private set; }
        internal Action? LifecyclePass { get; set; }

        protected override void OnAnimationTick(TimeSpan elapsed, long ticks, TimeSpan time)
        {
            Ticks += ticks;
            LastTick = (elapsed, ticks, time);
        }

        protected override void OnLifecyclePass()
        {
            Updates++;
            LifecyclePass?.Invoke();
        }
    }

    private sealed class EqualTickingNode(RenderContext context) : TickingNode(context)
    {
        public override bool Equals(object? obj) => obj is EqualTickingNode;
        public override int GetHashCode() => 0;
    }

    [TestMethod]
    public async Task LeasesEndWithTheRunAndAnAnimationExceptionFaultsTheHost()
    {
        await using HostedRuntimeDriver driver = new();
        CliRenderer host = driver.Host;
        IDisposable slow = host.OnAnimationTick(1, (_, _, _) => Assert.Fail("The slow tick is not due."));
        await driver.StartAsync();
        var failure = new InvalidOperationException("animation");
        var fault = host.OnAnimationTick(10, (_, _, _) => throw failure);
        var uncalled = host.RequestAnimationFrame(_ => Assert.Fail("Tick failure must stop the frame."));
        Task idle = host.IdleAsync();
        // Advance directly through the production owner without letting the harness observe the failure first.
        await host.InvokeAsync(() => driver.Clock.Advance(Ms(100)));
        Assert.AreSame(failure, await Assert.ThrowsExactlyAsync<InvalidOperationException>(driver.JoinAsync));
        Assert.AreSame(failure, await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => idle));
        Assert.AreEqual(1, driver.Attempts.Count);
        Assert.AreEqual(0, driver.Clock.PendingTimers);
        slow.Dispose(); fault.Dispose(); host.CancelAnimationFrame(uncalled);
    }

    [TestMethod]
    public async Task StopInterruptsTheBatchAndJoinsIdleWithoutRetainingBorrowedHostLeases()
    {
        using RenderContext scene = new(20, 3);
        await using HostedRuntimeDriver driver = new(borrowedScene: scene);
        await using HostedRuntimeDriver other = new(borrowedScene: scene);
        CliRenderer host = driver.Host;
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => host.OnAnimationTick(double.NaN, (_, _, _) => { }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => host.OnAnimationTick(10, (_, _, _) => { }, Ms(100)));
        await driver.StartAsync();
        using IDisposable stop = host.RequestAnimationFrame(_ => host.Stop());
        using IDisposable later = host.RequestAnimationFrame(_ => Assert.Fail("Stop must interrupt pending frame callbacks."));
        using IDisposable slow = host.OnAnimationTick(2, (_, _, _) => Assert.Fail("This ticker belongs to the stopped host."));
        Assert.ThrowsExactly<ArgumentException>(() => other.Host.CancelAnimationFrame(later));
        Task idle = host.IdleAsync();
        await host.InvokeAsync(() => driver.Clock.Advance(Ms(100)));
        await driver.JoinAsync();
        await idle.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(1, driver.Attempts.Count, "Stop in pre-layout prevents the second native attempt.");
        Assert.AreEqual(0, driver.Clock.PendingTimers);

        await other.StartAsync();
        await other.AdvanceAsync(TimeSpan.FromSeconds(1));
        Assert.AreEqual(1, other.Attempts.Count);
        await Idle(other.Host);
    }

    [TestMethod]
    public async Task TimelineEasingMatchesThePinAndMutatesNativeCellsBeforePaint()
    {
        await using HostedRuntimeDriver driver = new(targetFps: 60);
        CliRenderer host = driver.Host;
        TextRenderable marker = new(host.Context) { Content = "x" };
        host.Root.Add(marker);
        using Timeline timeline = new(host, new() { Duration = Ms(400) });
        // Reference samples from d4a2af24's easingFunctions, including all four bounce segments.
        (Easing Curve, double[] Samples)[] curves = EasingSamples;
        CollectionAssert.AreEquivalent(Enum.GetValues<Easing>(), curves.Select(curve => curve.Curve).ToArray());
        double[] actual = new double[curves.Length];
        for (int i = 0; i < curves.Length; i++)
        {
            int index = i;
            timeline.Add(() => 0, value => actual[index] = value, 1, new() { Duration = Ms(400), Easing = curves[i].Curve });
        }
        timeline.Add(() => marker.TranslateX, value => marker.TranslateX = value, 16, new() { Duration = Ms(400), Easing = Easing.OutQuad });
        timeline.Play();
        await driver.StartAsync();
        Assert.IsTrue(actual.All(value => value == 0));
        await driver.AdvanceAsync();
        Assert.AreEqual("x", (await driver.CaptureAsync())[7, 0].Text);
        VerifySample(0);
        await driver.AdvanceAsync();
        VerifySample(1);
        await driver.AdvanceAsync();
        VerifySample(2);
        await driver.AdvanceAsync(Ms(80));
        VerifySample(3);
        await driver.AdvanceAsync(Ms(20));
        Assert.IsTrue(actual.All(value => value == 1));
        Assert.IsTrue(timeline.IsComplete);
        await Idle(host);

        void VerifySample(int sample)
        {
            for (int i = 0; i < curves.Length; i++) Assert.AreEqual(curves[i].Samples[sample], actual[i], 1e-11, curves[i].Curve.ToString());
        }
    }

    private static readonly (Easing, double[])[] EasingSamples =
    [
        (Easing.Linear, [0.25, 0.5, 0.75, 0.95]),
        (Easing.InQuad, [0.0625, 0.25, 0.5625, 0.9025]),
        (Easing.OutQuad, [0.4375, 0.75, 0.9375, 0.9975]),
        (Easing.InOutQuad, [0.125, 0.5, 0.875, 0.995]),
        (Easing.InExpo, [0.005524271728020, 0.03125, 0.1767766952966, 0.7071067811865]),
        (Easing.OutExpo, [0.8232233047034, 0.96875, 0.9944757282720, 0.9986189320680]),
        (Easing.InOutSine, [0.1464466094067, 0.5, 0.8535533905933, 0.9938441702976]),
        (Easing.OutBounce, [0.47265625, 0.765625, 0.97265625, 0.98453125]),
        (Easing.OutElastic, [0.9116116523517, 1.015625, 1.005524271728, 0.9993094660340]),
        (Easing.InBounce, [0.02734375, 0.234375, 0.52734375, 0.98109375]),
        (Easing.InCirc, [0.03175416344815, 0.1339745962156, 0.3385621722339, 0.6877501000801]),
        (Easing.OutCirc, [0.6614378277661, 0.8660254037844, 0.9682458365519, 0.9987492177719]),
        (Easing.InOutCirc, [0.06698729810778, 0.5, 0.9330127018922, 0.9974937185533]),
        (Easing.InBack, [-0.0641365625, -0.0876975, 0.1825903125, 0.7805912025000]),
        (Easing.OutBack, [0.8174096875, 1.0876975, 1.0641365625, 1.003916252500]),
        (Easing.InOutBack, [-0.09968184375, 0.5, 1.099681843750, 1.011177092750]),
    ];

    [TestMethod]
    public async Task TimelineSequenceNestedOvershootPauseResumeAndRestart()
    {
        await using HostedRuntimeDriver driver = new();
        CliRenderer host = driver.Host;
        double value = 2, childValue = 0;
        int calls = 0, childCompletes = 0, childPauses = 0, parentCompletes = 0;
        using Timeline child = new(host, new() { Duration = Ms(200), OnComplete = () => childCompletes++, OnPause = () => childPauses++ });
        child.Add(() => childValue, next => childValue = next, 8, new() { Duration = Ms(200) });
        using Timeline parent = new(host, new() { Duration = Ms(600), OnComplete = () => parentCompletes++ });
        parent.Add(() => value, next => value = next, 10, new() { Duration = Ms(200) })
            .Call(() => calls++, Ms(200))
            .Add(() => value, next => value = next, 20, new() { Duration = Ms(200) }, Ms(200))
            .Sync(child, Ms(150)).Play();
        Assert.ThrowsExactly<InvalidOperationException>(() => child.Sync(parent));
        Assert.ThrowsExactly<InvalidOperationException>(() => child.Play());
        await driver.StartAsync();
        await driver.AdvanceAsync(Ms(200));
        Assert.AreEqual(10d, value);
        Assert.AreEqual(2d, childValue);
        Assert.AreEqual(1, calls);
        parent.Pause();
        await Idle(host);
        Assert.IsFalse(child.IsPlaying);
        Assert.AreEqual(1, childPauses);
        await driver.AdvanceAsync(Ms(500));
        Assert.AreEqual(Ms(200), parent.CurrentTime);
        Assert.AreEqual(Ms(50), child.CurrentTime);
        parent.Play();
        await driver.AdvanceAsync();
        Assert.AreEqual(15d, value);
        Assert.AreEqual(6d, childValue);
        parent.Restart();
        Assert.AreEqual(15d, value, "Restart does not write properties synchronously.");
        await driver.AdvanceAsync();
        Assert.AreEqual(6d, value, "The first tween keeps its original captured value.");
        Assert.AreEqual(Ms(0), child.CurrentTime);
        await driver.AdvanceAsync(Ms(500));
        Assert.AreEqual(20d, value);
        Assert.AreEqual(8d, childValue);
        Assert.AreEqual(2, calls);
        Assert.AreEqual(1, childCompletes);
        Assert.AreEqual(1, parentCompletes);
        Assert.IsFalse(parent.IsPlaying);
        await Idle(host);
    }

    [TestMethod]
    public async Task TimelineLoopDelayAlternateOnceAndReentry()
    {
        await using HostedRuntimeDriver driver = new();
        CliRenderer host = driver.Host;
        double value = 0, once = 0;
        int loops = 0, completes = 0, late = 0;
        using Timeline timeline = new(host, new() { Duration = Ms(700), Loop = true });
        timeline.Add(() => value, next => value = next, 8, new()
        {
            Duration = Ms(200), LoopDelay = Ms(100), Alternate = true, Iterations = 2,
            OnLoop = () => loops++, OnComplete = () => completes++,
        }).Once(() => once, next => once = next, 1, new() { Duration = TimeSpan.Zero }).Play();
        await driver.StartAsync();
        Assert.AreEqual(1d, once);
        await driver.AdvanceAsync(Ms(300));
        Assert.AreEqual(8d, value);
        Assert.AreEqual(1, loops);
        await driver.AdvanceAsync();
        Assert.AreEqual(4d, value);
        await driver.AdvanceAsync();
        Assert.AreEqual(0d, value);
        Assert.AreEqual(1, completes);
        once = 2;
        await driver.AdvanceAsync(Ms(450)); // One wrapped loop, with 250 ms overshoot.
        Assert.AreEqual(Ms(250), timeline.CurrentTime);
        Assert.AreEqual(8d, value);
        Assert.AreEqual(2d, once);

        timeline.Call(() => timeline.Pause(), Ms(300)).Call(() => late++, Ms(300));
        await driver.AdvanceAsync();
        Assert.IsFalse(timeline.IsPlaying);
        Assert.AreEqual(0, late);
        timeline.Play();
        await driver.AdvanceAsync();
        Assert.AreEqual(1, late);
        timeline.Dispose();
        await Idle(host);
    }

    [TestMethod]
    [DataRow(350, true)]
    [DataRow(400, false)]
    public async Task LateTimelineTickReportsOnlyAnObservedLoopBeforeCompletion(int milliseconds, bool observesLoop)
    {
        await using HostedRuntimeDriver driver = new();
        List<string> order = [];
        List<AnimationProgress> samples = [];
        using Timeline timeline = new(driver.Host);
        timeline.Add(() => 0, _ => { }, 1, new()
        {
            Duration = Ms(100), Iterations = 2, LoopDelay = Ms(100),
            OnLoop = () => order.Add("loop"),
            OnUpdate = state => { order.Add("update"); samples.Add(state); },
            OnComplete = () => order.Add("complete"),
        }).Play();
        await driver.StartAsync();
        order.Clear();
        samples.Clear();
        await driver.AdvanceAsync(Ms(milliseconds));
        string[] expected = observesLoop ? ["loop", "update", "complete"] : ["update", "complete"];
        CollectionAssert.AreEqual(expected, order);
        Assert.AreEqual(new AnimationProgress(Ms(milliseconds), Ms(milliseconds), 1), samples.Single());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task LoopCallbackCanInterruptALateCompletingTimelineTick(bool restart)
    {
        await using HostedRuntimeDriver driver = new();
        int loops = 0, updates = 0, completions = 0;
        using Timeline timeline = new(driver.Host);
        timeline.Add(() => 0, _ => { }, 1, new()
        {
            Duration = Ms(100), Iterations = 2, LoopDelay = Ms(100),
            OnUpdate = _ => updates++,
            OnComplete = () => completions++,
            OnLoop = () =>
            {
                if (++loops != 1) return;
                if (restart) timeline.Restart();
                else timeline.Pause();
            },
        }).Play();
        await driver.StartAsync();
        Assert.AreEqual(1, updates);
        await driver.AdvanceAsync(Ms(350));
        Assert.AreEqual(1, loops);
        Assert.AreEqual(1, updates, "The interrupted turn must not publish a stale update.");
        Assert.AreEqual(0, completions);
        Assert.AreEqual(restart, timeline.IsPlaying);
        Assert.AreEqual(restart ? TimeSpan.Zero : Ms(350), timeline.CurrentTime);

        timeline.Play();
        await driver.AdvanceAsync(restart ? Ms(350) : Ms(100));
        Assert.AreEqual(restart ? 2 : 1, loops);
        Assert.AreEqual(2, updates);
        Assert.AreEqual(1, completions);
    }

    [TestMethod]
    public async Task TimelineInterpolatesFiniteExtremeValuesWithExactEndpointsAndOvershoot()
    {
        await using HostedRuntimeDriver driver = new();
        const double extreme = double.MaxValue;
        double constant = 0, across = 0, reverse = 0, overshoot = 0;
        using Timeline timeline = new(driver.Host, new() { Duration = Ms(400) });
        AnimationOptions linear = new() { Duration = Ms(400) };
        AnimationOptions back = linear with { Easing = Easing.OutBack };
        timeline.Add(() => extreme, value => constant = value, extreme, back)
            .Add(() => -extreme, value => across = value, extreme, linear)
            .Add(() => extreme, value => reverse = value, -extreme, linear)
            .Add(() => -extreme, value => overshoot = value, 0, back).Play();
        await driver.StartAsync();
        Assert.AreEqual(-extreme, across);
        Assert.AreEqual(extreme, reverse);
        await driver.AdvanceAsync();
        Assert.AreEqual(-0.5, across / extreme, 1e-14);
        Assert.AreEqual(0.5, reverse / extreme, 1e-14);
        await driver.AdvanceAsync();
        Assert.AreEqual(extreme, constant, "A constant finite value stays finite when easing overshoots.");
        Assert.AreEqual(0d, across);
        Assert.AreEqual(0d, reverse);
        Assert.AreEqual(0.0876975, overshoot / extreme, 1e-14);
        await driver.AdvanceAsync();
        Assert.AreEqual(0.5, across / extreme, 1e-14);
        Assert.AreEqual(-0.5, reverse / extreme, 1e-14);
        await driver.AdvanceAsync();
        Assert.AreEqual(extreme, across);
        Assert.AreEqual(-extreme, reverse);
        Assert.AreEqual(0d, overshoot);
    }

    [TestMethod]
    public async Task TimelineRejectsInvalidAndUnrepresentablySlowRates()
    {
        await using HostedRuntimeDriver driver = new();
        foreach (double rate in new[] { 0d, -1d, double.NegativeInfinity, double.NaN, double.Epsilon })
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new Timeline(driver.Host, new() { FrameRate = rate }));
    }

    [TestMethod]
    [DataRow(double.PositiveInfinity)]
    [DataRow(double.MaxValue)]
    public async Task SlowTimelineSharesDueFramesButDoesNotInheritAnotherTimelinesRate(double fastRate)
    {
        await using HostedRuntimeDriver driver = new();
        CliRenderer host = driver.Host;
        List<TimeSpan> slowSamples = [];
        using Timeline fast = new(host, new() { FrameRate = fastRate, Duration = Ms(300) });
        using Timeline slow = new(host, new() { FrameRate = 5, Duration = Ms(800) });
        slow.Add(() => 0, _ => { }, 1, new() { Duration = Ms(800), OnUpdate = state => slowSamples.Add(state.CurrentTime) }).Play();
        fast.Play();
        await driver.StartAsync();
        await driver.AdvanceAsync();
        await driver.AdvanceAsync();
        CollectionAssert.AreEqual(new[] { Ms(100) }, slowSamples);
        await driver.AdvanceAsync();
        Assert.IsTrue(fast.IsComplete);
        Assert.IsTrue(slow.IsPlaying);
        CollectionAssert.AreEqual(new[] { Ms(100), Ms(300) }, slowSamples);
        await Idle(host);
        Assert.AreEqual(Ms(300), driver.Clock.UntilNextTimer);
        await driver.AdvanceAsync(Ms(300));
        await driver.AdvanceAsync(Ms(200));
        CollectionAssert.AreEqual(new[] { Ms(100), Ms(300), Ms(600), Ms(800) }, slowSamples);
        Assert.AreEqual(6, driver.Attempts.Count);
        Assert.IsTrue(slow.IsComplete);
        await Idle(host);
    }
}
