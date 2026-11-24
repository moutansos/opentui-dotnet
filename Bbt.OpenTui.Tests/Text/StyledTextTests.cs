using System.Text;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Tests.Text;

[TestClass]
public sealed class StyledTextTests
{
    private static CellFrame Draw(TextBufferView view, int width = 12, int height = 4)
    {
        using OptimizedBuffer buffer = new(view.ResourceContext, width, height);
        buffer.Clear(Color.Black);
        view.Draw(buffer);
        return buffer.Capture();
    }

    [TestMethod]
    public void RegistryFlatteningAndReplacementPreserveLiveViewEllipses()
    {
        using ResourceContext owner = new();
        using TextBuffer text = new(owner);
        using TextBufferView view = text.CreateView();
        for (int i = 0; i < 700; i++) text.Append("x");
        Assert.AreEqual(new string('x', 700), text.Text);
        view.SetViewport(0, 0, 6, 1);
        view.SetTruncate(true);
        Assert.AreEqual("x...xx", Draw(view).GetText(0, 0, 6));
        text.SetStyledText(new(new StyledChunk("styled after append")));
        Assert.AreEqual("styled after append", text.Text);
        using TextBuffer reusable = new(owner) { Text = "seed" };
        using TextBufferView reusableView = reusable.CreateView();
        for (int i = 0; i < 300; i++) reusable.Text = "abcdefghij";
        reusableView.SetViewport(0, 0, 6, 1);
        reusableView.SetTruncate(true);
        Assert.AreEqual("a...ij", Draw(reusableView).GetText(0, 0, 6));
        Assert.AreEqual(0u, text.Utf16ToDisplayOffset(0));
        reusable.Text = "";
        Assert.AreEqual(0u, reusable.Utf16ToDisplayOffset(0));
        Assert.AreEqual(0, reusable.DisplayOffsetToUtf16(0));
    }

