using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;
using Bbt.OpenTui.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Tests.Interop;

[TestClass]
public sealed class SceneLayoutMutationTests
{
    private static readonly Color Red = Color.Rgb(255, 0, 0), Blue = Color.Rgb(0, 0, 255);
    private static readonly Color Malformed = new(0xffff, 0xffff, 0xffff, 0xffff);

    private static void RejectInlineBoundary(BoxRenderable box, Action edit)
    {
        // Success is intentionally not inspected through a managed-only snapshot.
        box.BackgroundColor = Color.Transparent;
        box.BackgroundColor = Malformed;
        ScenePropertyException error = Assert.ThrowsExactly<ScenePropertyException>(edit);
        Assert.AreEqual(box.NativeNumber, error.NodeNumber);
        Assert.AreEqual(nameof(BoxRenderable.BackgroundColor), error.Property);
        Assert.AreEqual(OT_INVALID_ARGUMENT, error.Error.Status);
        Assert.IsTrue(error.Discarded);
    }

    [TestMethod]
    public void InlineTextAndStylePublishOnlyAfterNativeAccepts()
    {
        using RenderContext scene = new(10, 3);
        BoxRenderable box = new(scene);
        TextRenderable text = new(scene);
        TextNode child = text.Add("old");
        scene.Root.Add(text); scene.Root.Add(box);
        Assert.AreEqual("old", SceneHarness.Present(scene, 10, 3).GetText(0, 0, 3));
        Assert.AreEqual("old", text.Content); // Populate the managed cache too.
        RejectInlineBoundary(box, () => child.Text = "new");
        Assert.AreEqual("old", child.Text);
        Assert.AreEqual("old", text.Content);
        Assert.AreEqual("old", SceneHarness.Present(scene, 10, 3).GetText(0, 0, 3));
        child.Text = "new";
        Assert.AreEqual("new", text.Content);
        Assert.AreEqual("new", SceneHarness.Present(scene, 10, 3).GetText(0, 0, 3));

        TextStyle red = new(Red, Attributes: TextAttributes.Bold);
        RejectInlineBoundary(box, () => child.Style = red);
        Assert.AreEqual(default, child.Style);
        child.Style = red;
        CellFrame accepted = SceneHarness.Present(scene, 10, 3);
        Assert.AreEqual(Red, accepted[0, 0].Foreground);
        Assert.AreEqual(TextAttributes.Bold, accepted[0, 0].Attributes);
        NativeException rejected = Assert.ThrowsExactly<NativeException>(() => child.Style = red with { Attributes = (TextAttributes)256 });
        Assert.AreEqual("ot_scene_set_styled_text", rejected.Error.Operation);
        Assert.AreEqual(OT_INVALID_ARGUMENT, rejected.Error.Status);
        Assert.AreEqual(red, child.Style);
        Assert.AreEqual(TextAttributes.Bold, SceneHarness.Present(scene, 10, 3)[0, 0].Attributes);
    }

    [TestMethod]
    public void InlineStructuralRetriesRetainParentsOrderAndNativeCells()
    {
        using RenderContext scene = new(10, 3);
        TextRenderable flow = new(scene);
        BoxRenderable box = new(scene);
        TextNode root = flow.TextNode, a = flow.Add("a"), b = flow.Add("b"), c = new(scene, "c");
        scene.Root.Add(flow); scene.Root.Add(box);
        Assert.AreEqual("ab", SceneHarness.Present(scene, 10, 3).GetText(0, 0, 2));

        RejectInlineBoundary(box, () => flow.InsertBefore(c, b));
        Assert.IsNull(c.Parent);
        CollectionAssert.AreEqual(new[] { a, b }, root.Children.ToArray());
        Assert.AreEqual("ab ", SceneHarness.Present(scene, 10, 3).GetText(0, 0, 3));
        flow.InsertBefore(c, b);
        Assert.AreEqual("acb", SceneHarness.Present(scene, 10, 3).GetText(0, 0, 3));

        RejectInlineBoundary(box, () => flow.InsertBefore(b, a));
        CollectionAssert.AreEqual(new[] { a, c, b }, root.Children.ToArray());
        flow.InsertBefore(b, a);
        Assert.AreEqual("bac", SceneHarness.Present(scene, 10, 3).GetText(0, 0, 3));

        RejectInlineBoundary(box, () => flow.Remove(a));
        Assert.AreSame(root, a.Parent);
        Assert.IsTrue(flow.Remove(a));
        Assert.IsNull(a.Parent);
        Assert.AreEqual("bc ", SceneHarness.Present(scene, 10, 3).GetText(0, 0, 3));

        RejectInlineBoundary(box, root.Clear);
        Assert.AreSame(root, b.Parent);
        Assert.AreSame(root, c.Parent);
        Assert.AreEqual("bc ", SceneHarness.Present(scene, 10, 3).GetText(0, 0, 3));
        RejectInlineBoundary(box, c.Dispose);
        Assert.IsFalse(c.IsDisposed);
        Assert.AreSame(root, c.Parent);
        root.Clear();
        Assert.IsNull(c.Parent);
        Assert.IsFalse(c.IsDisposed);
        Assert.AreEqual("   ", SceneHarness.Present(scene, 10, 3).GetText(0, 0, 3));
    }

