using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Tests.Rendering;

[TestClass]
public sealed class LifecycleTests
{
    private static CellFrame Paint(RenderContext context, int width = 20, int height = 8)
    {
        using OptimizedBuffer buffer = new(width, height);
        buffer.Clear(Color.Black);
        context.Paint(buffer);
        return buffer.Capture();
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
    public void PhasesRunUpdateThenLayoutThenGeometryAndKeepPaintMutationFree()
    {
        using RenderContext context = new();
        Probe box = new(context) { Layout = new() { Width = 6, Height = 2 } };
        TextRenderable text = new(context) { Content = "hello", Layout = new() { Width = 5, Height = 1 } };
        List<string> order = [];
        box.Lifecycle += () => order.Add("update");
        box.GeometryChanged += (_, change) => order.Add($"geometry:{change.Previous.Width}->{change.Bounds.Width}");
        box.BeforeRender += (_, _) => order.Add("paint");
        context.Root.Add(box);
        box.Add(text);

        CellFrame frame = Paint(context);

        CollectionAssert.AreEqual(new[] { "update", "geometry:0->6", "paint" }, order);
        Assert.AreEqual(new CellRect(0, 0, 6, 2), box.Bounds);
        Assert.AreEqual(new CellRect(0, 0, 5, 1), text.Bounds);
        Assert.AreEqual("hello", frame.GetText(0, 0, 5));

        order.Clear();
        box.Layout = box.Layout with { Width = 8 };
        Paint(context);

        CollectionAssert.AreEqual(new[] { "update", "geometry:6->8", "paint" }, order);
        Assert.AreEqual(8, box.Bounds.Width);
        Assert.ThrowsExactly<InvalidOperationException>(() => PaintDuringMutation(context, box));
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

        TextRenderable text = new(context)
        {
            Content = "viewport",
            Layout = new() { Width = 6, Padding = new(1) }
        };
        bool painted = false;
        text.BeforeRender += (_, _) =>
        {
            painted = true;
            Assert.AreEqual(new CellRect(0, 1, 6, 4), text.Bounds);
        };
        context.Root.Add(text);
        CellFrame frame = Paint(context, 12, 5);

        Assert.IsTrue(painted);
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
    public void DisposingDuringGeometryStaysDirtyAndPaddingRefreshesTheViewport()
    {
        RenderContext context = new();
        Probe box = new(context) { Layout = new() { Width = 4, Height = 1 } };
        bool disposed = false;
        box.GeometryChanged += (_, _) =>
        {
            if (!disposed) { disposed = true; context.Dispose(); }
        };
        context.Root.Add(box);

        Assert.ThrowsExactly<ObjectDisposedException>(() => Paint(context));
        Assert.ThrowsExactly<ObjectDisposedException>(() => context.RequestRender());
        Assert.IsTrue(box.IsDisposed);

        using RenderContext padded = new();
        TextRenderable text = new(padded) { Content = "hello world", Layout = new() { Width = 11 } };
        padded.Root.Add(text);
        CellFrame frame = Paint(padded, 12, 3);
        Assert.AreEqual("hello world", frame.GetText(0, 0, 11));

        text.Layout = text.Layout with { Padding = new(1) };
        frame = Paint(padded, 12, 4);
        Assert.AreEqual("hello", frame.GetText(1, 1, 5));
        Assert.AreEqual("world", frame.GetText(1, 2, 5));
        Assert.AreEqual(" ", frame[0, 1].Text);
    }

    private static void PaintDuringMutation(RenderContext context, Renderable node)
    {
        node.BeforeRender += (_, _) => node.Layout = node.Layout with { Width = 1 };
        Paint(context);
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
}
