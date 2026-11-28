using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Tests.Rendering;

[TestClass]
public sealed class LifecycleTests
{
    private static CellFrame Paint(RenderContext context, int width = 20, int height = 8)
    {
        context.Session.ResizeRenderer(width, height);
        return context.Render().Presentation.GetAwaiter().GetResult()!;
    }

    [TestMethod]
    public void AttachmentVisibilityAndDisposalFollowTheTreeMutation()
    {
        using RenderContext context = new();
        Probe parent = new(context, "parent");
        Probe child = new(context, "child");
        Probe sibling = new(context, "sibling");
        parent.Add(child);

        context.Root.Add(parent);
        AssertTransition(parent, AttachmentReason.Inserted, attached: true, visible: true);
        AssertTransition(child, AttachmentReason.AncestorAttached, attached: true, visible: true);
        Assert.IsTrue(parent.IsEffectivelyVisible);
        Assert.IsTrue(child.IsEffectivelyVisible);

        context.Root.Add(sibling);
        sibling.Clear();
        parent.Add(sibling);
        AssertTransition(sibling, AttachmentReason.Reparented, attached: true, visible: true);
        Assert.IsEmpty(child.Log);

        sibling.Visible = false;
        AssertTransition(sibling, AttachmentReason.Hidden, attached: true, visible: false);
        Assert.IsFalse(sibling.IsEffectivelyVisible);
        context.Root.Add(sibling);
        AssertTransition(sibling, AttachmentReason.Reparented, attached: true, visible: false);
        parent.Add(sibling);
        AssertTransition(sibling, AttachmentReason.Reparented, attached: true, visible: false);
        sibling.Visible = true;
        AssertTransition(sibling, AttachmentReason.Shown, attached: true, visible: true);

        parent.Visible = false;
        AssertTransition(parent, AttachmentReason.Hidden, attached: true, visible: false);
        AssertTransition(child, AttachmentReason.Hidden, attached: true, visible: false);
        AssertTransition(sibling, AttachmentReason.Hidden, attached: true, visible: false);
        parent.Visible = true;
        AssertTransition(parent, AttachmentReason.Shown, attached: true, visible: true);
        AssertTransition(child, AttachmentReason.Shown, attached: true, visible: true);

        Assert.IsTrue(context.Root.Remove(parent));
        AssertTransition(parent, AttachmentReason.Removed, attached: false, visible: false);
        AssertTransition(child, AttachmentReason.AncestorDetached, attached: false, visible: false);
        Assert.IsFalse(parent.IsEffectivelyVisible);
        Assert.AreEqual(default, parent.Bounds);

        context.Root.Add(parent);
        parent.Clear();
        child.Clear();
        parent.Dispose();
        AssertTransition(parent, AttachmentReason.Disposed, attached: false, visible: false);
        Assert.IsTrue(parent.IsDisposed);
        Assert.IsTrue(child.IsDisposed);
        Assert.IsTrue(sibling.IsDisposed); // Hiding never detaches; disposal still owns the subtree.
    }

    [TestMethod]
    public void NativePreparationPublishesGeometryAndUpdatesOncePerAttempt()
    {
        using RenderContext context = new();
        Probe box = new(context) { Layout = new() { Width = 6, Height = 2 } };
        TextRenderable text = new(context) { Content = "hello", Layout = new() { Width = 5, Height = 1 } };
        List<string> order = [];
        box.Lifecycle += () => order.Add("update");
        box.GeometryChanged += (_, change) => order.Add($"geometry:{change.Previous.Width}->{change.Bounds.Width}");
        context.Root.Add(box);
        box.Add(text);

        CellFrame frame = Paint(context);

        CollectionAssert.AreEquivalent(new[] { "update", "geometry:0->6" }, order);
        Assert.AreEqual(new CellRect(0, 0, 6, 2), box.Bounds);
        Assert.AreEqual(new CellRect(0, 0, 5, 1), text.Bounds);
        Assert.AreEqual("hello", frame.GetText(0, 0, 5));

        order.Clear();
        box.Layout = box.Layout with { Width = 8 };
        Paint(context);

        CollectionAssert.AreEquivalent(new[] { "update", "geometry:6->8" }, order);
        Assert.AreEqual(8, box.Bounds.Width);
        // Recording and its mutation guard belong to #91, not the preparation protocol.
    }

