using Bbt.OpenTui.Tests.Harness;
using Bbt.OpenTui.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bbt.OpenTui.Tests.Text;

[TestClass]
public sealed class TextTests
{
    [TestMethod]
    public void RetainedTextBytesSurviveCompactingCollections()
    {
        using TextBuffer text = new();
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

        for (int i = 0; i < 255; i++)
            text.Append("a");

        Assert.ThrowsExactly<InvalidOperationException>(() => text.Append("overflow"));
        Assert.AreEqual(new string('a', 255), text.Text);
    }

    [TestMethod]
    public void StyledWrappedTextSelectionAndViewport()
    {
        using TextBuffer text = new() { Text = "hello world" };
        text.SetStyle(Color.White, Color.Black, TextAttributes.Italic);
        using TextBufferView view = text.CreateView();
        view.SetWrapMode(WrapMode.Word);
        view.SetViewport(0, 0, 6, 3);

        Assert.AreEqual(2, view.VirtualLineCount);

        using BufferHarness h = new(6, 3);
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
        using EditBuffer edit = new() { Text = "a界b\nsecond" };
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
        using EditBuffer edit = new() { Text = "Hello" };
        edit.Dispose();

        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = edit.Text);
        Assert.ThrowsExactly<ObjectDisposedException>(() => edit.SetStyle(Color.White, Color.Black));
    }

    [TestMethod]
    public void EditsUndoRedoAndNativeEditorRendering()
    {
        using EditBuffer edit = new() { Text = "Hello" };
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

        using BufferHarness h = new(6, 3);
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
}
