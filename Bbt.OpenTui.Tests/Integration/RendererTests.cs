using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;
using Bbt.OpenTui.Interop;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class RendererTests
{
    [TestMethod]
    public void CurrentFrameCommitResetAndResize()
    {
        using RendererHarness harness = new(10, 2);
        using FrameDraft draft = harness.Renderer.BeginFrame();
        FrameDrawingSurface borrowed = draft.Surface;
        borrowed.DrawText("first界", 0, 0, Color.White);
        FrameSnapshot first = new(draft.Commit(true).Presentation.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult()!);

        Assert.AreEqual("first界", first.GetText(0, 0, 7));
        Assert.ThrowsExactly<ObjectDisposedException>(() => borrowed.Clear(Color.Black));
        FrameSnapshot second = harness.RenderOnce(b => b.DrawText("next", 0, 1, Color.White));
        Assert.AreEqual("          ", second.GetText(0, 0, 10));
        Assert.AreEqual("next", second.GetText(0, 1, 4));
        Assert.IsEmpty(second.Diff(harness.RenderOnce(b => b.DrawText("next", 0, 1, Color.White))));

        using FrameDraft current = harness.Renderer.BeginFrame();
        ulong presented = harness.Renderer.Session.RendererState.PresentedFrames;
        harness.Resize(4, 1);

        Assert.ThrowsExactly<InvalidOperationException>(current.Capture);
        Assert.ThrowsExactly<InvalidOperationException>(() => current.Commit(true));
        Assert.AreEqual(presented, harness.Renderer.Session.RendererState.PresentedFrames);
        Assert.IsFalse(harness.Renderer.Session.RendererState.FramePending);
        current.Dispose();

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
        using FrameDraft stale = renderer.BeginFrame();
        renderer.Resize(4, 1);
        Assert.ThrowsExactly<InvalidOperationException>(stale.Capture);
        stale.Dispose();
        using FrameDraft live = renderer.BeginFrame();

        renderer.Dispose();
        renderer.Dispose();

        Assert.ThrowsExactly<ObjectDisposedException>(live.Capture);
        Assert.ThrowsExactly<ObjectDisposedException>(stale.Capture);
    }

    [TestMethod]
    public void CommitReportsFrameStatus()
    {
        using Renderer renderer = new(6, 1);

        FrameSubmission first = renderer.RenderOnce(next => next.DrawText("hello", 0, 0, Color.White));
        Assert.AreEqual(FrameStatus.Pending, first.Status);
        Assert.IsNotNull(first.Presentation.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
        FrameSubmission forced = renderer.RenderOnce(next => next.DrawText("hello", 0, 0, Color.White), force: true);
        Assert.AreEqual(FrameStatus.Pending, forced.Status);
        Assert.IsNotNull(forced.Presentation.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
    }

    [TestMethod]
    public unsafe void NativeHitsArePresentedWithFrame()
    {
        using RendererHarness h = new(8, 2);
        // Real native node fixture: arbitrary managed AddHitRegion/clip grids were retired.
        h.Renderer.Session.WithScene((owner, session, root) =>
        {
            ot_handle node = default;
            owner.Check(Native.ot_scene_create_node(owner.Pointer, &session, OT_SCENE_BOX, 42, &node), "test hit node");
            owner.Register(node, NativeResourceKind.SceneNode, owningSession: session);
            owner.Check(Native.ot_scene_set_style(owner.Pointer, &node, OT_STYLE_DIMENSION, OT_DIMENSION_WIDTH, 0, OT_UNIT_POINT, 4, 0), "test width");
            owner.Check(Native.ot_scene_set_style(owner.Pointer, &node, OT_STYLE_DIMENSION, OT_DIMENSION_HEIGHT, 0, OT_UNIT_POINT, 1, 0), "test height");
            owner.Check(Native.ot_scene_move_node(owner.Pointer, &node, &root, 0), "test placement");
            return 0;
        });
        FrameSubmission submission = h.Renderer.RenderOnce(_ => { }, useMouse: true);
        Assert.IsNotNull(submission.Presentation.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());

        Assert.AreEqual(42u, h.Renderer.CheckHit(2, 0));
        Assert.AreEqual(0u, h.Renderer.CheckHit(7, 1));
    }
}
