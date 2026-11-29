using System.Text;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class SplitFooterTests
{
    private static CliRendererOptions Settings => new()
    {
        ScreenMode = ScreenMode.SplitFooter,
        FooterHeight = 2,
        Input = new() { CapabilityTimeout = TimeSpan.Zero },
    };

    [TestMethod]
    public async Task CapturedAndStructuredSnapshotsShareOrderingWithoutChangingTheFooter()
    {
        TextWriter original = Console.Out;
        await using HostedRuntimeDriver driver = new(width: 20, height: 8, options: Settings);
        CliRenderer host = driver.Host;
        Assert.AreSame(original, Console.Out);
        Assert.AreEqual(ExternalOutputMode.CaptureStdout, host.ExternalOutputMode);
        Assert.AreEqual(2, host.Height);
        Assert.AreEqual(8, host.TerminalHeight);
        host.Root.Add(new TextRenderable(host.Context) { Content = "footer" });
        List<ExternalOutputEventArgs> events = [];
        host.ExternalOutput += (_, change) => { Assert.IsTrue(host.CheckAccess()); events.Add(change); };
        await driver.StartAsync();
        host.Context.Session.TakeMemoryOutput();
        host.ExternalOutputWriter.Write("\x1b[31");
        host.ExternalOutputWriter.Write("mobsolete\r");
        Assert.IsEmpty(events);
        host.ExternalOutputWriter.WriteLine("captured界\x1b[0m");
        await driver.DispatchAsync(() =>
        {
            using ScrollbackSurface detached = host.CreateScrollbackSurface(1);
            Assert.AreSame(host.Context.ResourceContext, detached.Context.ResourceContext);
            Assert.AreNotSame(host.Root, detached.Root);
            Assert.ThrowsExactly<InvalidOperationException>(() => detached.Context.Render());
            Assert.ThrowsExactly<InvalidOperationException>(() => detached.Context.Session.Write("bypass"u8));
            TextRenderable line = new(detached.Context) { Content = "old surface", Foreground = Color.Rgb(232, 42, 17) };
            detached.Root.Add(line);
            detached.Append();
            line.Content = "new surface";
            detached.Append();
            host.WriteToScrollback("last line");
        });
        await driver.RunUntilIdleAsync();
        string wire = Encoding.UTF8.GetString(host.Context.Session.TakeMemoryOutput());
        Ordered(wire, "captured", "界", "old surface", "new surface", "last line");
        StringAssert.Contains(wire, "232;42;17");
        Assert.IsFalse(wire.Contains("\x1b[31m", StringComparison.Ordinal));
        Assert.IsFalse(wire.Contains("obsolete", StringComparison.Ordinal));
        Assert.HasCount(4, events);
        Assert.IsTrue(events[0].CapturedStdout);
        Assert.AreEqual("captured界\n", events[0].Text);
        Assert.IsNull(events[1].Text);
        Assert.AreEqual("last line", events[3].Text);
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual(2, frame.Height);
        Assert.AreEqual("footer", frame.GetText(0, 0, 6));
        Assert.AreSame(original, Console.Out);
    }

    [TestMethod]
    public async Task ResizeAndMouseUsePresentedFooterCoordinates()
    {
        await using HostedRuntimeDriver driver = new(width: 20, height: 8, options: Settings);
        CliRenderer host = driver.Host;
        BoxRenderable footer = new(host.Context) { Layout = new() { Width = 8, Height = 2 } };
        host.Root.Add(footer);
        List<CellPoint> hits = [];
        List<int> reports = [];
        List<TerminalSize> sizes = [];
        footer.PointerDown += (_, input) => hits.Add(input.Position);
        host.Mouse += (_, input) => reports.Add(input.Y);
        host.Resized += (_, size) => sizes.Add(size);
        await driver.StartAsync();
        await driver.DispatchAsync(() => host.WriteToScrollback("a native row"));
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, 1, 0, MouseButton.Left));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, 1, 2, MouseButton.Left));
        CollectionAssert.AreEqual(new[] { 0, 2 }, reports);
        CollectionAssert.AreEqual(new[] { new CellPoint(1, 0) }, hits);

        await driver.ResizeAsync(12, 1);
        await driver.RunUntilIdleAsync();
        Assert.AreEqual(2, host.FooterHeight);
        Assert.AreEqual(1, host.Height);
        Assert.AreEqual(1, host.TerminalHeight);
        await driver.ResizeAsync(13, 6);
        await driver.DispatchAsync(() => host.FooterHeight = 3);
        await driver.RunUntilIdleAsync();
        CollectionAssert.AreEqual(new TerminalSize[] { new(20, 2), new(12, 1), new(13, 2), new(13, 3) }, sizes);
        Assert.AreEqual(3, (await driver.CaptureAsync()).Height);
        Assert.AreEqual(13, host.TerminalWidth);
        Assert.AreEqual(6, host.TerminalHeight);
    }

    [TestMethod]
    public async Task ResetAndShutdownDrainAcceptedOutputInOrder()
    {
        MemoryStream output = new();
        await using HostedRuntimeDriver driver = new(width: 24, height: 8, terminal: true, options: Settings,
            output: SessionOutput.ToWriter(bytes => { output.Write(bytes); return bytes.Length; }));
        CliRenderer host = driver.Host;
        host.Root.Add(new TextRenderable(host.Context) { Content = "footer-body" });
        await driver.StartAsync();
        await driver.DispatchAsync(() =>
        {
            host.Pause();
            host.WriteToScrollback("before-reset");
            host.ResetSplitFooterForReplay(clearSavedLines: true);
            host.WriteToScrollback("after-reset");
            host.ExternalOutputWriter.Write("shutdown-partial");
            host.Stop();
        });
        await driver.JoinAsync();
        string wire = Encoding.UTF8.GetString(output.ToArray());
        Ordered(wire, "footer-body", "before-reset", "\x1b[2J\x1b[3J", "after-reset", "shutdown-partial", "\x1b[?1000l");
        Assert.IsFalse(wire.Contains("\x1b[?1049", StringComparison.Ordinal));
        Assert.AreEqual(TerminalState.Restored, host.Context.Session.TerminalState);
        Assert.IsTrue(driver.InputDisposed);
    }

    [TestMethod]
    public async Task PassthroughIsExplicitAndOpaque()
    {
        using MemoryStream output = new();
        await using HostedRuntimeDriver driver = new(options: Settings with { ExternalOutputMode = ExternalOutputMode.Passthrough },
            output: SessionOutput.ToWriter(bytes => { output.Write(bytes); return bytes.Length; }));
        CliRenderer host = driver.Host;
        host.ExternalOutput += (_, _) => Assert.Fail("Passthrough must not emit a capture event.");
        await driver.StartAsync();
        host.ExternalOutputWriter.Write("\x1b[31mraw\x1b[0m\r\n");
        await driver.DispatchAsync(() => Assert.ThrowsExactly<InvalidOperationException>(() => host.WriteToScrollback("captured")));
        await driver.RunUntilIdleAsync();
        StringAssert.Contains(Encoding.UTF8.GetString(output.ToArray()), "\x1b[31mraw\x1b[0m\r\n");
    }

    [TestMethod]
    public async Task ResizeWaitsForSplitPresentationAndNativeBufferOwnershipSurvivesBackpressure()
    {
        bool writable = true;
        using MemoryStream output = new();
        await using HostedRuntimeDriver driver = new(width: 20, height: 8, options: Settings,
            output: SessionOutput.ToWriter(bytes =>
            {
                if (!writable) return 0;
                output.Write(bytes);
                return bytes.Length;
            }));
        CliRenderer host = driver.Host;
        TextRenderable footer = new(host.Context) { Content = "old footer" };
        host.Root.Add(footer);
        await driver.StartAsync();
        await driver.DispatchAsync(() =>
        {
            writable = false;
            host.WriteToScrollback(1, scene => scene.Root.Add(new TextRenderable(scene) { Content = "saved above" }));
            footer.Content = "new footer";
        });
        await driver.AdvanceAsync();
        Assert.AreEqual(FrameStatus.Pending, driver.Attempts[^1].Status);
        await driver.ResizeAsync(13, 5);
        Assert.AreEqual(20, host.Width);
        Assert.AreEqual("old footer", (await driver.CaptureAsync()).GetText(0, 0, 10));
        await driver.DispatchAsync(() => { writable = true; host.Context.Session.NotifyWritable(); });
        await driver.RunUntilIdleAsync();
        Assert.AreEqual(13, host.Width);
        Assert.AreEqual("new footer", (await driver.CaptureAsync()).GetText(0, 0, 10));
        string wire = Encoding.UTF8.GetString(output.ToArray());
        Assert.AreEqual(2, wire.Split("saved above", StringSplitOptions.None).Length);
    }

    [TestMethod]
    public async Task EarlyStopDoesNotClearUnclaimedMainScreen()
    {
        using MemoryStream output = new();
        await using HostedRuntimeDriver driver = new(terminal: true, options: Settings,
            output: SessionOutput.ToWriter(bytes => { output.Write(bytes); return bytes.Length; }));
        driver.Host.Resized += (_, _) => driver.Host.Stop();
        _ = driver.RunAsync();
        await driver.JoinAsync();
        string wire = Encoding.UTF8.GetString(output.ToArray());
        Assert.IsFalse(wire.Contains("\x1b[J", StringComparison.Ordinal));
        Assert.IsFalse(wire.Contains("\x1b[2J", StringComparison.Ordinal));
        Assert.IsEmpty(driver.Attempts);
        Assert.AreEqual(TerminalState.Restored, driver.Host.Context.Session.TerminalState);
    }

    [TestMethod]
    public async Task GrowingFooterScrollsVisibleOutputBeforeDrawingIntoThoseRows()
    {
        using MemoryStream output = new();
        await using HostedRuntimeDriver driver = new(width: 14, height: 8, terminal: true, options: Settings,
            output: SessionOutput.ToWriter(bytes => { output.Write(bytes); return bytes.Length; }));
        CliRenderer host = driver.Host;
        TextRenderable footer = new(host.Context) { Content = "small-footer" };
        host.Root.Add(footer);
        await driver.StartAsync();
        await driver.DispatchAsync(() => host.WriteToScrollback("one\ntwo\nthree\nfour\nfive\nsix\n"));
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() => { host.FooterHeight = 4; footer.Content = "large-footer"; });
        await driver.RunUntilIdleAsync();
        Ordered(Encoding.UTF8.GetString(output.ToArray()), "one", "two", "three", "four", "five", "six", "\x1b[2S", "large-footer");
        Assert.AreEqual(4, (await driver.CaptureAsync()).Height);
    }

    [TestMethod]
    public async Task SuspendClearsTheFooterAndDefersUnadmittedScrollbackUntilResume()
    {
        using MemoryStream output = new();
        await using HostedRuntimeDriver driver = new(width: 24, height: 8, terminal: true, options: Settings,
            output: SessionOutput.ToWriter(bytes => { output.Write(bytes); return bytes.Length; }));
        CliRenderer host = driver.Host;
        host.Root.Add(new TextRenderable(host.Context) { Content = "original footer" });
        await driver.StartAsync();
        await driver.DispatchAsync(() => { host.Pause(); host.WriteToScrollback("retained snapshot"); });
        await driver.SettleTerminalTransitionAsync(host.SuspendAsync());
        Assert.IsFalse(driver.InputRaw);
        string suspended = Encoding.UTF8.GetString(output.ToArray());
        Ordered(suspended, "original footer", "\x1b[r\x1b[0m\x1b[1;1H\x1b[J", "\x1b[?1000l");
        Assert.IsFalse(suspended.Contains("retained snapshot", StringComparison.Ordinal));
        await driver.DispatchAsync(() => Assert.ThrowsExactly<InvalidOperationException>(() => host.WriteToScrollback("suspended")));
        await driver.SettleTerminalTransitionAsync(host.ResumeAsync());
        await driver.DispatchAsync(host.Resume);
        await driver.RunUntilIdleAsync();
        Assert.IsTrue(driver.InputRaw);
        string wire = Encoding.UTF8.GetString(output.ToArray());
        Ordered(wire, "\x1b[?1000l", "retained snapshot", "original footer");
    }

    [TestMethod]
    public async Task InitialViewportUsesAcceptedSizeOfBorrowedRenderer()
    {
        using RenderContext scene = new(20, 8);
        using Renderer renderer = new(scene.Session);
        await using HostedRuntimeDriver driver = new(borrowedScene: scene);
        CliRenderer host = driver.Host;
        List<(TerminalSize Resize, TerminalSize Terminal)> sizes = [];
        host.Resized += (_, size) => sizes.Add((size, new(host.TerminalWidth, host.TerminalHeight)));
        renderer.Resize(13, 5);
        await driver.StartAsync();
        CollectionAssert.AreEqual(new[] { (new TerminalSize(13, 5), new TerminalSize(13, 5)) }, sizes);
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual(13, host.Width);
        Assert.AreEqual(5, host.Height);
        Assert.AreEqual(13, frame.Width);
        Assert.AreEqual(5, frame.Height);
    }

    [TestMethod]
    public async Task CoalescedResizeWaitsForPriorOutputButLaterFrameWritesCannotStarveIt()
    {
        await using HostedRuntimeDriver driver = new(width: 20, height: 8, options: Settings);
        CliRenderer host = driver.Host;
        List<TerminalSize> resizes = [];
        List<int> frameWidths = [];
        host.Resized += (_, size) => resizes.Add(size);
        host.FrameRendered += (_, _) =>
        {
            frameWidths.Add(host.Width);
            if (frameWidths.Count <= 3) host.WriteToScrollback($"frame-line-{frameWidths.Count}");
            if (frameWidths.Count == 1)
            {
                host.Resize(15, 7);
                host.WriteToScrollback("after-request");
                host.Resize(13, 6);
            }
        };
        await driver.StartAsync();
        await driver.AdvanceAsync();
        Assert.AreEqual(13, host.Width, "Only the pre-request line should delay resize.");
        Assert.AreEqual(6, host.TerminalHeight);
        string wire = Encoding.UTF8.GetString(host.Context.Session.GetMemoryOutput());
        StringAssert.Contains(wire, "frame-line-1");
        Assert.IsFalse(wire.Contains("after-request", StringComparison.Ordinal));
        await driver.RunUntilIdleAsync();
        CollectionAssert.AreEqual(new TerminalSize[] { new(20, 2), new(13, 2) }, resizes);
        CollectionAssert.AreEqual(new[] { 20, 20, 13, 13 }, frameWidths);
        wire = Encoding.UTF8.GetString(host.Context.Session.GetMemoryOutput());
        Ordered(wire, "frame-line-1", "after-request", "frame-line-2", "frame-line-3");
    }

    [TestMethod]
    public async Task CapturedOutputFromFrameCallbacksIsAnnouncedBeforeItsNativeSubmission()
    {
        await using HostedRuntimeDriver driver = new(width: 30, height: 8, options: Settings);
        CliRenderer host = driver.Host;
        bool captured = false, notifying = false;
        List<string> order = [];
        int wireAtLastAttempt = 0;
        using IDisposable live = host.AddFrameCallback(_ =>
        {
            if (captured) return;
            captured = true;
            host.ExternalOutputWriter.WriteLine("original marker");
        });
        host.ExternalOutput += (_, change) =>
        {
            Assert.IsTrue(host.CheckAccess());
            Assert.IsFalse(notifying, "A reentrant write must not nest an enqueue notification.");
            notifying = true;
            string marker = change.Text!.TrimEnd('\n');
            order.Add(marker);
            string wire = Encoding.UTF8.GetString(host.Context.Session.GetMemoryOutput());
            Assert.IsFalse(wire.Contains(marker, StringComparison.Ordinal));
            if (marker == "original marker") host.WriteToScrollback("nested marker");
            else live.Dispose();
            notifying = false;
        };
        host.FrameAttempted += (_, _) => wireAtLastAttempt = order.Count;
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        CollectionAssert.AreEqual(new[] { "original marker", "nested marker" }, order);
        Assert.AreEqual(2, wireAtLastAttempt);
        Ordered(Encoding.UTF8.GetString(host.Context.Session.GetMemoryOutput()), "original marker", "nested marker");
    }

    [TestMethod]
    public async Task DetachedTransportCancellationRejectsBeforeExplicitAndHostCleanup()
    {
        await using HostedRuntimeDriver driver = new(options: Settings);
        CliRenderer host = driver.Host;
        int explicitCleanup = 0, shutdownCleanup = 0;
        using OptimizedBuffer unrelated = new(host.Context.ResourceContext, 8, 1);
        await driver.StartAsync();
        await driver.DispatchAsync(() =>
        {
            using ScrollbackSurface disposed = host.CreateScrollbackSurface(1);
            disposed.Root.Add(new CleanupProbe(disposed.Context, () => explicitCleanup++));
            ScrollbackSurface forgotten = host.CreateScrollbackSurface(1);
            forgotten.Root.Add(new CleanupProbe(forgotten.Context, () => shutdownCleanup++));
            Assert.ThrowsExactly<InvalidOperationException>(disposed.Context.Session.CancelTransport);
            Assert.ThrowsExactly<InvalidOperationException>(forgotten.Context.Session.CancelTransport);
            disposed.Append();
            forgotten.Append();
            disposed.Dispose();
            Assert.AreEqual(1, explicitCleanup);
            Assert.AreEqual(0, shutdownCleanup);
        });
        await driver.StopAsync();
        Assert.AreEqual(1, explicitCleanup);
        Assert.AreEqual(1, shutdownCleanup);
        unrelated.DrawText("live", 0, 0, Color.White);
        StringAssert.Contains(unrelated.Capture().ToPlainText(), "live");
    }

    private sealed class CleanupProbe(RenderContext context, Action cleanup) : BoxRenderable(context)
    {
        protected override void DisposeResources() { cleanup(); base.DisposeResources(); }
    }

    private static void Ordered(string wire, params string[] fragments)
    {
        int cursor = 0;
        foreach (string fragment in fragments)
        {
            int index = wire.IndexOf(fragment, cursor, StringComparison.Ordinal);
            Assert.IsTrue(index >= 0, $"No {fragment} after byte/character {cursor} in {wire}");
            cursor = index + fragment.Length;
        }
    }
}
