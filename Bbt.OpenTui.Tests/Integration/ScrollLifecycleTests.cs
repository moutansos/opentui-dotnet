using Bbt.OpenTui.Input;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class ScrollLifecycleTests
{
    private static ScrollBoxRenderable Create(RenderContext context)
    {
        ScrollBoxRenderable box = new(context) { ScrollX = true, Layout = new() { Width = 12, Height = 5 } };
        box.Add(new TextRenderable(context) { Content = "content", Layout = new() { Width = 30, Height = 20 } });
        context.Root.Add(box);
        return box;
    }

    [TestMethod]
    [DataRow("top")]
    [DataRow("left")]
    [DataRow("to")]
    [DataRow("by")]
    public void DisposingFromProgrammaticScrollEndsTheOperation(string operation)
    {
        using RenderContext context = new(20, 10);
        ScrollBoxRenderable box = Create(context);
        context.Render();
        int late = 0;
        box.ScrollChanged += (_, _) => box.Dispose();
        box.ScrollChanged += (_, _) => late++;
        switch (operation)
        {
            case "top": box.ScrollTop = 3; break;
            case "left": box.ScrollLeft = 3; break;
            case "to": box.ScrollTo(3, 3); break;
            case "by": box.ScrollBy(3, 3); break;
        }
        Assert.IsTrue(box.IsDisposed);
        Assert.AreEqual(0, late);
        context.Render();
    }

    [TestMethod]
    public async Task DisposingFromStickyLayoutNotificationDoesNotFaultTheHost()
    {
        await using HostedRuntimeDriver driver = new(20, 10);
        ScrollBoxRenderable box = Create(driver.Host.Context);
        box.StickyScroll = true;
        box.StickyStart = StickyEdge.Bottom;
        int late = 0;
        box.ScrollChanged += (_, _) => box.Dispose();
        box.ScrollChanged += (_, _) => late++;
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        Assert.IsTrue(box.IsDisposed);
        Assert.AreEqual(0, late);
        await driver.InputAsync(new KeyEventArgs("x"));
    }

    [TestMethod]
    public async Task DisposingFromLayoutClampWhenScrollbarDisappearsDoesNotFaultTheHost()
    {
        await using HostedRuntimeDriver driver = new(20, 10);
        ScrollBoxRenderable box = Create(driver.Host.Context);
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            box.Focus();
            box.ScrollTop = 3;
            box.ScrollChanged += (_, change) =>
            {
                Assert.AreEqual(ScrollChangeReason.Layout, change.Reason);
                Assert.AreEqual(0, change.Position.Y);
                Assert.IsFalse(box.VerticalScrollBar.Visible);
                box.Dispose();
            };
            box.Children[0].Layout = new() { Width = 1, Height = 1 };
        });
        await driver.RunUntilIdleAsync();
        Assert.IsTrue(box.IsDisposed);
        await driver.InputAsync(new KeyEventArgs("x"));
    }

    [TestMethod]
    [DataRow("hide")]
    [DataRow("detach")]
    [DataRow("dispose")]
    public async Task ThumbFocusHandlersCannotLeaveCaptureOnAnIneligibleWidget(string mutation)
    {
        await using HostedRuntimeDriver driver = new(20, 10);
        ScrollBoxRenderable box = Create(driver.Host.Context);
        box.GotFocus += (_, _) =>
        {
            if (mutation == "hide") box.Visible = false;
            else if (mutation == "detach") driver.Host.Root.Remove(box);
            else box.Dispose();
        };
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, 11, 0, MouseButton.Left));
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() => Assert.IsNull(driver.Host.Context.Captured));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Drag, 19, 9, MouseButton.Left));
        await driver.DispatchAsync(() => Assert.AreNotSame(box, driver.Host.Context.Captured));
    }

    [TestMethod]
    [DataRow(StickyEdge.Bottom, 0)]
    [DataRow(StickyEdge.Bottom, 3)]
    [DataRow(StickyEdge.Right, 0)]
    [DataRow(StickyEdge.Right, 3)]
    public async Task PreLayoutProgrammaticPositionCancelsInitialStickyFollowing(StickyEdge edge, int position)
    {
        await using HostedRuntimeDriver driver = new(20, 10);
        ScrollBoxRenderable box = Create(driver.Host.Context);
        box.StickyScroll = true;
        box.StickyStart = edge;
        if (edge == StickyEdge.Bottom) box.ScrollTop = position;
        else box.ScrollLeft = position;
        Assert.IsTrue(box.IsFollowing, "Before its first solve native still reports an empty, stuck range");
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(position, edge == StickyEdge.Bottom ? box.ScrollTop : box.ScrollLeft);
            Assert.IsTrue(box.HasManualScroll);
        });
    }

    [TestMethod]
    public void RelativeRequestCanReplaceTheExplicitStartBeforeFirstLayout()
    {
        using RenderContext scene = new(20, 10);
        var box = Create(scene);
        box.StickyScroll = true;
        box.StickyStart = StickyEdge.Bottom;
        box.ScrollTop = 0;
        box.ScrollBy(3);
        scene.Render();
        Assert.AreEqual(3, box.ScrollTop);
        Assert.IsTrue(box.HasManualScroll);
        box.ScrollBy(1);
        Assert.AreEqual(4, box.ScrollTop);
    }

    [TestMethod]
    public void HookFreePaintWorksBeforeAndAfterScrollSubscriptionsAndLayoutCallbacks()
    {
        using RenderContext scene = new(20, 10);
        var box = Create(scene);
        box.StickyScroll = true;
        box.StickyStart = StickyEdge.Bottom;
        box.ScrollTop = 0;
        PaintWithoutHooks();
        Assert.AreEqual(0, box.ScrollTop);

        int notifications = 0;
        EventHandler<ScrollPositionChangedEventArgs> listener = (_, _) => notifications++;
        box.VerticalScrollBar.PositionChanged += listener;
        box.ScrollBy(3);
        Assert.AreEqual(1, notifications);
        box.VerticalScrollBar.PositionChanged -= listener;
        int layouts = 0;
        box.AfterLayout(() => layouts++);
        scene.Render();
        Assert.AreEqual(1, layouts);
        PaintWithoutHooks();
        Assert.AreEqual(3, box.ScrollTop);

        void PaintWithoutHooks()
        {
            using var draft = scene.Session.BeginFrame(useMouse: true);
            draft.Commit().Presentation.GetAwaiter().GetResult();
        }
    }

    [TestMethod]
    public async Task AutomaticGuttersResolveWhenBothAxesFitTheCurrentViewport()
    {
        await using HostedRuntimeDriver driver = new(20, 10);
        ScrollBoxRenderable box = Create(driver.Host.Context);
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.IsTrue(box.VerticalScrollBar.Visible);
            Assert.IsTrue(box.HorizontalScrollBar.Visible);
            box.Children[0].Layout = new() { Width = 12, Height = 5 };
        });
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.IsTrue(box.VerticalScrollBar.Visible);
            Assert.IsTrue(box.HorizontalScrollBar.Visible);
            Assert.AreEqual(new CellRect(0, 0, 11, 4), box.Viewport.Bounds);
            // Native auto starts with the existing gutters. Overlay removes the feedback loop
            // for exactly fitting content; the next prepare should hide both native bars.
            box.VerticalScrollBar.Options = box.VerticalScrollBar.Options with { Overlay = true };
            box.HorizontalScrollBar.Options = box.HorizontalScrollBar.Options with { Overlay = true };
        });
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.IsFalse(box.VerticalScrollBar.Visible);
            Assert.IsFalse(box.HorizontalScrollBar.Visible);
            Assert.AreEqual(new CellRect(0, 0, 12, 5), box.Viewport.Bounds);
            Assert.AreEqual(0, box.VerticalScrollBar.Maximum);
            Assert.AreEqual(0, box.HorizontalScrollBar.Maximum);
        });
        Assert.IsTrue((await driver.StateAsync()).IsIdle);
    }

    [TestMethod]
    public async Task WrappedTextShrinkConvergesOnceItFitsTheCurrentInsetViewport()
    {
        await using HostedRuntimeDriver driver = new(30, 12);
        ScrollBoxRenderable old = new(driver.Host.Context) { Layout = new() { Width = 12, Height = 5 } };
        TextRenderable text = new(driver.Host.Context)
        {
            Content = new('x', 150), WrapMode = WrapMode.Character, Layout = new() { FlexShrink = 0 }
        };
        old.Add(text);
        driver.Host.Root.Add(old);
        ScrollBoxRenderable fresh = new(driver.Host.Context) { Layout = new() { Width = 12, Height = 5 } };
        fresh.Add(new TextRenderable(driver.Host.Context)
        {
            Content = new('x', 55), WrapMode = WrapMode.Character, Layout = new() { FlexShrink = 0 }
        });
        driver.Host.Root.Add(fresh);
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.IsTrue(old.VerticalScrollBar.Visible);
            Assert.IsFalse(fresh.VerticalScrollBar.Visible);
            text.Content = new('x', 55);
        });
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.IsFalse(old.VerticalScrollBar.Visible);
            Assert.AreEqual(fresh.ScrollHeight, old.ScrollHeight);
            Assert.AreEqual(fresh.Viewport.Bounds.Width, old.Viewport.Bounds.Width);
            Assert.AreEqual(5, old.ScrollHeight);
        });
    }

    [TestMethod]
    public async Task AutomaticGutterMeasurementDoesNotChurnFocusOrCapture()
    {
        await using HostedRuntimeDriver driver = new(20, 10);
        ScrollBoxRenderable box = Create(driver.Host.Context);
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        int lost = 0;
        await driver.DispatchAsync(() =>
        {
            box.Focus();
            box.LostFocus += (_, _) => lost++;
            ((TextRenderable)box.Children[0]).Content = "changed";
        });
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreSame(box, driver.Host.Focused);
            Assert.AreEqual(0, lost);
        });
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, 11, 0, MouseButton.Left));
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreSame(box, driver.Host.Context.Captured);
            Assert.AreEqual(0, lost);
        });
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Up, 11, 0, MouseButton.Left));
    }

    [TestMethod]
    public void StandaloneScrollbarAllowsDisposalDuringAutomaticBlur()
    {
        using RenderContext context = new();
        ScrollBarRenderable bar = new(context) { ScrollSize = 20, ViewportSize = 5 };
        context.Root.Add(bar);
        bar.Focus();
        bar.LostFocus += (_, _) => bar.Dispose();
        bar.ViewportSize = 20;
        Assert.IsTrue(bar.IsDisposed);
    }

    [TestMethod]
    public void FailedNativeMeasurementDoesNotPresentAndCanBeRetried()
    {
        using RenderContext context = new(20, 10);
        ScrollBoxRenderable box = new(context) { Layout = new() { Width = 12, Height = 5 } };
        MeasuredChild child = new(context);
        box.Add(child);
        context.Root.Add(box);
        CellFrame first = context.Render().Presentation.GetAwaiter().GetResult()!;
        Assert.IsTrue(box.VerticalScrollBar.Visible);
        child.Fail = true;
        child.InvalidateMeasurement();
        int callbacks = 0;
        box.AfterLayout(() => callbacks++);
        var failure = Assert.Throws<Exception>(() => context.Render());
        IReadOnlyList<Exception> errors = failure is AggregateException many ? many.Flatten().InnerExceptions : [failure];
        Assert.IsTrue(errors.All(error => error is InvalidOperationException { Message: "measure" }), failure.ToString());
        Assert.IsTrue(context.IsDirty);
        Assert.AreSame(first, context.Session.CaptureFrame());
        Assert.AreEqual(0, callbacks);
        child.Fail = false;
        child.InvalidateMeasurement();
        context.Render();
        Assert.AreEqual(1, callbacks);
        Assert.AreEqual(11, box.Viewport.Bounds.Width);
        Assert.AreEqual(new CellRect(11, 0, 1, 5), box.VerticalScrollBar.Bounds);
    }

    [TestMethod]
    public void FailedPreflushKeepsAcceptedPrefixWithoutApplyingScrollAndCallbackWaitsWhileHidden()
    {
        using RenderContext context = new(20, 10);
        var scroll = Create(context);
        var sibling = new BoxRenderable(context) { Layout = new() { Width = 2, Height = 1 } };
        context.Root.Add(sibling);
        context.Render();
        int callbacks = 0;
        scroll.Visible = false;
        scroll.AfterLayout(() => callbacks++);
        context.Render();
        Assert.AreEqual(0, callbacks);
        sibling.TranslateX = 2;
        sibling.BackgroundColor = new(0xffff, 0xffff, 0xffff, 0xffff);
        sibling.TranslateX = 5;
        var error = Assert.ThrowsExactly<ScenePropertyException>(() => scroll.ScrollTo(2, 3));
        Assert.AreEqual(1, error.AcceptedCount);
        Assert.IsTrue(error.Discarded);
        context.Mutate(() => Assert.AreEqual(2d, sibling.ReadNativeLayout(LayoutObservation.Paint, flush: false).screen_x));
        Assert.AreEqual(0, scroll.ScrollTop);
        Assert.AreEqual(0, scroll.ScrollLeft);
        scroll.Visible = true;
        context.Render();
        Assert.AreEqual(5, sibling.Bounds.X);
        Assert.AreEqual(1, callbacks);
        context.Render();
        Assert.AreEqual(1, callbacks);
    }

    [TestMethod]
    public void ARejectedScrollOptionOrTargetKeepsPreviouslyAcceptedOptionsAndPosition()
    {
        using RenderContext scene = new(20, 10), other = new(20, 10);
        var box = Create(scene);
        var rejected = box.VerticalScrollBar.Options with { TrackColor = new(0xffff, 0xffff, 0xffff, 0xffff) };
        var native = Assert.ThrowsExactly<NativeException>(() => box.VerticalScrollBar.Options = rejected);
        Assert.AreEqual(NativeConstants.OT_INVALID_ARGUMENT, native.Error.Status);
        Assert.AreNotEqual(rejected, box.VerticalScrollBar.Options);
        scene.Render();
        box.ScrollTo(3);
        Assert.ThrowsExactly<ArgumentException>(() => box.Anchor(new BoxRenderable(other)));
        Assert.ThrowsExactly<ArgumentException>(() => box.ScrollChildIntoView(scene.Root));
        Assert.AreEqual(3, box.ScrollTop);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => box.Viewport.Options = new() { PaddingTop = 65536 });
        Assert.AreEqual(0, box.Viewport.Options.PaddingTop);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ReentrantVerticalChangeSupersedesOnlyVerticalNotification(bool fail)
    {
        using RenderContext scene = new(20, 10);
        var box = Create(scene);
        scene.Render();
        List<string> order = [];
        var error = new InvalidOperationException("vertical listener");
        box.ScrollChanged += (_, args) =>
        {
            order.Add($"box {args.Position.X},{args.Position.Y}");
            if (args.Position.Y == 3) box.ScrollTop = 4;
        };
        box.VerticalScrollBar.PositionChanged += (_, args) =>
        {
            order.Add($"vertical {args.PreviousPosition}->{args.Position}");
            if (fail) throw error;
        };
        box.HorizontalScrollBar.PositionChanged += (_, args) => order.Add($"horizontal {args.PreviousPosition}->{args.Position}");
        if (fail) Assert.AreSame(error, Assert.ThrowsExactly<InvalidOperationException>(() => box.ScrollTo(3, 3)));
        else box.ScrollTo(3, 3);
        scene.Render();
        CollectionAssert.AreEqual(new[] { "box 3,3", "box 3,4", "vertical 3->4", "horizontal 0->3" }, order);
        Assert.AreEqual(new CellPoint(3, 4), new(box.ScrollLeft, box.ScrollTop));
    }

    [TestMethod]
    public void StickyMovementAndOrthogonalClampPublishDifferentAxisReasons()
    {
        using RenderContext scene = new(20, 10);
        var box = Create(scene);
        box.StickyScroll = true;
        box.StickyStart = StickyEdge.Bottom;
        scene.Render();
        box.ScrollLeft = 10;
        scene.Render();
        List<ScrollChangedEventArgs> offsets = [];
        List<ScrollPositionChangedEventArgs> horizontal = [], vertical = [];
        box.ScrollChanged += (_, args) => offsets.Add(args);
        box.HorizontalScrollBar.PositionChanged += (_, args) => horizontal.Add(args);
        box.VerticalScrollBar.PositionChanged += (_, args) => vertical.Add(args);
        box.Children[0].Layout = new() { Width = 2, Height = 30 };
        scene.Render();
        var both = offsets.Single();
        Assert.AreEqual(new CellPoint(10, 16), both.PreviousPosition);
        Assert.AreEqual(new CellPoint(0, 25), both.Position);
        Assert.AreEqual(ScrollChangeReason.Layout, both.Reason);
        Assert.AreEqual(ScrollChangeReason.Layout, both.HorizontalReason);
        Assert.AreEqual(ScrollChangeReason.Sticky, both.VerticalReason);
        Assert.AreEqual(ScrollChangeReason.Layout, horizontal.Single().Reason);
        Assert.AreEqual(ScrollChangeReason.Sticky, vertical.Single().Reason);
    }

    private sealed class MeasuredChild : Renderable
    {
        internal bool Fail { get; set; }

        internal MeasuredChild(RenderContext context) : base(context)
        {
            Layout = new() { FlexShrink = 0 };
            SetMeasureProvider((_, _, _, _) => Fail ? throw new InvalidOperationException("measure") : new LayoutSize(6, 20));
        }

        internal void InvalidateMeasurement() => InvalidateIntrinsicSize();
    }
}
