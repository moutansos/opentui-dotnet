using Bbt.OpenTui;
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
        using LayoutTree tree = new();
        tree.Root.SetFlexDirection(FlexDirection.Row);
        tree.Root.SetWidth(20);
        tree.Root.SetHeight(4);

        LayoutNode first = tree.Root.AddChild();
        first.SetWidth(25, LayoutUnit.Percent);
        first.SetHeight(2);

        LayoutNode second = tree.Root.AddChild();
        second.SetWidth(6);
        second.SetHeight(3);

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
        using LayoutTree tree = new();
        tree.Root.SetFlexDirection(FlexDirection.Row);
        tree.Root.SetFlexDirection(FlexDirection.Column);
        tree.Root.SetWidth(20);
        tree.Root.SetHeight(8);

        LayoutNode first = tree.Root.AddChild();
        first.SetWidth(25, LayoutUnit.Percent);
        first.SetHeight(2);

        LayoutNode second = tree.Root.AddChild();
        second.SetWidth(6);
        second.SetHeight(3);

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
        using NativeEventSink sink = new();
        using EditBuffer edit = new(sink);
        GC.Collect();
        GC.WaitForPendingFinalizers();

        edit.Insert("hello");

        IReadOnlyList<NativeEvent> events = sink.Drain();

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
        using Renderer renderer = new(4, 2);

        Assert.IsNotNull(renderer.Capabilities.Name);

        using TextBuffer text = new() { Text = "hello world" };
        using TextBufferView view = text.CreateView();
        view.SetWrapMode(WrapMode.Word);

        Assert.AreEqual(2u, view.Measure(6, 3).LineCount);
    }
}
