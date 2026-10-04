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

        public void Track(Action cleanup) => RegisterCleanup(cleanup);
        public void Clear() => Log.Clear();
        protected override void OnLifecyclePass() => Lifecycle?.Invoke();
    }
}
