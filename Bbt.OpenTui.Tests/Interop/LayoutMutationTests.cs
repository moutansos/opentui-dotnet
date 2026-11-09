using Bbt.OpenTui.Layout;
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