    [TestMethod]
    public void InlineCrossFlowDestinationRejectionDoesNotRemoveSource()
    {
        using RenderContext scene = new(12, 4);
        TextRenderable source = new(scene) { Layout = new() { Height = 1 } };
        TextRenderable destination = new(scene) { Layout = new() { Height = 1 } };
        BoxRenderable box = new(scene);
        TextNode child = source.Add("move");
        destination.Add("to:");
        // Empty branch has no native style chunk yet. Inheriting this packed color on the
        // moved text causes a real checked styled-upload rejection in the destination only.
        TextNode target = destination.Add("", new(Malformed));
        scene.Root.Add(source); scene.Root.Add(destination); scene.Root.Add(box);
        _ = SceneHarness.Present(scene, 12, 4);
        RejectInlineBoundary(box, () => target.Add(child));
        Assert.AreSame(source.TextNode, child.Parent);
        NativeException error = Assert.ThrowsExactly<NativeException>(() => target.Add(child));
        Assert.AreEqual(OT_INVALID_ARGUMENT, error.Error.Status);
        Assert.AreEqual("ot_scene_set_styled_text", error.Error.Operation);
        Assert.AreSame(source.TextNode, child.Parent);
        Assert.AreEqual(0, target.Children.Count);
        CellFrame unchanged = SceneHarness.Present(scene, 12, 4);
        Assert.AreEqual("move", unchanged.GetText(0, 0, 4));
        Assert.AreEqual("to: ", unchanged.GetText(0, 1, 4));
        target.Style = new(Blue);
        target.Add(child);
        Assert.AreSame(target, child.Parent);
        Assert.AreEqual(0, source.TextNode.Children.Count);
        CellFrame moved = SceneHarness.Present(scene, 12, 4);
        Assert.AreEqual("    ", moved.GetText(0, 0, 4));
        Assert.AreEqual("to:move", moved.GetText(0, 1, 7));
        Assert.AreEqual(Blue, moved[3, 1].Foreground);
    }

    [TestMethod]
    public void NativeFailedSceneDoesNotBlockHealthySiblingFrameOrMeasure()
    {
        using ResourceContext owner = new();
        using RenderContext failed = new(owner, 10, 3), healthy = new(owner, 10, 3);
        BoxRenderable quarantined = new(failed) { Layout = new() { Width = 2, Height = 1 } };
        BoxRenderable shown = new(healthy) { Layout = new() { Width = 2, Height = 1 }, BackgroundColor = Red };
        failed.Root.Add(quarantined); healthy.Root.Add(shown);
        _ = SceneHarness.Present(failed, 10, 3);
        _ = SceneHarness.Present(healthy, 10, 3);

        try
        {
            // Deliver and acknowledge real output until the facade's default 8 MiB retained
            // memory limit fails transport. Each write is within one bounded drain turn.
            owner.Invoke(() =>
            {
                byte[] bytes = new byte[new SessionOptions().ChunkSize];
                for (int i = 0; i < 2050 && failed.Session.State == SessionState.Open; i++)
                {
                    failed.Session.Write(bytes);
                    try { failed.Session.Pump(); }
                    catch (AggregateException error) when (error.InnerExceptions.Any(e => e is IOException)
                        && error.InnerExceptions.Any(e => e is NativeException n && n.Error.Status == OT_OUTPUT_FAILED)) { break; }
                }
            });
            Assert.AreEqual(SessionState.Failed, failed.Session.State);
            quarantined.TranslateX = 3;
            shown.TranslateX = 1;
            Assert.AreEqual(Red, SceneHarness.Present(healthy, 10, 3)[1, 0].Background);
            shown.Layout = shown.Layout with { Width = 4 };
            healthy.MeasureLayout();
            Assert.AreEqual(4f, shown.GetLayout(LayoutObservation.Yoga).Local.Width);
            Assert.AreEqual(2UL, healthy.Session.RendererState.PresentedFrames);
            // The preflush skipped, not discarded, A's outstanding record. Direct access to
            // that failed Session still reports the real attributed native error.
            ScenePropertyException error = Assert.ThrowsExactly<ScenePropertyException>(failed.RetryProperties);
            Assert.AreEqual(nameof(Renderable.TranslateX), error.Property);
            Assert.AreEqual(quarantined.NativeNumber, error.NodeNumber);
            Assert.AreEqual(OT_OUTPUT_FAILED, error.Error.Status);
            Assert.IsFalse(error.Discarded);
            shown.BackgroundColor = Blue;
            Assert.AreEqual(Blue, SceneHarness.Present(healthy, 10, 3)[1, 0].Background);
        }
        finally { failed.Session.CancelTransport(); }
    }

