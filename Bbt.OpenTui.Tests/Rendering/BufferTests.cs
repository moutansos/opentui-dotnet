using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;
using Microsoft.VisualStudio.TestTools.UnitTesting;

[assembly: DoNotParallelize]

namespace Bbt.OpenTui.Tests.Rendering;

[TestClass]
public sealed class BufferTests
{
    [TestMethod]
    public void DrawAndCaptureExactColors()
    {
        using BufferHarness harness = new(20, 4);
        Color color = Color.Rgb(12, 34, 56, 178);
        FrameSnapshot frame = harness.Draw(b =>
        {
            b.Clear(Color.Black);
            b.DrawText("Hello", 1, 1, color, attributes: TextAttributes.Bold);
        });

        Assert.AreEqual("Hello", frame.GetText(1, 1, 5));
        Assert.AreEqual(color, frame[1, 1].Foreground);
        Assert.AreEqual(TextAttributes.Bold, frame[1, 1].Attributes);
        Assert.AreEqual(Color.Black, frame[0, 0].Background);
        Assert.AreEqual(new string(' ', 20), frame.GetText(0, 0, 20));
    }

    [TestMethod]
    public void NativeGraphemesKeepCellBoundaries()
    {
        using BufferHarness harness = new(16, 2);
        FrameSnapshot frame = harness.Draw(b =>
        {
            b.Clear(Color.Black);
            b.DrawText("e\u0301界👩‍💻!", 0, 0, Color.White);
        });

        Assert.AreEqual("e\u0301", frame[0, 0].Text);
        Assert.AreEqual("界", frame[1, 0].Text);
        Assert.IsTrue(frame[2, 0].IsContinuation);
        Assert.AreEqual("👩‍💻", frame[3, 0].Text);
        Assert.IsTrue(frame[4, 0].IsContinuation);
        Assert.AreEqual("!", frame[5, 0].Text);
        Assert.AreEqual("e\u0301界👩‍💻!", frame.GetText(0, 0, 6));
        Assert.AreEqual("", frame[4, 0].Text);
    }

    [TestMethod]
    public void SnapshotSurvivesMutationResizeDisposalAndDiffDetectsRegression()
    {
        BufferHarness harness = new(8, 2);
        FrameSnapshot before = harness.Draw(b =>
        {
            b.Clear(Color.Black);
            b.DrawText("old界", 0, 0, Color.White);
        });
        FrameSnapshot after = harness.Draw(b => b.DrawText("new", 0, 0, Color.White));

        Assert.AreEqual(3, before.Diff(after).Count);
        StringAssert.StartsWith(before.Diff(after)[0], "(0,0)");

        harness.Buffer.Resize(2, 1);
        harness.Dispose();

        Assert.AreEqual("old界", before.GetText(0, 0, 5));
        Assert.AreEqual("new界", after.GetText(0, 0, 5));
        Assert.ThrowsExactly<ObjectDisposedException>(() => harness.Buffer.Clear(Color.Black));
        StringAssert.Contains(before.Serialize(), "NativeVersion");
    }

    [TestMethod]
    public void BoxCompositionClipAndOpacity()
    {
        using ResourceContext owner = new();
        using OptimizedBuffer source = new(owner, 6, 3);
        source.Clear(Color.Black);
        source.DrawBox(0, 0, 6, 3, Color.White, Color.Black);
        Assert.AreEqual("┌────┐", source.Capture().GetText(0, 0, 6));
        using OptimizedBuffer target = new(owner, 8, 4);
        target.Clear(Color.Black);
        target.Compose(source, 1, 1);
        Assert.AreEqual(" ┌────┐ ", target.Capture().GetText(0, 1, 8));
        target.PushClip(2, 2, 2, 1);
        target.DrawText("abcdef", 0, 2, Color.White);
        target.PopClip();
        Assert.AreEqual("cd", target.Capture().GetText(2, 2, 2));
        Assert.AreEqual("│", target.Capture()[1, 2].Text);
        target.PushOpacity(0.5f);
        target.FillRect(0, 0, 1, 1, Color.White);
        target.PopOpacity();
        Assert.IsTrue(target.Capture()[0, 0].Background.Red is >= 127 and <= 128);
    }

    [TestMethod]
    public void WideCharacterAtEdgeAndRepeatedLifetimes()
    {
        using ResourceContext owner = new();
        for (int i = 0; i < 100; i++)
        {
            using OptimizedBuffer b = new(owner, 2, 1);
            b.Clear(Color.Black);
            b.DrawText("界", 1, 0, Color.White);
            CellFrame frame = b.Capture();
            Assert.IsFalse(frame[0, 0].IsContinuation);
            Assert.AreEqual(2, frame.Width);
        }
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new OptimizedBuffer(owner, 0, 1));
    }
}
