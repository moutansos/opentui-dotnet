using Bbt.OpenTui.Layout;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bbt.OpenTui.Tests.Interop;

[TestClass]
public sealed class LayoutMutationTests
{
    [TestMethod]
    public void DetachedNodesReparentDisposeAndRejectCycles()
    {
        using var tree = new LayoutTree();
        var a = tree.Root.AddChild(); var b = tree.Root.AddChild(); var c = a.AddChild();
        b.InsertChild(c, 0);
        Assert.IsFalse(a.RemoveChild(c));
        Assert.ThrowsExactly<InvalidOperationException>(() => c.InsertChild(b, 0));
        Assert.IsTrue(b.RemoveChild(c));
        a.Dispose(); c.SetWidth(3); b.InsertChild(c, 0); b.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => c.SetWidth(4));
        var detached = tree.CreateNode(); tree.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = detached.Layout);
    }

    [TestMethod]
    public void MeasurementCallbacksSurviveGcPropagateErrorsAndRecover()
    {
        using var tree = new LayoutTree(); var child = tree.Root.AddChild();
        child.Apply(new() { AlignSelf = Align.FlexStart });
        int calls = 0;
        child.SetMeasureFunc((_, _, _, _) => { calls++; return new(7, 2); });
        GC.Collect(); GC.WaitForPendingFinalizers();
        tree.Calculate(20, 10); Assert.AreEqual(7f, child.Layout.Width); Assert.AreEqual(2f, child.Layout.Height);
        Assert.IsTrue(calls > 0);
        child.SetMeasureFunc((_, _, _, _) => throw new InvalidOperationException("measurement failed"));
        Assert.ThrowsExactly<InvalidOperationException>(() => tree.Calculate(20, 10));
        child.SetMeasureFunc((_, _, _, _) =>
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => child.SetWidth(9));
            Assert.ThrowsExactly<InvalidOperationException>(() => tree.Calculate(20, 10));
            return new(8, 3);
        });
        tree.Calculate(20, 10); Assert.AreEqual(8f, child.Layout.Width);
        Assert.ThrowsExactly<InvalidOperationException>(() => child.AddChild());
    }

    [TestMethod]
    public void InvalidOptionsDoNotPartiallyApplyAndAutoResetsSizing()
    {
        using var tree = new LayoutTree(); var node = tree.Root.AddChild();
        node.Apply(new() { Width = 4, Height = 2 });
        Assert.ThrowsExactly<ArgumentException>(() => node.Apply(new() { Width = 10, MinWidth = LayoutValue.Auto }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => node.Apply(new() { Padding = new(-1) }));
        tree.Calculate(20, 10); Assert.AreEqual(4f, node.Layout.Width);
        node.Apply(new() { Width = LayoutValue.Auto, Height = 2 });
        tree.Calculate(20, 10); Assert.AreEqual(20f, node.Layout.Width);
        Assert.ThrowsExactly<ArgumentException>(() => node.Apply(new() { Overflow = (Overflow)2 }));
    }
}
