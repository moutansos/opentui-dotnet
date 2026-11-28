using Bbt.OpenTui.Input;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;
using System.Text;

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
        int outerReports = 0;
        outer.PointerScroll += (_, _) => outerReports++;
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
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(4, inner.ScrollTop);
            Assert.AreEqual(1, outer.ScrollTop);
            Assert.AreEqual(5, outerReports, "An inner wheel claim prevents ancestor scrolling without suppressing its listeners");
        });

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
        await driver.DispatchAsync(() => Assert.AreSame(box, driver.Host.Context.Captured));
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
            Assert.IsTrue(box.HasManualScroll, "A layout-only clamp does not restick an explicitly unpinned native view");
            box.ScrollTop = int.MaxValue; // An explicit end request at the empty range resticks it.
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
        // Native selection bypasses overlap filtering below 16 direct children.
        for (int i = 0; i < 6; i++) box.Add(new BoxRenderable(driver.Host.Context) { Layout = new() { Height = 1 } });
        InputRenderable editor = new(driver.Host.Context, "field") { Value = "edit", Layout = new() { Height = 1 } };
        box.Add(editor);
        for (int i = 0; i < 9; i++) box.Add(new BoxRenderable(driver.Host.Context) { Layout = new() { Height = 1 } });
        CellPoint? local = null;
        editor.PointerDown += (_, pointer) => { local = pointer.LocalPosition; editor.Focus(); };
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() => box.ScrollChildIntoView("field"));
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, 2, 4, MouseButton.Left));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Up, 2, 4, MouseButton.Left));
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(new CellPoint(2, 0), local);
            Assert.AreSame(editor, driver.Host.Focused);
            Assert.AreEqual(4, editor.Bounds.Y);
            Assert.AreEqual("edit", driver.Host.Context.Session.CaptureFrame().GetText(0, 4, 4));
        });
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual((1u, 3u, 5u), Cursor(driver.Host.Context), "The click-to-caret placement translates with the editor's native paint bounds");
            box.ScrollTop = 0;
        });
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(0u, Cursor(driver.Host.Context).Visible);
            Assert.AreEqual("    ", driver.Host.Context.Session.CaptureFrame().GetText(0, 6, 4));
        });
        local = null;
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, 2, 6, MouseButton.Left));
        Assert.IsNull(local, "A child below the viewport must not publish a clickable region.");
        await driver.InputAsync(new KeyEventArgs("x", text: "x"));
        await driver.DispatchAsync(() => Assert.Contains("x", editor.Value)); // Focus survives clipping; no ancestor consumes editor keys.
    }

    [TestMethod]
    public void ContentFacadeForwardsTreeOperationsAndPartsHaveNoSceneIdentity()
    {
        using RenderContext context = new(20, 10);
        ScrollBoxRenderable box = new(context) { ScrollX = true, Layout = new() { Width = 12, Height = 5 } };
        TextRenderable child = new(context, "content") { Content = "content", Layout = new() { Width = 30, Height = 20 } };
        context.Root.Add(box);
        box.Content.Add(child);
        context.Render();
        Assert.AreSame(box, child.Parent);
        Assert.AreSame(box, context.HitTest(new(11, 0)));
        Assert.AreSame(child, context.HitTest(new(0, 0)));
        Assert.AreEqual(1, box.Children.Count);
        Assert.AreSame(child, box.Content.GetRenderable("content"));
        Assert.AreSame(child, box.Content.FindDescendantById("content"));
        Assert.AreSame(child, box.Content.Children[0]);
        Assert.IsTrue(box.Content.Remove(child));
        Assert.IsNull(child.Parent);
        Assert.IsFalse(child.IsDisposed);
        Assert.IsFalse(child.IsEffectivelyVisible);
        Assert.IsFalse(box.Remove(child));
        box.Content.InsertBefore(child);
        Assert.AreSame(box, child.Parent);
        box.Dispose();
        Assert.IsTrue(child.IsDisposed);
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = box.Viewport.Bounds);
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
            Assert.AreSame(box, driver.Host.Context.Captured);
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
    public async Task StickyResizeClampsManualOffsetsAndFollowsOnlyTheConfiguredAxis()
    {
        await using HostedRuntimeDriver driver = new(20, 10);
        ScrollBoxRenderable box = Create(driver, rows: 0);
        box.ScrollX = true;
        box.StickyScroll = true;
        box.StickyStart = StickyEdge.Bottom;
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
            Assert.AreEqual(19, box.ScrollLeft);
            Assert.AreEqual(26, box.ScrollTop);
            box.Layout = box.Layout with { Height = 8, Width = 16 };
        });
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(19, box.ScrollLeft);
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

    [TestMethod]
    public async Task NewRowsAndSameTurnEndRequestsSettleBeforeLayoutCallbacksAndPaint()
    {
        await using HostedRuntimeDriver driver = new(20, 10);
        var box = Create(driver, rows: 10);
        box.ScrollTo(3);
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        Assert.AreEqual("row 03", (await driver.CaptureAsync()).GetText(0, 0, 6));
        List<int> layoutOffsets = [];
        await driver.DispatchAsync(() =>
        {
            var added = new TextRenderable(box.Context) { Content = "last", Layout = new() { Height = 8 } };
            box.ScrollTo(box.ScrollHeight);
            box.Add(added);
            Assert.AreEqual(5, box.ScrollTop, "The immediate write uses the last prepared range");
            box.AfterLayout(() =>
            {
                Assert.AreEqual(18, box.ScrollHeight);
                layoutOffsets.Add(box.ScrollTop);
                box.ScrollChildIntoView(box.Children[4], ScrollAlignment.Start, inset: 1);
                box.AfterLayout(() => layoutOffsets.Add(box.ScrollTop));
            });
        });
        await driver.RunUntilIdleAsync();
        CollectionAssert.AreEqual(new[] { 13, 3 }, layoutOffsets);
        Assert.AreEqual("row 03", (await driver.CaptureAsync()).GetText(0, 0, 6));
    }

    [TestMethod]
    public async Task AnchorReleaseAndNewChildRevealUseTheNativeContentLayout()
    {
        await using HostedRuntimeDriver driver = new(20, 10);
        var box = Create(driver);
        var target = box.Children[8];
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        Action release = null!;
        await driver.DispatchAsync(() =>
        {
            box.ScrollTop = 6;
            var supersededRelease = box.Anchor(box.Children[7]);
            release = box.Anchor(target);
            supersededRelease();
            box.Content.InsertBefore(new BoxRenderable(box.Context) { Layout = new() { Height = 3 } }, box.Children[0]);
        });
        await driver.RunUntilIdleAsync();
        Assert.AreEqual(9, box.ScrollTop);
        Assert.AreEqual(2, target.Bounds.Y);
        Assert.AreSame(target, box.Context.HitTest(new(1, 2)));
        await driver.DispatchAsync(() =>
        {
            release();
            box.Content.Remove(box.Children[0]);
        });
        await driver.RunUntilIdleAsync();
        Assert.AreEqual(9, box.ScrollTop);
        await driver.DispatchAsync(() =>
        {
            var row = new TextRenderable(box.Context) { Content = "new", Layout = new() { Height = 1 } };
            box.Add(row);
            box.Add(new BoxRenderable(box.Context) { Layout = new() { Height = 5 } });
            box.ScrollChildIntoView(row, ScrollAlignment.End, inset: 1);
        });
        await driver.RunUntilIdleAsync();
        Assert.AreEqual(17, box.ScrollTop);
        Assert.AreEqual("new", (await driver.CaptureAsync()).GetText(0, 3, 3));
    }

    [TestMethod]
    public async Task ThousandRowStickyAppendUsesOneNativeScrollRequestAndNoPerRowHostBoundsReads()
    {
        await using HostedRuntimeDriver driver = new(20, 10);
        var box = Create(driver, rows: 0);
        // Materialize the whole detached batch before attaching. A sparse eager collection can
        // retain 1,000 holes here and scan all of them even when it performs only two native reads.
        var rows = Enumerable.Range(0, 1000).Select(i => new TextRenderable(box.Context, $"row-{i}")
        {
            Content = $"row {i:00}", Layout = new() { Height = 1 }
        }).ToArray();
        foreach (var row in rows) box.Add(row);
        box.StickyScroll = true;
        box.StickyStart = StickyEdge.Bottom;
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        Assert.AreEqual(995, box.ScrollTop);
        Assert.AreEqual("row 999", (await driver.CaptureAsync()).GetText(0, 4, 7));
        var last = new TextRenderable(box.Context, "new-row") { Content = "row 1000", Layout = new() { Height = 1 } };
        var changes = new List<ScrollChangedEventArgs>();
        await driver.DispatchAsync(() =>
        {
            box.ScrollChanged += (_, change) => changes.Add(change);
            box.Add(last);
        });
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(996, box.ScrollTop);
            Assert.AreEqual(ScrollChangeReason.Sticky, changes.Single().Reason);
            Assert.AreEqual(1u, box.Context.Session.GetSceneStats().host_requests);
            Assert.AreEqual(2, box.Context.LastFrameBoundsReads, "The completion pass only observes the root and the scroll box");
            Assert.AreEqual(2, box.Context.LastFrameBoundsVisits, "Completed layout iterates only the two live eager entries");
            Assert.AreSame(last, box.Context.HitTest(new(2, 4)));
            Assert.AreEqual(new CellRect(0, 4, 11, 1), last.Bounds);
        });
        Assert.AreEqual("row 1000", (await driver.CaptureAsync()).GetText(0, 4, 8));
    }

    [TestMethod]
    public async Task SameTurnRevealSurvivesUnchangedStickyTopUntilNativeLayout()
    {
        await using HostedRuntimeDriver driver = new(20, 10);
        var box = Create(driver, rows: 15);
        box.StickyScroll = true;
        box.StickyStart = StickyEdge.Top;
        var target = box.Children[2];
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            box.Add(new BoxRenderable(box.Context) { Layout = new() { Height = 8 } }, 0);
            box.ScrollChildIntoView(target);
            Assert.AreEqual(0, box.ScrollTop, "The target still fits in the previously solved native layout");
            box.AfterLayout(() => Assert.AreEqual(6, box.ScrollTop));
        });
        await driver.RunUntilIdleAsync();
        Assert.AreEqual(6, box.ScrollTop);
        Assert.AreEqual("row 02", (await driver.CaptureAsync()).GetText(0, 4, 6));
        Assert.AreSame(target, box.Context.HitTest(new(0, 4)));
    }

    [TestMethod]
    [DataRow("reveal")]
    [DataRow("move")]
    [DataRow("replace")]
    [DataRow("remove")]
    public void PendingRevealWaitsThroughHiddenFrameAndRespectsLaterCommands(string later)
    {
        using RenderContext scene = new(20, 10);
        var box = new ScrollBoxRenderable(scene) { Layout = new() { Width = 12, Height = 5 } };
        scene.Root.Add(box);
        for (int i = 0; i < 15; i++) box.Add(new BoxRenderable(scene) { Layout = new() { Height = 1 } });
        scene.Render();
        box.Visible = false;
        var target = new TextRenderable(scene) { Content = "new target", Layout = new() { Height = 1 } };
        box.Add(target);
        box.ScrollChildIntoView(target);
        scene.Render();
        switch (later)
        {
            case "move": box.ScrollTo(1); break;
            case "replace": box.ScrollChildIntoView(box.Children[3], ScrollAlignment.Start, inset: 1); break;
            case "remove": box.Remove(target); break;
        }
        box.Visible = true;
        var frame = scene.Render().Presentation.GetAwaiter().GetResult()!;
        Assert.AreEqual(later switch { "move" => 1, "replace" => 2, "remove" => 0, _ => 11 }, box.ScrollTop);
        if (later != "reveal") return;
        Assert.AreEqual("new target", frame.GetText(0, 4, 10));
        Assert.AreSame(target, scene.HitTest(new(0, 4)));
    }

    [TestMethod]
    [DataRow(true, true)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(false, false)]
    public void AReleasedAnchorDoesNotSuppressTheNextReveal(bool relativeEnd, bool hidden)
    {
        using RenderContext scene = new(20, 10);
        var box = CreateAnchorFixture(scene);
        var oldTarget = box.Children[^1];
        box.Anchor(oldTarget);
        if (relativeEnd)
        {
            box.ScrollBy(100);
            scene.Render();
            Assert.AreEqual(10, box.ScrollTop);
            box.ScrollTo(0);
            scene.Render();
        }
        else
        {
            Assert.IsTrue(box.Remove(oldTarget));
            scene.Render();
            box.Add(oldTarget);
            scene.Render();
        }

        Assert.AreEqual(0, box.ScrollTop);
        Renderable target;
        if (hidden)
        {
            box.Visible = false;
            target = new TextRenderable(scene) { Content = "new target", Layout = new() { Height = 1 } };
            box.Add(target);
            box.ScrollChildIntoView(target);
            scene.Render();
            box.Visible = true;
        }
        else
        {
            target = box.Children[2];
            box.Add(new BoxRenderable(scene) { Layout = new() { Height = 8 } }, 0);
            box.ScrollChildIntoView(target);
            Assert.AreEqual(0, box.ScrollTop, "It was visible in the previous settled layout");
        }

        int expected = hidden ? 11 : 6;
        int callbackOffset = -1;
        box.AfterLayout(() => callbackOffset = box.ScrollTop);
        var presented = scene.Render().Presentation.GetAwaiter().GetResult()!;
        Assert.AreEqual(expected, callbackOffset);
        Assert.AreEqual(expected, box.ScrollTop);
        Assert.AreEqual(hidden ? "new target" : "row 02", presented.GetText(0, 4, hidden ? 10 : 6));
        Assert.AreSame(target, scene.HitTest(new(0, 4)));
    }

    [TestMethod]
    public void AStillHeldReplacementAnchorWinsOverReplayUntilReleased()
    {
        using RenderContext scene = new(20, 10);
        var box = CreateAnchorFixture(scene);
        var target = box.Children[2];
        var staleRelease = box.Anchor(box.Children[0]);
        var currentRelease = box.Anchor(box.Children[1]);
        staleRelease();
        box.ScrollBy(1);
        box.ScrollBy(-1); // An interior movement must leave the anchor held.
        box.Add(new BoxRenderable(scene) { Layout = new() { Height = 8 } }, 2);
        box.ScrollChildIntoView(target);
        int offsetInLayout = -1;
        box.AfterLayout(() => offsetInLayout = box.ScrollTop);
        scene.Render();
        Assert.AreEqual(0, offsetInLayout);
        Assert.AreEqual(0, box.ScrollTop);
        Assert.AreEqual(10, target.Bounds.Y);

        currentRelease();
        scene.Render();
        Assert.AreEqual(0, box.ScrollTop, "Releasing does not revive the older reveal");
        box.ScrollChildIntoView(target);
        var presented = scene.Render().Presentation.GetAwaiter().GetResult()!;
        Assert.AreEqual(6, box.ScrollTop);
        Assert.AreEqual("row 02", presented.GetText(0, 4, 6));
    }

    [TestMethod]
    [DataRow(false, "orthogonal-absolute")]
    [DataRow(true, "orthogonal-relative")]
    [DataRow(false, "zero")]
    [DataRow(true, "zero")]
    [DataRow(false, "no-write")]
    [DataRow(true, "same-relative")]
    [DataRow(false, "both-absolute")]
    [DataRow(true, "after-done")]
    [DataRow(false, "sticky-satisfied")]
    [DataRow(false, "rounds-to-end")]
    public void PendingEndCanReleaseAnAnchorOnlyWhileTheNativeTargetIsStillQueued(bool horizontal, string next)
    {
        using RenderContext scene = new(30, 20);
        var box = new ScrollBoxRenderable(scene)
        {
            ScrollX = true, StickyScroll = true, StickyStart = horizontal ? StickyEdge.Left : StickyEdge.Top,
            Layout = new() { Width = 12, Height = 5 }
        };
        box.Content.Layout = box.Content.Layout with { FlexDirection = horizontal ? FlexDirection.Row : FlexDirection.Column };
        box.HorizontalScrollBar.Visible = box.VerticalScrollBar.Visible = false;
        scene.Root.Add(box);
        for (int i = 0; i < 15; i++) box.Add(Strip());
        scene.Render();
        int startMax = horizontal ? box.HorizontalScrollBar.Maximum : box.VerticalScrollBar.Maximum;
        var anchor = box.Children[^1];
        if (next == "sticky-satisfied")
        {
            box.StickyStart = StickyEdge.Bottom;
            SetPosition(startMax); // Native clears a satisfied pending target on the sticky axis.
            box.Anchor(anchor);
        }
        else if (next == "rounds-to-end")
        {
            SetPosition(startMax - 1);
            box.Anchor(anchor);
            box.VerticalScrollBar.ScrollBy(0.75); // Rounds to max but doesn't request a native end target.
            Assert.AreEqual(startMax, Position());
        }
        else
        {
            SetPosition(int.MaxValue);
            box.Anchor(anchor);
        }
        switch (next)
        {
            case "orthogonal-absolute": box.ScrollLeft = 2; break;
            case "orthogonal-relative": box.ScrollBy(0, 2); break;
            case "zero": box.ScrollBy(0, 0); break;
            case "sticky-satisfied": box.ScrollBy(0, 0); break;
            case "same-relative": box.ScrollBy(-1, 0); break;
            case "both-absolute": box.ScrollTo(2, startMax - 1); break;
            case "after-done":
                // DONE consumed the target even though a borrowed draft was never committed.
                using (scene.Session.BeginFrame()) { }
                box.ScrollBy(0, 0);
                break;
        }

        box.Add(Strip(2));
        scene.Render();
        bool released = next is "orthogonal-absolute" or "orthogonal-relative" or "zero";
        int settled = released ? startMax + 2 : next is "same-relative" or "both-absolute" ? startMax - 1 : startMax;
        Assert.AreEqual(settled, Position());
        box.StickyStart = horizontal ? StickyEdge.Left : StickyEdge.Top;
        box.ScrollTo(0, 0);
        scene.Render();
        Assert.AreEqual(0, Position());

        box.Visible = false;
        var reveal = Strip();
        box.Add(reveal);
        box.ScrollChildIntoView(reveal);
        scene.Render();
        box.Visible = true;
        scene.Render();
        Assert.AreEqual(released ? startMax + 3 : 0, Position());
        Assert.AreEqual(released ? reveal : box.Children[horizontal ? 11 : 4], scene.HitTest(horizontal ? new(11, 0) : new(0, 4)));

        BoxRenderable Strip(int length = 1) => new(scene) { Layout = new() { Width = horizontal ? length : 20, Height = horizontal ? 8 : length } };
        int Position() => horizontal ? box.ScrollLeft : box.ScrollTop;
        void SetPosition(int value)
        {
            if (horizontal) box.ScrollLeft = value;
            else box.ScrollTop = value;
        }
    }

    private static ScrollBoxRenderable CreateAnchorFixture(RenderContext scene)
    {
        var box = new ScrollBoxRenderable(scene)
        {
            Layout = new() { Width = 12, Height = 5 }, StickyScroll = true, StickyStart = StickyEdge.Top
        };
        scene.Root.Add(box);
        for (int i = 0; i < 15; i++) box.Add(new TextRenderable(scene) { Content = $"row {i:00}", Layout = new() { Height = 1 } });
        scene.Render();
        return box;
    }

    [TestMethod]
    public void ReparentingKeepsTheOldNativeBoundsUntilTheOrdinaryParentPaints()
    {
        using RenderContext scene = new(20, 10);
        var scroll = new ScrollBoxRenderable(scene) { Layout = new() { Width = 12, Height = 5 } };
        var ordinary = new BoxRenderable(scene) { Layout = new() { Width = 7, Height = 5 } };
        scene.Root.Add(scroll);
        scene.Root.Add(ordinary);
        var row = new BoxRenderable(scene) { Layout = new() { Height = 2 } };
        var text = new TextRenderable(scene) { Content = "row", Layout = new() { Height = 1 } };
        row.Add(text);
        scroll.Add(row);
        scene.Render();
        var previous = row.Bounds;
        ordinary.Add(row);
        Assert.AreEqual(previous, row.Bounds);
        Assert.AreEqual(new CellRect(0, 0, 12, 1), text.Bounds, "The unqueried descendant also keeps its old native placement");
        scene.Render();
        Assert.AreEqual(new CellRect(0, 5, 7, 2), row.Bounds);
        Assert.AreEqual(new CellRect(0, 5, 7, 1), text.Bounds);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task HeldOverlayArrowReleasesWhenPaddingOrLayoutRemovesItsRange(bool changePadding)
    {
        await using HostedRuntimeDriver driver = new(20, 10);
        var box = Create(driver, height: 6, rows: 0);
        var row = new BoxRenderable(box.Context) { Layout = new() { Height = changePadding ? 6 : 7 } };
        box.Add(row);
        if (changePadding) box.Viewport.Options = new() { PaddingTop = 1 };
        var bar = box.VerticalScrollBar;
        bar.Options = new() { Overlay = true, ShowArrows = true, Visibility = changePadding ? ScrollBarVisibility.Auto : ScrollBarVisibility.Always };
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        Assert.AreEqual(1, bar.Maximum);
        var arrow = bar.StartArrowBounds;
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, arrow.X, arrow.Y, MouseButton.Left));
        Assert.AreSame(box, box.Context.Captured);
        Assert.AreEqual(0, box.ScrollTop);
        await driver.DispatchAsync(() =>
        {
            if (changePadding) box.Viewport.Options = new();
            else row.Layout = row.Layout with { Height = 6 };
        });
        await driver.AdvanceAsync();
        Assert.AreEqual(0, bar.Maximum);
        Assert.AreEqual(!changePadding, bar.Visible);
        Assert.IsNull(box.Context.Captured);
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(600));
        Assert.AreEqual(0, (await driver.StateAsync()).PendingTimers);
        Assert.AreEqual(0, box.ScrollTop);
    }

    [TestMethod]
    public async Task NativeArrowPaintAndRepeatUseTheScrollBoxCaptureAndManualClock()
    {
        await using HostedRuntimeDriver driver = new(20, 10);
        var box = Create(driver, height: 6);
        var bar = box.VerticalScrollBar;
        bar.Options = new() { ShowArrows = true, Overlay = true, Thickness = 2 };
        bar.EndArrowOptions = new() { Glyph = new Rune('v'), ForegroundColor = Color.White };
        bar.ScrollStep = 2;
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        Assert.AreEqual(12, box.Viewport.Bounds.Width);
        Assert.AreEqual(new CellRect(10, 5, 1, 1), bar.EndArrowBounds);
        Assert.AreEqual("v", (await driver.CaptureAsync()).GetText(10, 5, 1));
        Assert.AreSame(box, box.Context.HitTest(new(10, 5)));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, 10, 5, MouseButton.Left));
        Assert.AreEqual(2, box.ScrollTop);
        Assert.AreSame(box, box.Context.Captured);
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(499));
        Assert.AreEqual(2, box.ScrollTop);
        await driver.DispatchAsync(() => bar.ScrollStep = 3);
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(1));
        Assert.AreEqual(5, box.ScrollTop);
        await driver.DispatchAsync(() => bar.ShowArrows = false);
        Assert.IsNull(box.Context.Captured);
        await driver.AdvanceAsync(TimeSpan.FromMilliseconds(400));
        Assert.AreEqual(5, box.ScrollTop);
        Assert.IsTrue((await driver.StateAsync()).IsIdle);
    }

    [TestMethod]
    public void MacOSPolicyUsesMonotonicBurstsAndResetsWithoutTimers()
    {
        var clock = new ManualTimeProvider();
        var acceleration = new MacOSScrollAcceleration(clock);
        Assert.AreEqual(1d, acceleration.Tick()); // timestamp zero is a valid first sample
        clock.Advance(TimeSpan.FromMilliseconds(4));
        Assert.AreEqual(1d, acceleration.Tick());
        clock.Advance(TimeSpan.FromMilliseconds(2));
        Assert.AreEqual(6d, acceleration.Tick());
        clock.Advance(TimeSpan.FromMilliseconds(120));
        Assert.IsTrue(acceleration.Tick() is > 1 and < 6);
        clock.Advance(TimeSpan.FromMilliseconds(151));
        Assert.AreEqual(1d, acceleration.Tick());
        acceleration.Reset();
        clock.Advance(TimeSpan.FromMilliseconds(6));
        Assert.AreEqual(1d, acceleration.Tick());
        Assert.AreEqual(0, clock.PendingTimers);
    }

    [TestMethod]
    public void PartOptionsAndCullingUseTheNativeViewportAndContentStyles()
    {
        using RenderContext scene = new(20, 10);
        var box = new ScrollBoxRenderable(scene)
        {
            Layout = new() { Width = 12, Height = 6, Padding = new() { Left = 1 } }
        };
        box.Wrapper.BackgroundColor = Color.FromName("red");
        box.Viewport.Options = new() { PaddingLeft = 1, PaddingTop = 1, BackgroundColor = Color.FromName("blue") };
        box.Content.BackgroundColor = Color.FromName("green");
        box.Content.Layout = box.Content.Layout with { RowGap = 1 };
        box.VerticalScrollBar.Options = new() { Thickness = 2, Gap = 1 };
        scene.Root.Add(box);
        for (int row = 0; row < 17; row++)
            box.Add(new TextRenderable(scene) { Content = $"{row}", Layout = new() { Height = 1 } });
        var last = box.Children[^1];
        var frame = scene.Render().Presentation.GetAwaiter().GetResult()!;
        Assert.AreEqual(new CellRect(0, 0, 9, 6), box.Wrapper.Bounds);
        Assert.AreEqual(new CellRect(0, 0, 9, 6), box.Viewport.Bounds);
        Assert.AreEqual(new CellRect(10, 0, 2, 6), box.VerticalScrollBar.Bounds);
        Assert.AreEqual(5, box.VerticalScrollBar.ViewportSize);
        Assert.AreEqual("0", frame.GetText(2, 1, 1));
        Assert.AreEqual("1", frame.GetText(2, 3, 1));
        Assert.AreEqual(Color.FromName("blue"), frame[0, 0].Background);
        Assert.AreEqual(Color.FromName("green"), frame[1, 1].Background);
        Assert.IsFalse(ReachesHooks(last));
        box.ViewportCulling = false;
        scene.Render();
        Assert.IsTrue(ReachesHooks(last));
        Assert.AreNotSame(last, scene.HitTest(new(2, 7)), "Disabling culling does not disable native clipping");
        Assert.ThrowsExactly<NativeException>(() => box.SetCullingViewport(scene.Root));
    }

    [TestMethod]
    public void OrdinaryBoxCanSetAndClearASameSessionCullingViewport()
    {
        using RenderContext scene = new(20, 25);
        var viewport = new BoxRenderable(scene) { Layout = new() { Position = PositionType.Absolute, Width = 10, Height = 5 } };
        var owner = new BoxRenderable(scene) { Layout = new() { Width = 10, Height = 20 } };
        scene.Root.Add(viewport);
        scene.Root.Add(owner);
        for (int row = 0; row < 17; row++) owner.Add(new BoxRenderable(scene) { Layout = new() { Height = 1 } });
        var last = owner.Children[^1];
        owner.SetCullingViewport(viewport);
        scene.Render();
        Assert.IsFalse(ReachesHooks(last));
        owner.SetCullingViewport(null);
        viewport.Dispose();
        scene.Render();
        Assert.IsTrue(ReachesHooks(last));
        Assert.AreSame(last, scene.HitTest(new(0, 16)));
    }

    private static unsafe bool ReachesHooks(Renderable node) => node.Context.Session.WithScene((owner, _, _) =>
    {
        var handle = node.NodeHandle(owner);
        uint reachable = 0;
        owner.Check(Native.ot_scene_reaches_hooks(owner.Pointer, &handle, &reachable), "ot_scene_reaches_hooks", handle);
        return reachable != 0;
    });

    private static unsafe (uint Visible, uint X, uint Y) Cursor(RenderContext scene) => scene.Session.WithHandle((owner, session) =>
    {
        var cursor = ot_scene_cursor_state.Init();
        owner.Check(Native.ot_scene_get_cursor_state(owner.Pointer, &session, &cursor), "ot_scene_get_cursor_state", session);
        return (cursor.visible, cursor.x, cursor.y);
    });
}
