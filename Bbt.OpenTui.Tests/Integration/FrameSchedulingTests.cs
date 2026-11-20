using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Interop;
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
            // Pause+resume still abandons an in-flight attempt. It has no commit id.
            if (frame.FrameId == (pauseAfterCommit ? 3 : 2) && elapsed.Count == 3) resumedFrame.SetResult();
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
        await driver.StopAsync();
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
    public async Task SkippedCommitRetainsDirtyStateAndRetriesOnDeliveryAtTargetRate()
    {
        bool blocked = false;
        await using HostedRuntimeDriver driver = new(output: SessionOutput.ToWriter(bytes => blocked ? 0 : bytes.Length),
            sessionOptions: new() { ChunkSize = 4096, MaxBytes = 8192, ControlCapacity = 4096 });
        NativeSession session = driver.Host.Context.Session;
        TextRenderable text = new(driver.Host.Context) { Content = "old" };
        driver.Host.Root.Add(text);
        await driver.StartAsync();
        await driver.DispatchAsync(() =>
        {
            blocked = true;
            session.Write(new byte[(int)session.WriteLimit]);
            text.Content = "new";
        });
        await driver.AdvanceAsync();
        await driver.AdvanceAsync(TimeSpan.FromHours(1));
        await driver.DispatchAsync(() =>
        {
            Assert.IsTrue(driver.Host.Context.IsDirty);
            Assert.AreEqual(2, driver.Attempts.Count);
            Assert.AreEqual(FrameStatus.Skipped, driver.Attempts[^1].Status);
            Assert.AreEqual(1, driver.Frames.Count);
            Assert.AreEqual("old", driver.Host.CaptureFrame().GetText(0, 0, 3));
            Assert.AreEqual(0, driver.Clock.PendingTimers);
            blocked = false;
            session.NotifyWritable();
        });
        await driver.AdvanceAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(3, driver.Attempts.Count);
            Assert.AreEqual("new", driver.Host.CaptureFrame().GetText(0, 0, 3));
            Assert.IsFalse(driver.Host.Context.IsDirty);
            Assert.AreEqual(0, driver.Clock.PendingTimers);
        });
    }

    [TestMethod]
    public async Task InvalidationDuringPreparationAndAfterPresentationSurvivesToNextFrame()
    {
        await using HostedRuntimeDriver driver = new();
        int updates = 0;
        driver.Host.Root.Add(new UpdateProbe(driver.Host.Context, () => { if (++updates == 1) driver.Host.RequestRender(); }));
        driver.Host.FrameRendered += (_, frame) => { if (frame.FrameId == 2) driver.Host.RequestRender(); };
        await driver.StartAsync();
        await driver.AdvanceAsync();
        await driver.AdvanceAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(3, updates);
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
    public async Task NativePreparationAndPostedMutationsShareTheResourceOwner()
    {
        await using HostedRuntimeDriver driver = new();
        TextRenderable text = new(driver.Host.Context) { Content = "old" };
        driver.Host.Root.Add(text);
        using ManualResetEventSlim entered = new(), release = new();
        driver.Host.Root.Add(new UpdateProbe(driver.Host.Context, () =>
        {
            Assert.IsTrue(driver.Host.Context.ResourceContext.CheckAccess());
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
        }));
        _ = driver.RunAsync();
        Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10)));
        Task mutation = driver.Host.InvokeAsync(() => text.Content = "new");
        Assert.IsFalse(mutation.IsCompleted);
        release.Set();
        await mutation.WaitAsync(TimeSpan.FromSeconds(10));
        await driver.AdvanceAsync();
        await driver.DispatchAsync(() => Assert.AreEqual("new", driver.Host.CaptureFrame().GetText(0, 0, 3)));
        await driver.StopAsync();
    }

    [TestMethod]
    public async Task CallbackFailureStopsHostAndReleasesTimersAndHostLeases()
    {
        ManualTimeProvider clock = new();
        using RenderContext context = new();
        using Renderer backend = new(context.Session);
        await using CliRenderer host = new(backend, context, new() { TimeProvider = clock });
        IDisposable registration = host.AddFrameCallback(_ => throw new IOException("animation failed"));
        await Assert.ThrowsExactlyAsync<IOException>(() => host.RunAsync().WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.AreEqual(0, clock.PendingTimers);
        Assert.IsFalse(context.HasLiveUpdates);
        registration.Dispose();
        context.Render(backend); // Synchronous headless rendering remains available after shutdown.
    }

    [TestMethod]
    public async Task SkippedInitialCommitAndInvalidationDuringAttemptObservationScheduleRetries()
    {
        bool blocked = true;
        await using HostedRuntimeDriver driver = new(output: SessionOutput.ToWriter(bytes => blocked ? 0 : bytes.Length),
            sessionOptions: new() { ChunkSize = 4096, MaxBytes = 8192, ControlCapacity = 4096 });
        NativeSession session = driver.Host.Context.Session;
        session.Write(new byte[(int)session.WriteLimit]);
        driver.Host.FrameAttempted += (_, frame) =>
        {
            if (frame.FrameId == 2) driver.Host.RequestRender();
        };
        await driver.StartAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.IsTrue(driver.Host.Context.IsDirty);
            Assert.AreEqual(FrameStatus.Skipped, driver.Attempts.Single().Status);
            blocked = false;
            session.NotifyWritable();
        });
        await driver.AdvanceAsync();
        await driver.DispatchAsync(() => Assert.IsTrue(driver.Host.Context.IsDirty));
        await driver.AdvanceAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(3, driver.Attempts.Count);
            Assert.IsFalse(driver.Host.Context.IsDirty);
            Assert.AreEqual(0, driver.Clock.PendingTimers);
        });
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
        using Renderer backend = new(context.Session);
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

    [TestMethod]
    public async Task SameBorderedTreePresentsHelloThenReadyAndUnchangedFrameEmitsNoBytes()
    {
        await using HostedRuntimeDriver driver = new(14, 4);
        var scene = driver.Host.Context;
        BoxRenderable panel = new(scene) { Border = BorderSides.All, Layout = new() { Width = 12, Height = 3 } };
        TextRenderable label = new(scene) { Content = "Hello" };
        panel.Add(label);
        scene.Root.Add(panel);
        await driver.StartAsync();
        var hello = await driver.CaptureAsync();
        Assert.AreEqual("┌", hello[0, 0].Text);
        Assert.AreEqual("Hello", hello.GetText(1, 1, 5));
        CollectionAssert.Contains(scene.Session.TakeMemoryOutput(), (byte)'H');
        await driver.DispatchAsync(() => label.Content = "Ready");
        await driver.AdvanceAsync();
        Assert.AreEqual("Ready", (await driver.CaptureAsync()).GetText(1, 1, 5));
        Assert.AreSame(label, panel.Children.Single());
        Assert.AreSame(panel, scene.Root.Children.Single());
        // The ANSI diff need not repeat the unchanged 'e' at its old position.
        Assert.IsTrue(scene.Session.TakeMemoryOutput().Length > 0);
        await driver.DispatchAsync(driver.Host.RequestRender);
        await driver.AdvanceAsync();
        Assert.AreEqual(3, driver.Frames.Count);
        Assert.AreEqual(0, scene.Session.TakeMemoryOutput().Length);
        Assert.IsTrue((await driver.StateAsync()).IsIdle);
    }

    [TestMethod]
    public async Task PendingPresentationKeepsDirtyWorkAndDoesNotWaitForLaterOutput()
    {
        bool writable = true;
        int writes = 0;
        byte[] later = [0xFE, 0xFE, 0xFE];
        await using HostedRuntimeDriver driver = new(output: SessionOutput.ToWriter(bytes =>
        {
            writes++;
            return writable && !bytes.SequenceEqual(later) ? bytes.Length : 0;
        }));
        var scene = driver.Host.Context;
        var session = scene.Session;
        TextRenderable label = new(scene) { Content = "old" };
        scene.Root.Add(label);
        await driver.StartAsync();
        driver.Host.FrameAttempted += (_, frame) =>
        {
            if (frame.FrameId == 2) session.Write(later);
        };
        await driver.DispatchAsync(() => { writable = false; label.Content = "one"; });
        await driver.AdvanceAsync();
        int blockedWrites = writes;
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(FrameStatus.Pending, driver.Attempts[^1].Status);
            Assert.AreEqual(1, driver.Frames.Count);
            Assert.AreEqual("old", driver.Host.CaptureFrame().GetText(0, 0, 3));
            Assert.IsTrue(scene.IsDirty);
            label.Content = "two";
            driver.Host.Pause();
        });
        await driver.AdvanceAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(blockedWrites, writes);
        await driver.DispatchAsync(() => { writable = true; session.NotifyWritable(); });
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(SessionPumpStatus.OutputPending, session.Control(state => state.LastPump).Status);
            Assert.AreEqual(2, driver.Frames.Count);
            Assert.AreEqual(2L, driver.Frames[^1].FrameId);
            Assert.AreEqual(FrameStatus.Rendered, driver.Frames[^1].Status);
            Assert.AreEqual("one", driver.Host.CaptureFrame().GetText(0, 0, 3));
            Assert.IsTrue(scene.IsDirty);
            Assert.AreEqual(0, driver.Clock.PendingTimers);
            later = []; // Let the trailing blocked packet drain on the next accepted turn.
            session.NotifyWritable();
            driver.Host.Resume();
        });
        Assert.AreEqual("two", (await driver.CaptureAsync()).GetText(0, 0, 3));
        Assert.IsFalse(scene.IsDirty);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PauseOrStopDuringNativeUpdateCancelsAndRetainsMutation(bool stop)
    {
        await using HostedRuntimeDriver driver = new();
        var host = driver.Host;
        var scene = host.Context;
        TextRenderable text = new(scene) { Content = "old" };
        bool interrupt = false;
        scene.Root.Add(text);
        scene.Root.Add(new UpdateProbe(scene, () =>
        {
            Assert.IsTrue(host.CheckAccess());
            Assert.ThrowsExactly<InvalidOperationException>(() => scene.Render());
            Assert.ThrowsExactly<InvalidOperationException>(() => scene.Session.BeginFrame());
            Assert.ThrowsExactly<InvalidOperationException>(scene.MeasureLayout);
            if (!interrupt) return;
            interrupt = false;
            text.Content = "new";
            if (stop) host.Stop(); else host.Pause();
        }));
        await driver.StartAsync();
        await driver.DispatchAsync(() => { interrupt = true; host.RequestRender(); });
        await driver.AdvanceAsync();
        Assert.AreEqual(1, driver.Attempts.Count);
        Assert.IsTrue(scene.IsDirty);
        Assert.AreEqual(1UL, scene.Session.RendererState.PresentedFrames);
        if (stop)
        {
            await driver.StopAsync();
            Assert.AreEqual("new", (await scene.Render().Presentation)!.GetText(0, 0, 3));
        }
        else
        {
            await driver.DispatchAsync(host.Resume);
            await driver.AdvanceAsync();
            Assert.AreEqual("new", (await driver.CaptureAsync()).GetText(0, 0, 3));
        }
        Assert.IsFalse(scene.IsDirty);
    }

    [TestMethod]
    public async Task FailedCommitIsObservedButNotPresentedOrRetried()
    {
        await using HostedRuntimeDriver driver = new(80, 2,
            sessionOptions: new() { ChunkSize = 64, MaxBytes = 64, SpanCapacity = 2, ControlCapacity = 0 });
        var scene = driver.Host.Context;
        scene.Root.Add(new TextRenderable(scene) { Content = new string('X', 80) });
        _ = driver.RunAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(driver.JoinAsync);
        Assert.AreEqual(FrameStatus.Failed, driver.Attempts.Single().Status);
        Assert.AreEqual(0, driver.Frames.Count);
        Assert.IsTrue(scene.IsDirty);
        Assert.AreEqual(0, driver.Clock.PendingTimers);
    }

    [TestMethod]
    public async Task NativeRequestLimitStopsAndReleasesHostForRecovery()
    {
        ManualTimeProvider clock = new();
        using RenderContext scene = new(10, 2);
        using Renderer renderer = new(scene.Session);
        await using CliRenderer host = new(renderer, scene, new() { TimeProvider = clock, MaxHostRequests = 1 });
        await using CliRenderer otherHost = new(renderer, scene);
        int updates = 0;
        scene.Root.Add(new UpdateProbe(scene, () => updates++));
        scene.Root.Add(new UpdateProbe(scene, () => updates++));
        // Hold the canonical owner to test reservation before either host can initialize.
        using ManualResetEventSlim release = new();
        Task held = scene.ResourceContext.InvokeAsync(() => Assert.IsTrue(release.Wait(TimeSpan.FromSeconds(10))));
        Task run;
        try
        {
            run = host.RunAsync();
            Assert.ThrowsExactly<InvalidOperationException>(() => otherHost.RunAsync());
        }
        finally { release.Set(); }
        await held;
        var failure = await Assert.ThrowsExactlyAsync<NativeException>(() => run.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.AreEqual(NativeConstants.OT_FRAME_REQUEST_LIMIT, failure.Error.Status);
        Assert.AreEqual(1, updates);
        Assert.AreEqual(0UL, scene.Session.RendererState.PresentedFrames);
        Assert.IsTrue(scene.IsDirty);
        Assert.IsNotNull(await scene.Render().Presentation);
        Assert.AreEqual(3, updates);
        Assert.IsFalse(scene.IsDirty);
    }

    [TestMethod]
    public async Task StreamFlushIsOffOwnerAndPresentationIsOnOwner()
    {
        using GatedStream stream = new();
        await using HostedRuntimeDriver driver = new(output: SessionOutput.ToStream(stream));
        var scene = driver.Host.Context;
        stream.OnIo = () => Assert.IsFalse(scene.ResourceContext.CheckAccess());
        var presented = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.Host.FrameRendered += (_, _) =>
        {
            Assert.IsTrue(scene.ResourceContext.CheckAccess());
            presented.TrySetResult();
        };
        scene.Root.Add(new TextRenderable(scene) { Content = "stream" });
        try
        {
            await driver.StartAsync();
            await stream.FlushEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await driver.DispatchAsync(() =>
            {
                Assert.AreEqual(FrameStatus.Pending, driver.Attempts.Single().Status);
                Assert.AreEqual(0, driver.Frames.Count);
                Assert.IsTrue(scene.IsDirty);
                Assert.AreEqual(0, driver.Clock.PendingTimers);
            });
        }
        finally { stream.AllowFlush.TrySetResult(); }
        await presented.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual("stream", (await driver.CaptureAsync()).GetText(0, 0, 6));
        Assert.IsTrue((await driver.StateAsync()).IsIdle);
    }

    [TestMethod]
    public async Task StopDiscardsQueuedInvocationsWithoutRecursivelyPumpingTheOwner()
    {
        await using HostedRuntimeDriver driver = new();
        await driver.StartAsync();
        using ManualResetEventSlim entered = new(), release = new();
        Task active = driver.Host.InvokeAsync(() => { entered.Set(); Assert.IsTrue(release.Wait(TimeSpan.FromSeconds(10))); });
        Task discarded;
        try
        {
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10)));
            discarded = driver.Host.InvokeAsync(() => Assert.Fail("A discarded invocation ran."));
            driver.Host.Stop();
            Assert.IsFalse(discarded.IsCompleted);
        }
        finally { release.Set(); }
        await active.WaitAsync(TimeSpan.FromSeconds(10));
        await driver.JoinAsync();
        Assert.IsTrue(discarded.IsCanceled);
        try { await discarded.WaitAsync(TimeSpan.FromSeconds(10)); }
        catch (OperationCanceledException) { }
    }

    private sealed class GatedStream : MemoryStream
    {
        internal Action? OnIo;
        internal readonly TaskCompletionSource FlushEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource AllowFlush = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            OnIo?.Invoke();
            return base.WriteAsync(buffer, cancellationToken);
        }

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            OnIo?.Invoke();
            FlushEntered.TrySetResult();
            return AllowFlush.Task;
        }
    }

    private sealed class UpdateProbe : Renderable
    {
        private readonly Action update;
        internal UpdateProbe(RenderContext context, Action update) : base(context)
        { this.update = update; RegisterLifecycle(); }
        protected override void OnLifecyclePass() => update();
    }
}
