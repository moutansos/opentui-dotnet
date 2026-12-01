using System.Runtime.CompilerServices;
using System.Text;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;
using Microsoft.Extensions.Logging;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class ConsoleOverlayTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly CliRendererOptions Overlay = new()
    {
        ConsoleMode = ConsoleMode.Overlay,
        ConsoleOverlay = new() { SizePercent = 50, ErrorDisplayDuration = TimeSpan.Zero },
        Input = new() { CapabilityTimeout = TimeSpan.Zero },
    };

    private static CliRendererOptions VisibleOverlay => Overlay with { ConsoleOverlay = Overlay.ConsoleOverlay with { StartVisible = true } };

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(7)]
    public async Task FailureFrameReservesRowsForTheLeadingExceptionBeforeRecentLogs(int height)
    {
        await using HostedRuntimeDriver driver = new(48, height, options: VisibleOverlay);
        await driver.StartAsync();
        using ILoggerProvider provider = driver.Host.ConsoleOverlay!.CreateLoggerProvider();
        ILogger logger = provider.CreateLogger("");
        for (int index = 0; index < 10; index++) logger.LogInformation("recent log {Index}", index);
        InvalidOperationException failure = new("FAILURE START " + new string('x', 80) + "\r\nFAILURE END");
        driver.Host.Post(() => throw failure);
        Assert.AreSame(failure, await Assert.ThrowsExactlyAsync<InvalidOperationException>(driver.JoinAsync));
        var frame = driver.Host.Context.Session.CaptureFrame();
        if (height > 1) Assert.Contains("Console: host failure", frame.GetText(0, 0, 48));
        Assert.Contains("InvalidOperationException: FAILURE START", frame.GetText(0, height > 1 ? 1 : 0, 48));
        string display = frame.ToPlainText();
        if (height < 7)
        {
            Assert.DoesNotContain("FAILURE END", display);
            Assert.DoesNotContain("recent log", display);
        }
        else
        {
            Assert.Contains("FAILURE END", display);
            Assert.DoesNotContain("recent log 0", display);
            Assert.IsTrue(display.IndexOf("FAILURE END", StringComparison.Ordinal) <
                display.IndexOf("recent log 9", StringComparison.Ordinal));
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CopyUsesThePresentedSelectionWhileAnIncompatibleDraftIsPending(bool replaceHistory)
    {
        bool writable = true;
        List<byte> delivered = [];
        await using HostedRuntimeDriver driver = new(42, 10, options: VisibleOverlay, output: SessionOutput.ToWriter(bytes =>
        {
            if (!writable) return 0;
            delivered.AddRange(bytes.ToArray());
            return bytes.Length;
        }));
        TerminalConsole console = driver.Host.ConsoleOverlay!;
        List<string> copied = [];
        console.CopyRequested += (_, text) => copied.Add(text);
        using ILoggerProvider provider = console.CreateLoggerProvider();
        ILogger logger = provider.CreateLogger("");
        await driver.StartAsync();
        logger.LogInformation("selection here");
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, 0, 6, MouseButton.Left));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Drag, 3, 6, MouseButton.Left));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Up, 3, 6, MouseButton.Left));
        await driver.RunUntilIdleAsync();
        Assert.AreEqual("sele", await driver.ReadAsync(console.GetSelectedText));

        await driver.DispatchAsync(() =>
        {
            writable = false;
            console.Position = ConsolePosition.Top;
            if (replaceHistory) logger.LogInformation("new log in the draft");
        });
        try
        {
            await driver.AdvanceAsync();
            Assert.AreEqual(FrameStatus.Pending, driver.Attempts[^1].Status);
            Assert.AreEqual(new CellRect(0, 5, 42, 5), await driver.ReadAsync(() => console.PresentedBounds));
            Assert.AreEqual("sele", await driver.ReadAsync(console.GetSelectedText));
            Assert.IsEmpty(copied);
            await driver.InputAsync(new KeyEventArgs("c", KeyModifiers.Control | KeyModifiers.Shift));
            CollectionAssert.AreEqual(new[] { "sele" }, copied);
        }
        finally { await driver.DispatchAsync(() => { writable = true; driver.Host.Context.Session.NotifyWritable(); }); }

        await driver.RunUntilIdleAsync();
        Assert.AreEqual(new CellRect(0, 0, 42, 5), await driver.ReadAsync(() => console.PresentedBounds));
        Assert.AreEqual(replaceHistory ? "" : "sele", await driver.ReadAsync(console.GetSelectedText));
        Assert.DoesNotContain("\x1b]52;", Encoding.UTF8.GetString(delivered.ToArray()));
    }

    [TestMethod]
    public async Task ReopeningAnUnchangedConsoleReturnsFromHomeToTheTail()
    {
        await using HostedRuntimeDriver driver = new(42, 10, options: VisibleOverlay);
        TerminalConsole console = driver.Host.ConsoleOverlay!;
        using ILoggerProvider provider = console.CreateLoggerProvider();
        ILogger logger = provider.CreateLogger("");
        await driver.StartAsync();
        for (int line = 0; line < 10; line++) logger.LogInformation("line {Number}", line);
        await driver.RunUntilIdleAsync();
        Assert.Contains("line 9", (await driver.CaptureAsync()).ToPlainText());
        await driver.InputAsync(new KeyEventArgs("home"));
        await driver.RunUntilIdleAsync();
        Assert.Contains("line 0", (await driver.CaptureAsync()).ToPlainText());
        await driver.DispatchAsync(console.Hide);
        await driver.RunUntilIdleAsync();
        Assert.IsNull(await driver.ReadAsync(() => console.PresentedBounds));
        await driver.DispatchAsync(console.Show);
        await driver.RunUntilIdleAsync();
        string display = (await driver.CaptureAsync()).ToPlainText();
        Assert.Contains("line 9", display);
        Assert.DoesNotContain("line 0", display);
    }

    [TestMethod]
    public async Task LoggerRetainsOnlyABoundedUnicodePrefixOfItsCategory()
    {
        await using HostedRuntimeDriver driver = new(320, 8, options: VisibleOverlay);
        using ILoggerProvider provider = driver.Host.ConsoleOverlay!.CreateLoggerProvider();
        (ILogger logger, WeakReference<string> inputCategory) = CreateOversizeCategoryLogger(provider);
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
        Assert.IsFalse(inputCategory.TryGetTarget(out _), "The active logger retained the caller's oversized category.");
        await driver.StartAsync();
        logger.LogInformation("category sentinel");
        await driver.RunUntilIdleAsync();
        string display = (await driver.CaptureAsync()).ToPlainText();
        Assert.Contains("\\x1B" + new string('x', 254) + ": category sentinel", display);
        Assert.DoesNotContain("\uFFFD", display);
        Assert.DoesNotContain("unretained suffix", display);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (ILogger, WeakReference<string>) CreateOversizeCategoryLogger(ILoggerProvider provider)
    {
        string category = "\x1b" + new string('x', 254) + "🙂 unretained suffix " + new string('y', 500_000);
        return (provider.CreateLogger(category), new(category));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ConcurrentStopObservesAnAcceptedFinishTurnRejectedByContextDestruction(bool cancellationFails)
    {
        using OriginalWriters streams = new();
        using ManualResetEventSlim allowCancel = new(), allowDestroy = new();
        TaskCompletionSource cancelEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource destroyEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        InvalidOperationException cancellationFailure = new("input cancellation failure");
        await using HostedRuntimeDriver driver = new(terminal: true, options: Overlay);
        CliRenderer host = driver.Host;
        NativeSession session = host.Context.Session;
        driver.InputCancellation = () =>
        {
            cancelEntered.TrySetResult();
            Assert.IsTrue(allowCancel.Wait(Timeout));
            if (cancellationFails) throw cancellationFailure;
        };
        await driver.StartAsync();
        Task stop = Task.Run(host.Stop);
        Task close;
        try
        {
            await cancelEntered.Task.WaitAsync(Timeout);
            int armed = 1;
            driver.Clock.BeforeTimestamp = () =>
            {
                // Context close timestamps each (including retired) Session participant
                // before destroying the Context. Park that turn after the terminal Session
                // is gone but while the owner can still accept deferred control work.
                if (!host.CheckAccess() || !session.IsDestroyed || Interlocked.Exchange(ref armed, 0) == 0) return;
                destroyEntered.TrySetResult();
                Assert.IsTrue(allowDestroy.Wait(Timeout));
            };
            close = driver.SettleTerminalTransitionAsync(host.Context.ResourceContext.CloseAsync(Timeout).AsTask());
            await destroyEntered.Task.WaitAsync(Timeout);
            Assert.IsFalse(host.Context.ResourceContext.Native.State.IsNativeDestroyed);
            Assert.AreNotSame(streams.Out, Console.Out);
            allowCancel.Set();
            await stop.WaitAsync(Timeout); // Finish has been accepted but cannot run ahead of the close turn.
            Assert.IsFalse(driver.InputDisposed);
        }
        finally
        {
            allowCancel.Set();
            allowDestroy.Set();
            driver.Clock.BeforeTimestamp = null;
        }
        await close.WaitAsync(Timeout);
        if (cancellationFails)
        {
            AggregateException error = await Assert.ThrowsExactlyAsync<AggregateException>(driver.JoinAsync);
            Assert.AreSame(cancellationFailure, error.Flatten().InnerExceptions.Single());
        }
        else await Assert.ThrowsExactlyAsync<ObjectDisposedException>(driver.JoinAsync);
        Assert.IsTrue(driver.InputDisposed);
        Assert.AreEqual(TerminalState.Restored, session.TerminalState);
        streams.AssertRestored();
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OwnerlessShutdownFaultsAdmittedSuspendAndResumeWaiters(bool resume)
    {
        using OriginalWriters streams = new();
        using ManualResetEventSlim allowCancel = new();
        TaskCompletionSource cancelEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource outputBlocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource readerExit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool writable = true;
        await using HostedRuntimeDriver driver = new(terminal: true, options: Overlay, output: SessionOutput.ToWriter(bytes =>
        {
            if (writable) return bytes.Length;
            outputBlocked.TrySetResult();
            return 0;
        }));
        driver.DisconnectCancellation = () => { cancelEntered.TrySetResult(); Assert.IsTrue(allowCancel.Wait(Timeout)); };
        if (!resume) driver.InputExitGate = readerExit.Task;
        await driver.StartAsync();
        CliRenderer host = driver.Host;
        NativeSession session = host.Context.Session;
        Task pending;
        Task stop;
        try
        {
            if (resume)
            {
                await driver.SettleTerminalTransitionAsync(host.SuspendAsync());
                await driver.DispatchAsync(() => writable = false);
                pending = host.ResumeAsync();
                await outputBlocked.Task.WaitAsync(Timeout);
                Assert.AreEqual(TerminalState.Resuming, session.TerminalState);
            }
            else
            {
                pending = host.SuspendAsync();
                await driver.DispatchAsync(() => { }); // FIFO fence for admission, not the held reader's exit.
                Assert.IsTrue(session.TerminalState is TerminalState.Suspending or TerminalState.Suspended);
            }
            Assert.IsFalse(pending.IsCompleted);
            stop = Task.Run(host.Stop);
            await cancelEntered.Task.WaitAsync(Timeout);
            if (resume)
                await session.ResourceContext.Native.ControlAsync(_ => { writable = true; session.NotifyWritable(); return 0; });
            await driver.SettleTerminalTransitionAsync(host.Context.ResourceContext.CloseAsync(Timeout).AsTask());
            Assert.IsFalse(pending.IsCompleted, "A transition should settle from host teardown, not from external native close alone.");
        }
        finally
        {
            allowCancel.Set();
            readerExit.TrySetResult();
            if (!writable && !session.IsDestroyed)
                await session.ResourceContext.Native.ControlAsync(_ => { writable = true; session.NotifyWritable(); return 0; });
        }
        await stop.WaitAsync(Timeout);
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(driver.JoinAsync);
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => pending.WaitAsync(Timeout));
        Assert.IsTrue(driver.InputDisposed);
        streams.AssertRestored();
    }

    [TestMethod]
    public async Task TerminalCapturesBothWritersWhileHiddenAndRestoresTheOriginals()
    {
        using OriginalWriters streams = new();
        await using HostedRuntimeDriver driver = new(60, 14, terminal: true, options: Overlay);
        await driver.StartAsync();
        TerminalConsole overlay = driver.Host.ConsoleOverlay!;
        Assert.IsFalse(await driver.ReadAsync(() => overlay.IsVisible));
        Assert.AreNotSame(streams.Out, Console.Out);
        Assert.AreNotSame(streams.Error, Console.Error);
        await Task.Run(async () =>
        {
            Console.Out.Write("CAPTURED ");
            Console.Error.WriteLine("ERR \x1b]777;opaque\a");
            Console.Write("OUT".AsSpan());
            Console.Write('\r');
            Console.Out.Write('\n');
            await Console.Out.WriteLineAsync(new StringBuilder("ASYNC LINE"));
            Console.Error.Write("PENDING");
            Console.Error.Flush();
        });
        Assert.AreEqual("", streams.RawOut.ToString());
        Assert.AreEqual("", streams.RawError.ToString());
        Assert.DoesNotContain("CAPTURED", Wire(driver));
        await driver.DispatchAsync(overlay.Show);
        await driver.RunUntilIdleAsync();
        string display = (await driver.CaptureAsync()).ToPlainText();
        Assert.Contains("CAPTURED OUT", display);
        Assert.Contains("ERR \\x1B]777;opaque\\x07", display);
        Assert.Contains("ASYNC LINE", display);
        Assert.Contains("PENDING", display);
        Assert.DoesNotContain("\x1b]777;opaque\a", Wire(driver));
        await driver.StopAsync();
        Assert.IsTrue(driver.InputDisposed);
        Assert.AreEqual(TerminalState.Restored, driver.Host.Context.Session.TerminalState);
        streams.AssertRestored();
        Console.Write("RESTORED OUT");
        Console.Error.Write("RESTORED ERROR");
        Assert.AreEqual("RESTORED OUT", streams.RawOut.ToString());
        Assert.AreEqual("RESTORED ERROR", streams.RawError.ToString());
    }

    [TestMethod]
    public async Task NativeOverlayFollowsPostProcessingAndOwnsOnlyItsPresentedInput()
    {
        using OriginalWriters streams = new();
        await using HostedRuntimeDriver driver = new(42, 12, options: Overlay);
        CliRenderer host = driver.Host;
        TerminalConsole overlay = host.ConsoleOverlay!;
        using ILoggerProvider provider = overlay.CreateLoggerProvider(LogLevel.Information);
        ILogger logger = provider.CreateLogger("");
        logger.LogWarning("before run must not appear");
        BoxRenderable box = new(host.Context) { Layout = new() { Width = 42, Height = 12 }, Focusable = true };
        host.Root.Add(box);
        int widgetKeys = 0, widgetPresses = 0;
        box.KeyDown += (_, _) => widgetKeys++;
        box.PointerDown += (_, _) => widgetPresses++;
        host.KeyDown += (_, key) => { if (key.Key == "`") { key.PreventDefault(); overlay.Toggle(); } };
        host.AddPostProcess((surface, _) =>
        {
            surface.Clear(Color.Rgb(10, 40, 10));
            surface.DrawText("EFFECT", 0, 7, Color.White);
        });
        List<string> copied = [];
        overlay.CopyRequested += (_, text) => copied.Add(text);
        await driver.StartAsync();
        streams.AssertRestored(); // An overlay on a memory host does not replace process streams.
        await driver.DispatchAsync(box.Focus);
        logger.LogDebug("filtered");
        logger.LogWarning("界e\u0301XYZ");
        await driver.InputAsync("`");
        await driver.RunUntilIdleAsync();
        CellRect panel = (await driver.ReadAsync(() => overlay.PresentedBounds))!.Value;
        Assert.AreEqual(new CellRect(0, 6, 42, 6), panel);
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.Contains("Console (Focused)", frame.ToPlainText());
        Assert.DoesNotContain("EFFECT", frame.ToPlainText());
        Assert.DoesNotContain("filtered", frame.ToPlainText());
        Assert.DoesNotContain("before run", frame.ToPlainText());
        Assert.AreEqual("界", frame[0, 7].Text);
        Assert.IsTrue(frame[1, 7].IsContinuation);
        Assert.AreEqual("e\u0301", frame[2, 7].Text);
        Assert.AreEqual(Color.Rgb(255, 222, 96), frame[0, 7].Foreground);
        Assert.AreSame(box, await driver.ReadAsync(() => host.Context.HitTest(new(0, 7))));
        Assert.AreSame(box, await driver.ReadAsync(() => host.Focused));
        await driver.InputAsync("x");
        Assert.AreEqual(0, widgetKeys);
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, 0, 7, MouseButton.Left));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Drag, 3, 7, MouseButton.Left));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Up, 3, 7, MouseButton.Left));
        Assert.AreEqual(0, widgetPresses);
        Assert.AreEqual("界e\u0301X", await driver.ReadAsync(overlay.GetSelectedText));
        Assert.IsEmpty(copied);
        await driver.InputAsync(new KeyEventArgs("c", KeyModifiers.Control | KeyModifiers.Shift));
        CollectionAssert.AreEqual(new[] { "界e\u0301X" }, copied);
        Assert.DoesNotContain("\x1b]52;", Wire(driver));
        await driver.InputAsync(new KeyEventArgs("escape"));
        await driver.InputAsync("x");
        Assert.AreEqual(1, widgetKeys);
        Assert.IsTrue(await driver.ReadAsync(() => overlay.IsVisible));
        Assert.IsFalse(await driver.ReadAsync(() => overlay.IsFocused));
        await driver.InputAsync("``"); // Blurred → focused → hidden.
        await driver.RunUntilIdleAsync();
        Assert.IsNull(await driver.ReadAsync(() => overlay.PresentedBounds));
        Assert.Contains("EFFECT", (await driver.CaptureAsync()).ToPlainText());
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, 0, 7, MouseButton.Left));
        Assert.AreEqual(1, widgetPresses);
        provider.Dispose();
        Assert.IsFalse(logger.IsEnabled(LogLevel.Critical));
    }

    [TestMethod]
    public async Task ScrollAndResizeUseBoundedCapturedHistory()
    {
        using OriginalWriters streams = new();
        await using HostedRuntimeDriver driver = new(55, 10, terminal: true, options: Overlay);
        await driver.StartAsync();
        TerminalConsole overlay = driver.Host.ConsoleOverlay!;
        await Task.Run(() =>
        {
            for (int line = 0; line < 1_005; line++) Console.WriteLine($"history-{line:D4}");
            Console.WriteLine(new string('A', 20_000) + "REJECTED SUFFIX");
        });
        await driver.DispatchAsync(overlay.Show);
        await driver.RunUntilIdleAsync();
        string tail = (await driver.CaptureAsync()).ToPlainText();
        Assert.Contains("…", tail);
        Assert.DoesNotContain("REJECTED SUFFIX", tail);
        await driver.InputAsync(new KeyEventArgs("home"));
        await driver.RunUntilIdleAsync();
        string first = (await driver.CaptureAsync()).ToPlainText();
        Assert.Contains("history-0006", first);
        Assert.DoesNotContain("history-0005", first);
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Scroll, 0, 7, scroll: ScrollDirection.Down, scrollDelta: 2));
        await driver.RunUntilIdleAsync();
        Assert.Contains("history-0008", (await driver.CaptureAsync()).ToPlainText());
        Assert.DoesNotContain("history-0006", (await driver.CaptureAsync()).ToPlainText());
        await driver.InputAsync(new KeyEventArgs("o", KeyModifiers.Control));
        await driver.InputAsync(new KeyEventArgs("+"));
        await driver.ResizeAsync(40, 12);
        await driver.RunUntilIdleAsync();
        Assert.AreEqual(ConsolePosition.Left, await driver.ReadAsync(() => overlay.Position));
        Assert.AreEqual(55, await driver.ReadAsync(() => overlay.SizePercent));
        Assert.AreEqual(new CellRect(0, 0, 22, 12), await driver.ReadAsync(() => overlay.PresentedBounds));
        await driver.InputAsync(new KeyEventArgs("end"));
        await driver.RunUntilIdleAsync();
        Assert.Contains("…", (await driver.CaptureAsync()).ToPlainText());
    }

    [TestMethod]
    public async Task ABlockedRestorationKeepsCaptureAndRejectsASecondTerminalOwner()
    {
        using OriginalWriters streams = new();
        TaskCompletionSource blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        List<byte> delivered = [];
        int writable = 0;
        await using HostedRuntimeDriver driver = new(60, 12, terminal: true, options: Overlay,
            output: SessionOutput.ToWriter(bytes =>
            {
                if (Volatile.Read(ref writable) == 0 && bytes.IndexOf("\x1b[?1049l"u8) >= 0)
                { blocked.TrySetResult(); return 0; }
                delivered.AddRange(bytes.ToArray());
                return bytes.Length;
            }));
        await driver.StartAsync();
        TextWriter oldCapture = Console.Out;
        driver.Host.Stop();
        try
        {
            await blocked.Task.WaitAsync(Timeout);
            Assert.AreSame(oldCapture, Console.Out);
            Assert.IsFalse(driver.InputDisposed);
            await Task.WhenAll(Task.Run(() => Console.WriteLine("stdout-during-close")),
                Task.Run(() => Console.Error.WriteLine("stderr-during-close")));
            await using HostedRuntimeDriver contender = new(terminal: true, options: Overlay);
            InvalidOperationException error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
            { _ = contender.RunAsync(); await contender.JoinAsync(); });
            Assert.Contains("owns Console output capture", error.Message);
            Assert.AreEqual(TerminalState.Uninitialized, contender.Host.Context.Session.TerminalState);
            Assert.AreSame(oldCapture, Console.Out);
            Assert.AreEqual("", streams.RawOut.ToString());
            Assert.AreEqual("", streams.RawError.ToString());
        }
        finally
        {
            Volatile.Write(ref writable, 1);
            if (!driver.Host.Context.Session.IsDestroyed) driver.Host.Context.Session.NotifyWritable();
        }
        await driver.JoinAsync();
        streams.AssertRestored();
        Assert.Contains("\x1b[?1049l", Encoding.UTF8.GetString(delivered.ToArray()));
        await using HostedRuntimeDriver successor = new(terminal: true, options: Overlay);
        await successor.StartAsync();
        oldCapture.WriteLine("stale capture cannot bypass a new run");
        Assert.AreEqual("", streams.RawOut.ToString());
        Assert.AreNotSame(oldCapture, Console.Out);
        await successor.StopAsync();
        streams.AssertRestored();
    }

    [TestMethod]
    public async Task SuspendReleasesWritersAndOnlySuccessfulResumeCanReacquireThem()
    {
        using OriginalWriters streams = new();
        await using HostedRuntimeDriver driver = new(60, 12, terminal: true, options: Overlay);
        await driver.StartAsync();
        await driver.SettleTerminalTransitionAsync(driver.Host.SuspendAsync());
        streams.AssertRestored();
        Console.Write("suspended");
        await using HostedRuntimeDriver contender = new(terminal: true, options: Overlay);
        await contender.StartAsync();
        TextWriter other = Console.Out;
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => driver.Host.ResumeAsync());
        Assert.AreEqual(TerminalState.Suspended, driver.Host.Context.Session.TerminalState);
        Assert.IsFalse(driver.InputRaw);
        Assert.AreSame(other, Console.Out);
        await contender.StopAsync();
        await driver.SettleTerminalTransitionAsync(driver.Host.ResumeAsync());
        Assert.IsTrue(driver.InputRaw);
        Assert.AreNotSame(streams.Out, Console.Out);
        Console.Write("resumed");
        await driver.StopAsync();
        streams.AssertRestored();
        Assert.AreEqual("suspended", streams.RawOut.ToString());
    }

    [TestMethod]
    public async Task PreCancellationAndSetupTransportFailureRestoreWriters()
    {
        using OriginalWriters streams = new();
        await using HostedRuntimeDriver cancelled = new(terminal: true, options: Overlay);
        using CancellationTokenSource token = new();
        token.Cancel();
        await cancelled.RunWithCancellationAsync(token.Token).WaitAsync(Timeout);
        streams.AssertRestored();

        int called = 0;
        await using HostedRuntimeDriver failed = new(terminal: true, options: Overlay with
        { ConsoleOverlay = Overlay.ConsoleOverlay with { StartVisible = true } }, output: SessionOutput.ToWriter(_ =>
        {
            Interlocked.Increment(ref called);
            Console.WriteLine("called from native writer");
            return -1;
        }));
        _ = failed.RunAsync();
        await Assert.ThrowsExactlyAsync<NativeException>(failed.JoinAsync);
        AggregateException teardown = await Assert.ThrowsExactlyAsync<AggregateException>(() => failed.DisposeAsync().AsTask());
        Assert.IsTrue(teardown.InnerExceptions.All(static error => error is NativeException));
        Assert.IsGreaterThan(0, called);
        Assert.IsTrue(failed.InputDisposed);
        streams.AssertRestored();
        Assert.AreEqual("", streams.RawOut.ToString());
    }

    [TestMethod]
    public async Task DisabledHostIsInertAndNativeWriterCanLogIntoAVisibleOverlay()
    {
        using OriginalWriters streams = new();
        await using HostedRuntimeDriver disabled = new(terminal: true);
        await disabled.StartAsync();
        Assert.AreEqual(ConsoleMode.Disabled, disabled.Host.ConsoleMode);
        Assert.IsNull(disabled.Host.ConsoleOverlay);
        streams.AssertRestored();
        await disabled.StopAsync();

        bool first = true;
        await using HostedRuntimeDriver driver = new(60, 12, terminal: true, options: Overlay with
        { ConsoleOverlay = Overlay.ConsoleOverlay with { StartVisible = true } }, output: SessionOutput.ToWriter(bytes =>
        {
            if (first)
            {
                first = false;
                Console.Error.WriteLine("From a native writer callback");
            }
            return bytes.Length;
        }));
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        Assert.Contains("From a native writer callback", (await driver.CaptureAsync()).ToPlainText());
        Assert.AreEqual("", streams.RawError.ToString());
        await driver.StopAsync();
        streams.AssertRestored();
    }

    [TestMethod]
    public async Task OverlayCanExplicitlyCopyThroughTheCheckedClipboard()
    {
        using OriginalWriters streams = new();
        await using HostedRuntimeDriver driver = new(44, 10, terminal: true, options: Overlay with
        { ConsoleOverlay = Overlay.ConsoleOverlay with { StartVisible = true } });
        CliRenderer host = driver.Host;
        TerminalConsole console = host.ConsoleOverlay!;
        await driver.StartAsync();
        await driver.InputAsync("\x1bP1+r4d73=78\x1b\\");
        Console.WriteLine("copy me");
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, 0, 6, MouseButton.Left));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Drag, 3, 6, MouseButton.Left));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Up, 3, 6, MouseButton.Left));
        await driver.InputAsync(new KeyEventArgs("c", KeyModifiers.Control | KeyModifiers.Shift));
        Assert.DoesNotContain("\x1b]52;", Wire(driver));
        Task<ClipboardMutationResult?> pending = await driver.ReadAsync(() => console.CopySelectionAsync(ClipboardDestination.TerminalOnly));
        ClipboardMutationResult? result = await pending.WaitAsync(Timeout);
        Assert.AreEqual(ClipboardTerminalStatus.Accepted, result?.Terminal.Status);
        await driver.RunUntilIdleAsync();
        Assert.Contains("\x1b]52;c;Y29weQ==\x1b\\", Wire(driver));

        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, 0, 6, MouseButton.Left));
        Console.WriteLine("arrived during drag");
        await driver.RunUntilIdleAsync();
        Assert.DoesNotContain("arrived during drag", (await driver.CaptureAsync()).ToPlainText());
        await driver.DispatchAsync(() => host.UseMouse = false);
        await driver.RunUntilIdleAsync();
        Assert.Contains("arrived during drag", (await driver.CaptureAsync()).ToPlainText());
    }

    [TestMethod]
    public async Task CopySubscriberThatStopsTheHostCannotDeliverToLaterSubscribers()
    {
        using OriginalWriters streams = new();
        await using HostedRuntimeDriver driver = new(44, 10, terminal: true, options: Overlay with
        { ConsoleOverlay = Overlay.ConsoleOverlay with { StartVisible = true } });
        CliRenderer host = driver.Host;
        TerminalConsole console = host.ConsoleOverlay!;
        int second = 0;
        console.CopyRequested += (_, text) =>
        {
            Assert.AreEqual("copy", text);
            Console.Error.WriteLine("Subscriber stopping the run");
            host.Stop();
        };
        console.CopyRequested += (_, _) => second++;
        await driver.StartAsync();
        Console.WriteLine("copy me");
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, 0, 6, MouseButton.Left));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Drag, 3, 6, MouseButton.Left));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Up, 3, 6, MouseButton.Left));
        await driver.InputAsync(new KeyEventArgs("c", KeyModifiers.Control | KeyModifiers.Shift));
        await driver.JoinAsync();
        Assert.AreEqual(0, second);
        streams.AssertRestored();
        Assert.AreEqual("", streams.RawError.ToString());
    }

    [TestMethod]
    public async Task ConsoleReflowsAfterALateNativeWidthReply()
    {
        using OriginalWriters streams = new();
        await using HostedRuntimeDriver driver = new(44, 10, terminal: true, options: Overlay with
        { ConsoleOverlay = Overlay.ConsoleOverlay with { StartVisible = true } });
        await driver.StartAsync();
        Console.WriteLine("👩‍💻!");
        await driver.RunUntilIdleAsync();
        FrameSnapshot unicode = await driver.CaptureAsync();
        Assert.AreEqual(WidthMethod.Unicode, unicode.WidthMethod);
        Assert.AreEqual("!", unicode[2, 6].Text);
        await driver.InputAsync("\x1bP>|XTerm(390)\x1b\\");
        await driver.RunUntilIdleAsync();
        FrameSnapshot terminal = await driver.CaptureAsync();
        Assert.AreEqual(WidthMethod.WcWidth, terminal.WidthMethod);
        Assert.AreEqual("!", terminal[4, 6].Text);
    }

    [TestMethod]
    public async Task AnOwnerClosedOutsideTheHostStillReleasesCapture()
    {
        using OriginalWriters streams = new();
        await using HostedRuntimeDriver driver = new(54, 12, terminal: true, options: Overlay);
        await driver.StartAsync();
        Assert.AreNotSame(streams.Out, Console.Out);
        Task close = driver.Host.Context.ResourceContext.CloseAsync(Timeout).AsTask();
        await driver.SettleTerminalTransitionAsync(close);
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(driver.JoinAsync);
        Assert.IsTrue(driver.InputDisposed);
        streams.AssertRestored();
    }

    [TestMethod]
    public async Task SplitFooterKeepsTheConsoleAndExplicitExternalOutputSeparate()
    {
        using OriginalWriters streams = new();
        List<byte> wire = [];
        await using HostedRuntimeDriver driver = new(58, 16, terminal: true, options: Overlay with
        {
            ScreenMode = ScreenMode.SplitFooter, FooterHeight = 8,
            ConsoleOverlay = Overlay.ConsoleOverlay with { StartVisible = true },
        }, output: SessionOutput.ToWriter(bytes => { wire.AddRange(bytes.ToArray()); return bytes.Length; }));
        CliRenderer host = driver.Host;
        await driver.StartAsync();
        Console.Out.WriteLine("captured console line");
        await driver.DispatchAsync(() => host.ExternalOutputWriter.WriteLine("explicit scrollback line"));
        await driver.RunUntilIdleAsync();
        Assert.AreEqual(new CellRect(0, 4, 58, 4), await driver.ReadAsync(() => host.ConsoleOverlay!.PresentedBounds));
        string footer = (await driver.CaptureAsync()).ToPlainText();
        Assert.Contains("captured console line", footer);
        Assert.DoesNotContain("explicit scrollback line", footer);
        InvalidOperationException failure = new("footer fault sentinel");
        host.Post(() => throw failure);
        Assert.AreSame(failure, await Assert.ThrowsExactlyAsync<InvalidOperationException>(driver.JoinAsync));
        string output = Encoding.UTF8.GetString(wire.ToArray());
        Assert.Contains("explicit scrollback line", output);
        Assert.Contains("Console: host failure", output);
        Assert.Contains("footer fault sentinel", output);
        Assert.DoesNotContain("\x1b[?1049h", output);
        Assert.AreEqual(TerminalState.Restored, host.Context.Session.TerminalState);
        streams.AssertRestored();
    }

    [TestMethod]
    [DataRow("Post", true)]
    [DataRow("Post", false)]
    [DataRow("Presentation", true)]
    [DataRow("PostProcessSubscriber", true)]
    [DataRow("Measurement", true)]
    public async Task UnhandledFailurePresentsAQuietDiagnosticAndPreservesTheRunError(string site, bool open)
    {
        await using HostedRuntimeDriver driver = new(56, 10, options: Overlay with
        { ConsoleOverlay = Overlay.ConsoleOverlay with { OpenOnError = open } });
        CliRenderer host = driver.Host;
        host.Root.Add(new TextRenderable(host.Context) { Content = "Application scene" });
        await driver.StartAsync();
        InvalidOperationException original = new("diagnostic sentinel");
        int failures = 0;
        void Fail() { failures++; throw original; }
        switch (site)
        {
            case "Post": host.Post(Fail); break;
            case "Presentation":
                await driver.DispatchAsync(() => { host.FrameRendered += (_, _) => Fail(); host.RequestRender(); });
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => driver.AdvanceAsync());
                break;
            case "PostProcessSubscriber":
                await driver.DispatchAsync(() =>
                {
                    host.AddPostProcess((_, _) => throw new IOException("rejected draft"));
                    host.PostProcessFailed += (_, _) => Fail();
                    host.RequestRender();
                });
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => driver.AdvanceAsync());
                break;
            case "Measurement":
                await driver.DispatchAsync(() =>
                {
                    BoxRenderable measured = new(host.Context);
                    measured.SetMeasureProvider((_, _, _, _) => { Fail(); return default; });
                    host.Root.Add(measured);
                });
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => driver.AdvanceAsync());
                break;
        }
        Exception failure = await Assert.ThrowsExactlyAsync<InvalidOperationException>(driver.JoinAsync);
        Assert.AreSame(original, failure);
        Assert.AreEqual(1, failures);
        string display = host.Context.Session.CaptureFrame().ToPlainText();
        if (open)
        {
            Assert.Contains("Console: host failure", display);
            Assert.Contains("InvalidOperationException: diagnostic sentinel", display);
        }
        else Assert.Contains("Application scene", display);
    }

    private static string Wire(HostedRuntimeDriver driver) => Encoding.UTF8.GetString(driver.Host.Context.Session.GetMemoryOutput());

    private sealed class OriginalWriters : IDisposable
    {
        private readonly TextWriter previousOut = Console.Out, previousError = Console.Error;
        internal readonly StringWriter RawOut = new(), RawError = new();
        internal TextWriter Out { get; }
        internal TextWriter Error { get; }

        internal OriginalWriters()
        {
            Console.SetOut(Out = TextWriter.Synchronized(RawOut));
            Console.SetError(Error = TextWriter.Synchronized(RawError));
        }

        internal void AssertRestored()
        {
            Assert.AreSame(Out, Console.Out);
            Assert.AreSame(Error, Console.Error);
        }

        public void Dispose()
        {
            Console.SetOut(previousOut);
            Console.SetError(previousError);
            RawOut.Dispose();
            RawError.Dispose();
        }
    }
}
