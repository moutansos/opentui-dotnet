using System.Runtime.InteropServices;
using System.Text;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;

namespace Bbt.OpenTui.Tests.Rendering;

[TestClass]
public sealed class BufferDrawingTests
{
    private static Color Red => Color.Rgb(255, 0, 0);
    private static Color Blue => Color.Rgb(0, 0, 255);
    private static ReadOnlySpan<float> BlueFromAlpha => [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 1];

    [TestMethod]
    public void ColorValuesKeepPinnedSnapshotsAndIntent()
    {
        Assert.AreEqual(Color.Rgb(170, 187, 204), Color.FromHex("#AbC"));
        Assert.AreEqual(Color.Rgb(170, 187, 204, 221), Color.FromHex("aBCd"));
        Assert.AreEqual(Color.Rgb(23, 69, 12), Color.Parse("17450C"));
        Assert.AreEqual(Color.Rgb(23, 69, 12, 78), Color.Parse("#17450C4e"));
        Assert.AreEqual("#17450c4e", Color.Parse("#17450C4e").ToHex());
        Assert.AreEqual("#ffffff", Color.White.ToHex());
        Assert.AreEqual(Color.FromName("brightgreen"), Color.Parse("BRIGHTGREEN"));
        Assert.AreEqual(Color.Transparent, Color.Parse("transparent"));
        Assert.ThrowsExactly<FormatException>(() => Color.FromHex("#ffg"));
        Assert.ThrowsExactly<FormatException>(() => Color.FromHex("ab\0"));
        Assert.ThrowsExactly<FormatException>(() => Color.Parse("unknown"));
        Assert.AreEqual(Color.Rgb(0, 128, 255, 0), Color.FromValues(-1, 0.5, 2, double.NaN));
        Assert.AreEqual(Color.Rgb(0, 255, 128), Color.FromHsv(150, 1, 1));
        Assert.AreEqual(Color.Rgb(255, 0, 255, 128), Color.FromHsv(-60, 1, 1, .5));
        Assert.AreEqual(Red, Color.FromHsv(360, 1, 1));
        Assert.AreEqual(Color.Rgb(64, 64, 64), Color.FromHsv(12, 0, .25));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Color.FromHsv(double.PositiveInfinity, 1, 1));