    [TestMethod]
    public void GeometryFollowUpIsBoundedAndViewportAgreesBeforePaint()
    {
        using RenderContext context = new();
        Probe box = new(context) { Layout = new() { Width = 4, Height = 1 } };
        int requests = 0;
        box.GeometryChanged += (_, change) =>
        {
            if (change.Bounds.Width == 4) box.Layout = box.Layout with { Width = 9 };
            else if (++requests == 1) box.RequestRender(); // The follow-up request stays dirty for another frame.
        };
        context.Root.Add(box);

        Paint(context);

        Assert.AreEqual(new CellRect(0, 0, 9, 1), box.Bounds);
        Assert.AreEqual(1, requests);
        Assert.IsTrue(context.IsDirty);

        requests = 0;
        Paint(context);
        Assert.IsFalse(context.IsDirty);
        Assert.AreEqual(0, requests);

        BoxRenderable inset = new(context) { Layout = new() { Width = 6, Padding = new(1) } };
        TextRenderable text = new(context) { Content = "viewport" };
        inset.Add(text);
        context.Root.Add(inset);
        CellFrame frame = Paint(context, 12, 5);

        Assert.AreEqual(new CellRect(1, 2, 4, 2), text.Bounds);
        Assert.AreEqual("view", frame.GetText(1, 2, 4));
    }

    [TestMethod]
    public void RegistrationsCleanUpOnceAcrossHideDetachAndDispose()
    {
        using RenderContext context = new();
        Probe box = new(context);
        Probe child = new(context);
        int cleanups = 0;
        box.Add(child);
        box.Track(() => cleanups++);
        context.Root.Add(box);

        box.Visible = false;
        box.Visible = false;
        Assert.AreEqual(1, cleanups);
        box.Visible = true; // Showing restores eligibility without running cleanup again.
        Assert.AreEqual(1, cleanups);
        Assert.IsTrue(context.Root.Remove(box));
        Assert.AreEqual(2, cleanups);
        context.Root.Add(box);
        box.Dispose();
        Assert.AreEqual(3, cleanups);
        box.Dispose();
        Assert.AreEqual(3, cleanups);
        Assert.IsTrue(child.IsDisposed);
    }

