using System.Text;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class ScrollBarRenderableTests
{
    private static ScrollBarRenderable Attach(HostedRuntimeDriver driver, ScrollOrientation orientation = ScrollOrientation.Vertical)
    {
        ScrollBarRenderable bar = new(driver.Host.Context, orientation)
        {
            Layout = orientation == ScrollOrientation.Vertical ? new() { Width = 1, Height = 10 } : new() { Width = 10, Height = 1 },
            ScrollSize = 100, ViewportSize = 20, ShowArrows = true, ScrollStep = 3
        };
        driver.Host.Root.Add(bar);
        return bar;
    }

    private static Task Mouse(HostedRuntimeDriver driver, MouseEventKind kind, int x, int y, MouseButton button = MouseButton.Left) =>
        driver.InputAsync(new MouseEventArgs(kind, x, y, button));

    [TestMethod]
    [DataRow(ScrollOrientation.Vertical)]
    [DataRow(ScrollOrientation.Horizontal)]
    public async Task NativeTrackAndArrowsPaintHitAndReset(ScrollOrientation orientation)
    {
        await using HostedRuntimeDriver driver = new(20, 14);
        ScrollBarRenderable bar = Attach(driver, orientation);
        Color arrow = Color.Rgb(8, 112, 225), thumb = Color.Rgb(55, 212, 74), track = Color.Rgb(23, 55, 87);
        bar.StartArrowOptions = new() { Glyph = new Rune('-'), ForegroundColor = arrow, Attributes = TextAttributes.Bold };
        bar.EndArrowOptions = new() { Glyph = new Rune('+'), ForegroundColor = arrow, BackgroundColor = track };
        bar.TrackOptions = new() { ForegroundColor = thumb, BackgroundColor = track };
        bool vertical = orientation == ScrollOrientation.Vertical;
        CellPoint end = vertical ? new(0, 9) : new(9, 0);
        await driver.StartAsync();
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual("-", frame[0, 0].Text);
        Assert.AreEqual(arrow, frame[0, 0].Foreground);
        Assert.AreEqual(TextAttributes.Bold, frame[0, 0].Attributes);
        Assert.AreEqual("+", frame[end.X, end.Y].Text);
        Assert.AreEqual(track, frame[end.X, end.Y].Background);
        Assert.AreEqual("█", vertical ? frame[0, 1].Text : frame[1, 0].Text);
        Assert.AreEqual(vertical ? "▀" : "▌", vertical ? frame[0, 2].Text : frame[2, 0].Text);
        Assert.AreEqual(thumb, vertical ? frame[0, 2].Foreground : frame[2, 0].Foreground);
        await driver.DispatchAsync(() =>
        {
            Assert.AreSame(bar, driver.Host.Context.HitTest(end));
            Assert.AreEqual(vertical ? new CellRect(0, 1, 1, 8) : new CellRect(1, 0, 8, 1), bar.TrackBounds);
            Assert.AreEqual(vertical ? new CellRect(0, 1, 1, 2) : new CellRect(1, 0, 2, 1), bar.ThumbBounds);
            Assert.AreEqual(0, bar.Children.Count);
            Assert.ThrowsExactly<InvalidOperationException>(() => bar.Add(new Renderable(bar.Context)));
            var accepted = bar.StartArrowOptions;
            NativeException error = Assert.ThrowsExactly<NativeException>(() => bar.StartArrowOptions = new() { Attributes = (TextAttributes)256 });
            Assert.AreEqual("ot_scene_set_arrow", error.Error.Operation);
            Assert.ThrowsExactly<ArgumentException>(() => bar.StartArrowOptions = new() { Glyph = new Rune('界') });
            Assert.ThrowsExactly<ArgumentException>(() => bar.StartArrowOptions = new() { Glyph = new Rune('\u2028') });
            Assert.ThrowsExactly<ArgumentException>(() => bar.StartArrowOptions = new() { Glyph = new Rune('\u2029') });
            Assert.AreSame(accepted, bar.StartArrowOptions);
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => bar.TrackOptions = new() { ViewportSize = double.NaN });
            NativeException trackError = Assert.ThrowsExactly<NativeException>(() => bar.ThumbColor = new(0x100, 0, 0, 255));
            Assert.AreEqual("ot_scene_set_slider", trackError.Error.Operation);
            Assert.AreEqual(thumb, bar.ThumbColor);
            bar.RequestRender();
        });
        await driver.RunUntilIdleAsync();
        Assert.AreEqual(0, frame.Diff(await driver.CaptureAsync()).Count);
        await Mouse(driver, MouseEventKind.Down, end.X, end.Y);
        await Mouse(driver, MouseEventKind.Up, 19, 13);
        await driver.DispatchAsync(() =>
        {
            Assert.AreSame(bar, driver.Host.Context.Focused);
            Assert.AreEqual(3, bar.ScrollPosition);
            Assert.IsNull(driver.Host.Context.Captured);
            bar.StartArrowOptions = bar.EndArrowOptions = null;
            bar.TrackOptions = null;
        });
        await driver.RunUntilIdleAsync();
        frame = await driver.CaptureAsync();
        Assert.AreEqual(vertical ? "▲" : "◀", frame[0, 0].Text);
        Assert.AreEqual(vertical ? "▼" : "▶", frame[end.X, end.Y].Text);
        Assert.AreEqual(TextAttributes.None, frame[0, 0].Attributes);
        await driver.DispatchAsync(() => bar.ShowArrows = false);
        await driver.RunUntilIdleAsync();
        frame = await driver.CaptureAsync();
        Assert.AreEqual(vertical ? "▄" : "▐", frame[0, 0].Text);
        Assert.AreEqual(bar.Bounds, bar.TrackBounds);
        await Mouse(driver, MouseEventKind.Down, end.X, end.Y);
        await Mouse(driver, MouseEventKind.Up, end.X, end.Y);
        Assert.AreEqual(13, bar.ScrollPosition, "The old arrow cell is now native track and pages by half a viewport");
    }

    [TestMethod]
    public async Task HeldArrowUsesHostClockAndLatestPositionAndStep()
    {
        await using HostedRuntimeDriver driver = new(12, 12);
        ScrollBarRenderable bar = Attach(driver);
        List<(int Previous, int Next, ScrollChangeReason Reason)> changes = [];
        bar.PositionChanged += (_, e) => changes.Add((e.PreviousPosition, e.Position, e.Reason));
        await driver.StartAsync();
        await driver.InputAsync("\x1b[<0;1;10M"); // Raw end arrow press.
        Assert.AreSame(bar, driver.Host.Context.Captured);
        Assert.AreEqual(3, bar.ScrollPosition);
        await Mouse(driver, MouseEventKind.Up, 11, 11, MouseButton.Right);
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(499));
        Assert.AreEqual(3, bar.ScrollPosition);
        await driver.DispatchAsync(() => { bar.ScrollPosition = 20; bar.ScrollStep = 7; });
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(1));
        Assert.AreEqual(27, bar.ScrollPosition);
        await Mouse(driver, MouseEventKind.Drag, 11, 11);
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(199));
        Assert.AreEqual(27, bar.ScrollPosition);
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(1));
        Assert.AreEqual(34, bar.ScrollPosition);
        await Mouse(driver, MouseEventKind.Up, 11, 11, MouseButton.None);
        await driver.RunUntilIdleAsync();
        await driver.AdvanceAsync(TimeSpan.FromSeconds(1));
        Assert.IsNull(driver.Host.Context.Captured);
        CollectionAssert.AreEqual(new[]
        {
            (0, 3, ScrollChangeReason.Arrow), (3, 20, ScrollChangeReason.Programmatic),
            (20, 27, ScrollChangeReason.Arrow), (27, 34, ScrollChangeReason.Arrow)
        }, changes.ToArray());
        Assert.IsTrue((await driver.StateAsync()).IsIdle);
        await Mouse(driver, MouseEventKind.Down, 0, 0);
        await Mouse(driver, MouseEventKind.Up, 0, 0);
        Assert.AreEqual(27, bar.ScrollPosition);
    }

    [TestMethod]
    [DataRow("hide")]
    [DataRow("detach")]
    [DataRow("disable")]
    [DataRow("unfocusable")]
    [DataRow("dispose")]
    [DataRow("arrows")]
    [DataRow("repeat")]
    public async Task EligibilityAndRepeatSwitchCancelTheOldHold(string operation)
    {
        await using HostedRuntimeDriver driver = new(12, 12);
        ScrollBarRenderable bar = Attach(driver);
        int changes = 0;
        bar.PositionChanged += (_, change) => { if (change.Reason == ScrollChangeReason.Arrow) changes++; };
        await driver.StartAsync();
        await Mouse(driver, MouseEventKind.Down, 0, 9);
        Assert.AreEqual(1, changes);
        await driver.DispatchAsync(() =>
        {
            // Queue a due callback first, then revoke the hold before the queued owner turn.
            driver.Clock.Advance(TimeSpan.FromMilliseconds(500));
            switch (operation)
            {
                case "hide": bar.Visible = false; bar.ResetVisibilityControl(); break;
                case "detach": driver.Host.Root.Remove(bar); driver.Host.Root.Add(bar); break;
                case "disable": bar.SetAxisEnabled(false); bar.SetAxisEnabled(true); break;
                case "unfocusable": bar.Focusable = false; break;
                case "dispose": bar.Dispose(); break;
                case "arrows": bar.ShowArrows = false; bar.ShowArrows = true; break;
                case "repeat": bar.ArrowRepeatEnabled = false; bar.ArrowRepeatEnabled = true; break;
            }
            if (operation != "repeat") Assert.IsNull(driver.Host.Context.Captured);
        });
        await driver.RunUntilIdleAsync();
        await driver.AdvanceAsync(TimeSpan.FromSeconds(1));
        Assert.AreEqual(1, changes);
        if (operation == "unfocusable")
        {
            Assert.AreSame(bar, driver.Host.Context.HitTest(new(0, 9)));
            await Mouse(driver, MouseEventKind.Drag, 0, 9);
            Assert.IsNull(driver.Host.Context.Captured);
            await driver.DispatchAsync(() => bar.Focusable = true);
        }
        await Mouse(driver, MouseEventKind.Up, 11, 11);
        if (operation == "dispose") return;
        await driver.RunUntilIdleAsync();
        await Mouse(driver, MouseEventKind.Down, 0, 9);
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(500));
        Assert.AreEqual(3, changes, "A new press starts a new repeat schedule");
        await Mouse(driver, MouseEventKind.Up, 11, 11);
        await driver.RunUntilIdleAsync();
    }

    [TestMethod]
    public async Task StopDuringRepeatCancelsTimerAndCapture()
    {
        await using HostedRuntimeDriver driver = new(12, 12);
        ScrollBarRenderable bar = Attach(driver);
        bar.PositionChanged += (_, change) => { if (change.Position == 6) driver.Host.Stop(); };
        await driver.StartAsync();
        await Mouse(driver, MouseEventKind.Down, 0, 9);
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(500));
        await driver.JoinAsync();
        Assert.AreEqual(6, bar.ScrollPosition);
        Assert.IsNull(driver.Host.Context.Captured);
        await driver.WaitForTimerDisposalsAsync();
    }

    [TestMethod]
    public async Task BorrowedSceneRestartsWithOnlyTheNewHostClock()
    {
        await using HostedRuntimeDriver first = new(12, 12);
        ScrollBarRenderable bar = Attach(first);
        await first.StartAsync();
        await Mouse(first, MouseEventKind.Down, 0, 9);
        await first.StopAsync();
        await first.WaitForTimerDisposalsAsync();
        Assert.IsNull(first.Host.Context.Captured);
        Assert.AreEqual(3, bar.ScrollPosition);

        await using HostedRuntimeDriver second = new(borrowedScene: first.Host.Context);
        await second.StartAsync();
        await Mouse(second, MouseEventKind.Down, 0, 9);
        first.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.AreEqual(6, bar.ScrollPosition);
        await second.AdvanceAsync(TimeSpan.FromMilliseconds(500));
        Assert.AreEqual(9, bar.ScrollPosition);
        await Mouse(second, MouseEventKind.Up, 11, 11);
        await second.RunUntilIdleAsync();
    }

    [TestMethod]
    public async Task MouseDisableCancelsTheHeldArrowBeforeAnOutsideRelease()
    {
        await using HostedRuntimeDriver driver = new(12, 12);
        ScrollBarRenderable bar = Attach(driver);
        await driver.StartAsync();
        await driver.InputAsync("\x1b[<0;1;10M");
        Assert.AreSame(bar, driver.Host.Context.Captured);
        Assert.AreEqual(3, bar.ScrollPosition);
        await driver.DispatchAsync(() =>
        {
            driver.Clock.Advance(TimeSpan.FromMilliseconds(500)); // One owner callback is already queued.
            driver.Host.UseMouse = false;
            Assert.IsNull(driver.Host.Context.Captured);
        });
        await driver.InputAsync("\x1b[<0;12;12m"); // Physical release outside the bar while reporting is disabled.
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(700));
        await driver.RunUntilIdleAsync();
        Assert.AreEqual(3, bar.ScrollPosition);
        await driver.DispatchAsync(() => driver.Host.UseMouse = true);
        await driver.InputAsync("\x1b[<0;1;10M");
        Assert.AreEqual(6, bar.ScrollPosition);
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(500));
        Assert.AreEqual(9, bar.ScrollPosition);
        await driver.InputAsync("\x1b[<0;12;12m");
        await driver.RunUntilIdleAsync();
        Assert.IsNull(driver.Host.Context.Captured);
    }

    [TestMethod]
    [DataRow("pointer", false)]
    [DataRow("pointer", true)]
    [DataRow("focus", false)]
    [DataRow("focus", true)]
    [DataRow("position", true)]
    public async Task AnInFlightArrowPressCannotOutliveAMouseToggle(string phase, bool reenableInline)
    {
        await using HostedRuntimeDriver driver = new(12, 12);
        ScrollBarRenderable bar = Attach(driver);
        int toggles = 0;
        void ToggleOnce()
        {
            if (toggles++ != 0) return;
            driver.Host.UseMouse = false;
            if (reenableInline) driver.Host.UseMouse = true;
        }

        if (phase == "pointer") bar.PointerDown += (_, _) => ToggleOnce();
        else if (phase == "focus") bar.GotFocus += (_, _) => ToggleOnce();
        else bar.PositionChanged += (_, _) => ToggleOnce();
        await driver.StartAsync();
        await driver.InputAsync("\x1b[<0;1;10M");
        Assert.AreEqual(1, toggles);
        Assert.IsNull(driver.Host.Context.Captured);
        int accepted = phase == "position" ? 3 : 0;
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(700));
        Assert.AreEqual(accepted, bar.ScrollPosition);
        await driver.DispatchAsync(() => driver.Host.UseMouse = true);
        await driver.InputAsync("\x1b[<0;12;12m\x1b[<0;1;10M");
        Assert.AreSame(bar, driver.Host.Context.Captured);
        Assert.AreEqual(accepted + 3, bar.ScrollPosition);
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(500));
        Assert.AreEqual(accepted + 6, bar.ScrollPosition);
        await driver.InputAsync("\x1b[<0;12;12m");
    }

    [TestMethod]
    public async Task AFrameCallbackCanInvalidateTheRawPressWaitingForPresentation()
    {
        bool writable = true;
        await using HostedRuntimeDriver driver = new(12, 12, output: SessionOutput.ToWriter(bytes => writable ? bytes.Length : 0));
        ScrollBarRenderable bar = Attach(driver);
        CliRenderer host = driver.Host;
        NativeSession session = host.Context.Session;
        host.FrameRendered += (_, frame) =>
        {
            if (frame.FrameId != 2) return;
            host.UseMouse = false;
            host.UseMouse = true;
        };
        try
        {
            await driver.StartAsync();
            await driver.DispatchAsync(() => { writable = false; bar.ThumbColor = Color.White; });
            await driver.AdvanceAsync();
            await driver.DispatchAsync(() => Assert.AreEqual(FrameStatus.Pending, driver.Attempts[^1].Status));
            await driver.DispatchAsync(() =>
            {
                writable = true;
                session.NotifyWritable();
                host.Post(() =>
                {
                    Assert.AreEqual(1, driver.Frames.Count, "The native frame is ACKed, but the host callback is still due");
                    Assert.IsFalse(session.RendererState.FramePending);
                    host.InjectInput("\x1b[<0;1;10M"u8.ToArray());
                });
            });
            Assert.AreEqual(2, driver.Frames.Count);
            Assert.AreEqual(0, bar.ScrollPosition);
            Assert.IsNull(host.Context.Captured);
            await driver.InputAsync("\x1b[<0;12;12m\x1b[<0;1;10M\x1b[<0;12;12m");
            Assert.AreEqual(3, bar.ScrollPosition);
        }
        finally { await host.Context.ResourceContext.InvokeAsync(() => { writable = true; session.NotifyWritable(); }); }
    }

    [TestMethod]
    public async Task NativeThumbCapturesAndUsesHalfCellTravelWithoutStartingARepeat()
    {
        await using HostedRuntimeDriver driver = new(12, 12);
        ScrollBarRenderable bar = Attach(driver);
        bar.ScrollPosition = 40;
        List<ScrollChangeReason> changes = [];
        bar.PositionChanged += (_, e) => changes.Add(e.Reason);
        await driver.StartAsync();
        Assert.AreEqual(new CellRect(0, 4, 1, 2), bar.ThumbBounds);
        await Mouse(driver, MouseEventKind.Down, 0, 5);
        Assert.AreSame(bar, driver.Host.Context.Captured);
        await Mouse(driver, MouseEventKind.Drag, 11, 6);
        Assert.AreEqual(55, bar.ScrollPosition);
        await driver.AdvanceAsync(TimeSpan.FromSeconds(1));
        await driver.DispatchAsync(() => bar.Focusable = false);
        Assert.IsNull(driver.Host.Context.Captured);
        await Mouse(driver, MouseEventKind.Drag, 11, 11);
        await Mouse(driver, MouseEventKind.Up, 11, 11);
        CollectionAssert.AreEqual(new[] { ScrollChangeReason.Thumb }, changes.ToArray());
    }

    [TestMethod]
    [DataRow(ScrollOrientation.Horizontal)]
    [DataRow(ScrollOrientation.Vertical)]
    public async Task FractionallyTranslatedTrackCapturesItsPaintedThumb(ScrollOrientation orientation)
    {
        await using HostedRuntimeDriver driver = new(16, 16);
        ScrollBarRenderable bar = Attach(driver, orientation);
        bar.ShowArrows = false;
        bar.TrackOptions = new() { ViewportSize = 1 };
        bar.ScrollPosition = 20;
        bool horizontal = orientation == ScrollOrientation.Horizontal;
        if (horizontal) bar.TranslateX = -.5;
        else bar.TranslateY = -.5;
        CellPoint painted = horizontal ? new(1, 0) : new(0, 1);
        CellPoint next = horizontal ? new(2, 0) : new(0, 2);
        await driver.StartAsync();
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual(horizontal ? "▐" : "▄", frame[painted.X, painted.Y].Text);
        Assert.AreEqual(new CellRect(painted.X, painted.Y, 1, 1), bar.ThumbBounds);
        Assert.AreSame(bar, driver.Host.Context.HitTest(painted));

        await Mouse(driver, MouseEventKind.Down, painted.X, painted.Y);
        Assert.AreEqual(20, bar.ScrollPosition, "The painted thumb captures instead of paging the track");
        Assert.AreSame(bar, driver.Host.Context.Captured);
        await Mouse(driver, MouseEventKind.Drag, next.X, next.Y);
        await Mouse(driver, MouseEventKind.Up, next.X, next.Y);
        Assert.AreEqual(25, bar.ScrollPosition);
    }

    [TestMethod]
    public async Task ReentrantRevealDoesNotKeepAnAcceptedHiddenHold()
    {
        await using HostedRuntimeDriver driver = new(12, 12);
        ScrollBarRenderable bar = Attach(driver);
        RevealingAncestor parent = new(driver.Host.Context);
        driver.Host.Root.Add(parent);
        parent.Add(bar);
        await driver.StartAsync();
        await Mouse(driver, MouseEventKind.Down, 0, 9);
        Assert.AreSame(bar, driver.Host.Context.Captured);
        await driver.DispatchAsync(() =>
        {
            parent.RevealOnHide = true;
            parent.Visible = false;
            Assert.IsTrue(parent.Visible);
            Assert.IsNull(driver.Host.Context.Captured);
        });
        await driver.RunUntilIdleAsync();
        Assert.AreEqual(3, bar.ScrollPosition);
    }

    [TestMethod]
    public async Task ReentrantVisibilityListenerSeesAcceptedMetricsWithoutAStaleClampEvent()
    {
        await using HostedRuntimeDriver driver = new(12, 12);
        ScrollBarRenderable bar = Attach(driver);
        bar.ScrollPosition = 30;
        List<(int Previous, int Next, ScrollChangeReason Reason)> changes = [];
        bar.PositionChanged += (_, change) => changes.Add((change.PreviousPosition, change.Position, change.Reason));
        bar.LostFocus += (_, _) =>
        {
            Assert.AreEqual(100, bar.ViewportSize);
            Assert.AreEqual(0, bar.ScrollPosition);
            bar.ScrollSize = 150;
            bar.ScrollPosition = 5;
        };
        await driver.StartAsync();
        await driver.DispatchAsync(bar.Focus);
        await driver.DispatchAsync(() => bar.ViewportSize = 100);
        await driver.RunUntilIdleAsync();
        Assert.IsTrue(bar.Visible);
        Assert.AreEqual(50, bar.Maximum);
        Assert.AreEqual(5, bar.ScrollPosition);
        CollectionAssert.AreEqual(new[] { (0, 5, ScrollChangeReason.Programmatic) }, changes.ToArray());
    }

    private sealed class RevealingAncestor : Renderable
    {
        internal bool RevealOnHide { get; set; }
        internal RevealingAncestor(RenderContext scene) : base(scene) => RegisterCleanup(() =>
        {
            if (!RevealOnHide) return;
            RevealOnHide = false;
            Visible = true;
        });
    }
}
