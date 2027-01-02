using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;
using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bbt.OpenTui.Tests.Interop;

[TestClass]
public sealed class LayoutMutationTests
{
    [TestMethod]
    public void DetachedNodesReparentDisposeAndRejectCycles()
    {
        using LayoutTree tree = new();
        LayoutNode a = tree.Root.AddChild();
        LayoutNode b = tree.Root.AddChild();
        LayoutNode c = a.AddChild();
        b.InsertChild(c, 0);

        Assert.IsFalse(a.RemoveChild(c));
        Assert.ThrowsExactly<InvalidOperationException>(() => c.InsertChild(b, 0));
        Assert.IsTrue(b.RemoveChild(c));

        a.Dispose();
        c.SetWidth(3);
        b.InsertChild(c, 0);
        b.Dispose();

        Assert.ThrowsExactly<ObjectDisposedException>(() => c.SetWidth(4));

        LayoutNode detached = tree.CreateNode();
        tree.Dispose();

        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = detached.Layout);
    }

    [TestMethod]
    public void MeasurementCallbacksSurviveGcPropagateErrorsAndRecover()
    {
        using LayoutTree tree = new();
        LayoutNode child = tree.Root.AddChild();
        child.Apply(new() { AlignSelf = Align.FlexStart });

        int calls = 0;
        child.SetMeasureFunc((_, _, _, _) =>
        {
            calls++;
            return new(7, 2);
        });

        GC.Collect();
        GC.WaitForPendingFinalizers();
        tree.Calculate(20, 10);

        Assert.AreEqual(7f, child.Layout.Width);
        Assert.AreEqual(2f, child.Layout.Height);
        Assert.IsTrue(calls > 0);

        child.SetMeasureFunc((_, _, _, _) => throw new InvalidOperationException("measurement failed"));

        Assert.ThrowsExactly<InvalidOperationException>(() => tree.Calculate(20, 10));

        child.SetMeasureFunc((_, _, _, _) =>
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => child.SetWidth(9));
            Assert.ThrowsExactly<InvalidOperationException>(() => tree.Calculate(20, 10));
            return new(8, 3);
        });
        tree.Calculate(20, 10);

        Assert.AreEqual(8f, child.Layout.Width);
        Assert.ThrowsExactly<InvalidOperationException>(() => child.AddChild());
    }

    [TestMethod]
    public void InvalidOptionsDoNotPartiallyApplyAndAutoResetsSizing()
    {
        using LayoutTree tree = new();
        LayoutNode node = tree.Root.AddChild();
        node.Apply(new() { Width = 4, Height = 2 });

        Assert.ThrowsExactly<ArgumentException>(() => node.Apply(new() { Width = 10, MinWidth = LayoutValue.Auto }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => node.Apply(new() { Padding = new(-1) }));

        tree.Calculate(20, 10);

        Assert.AreEqual(4f, node.Layout.Width);

        node.Apply(new() { Width = LayoutValue.Auto, Height = 2 });
        tree.Calculate(20, 10);

        Assert.AreEqual(20f, node.Layout.Width);
        Assert.ThrowsExactly<ArgumentException>(() => node.Apply(new() { Overflow = (Overflow)3 }));
    }

    [TestMethod]
    public void ClearingMeasurementInvalidatesCachedDimensions()
    {
        using LayoutTree tree = new();
        LayoutNode child = tree.Root.AddChild();
        child.Apply(new() { AlignSelf = Align.FlexStart });
        child.SetMeasureFunc((_, _, _, _) => new(7, 2));
        tree.Calculate(20, 10);

        Assert.AreEqual(7f, child.Layout.Width);
        Assert.AreEqual(2f, child.Layout.Height);

        child.SetMeasureFunc(null);
        tree.Calculate(20, 10);

        Assert.AreEqual(0f, child.Layout.Width);
        Assert.AreEqual(0f, child.Layout.Height);

        child.AddChild().Apply(new() { Width = 4, Height = 1 });
        tree.Calculate(20, 10);

        Assert.AreEqual(4f, child.Layout.Width);
        Assert.AreEqual(1f, child.Layout.Height);
    }

    [TestMethod]
    public void FailedDirtiedCallbackRollsBackUnpublishedChildButKeepsReachableInsertion()
    {
        using LayoutTree tree = new();
        tree.Root.Apply(new() { Gap = 3 });
        tree.Root.AddChild().SetHeight(2);
        tree.Calculate(30, 20);

        IOException failure = new("dirtied callback failed");
        int callbacks = 0;
        tree.Root.SetDirtiedFunc(_ => { callbacks++; throw failure; });
        Assert.AreSame(failure, Assert.ThrowsExactly<IOException>(() => tree.Root.AddChild()));
        Assert.AreEqual(1, callbacks, "Compensation must not reenter application code");
        tree.Root.SetDirtiedFunc(null);
        LayoutNode next = tree.Root.AddChild();
        next.SetHeight(2);
        tree.Calculate(30, 20);
        Assert.AreEqual(5f, next.Layout.Top, "Failed AddChild must not leave an inaccessible Yoga child consuming a gap");

        LayoutNode reachable = tree.CreateNode();
        reachable.SetHeight(2);
        tree.Root.SetDirtiedFunc(_ => throw failure);
        Assert.AreSame(failure, Assert.ThrowsExactly<IOException>(() => tree.Root.InsertChild(reachable, 0)));
        tree.Root.SetDirtiedFunc(null);
        tree.Calculate(30, 20);
        Assert.AreEqual(0f, reachable.Layout.Top);
        Assert.AreEqual(10f, next.Layout.Top, "Insertion of a caller-owned node was natively accepted");
        Assert.IsTrue(tree.Root.RemoveChild(reachable));
    }

    [TestMethod]
    public void StyledRootAndFractionalEdgesUseTheOwnedNativeConfiguration()
    {
        using LayoutTree tree = new(new() { UseWebDefaults = true, PointScaleFactor = 0, Errata = LayoutErrata.Classic });
        tree.Root.Apply(new() { Width = 14.5f, Height = 6.5f, Padding = new(1.25f), Margin = new(0.25f) });
        tree.Root.SetBorder(LayoutEdge.Left, 0.75f);
        LayoutNode contents = tree.Root.AddChild();
        contents.Display = LayoutDisplay.Contents;
        LayoutNode child = contents.AddChild();
        child.Apply(new() { Width = 4.5f, Height = 2.5f });
        child.IsReferenceBaseline = true;
        child.AlwaysFormsContainingBlock = true;
        tree.SetExperimentalFeatureEnabled(LayoutExperimentalFeature.WebFlexBasis, true);

        tree.Calculate(20, 10);

        Assert.AreEqual(LayoutErrata.Classic, tree.Errata);
        Assert.AreEqual(0f, tree.PointScaleFactor);
        Assert.IsTrue(tree.IsExperimentalFeatureEnabled(LayoutExperimentalFeature.WebFlexBasis));
        Assert.AreEqual(14.5f, tree.Root.Layout.Width);
        Assert.AreEqual(6.5f, tree.Root.Layout.Height);
        Assert.AreEqual(0.25f, tree.Root.GetComputedMargin(LayoutEdge.Right));
        Assert.AreEqual(1.25f, tree.Root.GetComputedPadding(LayoutEdge.Left));
        Assert.AreEqual(0.75f, tree.Root.GetComputedBorder(LayoutEdge.Left));
        Assert.AreEqual(LayoutDisplay.Contents, contents.Display);
        Assert.AreEqual(0f, contents.Layout.Width);
        Assert.AreEqual(4.5f, child.Layout.Width);
        Assert.IsTrue(child.IsReferenceBaseline);
        Assert.IsTrue(child.AlwaysFormsContainingBlock);
    }

    [TestMethod]
    public void CallbacksReadOnTheOwnerAndAFailedMeasureCanRetryWithoutReplacement()
    {
        using LayoutTree tree = new();
        using LayoutTree other = new();
        using NativeSession session = new(4, 2);
        LayoutNode leaf = tree.Root.AddChild();
        leaf.Apply(new() { AlignSelf = Align.FlexStart });
        int applicationThread = Environment.CurrentManagedThreadId;
        int ownerThread = applicationThread;
        int dirtied = 0;
        bool reject = false;
        leaf.SetMeasureFunc((_, _, _, _) =>
        {
            ownerThread = Environment.CurrentManagedThreadId;
            _ = leaf.Layout;
            Assert.ThrowsExactly<InvalidOperationException>(() => other.Calculate(20, 10));
            Assert.ThrowsExactly<InvalidOperationException>(tree.Dispose);
            Assert.ThrowsExactly<InvalidOperationException>(session.Dispose);
            if (reject) throw new IOException("provider error");
            return new(5, 3);
        });
        leaf.SetDirtiedFunc(node =>
        {
            Assert.AreSame(leaf, node);
            Assert.AreEqual(ownerThread, Environment.CurrentManagedThreadId);
            Assert.ThrowsExactly<InvalidOperationException>(() => node.SetVisible(false));
            dirtied++;
        });
        tree.Calculate(20, 10);
        Assert.AreNotEqual(applicationThread, ownerThread);
        reject = true;
        leaf.MarkDirty();
        Assert.AreEqual(1, dirtied);
        Assert.AreEqual("provider error", Assert.ThrowsExactly<IOException>(() => tree.Calculate(20, 10)).Message);
        Assert.IsTrue(leaf.IsDirty);
        reject = false;
        tree.Calculate(20, 10);
        Assert.AreEqual(5f, leaf.Layout.Width);
        Assert.AreEqual(3f, leaf.Layout.Height);
        Assert.IsFalse(leaf.IsDirty);
        using FrameDraft draft = session.BeginFrame();
        Assert.AreEqual(4, draft.Capture().Width, "Rejected cross-owner close must not consume Session admission");
    }

    [TestMethod]
    public void ChildDisposalDuringTreeCloseIsSafeAndConcurrentTreeDisposalWaits()
    {
        using LayoutTree tree = new();
        LayoutNode leaf = tree.Root.AddChild();
        LayoutNode sibling = tree.Root.AddChild();
        using ManualResetEventSlim measuring = new(), resume = new(), disposingAgain = new();
        leaf.SetMeasureFunc((_, _, _, _) =>
        {
            measuring.Set();
            resume.Wait();
            Assert.ThrowsExactly<InvalidOperationException>(leaf.Dispose);
            return new(2, 1);
        });

        // The blocked callback holds the owner thread, so the close request stays pending.
        Task calculate = RunOnThread(() => tree.Calculate(20, 10));
        Task first, second;
        try
        {
            Assert.IsTrue(measuring.Wait(TimeSpan.FromSeconds(10)));
            first = RunOnThread(DisposeTree);
            Assert.IsTrue(SpinWait.SpinUntil(() => tree.IsClosingOrClosed, TimeSpan.FromSeconds(10)));
            Assert.IsFalse(tree.IsClosed);

            sibling.Dispose();
            Assert.ThrowsExactly<ObjectDisposedException>(() => sibling.SetWidth(1));

            second = RunOnThread(() => { disposingAgain.Set(); DisposeTree(); });
            Assert.IsTrue(disposingAgain.Wait(TimeSpan.FromSeconds(10)));
            Assert.AreEqual(-1, Task.WaitAny([first, second], 100), "Tree disposal must wait for the native release");
        }
        finally { resume.Set(); }

        Assert.IsTrue(Task.WaitAll([calculate, first, second], TimeSpan.FromSeconds(10)));
        sibling.Dispose();
        tree.Dispose();

        void DisposeTree()
        {
            tree.Dispose();
            Assert.IsTrue(tree.IsClosed);
        }

        static Task RunOnThread(Action action) =>
            Task.Factory.StartNew(action, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    [TestMethod]
    public unsafe void FailedTreeCloseKeepsChildDisposalSafeAndCanBeRetried()
    {
        using LayoutTree tree = new();
        LayoutNode child = tree.Root.AddChild();

        // Yoga reports a config as busy while a node the owner doesn't track is still alive.
        ot_yoga_node* stray = null;
        LayoutTree.Check(Native.yogaNodeCreateWithConfigChecked(Native.yogaNodeGetConfig(child.Pointer), &stray));
        try
        {
            Assert.ThrowsExactly<InvalidOperationException>(tree.Dispose);
            Assert.IsTrue(tree.IsClosingOrClosed);
            Assert.IsFalse(tree.IsClosed);

            child.Dispose();
            Assert.ThrowsExactly<ObjectDisposedException>(() => child.SetWidth(1));
            Assert.ThrowsExactly<InvalidOperationException>(tree.Dispose);
        }
        finally { LayoutTree.Check(Native.yogaNodeFreeChecked(stray)); }

        tree.Dispose();
        Assert.IsTrue(tree.IsClosed);
        tree.Dispose();
        child.Dispose();
    }

    [TestMethod]
    public void WeakMeasurementRoutingDoesNotRetainAbandonedTrees()
    {
        (WeakReference tree, WeakReference child) = AbandonMeasuredTree();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.IsFalse(tree.IsAlive);
        Assert.IsFalse(child.IsAlive);

        // Allocating and measuring again also exercises cleanup if native addresses are reused.
        using LayoutTree replacement = new();
        LayoutNode leaf = replacement.Root.AddChild();
        leaf.SetMeasureFunc((_, _, _, _) => new(2, 1));
        replacement.Calculate(20, 10);

        Assert.AreEqual(1f, leaf.Layout.Height);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Tree, WeakReference Child) AbandonMeasuredTree()
    {
        LayoutTree tree = new();
        LayoutNode child = tree.Root.AddChild();

        // Deliberately capture the tree, to detect a strong callback-router root.
        child.SetMeasureFunc((_, _, _, _) =>
        {
            GC.KeepAlive(tree.Root);
            return new(2, 1);
        });
        tree.Calculate(20, 10);

        return (new(tree), new(child));
    }
}