    [TestMethod]
    public void HiddenAncestorsAndReattachmentKeepVisibilityAndCleanupHonest()
    {
        using RenderContext context = new();
        Probe parent = new(context);
        Probe child = new(context);
        parent.Add(child);
        context.Root.Add(parent);
        parent.Clear();
        child.Clear();

        parent.Visible = false;
        Assert.IsFalse(child.Log.Single().IsEffectivelyVisible);
        child.Visible = true; // Already visible beneath a hidden parent: no transition.
        Assert.AreEqual(1, child.Log.Count);
        child.Visible = false;
        child.Visible = true;
        Assert.IsFalse(child.Log[^1].IsEffectivelyVisible);
        Assert.IsFalse(child.IsEffectivelyVisible);

        parent.Visible = true;
        int cleanups = 0;
        parent.Track(() => cleanups++);
        parent.AttachmentChanged += (_, change) =>
        {
            if (change.Reason == AttachmentReason.Removed) context.Root.Add(parent);
        };
        Assert.IsTrue(context.Root.Remove(parent));
        Assert.IsTrue(parent.IsEffectivelyVisible);
        parent.Visible = false;
        Assert.AreEqual(2, cleanups); // The reattached registration was armed again.

        int first = 0, second = 0;
        Probe paired = new(context);
        IDisposable? secondRegistration = null;
        context.Root.Add(paired);
        _ = paired.Track(() => { first++; secondRegistration!.Dispose(); });
        secondRegistration = paired.Track(() => second++);
        paired.Visible = false;
        Assert.AreEqual(1, first);
        Assert.AreEqual(1, second);

        Probe restored = new(context);
        int restoredCleanups = 0;
        context.Root.Add(restored);
        restored.Track(() => restoredCleanups++);
        restored.AttachmentChanged += (_, change) =>
        {
            if (change.Reason == AttachmentReason.Hidden) restored.Visible = true;
        };
        restored.Visible = false; // The handler shows it again, so cleanup runs and is then re-armed.
        Assert.AreEqual(1, restoredCleanups);
        Assert.IsTrue(restored.IsEffectivelyVisible);
        restored.Visible = false;
        Assert.AreEqual(2, restoredCleanups);

        Probe hiddenParent = new(context) { Visible = false };
        Probe moved = new(context);
        context.Root.Add(hiddenParent);
        context.Root.Add(moved);
        int movedCleanups = 0;
        moved.Track(() => movedCleanups++);
        moved.AttachmentChanged += (_, change) =>
        {
            if (change.Reason == AttachmentReason.Removed) hiddenParent.Add(moved);
        };
        Assert.IsTrue(context.Root.Remove(moved));
        Assert.IsFalse(moved.IsEffectivelyVisible);
        Assert.AreEqual(1, movedCleanups);
        hiddenParent.Visible = true;
        moved.Visible = false;
        Assert.AreEqual(2, movedCleanups);

        Probe carried = new(context);
        Probe descendant = new(context);
        moved.Visible = true;
        hiddenParent.Visible = false;
        context.Root.Add(carried);
        carried.Add(descendant);
        int carriedCleanups = 0;
        carried.Track(() => carriedCleanups++);
        descendant.AttachmentChanged += (_, change) =>
        {
            if (change.Reason == AttachmentReason.AncestorDetached) hiddenParent.Add(carried);
        };
        Assert.IsTrue(context.Root.Remove(carried));
        Assert.IsFalse(carried.IsEffectivelyVisible);
        Assert.AreEqual(1, carriedCleanups);
        hiddenParent.Visible = true;
        carried.Visible = false;
        Assert.AreEqual(2, carriedCleanups);
    }

    [TestMethod]
    public void OwnerJoinDuringGeometryRejectsAndNativeBoxPaddingRefreshesTheViewport()
    {
        using RenderContext context = new();
        Probe box = new(context) { Layout = new() { Width = 4, Height = 1 } };
        EventHandler<GeometryChangedEventArgs> illegal = (_, _) => context.Dispose();
        box.GeometryChanged += illegal;
        context.Root.Add(box);

        Assert.ThrowsExactly<InvalidOperationException>(() => Paint(context));
        Assert.IsTrue(context.IsDirty);
        Assert.IsFalse(box.IsDisposed);
        box.GeometryChanged -= illegal;
        Paint(context); // The abandoned attempt was cancelled.

        using RenderContext padded = new();
        TextRenderable text = new(padded) { Content = "hello world", Layout = new() { Width = 11 } };
        padded.Root.Add(text);
        CellFrame frame = Paint(padded, 12, 3);
        Assert.AreEqual("hello world", frame.GetText(0, 0, 11));

        BoxRenderable inset = new(padded) { Layout = new() { Width = 12, Padding = new(1) } };
        text.Layout = text.Layout with { Width = 10 };
        padded.Root.Add(inset);
        inset.Add(text);
        frame = Paint(padded, 12, 4);
        Assert.AreEqual("hello", frame.GetText(1, 1, 5));
        Assert.AreEqual("world", frame.GetText(1, 2, 5));
        Assert.AreEqual(" ", frame[0, 1].Text);
    }

