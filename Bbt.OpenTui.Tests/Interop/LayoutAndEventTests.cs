using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bbt.OpenTui.Tests.Interop;

[TestClass]
public sealed class LayoutAndEventTests
{
    [TestMethod]
    public void NativeYogaRowLayoutAndLifetime()
    {
        using var tree = new LayoutTree();
        tree.Root.SetFlexDirection(FlexDirection.Row);
        tree.Root.SetWidth(20); tree.Root.SetHeight(4);
        var first = tree.Root.AddChild(); first.SetWidth(25, LayoutUnit.Percent); first.SetHeight(2);
        var second = tree.Root.AddChild(); second.SetWidth(6); second.SetHeight(3);
        tree.Calculate(20, 4);
        Assert.AreEqual(5f, first.Layout.Width);
        Assert.AreEqual(5f, second.Layout.Left);
        Assert.AreEqual(3f, second.Layout.Height);
        tree.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = first.Layout);
    }

    [TestMethod]
    public void NativeYogaColumnLayout()
    {
        using var tree = new LayoutTree();
        tree.Root.SetFlexDirection(FlexDirection.Row);
        tree.Root.SetFlexDirection(FlexDirection.Column);
        tree.Root.SetWidth(20); tree.Root.SetHeight(8);
        var first = tree.Root.AddChild(); first.SetWidth(25, LayoutUnit.Percent); first.SetHeight(2);
        var second = tree.Root.AddChild(); second.SetWidth(6); second.SetHeight(3);
        tree.Calculate(20, 8);
        Assert.AreEqual(5f, first.Layout.Width);
        Assert.AreEqual(2f, first.Layout.Height);
        Assert.AreEqual(0f, second.Layout.Left);
        Assert.AreEqual(2f, second.Layout.Top);
        Assert.AreEqual(6f, second.Layout.Width);
        Assert.AreEqual(3f, second.Layout.Height);
    }

    [TestMethod]
    public void CallbacksCopyPayloadRemainRootedAndDisconnect()
    {
        using var sink = new NativeEventSink();
        using var edit = new EditBuffer(sink);
        GC.Collect(); GC.WaitForPendingFinalizers();
        edit.Insert("hello");
        var events = sink.Drain();
        Assert.IsTrue(events.Count > 0);
        Assert.IsTrue(events.All(e => e.Name.Length > 0 && e.Data.Count == 2));
        Assert.AreEqual(0, sink.Drain().Count);
        sink.Dispose();
        edit.Insert(" world");
        Assert.AreEqual("hello world", edit.Text);
        Assert.IsTrue(events[0].Data.Count > 0);
    }

    [TestMethod]
    public void CapabilitiesAndMeasurementCrossNativeStructs()
    {
        using var renderer = new Renderer(4, 2);
        Assert.IsNotNull(renderer.Capabilities.Name);
        using var text = new TextBuffer { Text = "hello world" };
        using var view = text.CreateView();
        view.SetWrapMode(WrapMode.Word);
        Assert.AreEqual(2u, view.Measure(6, 3).LineCount);
    }
}