    private sealed class CleanupNode(RenderContext scene) : Renderable(scene)
    {
        internal int ResourceDisposals { get; private set; }
        internal IDisposable Cleanup(Action release) => RegisterCleanup(release);
        internal void RegisterUpdate() => RegisterLifecycle();
        internal void UnregisterUpdate() => UnregisterLifecycle();
        internal void Suspend() => SuspendRegistrations();
        internal void Restore() => RestoreRegistrations();
        protected override void DisposeResources() { ResourceDisposals++; UnregisterLifecycle(); }
    }

    [TestMethod]
    public unsafe void NativeMeasureRejectsProtectedRegistrationChangesAndActiveLeaseRelease()
    {
        using RenderContext scene = new(10, 4);
        CleanupNode node = new(scene);
        BoxRenderable leaf = new(scene) { Layout = new() { AlignSelf = Align.FlexStart } };
        scene.Root.Add(leaf); scene.Root.Add(node);
        int cleanup = 0, calls = 0;
        node.RegisterUpdate(); // Direct, off-owner setup.
        IDisposable registration = node.Cleanup(() => { Assert.IsTrue(scene.ResourceContext.CheckAccess()); cleanup++; });
        IDisposable live = node.RequestLive();
        scene.Session.WithScene((state, _, _) =>
        {
            ot_handle h = leaf.NodeHandle(state);
            state.Check(Native.ot_scene_set_measure(state.Pointer, &h, &Measure), "install real reentry provider", h);
            measure = () =>
            {
                calls++;
                Assert.ThrowsExactly<InvalidOperationException>(node.Suspend);
                Assert.ThrowsExactly<InvalidOperationException>(node.Restore);
                Assert.ThrowsExactly<InvalidOperationException>(node.UnregisterUpdate);
                Assert.ThrowsExactly<InvalidOperationException>(node.RegisterUpdate);
                Assert.ThrowsExactly<InvalidOperationException>(() => node.Cleanup(() => cleanup++));
                Assert.ThrowsExactly<InvalidOperationException>(registration.Dispose);
                Assert.ThrowsExactly<InvalidOperationException>(live.Dispose);
                Assert.ThrowsExactly<InvalidOperationException>(scene.Dispose);
                Assert.AreEqual(0, cleanup);
                return new(3, 2);
            };
            return 0;
        });
        try { scene.MeasureLayout(); }
        finally { scene.ResourceContext.Invoke(() => measure = null); }
        Assert.IsTrue(calls > 0);
        Assert.AreEqual(0, cleanup);
        Assert.AreEqual(new CellRect(0, 0, 3, 2), leaf.Bounds);
        node.Suspend();
        Assert.AreEqual(1, cleanup);
        node.Restore();
        scene.Dispose();
        Assert.AreEqual(2, cleanup);
        Assert.AreEqual(1, node.ResourceDisposals);
        live.Dispose(); registration.Dispose(); // Both have been automatically released.
        Assert.AreEqual(2, cleanup);
    }