    [TestMethod]
    public void NativeLayoutLoopFailsWithLimitAndRecoversWithoutReplacingTheTree()
    {
        using RenderContext context = new(20, 8);
        Probe node = new(context) { Layout = new() { Width = 4, Height = 1 } };
        int rounds = 0;
        EventHandler<GeometryChangedEventArgs> loop = (_, change) =>
        {
            rounds++;
            node.Layout = node.Layout with { Width = change.Bounds.Width == 4 ? 5 : 4 };
        };
        node.GeometryChanged += loop;
        context.Root.Add(node);
        var error = Assert.ThrowsExactly<NativeException>(() => context.Render());
        Assert.AreEqual(NativeConstants.OT_LAYOUT_LIMIT, error.Error.Status);
        Assert.AreEqual(8, rounds);
        Assert.AreEqual(0UL, context.Session.RendererState.PresentedFrames);
        Assert.IsTrue(context.IsDirty);
        node.GeometryChanged -= loop;
        Paint(context);
        Assert.IsFalse(context.IsDirty);
        Assert.AreSame(node, context.Root.Children.Single());
    }

    [TestMethod]
    public unsafe void FeedbackStepPreflushesSiblingBeforeRepeatedNativeMeasurement()
    {
        using ResourceContext owner = new();
        using RenderContext scene = new(owner, 20, 6), sibling = new(owner, 20, 6);
        Probe leaf = new(scene) { Layout = new() { AlignSelf = Align.FlexStart, MaxWidth = 10 } };
        Renderable observed = new(sibling) { Layout = new() { Width = 3 } };
        scene.Root.Add(leaf);
        sibling.Root.Add(observed);
        bool updated = false;
        List<float> styles = [];
        leaf.Lifecycle += () =>
        {
            updated = true;
            observed.Layout = observed.Layout with { Width = 9 };
            leaf.Layout = leaf.Layout with { MaxWidth = 5 };
        };
        scene.Session.WithScene((state, _, _) =>
        {
            provider = () =>
            {
                styles.Add(observed.ReadNativeStyle(NativeConstants.OT_STYLE_DIMENSION, NativeConstants.OT_DIMENSION_WIDTH).value);
                Assert.ThrowsExactly<InvalidOperationException>(sibling.RetryProperties);
                return updated ? 5 : 7;
            };
            ot_handle handle = leaf.NodeHandle(state);
            state.Check(Native.ot_scene_set_measure(state.Pointer, &handle, &Measure), "install native fixture", handle);
            return 0;
        });
        try
        {
            Paint(scene);
            Assert.AreEqual(3f, styles.First());
            Assert.AreEqual(9f, styles.Last());
            Assert.AreEqual(5, leaf.Bounds.Width);
        }
        finally { owner.Invoke(() => provider = null); }
    }

    [ThreadStatic] private static Func<float>? provider;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe void Measure(ulong _context, uint _slot, uint _generation, float _width, uint _wm, float _height, uint _hm, float* result)
    {
        NativeOwnerState owner = NativeOwnerState.Current!;
        using var phase = owner.EnterCallback(NativeCallbackPhase.Measure);
        try { result[0] = provider!(); result[1] = 1; }
        catch (Exception failure) { owner.CaptureCallbackException(failure); }
    }

    private static void AssertTransition(Probe probe, AttachmentReason reason, bool attached, bool visible)
    {
        AttachmentChangedEventArgs change = probe.Log.Single();
        Assert.AreEqual(reason, change.Reason);
        Assert.AreEqual(attached, change.IsAttached);
        Assert.AreEqual(visible, change.IsEffectivelyVisible);
        Assert.AreSame(probe, change.Node);
        probe.Clear();
    }

    private sealed class Probe : Renderable
    {
        public List<AttachmentChangedEventArgs> Log { get; } = [];
        public event Action? Lifecycle;

        public Probe(RenderContext context, string? id = null) : base(context, id)
        {
            AttachmentChanged += (_, change) => Log.Add(change);
            RegisterLifecycle();
        }

