using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Input;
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
        Assert.IsFalse(context.Read(() => context.HasLiveUpdatesFor(host)));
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

        await using CliRenderer second = new(backend, context, new() { TimeProvider = clock }), third = new(backend, context);
        Task secondRun = second.RunAsync();
        Assert.ThrowsExactly<InvalidOperationException>(() => third.RunAsync());
        await first.DisposeAsync(); // Old host disposal must not touch a context now executing elsewhere.
        Assert.ThrowsExactly<InvalidOperationException>(() => third.RunAsync());
        Assert.ThrowsExactly<InvalidOperationException>(context.Dispose);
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
    public async Task TerminalControlsStayBehindAnUnacknowledgedCopiedPrefix()
    {
        using GatedStream stream = new() { HoldFlush = false };
        await using HostedRuntimeDriver driver = new(terminal: true, output: SessionOutput.ToStream(stream));
        CliRenderer host = driver.Host;
        NativeSession session = host.Context.Session;
        TimeSpan timeout = TimeSpan.FromSeconds(10);
        await driver.StartAsync();
        await session.TerminalReady.WaitAsync(timeout);
        await driver.DispatchAsync(host.Pause);
        await driver.InputAsync("\x1b]7501;?\a\x1b[?1;2c");
        await session.WaitForOutputIdleAsync().WaitAsync(timeout);
        int start = checked((int)stream.Length);
        try
        {
            stream.HoldFlush = true;
            await driver.DispatchAsync(() => session.Write("copied-prefix"u8));
            await stream.FlushEntered.Task.WaitAsync(timeout);
            await driver.DispatchAsync(() =>
            {
                host.SetTerminalTitle("title");
                host.ResetTerminalBackground();
                Assert.IsTrue(host.SetProgramStatus(new(ProgramState.Done)));
                session.Write("suffix"u8);
            });
            CollectionAssert.AreEqual("copied-prefix"u8.ToArray(), stream.ToArray()[start..]);
        }
        finally
        {
            stream.HoldFlush = false;
            stream.AllowFlush.TrySetResult();
        }
        await session.WaitForOutputIdleAsync().WaitAsync(timeout);
        CollectionAssert.AreEqual("copied-prefix\x1b]0;title\a\x1b]111\a\x1b]7501;state=done\x1b\\suffix"u8.ToArray(), stream.ToArray()[start..]);
    }

    [TestMethod]
    public async Task PaletteQueryWaitsBehindCopiedOutputAndTimesOutOnlyAfterDelivery()
    {
        using GatedStream stream = new() { HoldFlush = false };
        await using HostedRuntimeDriver driver = new(terminal: true, output: SessionOutput.ToStream(stream));
        CliRenderer host = driver.Host;
        NativeSession session = host.Context.Session;
        TimeSpan timeout = TimeSpan.FromSeconds(10);
        await driver.StartAsync();
        await session.TerminalReady.WaitAsync(timeout);
        await driver.DispatchAsync(host.Pause);
        await driver.InputAsync("\x1b[?1;2c\x1b[4;480;800t");
        await session.WaitForOutputIdleAsync().WaitAsync(timeout);
        int start = checked((int)stream.Length);
        Task<TerminalPalette> pending = null!;
        try
        {
            stream.HoldFlush = true;
            await driver.DispatchAsync(() => session.Write("copied-prefix"u8));
            await stream.FlushEntered.Task.WaitAsync(timeout);
            await driver.DispatchAsync(() => pending = host.GetPaletteAsync(1));
            await driver.AdvanceAsync(TimeSpan.FromSeconds(6));
            Assert.IsFalse(pending.IsCompleted);
            CollectionAssert.AreEqual("copied-prefix"u8.ToArray(), stream.ToArray()[start..]);
        }
        finally
        {
            stream.HoldFlush = false;
            stream.AllowFlush.TrySetResult();
        }
        await session.WaitForOutputIdleAsync().WaitAsync(timeout);
        _ = await driver.StateAsync();
        StringAssert.StartsWith(System.Text.Encoding.ASCII.GetString(stream.ToArray()[start..]), "copied-prefix\x1b]4;0;?\a");
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(300));
        Assert.IsNull((await pending.WaitAsync(timeout)).Palette.Single());
    }

    [TestMethod]
    public async Task QueuedTerminalFrameObservesOutputLossBeforeTryingToPaint()
    {
        bool fail = false;
        HostedRuntimeDriver driver = new(terminal: true, output: SessionOutput.ToWriter(bytes => fail ? -1 : bytes.Length));
        NativeException? expected = null;
        try
        {
            CliRenderer host = driver.Host;
            NativeSession session = host.Context.Session;
            TextRenderable text = new(host.Context) { Content = "before" };
            host.Root.Add(text);
            await driver.StartAsync();
            await driver.InputAsync("\x1b[?1;2c");
            await host.InvokeAsync(() =>
            {
                text.Content = "after";
                driver.Clock.Advance(HostedRuntimeDriver.FrameInterval); // Queue the frame first.
                session.Write("not delivered"u8);
                fail = true;
                expected = Assert.ThrowsExactly<NativeException>(() => session.Pump()); // Progress callback queues after the frame.
            });
            NativeException actual = await Assert.ThrowsExactlyAsync<NativeException>(driver.JoinAsync);
            Assert.AreSame(expected, actual);
            Assert.AreEqual(NativeConstants.OT_OUTPUT_FAILED, actual.Error.Status);
            Assert.AreEqual(1, driver.Frames.Count);
        }
        finally
        {
            try { await driver.DisposeAsync(); }
            catch (AggregateException errors) when (expected is not null)
            {
                // The headless writer is not a process-terminal transport; its failed
                // restoration pump is reported separately from the run's primary error.
                Assert.AreSame(expected, errors.InnerExceptions[0]);
                Assert.IsTrue(errors.InnerExceptions.Skip(1).All(error => error is NativeException { Error.Status: NativeConstants.OT_OUTPUT_FAILED }));
            }
        }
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
        internal volatile bool HoldFlush = true;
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
            if (!HoldFlush) return Task.CompletedTask;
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

    [TestMethod]
    public async Task CaptureReleasedInUpdateUsesLatestExclusionWithoutExtraFrame()
    {
        await using HostedRuntimeDriver driver = new();
        RenderContext scene = driver.Host.Context;
        bool release = false;
        UpdateProbe? capture = null;
        capture = new(scene, () =>
        {
            if (!release) return;
            release = false;
            capture!.Visible = false;
            capture.Visible = true;
        }) { Layout = new() { Width = 4, Height = 1 } };
        scene.Root.Add(capture);
        await driver.StartAsync();
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Drag, 0, 0, MouseButton.Left));
        Assert.AreSame(capture, scene.Captured);
        await driver.DispatchAsync(() => { release = true; capture.RequestRender(); });
        Assert.AreEqual(1, await driver.RunUntilIdleAsync());
        Assert.IsNull(scene.Captured);
        Assert.AreSame(capture, scene.HitTest(new(0, 0)));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task FailureOnlySuppressesUndeliveredFrames(bool failAfterEndpoint)
    {
        const byte fail = 0xFE;
        int rejected = 0;
        using RenderContext scene = new(new NativeSession(10, 2, SessionOutput.ToWriter(bytes =>
        {
            if (bytes[0] == fail) { rejected++; return -1; }
            return bytes.Length;
        }), new() { DrainMaxBytes = 1 }));
        using Renderer renderer = new(scene.Session);
        await using CliRenderer host = new(renderer, scene);
        scene.Root.Add(new TextRenderable(scene) { Content = "one" });
        List<long> events = [];
        host.Resized += (_, _) => scene.Session.Write([failAfterEndpoint ? (byte)0xCE : fail]);
        if (failAfterEndpoint) host.FrameAttempted += (_, _) => scene.Session.Write([fail]);
        host.FrameRendered += (_, frame) =>
        {
            Assert.AreEqual("one", host.CaptureFrame().GetText(0, 0, 3));
            events.Add(frame.FrameId);
        };
        try
        {
            var error = await Assert.ThrowsExactlyAsync<NativeException>(() => host.RunAsync().WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.AreEqual(NativeConstants.OT_OUTPUT_FAILED, error.Error.Status);
            Assert.AreEqual(1, rejected);
            Assert.AreEqual(failAfterEndpoint ? 1UL : 0UL, scene.Session.RendererState.PresentedFrames);
            CollectionAssert.AreEqual(failAfterEndpoint ? new long[] { 1 } : [], events);
        }
        finally { scene.Session.CancelTransport(); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PendingResizeCoalescesAndAppliesWhilePausedOrIsDiscardedOnStop(bool stop)
    {
        bool writable = false;
        await using HostedRuntimeDriver driver = new(output: SessionOutput.ToWriter(bytes => writable ? bytes.Length : 0));
        var scene = driver.Host.Context;
        List<string> events = [];
        TaskCompletionSource resized = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource presented = new(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.Host.Resized += (_, size) =>
        {
            events.Add($"resize:{size.Width}");
            if (size.Width != 20) resized.TrySetResult();
        };
        driver.Host.FrameRendered += (_, _) =>
        {
            int width = driver.Host.CaptureFrame().Width;
            events.Add($"frame:{width}");
            if (width != 20) presented.TrySetResult();
        };
        scene.Root.Add(new TextRenderable(scene) { Content = "one" });
        try
        {
            await driver.StartAsync();
            await driver.ResizeAsync(21, 4);
            await driver.ResizeAsync(23, 5);
            await driver.DispatchAsync(driver.Host.Pause);
            Assert.AreEqual(20, scene.Session.RendererState.Width);
            CollectionAssert.AreEqual(new[] { "resize:20" }, events);
            Assert.AreEqual(0, driver.Clock.PendingTimers);
            if (stop) await driver.StopAsync();
            if (stop)
            {
                TaskCompletionSource delivered = new(TaskCreationOptions.RunContinuationsAsynchronously);
                Action observe = () => { if (!scene.Session.RendererState.FramePending) delivered.TrySetResult(); };
                await scene.ResourceContext.InvokeAsync(() =>
                {
                    scene.Session.ObserveOutput(observe);
                    writable = true;
                    scene.Session.NotifyWritable();
                });
                await delivered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await scene.ResourceContext.InvokeAsync(() => scene.Session.ObserveOutput(null));
                GC.KeepAlive(observe);
                Assert.AreEqual(20, scene.Session.CaptureFrame().Width);
                Assert.AreEqual(20, scene.Session.RendererState.Width);
                CollectionAssert.AreEqual(new[] { "resize:20" }, events);
            }
            else
            {
                await scene.ResourceContext.InvokeAsync(() => { writable = true; scene.Session.NotifyWritable(); });
                await resized.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await driver.DispatchAsync(() => Assert.AreEqual(23, scene.Session.RendererState.Width));
                CollectionAssert.AreEqual(new[] { "resize:20", "frame:20", "resize:23" }, events);
                Assert.AreEqual(0, driver.Clock.PendingTimers);
                await driver.DispatchAsync(driver.Host.Resume);
                await driver.AdvanceAsync();
                await presented.Task.WaitAsync(TimeSpan.FromSeconds(10));
                CollectionAssert.AreEqual(new[] { "resize:20", "frame:20", "resize:23", "frame:23" }, events);
            }
        }
        finally
        {
            await scene.ResourceContext.InvokeAsync(() => { writable = true; scene.Session.NotifyWritable(); });
        }
    }

    [TestMethod]
    public async Task ResizeWaitsForHostedPresentationPublication()
    {
        bool writable = false;
        await using HostedRuntimeDriver driver = new(output: SessionOutput.ToWriter(bytes => writable ? bytes.Length : 0));
        var scene = driver.Host.Context;
        var session = scene.Session;
        Renderable node = new(scene) { Layout = new() { Width = 4, Height = 1 } };
        scene.Root.Add(node);
        List<string> events = [];
        TaskCompletionSource resized = new(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.Host.Resized += (_, size) =>
        {
            events.Add($"resize:{size.Width}");
            if (size.Width != 20) resized.TrySetResult();
        };
        driver.Host.FrameRendered += (_, _) =>
        {
            RecordPresentation("first");
            driver.Host.Resize(25, 4);
        };
        driver.Host.FrameRendered += (_, _) => RecordPresentation("second");
        try
        {
            await driver.StartAsync();
            Assert.IsTrue(session.RendererState.FramePending);
            await driver.ResizeAsync(21, 4);
            await driver.DispatchAsync(() =>
            {
                writable = true;
                session.NotifyWritable();
                // The tiny frame drains in one turn. This resize is queued after the drain
                // but before the output pulse it posts, which has not published the frame yet.
                driver.Host.Post(() =>
                {
                    Assert.IsFalse(session.RendererState.FramePending);
                    Assert.AreEqual(0, driver.Frames.Count);
                    driver.Host.Resize(23, 4);
                });
            });
            await resized.Task.WaitAsync(TimeSpan.FromSeconds(10));
            CollectionAssert.AreEqual(new[] { "resize:20", "first:20:20:True", "second:20:20:True", "resize:25" }, events);
            Assert.AreEqual(25, session.RendererState.Width);
        }
        finally { await scene.ResourceContext.InvokeAsync(() => { writable = true; session.NotifyWritable(); }); }

        void RecordPresentation(string subscriber) => events.Add(
            $"{subscriber}:{driver.Host.CaptureFrame().Width}:{session.RendererState.Width}:{ReferenceEquals(node, scene.HitTest(new(0, 0)))}");
    }

    [TestMethod]
    public async Task ResizeBehindAnExternalFrameAppliesBeforeTheFirstHostedAttempt()
    {
        bool writable = false;
        await using HostedRuntimeDriver driver = new(output: SessionOutput.ToWriter(bytes => writable ? bytes.Length : 0));
        var scene = driver.Host.Context;
        var session = scene.Session;
        scene.Root.Add(new TextRenderable(scene) { Content = "one" });
        FrameSubmission external = scene.Render();
        Assert.AreEqual(FrameStatus.Pending, external.Status);
        List<string> events = [];
        TaskCompletionSource rendered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.Host.Resized += (_, size) => events.Add($"resize:{size.Width}");
        driver.Host.FrameRendered += (_, _) =>
        {
            events.Add($"frame:{driver.Host.CaptureFrame().Width}");
            rendered.TrySetResult();
        };
        try
        {
            await driver.StartAsync();
            Assert.AreEqual(0, driver.Attempts.Count);
            await driver.ResizeAsync(21, 4);
            await driver.ResizeAsync(23, 4);
            await driver.DispatchAsync(() => { writable = true; session.NotifyWritable(); });
            Assert.AreEqual(20, (await external.Presentation.WaitAsync(TimeSpan.FromSeconds(10)))!.Width);
            await rendered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            CollectionAssert.AreEqual(new[] { "resize:20", "resize:23", "frame:23" }, events);
            Assert.AreEqual(2UL, session.RendererState.PresentedFrames);
        }
        finally { await scene.ResourceContext.InvokeAsync(() => { writable = true; session.NotifyWritable(); }); }
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public async Task ResizeDuringNativeUpdateWaitsForPreparation(bool pause, bool stop)
    {
        await using HostedRuntimeDriver driver = new();
        var scene = driver.Host.Context;
        var session = scene.Session;
        bool updated = false;
        scene.Root.Add(new UpdateProbe(scene, () =>
        {
            if (updated) return;
            updated = true;
            driver.Host.Resize(21, 4);
            driver.Host.Resize(23, 5);
            Assert.AreEqual(20, session.RendererState.Width);
            if (pause) driver.Host.Pause();
            if (stop) driver.Host.Stop();
        }));
        List<string> events = [];
        driver.Host.Resized += (_, size) => events.Add($"resize:{size.Width}");
        driver.Host.FrameRendered += (_, _) => events.Add($"frame:{driver.Host.CaptureFrame().Width}");
        await driver.StartAsync();
        Assert.IsTrue(updated);
        if (stop)
        {
            await driver.JoinAsync();
            Assert.AreEqual(0, driver.Attempts.Count);
            CollectionAssert.AreEqual(new[] { "resize:20" }, events);
            Assert.AreEqual(20, session.RendererState.Width);
            Assert.AreEqual(0, driver.Clock.PendingTimers);
            return;
        }

        Assert.AreEqual(23, session.RendererState.Width);
        Assert.AreEqual(5, session.RendererState.Height);
        if (pause)
        {
            Assert.AreEqual(0, driver.Attempts.Count);
            Assert.AreEqual(0, driver.Clock.PendingTimers);
            CollectionAssert.AreEqual(new[] { "resize:20", "resize:23" }, events);
            await driver.DispatchAsync(driver.Host.Resume);
        }
        else CollectionAssert.AreEqual(new[] { "resize:20", "frame:20", "resize:23" }, events);

        await driver.AdvanceAsync();
        CollectionAssert.AreEqual(pause ? new[] { "resize:20", "resize:23", "frame:23" }
            : new[] { "resize:20", "frame:20", "resize:23", "frame:23" }, events);
        Assert.AreEqual(0, driver.Clock.PendingTimers);
    }

    [TestMethod]
    public async Task RetainedDraftRejectsStartupAndCannotCommitThroughHostReservation()
    {
        using RenderContext scene = new(10, 2);
        using Renderer renderer = new(scene.Session);
        using FrameDraft draft = renderer.BeginFrame();
        draft.Surface.DrawText("retained", 0, 0, Color.White);
        await using CliRenderer first = new(renderer, scene);
        await using CliRenderer second = new(renderer, scene);
        using ManualResetEventSlim held = new(), release = new();
        Task owner = scene.ResourceContext.InvokeAsync(() =>
        {
            held.Set();
            Assert.IsTrue(release.Wait(TimeSpan.FromSeconds(10)));
            Assert.ThrowsExactly<InvalidOperationException>(() => draft.Commit());
        });
        Task run;
        try
        {
            Assert.IsTrue(held.Wait(TimeSpan.FromSeconds(10)));
            first.Resized += (_, _) => first.Pause();
            run = first.RunAsync();
        }
        finally { release.Set(); }
        await owner;
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => run.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.AreEqual("retained", (await draft.Commit().Presentation)!.GetText(0, 0, 8));
        var next = second.RunAsync();
        await second.InvokeAsync(() => { });
        second.Stop();
        await next.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [TestMethod]
    public async Task HostScopedDemandAndCallbacksBelongOnlyToTheirRun()
    {
        ManualTimeProvider clock = new();
        using RenderContext scene = new(10, 2);
        using Renderer renderer = new(scene.Session);
        var options = new CliRendererOptions { TimeProvider = clock };
        await using CliRenderer a = new(renderer, scene, options), b = new(renderer, scene, options);
        int aCalls = 0, bCalls = 0, nodeCalls = 0;
        using var aCallback = a.AddFrameCallback(_ => aCalls++);
        using var bCallback = b.AddFrameCallback(_ => bCalls++);
        using var bLive = b.RequestLive();
        using var nodeCallback = scene.Root.AddFrameCallback(_ => nodeCalls++);
        Task first = a.RunAsync();
        await a.InvokeAsync(() =>
        {
            Assert.AreEqual(1, aCalls);
            Assert.AreEqual(0, bCalls);
            Assert.AreEqual(1, nodeCalls);
            aCallback.Dispose();
            nodeCallback.Dispose();
            Assert.AreEqual(0, clock.PendingTimers);
        });
        a.Stop();
        await first.WaitAsync(TimeSpan.FromSeconds(10));
        Task second = b.RunAsync();
        await b.InvokeAsync(() =>
        {
            Assert.AreEqual(1, bCalls);
            Assert.AreEqual(1, aCalls);
            Assert.AreEqual(1, clock.PendingTimers);
        });
        b.Stop();
        await second.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task TerminalShutdownDrivesExactNativeDeadlines(bool eof)
    {
        List<byte> delivered = [];
        await using HostedRuntimeDriver driver = new(terminal: true,
            output: SessionOutput.ToWriter(bytes => { delivered.AddRange(bytes.ToArray()); return bytes.Length; }));
        var session = driver.Host.Context.Session;
        await driver.StartAsync();
        Assert.AreEqual(TerminalState.Active, session.TerminalState);
        await driver.DispatchAsync(delivered.Clear);
        long start = driver.Clock.GetTimestamp();
        if (eof) await driver.EndInputAsync();
        else await driver.DisposeAsync();
        Assert.IsTrue(session.IsDestroyed);
        StringAssert.Contains(System.Text.Encoding.UTF8.GetString(delivered.ToArray()), "\x1b[?1049l");
        Assert.IsTrue(driver.InputDisposed);
        // The pinned native close has exactly two 10-ms cursor-settle deadlines.
        Assert.AreEqual(TimeSpan.FromMilliseconds(20), driver.Clock.GetElapsedTime(start));
        await driver.WaitForTimerDisposalsAsync();
        Assert.AreEqual(0, await driver.RunUntilIdleAsync());
    }

    [TestMethod]
    public async Task TerminalWriterTimeoutCancelsBeforeReleasingInputAndNeverReplaysRestoration()
    {
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool writable = true;
        List<byte> delivered = [];
        int attempts = 0;
        await using HostedRuntimeDriver driver = new(terminal: true, output: SessionOutput.ToWriter(bytes =>
        {
            attempts++;
            if (!writable) { blocked.TrySetResult(); return 0; }
            delivered.AddRange(bytes.ToArray());
            return bytes.Length;
        }));
        var scene = driver.Host.Context;
        var session = scene.Session;
        await driver.StartAsync();
        await driver.DispatchAsync(() => writable = false);
        Task stop = driver.StopAsync();
        await blocked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.IsFalse(driver.InputDisposed);
        await scene.ResourceContext.InvokeAsync(() => driver.Clock.Advance(TimeSpan.FromSeconds(6)));
        await Assert.ThrowsExactlyAsync<TimeoutException>(() => stop);
        Assert.IsTrue(driver.InputDisposed);
        Assert.IsTrue(session.IsDestroyed);
        Assert.AreEqual(TerminalState.Cancelled, session.TerminalState);
        int previous = attempts;
        Assert.Throws<ObjectDisposedException>(session.NotifyWritable);
        Assert.AreEqual(previous, attempts);
        Assert.IsFalse(System.Text.Encoding.UTF8.GetString(delivered.ToArray()).Contains("\x1b[?1049l", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task TerminalStreamTimeoutKeepsInputUntilAcceptedWriteSettles()
    {
        using GatedStream stream = new() { HoldFlush = false };
        await using HostedRuntimeDriver driver = new(terminal: true, output: SessionOutput.ToStream(stream));
        var scene = driver.Host.Context;
        var session = scene.Session;
        var presented = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Action observer = () => { if (session.State == SessionState.Cancelled) cancelled.TrySetResult(); };
        driver.Host.FrameRendered += (_, _) => presented.TrySetResult();
        Task stop;
        try
        {
            await driver.StartAsync();
            await presented.Task.WaitAsync(TimeSpan.FromSeconds(10));
            // Initial presentation does not acknowledge later terminal queries. Fence those
            // bytes before gating a flush so FlushEntered identifies the restoration write.
            await session.WaitForOutputIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));
            await driver.DispatchAsync(() => stream.HoldFlush = true);
            stop = driver.StopAsync();
            await stream.FlushEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await scene.ResourceContext.InvokeAsync(() =>
            {
                session.ObserveOutput(observer);
                driver.Clock.Advance(TimeSpan.FromSeconds(6));
            });
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsFalse(driver.InputDisposed);
            Assert.IsFalse(session.IsDestroyed);
            Assert.IsFalse(stop.IsCompleted);
        }
        finally { stream.AllowFlush.TrySetResult(); GC.KeepAlive(observer); }
        await Assert.ThrowsExactlyAsync<TimeoutException>(() => stop);
        Assert.IsTrue(driver.InputDisposed);
        Assert.IsTrue(session.IsDestroyed);
        Assert.AreEqual(TerminalState.Cancelled, session.TerminalState);
    }
}
