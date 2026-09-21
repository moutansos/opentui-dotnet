using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class RendererTests
{
    [TestMethod]
    public void CurrentFrameCommitResetAndResize()
    {
        using RendererHarness harness = new(10, 2);
        using OptimizedBuffer borrowed = harness.Renderer.NextBuffer;
        FrameSnapshot first = harness.RenderOnce(b => b.DrawText("first界", 0, 0, Color.White), force: true);

        Assert.AreEqual("first界", first.GetText(0, 0, 7));
        Assert.ThrowsExactly<InvalidOperationException>(() => borrowed.Clear(Color.Black));
        FrameSnapshot second = harness.RenderOnce(b => b.DrawText("next", 0, 1, Color.White));
        Assert.AreEqual("          ", second.GetText(0, 0, 10));
        Assert.AreEqual("next", second.GetText(0, 1, 4));
        Assert.IsEmpty(second.Diff(harness.RenderOnce(b => b.DrawText("next", 0, 1, Color.White))));

        using OptimizedBuffer current = harness.Renderer.CurrentBuffer;
        harness.Resize(4, 1);

        Assert.ThrowsExactly<InvalidOperationException>(current.Capture);

        FrameSnapshot resized = harness.RenderOnce(b => b.DrawText("done", 0, 0, Color.White));

        Assert.AreEqual("done", resized.ToPlainText());
        Assert.AreEqual("first界", first.GetText(0, 0, 7));

        harness.Dispose();

        Assert.ThrowsExactly<ObjectDisposedException>(harness.CaptureFrame);
    }

    [TestMethod]
    public void DoubleDisposeOwnerInvalidatesLiveAndStaleBorrowers()
    {
        using Renderer renderer = new(6, 1);
        using OptimizedBuffer stale = renderer.NextBuffer;
        renderer.Resize(4, 1);
        Assert.ThrowsExactly<InvalidOperationException>(stale.Capture);
        using OptimizedBuffer live = renderer.NextBuffer;

        renderer.Dispose();
        renderer.Dispose();

        Assert.ThrowsExactly<ObjectDisposedException>(live.Capture);
        Assert.ThrowsExactly<ObjectDisposedException>(stale.Capture);
    }

    [TestMethod]
    public void CommitReportsFrameStatus()
    {
        using Renderer renderer = new(6, 1);

        using (OptimizedBuffer next = renderer.NextBuffer)
            next.DrawText("hello", 0, 0, Color.White);

        Assert.AreEqual(FrameStatus.Rendered, renderer.RenderOnce());
        Assert.AreEqual(FrameStatus.Rendered, renderer.RenderOnce(force: true));
    }

    [TestMethod]
    public void HitGridIsCommittedWithFrame()
    {
        using RendererHarness h = new(8, 2);
        h.Renderer.AddHitRegion(1, 0, 3, 1, 42);
        h.RenderOnce(_ => { });

        Assert.AreEqual(42u, h.Renderer.CheckHit(2, 0));
        Assert.AreEqual(0u, h.Renderer.CheckHit(7, 1));
    }
}
