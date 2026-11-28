using Bbt.OpenTui.Tests.Harness;
using Bbt.OpenTui.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bbt.OpenTui.Tests.Text;

[TestClass]
public sealed class TextTests
{
    [TestMethod]
    public void NativeTextRangeAndHistoryWrappersUseDisplayColumnsAndWholeGraphemes()
    {
        using ResourceContext owner = new();
        using EditBuffer buffer = new(owner);
        buffer.Text = "a界e\u0301👩‍💻";
        Assert.AreEqual("界", buffer.GetTextRange(1, 3));
        Assert.AreEqual("界", buffer.GetTextRange(1, 2), "End includes a grapheme starting before it");
        Assert.AreEqual("界", buffer.GetTextRange(2, 3), "A range starting inside a wide cluster includes it whole");
        Assert.AreEqual("e\u0301👩‍💻", buffer.GetTextRange(3, uint.MaxValue));
        Assert.AreEqual("", buffer.GetTextRange(0, 0));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => buffer.GetTextRange(3, 1));
        buffer.GotoLine(uint.MaxValue);
        buffer.Insert("!");
        Assert.IsTrue(buffer.CanUndo);
        LogicalCursor caret = buffer.CursorPosition;
        buffer.ClearHistory();
        Assert.IsFalse(buffer.CanUndo);
        Assert.IsFalse(buffer.CanRedo);
        Assert.AreEqual(caret, buffer.CursorPosition);
        buffer.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => buffer.GetTextRange(0, 1));
        Assert.ThrowsExactly<ObjectDisposedException>(buffer.ClearHistory);
    }

    [TestMethod]
    public void NativeEditBufferReplacementSurvivesCollectionsAndHundredsOfUpdates()
    {
        using ResourceContext owner = new();
        using EditBuffer buffer = new(owner);
        using EditorView view = buffer.CreateView(12, 2);
        for (int i = 0; i < 400; i++)
        {
            buffer.Text = $"{i}界\n👩‍💻";
            if (i % 50 == 0) GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            Assert.AreEqual($"{i}界\n👩‍💻", buffer.Text);
            Assert.IsFalse(buffer.CanUndo);
            buffer.GotoLine(uint.MaxValue);
            buffer.Insert("!");
            buffer.Undo();
            Assert.AreEqual($"{i}界\n👩‍💻", buffer.Text);
        }
        buffer.Text = "";
        Assert.AreEqual("", buffer.Text);
        buffer.Insert("new");
        Assert.AreEqual("new", buffer.Text);
        buffer.Undo();
        Assert.AreEqual("", buffer.Text);
        _ = view.VisualCursor;
    }

    [TestMethod]
    public void CopiedTextBytesSurviveCompactingCollections()
    {
        using ResourceContext owner = new();
        using TextBuffer text = new(owner);
        string expected = new string('a', 4096) + "e\u0301界";
        text.Append(expected);

        Assert.AreEqual(System.Text.Encoding.UTF8.GetByteCount(expected), text.ByteSize);

        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);

        for (int i = 0; i < 256; i++)
        {
            byte[] overwrite = new byte[8192];
            Array.Fill(overwrite, (byte)'X');
            GC.KeepAlive(overwrite);
        }

        Assert.AreEqual(expected, text.Text);

        for (int i = 0; i < 300; i++)
            text.Text = "replacement";

        Assert.AreEqual("replacement", text.Text);

        text.Text = "";

        for (int i = 0; i < 700; i++)
            text.Append("a");

        Assert.AreEqual(new string('a', 700), text.Text);
    }

    [TestMethod]
    public void StyledWrappedTextSelectionAndViewport()
    {
        using ResourceContext owner = new();
        using TextBuffer text = new(owner) { Text = "hello world" };
        text.SetStyle(Color.White, Color.Black, TextAttributes.Italic);
        using TextBufferView view = text.CreateView();
        view.SetWrapMode(WrapMode.Word);
        view.SetViewport(0, 0, 6, 3);

        Assert.AreEqual(2, view.VirtualLineCount);

        using BufferHarness h = new(owner, 6, 3);
        FrameSnapshot frame = h.Draw(b =>
        {
            b.Clear(Color.Black);
            view.Draw(b);
        });

        Assert.AreEqual("hello", frame.GetText(0, 0, 5));
        Assert.AreEqual("world", frame.GetText(0, 1, 5));
        Assert.AreEqual(TextAttributes.Italic, frame[0, 0].Attributes);

        view.Select(0, 5, Color.White, Color.Black);
        frame = h.Draw(b =>
        {
            b.Clear(Color.Black);
            view.Draw(b);
        });

        Assert.AreEqual(Color.White, frame[0, 0].Background);

        view.ClearSelection();
        view.SetViewport(0, 1, 6, 2);
        frame = h.Draw(b =>
        {
            b.Clear(Color.Black);
            view.Draw(b);
        });

        Assert.AreEqual("world", frame.GetText(0, 0, 5));

        text.Dispose();

        Assert.ThrowsExactly<ObjectDisposedException>(() => view.Draw(h.Buffer));
    }

    [TestMethod]
    public void CursorMovementStepsOverGraphemesNotColumns()
    {
        using ResourceContext owner = new();
        using EditBuffer edit = new(owner) { Text = "a界b\nsecond" };
        edit.Cursor = (0, 0);

        edit.MoveRight();
        Assert.AreEqual((0u, 1u), edit.Cursor);
        edit.MoveRight();
        Assert.AreEqual((0u, 3u), edit.Cursor, "a wide cluster is one step, not one column");
        edit.MoveLeft();
        Assert.AreEqual((0u, 1u), edit.Cursor);
        edit.MoveDown();
        Assert.AreEqual(1u, edit.Cursor.Row);
        edit.MoveUp();
        Assert.AreEqual(0u, edit.Cursor.Row);
        edit.Cursor = (0, 0);
        edit.NewLine();
        Assert.AreEqual("\na界b\nsecond", edit.Text);
    }

    [TestMethod]
    public void DisposedEditorRejectsTextAndStyleAccess()
    {
        using ResourceContext owner = new();
        using EditBuffer edit = new(owner) { Text = "Hello" };
        edit.Dispose();

        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = edit.Text);
        Assert.ThrowsExactly<ObjectDisposedException>(() => edit.SetStyle(Color.White, Color.Black));
    }

    [TestMethod]
    public void EditsUndoRedoAndNativeEditorRendering()
    {
        using ResourceContext owner = new();
        using EditBuffer edit = new(owner) { Text = "Hello" };
        edit.SetStyle(Color.White, Color.Black);
        edit.Cursor = (0, 5);
        edit.Insert(" 世界");

        Assert.AreEqual("Hello 世界", edit.Text);
        Assert.IsTrue(edit.CanUndo);

        edit.Undo();

        Assert.AreEqual("Hello", edit.Text);
        Assert.IsTrue(edit.CanRedo);

        edit.Redo();

        Assert.AreEqual("Hello 世界", edit.Text);

        using EditorView view = edit.CreateView(6, 3);
        view.SetWrapMode(WrapMode.Word);

        using BufferHarness h = new(owner, 6, 3);
        FrameSnapshot frame = h.Draw(b =>
        {
            b.Clear(Color.Black);
            view.Draw(b);
        });

        StringAssert.Contains(frame.ToPlainText(), "世界");

        view.Select(0, 5, Color.White, Color.Black);
        view.DeleteSelection();

        Assert.AreEqual(" 世界", edit.Text);

        edit.Dispose();

        Assert.ThrowsExactly<ObjectDisposedException>(() => view.Draw(h.Buffer));
    }

    [TestMethod]
    public void LogicalAndVisualPositionsMapWideAndWrappedText()
    {
        using ResourceContext owner = new();
        using EditBuffer edit = new(owner) { Text = "a界b wraps here" };
        edit.Cursor = (0, 0);
        edit.MoveRight();
        edit.MoveRight();

        LogicalCursor logical = edit.CursorPosition;
        Assert.AreEqual(new LogicalCursor(0, 3, 3), logical, "界 is two columns and one grapheme");
        Assert.AreEqual(new LogicalCursor(0, 15, 15), edit.EndOfLine, "End of line spans the whole unwrapped line");
        Assert.IsTrue(edit.TryOffsetToPosition(3, out LogicalCursor mapped));
        Assert.AreEqual(logical, mapped);
        Assert.AreEqual(3u, edit.PositionToOffset(0, 3));
        Assert.IsFalse(edit.TryOffsetToPosition(10_000, out _));
        Assert.AreEqual(0u, edit.PositionToOffset(9, 9), "A position outside the buffer is not an offset");

        using EditorView view = edit.CreateView(6, 2);
        view.SetWrapMode(WrapMode.Word);
        view.SetScrollMargin(0);

        Assert.AreEqual(new EditorViewport(0, 0, 6, 2), view.Viewport);
        Assert.AreEqual(2, view.VirtualLineCount);
        Assert.AreEqual(3, view.TotalVirtualLineCount);
        Assert.AreEqual(3u, view.Measure(6, 0).LineCount);
        Assert.AreEqual(15u, view.Measure(0, 0).MaximumWidth, "Width zero measures the unwrapped line, counting 界 as two columns");

        VisualCursor visual = view.VisualCursor;
        Assert.AreEqual(0u, visual.VisualRow);
        Assert.AreEqual(3u, visual.VisualColumn);
        Assert.AreEqual(logical.Row, visual.LogicalRow);
        Assert.AreEqual(logical.Column, visual.LogicalColumn);

        edit.SetCursorByOffset(4);
        view.MoveDownVisual();
        visual = view.VisualCursor;
        Assert.AreEqual(1u, visual.VisualRow, "The next wrapped line is still inside the viewport");
        Assert.AreEqual(0u, visual.LogicalRow);
        Assert.IsTrue(visual.LogicalColumn > logical.Column, "The caret advances into the wrapped part of the line");

        edit.Cursor = (0, 0);
        view.MoveDownVisual();
        view.MoveDownVisual();
        view.GotoVisualLineEnd();
        visual = view.VisualCursor;
        Assert.AreEqual(1u, visual.VisualRow, "Scrolling keeps the caret on the last visible row");
        Assert.AreEqual(1, view.Viewport?.Y);
        Assert.AreEqual(2, view.VirtualLineCount);
        Assert.AreEqual(3, view.TotalVirtualLineCount);

        Assert.AreEqual(visual.LogicalRow, view.VisualLineEnd.LogicalRow);
        Assert.AreEqual(0u, view.VisualLineStart.VisualColumn);
    }
}