    [TestMethod]
    public void TeardownSweepsNodeDetachedByAnotherNodesDisposalObserver()
    {
        using ResourceContext owner = new();
        using RenderContext scene = new(owner, 10, 4), sibling = new(owner, 10, 4);
        BoxRenderable first = new(scene), detachedParent = new(scene);
        CleanupNode escaped = new(scene);
        scene.Root.Add(first);
        detachedParent.Add(escaped);
        int cleanups = 0;
        IDisposable? cleanup = null;
        owner.Invoke(() => cleanup = escaped.Cleanup(() => cleanups++));
        InvalidOperationException failure = new("dispose observer detached another node");
        first.AttachmentChanged += (_, change) =>
        {
            if (change.Reason != AttachmentReason.Disposed) return;
            Assert.IsTrue(detachedParent.Remove(escaped));
            throw failure;
        };
        ot_handle handle = scene.Session.WithScene((state, _, _) => escaped.NodeHandle(state));
        _ = SceneHarness.Present(scene, 10, 4);
        Assert.AreSame(failure, Assert.ThrowsExactly<InvalidOperationException>(scene.Dispose));
        Assert.IsTrue(escaped.IsDisposed);
        Assert.AreEqual(1, escaped.ResourceDisposals);
        Assert.AreEqual(1, cleanups);
        cleanup!.Dispose();
        Assert.AreEqual(1, cleanups);
        sibling.Session.WithScene((state, _, _) => { AssertStale(state, handle); return 0; });
        _ = SceneHarness.Present(sibling, 10, 4);
    }