    [TestMethod]
    public void StyledChunksCopyUnicodeColorsAttributesAndLinksAndReplaceWithoutRegistryExhaustion()
    {
        using ResourceContext owner = new();
        using TextBuffer text = new(owner);
        using TextBufferView view = text.CreateView();
        view.SetWrapMode(WrapMode.Character);
        view.SetViewport(0, 0, 6, 4);
        for (int i = 0; i < 300; i++)
        {
            text.Append("old copied bytes");
            text.SetStyledText(new(new StyledChunk("a界", new(Color.Rgb(255, 0, 0), Attributes: TextAttributes.Bold)),
                new StyledChunk("e\u0301👩‍💻bc", new(Color.Rgb(0, 255, 0), Color.Black, TextAttributes.Italic, "https://example.com"))));
        }
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        Assert.AreEqual("a界e\u0301👩‍💻bc", text.Text);
        Assert.AreEqual(Encoding.UTF8.GetByteCount(text.Text), text.ByteSize);
        Assert.AreEqual(8u, text.DisplayLength);
        CellFrame frame = Draw(view);
        Assert.AreEqual("a界e\u0301👩‍💻", frame.GetText(0, 0, 6));
        Assert.AreEqual("bc", frame.GetText(0, 1, 2));
        Assert.AreEqual(Color.Rgb(255, 0, 0), frame[1, 0].Foreground);
        Assert.AreEqual(TextAttributes.Bold, frame[1, 0].Attributes);
        Assert.AreEqual(Color.Rgb(0, 255, 0), frame[3, 0].Foreground);
        Assert.AreEqual(TextAttributes.Italic, frame[3, 0].Attributes & (TextAttributes)255);
        Assert.AreNotEqual(0u, (uint)frame[3, 0].Attributes & ~255u, "Native hyperlink metadata survives the temporary input arrays");
        string url = owner.GetLinkUrl(frame[3, 0].LinkId);
        Assert.AreEqual("https://example.com", url);
        Assert.IsTrue(text.GetLineHighlights(0).Any(highlight => (highlight.StyleId & 0x80000000u) != 0 && highlight.Priority == 1));
        text.SetStyledText(new());
        Assert.AreEqual("", text.Text, "A zero-chunk replacement clears the native document");
        Assert.AreEqual("https://example.com", url, "The copied URL survives link retirement");
        Assert.ThrowsExactly<NativeException>(() => owner.GetLinkUrl(frame[3, 0].LinkId));
        text.SetStyledText(new(new StyledChunk("")));
        Assert.AreEqual("", text.Text);
        text.Text = "plain";
        Assert.AreEqual("plain", Draw(view).GetText(0, 0, 5));
        Assert.AreEqual(TextAttributes.None, Draw(view)[0, 0].Attributes);
        text.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => view.GetLineInfo());
        Assert.ThrowsExactly<ObjectDisposedException>(() => text.SetStyledText(new()));
    }

    [TestMethod]
    public void SharedHighlightsHaveTableOwnershipAndNativeColumnConventions()
    {
        using ResourceContext owner = new();
        using SyntaxStyle styles = new(owner);
        using TextBuffer text = new(owner) { Text = "a界\nbc" };
        text.SetStyle(Color.White, Color.Black);
        using TextBufferView view = text.CreateView();
        view.SetViewport(0, 0, 8, 3);
        TextHighlightStyle style = styles.Register("accent", new(Color.Rgb(255, 0, 0), Attributes: TextAttributes.Underline));
        text.SetSyntaxStyle(styles);
        text.AddHighlight(1, 4, style, reference: 42); // 界 and b, excluding the newline.
        CellFrame frame = Draw(view);
        Assert.AreEqual(Color.Rgb(255, 0, 0), frame[1, 0].Foreground);
        Assert.AreEqual(Color.Rgb(255, 0, 0), frame[0, 1].Foreground);
        Assert.AreEqual(Color.White, frame[1, 1].Foreground);
        text.RemoveHighlights(42);
        Assert.AreEqual(Color.White, Draw(view)[0, 1].Foreground);
        text.AddHighlight(0, 1, style);
        text.ClearHighlights();
        Assert.AreEqual(Color.White, Draw(view)[0, 0].Foreground);
        using TextBuffer other = new(owner) { Text = "a" };
        Assert.ThrowsExactly<ArgumentException>(() => other.AddHighlight(0, 1, style));
        other.SetSyntaxStyle(styles);
        other.AddHighlight(0, 1, style);
        Assert.AreEqual(style.Id, other.GetLineHighlights(0).Single().StyleId);
        Assert.AreEqual("界", text.GetTextRange(2, 3), "Native range includes the cluster when starting inside its width");
        Assert.AreEqual("\nb", text.GetTextRange(3, 5), "Range offsets count newlines, unlike highlight offsets");
        Assert.AreEqual(2, text.DisplayOffsetToUtf16(2), "Inside 界 rounds forward to its UTF-16 end");
        Assert.AreEqual(3u, text.Utf16ToDisplayOffset(2), "The reverse conversion returns the real end column, not a partial wide cell");
        Assert.AreEqual(4u, text.Utf16ToDisplayOffset(3));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => text.DisplayOffsetToUtf16(99));
        text.Text = "new";
        text.AddHighlight(0, 1, style);
        Assert.AreEqual(Color.Rgb(255, 0, 0), Draw(view)[0, 0].Foreground, "Registry tokens survive replacement");
    }

    [TestMethod]
    public void NativeTruncationTabsAndCopiedLineInformation()
    {
        using ResourceContext owner = new();
        using TextBuffer text = new(owner) { Text = "abcdefghij\n界b" };
        using TextBufferView view = text.CreateView();
        view.SetWrapMode(WrapMode.Character);
        view.SetViewport(0, 1, 4, 2);
        IReadOnlyList<TextLineInfo> snapshot = view.GetLogicalLineInfo();
        Assert.AreEqual(4, snapshot.Count);
        Assert.AreEqual(new TextLineInfo(0, 4, 0, 0), snapshot[0]);
        Assert.AreEqual(new TextLineInfo(4, 4, 0, 1), snapshot[1]);
        Assert.AreEqual(new TextLineInfo(11, 3, 1, 0), snapshot[3]);
        Assert.AreEqual(snapshot[1], view.GetLineInfo()[0]);
        view.SetWrapMode(WrapMode.None);
        view.SetViewport(0, 0, 6, 2);
        view.SetTruncate(true);
        Assert.AreEqual("a...ij", Draw(view).GetText(0, 0, 6));
        text.Text = "a\tb";
        text.TabWidth = 3;
        Assert.AreEqual((byte)4, text.TabWidth);
        view.SetTruncate(false);
        view.SetTabIndicator(new Rune('→'));
        view.SetTabIndicatorColor(Color.Rgb(255, 0, 0));
        view.SetViewport(0, 0, 12, 1);
        CellFrame frame = Draw(view);
        Assert.AreEqual("a→   b", frame.GetText(0, 0, 6));
        Assert.AreEqual(Color.Rgb(255, 0, 0), frame[1, 0].Foreground);
        text.Dispose();
        Assert.AreEqual(new TextLineInfo(4, 4, 0, 1), snapshot[1], "Line arrays are owned copies");
    }

    [TestMethod]
    public void StringByteAndGraphemeBoundariesNeverPretendToBeDisplayColumns()
    {
        const string value = "a界e\u0301👩‍💻";
        Assert.AreEqual(4, TextCoordinates.Utf16ToUtf8(value, 2));
        Assert.AreEqual(2, TextCoordinates.Utf8ToUtf16(value, 4));
        Assert.AreEqual(4, TextCoordinates.GraphemeToUtf16(value, 3));
        Assert.AreEqual(3, TextCoordinates.Utf16ToGrapheme(value, 4));
        Assert.AreEqual(value.Length, TextCoordinates.GraphemeToUtf16(value, 4));
        Assert.ThrowsExactly<ArgumentException>(() => TextCoordinates.Utf16ToGrapheme(value, 3));
        Assert.ThrowsExactly<EncoderFallbackException>(() => TextCoordinates.Utf16ToUtf8(value, 5));
        Assert.ThrowsExactly<DecoderFallbackException>(() => TextCoordinates.Utf8ToUtf16(value, 2));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => TextCoordinates.GraphemeToUtf16(value, 5));
        Assert.ThrowsExactly<EncoderFallbackException>(() => new StyledText(new StyledChunk("\ud800")));
        StyledChunk[] chunks = [new("original")];
        StyledText immutable = new(chunks);
        chunks[0] = new("changed");
        Assert.AreEqual("original", immutable.ToString());
        using ResourceContext owner = new();
        using TextBuffer text = new(owner) { Text = value };
        Assert.AreEqual(3u, text.Utf16ToDisplayOffset(2), "CJK display columns come from native, not UTF-16 or grapheme counts");
        Assert.ThrowsExactly<ArgumentException>(() => text.Utf16ToDisplayOffset(3));
        Assert.AreEqual(value.Length, text.DisplayOffsetToUtf16(text.DisplayLength));
    }

    [TestMethod]
    public void ZeroWidthBoundariesCollapseWithoutRejectingDocumentEndsOrSplittingVisibleClusters()
    {
        using ResourceContext owner = new();
        foreach (string value in new[] { "\u200b", "\u0301", "\u200b\u200b", "\u0301\u0301" })
        {
            using TextBuffer text = new(owner) { Text = value };
            Assert.AreEqual(0u, text.DisplayLength);
            Assert.AreEqual(0u, text.Utf16ToDisplayOffset(0));
            Assert.AreEqual(0u, text.Utf16ToDisplayOffset(value.Length));
            Assert.AreEqual(value.Length, text.DisplayOffsetToUtf16(0), "Reverse conversion biases the end for zero-width positions");
        }
        foreach (string value in new[] { "a\u200bb", "\u200bab", "ab\u200b" })
        {
            using TextBuffer text = new(owner) { Text = value };
            int[] starts = System.Globalization.StringInfo.ParseCombiningCharacters(value);
            foreach (int index in starts)
                Assert.IsTrue(text.Utf16ToDisplayOffset(index) <= text.DisplayLength);
            Assert.AreEqual(2u, text.Utf16ToDisplayOffset(value.Length));
        }
        using TextBuffer combined = new(owner) { Text = "e\u0301x" };
        Assert.ThrowsExactly<ArgumentException>(() => combined.Utf16ToDisplayOffset(1));
        using TextBuffer lines = new(owner) { TabWidth = 4, Text = "\u200b\na\t\u200bb\u200b" };
        Assert.AreEqual(0u, lines.Utf16ToDisplayOffset(1));
        Assert.AreEqual(1u, lines.Utf16ToDisplayOffset(2));
        Assert.AreEqual(6u, lines.Utf16ToDisplayOffset(5));
        Assert.AreEqual(2, lines.DisplayOffsetToUtf16(1));
        Assert.AreEqual(5, lines.DisplayOffsetToUtf16(6));
        Assert.AreEqual(lines.Text.Length, lines.DisplayOffsetToUtf16(7));
    }

    [TestMethod]
    public void RepeatedLargePlainReplacementReclaimsNativeRopeMemoryWithALiveView()
    {
        using ResourceContext owner = new();
        using TextBuffer text = new(owner);
        using TextBufferView view = text.CreateView();
        string value = string.Concat(Enumerable.Repeat("abcdefghij\n", 1000));
        for (int i = 0; i < 100; i++) text.Text = value;
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        using System.Diagnostics.Process process = System.Diagnostics.Process.GetCurrentProcess();
        process.Refresh();
        long before = process.WorkingSet64;
        for (int i = 0; i < 1000; i++) text.Text = value;
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        process.Refresh();
        Assert.IsLessThan(128L * 1024 * 1024, process.WorkingSet64 - before,
            "Native rope memory must stay bounded; Clear + Append grew roughly 650 MB per 1000 replacements");
        Assert.AreEqual(value, text.Text);
        view.SetViewport(0, 0, 6, 1);
        view.SetTruncate(true);
        Assert.AreEqual("a...ij", Draw(view).GetText(0, 0, 6));
    }

    [TestMethod]
    public void EmptyReplacementsClearHighlightsAndKeepTheViewUsable()
    {
        using ResourceContext owner = new();
        using SyntaxStyle styles = new(owner);
        using TextBuffer text = new(owner);
        text.SetStyle(Color.White, Color.Black);
        using TextBufferView view = text.CreateView();
        view.SetViewport(0, 0, 6, 1);
        Color red = Color.Rgb(255, 0, 0);
        TextHighlightStyle accent = styles.Register("accent", new(red));
        text.SetSyntaxStyle(styles);

        // The isolated native TextVerifier probe covers retention, not the managed runtime's RSS.
        (string Name, Action Replace)[] replacements =
        [
            ("empty plain text", () => text.Text = ""),
            ("Clear()", text.Clear),
            ("zero styled chunks", () => text.SetStyledText(new())),
            ("one empty styled chunk", () => text.SetStyledText(new(new StyledChunk("")))),
        ];
        foreach (var (name, replace) in replacements)
        {
            view.SetTruncate(false);
            text.Text = "seed";
            text.AddHighlight(0, 4, accent);
            Assert.AreEqual(1u, text.HighlightCount, name);
            Assert.AreEqual(red, Draw(view)[0, 0].Foreground, name);

            replace();
            Assert.AreEqual("", text.Text, name);
            Assert.AreEqual(0u, text.HighlightCount, name);
            Assert.IsEmpty(text.GetLineHighlights(0), name);
            Assert.AreEqual("      ", Draw(view).GetText(0, 0, 6), name);

            text.Append("abcdefghij");
            view.SetTruncate(true);
            CellFrame frame = Draw(view);
            Assert.AreEqual("a...ij", frame.GetText(0, 0, 6), name);
            Assert.AreEqual(Color.White, frame[0, 0].Foreground, name);
        }
    }
}