        public IDisposable Track(Action cleanup) => RegisterCleanup(cleanup);
        public void Clear() => Log.Clear();
        protected override void OnLifecyclePass() => Lifecycle?.Invoke();
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void GeometryBatchDoesNotPublishSupersededPlacement(bool reparent)
    {
        using RenderContext scene = new(20, 8);
        Renderable first = new(scene) { Layout = new() { Width = 4, Height = 1 } };
        Renderable sibling = new(scene) { Layout = new() { Width = 5, Height = 1 } };
        Renderable destination = new(scene) { Layout = new() { Position = PositionType.Absolute, Inset = new() { Left = 10, Top = 0 }, Width = 8, Height = 4 } };
        scene.Root.Add(first);
        scene.Root.Add(sibling);
        scene.Root.Add(destination);
        Renderable? moved = null;
        List<CellRect> afterChange = [];
        first.GeometryChanged += (_, change) => OnGeometry(first, sibling, change.Bounds);
        sibling.GeometryChanged += (_, change) => OnGeometry(sibling, first, change.Bounds);
        Paint(scene);
        Assert.IsNotNull(moved);
        CellRect expected = new(10, 0, ReferenceEquals(moved, first) ? 4 : 5, 1);
        CollectionAssert.AreEqual(reparent ? new[] { expected } : [], afterChange);
        Assert.AreEqual(reparent ? expected : default, moved!.Bounds);

        void OnGeometry(Renderable observed, Renderable peer, CellRect bounds)
        {
            if (moved is not null)
            {
                if (ReferenceEquals(moved, observed)) afterChange.Add(bounds);
                return;
            }
            // Whichever peer is notified first moves the other one mid-batch.
            moved = peer;
            if (reparent) destination.Add(peer);
            else scene.Root.Remove(peer);
        }
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void GeometryDelegatesStopAfterPlacementChanges(bool resizeRequest, bool reparent)
    {
        using RenderContext scene = new(20, 8);
        Renderable node = new(scene) { Layout = new() { Width = 4, Height = 1 } };
        Renderable destination = new(scene) { Layout = new() { Position = PositionType.Absolute, Inset = new() { Left = 10, Top = 0 }, Width = 8, Height = 4 } };
        scene.Root.Add(node);
        scene.Root.Add(destination);
        List<CellRect> received = [];
        bool moved = false;
        node.GeometryChanged += (_, change) =>
        {
            if (moved) return;
            Assert.AreEqual(new CellRect(0, 0, 4, 1), change.Bounds);
            moved = true;
            if (reparent) destination.Add(node);
            else Assert.IsTrue(scene.Root.Remove(node));
        };
        node.GeometryChanged += (_, change) => received.Add(change.Bounds);
        // Subscribing enables both native requests. Leave only the phase under test
        // so layout delivery cannot mask stale notifications from RESIZE, or vice versa.
        scene.ResourceContext.Invoke(() =>
        {
            if (resizeRequest) scene.Root.SetHook(NativeConstants.OT_SCENE_HOOK_LAYOUT_CHANGED, false);
            else node.SetHook(NativeConstants.OT_SCENE_HOOK_RESIZE, false);
        });

        Paint(scene);

        CellRect expected = reparent ? new(10, 0, 4, 1) : default;
        Assert.IsTrue(moved);
        CollectionAssert.AreEqual(new[] { expected }, received);
        Assert.AreEqual(expected, node.Bounds);
        Assert.AreEqual(1UL, scene.Session.RendererState.PresentedFrames);
        Assert.IsFalse(scene.IsDirty, "The edit belonged to native preparation; it should not require another frame.");
    }

    [TestMethod]
    public void CaptureReleasedAtDoneDirtiesPaintForHitRepair()
    {
        using RenderContext scene = new(20, 8);
        Renderable capture = new(scene) { Layout = new() { Width = 4, Height = 1 } };
        Renderable translated = new(scene) { Layout = new() { Width = 5, Height = 1 } };
        scene.Root.Add(capture);
        scene.Root.Add(translated);
        bool release = false;
        translated.GeometryChanged += (_, _) => { if (release) scene.SetCaptured(null); };
        Paint(scene);
        scene.ResourceContext.Invoke(() => scene.SetCaptured(capture));
        Paint(scene);
        Assert.AreNotSame(capture, scene.HitTest(new(0, 0)));
        release = true;
        translated.TranslateX = 5; // No Yoga solve or size change; first observation is at DONE.
        Paint(scene);
        Assert.IsNull(scene.Captured);
        Assert.IsTrue(scene.IsDirty);
        Assert.AreNotSame(capture, scene.HitTest(new(0, 0)));
        Paint(scene);
        Assert.AreSame(capture, scene.HitTest(new(0, 0)));
        Assert.IsFalse(scene.IsDirty);
    }

    [TestMethod]
    public void WholeFrameRecordInstalledInPreparationPlaysAndIsBounded()
    {
        using RenderContext scene = new(20, 8);
        Probe node = new(scene) { Layout = new() { Width = 4, Height = 1 } };
        scene.Root.Add(node);
        Action<Renderable, RecordingSurface> draw = (_, surface) => surface.DrawText("R", 0, 0, Color.White);
        void Install() { node.Lifecycle -= Install; node.BeforeRender += draw; }
        node.Lifecycle += Install;
        var error = Assert.ThrowsExactly<NativeException>(() => scene.ResourceContext.Invoke(() =>
            scene.RenderAttempt(null, false, false, static () => false, 8, 1)));
        Assert.AreEqual(NativeConstants.OT_FRAME_REQUEST_LIMIT, error.Error.Status);
        Assert.AreEqual(0UL, scene.Session.RendererState.PresentedFrames);
        Assert.IsTrue(scene.IsDirty);
        Assert.AreEqual("R", scene.Render().Presentation.GetAwaiter().GetResult()![0, 0].Text);
        Assert.AreEqual(1UL, scene.Session.RendererState.PresentedFrames);
    }

    [TestMethod]
    public unsafe void FeedbackPreflushFailureKeepsAcceptedPrefixAndCancelsOutstandingTicket()
    {
        using ResourceContext owner = new();
        using RenderContext scene = new(owner, 20, 8), sibling = new(owner, 20, 8);
        Probe node = new(scene);
        BoxRenderable box = new(sibling) { Layout = new() { Width = 4, Height = 1 } };
        scene.Root.Add(node);
        sibling.Root.Add(box);
        Paint(scene);
        Paint(sibling);
        void RejectInReply()
        {
            node.Lifecycle -= RejectInReply;
            box.TranslateX = 2;
            box.BackgroundColor = new(0xffff, 0xffff, 0xffff, 0xffff);
            box.BackgroundColor = Color.White;
            box.TranslateX = 5;
        }
        node.Lifecycle += RejectInReply;
        var error = Assert.ThrowsExactly<ScenePropertyException>(() => scene.Render());
        Assert.AreEqual(1, error.AcceptedCount);
        Assert.IsTrue(error.Discarded);
        Assert.AreEqual(2d, NativePaintX());
        Assert.AreEqual(1UL, scene.Session.RendererState.PresentedFrames);
        Paint(scene);
        Assert.AreEqual(5d, NativePaintX());
        Assert.AreEqual(2UL, scene.Session.RendererState.PresentedFrames);

        double NativePaintX() => sibling.Session.WithScene((state, _, _) =>
        {
            ot_handle handle = box.NodeHandle(state);
            ot_scene_layout value = ot_scene_layout.Init();
            state.Check(Native.ot_scene_get_layout(state.Pointer, &handle, NativeConstants.OT_LAYOUT_PAINT, &value), "observe accepted prefix", handle);
            return value.screen_x;
        });
    }
}
