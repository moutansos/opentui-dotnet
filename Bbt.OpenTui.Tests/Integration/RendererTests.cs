using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class RendererTests
{
    [TestMethod]
    public void CurrentFrameCommitResetAndResize()
    {
        using var harness = new RendererHarness(10, 2);
        using var borrowed = harness.Renderer.NextBuffer;
        var first = harness.RenderOnce(b => b.DrawText("first界", 0, 0, Color.White), force: true);
        Assert.AreEqual("first界", first.GetText(0, 0, 7));
        Assert.ThrowsExactly<InvalidOperationException>(() => borrowed.Clear(Color.Black));
        var second = harness.RenderOnce(b => b.DrawText("next", 0, 1, Color.White));
        Assert.AreEqual("          ", second.GetText(0, 0, 10));
        Assert.AreEqual("next", second.GetText(0, 1, 4));
        Assert.AreEqual(0, second.Diff(harness.RenderOnce(b => b.DrawText("next", 0, 1, Color.White))).Count);
        using var current = harness.Renderer.CurrentBuffer;
        harness.Resize(4, 1);
        Assert.ThrowsExactly<InvalidOperationException>(() => current.Capture());
        var resized = harness.RenderOnce(b => b.DrawText("done", 0, 0, Color.White));
        Assert.AreEqual("done", resized.ToPlainText());
        Assert.AreEqual("first界", first.GetText(0, 0, 7));
        harness.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => harness.CaptureFrame());
    }

    [TestMethod]
    public void DoubleDisposeOwnerInvalidatesLiveAndStaleBorrowers()
    {
        using var renderer = new Renderer(6, 1);
        using var stale = renderer.NextBuffer;
        renderer.Resize(4, 1);
        Assert.ThrowsExactly<InvalidOperationException>(() => stale.Capture());
        using var live = renderer.NextBuffer;

        renderer.Dispose();
        renderer.Dispose();

        Assert.ThrowsExactly<ObjectDisposedException>(() => live.Capture());
        Assert.ThrowsExactly<ObjectDisposedException>(() => stale.Capture());
    }

    [TestMethod]
    public void CommitReportsFrameStatus()
    {
        using var renderer = new Renderer(6, 1);
        using (var next = renderer.NextBuffer) next.DrawText("hello", 0, 0, Color.White);
        Assert.AreEqual(FrameStatus.Rendered, renderer.RenderOnce());
        Assert.AreEqual(FrameStatus.Rendered, renderer.RenderOnce(force: true));
    }

    [TestMethod]
    public void HitGridIsCommittedWithFrame()
    {
        using var h = new RendererHarness(8, 2);
        h.Renderer.AddHitRegion(1, 0, 3, 1, 42);
        h.RenderOnce(_ => { });
        Assert.AreEqual(42u, h.Renderer.CheckHit(2, 0));
        Assert.AreEqual(0u, h.Renderer.CheckHit(7, 1));
    }
}
