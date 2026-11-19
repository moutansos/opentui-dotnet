using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Tests.Interop;

[TestClass]
public sealed class SceneLayoutMutationTests
{
    private static readonly Color Red = Color.Rgb(255, 0, 0), Blue = Color.Rgb(0, 0, 255);

    [TestMethod]
    public void BoundedFlushRetainsAcceptedPrefixDiscardsOneRejectedPropertyAndAppliesSuffix()
    {
        using RenderContext scene = new(12, 3);
        BoxRenderable box = new(scene) { BackgroundColor = Red, Layout = new() { Width = 4, Height = 2 } };
        scene.Root.Add(box);
        _ = SceneHarness.Present(scene, 12, 3);
        Color malformed = new(0xffff, 0xffff, 0xffff, 0xffff);

        // Fill one batch and two records of the next batch before the real native color rejection.
        for (int i = 1; i <= OT_SCENE_MUTATIONS_MAX; i++) box.ZIndex = i;
        box.TranslateX = 2;
        box.TranslateY = 1;
        box.BackgroundColor = malformed;
        box.BackgroundColor = Blue;
        box.TranslateX = 5;
        Assert.AreEqual(new CellRect(0, 0, 4, 2), box.Bounds);
        Assert.AreEqual(Blue, box.BackgroundColor);
        ScenePropertyException error = Assert.ThrowsExactly<ScenePropertyException>(() => scene.Render());
        Assert.AreEqual(nameof(BoxRenderable.BackgroundColor), error.Property);
        Assert.AreEqual(box.NativeNumber, error.NodeNumber);
        Assert.AreEqual((int)OT_SCENE_MUTATIONS_MAX + 2, error.AcceptedCount);
        Assert.AreEqual(OT_INVALID_ARGUMENT, error.Error.Status);
        Assert.IsTrue(error.Discarded);
        Assert.AreEqual(1UL, scene.Session.RendererState.PresentedFrames);
        // Raw observation here only: the production getter would first flush the valid suffix.
        double acceptedX = scene.Session.WithScene((state, _, _) => ReadPaintX(state, box));
        Assert.AreEqual(2d, acceptedX);
        Assert.AreEqual(new CellRect(0, 0, 4, 2), box.Bounds);
        CellFrame next = SceneHarness.Present(scene, 12, 3);
        Assert.AreEqual(Blue, next[5, 1].Background);
        Assert.AreEqual(Color.Black, next[2, 1].Background);
        Assert.AreEqual(new CellRect(5, 1, 4, 2), box.Bounds);
        Assert.AreEqual(2UL, scene.Session.RendererState.PresentedFrames);
    }

    private static unsafe double ReadPaintX(NativeOwnerState owner, Renderable node)
    {
        ot_handle handle = node.NodeHandle(owner);
        ot_scene_layout value = ot_scene_layout.Init();
        owner.Check(Native.ot_scene_get_layout(owner.Pointer, &handle, OT_LAYOUT_PAINT, &value), "verify native prefix", handle);
        return value.screen_x;
    }

