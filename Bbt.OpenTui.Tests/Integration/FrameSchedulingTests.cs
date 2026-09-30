using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class FrameSchedulingTests
{
    [TestMethod]
    public async Task MutationsCoalesceAtTargetRateAndStaticSceneHasNoTimer()
    {
        await using HostedRuntimeDriver driver = new();
        TextRenderable text = new(driver.Host.Context) { Content = "initial" };
        driver.Host.Root.Add(text);
        await driver.StartAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(1, driver.Frames.Count);
            Assert.AreEqual(0, driver.Clock.PendingTimers);
        });
        await driver.DispatchAsync(() => text.Content = "first");
        await driver.DispatchAsync(() => text.Content = "second");
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(99));
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(1, driver.Frames.Count);
            Assert.AreEqual("initial", driver.Host.CaptureFrame().GetText(0, 0, 7));
        });
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(1));
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(2, driver.Frames.Count);
            Assert.AreEqual("second", driver.Host.CaptureFrame().GetText(0, 0, 6));
            Assert.IsFalse(driver.Host.Context.IsDirty);
            Assert.AreEqual(0, driver.Clock.PendingTimers);
        });
        await driver.AdvanceAsync(TimeSpan.FromHours(1));
        await driver.DispatchAsync(() => Assert.AreEqual(2, driver.Frames.Count));
    }

    [TestMethod]
    public async Task CallbacksMutateBeforeLayoutAndRemovalReturnsToIdle()
    {
        await using HostedRuntimeDriver driver = new();
        TextRenderable text = new(driver.Host.Context);
        driver.Host.Root.Add(text);
        List<TimeSpan> elapsed = [];
        IDisposable? callback = null;
        callback = driver.Host.AddFrameCallback(delta =>
        {
            elapsed.Add(delta);
            text.Content = $"frame {elapsed.Count}";
            if (elapsed.Count == 3) callback!.Dispose();
        });
        await driver.StartAsync();
        await driver.AdvanceAsync();
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(250));
        await driver.DispatchAsync(() =>
        {
            CollectionAssert.AreEqual(new[] { TimeSpan.Zero, HostedRuntimeDriver.FrameInterval, TimeSpan.FromMilliseconds(250) }, elapsed);
            Assert.AreEqual("frame 3", driver.Host.CaptureFrame().GetText(0, 0, 7));
            Assert.AreEqual(0, driver.Clock.PendingTimers);
            callback.Dispose(); // Each lease can only remove its own registration once.
        });
        await driver.AdvanceAsync();
        await driver.DispatchAsync(() => Assert.AreEqual(3, driver.Frames.Count));
    }

    [TestMethod]
    public async Task PauseRetainsDirtyStateAndResumeExcludesPausedTime()
    {
        await using HostedRuntimeDriver driver = new();
        List<TimeSpan> elapsed = [];
        driver.Host.AddFrameCallback(elapsed.Add);
        await driver.StartAsync();
        await driver.AdvanceAsync();
        await driver.DispatchAsync(() =>
        {
            driver.Host.Pause();
            driver.Host.Pause();
            driver.Host.Root.Visible = false;
            Assert.AreEqual(0, driver.Clock.PendingTimers);
        });
        await driver.AdvanceAsync(TimeSpan.FromDays(1));
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(2, driver.Frames.Count);
            Assert.IsTrue(driver.Host.Context.IsDirty);
            driver.Host.Resume();
            driver.Host.Resume();
        });
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(3, driver.Frames.Count);
            Assert.AreEqual(TimeSpan.Zero, elapsed[^1]);
            Assert.IsFalse(driver.Host.Context.IsDirty);
        });
        await driver.AdvanceAsync();
        await driver.DispatchAsync(() => Assert.AreEqual(HostedRuntimeDriver.FrameInterval, elapsed[^1]));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PauseResumeInsideActiveFrameResetsNextCallbackElapsedTime(bool pauseAfterCommit)
    {
        await using HostedRuntimeDriver driver = new();
        List<TimeSpan> elapsed = [];
        TaskCompletionSource resumedFrame = new(TaskCreationOptions.RunContinuationsAsynchronously);

        void PauseAndResume()
        {
            driver.Host.Pause();
            driver.Clock.Advance(TimeSpan.FromSeconds(10));
            driver.Host.Resume();
        }

        driver.Host.AddFrameCallback(delta =>
        {
            elapsed.Add(delta);
            if (!pauseAfterCommit && elapsed.Count == 2) PauseAndResume();
        });
        driver.Host.FrameRendered += (_, frame) =>
        {
            if (pauseAfterCommit && frame.FrameId == 2) PauseAndResume();
            if (frame.FrameId == 3) resumedFrame.SetResult();
        };

        await driver.StartAsync();
        await driver.AdvanceAsync();
        await resumedFrame.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await driver.DispatchAsync(() =>
        {
            CollectionAssert.AreEqual(new[] { TimeSpan.Zero, HostedRuntimeDriver.FrameInterval, TimeSpan.Zero }, elapsed);
            Assert.AreEqual(TimeSpan.Zero, driver.Frames[^1].Elapsed);
        });
        await driver.AdvanceAsync();
        await driver.DispatchAsync(() => Assert.AreEqual(HostedRuntimeDriver.FrameInterval, elapsed[^1]));
    }

    [TestMethod]
    public async Task StartKeepsFramesLiveAndStopEndsRunWithoutDisposingTree()
    {
        await using HostedRuntimeDriver driver = new();
        await driver.StartAsync();
        await driver.DispatchAsync(driver.Host.Start);
        await driver.AdvanceAsync();
        await driver.AdvanceAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(3, driver.Frames.Count);
            driver.Host.Pause();
        });
        await driver.AdvanceAsync();
        await driver.DispatchAsync(() => Assert.AreEqual(3, driver.Frames.Count));
        await driver.DispatchAsync(driver.Host.Resume);
        await driver.DispatchAsync(() => Assert.AreEqual(4, driver.Frames.Count));
        driver.Host.Stop();
        await driver.Run!.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(0, driver.Clock.PendingTimers);
        driver.Host.Root.Visible = false;
        Assert.IsFalse(driver.Host.Root.IsDisposed);
    }

    [TestMethod]
    public async Task NodeLeasesSuspendForHiddenDetachedAncestorsAndReleaseOnDisposal()
    {
        await using HostedRuntimeDriver driver = new();
        Renderable parent = new(driver.Host.Context), child = new(driver.Host.Context);
        parent.Add(child);
        int callbacks = 0;
        IDisposable lease = child.AddFrameCallback(_ => callbacks++);
        await driver.StartAsync(); // Detached subtree cannot keep the host live.
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(0, callbacks);
            Assert.AreEqual(0, driver.Clock.PendingTimers);
            driver.Host.Root.Add(parent);
        });
        await driver.AdvanceAsync();
        await driver.DispatchAsync(() => { Assert.AreEqual(1, callbacks); parent.Visible = false; });
        await driver.AdvanceAsync(); // Paint the visibility change once.
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(1, callbacks);
            Assert.AreEqual(0, driver.Clock.PendingTimers);
            parent.Visible = true;
        });
        await driver.AdvanceAsync();
        await driver.DispatchAsync(() => { Assert.AreEqual(2, callbacks); driver.Host.Root.Remove(parent); });
        await driver.AdvanceAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(2, callbacks);
            Assert.AreEqual(0, driver.Clock.PendingTimers);
            driver.Host.Root.Add(parent);
        });
        await driver.AdvanceAsync();
        await driver.DispatchAsync(() => { Assert.AreEqual(3, callbacks); parent.Dispose(); });
        await driver.AdvanceAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(3, callbacks);
            Assert.AreEqual(0, driver.Clock.PendingTimers);
            lease.Dispose();
        });
    }

    [TestMethod]
    public async Task CallbackRemovalAndNodeDisposalDuringCallbacksSkipLaterDelivery()
    {
        await using HostedRuntimeDriver driver = new();
        Renderable node = new(driver.Host.Context);
        driver.Host.Root.Add(node);
        IDisposable? removed = null;
        driver.Host.AddFrameCallback(_ => { removed!.Dispose(); node.Dispose(); });
        removed = driver.Host.AddFrameCallback(_ => Assert.Fail("Removed callback ran."));
        node.AddFrameCallback(_ => Assert.Fail("Disposed node received a callback."));
        await driver.StartAsync();
        await driver.AdvanceAsync();
    }

    [TestMethod]
    public async Task SkippedCommitsRetainDirtyStateAndRetryOncePerInterval()
    {
        int attempts = 0;
        await using HostedRuntimeDriver driver = new((backend, force) =>
            ++attempts is 2 or 3 ? FrameStatus.Skipped : backend.RenderOnce(force));
        TextRenderable text = new(driver.Host.Context) { Content = "old" };
        driver.Host.Root.Add(text);
        await driver.StartAsync();
        await driver.DispatchAsync(() => text.Content = "new");
        for (int i = 0; i < 2; i++)
        {
            await driver.AdvanceAsync();
            await driver.DispatchAsync(() =>
            {
                Assert.IsTrue(driver.Host.Context.IsDirty);
                Assert.AreEqual(FrameStatus.Skipped, driver.Frames[^1].Status);
                Assert.AreEqual("old", driver.Host.CaptureFrame().GetText(0, 0, 3));
                Assert.AreEqual(1, driver.Clock.PendingTimers);
            });
            await driver.AdvanceAsync(TimeSpan.Zero);
        }
        await driver.AdvanceAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(4, attempts);
            Assert.AreEqual("new", driver.Host.CaptureFrame().GetText(0, 0, 3));
            Assert.IsFalse(driver.Host.Context.IsDirty);
            Assert.AreEqual(0, driver.Clock.PendingTimers);
        });
    }

    [TestMethod]
    public async Task InvalidationDuringPaintAndAfterCommitSurvivesToNextFrame()
    {
        await using HostedRuntimeDriver driver = new();
        int paints = 0;
        driver.Host.Root.BeforeRender += (_, _) =>
        {
            if (++paints == 1) driver.Host.RequestRender();
            Assert.ThrowsExactly<InvalidOperationException>(() => driver.Host.Root.Visible = false);
        };
        driver.Host.FrameRendered += (_, frame) => { if (frame.FrameId == 2) driver.Host.RequestRender(); };
        await driver.StartAsync();
        await driver.AdvanceAsync();
        await driver.AdvanceAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(3, paints);
            Assert.IsFalse(driver.Host.Context.IsDirty);
            Assert.AreEqual(0, driver.Clock.PendingTimers);
        });
    }

    [TestMethod]
    public async Task OneShotAndLiveTransitionsDoNotLoseDirtyWorkOrDuplicateQueuedTicks()
    {
        await using HostedRuntimeDriver driver = new();
        await driver.StartAsync();
        await driver.DispatchAsync(() =>
        {
            driver.Host.RequestRender(); // One-shot timer.
            IDisposable first = driver.Host.RequestLive(), second = driver.Host.RequestLive();
            first.Dispose();
            first.Dispose();
            driver.Clock.Advance(HostedRuntimeDriver.FrameInterval); // Timer queues a tick behind this callback.
            second.Dispose(); // Dirty work must survive the last live release.
        });
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(2, driver.Frames.Count);
            Assert.AreEqual(0, driver.Clock.PendingTimers);
            IDisposable live = driver.Host.RequestLive();
            driver.Clock.Advance(HostedRuntimeDriver.FrameInterval);
            live.Dispose(); // Cancels this clean continuous tick.
            driver.Host.RequestRender(); // Queues a new generation at the same timestamp.
        });
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(3, driver.Frames.Count);
            Assert.AreEqual(0, driver.Clock.PendingTimers);
        });
        await driver.AdvanceAsync();
        await driver.DispatchAsync(() => Assert.AreEqual(3, driver.Frames.Count));
    }

    [TestMethod]
    public async Task FrameCallbacksAreSerializedWithPaintAndPostedMutations()
    {
        await using HostedRuntimeDriver driver = new();
        TextRenderable text = new(driver.Host.Context) { Content = "old" };
        driver.Host.Root.Add(text);
        using ManualResetEventSlim entered = new(), release = new();
        driver.Host.Root.BeforeRender += (_, _) =>
        {
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
        };
        Task run = driver.Host.RunAsync();
        Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10)));
        Task mutation = driver.Host.InvokeAsync(() => text.Content = "new");
        Assert.IsFalse(mutation.IsCompleted);
        release.Set();
        await mutation.WaitAsync(TimeSpan.FromSeconds(10));
        await driver.AdvanceAsync();
        await driver.DispatchAsync(() => Assert.AreEqual("new", driver.Host.CaptureFrame().GetText(0, 0, 3)));
        driver.Host.Stop();
        await run.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [TestMethod]
    public async Task CallbackFailureStopsHostAndReleasesTimersAndHostLeases()
    {
        ManualTimeProvider clock = new();
        using RenderContext context = new();
        using Renderer backend = new(10, 2);
        await using CliRenderer host = new(backend, context, new() { TimeProvider = clock });
        IDisposable registration = host.AddFrameCallback(_ => throw new IOException("animation failed"));
        await Assert.ThrowsExactlyAsync<IOException>(() => host.RunAsync().WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.AreEqual(0, clock.PendingTimers);
        Assert.IsFalse(context.HasLiveUpdates);
        registration.Dispose();
        context.Render(backend); // Synchronous headless rendering remains available after shutdown.
    }

    [TestMethod]
    public async Task SkippedInitialCommitAndInvalidationInsideCommitBothScheduleRetries()
    {
        HostedRuntimeDriver? driver = null;
        int attempts = 0;
        await using (driver = new((backend, force) =>
        {
            if (++attempts == 1) return FrameStatus.Skipped;
            FrameStatus status = backend.RenderOnce(force);
            if (attempts == 2) driver!.Host.RequestRender();
            return status;
        }))
        {
            await driver.StartAsync();
            await driver.DispatchAsync(() => Assert.IsTrue(driver.Host.Context.IsDirty));
            await driver.AdvanceAsync();
            await driver.DispatchAsync(() => Assert.IsTrue(driver.Host.Context.IsDirty));
            await driver.AdvanceAsync();
            await driver.DispatchAsync(() =>
            {
                Assert.AreEqual(3, attempts);
                Assert.IsFalse(driver.Host.Context.IsDirty);
                Assert.AreEqual(0, driver.Clock.PendingTimers);
            });
        }
    }

    [TestMethod]
    public async Task PauseCancelsAlreadyQueuedTickWithoutLosingDirtyState()
    {
        await using HostedRuntimeDriver driver = new();
        await driver.StartAsync();
        await driver.DispatchAsync(() =>
        {
            driver.Host.RequestRender();
            driver.Clock.Advance(HostedRuntimeDriver.FrameInterval);
            driver.Host.Pause();
        });
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(1, driver.Frames.Count);
            Assert.IsTrue(driver.Host.Context.IsDirty);
            driver.Host.Resume();
        });
        await driver.DispatchAsync(() => Assert.AreEqual(2, driver.Frames.Count));
    }

    [TestMethod]
    public async Task HostLeasesEndWithRunWhileBorrowedNodeLeasesSurviveForNextHost()
    {
        using RenderContext context = new();
        using Renderer backend = new(10, 2);
        ManualTimeProvider clock = new();
        int callbacks = 0;
        IDisposable nodeLease = context.Root.AddFrameCallback(_ => callbacks++);
        await using CliRenderer first = new(backend, context, new() { TimeProvider = clock });
        IDisposable hostLease = first.RequestLive();
        Task firstRun = first.RunAsync();
        await first.InvokeAsync(() => { }).WaitAsync(TimeSpan.FromSeconds(10));
        first.Stop();
        await firstRun.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(1, callbacks);
        Assert.AreEqual(0, clock.PendingTimers);
        hostLease.Dispose();

        await using CliRenderer second = new(backend, context, new() { TimeProvider = clock });
        Task secondRun = second.RunAsync();
        await first.DisposeAsync(); // Old host disposal must not touch a context now executing elsewhere.
        await second.InvokeAsync(() =>
        {
            Assert.AreEqual(2, callbacks);
            nodeLease.Dispose();
        }).WaitAsync(TimeSpan.FromSeconds(10));
        await second.InvokeAsync(() => Assert.AreEqual(0, clock.PendingTimers)).WaitAsync(TimeSpan.FromSeconds(10));
        second.Stop();
        await secondRun.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
