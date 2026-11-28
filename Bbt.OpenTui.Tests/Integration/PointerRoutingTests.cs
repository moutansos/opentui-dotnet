using Bbt.OpenTui.Input;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;
using Bbt.OpenTui.Text;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class PointerRoutingTests
{
    [TestMethod]
    public async Task OverlayWinsAndClippedChildrenMiss()
    {
        await using HostedRuntimeDriver driver = new(30, 12);
        Panel back = PanelAt(driver, 0, 0, 20, 8);
        Panel front = PanelAt(driver, 4, 2, 10, 4, z: 2);
        Panel clipped = PanelAt(driver, 6, 1, 8, 3);
        front.Layout = front.Layout with { Overflow = Overflow.Hidden };
        front.Add(clipped);
        await driver.StartAsync();

        await driver.InputAsync(Down(5, 3));
        await driver.InputAsync(Move(1, 1));
        await driver.InputAsync(Move(18, 6));
        await driver.InputAsync(Move(12, 2));

        await driver.DispatchAsync(() =>
        {
            // A hit on the overlay reaches the overlay and then its parent; the covered panel is not the target.
            CollectionAssert.AreEqual(new[] { "down", "over", "move" }, Names(front));
            CollectionAssert.AreEqual(new[] { "over", "move", "move", "out" }, back.Events);
            Assert.IsEmpty(clipped.Events);
            Assert.AreEqual("down@1,1", front.Events[0]);
        });
    }

    [TestMethod]
    public async Task DragStaysOnTheCaptureOwnerOutsideItsBounds()
    {
        await using HostedRuntimeDriver driver = new(30, 12);
        Panel source = PanelAt(driver, 0, 0, 8, 4);
        Panel other = PanelAt(driver, 12, 0, 8, 4);
        await driver.StartAsync();

        await driver.InputAsync(Down(1, 1));
        await driver.InputAsync(Drag(3, 1));
        await driver.InputAsync(Drag(20, 2));
        await driver.InputAsync(Up(14, 1));

        await driver.DispatchAsync(() =>
        {
            CollectionAssert.AreEqual(new[] { "down@1,1", "over", "drag@3,1", "drag@20,2", "drag-end", "up" }, source.Events);
            CollectionAssert.AreEqual(new[] { "drop@2,1" }, other.Events);
            Assert.AreEqual(new CellPoint(20, 2), source.DragPosition);
            Assert.AreSame(source, other.LastSource);
            Assert.AreSame(source, source.LastSource);
            Assert.IsNull(driver.Host.Context.Captured);
        });
    }

    [TestMethod]
    public async Task OtherButtonReleasesDoNotEndLeftCaptureButUnidentifiedReleasesDo()
    {
        await using HostedRuntimeDriver driver = new(30, 12);
        Panel source = PanelAt(driver, 0, 0, 8, 4);
        Panel other = PanelAt(driver, 12, 0, 8, 4);
        await driver.StartAsync();
        await driver.InputAsync(Down(1, 1));
        await driver.InputAsync(Drag(3, 1));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Up, 14, 1, MouseButton.Right));
        await driver.DispatchAsync(() =>
        {
            Assert.AreSame(source, driver.Host.Context.Captured);
            Assert.IsFalse(source.Events.Contains("drag-end"));
            Assert.IsEmpty(other.Events);
        });
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Up, 14, 1, MouseButton.None));
        await driver.DispatchAsync(() =>
        {
            Assert.IsNull(driver.Host.Context.Captured);
            Assert.AreEqual(1, source.Events.Count(item => item == "drag-end"));
            CollectionAssert.AreEqual(new[] { "drop@2,1" }, other.Events);
        });
    }

    [TestMethod]
    public async Task RemovingTheCaptureOwnerEndsTheDrag()
    {
        await using HostedRuntimeDriver driver = new(30, 12);
        Panel source = PanelAt(driver, 0, 0, 8, 4);
        Panel other = PanelAt(driver, 12, 0, 8, 4);
        await driver.StartAsync();
        await driver.InputAsync(Down(1, 1));
        await driver.InputAsync(Drag(3, 1));

        await driver.DispatchAsync(() => driver.Host.Root.Remove(source));
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(Drag(14, 1));
        await driver.InputAsync(Up(14, 1));

        await driver.DispatchAsync(() =>
        {
            // Removing the owner ends capture. The frame that publishes the change rechecks hover,
            // and the next reports address the panel now under the pointer.
            CollectionAssert.AreEqual(new[] { "down@1,1", "over", "drag@3,1" }, source.Events, "source " + string.Join(",", source.Events));
            CollectionAssert.AreEqual(new[] { "over", "drag@2,1", "drag-end", "up", "drop@2,1" }, other.Events);
            Assert.IsNull(driver.Host.Context.Captured);
        });
    }

    [TestMethod]
    public async Task HidingTheCaptureOwnerReleasesHover()
    {
        await using HostedRuntimeDriver driver = new(30, 12);
        Panel source = PanelAt(driver, 0, 0, 8, 4);
        await driver.StartAsync();
        await driver.InputAsync(Down(1, 1));
        await driver.InputAsync(Drag(3, 1));

        await driver.DispatchAsync(() => source.Visible = false);
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(Move(1, 1));

        await driver.DispatchAsync(() =>
        {
            CollectionAssert.AreEqual(new[] { "down@1,1", "over", "drag@3,1" }, source.Events);
            Assert.IsNull(driver.Host.Context.Captured);
        });
    }

    [TestMethod]
    public async Task ScrollHitsTheNodeOrFallsBackToFocus()
    {
        await using HostedRuntimeDriver driver = new(30, 12);
        Panel panel = PanelAt(driver, 0, 0, 8, 4);
        Field field = new(driver.Host.Context)
        {
            Layout = new() { Position = PositionType.Absolute, Inset = new() { Left = 20, Top = 6 }, Width = 6, Height = 2 }
        };
        driver.Host.Root.Add(field);
        await driver.StartAsync();
        await driver.DispatchAsync(field.Focus);

        await driver.InputAsync(Scroll(2, 2, ScrollDirection.Down));
        await driver.InputAsync(Scroll(28, 10, ScrollDirection.Up));

        await driver.DispatchAsync(() =>
        {
            CollectionAssert.AreEqual(new[] { "scroll:Down" }, panel.Events);
            CollectionAssert.AreEqual(new[] { "scroll:Up" }, field.Scrolls);
        });
    }

    private sealed class Field : Renderable
    {
        public List<string> Scrolls { get; } = [];
        public Field(RenderContext context) : base(context)
        {
            Focusable = true;
            PointerScroll += (_, pointer) => Scrolls.Add("scroll:" + pointer.Scroll);
        }
    }

    [TestMethod]
    public async Task ResizeRepublishesHitsAndASkippedCommitKeepsThePreviousHits()
    {
        bool blocked = true;
        await using HostedRuntimeDriver driver = new(30, 12, output: SessionOutput.ToWriter(bytes => blocked ? 0 : bytes.Length),
            sessionOptions: new() { ChunkSize = 4096, MaxBytes = 8192, ControlCapacity = 4096 });
        RenderContext scene = driver.Host.Context;
        NativeSession session = scene.Session;
        Panel panel = PanelAt(driver, 0, 0, 8, 4);
        TextRenderable label = new(scene) { StyledContent = new(new StyledChunk("initial", new(Link: "https://example.test/initial"))) };
        panel.Add(label); // A real paint delta ensures a commit needs ordinary output space.
        label.TranslateY = 3;
        try
        {
            session.Write(new byte[(int)session.WriteLimit]);
            await driver.StartAsync();
            await driver.InputAsync(Down(2, 2));
            await driver.DispatchAsync(() =>
            {
                Assert.AreEqual(FrameStatus.Skipped, driver.Attempts.Single().Status);
                Assert.IsEmpty(driver.Frames);
                Assert.IsEmpty(panel.Events);
                Assert.IsNull(scene.HitTest(new(2, 2)));
                blocked = false;
                session.NotifyWritable();
            });
            await driver.RunUntilIdleAsync();
            await driver.InputAsync(Down(2, 2));
            await driver.DispatchAsync(() =>
            {
                CollectionAssert.AreEqual(new[] { "over", "down" }, Names(panel));
                Assert.AreSame(panel, scene.HitTest(new(2, 2)));
                Assert.AreEqual("https://example.test/initial", scene.GetLinkAt(new(0, 3)));
                blocked = true;
                session.Write(new byte[(int)session.WriteLimit]);
                panel.TranslateX = 10;
                label.StyledContent = new(new StyledChunk("moved", new(Link: "https://example.test/moved")));
            });
            await driver.AdvanceAsync();
            await driver.InputAsync(Down(2, 2));
            await driver.InputAsync(Down(12, 2));
            await driver.DispatchAsync(() =>
            {
                Assert.AreEqual(FrameStatus.Skipped, driver.Attempts[^1].Status);
                Assert.AreEqual(1, driver.Frames.Count);
                Assert.AreEqual(10, panel.Bounds.X, "native draft geometry really moved");
                Assert.AreSame(panel, scene.HitTest(new(2, 2)));
                Assert.IsNull(scene.HitTest(new(12, 2)));
                Assert.AreEqual("https://example.test/initial", scene.GetLinkAt(new(0, 3)));
                Assert.IsNull(scene.GetLinkAt(new(10, 3)));
                CollectionAssert.AreEqual(new[] { "over", "down", "down" }, Names(panel));
                blocked = false;
                session.NotifyWritable();
            });
            await driver.RunUntilIdleAsync();
            await driver.DispatchAsync(() =>
            {
                Assert.AreEqual(2, driver.Frames.Count);
                Assert.IsNull(scene.HitTest(new(2, 2)));
                Assert.AreSame(panel, scene.HitTest(new(12, 2)));
                Assert.AreEqual("https://example.test/moved", scene.GetLinkAt(new(10, 3)));
                panel.TranslateX = 0;
            });

            await driver.ResizeAsync(40, 16);
            await driver.DispatchAsync(() => Assert.IsNull(scene.HitTest(new(2, 2)), "native resize invalidates hits until presentation"));
            await driver.RunUntilIdleAsync();
            await driver.DispatchAsync(panel.Events.Clear);
            await driver.InputAsync(Down(2, 2));
            await driver.DispatchAsync(() =>
            {
                Assert.IsTrue(panel.Events[0].StartsWith("down@"), string.Join(",", panel.Events));
                Assert.AreEqual(40, panel.Parent!.Bounds.Width, $"events {string.Join(",", panel.Events)} width {panel.Parent!.Bounds.Width}");
            });
        }
        finally { await scene.ResourceContext.InvokeAsync(() => { blocked = false; session.NotifyWritable(); }); }
    }

    [TestMethod]
    public async Task HostMouseSenderIsTheRenderer()
    {
        await using HostedRuntimeDriver driver = new(30, 12);
        object? sender = null;
        driver.Host.Mouse += (source, _) => sender = source;
        await driver.StartAsync();

        await driver.InputAsync(Move(1, 1));

        Assert.AreSame(driver.Host, sender);
    }

    [TestMethod]
    public async Task AncestorStopAndDefaultAreIndependent()
    {
        await using HostedRuntimeDriver driver = new(30, 12);
        Panel parent = PanelAt(driver, 0, 0, 20, 8);
        Panel child = PanelAt(driver, 2, 2, 6, 3);
        parent.Add(child);
        child.PointerDown += (_, pointer) => pointer.StopPropagation();
        await driver.StartAsync();

        await driver.InputAsync(Down(3, 3));

        await driver.DispatchAsync(() =>
        {
            CollectionAssert.AreEqual(new[] { "down" }, Names(child), string.Join(",", child.Events));
            Assert.IsTrue(child.SawDefault);
            Assert.IsEmpty(parent.Events);
        });
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DeliveredHoverAndFocusPrecedeQueuedMouseAndResize(bool resize)
    {
        bool writable = true;
        await using HostedRuntimeDriver driver = new(30, 12, output: SessionOutput.ToWriter(bytes => writable ? bytes.Length : 0));
        RenderContext scene = driver.Host.Context;
        NativeSession session = scene.Session;
        Panel old = PanelAt(driver, 0, 0, 8, 4);
        Panel next = PanelAt(driver, 12, 0, 8, 4, z: 2);
        TextRenderable label = new(scene) { Content = "old" };
        next.Add(label);
        List<string> order = [];
        next.Focusable = true;
        old.PointerOut += (_, _) => order.Add("out");
        next.PointerOver += (_, _) => { order.Add("over"); next.Focus(); };
        next.GotFocus += (_, _) => order.Add("focus");
        old.PointerDown += (_, _) => order.Add("old-down");
        next.PointerDown += (_, _) => order.Add("down");
        next.KeyDown += (_, _) => order.Add("key");
        driver.Host.Resized += (_, size) => { if (size.Width != 30) order.Add("resize"); };
        driver.Host.FrameRendered += (_, frame) =>
        {
            if (frame.FrameId != 2) return;
            Assert.AreSame(next, scene.HitTest(new(2, 2)));
            Assert.AreSame(next, driver.Host.Focused);
            Assert.AreEqual(30, session.RendererState.Width);
            order.Add("frame");
            if (resize) driver.Host.Resize(32, 12);
        };
        try
        {
            await driver.StartAsync();
            await driver.InputAsync(Move(2, 2));
            await driver.DispatchAsync(() =>
            {
                writable = false;
                next.TranslateX = -12;
                label.Content = "new";
            });
            await driver.AdvanceAsync();
            await driver.InputAsync(Down(2, 2));
            await driver.DispatchAsync(() =>
            {
                Assert.AreEqual(FrameStatus.Pending, driver.Attempts[^1].Status);
                Assert.AreSame(old, scene.HitTest(new(2, 2)));
                CollectionAssert.AreEqual(new[] { "old-down" }, order);
                writable = true;
                session.NotifyWritable();
                // This report is queued after native ACK but ahead of the progress pulse
                // posted by that ACK. Use the actual decoder path for the due report.
                driver.Host.Post(() =>
                {
                    Assert.IsFalse(session.RendererState.FramePending);
                    Assert.AreEqual(1, driver.Frames.Count);
                    driver.Host.InjectInput("\x1b[<0;3;3Ma"u8.ToArray());
                });
            });
            CollectionAssert.AreEqual(resize
                ? new[] { "old-down", "out", "over", "focus", "frame", "resize", "key" }
                : new[] { "old-down", "out", "over", "focus", "frame", "down", "key" }, order);
        }
        finally { await scene.ResourceContext.InvokeAsync(() => { writable = true; session.NotifyWritable(); }); }
    }

    [TestMethod]
    [DataRow(false, false, TerminalInputParserMode.Managed)]
    [DataRow(true, false, TerminalInputParserMode.Managed)]
    [DataRow(true, true, TerminalInputParserMode.Managed)]
    [DataRow(false, false, TerminalInputParserMode.Native)]
    [DataRow(true, false, TerminalInputParserMode.Native)]
    [DataRow(true, true, TerminalInputParserMode.Native)]
    public async Task OwnerFifoOutputInterruptionPrecedesInput(bool afterDelivery, bool cancel, TerminalInputParserMode mode)
    {
        const byte fail = 0xfe;
        bool writable = true, rejectFrame = false;
        await using HostedRuntimeDriver driver = new(20, 6, input: new() { ParserMode = mode }, output: SessionOutput.ToWriter(bytes =>
            !writable ? 0 : rejectFrame || bytes[0] == fail ? -1 : bytes.Length));
        var host = driver.Host;
        RenderContext scene = host.Context;
        NativeSession session = scene.Session;
        Panel old = PanelAt(driver, 0, 0, 6, 4);
        Panel next = PanelAt(driver, 10, 0, 6, 4, z: 2);
        TextRenderable label = new(scene) { StyledContent = new(new StyledChunk("old", new(Link: "https://example.test/delivered"))) };
        next.Add(label);
        List<string> order = [];
        Exception? nativeFailure = null;
        old.PointerOut += (_, _) => order.Add("out");
        next.PointerOver += (_, _) => order.Add("over");
        old.PointerDown += (_, _) => order.Add("old-down");
        next.PointerDown += (_, _) => order.Add("new-down");
        host.Mouse += (_, mouse) => { if (mouse.Kind == MouseEventKind.Down) order.Add("mouse"); };
        host.KeyDown += (_, _) => order.Add("key");
        host.FrameRendered += (_, frame) => { if (frame.FrameId == 2) order.Add("frame"); };
        try
        {
            await driver.StartAsync();
            await driver.InputAsync("\x1b[<35;3;3M"); // Establish hover on the old target.
            await driver.DispatchAsync(() =>
            {
                writable = false;
                next.TranslateX = -10;
                label.StyledContent = new(new StyledChunk("new", new(Link: "https://example.test/next")));
            });
            await driver.AdvanceAsync();
            await driver.DispatchAsync(() => Assert.AreEqual(FrameStatus.Pending, driver.Attempts[^1].Status));
            await host.InvokeAsync(() =>
            {
                writable = true;
                rejectFrame = !afterDelivery;
                session.NotifyWritable(); // Queue the native drain first, then input ahead of the host pulse.
                host.Post(() =>
                {
                    Assert.AreEqual(1, driver.Frames.Count, "host progress has not published frame 2");
                    Assert.AreEqual(afterDelivery ? 2UL : 1UL, session.RendererState.PresentedFrames);
                    Assert.AreSame(afterDelivery ? next : old, scene.HitTest(new(2, 2)));
                    if (cancel)
                    {
                        session.CancelTransport();
                        Assert.AreEqual(SessionState.Cancelled, session.State);
                    }
                    else
                    {
                        if (afterDelivery)
                        {
                            // A distinct, later packet fails after the native frame endpoint but
                            // before the pending host notification is allowed to run.
                            session.Write([fail]);
                            Assert.ThrowsExactly<NativeException>(() => session.Pump());
                        }
                        Assert.AreEqual(SessionState.Failed, session.State);
                        Assert.AreSame(afterDelivery ? next : old, scene.HitTest(new(2, 2)));
                        Assert.AreEqual(afterDelivery ? "new" : "old", host.CaptureFrame().GetText(afterDelivery ? 0 : 10, 0, 3));
                        Assert.AreEqual(OT_OUTPUT_FAILED, Assert.ThrowsExactly<NativeException>(() => scene.GetLinkAt(new(1, 0))).Error.Status);
                        Assert.AreEqual(OT_OUTPUT_FAILED, Assert.ThrowsExactly<NativeException>(() => scene.GetLinkIdAt(new(-1, 0))).Error.Status);
                        nativeFailure = session.OutputFailure;
                    }
                    order.Add("input");
                    try
                    {
                        host.InjectInput("\x1b[<0;3;3Ma"u8.ToArray());
                        order.Add("returned");
                    }
                    finally { order.Add("batch-exit"); }
                });
            });
            if (cancel) await Assert.ThrowsExactlyAsync<ObjectDisposedException>(driver.JoinAsync);
            else
            {
                NativeException error = await Assert.ThrowsExactlyAsync<NativeException>(driver.JoinAsync);
                Assert.AreSame(nativeFailure, error);
                Assert.AreEqual(OT_OUTPUT_FAILED, error.Error.Status);
            }
            CollectionAssert.AreEqual(afterDelivery ? new[] { "input", "frame", "batch-exit" } : new[] { "input", "batch-exit" }, order);
            CollectionAssert.AreEqual(afterDelivery ? new long[] { 1, 2 } : new long[] { 1 }, driver.Frames.Select(frame => frame.FrameId).ToArray());
        }
        finally { if (!session.IsDestroyed && !cancel) session.CancelTransport(); }
    }

    [TestMethod]
    [DataRow(TerminalInputParserMode.Managed)]
    [DataRow(TerminalInputParserMode.Native)]
    [DataRow(TerminalInputParserMode.Shadow)]
    public async Task TransportLossDuringInputAbortsRemainingReports(TerminalInputParserMode mode)
    {
        const byte fail = 0xfe;
        await using HostedRuntimeDriver driver = new(input: new() { ParserMode = mode }, output: SessionOutput.ToWriter(bytes => bytes[0] == fail ? -1 : bytes.Length));
        var host = driver.Host;
        NativeSession session = host.Context.Session;
        List<string> order = [];
        host.Mouse += (_, _) => order.Add("mouse");
        host.KeyDown += (_, key) =>
        {
            order.Add(key.Key);
            if (key.Key != "a") return;
            session.Write([fail]);
            Assert.ThrowsExactly<NativeException>(() => session.Pump());
        };
        try
        {
            await driver.StartAsync();
            host.Post(() => host.InjectInput("a\x1b[<0;3;3Mb"u8.ToArray()));
            NativeException error = await Assert.ThrowsExactlyAsync<NativeException>(driver.JoinAsync);
            Assert.AreEqual(OT_OUTPUT_FAILED, error.Error.Status);
            CollectionAssert.AreEqual(new[] { "a" }, order);
        }
        finally { session.CancelTransport(); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task HoverInterruptionDuringDuePublication(bool throwFromHandler)
    {
        bool writable = true;
        await using HostedRuntimeDriver driver = new(20, 6, output: SessionOutput.ToWriter(bytes => writable ? bytes.Length : 0));
        var host = driver.Host;
        RenderContext scene = host.Context;
        NativeSession session = scene.Session;
        Panel old = PanelAt(driver, 0, 0, 6, 4);
        Panel next = PanelAt(driver, 10, 0, 6, 4, z: 2);
        TextRenderable label = new(scene) { Content = "old" };
        next.Add(label);
        List<string> order = [];
        var marker = new IOException("hover handler");
        old.PointerOut += (_, _) =>
        {
            order.Add("out");
            Assert.AreEqual(2UL, session.RendererState.PresentedFrames);
            if (throwFromHandler) throw marker;
            session.CancelTransport();
        };
        old.PointerOut += (_, _) => order.Add("second-out");
        next.PointerOver += (_, pointer) =>
        {
            order.Add("over");
            _ = scene.HitTest(pointer.Position);
        };
        next.PointerDown += (_, _) => order.Add("down");
        host.Mouse += (_, mouse) => { if (mouse.Kind == MouseEventKind.Down) order.Add("mouse"); };
        host.KeyDown += (_, _) => order.Add("key");
        host.FrameRendered += (_, frame) => { if (frame.FrameId == 2) order.Add("frame"); };
        try
        {
            await driver.StartAsync();
            await driver.InputAsync("\x1b[<35;3;3M");
            await driver.DispatchAsync(() => { writable = false; next.TranslateX = -10; label.Content = "new"; });
            await driver.AdvanceAsync();
            await host.InvokeAsync(() =>
            {
                writable = true;
                session.NotifyWritable();
                host.Post(() =>
                {
                    Assert.AreEqual(1, driver.Frames.Count);
                    Assert.AreEqual(2UL, session.RendererState.PresentedFrames);
                    host.InjectInput("\x1b[<0;3;3Ma"u8.ToArray());
                });
            });
            if (throwFromHandler) Assert.AreSame(marker, await Assert.ThrowsExactlyAsync<IOException>(driver.JoinAsync));
            else await Assert.ThrowsExactlyAsync<ObjectDisposedException>(driver.JoinAsync);
            CollectionAssert.AreEqual(throwFromHandler ? new[] { "out" } : new[] { "out", "frame" }, order);
            Assert.AreEqual(throwFromHandler ? 1 : 2, driver.Frames.Count);
        }
        finally
        {
            if (throwFromHandler) await scene.ResourceContext.InvokeAsync(() => { writable = true; session.NotifyWritable(); });
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PostEncodeRejectionAdvancesLinksButNotDeliveredHitsOrCapture(bool oversize)
    {
        using RenderContext scene = new(new NativeSession(100, 2, SessionOutput.MemoryOutput(), new()
        { ChunkSize = 128, MaxBytes = 512, SpanCapacity = 8, ControlCapacity = 0 }));
        TextRenderable text = new(scene) { Layout = new() { Width = 85, Height = 1 } };
        const string oldUrl = "https://example.test/previous";
        const string newUrl = "https://example.test/unpresented";
        text.Add("a", new(Link: oldUrl));
        scene.Root.Add(text);
        Assert.IsNotNull(await scene.Render().Presentation.WaitAsync(TimeSpan.FromSeconds(10)));
        uint oldId = scene.GetLinkIdAt(new(0, 0));
        Assert.AreEqual(oldUrl, scene.GetLinkAt(new(0, 0)));

        // 384 bytes occupy part of the native queue: prepare succeeds, encode
        // synchronizes CURRENT, then this short encode will not fit. The larger
        // encode specifically exceeds the entire queue even with no prior bytes.
        FrameSubmission? rejected = null;
        await scene.ResourceContext.InvokeAsync(() =>
        {
            if (!oversize) scene.Session.Write(new byte[384]);
            text.TranslateX = 15;
            text.StyledContent = new(Enumerable.Range(0, oversize ? 85 : 10).Select(i => new StyledChunk("X", new(
                Foreground: i % 2 == 0 ? Color.Rgb(255, 0, 0) : Color.White, Link: newUrl))).ToArray());
            rejected = scene.Render();
        });
        Assert.AreEqual(oversize ? FrameStatus.Failed : FrameStatus.Skipped, rejected!.Status);
        Assert.IsNull(await rejected.Presentation.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.AreEqual(1UL, scene.Session.RendererState.PresentedFrames);
        Assert.AreSame(text, scene.HitTest(new(0, 0)));
        Assert.IsNull(scene.HitTest(new(95, 0)));
        Assert.AreEqual("a", scene.Session.CaptureFrame().GetText(0, 0, 1));
        Assert.AreEqual(0u, scene.GetLinkIdAt(new(0, 0)));
        Assert.AreEqual(newUrl, scene.GetLinkAt(new(15, 0)));
        Assert.AreEqual(OT_INVALID_ARGUMENT, QueryUrlStatus(scene.Session, oldId));
        Assert.AreEqual(SessionState.Open, scene.Session.State);
    }

    [TestMethod]
    public async Task PreventedDragAndSelfHidingDoNotCaptureAndDetachReleasesOnce()
    {
        await using HostedRuntimeDriver driver = new();
        Panel panel = PanelAt(driver, 0, 0, 8, 3);
        int phase = 0;
        panel.PointerDrag += (_, drag) =>
        {
            if (phase == 0) drag.PreventDefault();
            if (phase == 1) panel.Visible = false;
        };
        await driver.StartAsync();
        await driver.InputAsync(Drag(1, 1));
        Assert.IsNull(driver.Host.Context.Captured);
        Assert.IsFalse(await driver.ReadAsync(() => panel.SawDragDefault));
        await driver.DispatchAsync(() => phase++);
        await driver.InputAsync(Drag(1, 1));
        Assert.IsNull(driver.Host.Context.Captured);
        Assert.IsFalse(await driver.ReadAsync(() => panel.SawDragDefault));
        await driver.DispatchAsync(() => { phase++; panel.Visible = true; });
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(Drag(1, 1));
        Assert.AreSame(panel, driver.Host.Context.Captured);
        await driver.RunUntilIdleAsync();
        Assert.IsNull(driver.Host.Context.HitTest(new(1, 1)), "native paint excludes the captured number");
        await driver.DispatchAsync(() => driver.Host.Root.Remove(panel));
        await driver.InputAsync(Up(1, 1));
        Assert.IsNull(driver.Host.Context.Captured);
        Assert.AreEqual(1, await driver.ReadAsync(() => panel.CaptureLosses));
    }

    [TestMethod]
    public async Task EncoderLinksCanLeadPresentedHitsAndCopiesOutliveTheLink()
    {
        bool writable = true;
        await using HostedRuntimeDriver driver = new(20, 4, output: SessionOutput.ToWriter(bytes => writable ? bytes.Length : 0));
        RenderContext scene = driver.Host.Context;
        NativeSession session = scene.Session;
        TextRenderable text = new(scene) { Layout = new() { Width = 8, Height = 1 } };
        const string oldUrl = "https://example.test/é界";
        string newUrl = "https://example.test/" + new string('a', 491); // checked 512-byte maximum
        text.Add("old", new(Link: oldUrl));
        scene.Root.Add(text);
        Assert.IsNull(scene.HitTest(new(1, 0)));
        Assert.AreEqual(0u, scene.GetLinkIdAt(new(1, 0)));
        try
        {
            await driver.StartAsync();
            uint oldId = scene.GetLinkIdAt(new(1, 0));
            string? copied = scene.GetLinkAt(new(1, 0));
            Assert.AreNotEqual(0u, oldId);
            Assert.AreEqual(oldUrl, copied);
            foreach (CellPoint oob in new CellPoint[] { new(-1, 0), new(0, -1), new(20, 0), new(0, 4), new(int.MaxValue, int.MaxValue) })
            {
                Assert.IsNull(scene.HitTest(oob));
                Assert.AreEqual(0u, scene.GetLinkIdAt(oob));
                Assert.IsNull(scene.GetLinkAt(oob));
            }
            await driver.DispatchAsync(() =>
            {
                writable = false;
                text.TranslateX = 10;
                text.StyledContent = new(new StyledChunk("new", new(Link: newUrl)));
                Assert.AreEqual(oldId, scene.GetLinkIdAt(new(1, 0)), "mutation alone does not encode");
            });
            await driver.AdvanceAsync();
            await driver.DispatchAsync(() =>
            {
                Assert.AreEqual(FrameStatus.Pending, driver.Attempts[^1].Status);
                Assert.AreEqual(1, driver.Frames.Count);
                Assert.AreEqual("old", driver.Host.CaptureFrame().GetText(0, 0, 3));
                Assert.AreSame(text, scene.HitTest(new(1, 0)));
                Assert.IsNull(scene.HitTest(new(11, 0)));
                Assert.IsNull(scene.GetLinkAt(new(1, 0)));
                Assert.AreEqual(newUrl, scene.GetLinkAt(new(11, 0)));
                Assert.AreNotEqual(oldId, scene.GetLinkIdAt(new(11, 0)));
                writable = true;
                session.NotifyWritable();
            });
            await driver.RunUntilIdleAsync();
            Assert.AreSame(text, scene.HitTest(new(11, 0)));
            await driver.DispatchAsync(text.Dispose);
            Assert.IsNull(scene.HitTest(new(11, 0)), "destroyed native target cannot receive its old hit");
            Assert.AreEqual(newUrl, scene.GetLinkAt(new(11, 0)), "cells, not live renderables, own link lookup");
            await driver.RunUntilIdleAsync();
            Assert.AreEqual(0u, scene.GetLinkIdAt(new(11, 0)));
            Assert.IsNull(scene.GetLinkAt(new(11, 0)));
            Assert.AreEqual(OT_INVALID_ARGUMENT, QueryUrlStatus(session, oldId));
            Assert.AreEqual(oldUrl, copied);
        }
        finally { await scene.ResourceContext.InvokeAsync(() => { writable = true; session.NotifyWritable(); }); }
    }

    [TestMethod]
    public unsafe void HitFiltersDetachedHiddenAndUnmappedTargetsWithoutFallingThrough()
    {
        using RenderContext scene = new(10, 4);
        BoxRenderable back = new(scene) { Layout = new() { Width = 8, Height = 3 } };
        BoxRenderable front = new(scene) { Layout = new() { Position = PositionType.Absolute, Width = 5, Height = 2 }, ZIndex = 2 };
        scene.Root.Add(back);
        scene.Root.Add(front);
        CellPoint position = new(1, 1);
        Present();
        Assert.AreSame(front, scene.HitTest(position));
        front.Visible = false;
        Assert.IsNull(scene.HitTest(position));
        front.Visible = true;
        scene.Root.Remove(front);
        Assert.IsNull(scene.HitTest(position));
        Present();
        Assert.AreSame(back, scene.HitTest(position));
        scene.Session.WithScene((owner, session, root) =>
        {
            ot_handle foreign = default;
            owner.Check(Native.ot_scene_create_node(owner.Pointer, &session, OT_SCENE_BOX, uint.MaxValue, &foreign), "fixture unmapped node");
            owner.Register(foreign, NativeResourceKind.SceneNode, owningSession: session);
            owner.Check(Native.ot_scene_set_style(owner.Pointer, &foreign, OT_STYLE_DIMENSION, OT_DIMENSION_HEIGHT, 0, OT_UNIT_POINT, 1, 0), "fixture height");
            owner.Check(Native.ot_scene_move_node(owner.Pointer, &foreign, &root, 1), "fixture attach unmapped node");
            return 0;
        });
        Present();
        Assert.IsNull(scene.HitTest(new(1, 3)), "native number without a managed identity");
        using Renderer renderer = new(scene.Session);
        Assert.AreEqual(uint.MaxValue, renderer.CheckHit(1, 3));

        void Present() => Assert.IsNotNull(scene.Render().Presentation.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult());
    }

    private static unsafe int QueryUrlStatus(NativeSession session, uint id) => session.WithHandle((owner, _) =>
    {
        uint length = 0;
        return Native.ot_context_get_link_url(owner.Pointer, id, null, 0, &length);
    });

    private static Panel PanelAt(HostedRuntimeDriver driver, int x, int y, int width, int height, int z = 0)
    {
        Panel panel = new(driver.Host.Context)
        {
            Layout = new()
            {
                Position = PositionType.Absolute,
                Inset = new() { Left = x, Top = y },
                Width = width,
                Height = height
            },
            ZIndex = z
        };
        driver.Host.Root.Add(panel);
        return panel;
    }

    private static string[] Names(Panel panel) => panel.Events.Select(name => name.Split('@')[0]).ToArray();

    private static MouseEventArgs Down(int x, int y) => new(MouseEventKind.Down, x, y, MouseButton.Left);
    private static MouseEventArgs Up(int x, int y) => new(MouseEventKind.Up, x, y, MouseButton.Left);
    private static MouseEventArgs Move(int x, int y) => new(MouseEventKind.Move, x, y);
    private static MouseEventArgs Drag(int x, int y) => new(MouseEventKind.Drag, x, y, MouseButton.Left);
    private static MouseEventArgs Scroll(int x, int y, ScrollDirection direction) =>
        new(MouseEventKind.Scroll, x, y, scroll: direction);

    private sealed class Panel : BoxRenderable
    {
        public List<string> Events { get; } = [];
        public CellPoint LastLocal { get; private set; }
        public CellPoint LastPosition { get; private set; }
        public CellPoint DragPosition { get; private set; }
        public Renderable? LastSource { get; private set; }
        public bool SawDefault { get; private set; }
        public bool SawDragDefault { get; private set; }
        public int CaptureLosses { get; private set; }

        public Panel(RenderContext context) : base(context)
        {
            PointerDown += (_, pointer) => Record("down", pointer);
            PointerUp += (_, pointer) => Record("up", pointer);
            PointerMove += (_, pointer) => Record("move", pointer);
            PointerDrag += (_, pointer) => Record("drag", pointer);
            PointerDragEnd += (_, pointer) => Record("drag-end", pointer);
            PointerDrop += (_, pointer) => Record("drop", pointer);
            PointerOver += (_, pointer) => Record("over", pointer);
            PointerOut += (_, pointer) => Record("out", pointer);
            PointerScroll += (_, pointer) => Record("scroll:" + pointer.Scroll, pointer);
        }

        protected override void OnPointer(PointerEventArgs pointer)
        {
            SawDefault = true;
            if (pointer.Kind == PointerEventKind.Drag) SawDragDefault = true;
        }

        protected override void OnPointerCaptureLost() => CaptureLosses++;

        private void Record(string name, PointerEventArgs pointer)
        {
            Events.Add(pointer.Kind is PointerEventKind.Down or PointerEventKind.Drag or PointerEventKind.Drop
                ? $"{name}@{pointer.LocalPosition.X},{pointer.LocalPosition.Y}" : name);
            LastLocal = pointer.LocalPosition;
            LastPosition = pointer.Position;
            if (pointer.Kind == PointerEventKind.Drag) DragPosition = pointer.Position;
            if (pointer.Source is not null) LastSource = pointer.Source;
        }
    }
}