    [TestMethod]
    public void CompleteReplacementIsValidatedAndResetsAutoAndEdges()
    {
        using RenderContext scene = new(20, 10);
        BoxRenderable node = new(scene) { Layout = new() { Width = 4, Height = 2, MarginHorizontal = 1 } };
        scene.Root.Add(node);
        Assert.ThrowsExactly<ArgumentException>(() => node.Layout = new() { Width = 10, MinWidth = LayoutValue.Auto });
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => node.Layout = new() { Width = 10, PaddingVertical = -1 });
        Assert.ThrowsExactly<ArgumentException>(() => node.Layout = new() { Overflow = (Overflow)3 });
        Assert.AreEqual(LayoutValue.Points(4), node.Layout.Width);
        _ = SceneHarness.Present(scene, 20, 10);
        Assert.AreEqual(new CellRect(1, 0, 4, 2), node.Bounds);
        node.Layout = new() { Height = 2 };
        _ = SceneHarness.Present(scene, 20, 10);
        Assert.AreEqual(new CellRect(0, 0, 20, 2), node.Bounds);
        Assert.AreEqual(OT_UNIT_UNDEFINED, node.ReadNativeStyle(OT_STYLE_VALUE, OT_STYLE_VALUE_MARGIN, OT_EDGE_HORIZONTAL).unit);
    }

    [TestMethod]
    public void NativeAttachmentOrderDiffersFromSameParentYogaReorderAndDetachRefreshesIt()
    {
        using RenderContext scene = new(10, 5);
        LayoutOptions absolute = new() { Position = PositionType.Absolute, Width = 4, Height = 2 };
        BoxRenderable a = new(scene) { Layout = absolute, BackgroundColor = Red };
        BoxRenderable b = new(scene) { Layout = absolute, BackgroundColor = Blue };
        TextRenderable text = new(scene) { Content = "b" };
        b.Add(text);
        scene.Root.Add(a);
        scene.Root.InsertBefore(b, a); // attaches after a despite its earlier layout index
        Assert.AreSame(b, scene.Root.Children[0]);
        Assert.AreEqual(Blue, SceneHarness.Present(scene, 10, 5)[1, 0].Background);
        Assert.AreSame(b, scene.HitTest(new(1, 1)));
        scene.Root.Add(b);
        Assert.AreEqual(Blue, SceneHarness.Present(scene, 10, 5)[1, 0].Background);
        Assert.IsTrue(scene.Root.Remove(b));
        Assert.IsNull(scene.HitTest(new(1, 1))); // previous presented hit is no longer eligible
        Assert.AreSame(b, text.Parent);
        Assert.AreEqual("b", text.Content);
        Assert.AreEqual(Red, SceneHarness.Present(scene, 10, 5)[1, 0].Background);
        scene.Root.InsertBefore(b, a);
        CellFrame reattached = SceneHarness.Present(scene, 10, 5);
        Assert.AreEqual(Blue, reattached[1, 0].Background);
        Assert.AreEqual("b", reattached[0, 0].Text);
        Assert.IsTrue(scene.Root.Remove(a));
        scene.Root.InsertBefore(a, b);
        Assert.AreEqual(Red, SceneHarness.Present(scene, 10, 5)[1, 0].Background);
        a.Visible = false;
        Assert.AreEqual(Blue, SceneHarness.Present(scene, 10, 5)[1, 0].Background);
        b.Opacity = 0;
        Assert.AreEqual(Color.Black, SceneHarness.Present(scene, 10, 5)[1, 0].Background);
    }

    [TestMethod]
    public void NativeModesStaticPositionPhysicalOverridesShorthandsAndCompletedBounds()
    {
        using RenderContext scene = new(20, 10);
        BoxRenderable parent = new(scene)
        {
            Layout = new() { PaddingHorizontal = 2, PaddingVertical = 1, Padding = new() { Left = 3 } }
        };
        BoxRenderable child = new(scene)
        {
            Layout = new()
            {
                Width = 4, Height = 2, Position = PositionType.Static,
                Inset = new() { Left = 12, Top = 8 }, MarginHorizontal = 1, MarginVertical = 2,
                Margin = new() { Left = 2 }
            },
            BackgroundColor = Red
        };
        Renderable zero = new(scene) { Layout = new() { Width = 0, Height = 0 } };
        scene.Root.Add(parent); parent.Add(child); scene.Root.Add(zero);
        Assert.AreEqual(default, child.Bounds);
        Assert.AreEqual((float)OT_POSITION_STATIC, child.ReadNativeStyle(OT_STYLE_ENUM, OT_STYLE_ENUM_POSITION_TYPE).value);
        _ = SceneHarness.Present(scene, 20, 10);
        Assert.AreEqual(new CellRect(5, 3, 4, 2), child.Bounds);
        Assert.AreEqual(1f, zero.GetLayout(LayoutObservation.Public).Local.Width);
        Assert.AreEqual(0f, zero.GetLayout(LayoutObservation.Yoga).Local.Width);
        Assert.AreEqual(0f, zero.GetLayout(LayoutObservation.Paint).Local.Width);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => zero.GetLayout((LayoutObservation)3));
        LayoutRect yoga = child.GetLayout(LayoutObservation.Yoga).Local;
        parent.TranslateX = 3.75;
        child.TranslateY = -1;
        Assert.AreEqual(8.75, child.GetLayout(LayoutObservation.Public).ScreenX);
        Assert.AreEqual(8.75, child.GetLayout(LayoutObservation.Paint).ScreenX);
        Assert.AreEqual(2d, child.GetLayout(LayoutObservation.Paint).ScreenY);
        Assert.AreEqual(0d, child.GetLayout(LayoutObservation.Yoga).ScreenX);
        Assert.AreEqual(yoga, child.GetLayout(LayoutObservation.Yoga).Local);
        Assert.AreEqual(new CellRect(5, 3, 4, 2), child.Bounds);
        CellFrame frame = SceneHarness.Present(scene, 20, 10);
        Assert.AreEqual(new CellRect(8, 2, 4, 2), child.Bounds);
        Assert.AreEqual(Red, frame[8, 2].Background);
        Assert.AreEqual(Color.Black, frame[7, 2].Background);
        parent.Layout = new(); child.Layout = child.Layout with { Margin = new(), MarginHorizontal = default, MarginVertical = default };
        parent.TranslateX = child.TranslateY = 0;
        using FrameDraft draft = scene.Session.BeginFrame(); // the #88 entrypoint observes the same scene
        Assert.AreEqual(new CellRect(0, 0, 4, 2), child.Bounds);
    }

    [TestMethod]
    public void DetachedLifetimeAndAttachmentFocusEventsStayOnOwner()
    {
        using ResourceContext owner = new();
        using RenderContext scene = new(owner, 8, 3);
        using RenderContext siblingScene = new(owner, 8, 3);
        BoxRenderable a = new(scene), b = new(scene);
        TextRenderable leaf = new(scene) { Content = "owner", Focusable = true };
        scene.Root.Add(a); scene.Root.Add(b); a.Add(leaf);
        List<AttachmentReason> events = [];
        leaf.AttachmentChanged += (_, args) => { Assert.IsTrue(owner.CheckAccess()); events.Add(args.Reason); };
        leaf.GotFocus += (_, _) => Assert.IsTrue(owner.CheckAccess());
        int loses = 0;
        leaf.LostFocus += (_, _) => { Assert.IsTrue(owner.CheckAccess()); loses++; };
        leaf.Focus(); b.Add(leaf);
        Assert.AreSame(leaf, scene.Focused);
        Assert.IsFalse(a.HasFocusedDescendant);
        Assert.IsTrue(b.HasFocusedDescendant);
        Assert.ThrowsExactly<InvalidOperationException>(() => siblingScene.Root.Add(b));
        Assert.IsTrue(scene.Root.Remove(b));
        Assert.IsNull(scene.Focused);
        Assert.AreEqual(1, loses);
        Assert.IsFalse(scene.Root.HasFocusedDescendant);
        CollectionAssert.AreEqual(new[] { AttachmentReason.Reparented, AttachmentReason.AncestorDetached }, events);
        ot_handle bHandle = scene.Session.WithScene((state, _, _) => b.NodeHandle(state));
        ot_handle leafHandle = scene.Session.WithScene((state, _, _) => leaf.NodeHandle(state));
        scene.Dispose();
        Assert.IsTrue(b.IsDisposed);
        Assert.IsTrue(leaf.IsDisposed);
        Assert.ThrowsExactly<ObjectDisposedException>(() => leaf.Content = "late");
        siblingScene.Session.WithScene((state, _, _) =>
        {
            AssertStale(state, bHandle); AssertStale(state, leafHandle); return 0;
        });
        _ = SceneHarness.Present(siblingScene, 8, 3);
    }

    [TestMethod]
    public unsafe void NativeRejectedMovePreservesLogicalTreeAndLaterMovesSucceed()
    {
        using RenderContext scene = new(8, 3);
        BoxRenderable measured = new(scene), other = new(scene);
        TextRenderable leaf = new(scene) { Content = "move" };
        scene.Root.Add(measured); scene.Root.Add(other); other.Add(leaf);
        scene.Session.WithScene((state, _, _) =>
        {
            ot_handle handle = measured.NodeHandle(state);
            state.Check(Native.ot_scene_set_measure(state.Pointer, &handle, &Measure), "install native leaf fixture", handle);
            return 0;
        });
        int notifications = 0;
        leaf.AttachmentChanged += (_, _) => notifications++;
        NativeException error = Assert.ThrowsExactly<NativeException>(() => measured.Add(leaf));
        Assert.AreEqual(OT_INVALID_ARGUMENT, error.Error.Status);
        Assert.AreEqual(0, measured.Children.Count);
        Assert.AreSame(other, leaf.Parent);
        Assert.AreSame(leaf, other.Children.Single());
        Assert.AreEqual(0, notifications);
        scene.Session.WithScene((state, _, _) =>
        {
            ot_handle handle = measured.NodeHandle(state);
            state.Check(Native.ot_scene_set_measure(state.Pointer, &handle, null), "clear native leaf fixture", handle);
            return 0;
        });
        measured.Add(leaf);
        Assert.AreEqual(1, notifications);
        Assert.AreEqual("move", SceneHarness.Present(scene, 8, 3).GetText(0, 0, 4));
    }

    [TestMethod]
    public void DisposalStillReleasesNativeNodesAfterAttachmentObserverThrows()
    {
        using ResourceContext owner = new();
        using RenderContext scene = new(owner, 8, 3), survivor = new(owner, 8, 3);
        BoxRenderable box = new(scene), detached = new(scene);
        TextRenderable leaf = new(scene) { Content = "leaf" };
        scene.Root.Add(box); box.Add(leaf);
        InvalidOperationException failure = new("attachment observer failed");
        leaf.AttachmentChanged += (_, change) => { if (change.Reason == AttachmentReason.Disposed) throw failure; };
        ot_handle[] handles = scene.Session.WithScene((state, _, root) => new[] { root, box.NodeHandle(state), leaf.NodeHandle(state), detached.NodeHandle(state) });
        Assert.AreSame(failure, Assert.ThrowsExactly<InvalidOperationException>(scene.Dispose));
        Assert.IsTrue(leaf.IsDisposed && box.IsDisposed && detached.IsDisposed && scene.Root.IsDisposed);
        survivor.Session.WithScene((state, _, _) => { foreach (ot_handle handle in handles) AssertStale(state, handle); return 0; });
        _ = SceneHarness.Present(survivor, 8, 3);
    }

    private static unsafe void AssertStale(NativeOwnerState state, ot_handle handle)
    {
        ot_scene_layout layout = ot_scene_layout.Init();
        Assert.AreEqual(OT_STALE_HANDLE, Native.ot_scene_get_layout(state.Pointer, &handle, OT_LAYOUT_YOGA, &layout));
    }

    // Fixture state is synchronous and owner-local; production wrappers own flush/read/error boundaries.
    [ThreadStatic] private static Func<LayoutSize>? measure;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe void Measure(ulong _context, uint _slot, uint _generation, float _width, uint _wm, float _height, uint _hm, float* result)
    {
        NativeOwnerState state = NativeOwnerState.Current!;
        using var callback = state.EnterCallback(NativeCallbackPhase.Measure);
        try { LayoutSize size = measure!(); result[0] = size.Width; result[1] = size.Height; }
        catch (Exception error) { state.CaptureCallbackException(error); }
    }

    [TestMethod]
    public unsafe void FrameAndMeasurePreflushEverySceneThenCallbacksOnlyReadAndRecover()
    {
        using ResourceContext owner = new();
        using RenderContext a = new(owner, 20, 10), b = new(owner, 20, 10);
        BoxRenderable leaf = new(a) { Layout = new() { AlignSelf = Align.FlexStart } };
        BoxRenderable observed = new(b) { Layout = new() { Width = 3, Height = 2 } };
        a.Root.Add(leaf); b.Root.Add(observed);
        int calls = 0;
        a.Session.WithScene((state, _, _) =>
        {
            ot_handle h = leaf.NodeHandle(state);
            state.Check(Native.ot_scene_set_measure(state.Pointer, &h, &Measure), "install native measurement fixture", h);
            measure = () =>
            {
                calls++;
                Assert.IsTrue(owner.CheckAccess());
                Assert.AreEqual(9f, observed.ReadNativeStyle(OT_STYLE_DIMENSION, OT_DIMENSION_WIDTH).value);
                _ = observed.GetLayout(LayoutObservation.Public);
                _ = observed.GetLayout(LayoutObservation.Yoga);
                _ = observed.GetLayout(LayoutObservation.Paint);
                Assert.ThrowsExactly<InvalidOperationException>(() => observed.TranslateX = 8);
                Assert.ThrowsExactly<InvalidOperationException>(() => observed.AttachmentChanged += (_, _) => { });
                Assert.ThrowsExactly<InvalidOperationException>(() => b.Root.Remove(observed));
                Assert.ThrowsExactly<InvalidOperationException>(observed.Dispose);
                Assert.ThrowsExactly<InvalidOperationException>(b.MeasureLayout);
                Assert.ThrowsExactly<InvalidOperationException>(b.RetryProperties);
                return new(7, 2);
            };
            return 0;
        });
        try
        {
            // b's writes came after a's pending styles and cannot be flushed inside the callback.
            observed.Layout = observed.Layout with { Width = 9 };
            a.MeasureLayout();
            Assert.IsTrue(calls > 0);
            Assert.AreEqual(7f, leaf.GetLayout(LayoutObservation.Yoga).Local.Width);
            Assert.AreEqual(new CellRect(0, 0, 7, 2), leaf.Bounds);
            Assert.AreEqual(0UL, a.Session.RendererState.PresentedFrames);

            InvalidOperationException failure = new("fixture measurement failed");
            a.Session.WithScene((state, _, _) =>
            {
                measure = () => { Assert.AreEqual(11f, observed.ReadNativeStyle(OT_STYLE_DIMENSION, OT_DIMENSION_WIDTH).value); throw failure; };
                ot_handle h = leaf.NodeHandle(state);
                state.Check(Native.ot_scene_mark_dirty(state.Pointer, &h), "invalidate native provider", h);
                return 0;
            });
            observed.Layout = observed.Layout with { Width = 11 };
            Assert.AreSame(failure, Assert.ThrowsExactly<InvalidOperationException>(() => a.Render()));
            Assert.AreEqual(0UL, a.Session.RendererState.PresentedFrames);
            Assert.AreEqual(new CellRect(0, 0, 7, 2), leaf.Bounds);
            a.Session.WithScene((state, _, _) =>
            {
                measure = () => new(8, 3);
                ot_handle h = leaf.NodeHandle(state);
                state.Check(Native.ot_scene_set_measure(state.Pointer, &h, &Measure), "replace native provider", h);
                return 0;
            });
            _ = SceneHarness.Present(a, 20, 10);
            Assert.AreEqual(new CellRect(0, 0, 8, 3), leaf.Bounds);
            a.Session.WithScene((state, _, _) =>
            {
                ot_handle h = leaf.NodeHandle(state);
                state.Check(Native.ot_scene_set_measure(state.Pointer, &h, null), "clear native provider", h);
                return 0;
            });
            leaf.Add(new BoxRenderable(a) { Layout = new() { Width = 4, Height = 1 } });
            _ = SceneHarness.Present(a, 20, 10);
            Assert.AreEqual(new CellRect(0, 0, 4, 1), leaf.Bounds);
        }
        finally { owner.Invoke(() => measure = null); }
    }
}
