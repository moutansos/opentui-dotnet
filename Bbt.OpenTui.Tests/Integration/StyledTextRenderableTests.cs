using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Tests.Harness;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class StyledTextRenderableTests
{
    private sealed class LifecycleWriter(RenderContext context) : Renderable(context)
    {
        internal void Start() => RegisterLifecycle();
        internal Action? Update;
        protected override void OnLifecyclePass() => Update?.Invoke();
    }

    [TestMethod]
    public async Task LaterLifecycleMutationsUploadBeforeLayoutEvenWhenYogaSkipsMeasurement()
    {
        await using HostedRuntimeDriver driver = new(8, 3);
        TextRenderable flow = new(driver.Host.Context) { Content = "old", Layout = new() { Width = 6, Height = 1 } };
        LifecycleWriter writer = new(driver.Host.Context);
        writer.Start();
        driver.Host.Root.Add(flow);
        driver.Host.Root.Add(writer);
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() => { writer.Update = () => flow.Content = "new"; writer.RequestRender(); });
        await driver.RunUntilIdleAsync();
        Assert.AreEqual("new", (await driver.CaptureAsync()).GetText(0, 0, 3));
        Assert.IsFalse(await driver.ReadAsync(() => driver.Host.Context.IsDirty));
    }

    [TestMethod]
    public async Task InlineInheritanceWrapsAsOneFlowAndMutationsReflowThroughTheHostedRuntime()
    {
        await using HostedRuntimeDriver driver = new(6, 6);
        TextRenderable flow = new(driver.Host.Context) { Attributes = TextAttributes.Bold, WrapMode = WrapMode.Character };
        TextNode prefix = flow.Add("ab", new(Color.Rgb(255, 0, 0)));
        TextNode nested = new(driver.Host.Context, "界", new(Attributes: TextAttributes.Italic));
        prefix.Add(nested);
        flow.Add("cde");
        driver.Host.Root.Add(flow);
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual("ab界cd", frame.GetText(0, 0, 6));
        Assert.AreEqual("e", frame.GetText(0, 1, 1));
        Assert.AreEqual(Color.Rgb(255, 0, 0), frame[2, 0].Foreground);
        Assert.AreEqual(TextAttributes.Bold | TextAttributes.Italic, frame[2, 0].Attributes);
        Assert.AreEqual(0, await driver.ReadAsync(() => flow.Children.Count), "Inline content creates no independent Yoga children");
        Assert.IsFalse(await driver.ReadAsync(() => prefix.IsDirty));

        await driver.DispatchAsync(() =>
        {
            nested.Text = "👩‍💻e\u0301";
            nested.Style = new(Color.Rgb(0, 255, 0), Attributes: TextAttributes.Underline);
        });
        await driver.RunUntilIdleAsync();
        frame = await driver.CaptureAsync();
        Assert.AreEqual("ab👩‍💻e\u0301c", frame.GetText(0, 0, 6));
        Assert.AreEqual("de", frame.GetText(0, 1, 2));
        Assert.AreEqual(Color.Rgb(0, 255, 0), frame[2, 0].Foreground);
        Assert.AreEqual(TextAttributes.Bold | TextAttributes.Underline, frame[2, 0].Attributes);

        await driver.ResizeAsync(12, 6);
        await driver.RunUntilIdleAsync();
        Assert.AreEqual("ab👩‍💻e\u0301cde", (await driver.CaptureAsync()).GetText(0, 0, 8));
        await driver.DispatchAsync(() => flow.Foreground = Color.Rgb(0, 0, 255));
        await driver.RunUntilIdleAsync();
        frame = await driver.CaptureAsync();
        Assert.AreEqual(Color.Rgb(255, 0, 0), frame[0, 0].Foreground, "Explicit child color overrides a changed flow default");
        Assert.AreEqual(Color.Rgb(0, 0, 255), frame[5, 0].Foreground);

        await driver.DispatchAsync(() => { nested.Text = nested.Text; nested.Style = nested.Style; flow.Foreground = flow.Foreground; });
        Assert.AreEqual(0, await driver.RunUntilIdleAsync(), "No-op mutations leave a static flow idle");
        await driver.DisposeAsync();
        Assert.IsTrue(nested.IsDisposed);
    }

    [TestMethod]
    public void InlineTreeMovesDetachesValidatesAndDisposesWithExplicitOwnership()
    {
        using RenderContext context = new();
        using RenderContext other = new();
        TextRenderable first = new(context), second = new(context);
        TextNode a = first.Add("a"), b = first.Add("b"), c = a.Add("c");
        Assert.ThrowsExactly<InvalidOperationException>(() => c.Add(a));
        Assert.ThrowsExactly<InvalidOperationException>(() => first.Add(first.TextNode));
        Assert.ThrowsExactly<InvalidOperationException>(() => second.Add(new TextNode(other, "foreign")));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => second.Add(c, 1));
        Assert.AreSame(a, c.Parent);
        first.InsertBefore(b, a);
        Assert.AreEqual("bac", first.Content);
        second.Add(c);
        Assert.AreEqual("ba", first.Content);
        Assert.AreEqual("c", second.Content);
        Assert.IsTrue(second.Remove(c));
        Assert.IsFalse(c.IsDisposed);
        Assert.IsNull(c.Parent);
        first.Add(c);
        first.Content = "plain";
        Assert.IsNull(c.Parent, "Assigning content detaches previous inline nodes");
        Assert.IsFalse(c.IsDisposed);
        first.Add(c);
        first.Dispose();
        Assert.IsTrue(c.IsDisposed);
        Assert.IsFalse(a.IsDisposed, "Previously detached nodes remain caller-owned");
        a.Dispose();
        b.Dispose();
        c.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => c.Text = "no");
        Assert.ThrowsExactly<ObjectDisposedException>(() => first.Add("no"));
    }

    [TestMethod]
    public async Task StyledAssignmentPlainReplacementInsetsAndTruncationUseNativeMeasurement()
    {
        await using HostedRuntimeDriver driver = new(8, 4);
        TextRenderable flow = new(driver.Host.Context)
        {
            StyledContent = new(new StyledChunk("ab", new(Attributes: TextAttributes.Bold)),
                new StyledChunk("cdefghij", new(Attributes: TextAttributes.Italic))),
            WrapMode = WrapMode.Character,
            Layout = new() { FlexShrink = 0 }
        };
        BoxRenderable inset = new(driver.Host.Context) { Layout = new() { Width = 8, Height = 4 } };
        inset.Add(flow);
        driver.Host.Root.Add(inset);
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        Assert.AreEqual(2, flow.Bounds.Height, "Measure through the actual scene constraint; an owned node has no arbitrary-width ABI probe.");
        await driver.DispatchAsync(() => inset.Layout = inset.Layout with { Padding = new(1) });
        await driver.RunUntilIdleAsync();
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual("abcdef", frame.GetText(1, 1, 6));
        Assert.AreEqual("ghij", frame.GetText(1, 2, 4));
        Assert.AreEqual(6u, await driver.ReadAsync(() => flow.GetLogicalLineInfo()[0].Width));
        await driver.DispatchAsync(() => { flow.WrapMode = WrapMode.None; flow.Truncate = true; });
        await driver.RunUntilIdleAsync();
        Assert.AreEqual("a...ij", (await driver.CaptureAsync()).GetText(1, 1, 6));
        await driver.DispatchAsync(() => flow.Content = "plain");
        await driver.RunUntilIdleAsync();
        frame = await driver.CaptureAsync();
        Assert.AreEqual("plain", frame.GetText(1, 1, 5));
        Assert.AreEqual(TextAttributes.None, frame[1, 1].Attributes);
        await driver.DispatchAsync(flow.Clear);
        await driver.RunUntilIdleAsync();
        Assert.AreEqual("", (await driver.CaptureAsync()).ToPlainText(trimTrailingSpaces: true).Trim());
    }

    [TestMethod]
    public async Task GraphemesSplitAcrossChunksAreNotSplitIntoIndependentLayoutRuns()
    {
        await using HostedRuntimeDriver driver = new(4, 3);
        TextRenderable flow = new(driver.Host.Context)
        {
            StyledContent = new(new StyledChunk("e"), new StyledChunk("\u0301界", new(Attributes: TextAttributes.Bold)),
                new StyledChunk("👩"), new StyledChunk("‍💻")),
            WrapMode = WrapMode.Character
        };
        driver.Host.Root.Add(flow);
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual("e\u0301界", frame.GetText(0, 0, 3));
        Assert.AreEqual("👩‍💻", frame.GetText(0, 1, 2));
        Assert.AreEqual(5u, await driver.ReadAsync(() => flow.ScrollWidth));
    }

    [TestMethod]
    public async Task NativeTabsKeepStylesAndHiddenInlineMutationsReflowWhenShown()
    {
        await using HostedRuntimeDriver driver = new(16, 4);
        TextRenderable flow = new(driver.Host.Context) { TabIndicator = new('→'), WrapMode = WrapMode.Character };
        flow.Add("a\t");
        TextNode colored = flow.Add("b", new(Color.Rgb(255, 0, 0)));
        driver.Host.Root.Add(flow);
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        FrameSnapshot initial = await driver.CaptureAsync();
        Assert.AreEqual("a→ b", initial.GetText(0, 0, 4));
        Assert.AreEqual(Color.Rgb(255, 0, 0), initial[3, 0].Foreground);
        await driver.DispatchAsync(() => flow.TabIndicatorColor = Color.Rgb(0, 200, 255));
        await driver.RunUntilIdleAsync();
        Assert.AreEqual(Color.Rgb(0, 200, 255), (await driver.CaptureAsync())[1, 0].Foreground);
        await driver.DispatchAsync(() => { flow.Visible = false; colored.Text = "bcdef"; });
        await driver.RunUntilIdleAsync();
        await driver.ResizeAsync(6, 4);
        await driver.DispatchAsync(() => flow.Visible = true);
        await driver.RunUntilIdleAsync();
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual("ef", frame.GetText(0, 1, 2));
        Assert.AreEqual(Color.Rgb(255, 0, 0), frame[0, 1].Foreground);
    }
}
