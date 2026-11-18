using Bbt.OpenTui.Tests.Harness;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class GoldenTests
{
    [TestMethod]
    public void UnicodeFrameMatchesReviewedGolden()
    {
        using BufferHarness harness = new(4, 1);
        FrameSnapshot actual = harness.Draw(b =>
        {
            b.Clear(Color.Black);
            b.DrawText("A", 0, 0, Color.White, attributes: TextAttributes.Bold);
            b.DrawText("界", 1, 0, Color.White);
        });
        FrameSnapshot expected = FrameSnapshot.Deserialize(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Snapshots/unicode.json")));
        IReadOnlyList<string> differences = expected.Diff(actual);

        if (differences.Count != 0)
        {
            Directory.CreateDirectory("TestResults");
            File.WriteAllText("TestResults/unicode.actual.json", actual.Serialize());
        }

        Assert.AreEqual(0, differences.Count, string.Join("\n", differences));
        Assert.AreEqual(0, actual.Diff(FrameSnapshot.Deserialize(actual.Serialize())).Count);
        Assert.AreEqual("0.8.4", actual.NativeVersion);
        Assert.AreEqual("linux-x64", actual.Rid);
        Assert.AreEqual(WidthMethod.Unicode, actual.WidthMethod);
        // Metadata is part of the oracle, not supplied from the current runtime at serialization.
        Assert.AreEqual(1, actual.Diff(FrameSnapshot.Deserialize(actual.Serialize().Replace("0.8.4", "0.5.11", StringComparison.Ordinal))).Count);
    }

    [TestMethod]
    public void ReviewedNativeUnicodeCellBoundaries()
    {
        using BufferHarness harness = new(26, 1);
        FrameSnapshot frame = harness.Draw(b =>
        {
            b.Clear(Color.Black);
            b.DrawText("‼‼︎‼️☢☢︎☢️🖥🖥︎🖥️🗑🗑︎🗑️界é👩‍💻👨‍👩‍👧‍👦", 0, 0, Color.White);
        });
        // Manually reviewed against the exact locked 0.8.4 frame; see native/CONTEXT-BUFFERS.md.
        string[] text = ["‼", "‼︎", "‼️", "", "☢", "☢︎", "☢️", "", "🖥", "🖥︎", "🖥️", "", "🗑", "🗑︎", "🗑️", "", "界", "", "é", "👩‍💻", "", "👨‍👩‍👧‍👦", "", " ", " ", " "];
        for (int i = 0; i < text.Length; i++)
        {
            Assert.AreEqual(text[i], frame[i, 0].Text, $"cell {i}");
            Assert.AreEqual(text[i].Length == 0, frame[i, 0].IsContinuation, $"continuation {i}");
            Assert.AreEqual(Color.White, frame[i, 0].Foreground);
            Assert.AreEqual(Color.Black, frame[i, 0].Background);
            Assert.AreEqual(TextAttributes.None, frame[i, 0].Attributes);
        }
    }
}
