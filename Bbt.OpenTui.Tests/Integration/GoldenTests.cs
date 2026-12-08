using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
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
        FrameSnapshot reference = FrameSnapshot.Deserialize(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Snapshots/unicode.json")));
        string rid = NativeRuntime.HostRid;
        FrameSnapshot expected = new(new CellFrame(reference.Width, reference.Height, reference.Cells.ToArray(), reference.NativeVersion, rid, reference.WidthMethod));
        IReadOnlyList<string> differences = expected.Diff(actual);

        if (differences.Count != 0)
        {
            Directory.CreateDirectory("TestResults");
            File.WriteAllText("TestResults/unicode.actual.json", actual.Serialize());
        }

        Assert.AreEqual(0, differences.Count, string.Join("\n", differences));
        Assert.AreEqual(0, actual.Diff(FrameSnapshot.Deserialize(actual.Serialize())).Count);
        Assert.AreEqual("0.8.4", actual.NativeVersion);
        Assert.AreEqual(rid, actual.Rid);
        Assert.AreEqual(WidthMethod.Unicode, actual.WidthMethod);
        // Metadata is part of the oracle, not supplied from the current runtime at serialization.
        Assert.AreEqual(1, actual.Diff(FrameSnapshot.Deserialize(actual.Serialize().Replace("0.8.4", "0.5.11", StringComparison.Ordinal))).Count);
        Assert.AreEqual(1, actual.Diff(FrameSnapshot.Deserialize(actual.Serialize().Replace(rid, "other-rid", StringComparison.Ordinal))).Count);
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

    [TestMethod]
    public async Task TransparentNativeBoxBorderComposesOverVisibleGlyphs()
    {
        await using HostedRuntimeDriver driver = new(10, 6);
        var scene = driver.Host.Context;
        Color ink = Color.Rgb(240, 200, 60);
        Color paper = Color.Rgb(20, 40, 80);
        scene.Root.Add(new TextRenderable(scene)
        {
            Content = "abcdefghij\nklmnopqrst\nuvwxyz1234", Foreground = ink, Background = paper,
            Attributes = TextAttributes.Bold, Layout = new() { Height = 3 },
        });
        BoxRenderable box = new(scene)
        {
            Layout = new() { Position = PositionType.Absolute, Width = 10, Height = 3 }, ZIndex = 1,
            Border = BorderSides.All, BorderColor = Color.Transparent,
        };
        scene.Root.Add(box);
        await driver.StartAsync();

        var frame = await driver.CaptureAsync();
        Assert.AreEqual("abcdefghij\nklmnopqrst\nuvwxyz1234", frame.ToPlainText().TrimEnd(' ', '\n'));
        Assert.AreEqual(ink, frame[0, 0].Foreground);
        Assert.AreEqual(paper, frame[0, 0].Background);
        Assert.AreEqual(TextAttributes.Bold, frame[0, 0].Attributes);

        // Opaque border glyphs replace the underlying glyph and style without changing its background.
        // A custom space follows native alpha blending and leaves the glyph below it visible.
        await driver.DispatchAsync(() =>
        {
            box.BorderColor = Color.White;
            box.CustomBorderChars = new(new('A'), new('B'), new('C'), new('D'), new(' '), new('|'),
                new('+'), new('+'), new('+'), new('+'), new('+'));
        });
        Assert.AreEqual(1, await driver.RunUntilIdleAsync());
        frame = await driver.CaptureAsync();
        Assert.AreEqual("AbcdefghiB", frame.GetText(0, 0, 10));
        Assert.AreEqual("|lmnopqrs|", frame.GetText(0, 1, 10));
        Assert.AreEqual("Cvwxyz123D", frame.GetText(0, 2, 10));
        Assert.AreEqual(Color.White, frame[0, 0].Foreground);
        Assert.AreEqual(TextAttributes.None, frame[0, 0].Attributes);
        Assert.AreEqual(paper, frame[0, 0].Background);
        Assert.AreEqual(paper, frame[1, 0].Background);
    }
}
