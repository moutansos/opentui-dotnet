using Bbt.OpenTui.Input;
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
        using RenderContext context = new();
        using Renderer renderer = new(20, 10);
        ScrollBoxRenderable box = Create(context);
        context.Render(renderer);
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
        context.Render(renderer);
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
    public async Task DisposingFromAutomaticScrollbarBlurDoesNotFaultTheHost()
    {
        await using HostedRuntimeDriver driver = new(20, 10);
        ScrollBoxRenderable box = Create(driver.Host.Context);
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            box.VerticalScrollBar.Focus();
            box.VerticalScrollBar.LostFocus += (_, _) => box.Dispose();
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
        box.VerticalScrollBar.GotFocus += (_, _) =>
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
        await driver.DispatchAsync(() => Assert.AreNotSame(box.VerticalScrollBar, driver.Host.Context.Captured));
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
        Assert.IsFalse(box.IsFollowing);
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(position, edge == StickyEdge.Bottom ? box.ScrollTop : box.ScrollLeft);
            Assert.IsTrue(box.HasManualScroll);
        });
    }

    [TestMethod]
    public async Task AutomaticGuttersDisappearWhenBothAxesFitWithoutThem()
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
            Assert.IsFalse(box.VerticalScrollBar.Visible);
            Assert.IsFalse(box.HorizontalScrollBar.Visible);
            Assert.AreEqual(new CellRect(0, 0, 12, 5), box.Viewport.Bounds);
            Assert.AreEqual(0, box.VerticalScrollBar.Maximum);
            Assert.AreEqual(0, box.HorizontalScrollBar.Maximum);
        });
        Assert.IsTrue((await driver.StateAsync()).IsIdle);
    }

    [TestMethod]
    public async Task WrappedTextShrinkConvergesToTheSameLayoutAsFreshContent()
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
            Content = new('x', 60), WrapMode = WrapMode.Character, Layout = new() { FlexShrink = 0 }
        });
        driver.Host.Root.Add(fresh);
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.IsTrue(old.VerticalScrollBar.Visible);
            Assert.IsFalse(fresh.VerticalScrollBar.Visible);
            text.Content = new('x', 60);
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
            box.VerticalScrollBar.Focus();
            box.VerticalScrollBar.LostFocus += (_, _) => lost++;
            ((TextRenderable)box.Children[0]).Content = "changed";
        });
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreSame(box.VerticalScrollBar, driver.Host.Focused);
            Assert.AreEqual(0, lost);
        });
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, 11, 0, MouseButton.Left));
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreSame(box.VerticalScrollBar, driver.Host.Context.Captured);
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
    public void FailedGutterProbeRestoresNativeDisplayAndCanBeRetried()
    {
        using RenderContext context = new();
        using Renderer renderer = new(20, 10);
        ScrollBoxRenderable box = new(context) { Layout = new() { Width = 12, Height = 5 } };
        MeasuredChild child = new(context);
        box.Add(child);
        context.Root.Add(box);
        context.Render(renderer);
        Assert.IsTrue(box.VerticalScrollBar.Visible);
        child.Fail = true;
        child.InvalidateMeasurement();
        Assert.ThrowsExactly<InvalidOperationException>(() => context.Render(renderer));
        Assert.IsTrue(context.IsDirty);
        Assert.IsTrue(box.VerticalScrollBar.Visible);
        child.Fail = false;
        child.InvalidateMeasurement();
        context.Render(renderer);
        Assert.AreEqual(11, box.Viewport.Bounds.Width);
        Assert.AreEqual(new CellRect(11, 0, 1, 5), box.VerticalScrollBar.Bounds);
    }

    private sealed class MeasuredChild : Renderable
    {
        internal bool Fail { get; set; }

        internal MeasuredChild(RenderContext context) : base(context)
        {
            Layout = new() { FlexShrink = 0 };
            LayoutNode.SetMeasureFunc((_, _, _, _) => Fail ? throw new InvalidOperationException("measure") : new LayoutSize(6, 20));
        }

        internal void InvalidateMeasurement() { LayoutNode.MarkDirty(); RequestRender(); }
    }
}
