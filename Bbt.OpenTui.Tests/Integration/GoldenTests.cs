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
    }
}