        Assert.AreEqual("#800000", Color.FromIndex(1).ToHex());
        Assert.AreEqual("#ffffff", Color.FromIndex(15).ToHex());
        Assert.AreEqual("#000000", Color.FromIndex(16).ToHex());
        Assert.AreEqual("#5f87af", Color.FromIndex(67).ToHex());
        Assert.AreEqual("#ffffff", Color.FromIndex(231).ToHex());
        Assert.AreEqual("#080808", Color.FromIndex(232).ToHex());
        Assert.AreEqual("#eeeeee", Color.FromIndex(255).ToHex());
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Color.FromIndex(-1));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Color.FromIndex(256));
        Color indexed = Color.FromIndex(193, Color.Parse("#1234"));
        Assert.AreEqual(new Color(0xc111, 0x122, 0x33, 0x44), indexed);
        Assert.AreEqual(ColorIntent.Indexed, indexed.Intent);
        Assert.AreEqual((byte?)193, indexed.PaletteIndex);
        Assert.AreEqual(new Color(255, 0x2ff, 255, 255), Color.DefaultForeground());
        Assert.AreEqual(new Color(0, 0x200, 0, 255), Color.DefaultBackground());
        Assert.AreEqual(new Color(0x11, 0x222, 0x33, 0x44), Color.DefaultBackground(indexed));
        Assert.AreEqual(ColorIntent.Default, Color.DefaultForeground().Intent);
        Assert.AreEqual((byte?)null, Color.Black.PaletteIndex);

        using BufferHarness harness = new(3, 1);
        harness.Draw(b =>
        {
            b.SetCell(0, 0, new Rune('R'), Color.White, Color.Black);
            b.SetCell(1, 0, new Rune('I'), Color.FromIndex(15), Color.Black);
            b.SetCell(2, 0, new Rune('D'), Color.DefaultForeground(), Color.Black);
        });
        Assert.AreEqual(3, harness.Buffer.GetSpanLines()[0].Count, "Runs split on intent even when all four RGBA bytes match.");
    }

    [TestMethod]
    public void CellsFittedTextAndOwnedSpansFollowNativeGlyphsAndStacks()
    {
        using BufferHarness harness = new(12, 3);
        Color indexed = Color.FromIndex(7), terminal = Color.DefaultBackground();
        using var glyphs = harness.Buffer.EncodeUnicode("e\u0301界\t\u0001👩‍💻");
        CollectionAssert.AreEqual(new[] { 1, 2, 1, 1, 2 }, glyphs.GlyphWidths.ToArray());
        FrameSnapshot frame = harness.Draw(b =>
        {
            b.Clear(Color.Black);
            b.WithClip(1, 0, 4, 1, c => c.WithOpacity(.5f, d => d.WithOpacity(.5f, e =>
            {
                Assert.AreEqual(.25f, e.Opacity);
                e.SetCell(0, 0, new Rune('X'), Color.White, Color.Black);
                e.SetCell(1, 0, new Rune('S'), indexed, terminal, TextAttributes.Bold);
                e.SetCellWithAlphaBlending(2, 0, new Rune('B'), Color.White, Red);
                e.DrawChar(new Rune('C'), 3, 0, Color.White, Red);
                e.DrawChar(glyphs, 1, 4, 0, Color.White, Red); // partial clip: skip entire glyph
            })));
            Assert.AreEqual(1f, b.Opacity);
            b.SetCell(-1, 0, new Rune('X'), Color.White, Color.Black);
            b.SetCell(5, 0, new Rune('\t'), Red, Blue);
            b.DrawChar(glyphs, 0, 0, 1, indexed, terminal, TextAttributes.Italic);
            b.DrawChar(glyphs, 1, 1, 1, indexed, terminal, TextAttributes.Italic);
            b.DrawChar(glyphs, 4, 11, 1, Color.White, Color.Black); // right buffer edge: skip glyph
            b.DrawTextFit("界ABC", 0, 2, 3, Color.White, ellipsis: true, attributes: TextAttributes.Underline);
            b.DrawTextFit("界ABC", 4, 2, 2, Color.White);
            b.DrawTextFit("界ABC", 7, 2, 1, Color.White);
            b.DrawTextFit("This would overwrite", 0, 0, 0, Color.White, ellipsis: true);
            b.DrawTextFit("OK", 9, 2, 3, Color.White, ellipsis: true);
        });
        Assert.AreEqual(" SBC  ", frame.GetText(0, 0, 6));
        Assert.AreEqual(new Cell("S", indexed, terminal, TextAttributes.Bold, false), frame[1, 0]);
        Assert.AreEqual(frame[2, 0].Background, frame[3, 0].Background);
        Assert.IsTrue(frame[3, 0].Background.Red is >= 63 and <= 64);
        Assert.AreEqual(Blue, frame[5, 0].Background);
        Assert.AreEqual("e\u0301界", frame.GetText(0, 1, 3));
        Assert.IsTrue(frame[2, 1].IsContinuation);
        Assert.AreEqual(" ", frame[11, 1].Text);
        Assert.AreEqual("界… 界   OK ", frame.GetText(0, 2, 12));
        Assert.AreEqual(TextAttributes.Underline, frame[2, 2].Attributes);

        var lines = harness.Buffer.GetSpanLines();
        Assert.AreEqual(3, lines.Count);
        Assert.AreEqual(new CellSpan("e\u0301界", 3, indexed, terminal, TextAttributes.Italic), lines[1][0]);
        Assert.AreEqual(9, lines[1][1].Width);
        harness.Buffer.Clear(Color.Black);
        Assert.AreEqual("e\u0301界", lines[1][0].Text);
        harness.Draw(b => b.DrawChar(glyphs, 1, 0, 1, Color.White, Color.Black));
        glyphs.Dispose();
        Assert.AreEqual("界", harness.CaptureFrame().GetText(0, 1, 2));
    }

    [TestMethod]
    public void GridPixelsAndGrayscaleDrawThroughNativeNarrowClips()
    {
        using BufferHarness harness = new(9, 5);
        byte[] packed = PackedRow('P', 'X');
        // Show that recording/direct drawing accept unaligned byte storage without changing channel order.
        byte[] unaligned = new byte[packed.Length + 1];
        packed.CopyTo(unaligned, 1);
        FrameSnapshot frame = harness.Draw(b =>
        {
            b.Clear(Color.Black);
            b.DrawGrid([0, 3, 6], [0, 2, 4], Color.White, Color.Transparent);
            b.DrawGrid([6, 8], [0, 2], Color.White, Color.Black, borderStyle: BorderStyle.Rounded);
            b.WithClip(1, 1, 1, 1, c => c.DrawPackedBuffer(unaligned.AsSpan(1), 1, 1, 2, 1));
            b.DrawSupersampleBuffer([255, 0, 0, 255], 7, 1, SupersampleFormat.Rgba8Unorm, 4);
            b.DrawSupersampleBuffer([255, 0, 0, 255], 7, 2, SupersampleFormat.Bgra8Unorm, 4);
            b.DrawGrayscaleBuffer([0, 1], 1, 3, 2, 1, Red, Blue);
            b.DrawGrayscaleBuffer([1, 1, float.NaN, 1, 1, float.NaN, float.NaN, float.NaN, float.NaN],
                4, 3, 3, 3, supersampled: true); // incomplete final row/column ignored
        });
        Assert.AreEqual("┌──┬──╭─╮", frame.GetText(0, 0, 9));
        Assert.AreEqual("┼", frame[3, 2].Text);
        Assert.AreEqual("└──┴──┘  ", frame.GetText(0, 4, 9));
        Assert.AreEqual(new Cell("P", Red, Blue, TextAttributes.None, false), frame[1, 1]);
        Assert.AreEqual(" ", frame[2, 1].Text);
        Assert.AreEqual(Red, frame[7, 1].Foreground);
        Assert.AreEqual(Blue, frame[7, 2].Foreground);
        Assert.AreEqual("▘", frame[7, 1].Text);
        Assert.AreEqual("▘", frame[7, 2].Text);
        Assert.AreEqual(" ", frame[1, 3].Text);
        Assert.AreEqual(new Cell("$", Red, Blue, TextAttributes.None, false), frame[2, 3]);
        Assert.AreEqual("$", frame[4, 3].Text);
        Assert.AreEqual(Color.White, frame[4, 3].Foreground);
        Assert.AreEqual(" ", frame[5, 3].Text);

        FrameSnapshot inner = harness.Draw(b =>
        {
            b.Clear(Color.Black);
            b.DrawGrid([0, 4, 8], [0, 2, 4], Color.White, Color.Black, drawOuter: false,
                borderCharacters: "+-+---####X".Select(c => new Rune(c)).ToArray());
        });
        Assert.AreEqual("    -    ", inner.GetText(0, 1, 9));
        Assert.AreEqual(" ---X----", inner.GetText(0, 2, 9));
    }

    [TestMethod]
    public void AlphaModeCompositionRegionsAndMatricesObserveExactNativeState()
    {
        using BufferHarness target = new(6, 2);
        using BufferHarness source = new(target.Owner, 4, 2);
        Color translucent = Color.Rgb(255, 0, 0, 128), indexed = Color.FromIndex(196);
        source.Draw(b =>
        {
            b.SetCell(1, 1, new Rune('X'), translucent, translucent);
            b.SetCell(2, 1, new Rune('I'), indexed, Color.DefaultBackground());
        });
        FrameSnapshot copy = target.Draw(b =>
        {
            b.Clear(Color.Black);
            b.Compose(source.Buffer, 0, 0, 1, 1, 1, 1);
            source.Buffer.SetRespectAlpha(true);
            b.Compose(source.Buffer, 1, 0, 1, 1, 1, 1);
            source.Buffer.SetRespectAlpha(false);
            b.Compose(source.Buffer, 2, 0, 1, 1, 2);
            b.Compose(source.Buffer, 4, 0, 1, 1, sourceHeight: 0);
        });
        Assert.AreEqual("XXXI  ", copy.GetText(0, 0, 6));
        Assert.AreEqual(translucent, copy[0, 0].Background);
        Assert.AreEqual(Color.Rgb(128, 0, 0), copy[1, 0].Background);
        Assert.AreEqual(translucent, copy[2, 0].Background);
        Assert.AreEqual(indexed, copy[3, 0].Foreground);
        Assert.AreEqual(Color.DefaultBackground(), copy[3, 0].Background);
        Assert.AreEqual(0, copy.Diff(target.Draw(b => b.ApplyColorMatrix(BlueFromAlpha, [], channel: ColorMatrixChannel.Background))).Count);

        FrameSnapshot masked = target.Draw(b => b.WithClip(0, 0, 1, 1, c => c.WithOpacity(0, d =>
            d.ApplyColorMatrix(BlueFromAlpha, [3, 0, 1, -1, 0, 1, float.NaN, 0, 1, 0, 0, float.NaN, 99],
                channel: ColorMatrixChannel.Background))));
        Assert.AreEqual(1, copy.Diff(masked).Count);
        Assert.AreEqual(Blue, masked[3, 0].Background);
        Assert.AreEqual(indexed, masked[3, 0].Foreground);
        FrameSnapshot uniform = target.Draw(b => b.ApplyColorMatrix(BlueFromAlpha, channel: ColorMatrixChannel.Foreground));
        Assert.AreEqual(Color.Rgb(255, 0, 255), uniform[3, 0].Foreground);
        Assert.AreEqual(Blue, uniform[3, 0].Background);
        Assert.AreEqual(Color.Rgb(255, 255, 255), uniform[5, 1].Foreground);
    }

    [TestMethod]
    public void RejectedDrawsLeaveCellsAndOwnerUsable()
    {
        using ResourceContext owner = new(new ResourceContextOptions { RenderCellsMax = 8 });
        using BufferHarness harness = new(owner, 4, 2);
        var b = harness.Buffer;
        FrameSnapshot before = harness.Draw(buffer => buffer.DrawText("keep", 0, 0, Color.White));
        Assert.ThrowsExactly<ArgumentException>(() => b.DrawGrid([0, 0], [0, 1], Color.White, Color.Black));
        Assert.ThrowsExactly<ArgumentException>(() => b.DrawGrid(new int[10], [0, 1], Color.White, Color.Black));
        Assert.ThrowsExactly<ArgumentException>(() => b.DrawGrid([0, 1], [0, 1], Color.White, Color.Black, borderCharacters: [new Rune('x')]));
        Rune[] wideGrid = Enumerable.Repeat(new Rune('界'), 11).ToArray();
        Assert.ThrowsExactly<NativeException>(() => b.DrawGrid([0, 1], [0, 1], Color.White, Color.Black, borderCharacters: wideGrid));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => b.SetCell(0, 0, new Rune('!'), new Color(0x100, 0, 0, 255), Color.Black));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => b.DrawChar(new Rune('!'), 0, 0, Red, Blue, (TextAttributes)256));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => b.DrawTextFit("a", 0, 0, -1, Color.White));
        Assert.ThrowsExactly<OverflowException>(() => b.DrawTextFit("a", int.MaxValue, 0, 1, Color.White));
        Assert.ThrowsExactly<ArgumentException>(() => b.DrawTextFit(new string('é', 32769), 0, 0, 1, Color.White));
        Assert.ThrowsExactly<ArgumentException>(() => b.DrawPackedBuffer(new byte[49], 0, 0, 1, 1));
        Assert.ThrowsExactly<OverflowException>(() => b.DrawPackedBuffer([], 0, 0, int.MaxValue, 1));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => b.DrawSupersampleBuffer([], 0, 0, SupersampleFormat.Rgba8Unorm, 3));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => b.DrawSupersampleBuffer([], 0, 0, (SupersampleFormat)2, 4));
        Assert.ThrowsExactly<ArgumentException>(() => b.DrawSupersampleBuffer(new byte[7], 0, 0, SupersampleFormat.Rgba8Unorm, 4));
        Assert.ThrowsExactly<ArgumentException>(() => b.DrawGrayscaleBuffer([1], 0, 0, 2, 1));
        Assert.ThrowsExactly<OverflowException>(() => b.DrawGrayscaleBuffer([], 0, 0, int.MaxValue, 2));
        Assert.ThrowsExactly<NativeException>(() => b.DrawGrayscaleBuffer([1, float.NaN], 0, 0, 2, 1));
        Assert.ThrowsExactly<ArgumentException>(() => b.ApplyColorMatrix([1]));
        Assert.ThrowsExactly<ArgumentException>(() => b.ApplyColorMatrix(BlueFromAlpha, new float[27]));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => b.ApplyColorMatrix(BlueFromAlpha, float.PositiveInfinity));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => b.ApplyColorMatrix(BlueFromAlpha, channel: (ColorMatrixChannel)0));

        using var text = b.EncodeUnicode("A");
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => b.DrawChar(text, 1, 0, 0, Red, Blue));
        using BufferHarness other = new(1, 1);
        using var foreign = other.Buffer.EncodeUnicode("z");
        Assert.ThrowsExactly<NativeHandleException>(() => b.DrawChar(foreign, 0, 0, 0, Red, Blue));
        text.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => b.DrawChar(text, 0, 0, 0, Red, Blue));

        // Only the visible region of a large source is preflighted. First prove atomic rejection
        // when two samples are visible, then show a narrower scissor skips the invalid one.
        const int sourceWidth = 513;
        byte[] row = new byte[48 * sourceWidth];
        PackedRow('Y', 'X').CopyTo(row, 48 * (sourceWidth - 2));
        MemoryMarshal.Cast<byte, float>(row.AsSpan())[^12] = float.NaN;
        int x = 2 - sourceWidth;
        Assert.ThrowsExactly<NativeException>(() => b.DrawPackedBuffer(row, x, 0, sourceWidth, 1));
        Assert.AreEqual(0, before.Diff(harness.CaptureFrame()).Count);
        FrameSnapshot clipped = harness.Draw(buffer => buffer.WithClip(0, 0, 1, 1, c => c.DrawPackedBuffer(row, x, 0, sourceWidth, 1)));
        Assert.AreEqual("Yeep", clipped.GetText(0, 0, 4));
        FrameSnapshot gray = harness.Draw(buffer => buffer.WithClip(0, 1, 1, 1,
            c => c.DrawGrayscaleBuffer([1, float.NaN], 0, 1, 2, 1)));
        Assert.AreEqual("$   ", gray.GetText(0, 1, 4));
        b.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => b.DrawTextFit("", 0, 0, 0, Red));
    }

    internal static byte[] PackedRow(params char[] characters)
    {
        byte[] result = new byte[48 * characters.Length];
        for (int i = 0; i < characters.Length; i++)
        {
            Span<byte> cell = result.AsSpan(i * 48, 48);
            ReadOnlySpan<float> channels = [0, 0, 1, 1, 1, 0, 0, 1]; // BG blue, FG red
            MemoryMarshal.AsBytes(channels).CopyTo(cell);
            MemoryMarshal.Write(cell[32..], (uint)characters[i]);
            cell[36..].Fill(0xab); // ignored padding
        }
        return result;
    }
}