    [TestMethod]
    public void FocusReentryClearsCurrentAncestorsAndWithholdsSupersededHostGain()
    {
        using RenderContext scene = new(10, 4);
        BoxRenderable a = new(scene), b = new(scene);
        TextRenderable moved = new(scene) { Focusable = true, Content = "move" };
        TextRenderable destroyed = new(scene) { Focusable = true, Content = "gone" };
        scene.Root.Add(a); scene.Root.Add(b); a.Add(moved); a.Add(destroyed);
        List<FocusChangedEventArgs> host = [];
        scene.WidgetFocusChanged += (_, change) => host.Add(change);
        moved.GotFocus += (_, _) => { Assert.IsTrue(a.Remove(moved)); b.Add(moved); };
        destroyed.GotFocus += (_, _) => destroyed.Dispose();
        _ = SceneHarness.Present(scene, 10, 4);
        moved.Focus();
        Assert.IsNull(scene.Focused);
        Assert.IsFalse(moved.Focused);
        Assert.IsFalse(a.HasFocusedDescendant);
        Assert.IsFalse(b.HasFocusedDescendant);
        Assert.IsFalse(scene.Root.HasFocusedDescendant);
        Assert.AreEqual(1, host.Count);
        Assert.AreEqual(FocusChangeReason.Detached, host[0].Reason);
        Assert.IsNull(host[0].Current);

        destroyed.Focus();
        Assert.IsNull(scene.Focused);
        Assert.IsTrue(destroyed.IsDisposed);
        Assert.AreEqual(2, host.Count);
        Assert.AreEqual(FocusChangeReason.Disposed, host[1].Reason);
        Assert.IsNull(host[1].Current);
        Assert.IsFalse(scene.Root.HasFocusedDescendant);
        CellFrame frame = SceneHarness.Present(scene, 10, 4);
        Assert.AreEqual("move", frame.GetText(0, 0, 4));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void GainIsRevalidatedBetweenNodeAndHostSubscribers(bool host)
    {
        using RenderContext scene = new(10, 4);
        TextRenderable target = new(scene) { Focusable = true, Content = "gone" };
        scene.Root.Add(target);
        List<string> trace = [];
        if (host)
        {
            scene.WidgetFocusChanged += (_, change) =>
            {
                if (ReferenceEquals(change.Current, target)) { trace.Add("first gain"); target.Dispose(); }
            };
            scene.WidgetFocusChanged += (_, change) => { if (change.Current is not null) trace.Add("second gain"); };
        }
        else
        {
            target.GotFocus += (_, _) => { trace.Add("first gain"); target.Dispose(); };
            target.GotFocus += (_, _) => trace.Add("second gain");
            scene.WidgetFocusChanged += (_, change) => { if (change.Current is not null) trace.Add("host gain"); };
        }
        scene.WidgetFocusChanged += (_, change) => { if (change.Current is null) trace.Add($"loss {change.Reason}"); };
        Assert.AreEqual("gone", SceneHarness.Present(scene, 10, 4).GetText(0, 0, 4));
        target.Focus();
        CollectionAssert.AreEqual(new[] { "first gain", "loss Disposed" }, trace);
        Assert.IsNull(scene.Focused);
        Assert.IsTrue(target.IsDisposed);
        Assert.AreEqual("    ", SceneHarness.Present(scene, 10, 4).GetText(0, 0, 4));
    }

    [TestMethod]
    public void GainContinuesForQueuedTransferButNotQueuedLossAfterReattachment()
    {
        using RenderContext scene = new(10, 4);
        TextRenderable a = new(scene, "a") { Focusable = true, Content = "a", Layout = new() { Height = 1 } };
        BoxRenderable branch = new(scene);
        TextRenderable b = new(scene, "b") { Focusable = true, Content = "b" };
        scene.Root.Add(a); scene.Root.Add(branch); branch.Add(b);
        Assert.AreEqual("b", SceneHarness.Present(scene, 10, 4)[0, 1].Text);
        List<string> trace = [];
        a.GotFocus += (_, _) => { trace.Add("first a"); b.Focus(); };
        a.GotFocus += (_, _) => trace.Add("second a");
        scene.WidgetFocusChanged += (_, change) =>
        {
            trace.Add($"host first {change.Current?.Id ?? change.Reason.ToString()}");
            if (!ReferenceEquals(change.Current, b)) return;
            Assert.IsTrue(branch.Remove(b));
            branch.Add(b);
            Assert.IsTrue(b.IsEffectivelyVisible); // A boolean-only check would accept this gain.
        };
        scene.WidgetFocusChanged += (_, change) => trace.Add($"host second {change.Current?.Id ?? change.Reason.ToString()}");
        a.Focus();
        CollectionAssert.AreEqual(new[] { "first a", "second a", "host first a", "host second a", "host first b", "host first Detached", "host second Detached" }, trace);
        Assert.IsNull(scene.Focused);
        Assert.IsFalse(branch.HasFocusedDescendant);
        Assert.AreEqual("b", SceneHarness.Present(scene, 10, 4)[0, 1].Text);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SupersedingAncestorVisibilityStopsOldShownEvenWhenVisibilityReturns(bool reshow)
    {
        using RenderContext scene = new(10, 4);
        BoxRenderable ancestor = new(scene), immediateParent = new(scene);
        TextRenderable child = new(scene) { Content = "seen", Visible = false };
        scene.Root.Add(ancestor); ancestor.Add(immediateParent); immediateParent.Add(child);
        Assert.AreEqual("    ", SceneHarness.Present(scene, 10, 4).GetText(0, 0, 4));
        bool reentered = false;
        child.AttachmentChanged += (_, change) =>
        {
            if (change.Reason != AttachmentReason.Shown || reentered) return;
            reentered = true;
            ancestor.Visible = false;
            if (reshow) ancestor.Visible = true;
        };
        List<(AttachmentReason, bool Payload, bool Actual)> seen = [];
        child.AttachmentChanged += (_, change) => seen.Add((change.Reason, change.IsEffectivelyVisible, child.IsEffectivelyVisible));
        child.Visible = true;
        CollectionAssert.AreEqual(reshow
            ? new[] { (AttachmentReason.Hidden, false, false), (AttachmentReason.Shown, true, true) }
            : new[] { (AttachmentReason.Hidden, false, false) }, seen);
        Assert.AreEqual(reshow ? "seen" : "    ", SceneHarness.Present(scene, 10, 4).GetText(0, 0, 4));
    }

    [TestMethod]
    public void SameParentReorderDoesNotConsumeOwedAncestorDetach()
    {
        using RenderContext scene = new(10, 4);
        BoxRenderable branch = new(scene);
        TextRenderable first = new(scene) { Content = "one", Layout = new() { Height = 1 } };
        BoxRenderable second = new(scene);
        TextRenderable leaf = new(scene) { Content = "two", Layout = new() { Height = 1 } };
        scene.Root.Add(branch); branch.Add(first); branch.Add(second); second.Add(leaf);
        Assert.AreEqual("one", SceneHarness.Present(scene, 10, 4).GetText(0, 0, 3));
        first.AttachmentChanged += (_, change) =>
        {
            if (change.Reason == AttachmentReason.AncestorDetached) branch.InsertBefore(second, first);
        };
        List<AttachmentReason> secondEvents = [], leafEvents = [];
        second.AttachmentChanged += (_, change) => secondEvents.Add(change.Reason);
        leaf.AttachmentChanged += (_, change) => leafEvents.Add(change.Reason);
        Assert.IsTrue(scene.Root.Remove(branch));
        Assert.AreSame(second, branch.Children[0]);
        CollectionAssert.AreEqual(new[] { AttachmentReason.AncestorDetached }, secondEvents);
        CollectionAssert.AreEqual(new[] { AttachmentReason.AncestorDetached }, leafEvents);
        Assert.AreEqual("   ", SceneHarness.Present(scene, 10, 4).GetText(0, 0, 3));
        scene.Root.Add(branch);
        Assert.AreEqual("two", SceneHarness.Present(scene, 10, 4).GetText(0, 0, 3));
        secondEvents.Clear(); leafEvents.Clear();
        branch.Add(second);
        Assert.AreEqual(0, secondEvents.Count);
        Assert.AreEqual(0, leafEvents.Count);
        Assert.AreEqual("one", SceneHarness.Present(scene, 10, 4).GetText(0, 0, 3));
    }

    private sealed class BufferOwnerNode(RenderContext scene) : Renderable(scene)
    {
        internal OptimizedBuffer Buffer { get; } = new(scene.ResourceContext, 2, 1);
        internal int ResourceDisposals { get; private set; }
        internal IDisposable Cleanup(Action release) => RegisterCleanup(release);
        internal void RegisterUpdate() => RegisterLifecycle();

        protected override void DisposeResources()
        {
            Assert.IsTrue(Context.ResourceContext.CheckAccess());
            ResourceDisposals++;
            UnregisterLifecycle();
            Buffer.Dispose();
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void QueuedCancelPreservesManagedDisposalBeforeOrAfterNativeRetirement(bool retiredFirst)
    {
        using ResourceContext owner = new();
        using RenderContext scene = new(owner, 10, 4), sibling = new(owner, 10, 4);
        BufferOwnerNode attached = new(scene), detached = new(scene);
        BoxRenderable detachedParent = new(scene);
        scene.Root.Add(attached);
        detachedParent.Add(detached);
        attached.RegisterUpdate();
        detached.RegisterUpdate();
        attached.Buffer.Clear(Color.Black);
        detached.Buffer.Clear(Color.Black);
        TextRenderable survivingText = new(sibling) { Content = "sibling" };
        sibling.Root.Add(survivingText);
        Assert.AreEqual("sibling", SceneHarness.Present(sibling, 10, 4).GetText(0, 0, 7));

        int attachedCleanup = 0, detachedCleanup = 0, disposedNotifications = 0;
        using IDisposable attachedRegistration = attached.Cleanup(() =>
        {
            Assert.IsTrue(owner.CheckAccess());
            Assert.AreEqual(retiredFirst, scene.Session.IsDestroyed);
            if (!retiredFirst) Assert.AreEqual(SessionState.Cancelled, scene.Session.State);
            Assert.ThrowsExactly<ObjectDisposedException>(() => scene.Root.Add(new BoxRenderable(scene)));
            attachedCleanup++;
        });
        using IDisposable detachedRegistration = detached.Cleanup(() =>
        {
            Assert.IsTrue(owner.CheckAccess());
            detachedCleanup++;
        });
        using IDisposable live = attached.RequestLive();
        attached.AttachmentChanged += (_, change) =>
        {
            if (change.Reason != AttachmentReason.Disposed) return;
            Assert.IsTrue(owner.CheckAccess());
            Assert.IsNull(change.Parent);
            Assert.IsNull(attached.StructuralParent);
            disposedNotifications++;
        };
        ot_handle[] handles = scene.Session.WithScene((state, _, root) => new[] { root, attached.NodeHandle(state), detached.NodeHandle(state), detachedParent.NodeHandle(state) });
        if (retiredFirst)
        {
            scene.Session.CancelTransport();
            owner.Invoke(() => Assert.IsTrue(scene.Session.IsDestroyed)); // FIFO after the cancel pump.
            Assert.AreEqual(0, attached.ResourceDisposals);
            attached.Buffer.Clear(Color.White); // Session retirement is not Context-buffer retirement.
            detached.Buffer.Clear(Color.White);
            scene.Dispose();
        }
        else
        {
            using ManualResetEventSlim occupied = new(), resume = new();
            TimeSpan limit = TimeSpan.FromSeconds(5);
            Task parked = owner.InvokeAsync(() => { occupied.Set(); Assert.IsTrue(resume.Wait(limit)); });
            Task cancel, dispose;
            try
            {
                Assert.IsTrue(occupied.Wait(limit));
                cancel = StartCaller(scene.Session.CancelTransport);
                Assert.IsTrue(SpinWait.SpinUntil(() => owner.Native.State.PendingWorkCount == 1, limit));
                dispose = StartCaller(scene.Dispose);
                Assert.IsTrue(SpinWait.SpinUntil(() => owner.Native.State.PendingWorkCount == 2, limit));
                // The actual FIFO is now cancel -> dispose. Cancel queues its pump behind dispose.
            }
            finally { resume.Set(); }
            Task.WhenAll(parked, cancel, dispose).WaitAsync(limit).GetAwaiter().GetResult();
        }

        scene.Dispose();
        Assert.IsTrue(scene.Session.IsDestroyed);
        Assert.IsTrue(attached.IsDisposed && detached.IsDisposed);
        Assert.AreEqual(1, attachedCleanup);
        Assert.AreEqual(1, detachedCleanup);
        Assert.AreEqual(1, disposedNotifications);
        Assert.AreEqual(1, attached.ResourceDisposals);
        Assert.AreEqual(1, detached.ResourceDisposals);
        Assert.ThrowsExactly<ObjectDisposedException>(() => attached.Buffer.Clear(Color.Black));
        Assert.ThrowsExactly<ObjectDisposedException>(() => detached.Buffer.Clear(Color.Black));
        sibling.Session.WithScene((state, _, _) =>
        {
            Assert.IsNull(attached.StructuralParent);
            Assert.IsNull(detached.StructuralParent);
            foreach (ot_handle handle in handles) AssertStale(state, handle);
            return 0;
        });
        Assert.AreEqual("sibling", SceneHarness.Present(sibling, 10, 4).GetText(0, 0, 7));
    }

    private static Task StartCaller(Action action) => Task.Factory.StartNew(action, CancellationToken.None,
        TaskCreationOptions.LongRunning, TaskScheduler.Default);

    [TestMethod]
    public void SceneCleanupRemainsAdmittedAfterContextRejectsOrdinaryCalls()
    {
        using ResourceContext owner = new();
        using RenderContext scene = new(owner, 10, 4);
        BufferOwnerNode node = new(scene);
        scene.Root.Add(node);
        int cleaned = 0;
        using IDisposable registration = node.Cleanup(() =>
        {
            Assert.IsTrue(owner.CheckAccess());
            Assert.ThrowsExactly<ObjectDisposedException>(() => scene.Root.Visible = false);
            cleaned++;
        });
        using ManualResetEventSlim occupied = new(), resume = new();
        TimeSpan limit = TimeSpan.FromSeconds(5);
        Task parked = owner.InvokeAsync(() => { occupied.Set(); Assert.IsTrue(resume.Wait(limit)); });
        Task closing, disposing;
        try
        {
            Assert.IsTrue(occupied.Wait(limit));
            closing = owner.CloseAsync(limit).AsTask();
            Assert.AreEqual(NativeOwnerPhase.Closing, owner.Native.State.Phase);
            Assert.ThrowsExactly<ObjectDisposedException>(() => owner.Invoke(() => { }));
            disposing = StartCaller(scene.Dispose);
            Assert.IsTrue(SpinWait.SpinUntil(() => owner.Native.State.PendingWorkCount == 1 || disposing.IsCompleted, limit));
        }
        finally { resume.Set(); }
        Task.WhenAll(parked, disposing, closing).WaitAsync(limit).GetAwaiter().GetResult();
        Assert.IsTrue(owner.Native.State.IsNativeDestroyed);
        Assert.IsNull(node.StructuralParent);
        Assert.AreEqual(1, cleaned);
        Assert.AreEqual(1, node.ResourceDisposals);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void UserObjectDisposedErrorIsNotMistakenForExternalSessionRetirement(bool retiredFirst)
    {
        using RenderContext scene = new(10, 4);
        CleanupNode node = new(scene);
        scene.Root.Add(node);
        ObjectDisposedException expected = new("user cleanup");
        node.Cleanup(() => throw expected);
        _ = SceneHarness.Present(scene, 10, 4);
        if (retiredFirst)
        {
            scene.Session.CancelTransport();
            scene.ResourceContext.Invoke(() => Assert.IsTrue(scene.Session.IsDestroyed));
        }
        Assert.AreSame(expected, Assert.ThrowsExactly<ObjectDisposedException>(scene.Dispose));
        Assert.AreEqual(1, node.ResourceDisposals);
        Assert.IsTrue(scene.Session.IsDestroyed);
    }

    [TestMethod]
    public void ReattachedBranchDoesNotPublishSupersededAncestorDetach()
    {
        using RenderContext scene = new(10, 4);
        BoxRenderable a = new(scene), b = new(scene), branch = new(scene), nested = new(scene);
        TextRenderable leaf = new(scene) { Content = "stay" };
        scene.Root.Add(a); scene.Root.Add(b); a.Add(branch); branch.Add(nested); nested.Add(leaf);
        _ = SceneHarness.Present(scene, 10, 4);
        List<AttachmentReason> middle = [], end = [];
        nested.AttachmentChanged += (_, change) => middle.Add(change.Reason);
        leaf.AttachmentChanged += (_, change) => end.Add(change.Reason);
        branch.AttachmentChanged += (_, change) => { if (change.Reason == AttachmentReason.Removed) b.Add(branch); };
        Assert.IsTrue(a.Remove(branch));
        Assert.AreSame(b, branch.Parent);
        Assert.IsTrue(leaf.IsEffectivelyVisible);
        CollectionAssert.AreEqual(new[] { AttachmentReason.AncestorAttached }, middle);
        CollectionAssert.AreEqual(new[] { AttachmentReason.AncestorAttached }, end);
        Assert.AreEqual("stay", SceneHarness.Present(scene, 10, 4).GetText(0, 0, 4));
    }

    [TestMethod]
    public void ThrowingCleanupDoesNotSuppressAcceptedHideInvalidationOrNotifications()
    {
        using RenderContext scene = new(10, 4);
        CleanupNode branch = new(scene);
        TextRenderable leaf = new(scene) { Content = "shown" };
        branch.Add(leaf); scene.Root.Add(branch);
        List<AttachmentReason> notifications = [];
        branch.AttachmentChanged += (_, change) => notifications.Add(change.Reason);
        leaf.AttachmentChanged += (_, change) => notifications.Add(change.Reason);
        InvalidOperationException first = new("hide cleanup");
        int cleanups = 0;
        scene.ResourceContext.Invoke(() =>
        {
            branch.Cleanup(() => throw first);
            branch.Cleanup(() => cleanups++);
        });
        Assert.AreEqual("shown", SceneHarness.Present(scene, 10, 4).GetText(0, 0, 5));
        Assert.IsFalse(scene.IsDirty);
        Assert.AreSame(first, Assert.ThrowsExactly<InvalidOperationException>(() => branch.Visible = false));
        Assert.IsFalse(branch.Visible);
        Assert.IsTrue(scene.IsDirty);
        CollectionAssert.AreEqual(new[] { AttachmentReason.Hidden, AttachmentReason.Hidden }, notifications);
        Assert.AreEqual(1, cleanups);
        Assert.AreEqual("     ", SceneHarness.Present(scene, 10, 4).GetText(0, 0, 5));
    }

    [TestMethod]
    public void ReentrantShowRestoresRegistrationActivityBeforeNextHide()
    {
        using RenderContext scene = new(10, 4);
        CleanupNode branch = new(scene);
        TextRenderable leaf = new(scene) { Content = "shown" };
        branch.Add(leaf); scene.Root.Add(branch);
        int first = 0, second = 0;
        scene.ResourceContext.Invoke(() =>
        {
            branch.Cleanup(() => { if (++first == 1) branch.Visible = true; });
            branch.Cleanup(() => second++);
        });
        _ = SceneHarness.Present(scene, 10, 4);
        branch.Visible = false;
        Assert.IsTrue(branch.Visible);
        Assert.AreEqual(1, first);
        Assert.AreEqual(0, second); // Do not run a stale hide cleanup after a nested show.
        Assert.AreEqual("shown", SceneHarness.Present(scene, 10, 4).GetText(0, 0, 5));
        branch.Visible = false;
        Assert.IsFalse(branch.Visible);
        Assert.AreEqual(2, first);
        Assert.AreEqual(1, second);
        Assert.AreEqual("     ", SceneHarness.Present(scene, 10, 4).GetText(0, 0, 5));
    }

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
                Assert.ThrowsExactly<InvalidOperationException>(() => observed.CustomBorderChars = default(BorderCharacters));
                Assert.ThrowsExactly<InvalidOperationException>(() => observed.FocusedBorderColor = Red);
                Assert.ThrowsExactly<InvalidOperationException>(() => observed.BorderStyle = BorderStyle.Rounded);
                Assert.IsNull(observed.CustomBorderChars);
                Assert.AreEqual(Color.Rgb(0, 170, 255), observed.FocusedBorderColor);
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
