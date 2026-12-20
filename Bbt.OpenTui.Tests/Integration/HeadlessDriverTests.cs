using System.Threading.Channels;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class HeadlessDriverTests
{
    [TestMethod]
    public async Task StatefulUiMountsChangesRendersInspectsAndDisposesDeterministically()
    {
        await using HostedRuntimeDriver driver = new(16, 4);
        Color accent = Color.Rgb(255, 200, 0);
        List<string> log = [];
        int count = 0;
        BoxRenderable panel = new(driver.Host.Context, "panel")
        {
            Border = BorderSides.All,
            BorderColor = accent,
            Title = "Count",
            Layout = new() { Height = 3, FlexDirection = FlexDirection.Row },
        };
        TextRenderable label = new(driver.Host.Context, "label") { Content = "0", Layout = new() { FlexGrow = 1 } };
        TextRenderable badge = new(driver.Host.Context, "badge") { Content = "ok", Foreground = accent };
        panel.Add(label);
        panel.Add(badge);
        driver.Host.Root.Add(panel);
        driver.Host.Resized += (_, size) => log.Add($"resized:{size.Width}x{size.Height}");
        driver.Host.KeyDown += (_, key) =>
        {
            log.Add($"key:{key.Key}");
            if (key.Key is "up" or "down") label.Content = $"{count += (key.Key == "up" ? 1 : -1)}";
        };
        panel.BeforeRender += (_, _) => log.Add("paint");
        driver.Host.FrameRendered += (_, frame) => log.Add($"frame:{frame.FrameId}:{frame.Status}");

        // Mount: startup delivers the initial size, layout, paint and commit before any queued work.
        await driver.StartAsync();
        Assert.AreEqual(0, await driver.RunUntilIdleAsync());
        CollectionAssert.AreEqual(new[] { "resized:16x4", "paint", "frame:1:Rendered" }, log);
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(new CellRect(0, 0, 16, 3), panel.Bounds);
            Assert.AreEqual(new CellRect(1, 1, 12, 1), label.Bounds);
            Assert.AreEqual(new CellRect(13, 1, 2, 1), badge.Bounds);
        });
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual("┌─Count────────┐\n│0           ok│\n└──────────────┘", frame.ToPlainText(trimTrailingSpaces: true).TrimEnd('\n'));
        Assert.AreEqual(accent, frame[0, 0].Foreground);
        Assert.AreEqual(accent, frame[13, 1].Foreground);
        Assert.AreEqual(Color.White, frame[1, 1].Foreground);

        // Change: raw terminal bytes decode to keys; both mutations coalesce into one paced frame.
        log.Clear();
        await driver.InputAsync("\x1b[A\x1b[A");
        CollectionAssert.AreEqual(new[] { "key:up", "key:up" }, log);
        Assert.AreEqual("0", (await driver.CaptureAsync()).GetText(1, 1, 1), "Dispatch is not a presentation fence.");
        Assert.AreEqual(1, await driver.RunUntilIdleAsync());
        CollectionAssert.AreEqual(new[] { "key:up", "key:up", "paint", "frame:2:Rendered" }, log);
        await driver.InputAsync("\x1b[B");
        Assert.AreEqual(1, await driver.RunUntilIdleAsync());
        Assert.AreEqual(1, await driver.ReadAsync(() => count));
        Assert.AreEqual("│1           ok│", (await driver.CaptureAsync()).GetText(0, 1, 16));

        // Resize arrives through the input source; Resized precedes the relayout and repaint.
        log.Clear();
        await driver.ResizeAsync(24, 5);
        Assert.AreEqual(1, await driver.RunUntilIdleAsync());
        CollectionAssert.AreEqual(new[] { "resized:24x5", "paint", "frame:4:Rendered" }, log);
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(new CellRect(0, 0, 24, 3), panel.Bounds);
            Assert.AreEqual(new CellRect(21, 1, 2, 1), badge.Bounds);
        });
        frame = await driver.CaptureAsync();
        Assert.AreEqual((24, 5), (frame.Width, frame.Height));
        Assert.AreEqual("│1                   ok│", frame.GetText(0, 1, 24));
        Assert.AreEqual(TimeSpan.FromMilliseconds(300), driver.Clock.GetElapsedTime(0));

        // Dispose: the run is joined, owned backend/input/context are released and no timer remains.
        await driver.DisposeAsync();
        await driver.DisposeAsync();
        Assert.IsTrue(panel.IsDisposed && label.IsDisposed && badge.IsDisposed);
        Assert.IsTrue(driver.InputDisposed);
        Assert.AreEqual(0, driver.Clock.PendingTimers);
        Assert.ThrowsExactly<ObjectDisposedException>(() => driver.Backend!.CaptureFrame());
    }

    [TestMethod]
    public async Task RunUntilIdleDistinguishesNoPendingWorkFromABoundedLiveLoop()
    {
        await using HostedRuntimeDriver driver = new();
        TextRenderable text = new(driver.Host.Context) { Content = "static" };
        driver.Host.Root.Add(text);
        await driver.StartAsync();

        DriverState state = await driver.StateAsync();
        Assert.IsTrue(state.IsIdle, state.ToString());
        Assert.AreEqual(0, await driver.RunUntilIdleAsync());
        Assert.AreEqual(0, driver.Clock.GetTimestamp(), "An idle host does not move the clock.");

        int callbacks = 0;
        IDisposable? animation = null;
        await driver.DispatchAsync(() => animation = text.AddFrameCallback(_ => text.Content = $"tick {++callbacks}"));
        state = await driver.StateAsync();
        Assert.IsFalse(state.IsIdle);
        Assert.IsTrue(state.Scheduler.IsLive && state.Scheduler.HasScheduledFrame);
        Assert.AreEqual(HostedRuntimeDriver.FrameInterval, state.NextTimer);

        TimeoutException error = await Assert.ThrowsExactlyAsync<TimeoutException>(() => driver.RunUntilIdleAsync(maxPasses: 5));
        StringAssert.Contains(error.Message, "not idle after 5 passes");
        StringAssert.Contains(error.Message, "tick 5");
        Assert.AreEqual(5, await driver.ReadAsync(() => callbacks));
        Assert.AreEqual(6, await driver.ReadAsync(() => driver.Frames.Count));
        Assert.IsTrue((await driver.StateAsync()).Scheduler.IsLive);

        await driver.DispatchAsync(() => animation!.Dispose());
        Assert.AreEqual(0, await driver.RunUntilIdleAsync());
        Assert.IsTrue((await driver.StateAsync()).IsIdle);

        // A paused host has no pending frame even while dirty and live; resuming makes the loop observable again.
        await driver.DispatchAsync(() =>
        {
            driver.Host.Start();
            driver.Host.Pause();
            text.Content = "paused";
        });
        state = await driver.StateAsync();
        Assert.IsTrue(state.IsIdle && state.Scheduler.IsPaused && state.Scheduler.IsDirty && state.Scheduler.IsLive, state.ToString());
        Assert.AreEqual(0, await driver.RunUntilIdleAsync());
        await driver.DispatchAsync(driver.Host.Resume);
        await Assert.ThrowsExactlyAsync<TimeoutException>(() => driver.RunUntilIdleAsync(maxPasses: 2));
        Assert.AreEqual(8, await driver.ReadAsync(() => driver.Frames.Count));
        Assert.AreEqual("paused", (await driver.CaptureAsync()).GetText(0, 0, 6));
        Assert.AreEqual(5, await driver.ReadAsync(() => callbacks), "The released callback stays released.");
    }

    [TestMethod]
    public async Task WorkAlreadyDueRunsWithinTheOperationThatCausedIt()
    {
        await using HostedRuntimeDriver driver = new(width: 24, height: 5);
        TextRenderable label = new(driver.Host.Context) { Content = "0" };
        driver.Host.Root.Add(label);
        driver.Host.KeyDown += (_, key) => { if (key.Key == "up") label.Content = "1"; };
        await driver.StartAsync();

        // Inside the pacing interval, a mutation waits for the clock.
        await driver.InputAsync("\x1b[A");
        Assert.AreEqual(1, await driver.ReadAsync(() => driver.Frames.Count));
        Assert.AreEqual(1, await driver.RunUntilIdleAsync());

        // After an idle interval the frame is due immediately, so it commits before the operation returns.
        await driver.AdvanceAsync();
        await driver.InputAsync(new KeyEventArgs("x", text: "x"));
        await driver.DispatchAsync(() => label.Content = "2");
        Assert.AreEqual(3, await driver.ReadAsync(() => driver.Frames.Count));
        Assert.AreEqual("2", (await driver.CaptureAsync()).GetText(0, 0, 1));
        Assert.AreEqual(0, await driver.RunUntilIdleAsync());
        Assert.AreEqual(TimeSpan.FromMilliseconds(200), driver.Clock.GetElapsedTime(0));
    }

    [TestMethod]
    public async Task BoundedBusyLoopsThatAreNotLiveAreReported()
    {
        bool blocked = false;
        int writes = 0;
        await using HostedRuntimeDriver skipped = new(output: SessionOutput.ToWriter(bytes => { writes++; return blocked ? 0 : bytes.Length; }),
            sessionOptions: new() { ChunkSize = 4096, MaxBytes = 8192, ControlCapacity = 4096 });
        NativeSession session = skipped.Host.Context.Session;
        TextRenderable label = new(skipped.Host.Context) { Content = "old" };
        skipped.Host.Root.Add(label);
        await skipped.StartAsync();
        try
        {
            await skipped.DispatchAsync(() =>
            {
                blocked = true;
                session.Write(new byte[(int)session.WriteLimit]);
                label.Content = "new";
            });
            await skipped.AdvanceAsync();
            DriverState state = await skipped.StateAsync();
            Assert.IsTrue(state.Scheduler.IsDirty && !state.Scheduler.IsLive && state.Scheduler.WaitingForOutput &&
                !state.Scheduler.HasScheduledFrame && state.PendingOutput, state.ToString());
            int blockedWrites = writes;
            long blockedAt = skipped.Clock.GetTimestamp();
            TimeoutException pressure = await Assert.ThrowsExactlyAsync<TimeoutException>(() => skipped.RunUntilIdleAsync(maxPasses: 3));
            StringAssert.Contains(pressure.Message, "blocked output");
            Assert.AreEqual(blockedAt, skipped.Clock.GetTimestamp());
            Assert.AreEqual(blockedWrites, writes, "Idle must not probe a blocked writer.");
            Assert.AreEqual(FrameStatus.Skipped, (await skipped.ReadAsync(() => skipped.Attempts.ToArray()))[^1].Status);
            Assert.AreEqual("old", (await skipped.CaptureAsync()).GetText(0, 0, 3));
        }
        finally { await skipped.DispatchAsync(() => { blocked = false; session.NotifyWritable(); }); }
        Assert.AreEqual(1, await skipped.RunUntilIdleAsync());
        Assert.AreEqual("new", (await skipped.CaptureAsync()).GetText(0, 0, 3));

        await using HostedRuntimeDriver reposting = new();
        await reposting.StartAsync();
        bool repost = true;
        void Again() { if (repost) reposting.Host.Post(Again); }
        try
        {
            TimeoutException error = await Assert.ThrowsExactlyAsync<TimeoutException>(() => reposting.DispatchAsync(Again));
            StringAssert.Contains(error.Message, "still queued");
            error = await Assert.ThrowsExactlyAsync<TimeoutException>(() => reposting.RunUntilIdleAsync(maxPasses: 2));
            StringAssert.Contains(error.Message, "not idle after 2 passes");
            Assert.AreEqual(0L, reposting.Clock.GetTimestamp());
        }
        finally { await reposting.DispatchAsync(() => repost = false); }
        Assert.IsTrue((await reposting.StateAsync()).IsIdle);
    }

    [TestMethod]
    public async Task RunUntilIdleResolvesInputAndCapabilityTimersAtTheirDueTime()
    {
        await using HostedRuntimeDriver driver = new();
        List<string> keys = [];
        driver.Host.KeyDown += (_, key) => keys.Add(key.Key);
        await driver.StartAsync();
        await driver.InputAsync("\x1b");
        DriverState state = await driver.StateAsync();
        Assert.IsTrue(state.Scheduler.IsIdle);
        Assert.IsFalse(state.IsIdle, "A pending Escape timeout is pending work.");
        Assert.AreEqual(0, await driver.RunUntilIdleAsync());
        CollectionAssert.AreEqual(new[] { "escape" }, keys);
        Assert.AreEqual(new TerminalInputOptions().EscapeTimeout, driver.Clock.GetElapsedTime(0));

        await using HostedRuntimeDriver terminal = new(terminal: true);
        List<string> terminalKeys = [];
        terminal.Host.KeyDown += (_, key) => terminalKeys.Add($"{key.Key}:{key.Modifiers}");
        await terminal.StartAsync();
        await terminal.InputAsync("\x1b[1;2R");
        Assert.AreEqual(0, terminalKeys.Count, "Startup cursor reports are replies.");
        Assert.AreEqual(0, await terminal.RunUntilIdleAsync());
        Assert.AreEqual(new TerminalInputOptions().CapabilityTimeout, terminal.Clock.GetElapsedTime(0));
        await terminal.InputAsync("\x1b[1;2R");
        CollectionAssert.AreEqual(new[] { "f3:Shift" }, terminalKeys);
    }

    [TestMethod]
    public async Task RunUntilIdleDrivesNativeSuspendDeadlinesWithoutProbingOutput()
    {
        await using HostedRuntimeDriver driver = new(terminal: true, input: new() { CapabilityTimeout = TimeSpan.Zero });
        await driver.StartAsync();
        Task suspended = driver.Host.SuspendAsync();
        DriverState state = await driver.StateAsync();
        Assert.IsFalse(state.IsIdle);
        Assert.AreEqual(SessionPumpStatus.WaitUntil, state.LastPump);
        Assert.AreEqual(TimeSpan.FromMilliseconds(10), state.PumpDeadline);
        Assert.AreEqual(0, await driver.RunUntilIdleAsync());
        await suspended;
        Assert.AreEqual(TimeSpan.FromMilliseconds(20), driver.Clock.GetElapsedTime(0));
        Assert.AreEqual(TerminalState.Suspended, driver.Host.Context.Session.TerminalState);
        Assert.IsFalse(driver.InputRaw);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task StateAndCaptureDuringStopDoNotDriveNativeRestoreDeadlines(bool queuedCapture)
    {
        await using HostedRuntimeDriver driver = new(terminal: true, input: new() { CapabilityTimeout = TimeSpan.Zero });
        using IDisposable live = driver.Host.RequestLive();
        await driver.StartAsync();
        Assert.IsTrue((await driver.StateAsync()).Scheduler.HasScheduledFrame);
        using CancellationTokenSource watchdog = new(TimeSpan.FromSeconds(5));
        if (queuedCapture)
        {
            // Admit capture while the owner is parked. Stop cancels this invocation before
            // its FIFO turn, rather than rejecting admission at the caller.
            using ManualResetEventSlim parked = new(), release = new();
            Task owner = driver.Host.Context.ResourceContext.InvokeAsync(() =>
            {
                parked.Set();
                Assert.IsTrue(release.Wait(TimeSpan.FromSeconds(5)));
            });
            Task<FrameSnapshot> capture;
            try
            {
                parked.Wait(watchdog.Token);
                capture = driver.CaptureAsync();
                driver.Host.Stop();
            }
            finally { release.Set(); }
            await owner;
            try { await capture.WaitAsync(watchdog.Token); Assert.Fail("Stop should discard the queued capture."); }
            catch (OperationCanceledException) when (capture.IsCanceled) { }
            Assert.AreEqual(0L, driver.Clock.GetTimestamp(), "A discarded capture cannot drive restoration.");
            Assert.IsTrue(driver.InputRaw && !driver.InputDisposed);
        }
        else driver.Host.Stop();

        DriverState stopping;
        do
        {
            Task changed = driver.Clock.TimerChanged;
            stopping = await driver.StateAsync();
            Assert.AreEqual(0L, driver.Clock.GetTimestamp(), "Taking a state snapshot must not drive restoration.");
            Assert.IsTrue(stopping.Ending && stopping.EndingRun && !stopping.IsIdle, stopping.ToString());
            Assert.IsFalse(stopping.Scheduler.HasScheduledFrame);
            Assert.AreEqual(1, driver.Attempts.Count);
            if (stopping.PumpDeadline is null) await changed.WaitAsync(watchdog.Token);
        } while (stopping.PumpDeadline is null);
        Assert.AreEqual(TimeSpan.FromMilliseconds(10), stopping.PumpDeadline);
        Assert.IsTrue(driver.InputRaw, "The terminal lease remains held until native restoration finishes.");

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => driver.CaptureAsync());
        Assert.AreEqual(0L, driver.Clock.GetTimestamp(), "Capture rejected at admission cannot drive restoration.");
        Assert.IsTrue(driver.InputRaw && !driver.InputDisposed);
        Assert.AreEqual(stopping.PumpDeadline, (await driver.StateAsync()).PumpDeadline);

        await driver.JoinAsync();
        await driver.WaitForTimerDisposalsAsync();
        Assert.AreEqual(TimeSpan.FromMilliseconds(20), driver.Clock.GetElapsedTime(0));
        Assert.IsTrue(driver.InputDisposed);
        Assert.IsTrue((await driver.StateAsync()).IsIdle);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => driver.CaptureAsync());
        Assert.AreEqual(TimeSpan.FromMilliseconds(20), driver.Clock.GetElapsedTime(0));
    }

    [TestMethod]
    public async Task IdleObservesFinalRunCompletionAfterTheOwnerSample()
    {
        await using HostedRuntimeDriver driver = new();
        TaskCompletionSource readerExit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.InputExitGate = readerExit.Task;
        Task run = driver.RunAsync();
        await driver.StateAsync();
        driver.Host.Stop();
        using ManualResetEventSlim parked = new(), releaseOwner = new();
        Task ownerTurn = driver.Host.Context.ResourceContext.InvokeAsync(() =>
        {
            parked.Set();
            Assert.IsTrue(releaseOwner.Wait(TimeSpan.FromSeconds(5)));
        });
        using CancellationTokenSource watchdog = new(TimeSpan.FromSeconds(5));
        var held = new HeldContinuations();
        try
        {
            parked.Wait(watchdog.Token);
            Task<int> idle = held.Start(() => driver.RunUntilIdleAsync());
            releaseOwner.Set();
            await ownerTurn;
            // Its FIFO sample now says EndingRun. Keep the idle wait continuation parked
            // until final reader cleanup completes off-owner, with no further owner turns/timers.
            Action afterSample = await held.Actions.Reader.ReadAsync(watchdog.Token);
            Assert.IsFalse(run.IsCompleted);
            Assert.AreEqual(0, driver.Clock.PendingTimers);
            readerExit.SetResult();
            await run.WaitAsync(watchdog.Token);
            afterSample();
            while (!idle.IsCompleted)
            {
                Task<bool> callback = held.Actions.Reader.WaitToReadAsync(watchdog.Token).AsTask();
                if (await Task.WhenAny(idle, callback) == idle) break;
                (await held.Actions.Reader.ReadAsync(watchdog.Token))();
            }
            Assert.AreEqual(0, await idle);
            Assert.AreEqual(0L, driver.Clock.GetTimestamp());
            Assert.IsTrue(driver.InputDisposed);
        }
        finally { releaseOwner.Set(); readerExit.TrySetResult(); }
    }

    [TestMethod]
    public async Task IdlePropagatesWriterFailureInsteadOfReportingBackpressureDuringTeardown()
    {
        IOException rejected = new("test writer rejected output");
        bool fail = false;
        await using HostedRuntimeDriver driver = new(terminal: true, input: new() { CapabilityTimeout = TimeSpan.Zero },
            output: SessionOutput.ToWriter(bytes => fail ? throw rejected : bytes.Length));
        TaskCompletionSource readerExit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.InputExitGate = readerExit.Task;
        await driver.StartAsync();
        var session = driver.Host.Context.Session;
        try
        {
            await driver.Host.InvokeAsync(() => { fail = true; session.Write("reject"u8); });
            var stopping = await driver.StateAsync();
            Assert.IsTrue(stopping.EndingRun && stopping.OutputFailed && !stopping.PendingOutput && !stopping.InFlightOutput, stopping.ToString());
            Assert.IsTrue(driver.InputRaw);
            var bounded = await Assert.ThrowsExactlyAsync<TimeoutException>(() => driver.RunUntilIdleAsync(maxPasses: 0));
            StringAssert.Contains(bounded.Message, "teardown still settling");
        }
        finally { readerExit.TrySetResult(); }

        var failure = await Assert.ThrowsExactlyAsync<AggregateException>(() => driver.RunUntilIdleAsync());
        CollectionAssert.Contains(failure.InnerExceptions.ToList(), rejected);
        Assert.IsTrue(failure.InnerExceptions.OfType<NativeException>().Any(error => error.Error.Status == NativeConstants.OT_OUTPUT_FAILED));
        Assert.IsTrue(session.IsDestroyed);
        Assert.IsTrue(driver.InputDisposed);
        Assert.AreEqual(0L, driver.Clock.GetTimestamp());
        // Observing the primary run failure does not erase the independent close failure.
        var disposeFailure = await Assert.ThrowsExactlyAsync<AggregateException>(() => driver.DisposeAsync().AsTask());
        Assert.AreSame(failure, disposeFailure.InnerExceptions[0]);
        Assert.IsTrue(disposeFailure.InnerExceptions[1] is NativeException { Error.Status: NativeConstants.OT_OUTPUT_FAILED });
    }

    [TestMethod]
    public async Task CaptureObservesOnlyDeliveredFramesEvenWithLaterOutputBlocked()
    {
        int writes = 0;
        bool blocked = true, blockTail = true;
        byte[] tail = [0xfe, 0xfe, 0xfe];
        await using HostedRuntimeDriver driver = new(output: SessionOutput.ToWriter(bytes =>
        {
            writes++;
            return blocked || (blockTail && bytes.SequenceEqual(tail)) ? 0 : bytes.Length;
        }));
        NativeSession session = driver.Host.Context.Session;
        TextRenderable label = new(driver.Host.Context) { Content = "old" };
        driver.Host.Root.Add(label);
        driver.Host.FrameAttempted += (_, attempt) => { if (attempt.FrameId == 2) session.Write(tail); };
        await driver.StartAsync();
        try
        {
            var noFrame = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => driver.CaptureAsync());
            StringAssert.Contains(noFrame.Message, "No frame has been presented");
            Assert.IsTrue((await driver.StateAsync()).PendingOutput);
            await driver.DispatchAsync(() => { blocked = false; session.NotifyWritable(); });
            FrameSnapshot first = await driver.CaptureAsync();
            Assert.AreEqual("old", first.GetText(0, 0, 3));

            await driver.DispatchAsync(() => { blocked = true; label.Content = "new"; });
            await driver.AdvanceAsync();
            Assert.AreEqual(FrameStatus.Pending, driver.Attempts[^1].Status);
            Assert.AreEqual(0, first.Diff(await driver.CaptureAsync()).Count);
            await driver.DispatchAsync(() => { driver.Host.Pause(); blocked = false; session.NotifyWritable(); });
            Assert.AreEqual("new", (await driver.CaptureAsync()).GetText(0, 0, 3));
            Assert.AreEqual("old", first.GetText(0, 0, 3));
            DriverState state = await driver.StateAsync();
            Assert.IsTrue(state.Scheduler.IsIdle && state.PendingOutput && !state.InFlightOutput, state.ToString());
            Assert.AreEqual(SessionPumpStatus.OutputPending, state.LastPump);
            Assert.AreEqual(0, state.PendingTimers);
            int blockedWrites = writes;
            await Assert.ThrowsExactlyAsync<TimeoutException>(() => driver.RunUntilIdleAsync());
            Assert.AreEqual(blockedWrites, writes);
            await driver.StopAsync();
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => driver.CaptureAsync());
            await Assert.ThrowsExactlyAsync<TimeoutException>(() => driver.RunUntilIdleAsync(),
                "A stopped memory host is not idle until its accepted Session output settles.");
        }
        finally
        {
            await session.ResourceContext.InvokeAsync(() => { blocked = blockTail = false; session.NotifyWritable(); });
        }
        Assert.AreEqual(0, await driver.RunUntilIdleAsync());
    }

    [TestMethod]
    public async Task InFlightFlushWithoutPendingFramePreventsIdle()
    {
        using BlockedFlush stream = new();
        await using HostedRuntimeDriver driver = new(output: SessionOutput.ToStream(stream));
        NativeSession session = driver.Host.Context.Session;
        TaskCompletionSource first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.Host.FrameRendered += (_, _) => first.TrySetResult();
        await driver.StartAsync();
        await first.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            await driver.DispatchAsync(() => { stream.Hold = true; session.Write("later"u8); });
            await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            DriverState state = await driver.StateAsync();
            Assert.IsTrue(state.Scheduler.IsIdle && state.PendingOutput && state.InFlightOutput && !state.IsIdle, state.ToString());
            TimeoutException blocked = await Assert.ThrowsExactlyAsync<TimeoutException>(() => driver.RunUntilIdleAsync());
            StringAssert.Contains(blocked.Message, "blocked output");
            Assert.AreEqual(0L, driver.Clock.GetTimestamp());
        }
        finally { stream.Release.TrySetResult(); }
        // The accepted Write+Flush contract, not the harness, publishes the real ACK.
        await driver.StopAsync();
        await driver.DisposeAsync();
        Assert.IsTrue(session.IsDestroyed);
    }

    [TestMethod]
    public async Task IdleDoesNotPollAnAcceptedFlushAfterTerminalStop()
    {
        using BlockedFlush stream = new();
        await using HostedRuntimeDriver driver = new(terminal: true, input: new() { CapabilityTimeout = TimeSpan.Zero },
            output: SessionOutput.ToStream(stream));
        var session = driver.Host.Context.Session;
        TaskCompletionSource first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.Host.FrameRendered += (_, _) => first.TrySetResult();
        await driver.StartAsync();
        await first.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            await driver.Host.InvokeAsync(() => { stream.Hold = true; session.Write("accepted"u8); });
            await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            driver.Host.Stop();
            var stopping = await driver.StateAsync();
            Assert.IsTrue(stopping.EndingRun && stopping.PendingOutput && stopping.InFlightOutput && !stopping.OutputFailed, stopping.ToString());
            await session.ResourceContext.InvokeAsync(() => { });
            int flushes = stream.FlushCalls;
            var blocked = await Assert.ThrowsExactlyAsync<TimeoutException>(() => driver.RunUntilIdleAsync());
            StringAssert.Contains(blocked.Message, "blocked output; transport must make progress");
            Assert.AreEqual(flushes, stream.FlushCalls);
            Assert.AreEqual(0L, driver.Clock.GetTimestamp());
            Assert.IsTrue(driver.InputRaw && !driver.InputDisposed && !session.IsDestroyed);
        }
        finally { stream.Release.TrySetResult(); }
        await driver.JoinAsync();
        Assert.AreEqual(TimeSpan.FromMilliseconds(20), driver.Clock.GetElapsedTime(0));
        Assert.IsTrue(driver.InputDisposed && session.IsDestroyed);
    }

    [TestMethod]
    public async Task FailedEncodeNeverReplacesTheRememberedPresentation()
    {
        await using HostedRuntimeDriver driver = new(20, 6,
            sessionOptions: new() { ChunkSize = 512, MaxBytes = 512, SpanCapacity = 2, ControlCapacity = 0 });
        NativeSession session = driver.Host.Context.Session;
        TextRenderable first = new(driver.Host.Context) { Content = "old", Layout = new() { Height = 1 } };
        driver.Host.Root.Add(first);
        await driver.StartAsync();
        FrameSnapshot original = await driver.CaptureAsync();
        FrameSnapshot? observed = null;
        driver.Host.FrameAttempted += (_, attempt) => { if (attempt.Status == FrameStatus.Failed) observed = new(driver.Host.CaptureFrame()); };
        await driver.DispatchAsync(() =>
        {
            first.BeforeRender += (_, surface) =>
            {
                for (int x = 0; x < 20; x++)
                    surface.DrawText("X", x, 0, Color.Rgb((byte)(x * 10), 30, 40));
            };
            BoxRenderable panel = new(driver.Host.Context) { Layout = new() { Height = 5 } };
            panel.BeforeRender += (_, surface) =>
            {
                for (int y = 0; y < 5; y++)
                for (int x = 0; x < 20; x++)
                    surface.DrawText("X", x, y, Color.Rgb((byte)(x * 10), 60, 70));
            };
            driver.Host.Root.Add(panel);
        });
        var failure = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => driver.RunUntilIdleAsync());
        StringAssert.Contains(failure.Message, "commit failed");
        Assert.AreSame(failure, await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => driver.CaptureAsync()));
        Assert.AreEqual(1, driver.Frames.Count);
        Assert.AreEqual(FrameStatus.Failed, driver.Attempts[^1].Status);
        Assert.IsNotNull(observed);
        Assert.AreEqual(0, original.Diff(observed).Count);
        Assert.AreEqual(0, original.Diff(new(session.CaptureFrame())).Count);
    }

    [TestMethod]
    public async Task NativeVerifyDefaultUsesRetainedBandsAndSkipsNotForcedFullPath()
    {
        var verified = await Trace(null); // Omit the option to exercise the default.
        var retained = await Trace(SceneTestMode.Retained);
        var full = await Trace(SceneTestMode.FullFrame);
        Assert.AreEqual(1u, verified.BandRows);
        Assert.AreEqual(0u, verified.BandReasons);
        Assert.AreEqual(0u, verified.SkipRows);
        Assert.AreEqual(0u, verified.SkipReasons);
        Assert.AreEqual(0UL, verified.SkipCleared);
        Assert.AreEqual(verified, retained, "VERIFY may not change native retained work counts.");
        Assert.AreEqual(6u, full.BandRows);
        Assert.AreEqual(6u, full.SkipRows);
        Assert.AreEqual(NativeConstants.OT_SCENE_FULL_PATH_FORCED, full.BandReasons);
        Assert.AreEqual(NativeConstants.OT_SCENE_FULL_PATH_FORCED, full.SkipReasons);
        Assert.AreEqual(72UL, full.SkipCleared);

        static async Task<(uint BandRows, uint BandReasons, uint SkipRows, uint SkipReasons, ulong SkipCleared)> Trace(SceneTestMode? mode)
        {
            await using HostedRuntimeDriver driver = mode is { } setting ? new(12, 6, sceneMode: setting) : new(12, 6);
            var scene = driver.Host.Context;
            var session = scene.Session;
            TextRenderable label = new(scene) { Content = "old", Layout = new() { Height = 1 } };
            scene.Root.Add(label);
            await driver.StartAsync();
            var initial = session.GetSceneStats();
            Assert.AreEqual(6u, initial.damage_rows, "The initial full paint is not a retained comparison.");
            await driver.DispatchAsync(() => label.Content = "e\u0301界");
            Assert.AreEqual(1, await driver.RunUntilIdleAsync());
            var band = session.GetSceneStats();
            Assert.AreEqual(2UL, band.frame_count);
            Assert.IsTrue(band.work_frame_id > initial.work_frame_id);
            FrameSnapshot saved = await driver.CaptureAsync();
            await driver.DispatchAsync(driver.Host.RequestRender);
            Assert.AreEqual(1, await driver.RunUntilIdleAsync());
            var skip = session.GetSceneStats();
            Assert.AreEqual(3UL, skip.frame_count, "An unchanged scene still has a presentation endpoint.");
            Assert.IsTrue(skip.work_frame_id > band.work_frame_id);
            Assert.AreEqual(0, saved.Diff(await driver.CaptureAsync()).Count);
            Assert.AreEqual("e\u0301界", saved.GetText(0, 0, 3));
            Assert.IsTrue(saved[2, 0].IsContinuation);
            Assert.AreEqual("0.8.4", saved.NativeVersion);
            Assert.AreEqual(NativeRuntime.HostRid, saved.Rid);
            Assert.AreEqual(session.WidthMethod, saved.WidthMethod);
            await driver.DisposeAsync();
            Assert.AreEqual(0, saved.Diff(FrameSnapshot.Deserialize(saved.Serialize())).Count);
            return (band.damage_rows, band.full_path_reasons, skip.damage_rows, skip.full_path_reasons, skip.cells_cleared);
        }
    }

    [TestMethod]
    public async Task CaptureDoesNotDrainOrAdvanceQueuedLiveWork()
    {
        await using HostedRuntimeDriver driver = new();
        await driver.StartAsync();
        bool repost = true;
        void Again() { if (repost) driver.Host.Post(Again); }
        driver.Host.Post(Again);
        try
        {
            FrameSnapshot snapshot = await driver.CaptureAsync();
            Assert.AreEqual(20, snapshot.Width);
            await Assert.ThrowsExactlyAsync<TimeoutException>(() => driver.RunUntilIdleAsync(maxPasses: 0));
            Assert.AreEqual(0L, driver.Clock.GetTimestamp());
        }
        finally { await driver.DispatchAsync(() => repost = false); }
        Assert.AreEqual(0, await driver.RunUntilIdleAsync(maxPasses: 0));
    }

    [TestMethod]
    public async Task IdleIncludesQueuedLeaseReleaseButNotAnUnchangedOffscreenLease()
    {
        await using HostedRuntimeDriver driver = new();
        await driver.StartAsync();
        var owner = driver.Host.Context.ResourceContext;
        using BufferHarness buffer = new(owner, 4, 1);
        FrameSnapshot copy = buffer.Draw(cells => cells.DrawText("界", 0, 0, Color.White));
        Assert.AreEqual(0, copy.Diff(buffer.CaptureFrame()).Count);
        using NativeRegistration lease = RetainBuffer(buffer.Buffer);
        Assert.AreEqual(0, await driver.RunUntilIdleAsync(maxPasses: 0), "The borrowed lease is not queued work.");
        Assert.AreEqual(20, (await driver.CaptureAsync()).Width);

        using ManualResetEventSlim entered = new(), resume = new();
        Task turn = owner.InvokeAsync(() =>
        {
            owner.Native.State.PostRelease(lease.Record);
            entered.Set();
            Assert.IsTrue(resume.Wait(TimeSpan.FromSeconds(10)));
        });
        Task<int> idle;
        try
        {
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(10)));
            // The observation is admitted ahead of maintenance, since ordinary FIFO work
            // has priority over the release mailbox. No race against release completion.
            idle = driver.RunUntilIdleAsync(maxPasses: 0);
        }
        finally { resume.Set(); }
        await turn;
        var busy = await Assert.ThrowsExactlyAsync<TimeoutException>(() => idle);
        StringAssert.Contains(busy.Message, "OwnerMaintenance = True");
        Assert.AreEqual(0, await driver.RunUntilIdleAsync());
        Assert.IsTrue(lease.Record.Retired);
        Assert.AreEqual("界", copy[0, 0].Text);

        static unsafe NativeRegistration RetainBuffer(OptimizedBuffer buffer) => buffer.Use(NativeOperation.Mutation, (state, handle) =>
        {
            ot_buffer_lease_snapshot snapshot = ot_buffer_lease_snapshot.Init();
            state.Check(Native.ot_buffer_acquire_lease(state.Pointer, &handle, &snapshot), "test offscreen lease", handle);
            return new NativeRegistration(state, state.Register(snapshot.lease, NativeResourceKind.BufferLease));
        });
    }

    private sealed class BlockedFlush : MemoryStream
    {
        internal volatile bool Hold;
        internal volatile int FlushCalls;
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            FlushCalls++;
            if (!Hold) return Task.CompletedTask;
            Entered.TrySetResult();
            return Release.Task;
        }
    }

    private sealed class HeldContinuations : SynchronizationContext
    {
        internal Channel<Action> Actions { get; } = Channel.CreateUnbounded<Action>();
        public override void Post(SendOrPostCallback callback, object? state) => Actions.Writer.TryWrite(() => callback(state));

        internal Task<int> Start(Func<Task<int>> start)
        {
            SynchronizationContext? previous = Current;
            SetSynchronizationContext(this);
            try { return start(); }
            finally { SetSynchronizationContext(previous); }
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task InputFailureFaultsTheRunAfterCleanupWhileDispatchFailuresAreObserved(bool normalized)
    {
        await using HostedRuntimeDriver driver = new();
        TextRenderable text = new(driver.Host.Context) { Content = "alive" };
        driver.Host.Root.Add(text);
        List<string> keys = [];
        driver.Host.KeyDown += (_, key) =>
        {
            keys.Add(key.Key);
            if (key.Key == "x") throw new IOException("handler failed");
        };
        await driver.StartAsync();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => driver.DispatchAsync(() => throw new InvalidOperationException("callback")));
        Assert.AreEqual(0, await driver.RunUntilIdleAsync());

        // Input follows the terminal failure boundary: the run's failure reaches the test, not a cancellation.
        if (normalized) await Assert.ThrowsExactlyAsync<IOException>(() => driver.InputAsync(new KeyEventArgs("x")));
        else await Assert.ThrowsExactlyAsync<IOException>(() => driver.InputAsync("x\x1b"));
        CollectionAssert.AreEqual(new[] { "x" }, keys);
        Assert.IsTrue(driver.InputDisposed);
        Assert.AreEqual(0, driver.Clock.PendingTimers);
        Assert.ThrowsExactly<ObjectDisposedException>(() => driver.Backend!.CaptureFrame());
        Assert.AreEqual("alive", text.Content, "A stopped tree is usable on the caller's thread until disposal.");
        await Assert.ThrowsExactlyAsync<IOException>(() => driver.InputAsync("y"), "Later operations report the run failure.");
        await Assert.ThrowsExactlyAsync<IOException>(driver.StopAsync);
    }

    [TestMethod]
    public async Task PaintFrameCallbackAndResizeFailuresSurfaceTheRunFailure()
    {
        await using HostedRuntimeDriver paint = new();
        TextRenderable text = new(paint.Host.Context) { Content = "ok" };
        paint.Host.Root.Add(text);
        text.BeforeRender += (_, _) => { if (text.Content == "fail") throw new IOException("paint failed"); };
        await paint.StartAsync();
        await paint.DispatchAsync(() => text.Content = "fail");
        await Assert.ThrowsExactlyAsync<IOException>(() => paint.RunUntilIdleAsync());
        Assert.AreEqual(0, paint.Clock.PendingTimers);
        Assert.IsTrue(paint.InputDisposed);

        await using HostedRuntimeDriver callback = new();
        callback.Host.AddFrameCallback(elapsed => { if (elapsed > TimeSpan.Zero) throw new IOException("callback failed"); });
        await callback.StartAsync();
        await Assert.ThrowsExactlyAsync<IOException>(() => callback.RunUntilIdleAsync());
        Assert.AreEqual(1, callback.Frames.Count, "The failing attempt is not committed.");

        await using HostedRuntimeDriver resize = new();
        resize.Host.Resized += (_, size) => { if (size.Width == 30) throw new IOException("resize failed"); };
        await resize.StartAsync();
        await Assert.ThrowsExactlyAsync<IOException>(() => resize.ResizeAsync(30, 4));
        Assert.ThrowsExactly<ObjectDisposedException>(() => resize.Backend!.CaptureFrame());
    }

    [TestMethod]
    public async Task EndOfInputFlushesPendingInputThenStopsThroughTheInputSource()
    {
        await using HostedRuntimeDriver driver = new();
        List<string> keys = [];
        driver.Host.KeyDown += (_, key) => keys.Add(key.Key);
        await driver.StartAsync();
        await driver.InputAsync("a\x1b");
        CollectionAssert.AreEqual(new[] { "a" }, keys);
        await driver.EndInputAsync();
        CollectionAssert.AreEqual(new[] { "a", "escape" }, keys);
        Assert.IsTrue(driver.InputDisposed);
        Assert.AreEqual(0, driver.Clock.PendingTimers);
        Assert.AreEqual(0, driver.Clock.GetTimestamp(), "EOF resolves Escape without waiting for its timeout.");
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => driver.ResizeAsync(10, 2));
    }

    [TestMethod]
    public async Task HandlerStopCompletesTheTriggeringInputAndLaterOperationsFail()
    {
        await using HostedRuntimeDriver driver = new();
        List<string> keys = [];
        driver.Host.KeyDown += (_, key) =>
        {
            keys.Add(key.Key);
            if (key.Key == "q") driver.Host.Stop();
        };
        await driver.StartAsync();
        await driver.InputAsync("aqz");
        CollectionAssert.AreEqual(new[] { "a", "q" }, keys, "Stop discards the rest of the batch.");
        Assert.IsTrue(driver.InputDisposed, "The operation returns after the run has ended.");
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => driver.InputAsync("b"));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => driver.DispatchAsync(() => { }));
        Assert.AreEqual(0, await driver.RunUntilIdleAsync(), "A normally stopped host with no leftover Session work is idle.");
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => driver.CaptureAsync());
        await driver.StopAsync();

        // A timeout that stops the host leaves RunUntilIdle idle rather than failing.
        await using HostedRuntimeDriver escape = new();
        escape.Host.KeyDown += (_, key) => { if (key.Key == "escape") escape.Host.Stop(); };
        await escape.StartAsync();
        await escape.InputAsync("\x1b");
        Assert.AreEqual(0, await escape.RunUntilIdleAsync());
        Assert.IsTrue(escape.InputDisposed);

        // Stop requested outside the dispatcher rejects input deterministically instead of dropping it.
        await using HostedRuntimeDriver external = new();
        await external.StartAsync();
        external.Host.Stop();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => external.InputAsync("x"));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => external.ResizeAsync(10, 2));
    }

    [TestMethod]
    public async Task DisposalJoinsTheRunAndReleasesTheOwnedTreeLeasesAndTimers()
    {
        await using HostedRuntimeDriver unstarted = new();
        Renderable detached = new(unstarted.Host.Context);
        await unstarted.DisposeAsync();
        Assert.IsTrue(detached.IsDisposed);
        Assert.IsNull(unstarted.Backend, "An unused driver never publishes its backend facade.");

        await using HostedRuntimeDriver driver = new();
        TextRenderable text = new(driver.Host.Context);
        driver.Host.Root.Add(text);
        IDisposable animation = text.AddFrameCallback(_ => { });
        IDisposable live = driver.Host.RequestLive();
        await driver.StartAsync();
        await driver.InputAsync("\x1b");
        Assert.AreEqual(2, driver.Clock.PendingTimers, "Frame pacing and Escape timeout are both pending.");
        await driver.DisposeAsync();
        Assert.AreEqual(0, driver.Clock.PendingTimers);
        Assert.IsTrue(text.IsDisposed && driver.Host.Root.IsDisposed);
        Assert.IsTrue(driver.InputDisposed);
        Assert.ThrowsExactly<ObjectDisposedException>(() => driver.Backend!.CaptureFrame());
        animation.Dispose();
        live.Dispose();
    }

    [TestMethod]
    public async Task DisposalRethrowsAnUnobservedRunFailureOnce()
    {
        await using HostedRuntimeDriver driver = new();
        TaskCompletionSource failing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.Host.AddFrameCallback(elapsed =>
        {
            if (elapsed == TimeSpan.Zero) return;
            failing.SetResult();
            throw new IOException("unobserved");
        });
        await driver.StartAsync();
        driver.Clock.Advance(HostedRuntimeDriver.FrameInterval); // Outside the driver, so no operation observes the run.
        await failing.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Assert.ThrowsExactlyAsync<IOException>(() => driver.DisposeAsync().AsTask());
        await driver.DisposeAsync();
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, false)]
    [DataRow(true, true)]
    [DataRow(false, true)]
    public async Task HistoryAndVisualTrackingAreIndependentPolicies(bool recordHistory, bool trackVisualChanges)
    {
        await using HostedRuntimeDriver driver = new(recordHistory: recordHistory, trackVisualChanges: trackVisualChanges);
        TextRenderable text = new(driver.Host.Context) { Content = "a" };
        driver.Host.Root.Add(text);
        await driver.StartAsync();
        await driver.DispatchAsync(() => text.Content = "b");
        Assert.AreEqual(1, await driver.RunUntilIdleAsync(), "Attempts are counted with or without history.");
        Assert.AreEqual(recordHistory ? 2 : 0, await driver.ReadAsync(() => driver.Frames.Count));
        Assert.AreEqual(recordHistory ? 2 : 0, await driver.ReadAsync(() => driver.Attempts.Count));

        if (trackVisualChanges)
        {
            using (driver.Host.RequestLive()) await driver.WaitForVisualIdleAsync(quietFrames: 2, maxPasses: 2);
            int count = 0;
            using IDisposable changing = await driver.ReadAsync(() => text.AddFrameCallback(_ => text.Content = $"{++count}"));
            // Fails only when cell changes are tracked, including alongside history.
            TimeoutException exhausted = await Assert.ThrowsExactlyAsync<TimeoutException>(
                () => driver.WaitForVisualIdleAsync(quietFrames: 1, maxPasses: 2));
            StringAssert.Contains(exhausted.Message, "Last presented frame:");
        }
        else
        {
            InvalidOperationException error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => driver.WaitForVisualIdleAsync(quietFrames: 1, maxPasses: 2));
            StringAssert.Contains(error.Message, "trackVisualChanges");
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task TimerDisposalIsVerifiedIndependentlyOfHistory(bool recordHistory)
    {
        HostedRuntimeDriver driver = new(recordHistory: recordHistory);
        await driver.StartAsync();
        // Far beyond any close deadline that shutdown may advance through.
        ITimer leaked = driver.Clock.CreateTimer(_ => { }, null, TimeSpan.FromDays(1), Timeout.InfiniteTimeSpan);
        Task disposing = driver.DisposeAsync().AsTask();
        try
        {
            // Verified disposal can never finish while the timer is armed, so this cannot fail spuriously;
            // on a slow machine it can at worst miss a skipped check.
            await Task.WhenAny(disposing, Task.Delay(TimeSpan.FromMilliseconds(100)));
            Assert.IsFalse(disposing.IsCompleted, "Disposal must wait for every manual-clock timer to retire.");
        }
        finally { leaked.Dispose(); }
        await disposing.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.AreEqual(0, driver.Clock.PendingTimers);
    }

    [TestMethod]
    public async Task UnverifiedTimerDisposalLeavesCallerTimersArmed()
    {
        HostedRuntimeDriver driver = new(verifyTimerDisposal: false);
        await driver.StartAsync();
        using ITimer owned = driver.Clock.CreateTimer(_ => { }, new CallerTimerState(), TimeSpan.FromDays(1), Timeout.InfiniteTimeSpan);
        await driver.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        // Host framework timers may still be retiring; only the caller-owned timer is guaranteed to remain armed.
        StringAssert.Contains(driver.Clock.DescribePendingTimers(), typeof(CallerTimerState).FullName);
    }

    [TestMethod]
    public async Task RealTimeDriverRejectsManualClockOperations()
    {
        await using HostedRuntimeDriver driver = new(realTime: true, trackVisualChanges: true);
        await driver.StartAsync();
        Assert.ThrowsExactly<InvalidOperationException>(() => driver.Clock);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => driver.AdvanceAsync());
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => driver.RunUntilIdleAsync());
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => driver.WaitForAsync(() => true, maxPasses: 1));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => driver.WaitForFrameAsync(_ => true, maxPasses: 1));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => driver.WaitForVisualIdleAsync(quietFrames: 1, maxPasses: 1));
        long presented = await driver.ReadAsync(() => driver.Frames.Count);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => driver.RenderOnceAsync(maxPasses: 1));
        Assert.IsFalse((await driver.StateAsync()).Scheduler.HasScheduledFrame, "A rejected render must not request a frame.");
        Assert.AreEqual(presented, await driver.ReadAsync(() => driver.Frames.Count));
        Assert.IsTrue((await driver.CaptureAsync()).Width > 0, "Event-driven operations remain available.");
        await driver.StopAsync();
    }

    private sealed class CallerTimerState;
}
