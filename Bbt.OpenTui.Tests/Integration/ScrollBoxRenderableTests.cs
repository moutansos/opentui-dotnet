using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class ScrollBoxRenderableTests
{
    private static ScrollBoxRenderable Create(HostedRuntimeDriver driver, int width = 12, int height = 5, int rows = 20)
    {
        ScrollBoxRenderable box = new(driver.Host.Context, "scroll") { Layout = new() { Width = width, Height = height } };
        for (int i = 0; i < rows; i++)
            box.Add(new TextRenderable(driver.Host.Context, $"row-{i}") { Content = $"row {i:00}", Layout = new() { Height = 1 } });
        driver.Host.Root.Add(box);
        return box;
    }

    private static MouseEventArgs Wheel(ScrollDirection direction, double delta = 1, KeyModifiers modifiers = KeyModifiers.None, int x = 1, int y = 1)
        => new(MouseEventKind.Scroll, x, y, modifiers: modifiers, scroll: direction, scrollDelta: delta);

    [TestMethod]
    public async Task GeometryUsesRealGuttersAndProgrammaticScrollingMovesContentAndThumbTogether()
    {
        await using HostedRuntimeDriver driver = new(20, 10);
        ScrollBoxRenderable box = Create(driver);
        List<ScrollChangedEventArgs> changes = [];
        box.ScrollChanged += (_, change) => changes.Add(change);
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(new CellRect(0, 0, 11, 5), box.Viewport.Bounds);
            Assert.AreEqual(new CellRect(11, 0, 1, 5), box.VerticalScrollBar.Bounds);
            Assert.AreEqual(new CellRect(11, 0, 1, 1), box.VerticalScrollBar.ThumbBounds);
            Assert.AreEqual(20, box.ScrollHeight);
            Assert.IsFalse(box.HorizontalScrollBar.Visible);
            box.ScrollTop = 7;
            box.ScrollTop = 7;
            Assert.AreEqual(1, changes.Count);
            Assert.AreEqual(ScrollChangeReason.Programmatic, changes[0].Reason);
            Assert.AreEqual(new CellPoint(0, 7), changes[0].Position);
        });
        await driver.RunUntilIdleAsync();
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual("row 07", frame.GetText(0, 0, 6));
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(-7, box.Content.Bounds.Y);
            Assert.AreEqual(new CellRect(11, 2, 1, 1), box.VerticalScrollBar.ThumbBounds);
            box.ScrollBy(int.MaxValue);
            Assert.AreEqual(15, box.ScrollTop);
            Assert.AreEqual(box.ScrollTop, box.VerticalScrollBar.ScrollPosition);
        });
    }

    [TestMethod]
    public async Task FractionalWheelAndAccelerationRemainLocalUntilTheNestedBoundary()
    {
        await using HostedRuntimeDriver driver = new(30, 12);
        ScrollBoxRenderable outer = Create(driver, 20, 8, rows: 0);
        ScrollBoxRenderable inner = new(driver.Host.Context, "inner") { Layout = new() { Height = 4 } };
        inner.Add(new TextRenderable(driver.Host.Context) { Content = "a\nb\nc\nd\ne\nf\ng\nh", Layout = new() { Height = 8 } });
        outer.Add(inner);
        outer.Add(new TextRenderable(driver.Host.Context) { Content = "tail", Layout = new() { Height = 20 } });
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(Wheel(ScrollDirection.Down, .25));
        await driver.InputAsync(Wheel(ScrollDirection.Down, .25));
        await driver.DispatchAsync(() => { Assert.AreEqual(0, inner.ScrollTop); Assert.AreEqual(0, outer.ScrollTop); });
        await driver.InputAsync(Wheel(ScrollDirection.Down, .5));
        await driver.DispatchAsync(() => Assert.AreEqual(1, inner.ScrollTop));
        await driver.InputAsync(Wheel(ScrollDirection.Down, 100));
        await driver.DispatchAsync(() => { Assert.AreEqual(4, inner.ScrollTop); Assert.AreEqual(0, outer.ScrollTop); });
        await driver.InputAsync(Wheel(ScrollDirection.Down));
        await driver.DispatchAsync(() => { Assert.AreEqual(4, inner.ScrollTop); Assert.AreEqual(1, outer.ScrollTop); });

        await driver.DispatchAsync(() =>
        {
            outer.ScrollTop = 0;
            inner.ScrollTop = 0;
            inner.ScrollAcceleration = new LinearScrollAcceleration(.5);
        });
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(Wheel(ScrollDirection.Down));
        await driver.InputAsync(Wheel(ScrollDirection.Down));
        await driver.DispatchAsync(() => Assert.AreEqual(1, inner.ScrollTop));
        // A direction reversal discards residual cells instead of making the first reverse tick inert.
        await driver.InputAsync(Wheel(ScrollDirection.Down));
        await driver.InputAsync(Wheel(ScrollDirection.Up));
        await driver.InputAsync(Wheel(ScrollDirection.Up));
        await driver.DispatchAsync(() => Assert.AreEqual(0, inner.ScrollTop));
    }

    [TestMethod]
    public async Task KeysRouteToOuterScrollboxAtBoundaryAndRespectModifiersCancellationAndReleases()
    {
        await using HostedRuntimeDriver driver = new(30, 12);
        ScrollBoxRenderable outer = Create(driver, 20, 8, rows: 0);
        ScrollBoxRenderable inner = new(driver.Host.Context) { Layout = new() { Height = 4 } };
        inner.Add(new TextRenderable(driver.Host.Context) { Content = "content", Layout = new() { Height = 8 } });
        outer.Add(inner);
        outer.Add(new TextRenderable(driver.Host.Context) { Layout = new() { Height = 20 } });
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(inner.Focus);
        await driver.InputAsync(new KeyEventArgs("end"));
        await driver.InputAsync(new KeyEventArgs("end", kind: KeyEventKind.Release));
        await driver.InputAsync(new KeyEventArgs("end", KeyModifiers.Control));
        await driver.DispatchAsync(() => { Assert.AreEqual(4, inner.ScrollTop); Assert.AreEqual(0, outer.ScrollTop); });
        await driver.InputAsync(new KeyEventArgs("down"));
        await driver.DispatchAsync(() => Assert.AreEqual(1, outer.ScrollTop));
        EventHandler<KeyEventArgs> cancel = (_, key) => key.PreventDefault();
        await driver.DispatchAsync(() => inner.KeyDown += cancel);
        await driver.InputAsync(new KeyEventArgs("home"));
        await driver.DispatchAsync(() => { Assert.AreEqual(4, inner.ScrollTop); inner.KeyDown -= cancel; });
        await driver.InputAsync(new KeyEventArgs("home"));
        await driver.DispatchAsync(() => Assert.AreEqual(0, inner.ScrollTop));
    }

    [TestMethod]
    public async Task TrackPagingAndThumbDraggingUseSharedCaptureEvenOutsideTheBar()
    {
        await using HostedRuntimeDriver driver = new(25, 12);
        ScrollBoxRenderable box = Create(driver, height: 10, rows: 50);
        List<ScrollChangeReason> changes = [];
        box.ScrollChanged += (_, change) => changes.Add(change.Reason);
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, 11, 8, MouseButton.Left));
        await driver.DispatchAsync(() => Assert.AreEqual(5, box.ScrollTop));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Up, 11, 8, MouseButton.Left));
        await driver.RunUntilIdleAsync();
        // Position 5 gives a two-cell thumb starting at row 1. Grab its second cell.
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, 11, 2, MouseButton.Left));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Drag, 11, 3, MouseButton.Left));
        await driver.DispatchAsync(() => Assert.AreSame(box.VerticalScrollBar, driver.Host.Context.Captured));
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Drag, 23, 11, MouseButton.Left));
        await driver.DispatchAsync(() => Assert.AreEqual(40, box.ScrollTop));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Up, 23, 11, MouseButton.Left));
        await driver.DispatchAsync(() =>
        {
            Assert.IsNull(driver.Host.Context.Captured);
            Assert.Contains(ScrollChangeReason.Track, changes);
            Assert.Contains(ScrollChangeReason.Thumb, changes);
        });
        await driver.RunUntilIdleAsync();
        Assert.IsTrue((await driver.StateAsync()).IsIdle);
    }

    [TestMethod]
    public async Task StickyBottomFollowsOnlyWhilePinnedAndResumesAfterReturningToEdge()
    {
        await using HostedRuntimeDriver driver = new(20, 10);
        ScrollBoxRenderable box = Create(driver, rows: 0);
        TextRenderable log = new(driver.Host.Context) { Content = "first", Layout = new() { FlexShrink = 0 } };
        box.Add(log);
        box.StickyScroll = true;
        box.StickyStart = StickyEdge.Bottom;
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() => log.Content = string.Join('\n', Enumerable.Range(0, 12).Select(i => $"line {i}")));
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(7, box.ScrollTop, $"viewport {box.Viewport.Bounds}, content {box.Content.Bounds}, log {log.Bounds}, following {box.IsFollowing}");
            Assert.IsTrue(box.IsFollowing);
            box.ScrollTop = 3;
            Assert.IsTrue(box.HasManualScroll);
            log.Content += "\nline 12\nline 13";
        });
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() => { Assert.AreEqual(3, box.ScrollTop); box.ScrollTop = int.MaxValue; });
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() => { Assert.IsTrue(box.IsFollowing); log.Content += "\nline 14"; });
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() => Assert.AreEqual(10, box.ScrollTop));
        await driver.InputAsync(Wheel(ScrollDirection.Up));
        await driver.DispatchAsync(() => { Assert.IsTrue(box.HasManualScroll); log.Content += "\nline 15"; });
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() => { Assert.AreEqual(9, box.ScrollTop); log.Content = "small"; });
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(0, box.ScrollTop);
            Assert.IsFalse(box.VerticalScrollBar.Visible);
            Assert.IsTrue(box.IsFollowing);
            log.Content = string.Join('\n', Enumerable.Range(0, 20));
        });
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() => Assert.AreEqual(15, box.ScrollTop));
    }

    [TestMethod]
    public async Task HorizontalWheelStickyRightAndVisibilityChangesReflowTheViewport()
    {
        await using HostedRuntimeDriver driver = new(25, 10);
        ScrollBoxRenderable box = Create(driver, rows: 0);
        box.ScrollX = true;
        box.ScrollY = false;
        TextRenderable text = new(driver.Host.Context) { Content = "wide", Layout = new() { Width = 30, Height = 1 } };
        box.Add(text);
        box.StickyStart = StickyEdge.Right;
        box.StickyScroll = true;
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(18, box.ScrollLeft);
            Assert.AreEqual(4, box.Viewport.Bounds.Height);
            Assert.AreEqual(new CellRect(0, 4, 12, 1), box.HorizontalScrollBar.Bounds);
        });
        await driver.InputAsync(Wheel(ScrollDirection.Up, modifiers: KeyModifiers.Shift));
        await driver.DispatchAsync(() => { Assert.AreEqual(17, box.ScrollLeft); Assert.IsTrue(box.HasManualScroll); });
        await driver.DispatchAsync(() => text.Layout = text.Layout with { Width = 40 });
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(17, box.ScrollLeft);
            box.HorizontalScrollBar.Visible = false;
        });
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(5, box.Viewport.Bounds.Height);
            box.HorizontalScrollBar.ResetVisibilityControl();
        });
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() => Assert.AreEqual(4, box.Viewport.Bounds.Height));
    }

    [TestMethod]
    public async Task VisibleChildHitsAndFocusedEditorCursorUseTheScrolledClippedCoordinates()
    {
        await using HostedRuntimeDriver driver = new(20, 10);
        ScrollBoxRenderable box = Create(driver, rows: 0);
        box.Add(new TextRenderable(driver.Host.Context) { Content = "spacer", Layout = new() { Height = 6 } });
        InputRenderable editor = new(driver.Host.Context, "field") { Value = "edit", Layout = new() { Height = 1 } };
        box.Add(editor);
        CellPoint? local = null;
        editor.PointerDown += (_, pointer) => { local = pointer.LocalPosition; editor.Focus(); };
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() => box.ScrollChildIntoView("field"));
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, 2, 4, MouseButton.Left));
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(new CellPoint(2, 0), local);
            Assert.AreSame(editor, driver.Host.Focused);
            Assert.AreEqual(4, editor.Bounds.Y);
            editor.PlaceCursor(driver.Backend!);
            Assert.AreEqual(new CursorState(3, 5, true), driver.Backend!.Cursor, "Selection's click default places the caret at the translated hit");
            box.ScrollTop = 0;
        });
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            editor.PlaceCursor(driver.Backend!);
            Assert.IsFalse(driver.Backend!.Cursor.Visible);
        });
        local = null;
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, 2, 6, MouseButton.Left));
        Assert.IsNull(local, "A child below the viewport must not publish a clickable region.");
        await driver.InputAsync(new KeyEventArgs("x", text: "x"));
        await driver.DispatchAsync(() => Assert.Contains("x", editor.Value)); // Focus survives clipping; no ancestor consumes editor keys.
    }

    [TestMethod]
    public void RemovingStructuralPartsUsesTheirActualParentAndSupportsReattachment()
    {
        using RenderContext context = new();
        using Renderer renderer = new(20, 10);
        ScrollBoxRenderable box = new(context) { ScrollX = true, Layout = new() { Width = 12, Height = 5 } };
        TextRenderable child = new(context) { Content = "content", Layout = new() { Width = 30, Height = 20 } };
        context.Root.Add(box);
        box.Add(child);
        context.Render(renderer);
        Renderable[] parts = [box.HorizontalScrollBar, box.Viewport, box.Content];
        foreach (Renderable part in parts)
        {
            Renderable parent = part.Parent!;
            Assert.IsTrue(box.Remove(part), part.Id);
            Assert.IsNull(part.Parent);
            Assert.IsFalse(part.IsDisposed);
            Assert.IsFalse(part.IsEffectivelyVisible);
            Assert.AreEqual(default, part.Bounds);
            Assert.IsFalse(box.Remove(part));
            parent.Add(part);
        }
        context.Render(renderer);
        Assert.AreSame(box.Content, child.Parent);
        Assert.AreEqual(1, box.Children.Count);
        Assert.IsTrue(box.Remove(child));
        Assert.IsFalse(box.Remove(child));
        Assert.IsTrue(box.Remove(box.VerticalScrollBar));
        Assert.IsTrue(box.Remove(box.Wrapper));
        Assert.IsNull(box.VerticalScrollBar.Parent);
        Assert.IsNull(box.Wrapper.Parent);
    }

    [TestMethod]
    public void StandaloneScrollbarClampsNotifiesAndValidatesPublicOperations()
    {
        using RenderContext context = new();
        ScrollBarRenderable bar = new(context);
        List<ScrollPositionChangedEventArgs> changes = [];
        bar.PositionChanged += (_, change) => changes.Add(change);
        Assert.IsFalse(bar.Visible);
        bar.ScrollSize = 100;
        bar.ViewportSize = 10;
        Assert.IsTrue(bar.Visible);
        bar.ScrollPosition = 40;
        bar.ScrollBy(.5, ScrollUnit.Viewport);
        Assert.AreEqual(45, bar.ScrollPosition);
        bar.ScrollSize = 20;
        Assert.AreEqual(10, bar.ScrollPosition);
        Assert.AreEqual(ScrollChangeReason.Layout, changes[^1].Reason);
        bar.ScrollPosition = 10;
        Assert.AreEqual(3, changes.Count);
        bar.Visible = false;
        bar.ScrollSize = 200;
        Assert.IsFalse(bar.Visible);
        bar.ResetVisibilityControl();
        Assert.IsTrue(bar.Visible);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => bar.ScrollBy(double.NaN));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => bar.ScrollSize = -1);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => bar.ScrollStep = 0);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new LinearScrollAcceleration(double.PositiveInfinity));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Wheel(ScrollDirection.Down, -.1));
        bar.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => bar.ScrollPosition = 0);
    }

    [TestMethod]
    public async Task PressCapturesThumbBeforeFirstMotionAndHidingReleasesItsState()
    {
        await using HostedRuntimeDriver driver = new(25, 12);
        ScrollBoxRenderable box = Create(driver, height: 10, rows: 50);
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, 11, 0, MouseButton.Left));
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Drag, 24, 11, MouseButton.Left));
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(40, box.ScrollTop);
            Assert.AreSame(box.VerticalScrollBar, driver.Host.Context.Captured);
            box.Visible = false;
            Assert.IsNull(driver.Host.Context.Captured);
            box.Visible = true;
            box.ScrollTop = 0;
        });
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Drag, 11, 8, MouseButton.Left));
        await driver.DispatchAsync(() => Assert.AreEqual(0, box.ScrollTop, "A hidden thumb must forget its previous drag offset."));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Up, 11, 8, MouseButton.Left));
    }

    [TestMethod]
    public async Task ScrollbarCaptureCleanupAndChordedButtonsUseTheSharedRouter()
    {
        await using HostedRuntimeDriver driver = new(20, 12);
        ScrollBarRenderable bar = new(driver.Host.Context)
        {
            ScrollSize = 100, ViewportSize = 20, ScrollPosition = 40,
            Layout = new() { Width = 1, Height = 10 }
        };
        driver.Host.Root.Add(bar);
        await driver.StartAsync();
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, 0, 4, MouseButton.Left));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Drag, 0, 8, MouseButton.Right));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Up, 0, 9, MouseButton.Right));
        Assert.AreEqual(40, await driver.ReadAsync(() => bar.ScrollPosition));
        Assert.AreSame(bar, await driver.ReadAsync(() => driver.Host.Context.Captured));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Drag, 0, 5, MouseButton.Left));
        Assert.AreEqual(50, await driver.ReadAsync(() => bar.ScrollPosition));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Up, 0, 5, MouseButton.Left));
        EventHandler<PointerEventArgs> prevent = (_, pointer) => pointer.PreventDefault();
        await driver.DispatchAsync(() =>
        {
            bar.ScrollPosition = 0;
            bar.PointerDragEnd += prevent;
            bar.PointerUp += prevent;
        });
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, 0, 0, MouseButton.Left));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Up, 0, 0, MouseButton.Left));
        await driver.DispatchAsync(() => { bar.PointerDragEnd -= prevent; bar.PointerUp -= prevent; });
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, 10, 0, MouseButton.Left));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Drag, 0, 1, MouseButton.Left));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Drag, 0, 8, MouseButton.Left));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Up, 0, 8, MouseButton.Left));
        Assert.AreEqual(0, await driver.ReadAsync(() => bar.ScrollPosition), "A prevented release must not leave a resumable thumb drag");
        Assert.IsNull(await driver.ReadAsync(() => driver.Host.Context.Captured));
    }

    [TestMethod]
    public async Task StickyResizeClampsManualOffsetsAndBothAxesStayPinnedAcrossGrowth()
    {
        await using HostedRuntimeDriver driver = new(20, 10);
        ScrollBoxRenderable box = Create(driver, rows: 0);
        box.ScrollX = true;
        box.StickyScroll = true;
        TextRenderable text = new(driver.Host.Context)
        {
            Content = "large", Layout = new() { Width = 30, Height = 20 }
        };
        box.Add(text);
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() => box.ScrollTo(int.MaxValue, int.MaxValue));
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() => text.Layout = text.Layout with { Width = 40, Height = 30 });
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(29, box.ScrollLeft);
            Assert.AreEqual(26, box.ScrollTop);
            box.Layout = box.Layout with { Height = 8, Width = 16 };
        });
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(25, box.ScrollLeft);
            Assert.AreEqual(23, box.ScrollTop);
            box.ScrollTo(2, 3);
            box.Layout = box.Layout with { Height = 7, Width = 14 };
        });
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(new CellPoint(2, 3), new(box.ScrollLeft, box.ScrollTop));
            text.Layout = text.Layout with { Width = 14, Height = 8 };
        });
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(1, box.ScrollLeft);
            Assert.AreEqual(2, box.ScrollTop);
        });
    }

    [TestMethod]
    [DataRow(StickyEdge.Top)]
    [DataRow(StickyEdge.Left)]
    public async Task StickyStartEdgesCancelOnManualMovementAndReengageOnReturn(StickyEdge edge)
    {
        await using HostedRuntimeDriver driver = new(25, 12);
        ScrollBoxRenderable box = Create(driver, rows: 0);
        box.ScrollX = true;
        box.StickyStart = edge;
        box.StickyScroll = true;
        TextRenderable text = new(driver.Host.Context) { Layout = new() { Width = 30, Height = 20 } };
        box.Add(text);
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.IsTrue(box.IsFollowing);
            box.ScrollTo(2, 3);
            Assert.IsFalse(box.IsFollowing);
            text.Layout = text.Layout with { Width = 40, Height = 30 };
        });
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(2, box.ScrollLeft);
            Assert.AreEqual(3, box.ScrollTop);
            if (edge == StickyEdge.Top) box.ScrollTop = 0;
            else box.ScrollLeft = 0;
            Assert.IsTrue(box.IsFollowing);
        });
    }

    [TestMethod]
    public async Task WheelCancellationRawInputAndSuspensionUseTheSharedPipeline()
    {
        await using HostedRuntimeDriver driver = new(20, 10);
        ScrollBoxRenderable box = Create(driver);
        EventHandler<PointerEventArgs> cancel = (_, pointer) => pointer.PreventDefault();
        box.PointerScroll += cancel;
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        await driver.InputAsync("\u001b[<65;2;2M");
        await driver.DispatchAsync(() => { Assert.AreEqual(0, box.ScrollTop); box.PointerScroll -= cancel; });
        await driver.InputAsync("\u001b[<65;2;2M");
        await driver.DispatchAsync(() => Assert.AreEqual(1, box.ScrollTop));
        await driver.InputAsync(Wheel(ScrollDirection.Down, .75));
        await driver.DispatchAsync(() => { box.Visible = false; box.Visible = true; });
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(Wheel(ScrollDirection.Down, .25));
        await driver.DispatchAsync(() => Assert.AreEqual(1, box.ScrollTop, "Suspension must discard partial wheel state."));
        await driver.DispatchAsync(() => box.Focus());
        await driver.InputAsync(new KeyEventArgs("down"));
        await driver.InputAsync(Wheel(ScrollDirection.Down, .75));
        await driver.DispatchAsync(() => Assert.AreEqual(2, box.ScrollTop, "Keyboard movement must discard partial wheel state."));
    }
}
