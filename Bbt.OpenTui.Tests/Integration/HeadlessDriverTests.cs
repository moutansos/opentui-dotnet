using Bbt.OpenTui.Input;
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
        await using HostedRuntimeDriver skipped = new(commit: (_, _) => FrameStatus.Skipped);
        await skipped.StartAsync();
        DriverState state = await skipped.StateAsync();
        Assert.IsTrue(state.Scheduler.IsDirty && !state.Scheduler.IsLive && state.Scheduler.HasScheduledFrame, state.ToString());
        await Assert.ThrowsExactlyAsync<TimeoutException>(() => skipped.RunUntilIdleAsync(maxPasses: 3));
        Assert.AreEqual(4, await skipped.ReadAsync(() => skipped.Frames.Count(frame => frame.Status == FrameStatus.Skipped)));

        await using HostedRuntimeDriver reposting = new();
        await reposting.StartAsync();
        bool repost = true;
        void Again() { if (repost) reposting.Host.Post(Again); }
        TimeoutException error = await Assert.ThrowsExactlyAsync<TimeoutException>(() => reposting.DispatchAsync(Again));
        StringAssert.Contains(error.Message, "still queued");
        await reposting.DispatchAsync(() => repost = false);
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
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => driver.RunUntilIdleAsync());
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
        Assert.IsNull(unstarted.Backend, "An unused host never creates its backend.");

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
}
