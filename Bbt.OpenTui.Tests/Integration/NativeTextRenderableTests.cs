using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;
using Bbt.OpenTui.Text;
using static Bbt.OpenTui.Interop.NativeConstants;
using static Bbt.OpenTui.Text.StyledText;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class NativeTextRenderableTests
{
    [TestMethod]
    public async Task OwnedAndBoundNativeMetadataAlignmentScrollingAndSelection()
    {
        foreach (bool bound in new[] { false, true })
        {
            await using HostedRuntimeDriver driver = new(6, 6);
            var scene = driver.Host.Context;
            const string content = "ABCDEFxy\r\n界e\u0301\n👩‍💻z";
            using TextBuffer? document = bound ? new(scene.ResourceContext) { Text = content } : null;
            using TextBufferView? view = document?.CreateView();
            TextFlowRenderable flow = view is null ? new TextRenderable(scene) { Content = content } : new TextBufferRenderable(scene, view);
            flow.WrapMode = WrapMode.Character;
            flow.TextAlign = TextAlign.Right;
            flow.Layout = new() { Height = 2 };
            flow.Focusable = true;
            scene.Root.Add(flow);
            await driver.StartAsync();

            await driver.ReadAsync(() =>
            {
                ILineInfoProvider lines = flow;
                Assert.AreEqual("ABCDEFxy\n界e\u0301\n👩‍💻z", flow.PlainText);
                Assert.AreEqual(14u, flow.TextLength);
                Assert.AreEqual(3u, lines.LineCount);
                Assert.AreEqual(4, lines.VirtualLineCount);
                Assert.AreEqual(8u, flow.ScrollWidth);
                Assert.AreEqual(4, flow.ScrollHeight);
                Assert.AreEqual(0d, flow.MaxScrollX);
                Assert.AreEqual(2d, flow.MaxScrollY);
                CollectionAssert.AreEqual(new[] { new TextLineInfo(0, 6, 0, 0), new(6, 2, 0, 1), new(9, 3, 1, 0), new(13, 3, 2, 0) },
                    lines.GetLogicalLineInfo().ToArray());
                CollectionAssert.AreEqual(new uint[] { 0, 1 }, lines.GetLineSources(1, 2).ToArray());
                CollectionAssert.AreEqual(new uint[] { 2 }, lines.GetLineSources(3, int.MaxValue).ToArray());
                Assert.AreEqual(0, lines.GetLineSources(int.MaxValue, int.MaxValue).Count);
                Assert.AreEqual(0, lines.GetLineSources(1, 0).Count);
                Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => lines.GetLineSources(-1, 1));
                Assert.AreEqual(2, flow.GetLineInfo().Count);
                return 0;
            });
            Assert.AreEqual("    xy", (await driver.CaptureAsync()).GetText(0, 1, 6));

            await driver.DispatchAsync(() => flow.ScrollTo(500, 1.9));
            await driver.RunUntilIdleAsync();
            Assert.AreEqual(1.9, flow.ScrollY);
            Assert.AreEqual("    xy", (await driver.CaptureAsync()).GetText(0, 0, 6));
            Assert.AreEqual(1u, flow.GetLineInfo()[1].SourceLine);
            Assert.AreEqual(0ul, scene.Session.GetSceneStats().yoga_solves);

            Color highlight = Color.FromName("orange"), ink = Color.FromName("navy");
            await driver.DispatchAsync(() =>
            {
                flow.Focus();
                flow.SelectionBackground = highlight;
                flow.SelectionForeground = ink;
                flow.SetLocalSelection(3, 1, 3, 1); // Native may report a changed anchor even without a range.
                Assert.IsNull(flow.Selection);
                Assert.IsTrue(flow.SetLocalSelection(3, 1, 5, 1));
            });
            await driver.RunUntilIdleAsync();
            Assert.IsTrue(flow.Focused);
            Assert.AreEqual<(uint, uint)?>((9, 12), flow.Selection);
            Assert.AreEqual("界e\u0301", flow.GetSelectedText());
            var selected = await driver.CaptureAsync();
            Assert.AreEqual(highlight, selected[3, 1].Background);
            Assert.AreEqual(ink, selected[3, 1].Foreground);
            Assert.IsTrue(selected[4, 1].IsContinuation);
            await driver.DispatchAsync(() =>
            {
                flow.ScrollY = 99;
                Assert.AreEqual(2d, flow.ScrollY);
                flow.UpdateLocalSelection(0, 0, 5, 1);
            });
            await driver.RunUntilIdleAsync();
            Assert.AreEqual("界e\u0301\n👩‍💻z", flow.GetSelectedText(), "Native update preserves the anchor after scrolling.");
            await driver.DispatchAsync(() =>
            {
                flow.ClearSelection();
                flow.WrapMode = WrapMode.None;
                flow.TextAlign = TextAlign.Left;
                flow.ScrollTo(99, -1);
            });
            await driver.RunUntilIdleAsync();
            Assert.IsNull(flow.Selection);
            Assert.AreEqual(2d, flow.MaxScrollX);
            Assert.AreEqual(2d, flow.ScrollX);
            Assert.AreEqual("CDEFxy", (await driver.CaptureAsync()).GetText(0, 0, 6));
            await driver.DispatchAsync(() => flow.WrapMode = WrapMode.Character);
            await driver.RunUntilIdleAsync();
            Assert.AreEqual(0d, flow.ScrollX);
            Assert.AreEqual("ABCDEF", (await driver.CaptureAsync()).GetText(0, 0, 6));
        }
    }

    [TestMethod]
    public async Task NativeInvalidationDistinguishesPaintIdenticalBytesAndChangedBytes()
    {
        foreach (bool bound in new[] { false, true })
        {
            await using HostedRuntimeDriver driver = new(12, 6);
            var scene = driver.Host.Context;
            using TextBuffer? document = bound ? new(scene.ResourceContext) { Text = "old" } : null;
            using TextBufferView? view = document?.CreateView();
            TextNode? inline = null;
            TextFlowRenderable flow;
            if (view is null) { var owned = new TextRenderable(scene); inline = owned.Add("old"); flow = owned; }
            else flow = new TextBufferRenderable(scene, view);
            scene.Root.Add(flow);
            await driver.StartAsync();
            ulong first = scene.Session.GetSceneStats().work_frame_id;
            Assert.AreEqual("old", (await driver.CaptureAsync()).GetText(0, 0, 3));
            await driver.DispatchAsync(() =>
            {
                flow.TextAlign = TextAlign.Center;
                if (flow is TextRenderable owned) owned.Foreground = Color.FromName("lime");
                else ((TextBufferRenderable)flow).Foreground = Color.FromName("lime");
            });
            await driver.RunUntilIdleAsync();
            var paint = scene.Session.GetSceneStats();
            Assert.IsTrue(paint.work_frame_id > first);
            Assert.AreEqual(0ul, paint.yoga_solves);
            Assert.AreEqual(1u, paint.damage_rows);
            Assert.AreEqual(0u, paint.full_path_reasons);
            Assert.AreEqual(Color.FromName("lime"), (await driver.CaptureAsync())[4, 0].Foreground);

            await driver.DispatchAsync(() =>
            {
                if (inline is not null) inline.Style = new(Color.FromName("orange"), Attributes: TextAttributes.Bold);
                else { document!.SetStyledText(Compose($"{Bold(Fg("orange", "old"))}")); flow.RequestRender(); }
            });
            await driver.RunUntilIdleAsync();
            var same = scene.Session.GetSceneStats();
            Assert.IsTrue(same.work_frame_id > paint.work_frame_id);
            Assert.AreEqual(0ul, same.yoga_solves, "Byte-identical styled replacement must not dirty Yoga.");
            Assert.AreEqual(1u, same.damage_rows);
            Assert.AreEqual(0u, same.full_path_reasons);
            Assert.AreEqual(Color.FromName("orange"), (await driver.CaptureAsync())[4, 0].Foreground);

            await driver.DispatchAsync(() =>
            {
                if (inline is not null) inline.Text = "new";
                else { document!.Text = "new"; flow.RequestRender(); }
            });
            await driver.RunUntilIdleAsync();
            var different = scene.Session.GetSceneStats();
            Assert.IsTrue(different.work_frame_id > same.work_frame_id);
            Assert.IsTrue(different.yoga_solves > 0, "The checked 0.8.4 ABI invalidates on different bytes, even for equal-width ASCII.");
            Assert.AreEqual("new", (await driver.CaptureAsync()).GetText(4, 0, 3));

            await driver.DispatchAsync(flow.RequestRender);
            await driver.RunUntilIdleAsync();
            var retained = scene.Session.GetSceneStats();
            Assert.IsTrue(retained.work_frame_id > different.work_frame_id);
            Assert.AreEqual(0ul, retained.yoga_solves);
            Assert.AreEqual(0u, retained.damage_rows);
            Assert.AreEqual(0u, retained.full_path_reasons);
        }
    }

    private sealed class OwnedView(RenderContext scene) : TextBufferRenderable(scene);

    [TestMethod]
    public async Task BoundViewOwnershipAndNativeTabWidth()
    {
        await using HostedRuntimeDriver driver = new(12, 6);
        var scene = driver.Host.Context;
        using TextBuffer document = new(scene.ResourceContext) { Text = "a\tb" };
        using TextBufferView view = document.CreateView();
        view.SetTabIndicator(new('→'));
        using ResourceContext foreign = new();
        using TextBuffer foreignDocument = new(foreign);
        using TextBufferView foreignView = foreignDocument.CreateView();
        var invalid = Assert.ThrowsExactly<NativeHandleException>(() => new TextBufferRenderable(scene, foreignView));
        Assert.AreEqual(OT_WRONG_CONTEXT, invalid.Error.Status);
        OwnedView own = new(scene);
        var ownedResource = own.View;
        own.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => ownedResource.Document.Text);
        Assert.ThrowsExactly<ObjectDisposedException>(() => ownedResource.VirtualLineCount);

        TextBufferRenderable flow = new(scene, view);
        Assert.AreSame(view, flow.View);
        Assert.ThrowsExactly<NativeContextBusyException>(() => new TextBufferRenderable(scene, view));
        scene.Root.Add(flow);
        await driver.StartAsync();
        Assert.AreEqual("a→ b", (await driver.CaptureAsync()).GetText(0, 0, 4));
        Assert.AreEqual(new TextMeasurement(1, 4), flow.MeasureText());
        await driver.DispatchAsync(() => { flow.TabWidth = 4; flow.TabIndicatorColor = Color.FromName("orange"); });
        await driver.RunUntilIdleAsync();
        Assert.AreEqual("a→   b", (await driver.CaptureAsync()).GetText(0, 0, 6));
        Assert.AreEqual(Color.FromName("orange"), (await driver.CaptureAsync())[1, 0].Foreground);
        Assert.AreEqual(new TextMeasurement(1, 6), flow.MeasureText());

        await driver.DispatchAsync(() =>
        {
            flow.Dispose();
            Assert.AreEqual("a\tb", document.Text);
            flow = new(scene, view);
            scene.Root.Add(flow);
        });
        await driver.RunUntilIdleAsync();
        Assert.AreEqual("a→   b", (await driver.CaptureAsync()).GetText(0, 0, 6));
        await driver.DispatchAsync(() => { document.Dispose(); flow.RequestRender(); });
        await driver.RunUntilIdleAsync();
        Assert.ThrowsExactly<ObjectDisposedException>(() => flow.PlainText);
        Assert.ThrowsExactly<ObjectDisposedException>(() => flow.VirtualLineCount);
        Assert.AreEqual("      ", (await driver.CaptureAsync()).GetText(0, 0, 6));
        Assert.IsFalse(flow.IsDisposed, "Retiring the document unbinds, it does not destroy the native node.");
    }

    [TestMethod]
    public async Task RecordingPhasesSurroundNativeTextWithoutLeakingTheScope()
    {
        await using HostedRuntimeDriver driver = new(8, 6);
        var scene = driver.Host.Context;
        using TextBuffer document = new(scene.ResourceContext) { Text = "body" };
        using TextBufferView view = document.CreateView();
        TextFlowRenderable[] flows = [new TextRenderable(scene) { Content = "body" }, new TextBufferRenderable(scene, view)];
        RecordingSurface? escaped = null;
        foreach (var flow in flows)
        {
            flow.BeforeRender += (_, slot) => slot.DrawText("XXXX!", slot.Bounds.X, slot.Bounds.Y, Color.White);
            flow.AfterRender += (_, slot) =>
            {
                Assert.AreEqual("body", flow.PlainText);
                Assert.ThrowsExactly<InvalidOperationException>(() => flow.TextAlign = TextAlign.Right);
                slot.DrawText("Z", slot.Bounds.X + 1, slot.Bounds.Y, Color.White);
                escaped = slot;
            };
            scene.Root.Add(flow);
        }
        await driver.StartAsync();
        var frame = await driver.CaptureAsync();
        Assert.AreEqual("bZdy!", frame.GetText(0, 0, 5));
        Assert.AreEqual("bZdy!", frame.GetText(0, 1, 5));
        Assert.ThrowsExactly<ObjectDisposedException>(() => escaped!.DrawText("x", 0, 0, Color.White));
    }

    [TestMethod]
    public async Task StyledCompositionKeepsTypesColorsLinksAndTransparency()
    {
        const string url = "https://opentui.com/";
        var chunk = Link(url, Bg("TRANSPARENT", Bold(Fg("brightCyan", "界"))));
        StyledText fragment = Compose($"{chunk} {WithAttributes(TextAttributes.Italic, "e\u0301")}");
        StyledText composed = Compose($"{3:D2} {fragment}!");
        Assert.AreEqual("03 界 e\u0301!", composed.ToString());
        Assert.AreEqual(Color.Rgb(0, 128, 0), Color.FromName("gReEn"));
        Assert.AreEqual(Color.FromName("gray"), Color.FromName("grey"));
        Assert.ThrowsExactly<FormatException>(() => Color.FromName("not-a-color"));
        await using HostedRuntimeDriver driver = new(12, 6);
        var scene = driver.Host.Context;
        Color paper = Color.Rgb(12, 38, 70);
        BoxRenderable under = new(scene) { BackgroundColor = paper, Layout = new() { Height = 2 } };
        TextRenderable flow = new(scene) { StyledContent = composed };
        under.Add(flow);
        scene.Root.Add(under);
        await driver.StartAsync();
        var frame = await driver.CaptureAsync();
        Assert.AreEqual("03 界 e\u0301!", frame.GetText(0, 0, 8));
        Assert.AreEqual(Color.Rgb(102, 255, 255), frame[3, 0].Foreground);
        Assert.AreEqual(paper, frame[3, 0].Background);
        Assert.AreEqual(TextAttributes.Bold, frame[3, 0].Attributes & (TextAttributes)0xff);
        Assert.AreEqual(url, scene.GetLinkAt(new(3, 0)));
        Assert.IsTrue(frame[4, 0].IsContinuation);
        Assert.AreEqual(TextAttributes.Italic, frame[6, 0].Attributes);
    }
}
