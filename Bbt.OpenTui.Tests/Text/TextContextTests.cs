using System.Runtime.CompilerServices;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;
using Bbt.OpenTui.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Tests.Text;

[TestClass]
public sealed unsafe class TextContextTests
{
    [TestMethod]
    public void FileAndEditReplacementKeepNativeNewlinesCoordinatesAndHistory()
    {
        using ResourceContext owner = new();
        using TextBuffer document = new(owner);
        using EditBuffer edit = new(owner) { TabWidth = 3 };
        using EditorView view = edit.CreateView(5, 2);
        view.SetWrapMode(WrapMode.Character);
        string path = Path.Combine(Path.GetTempPath(), $"opentui-text-{Guid.NewGuid():N}.txt");
        const string source = "a界\r\nb\tc\r終";
        const string normalized = "a界\nb\tc\n終";
        try
        {
            File.WriteAllText(path, source);
            document.LoadFile(path);
            Assert.AreEqual(normalized, document.Text);
            File.WriteAllBytes(path, [0xff]);
            Assert.ThrowsExactly<NativeException>(() => document.LoadFile(path));
            Assert.AreEqual(normalized, document.Text, "Invalid source bytes cannot replace an accepted document");
        }
        finally { File.Delete(path); }

        for (int i = 0; i < 610; i++) edit.Text = i % 2 == 0 ? "another" : source;
        Assert.AreEqual(normalized, edit.Text);
        Assert.AreEqual(3u, edit.LineCount);
        Assert.AreEqual(4u, edit.GetLineStartOffset(1));
        Assert.AreEqual(11u, edit.GetLineStartOffset(2));
        Assert.AreEqual(0u, edit.GetLineStartOffset(99));
        Assert.AreEqual("界\nb", edit.GetTextRangeByCoords(0, 2, 1, 1));
        Assert.AreEqual("界\nb", edit.GetTextRange(2, 5));
        Assert.AreEqual(edit.DocumentLength, edit.MeasureText(source));
        Assert.AreEqual(0u, view.CursorOffset);
        Assert.IsFalse(edit.CanUndo);

        edit.Cursor = (1, 0);
        edit.ReplaceText("new");
        Assert.AreEqual("new", edit.Text);
        Assert.AreEqual(0u, view.CursorOffset);
        edit.Undo();
        Assert.AreEqual(normalized, edit.Text);
        Assert.AreEqual(4u, view.CursorOffset);
        edit.Redo();
        Assert.AreEqual("new", edit.Text);

        // Checked editors render control notation; standalone text is not an edit-width proxy.
        edit.Text = "x\u0001\u0080";
        Assert.AreEqual("x\u0001\u0080", edit.Text);
        Assert.AreEqual(7u, edit.DocumentLength);
        Assert.AreEqual(7u, edit.MeasureText(edit.Text));
    }

    [TestMethod]
    public void PlainReplacementClearsNativeHighlightQueriesAndPaintImmediately()
    {
        using ResourceContext owner = new();
        using SyntaxStyle styles = new(owner);
        using TextBuffer text = new(owner) { Text = "before\nother" };
        using TextBufferView view = text.CreateView();
        using OptimizedBuffer surface = new(owner, 8, 2);
        view.SetViewport(0, 0, 8, 2);
        text.SetStyle(Color.White, Color.Black);
        text.SetSyntaxStyle(styles);
        Color accent = Color.Rgb(255, 0, 0);
        TextHighlightStyle token = styles.Register("accent", new(accent));
        text.AddLineHighlight(0, 0, 1, token, reference: 51);
        text.AddLineHighlight(1, 0, 1, token, reference: 52);
        Assert.AreEqual(accent, Paint(surface, view.Draw)[0, 0].Foreground);

        text.Text = "after\nsecond";
        CellFrame replaced = Paint(surface, view.Draw);
        Assert.AreEqual("after", replaced.GetText(0, 0, 5));
        Assert.AreEqual(Color.White, replaced[0, 0].Foreground, "Plain replacement must not paint an old highlight on a surviving row");
        Assert.AreEqual(Color.White, replaced[0, 1].Foreground);
        Assert.AreEqual(0u, text.HighlightCount);
        Assert.IsEmpty(text.GetLineHighlights(0));
        Assert.IsEmpty(text.GetLineHighlights(1));

        text.AddLineHighlight(0, 0, 1, token);
        text.Text = "after\nsecond";
        Assert.IsEmpty(text.GetLineHighlights(0), "Replacing with identical bytes still clears highlights");
        Assert.AreEqual(Color.White, Paint(surface, view.Draw)[0, 0].Foreground);
    }

    [TestMethod]
    public void LoadFileClearsHighlightsOnlyAfterAcceptedReplacement()
    {
        using ResourceContext owner = new();
        using SyntaxStyle styles = new(owner);
        using TextBuffer text = new(owner) { Text = "original" };
        using TextBufferView view = text.CreateView();
        using OptimizedBuffer surface = new(owner, 8, 2);
        text.SetStyle(Color.White, Color.Black);
        text.SetSyntaxStyle(styles);
        Color accent = Color.Rgb(255, 0, 0);
        TextHighlightStyle token = styles.Register("accent", new(accent));
        text.AddLineHighlight(0, 0, 1, token, reference: 17);
        TextHighlight original = text.GetLineHighlights(0).Single();

        string path = Path.Combine(Path.GetTempPath(), $"opentui-highlight-{Guid.NewGuid():N}.txt");
        try
        {
            Assert.ThrowsExactly<FileNotFoundException>(() => text.LoadFile(path));
            Assert.AreEqual(original, text.GetLineHighlights(0).Single());
            File.WriteAllBytes(path, [0xff]);
            NativeException rejected = Assert.ThrowsExactly<NativeException>(() => text.LoadFile(path));
            Assert.AreEqual("ot_text_buffer_set_text", rejected.Error.Operation);
            Assert.AreEqual("original", text.Text);
            Assert.AreEqual(original, text.GetLineHighlights(0).Single());
            Assert.AreEqual(accent, Paint(surface, view.Draw)[0, 0].Foreground);

            File.WriteAllText(path, "loaded\r\nfile");
            text.LoadFile(path);
            Assert.AreEqual("loaded\nfile", text.Text);
            Assert.AreEqual(Color.White, Paint(surface, view.Draw)[0, 0].Foreground);
            Assert.IsEmpty(text.GetLineHighlights(0));
            Assert.AreEqual(0u, text.HighlightCount);
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public void ClearEmptiesTextAndHighlightsButKeepsTheViewAndSyntaxTableUsable()
    {
        using ResourceContext owner = new();
        using SyntaxStyle styles = new(owner);
        using TextBuffer text = new(owner);
        using TextBufferView view = text.CreateView();
        using OptimizedBuffer surface = new(owner, 8, 2);
        text.SetStyle(Color.White, Color.Black);
        text.SetSyntaxStyle(styles);
        Color accent = Color.Rgb(255, 0, 0);
        TextHighlightStyle token = styles.Register("accent", new(accent));
        text.SetStyledText(new(new StyledChunk("old", new(Link: "https://example.com/old"))));
        text.Append(" app");
        text.AddLineHighlight(0, 0, 1, token);
        CellFrame before = Paint(surface, view.Draw);
        Assert.AreNotEqual(0u, before[1, 0].LinkId);
        Assert.AreEqual(accent, before[0, 0].Foreground);

        text.Clear();
        Assert.AreEqual("", text.Text);
        Assert.AreEqual(0, text.ByteSize);
        Assert.AreEqual(0u, text.HighlightCount);
        Assert.IsEmpty(text.GetLineHighlights(0));
        Assert.AreEqual("        ", Paint(surface, view.Draw).GetText(0, 0, 8));
        Assert.ThrowsExactly<NativeException>(() => owner.GetLinkUrl(before[1, 0].LinkId));

        text.Append("new");
        CellFrame next = Paint(surface, view.Draw);
        Assert.AreEqual("new", next.GetText(0, 0, 3));
        Assert.AreEqual(Color.White, next[0, 0].Foreground);
        Assert.AreEqual(0u, next[0, 0].LinkId);
        text.AddLineHighlight(0, 0, 1, token);
        Assert.AreEqual(accent, Paint(surface, view.Draw)[0, 0].Foreground);
    }

    [TestMethod]
    public void EditReplacementsRetainNativeNamedHighlightsOnSurvivingRows()
    {
        using ResourceContext owner = new();
        using SyntaxStyle styles = new(owner);
        using EditBuffer edit = new(owner) { Text = "start\nother" };
        using EditorView view = edit.CreateView(8, 2);
        using OptimizedBuffer surface = new(owner, 8, 2);
        edit.SetStyle(Color.White, Color.Black);
        edit.SetSyntaxStyle(styles);
        Color accent = Color.Rgb(255, 0, 0);
        TextHighlightStyle token = styles.Register("accent", new(accent));
        edit.AddLineHighlight(0, 0, 1, token, reference: 35);
        edit.AddLineHighlight(1, 0, 1, token, reference: 36);
        var retained = new TextHighlight(0, 1, token.Id, 2, 35);
        Assert.AreEqual(accent, Paint(surface, view.Draw)[0, 0].Foreground);

        edit.ReplaceText("undoable");
        Assert.IsTrue(edit.CanUndo);
        Assert.AreEqual(retained, edit.GetLineHighlights(0).Single());
        Assert.IsEmpty(edit.GetLineHighlights(1));
        Assert.AreEqual(accent, Paint(surface, view.Draw)[0, 0].Foreground);

        edit.Text = "reset\nagain";
        Assert.IsFalse(edit.CanUndo);
        Assert.AreEqual(retained, edit.GetLineHighlights(0).Single());
        Assert.IsEmpty(edit.GetLineHighlights(1), "Growing the document doesn't revive the removed row's highlight");
        CellFrame frame = Paint(surface, view.Draw);
        Assert.AreEqual("reset", frame.GetText(0, 0, 5));
        Assert.AreEqual(accent, frame[0, 0].Foreground);
        Assert.AreEqual(Color.White, frame[0, 1].Foreground);
    }

    private static CellFrame Paint(OptimizedBuffer surface, Action<OptimizedBuffer, int, int> draw)
    {
        surface.Clear(Color.Black);
        draw(surface, 0, 0);
        return surface.Capture();
    }

    [TestMethod]
    public void LocalSelectionOccupancyAndAlignmentUseNativeViewGeometry()
    {
        using ResourceContext owner = new();
        using TextBuffer document = new(owner) { Text = "abcdef" };
        using TextBufferView view = document.CreateView();
        using OptimizedBuffer buffer = new(owner, 6, 3);
        view.SetViewport(0, 0, 6, 3);
        view.SetWrapMode(WrapMode.Character);
        view.SetFirstLineOffset(2);
        CollectionAssert.AreEqual(new uint[] { 4, 2 }, view.GetLogicalLineInfo().Select(x => x.Width).ToArray());
        view.SetFirstLineOffset(0);
        document.Text = "界b\nxyz";
        view.SetTextAlign(TextAlign.Right);
        buffer.Clear(Color.Black);
        view.Draw(buffer);
        Assert.AreEqual("   界b", buffer.Capture().GetText(0, 0, 6));
        view.SetViewport(0, 1, 6, 2);
        Assert.IsTrue(view.SetLocalSelection(3, 0, 4, 0));
        Assert.AreEqual("xy", view.GetSelectedText(), "Cell occupancy includes both painted endpoints on the scrolled row");
        view.ClearLocalSelection();
        view.SelectionOccupancy = SelectionOccupancy.Boundary;
        Assert.AreEqual(SelectionOccupancy.Boundary, view.SelectionOccupancy);
        view.SetLocalSelection(3, 0, 3, 0);
        Assert.IsFalse(view.HasSelection);
        Assert.IsTrue(view.UpdateLocalSelection(3, 0, 4, 0));
        Assert.AreEqual("x", view.GetSelectedText(), "Boundary occupancy excludes the focus endpoint");

        using EditBuffer edit = new(owner) { Text = "a界b" };
        using EditorView editor = edit.CreateView(6, 2);
        editor.SelectionOccupancy = SelectionOccupancy.Boundary;
        Assert.AreEqual(SelectionOccupancy.Boundary, editor.SelectionOccupancy);
        Assert.IsTrue(editor.SetLocalSelection(1, 0, 3, 0, updateCursor: true));
        Assert.AreEqual("界", editor.GetSelectedText());
        Assert.AreEqual(3u, editor.CursorOffset);
        editor.ReplaceSelection("e\u0301");
        Assert.AreEqual("ae\u0301b", edit.Text);
        Assert.IsFalse(editor.HasSelection);
    }

    [TestMethod]
    public void PlaceholderUsesNativeRowsColorsAndVisibility()
    {
        using ResourceContext owner = new();
        using EditBuffer edit = new(owner);
        using EditorView view = edit.CreateView(12, 2);
        using RenderContext scene = new(owner, 12, 2);
        using Renderable node = new(scene, null, OT_SCENE_EDITOR) { Layout = new() { Width = 12, Height = 2 } };
        scene.Root.Add(node);
        EditorView.Bind(owner, node.NodeHandle, view);
        Color green = Color.Rgb(0, 255, 0);
        view.SetPlaceholder(new(new StyledChunk(""), new StyledChunk("e\u0301界", new(green, Attributes: TextAttributes.Italic))));
        EditEventTests.Compact();
        CellFrame frame = SceneHarness.Present(scene, 12, 2);
        Assert.AreEqual("e\u0301界", frame.GetText(0, 0, 3));
        Assert.AreEqual(green, frame[0, 0].Foreground);
        Assert.AreEqual(TextAttributes.Italic, frame[0, 0].Attributes & (TextAttributes)255);
        Assert.AreEqual(new TextLineInfo(0, 3, 0, 0), view.GetLogicalLineInfo().Single());
        Assert.AreEqual("", edit.Text);
        view.Select(0, 3);
        Assert.AreEqual("e\u0301界", view.GetSelectedText());
        Assert.AreEqual("", edit.Text, "Copying placeholder text does not insert it into the document");
        view.ClearSelection();

        edit.Text = "\u200b";
        Assert.AreEqual(0u, edit.DocumentLength);
        Assert.AreEqual("\u200b", edit.Text, "The edit buffer still holds the zero-width character");
        frame = SceneHarness.Present(scene, 12, 2);
        Assert.AreEqual("e\u0301界", frame.GetText(0, 0, 3));
        Assert.AreEqual(green, frame[0, 0].Foreground);
        view.Select(0, 3);
        Assert.AreEqual("e\u0301界", view.GetSelectedText());
        Assert.AreEqual("\u200b", edit.Text);
        Assert.IsFalse(edit.CanUndo);
        view.ClearSelection();

        edit.Text = "\n";
        Assert.AreEqual("   ", SceneHarness.Present(scene, 12, 2).GetText(0, 0, 3), "A logical line break contributes display extent");
        edit.Text = "";
        Assert.ThrowsExactly<ArgumentException>(() => view.SetPlaceholder(new(new StyledChunk("link", new(Link: "https://example.com")))));
        edit.Insert("written");
        Assert.AreEqual("written", SceneHarness.Present(scene, 12, 2).GetText(0, 0, 7));
        edit.Text = "";
        Assert.AreEqual("e\u0301界", SceneHarness.Present(scene, 12, 2).GetText(0, 0, 3));
        view.SetPlaceholder(new());
        Assert.AreEqual("   ", SceneHarness.Present(scene, 12, 2).GetText(0, 0, 3));
    }

    [TestMethod]
    public void BothViewKindsBindOnceAndNativeDocumentDestructionUnbindsAndRetiresOnlyDependents()
    {
        using ResourceContext owner = new();
        using RenderContext first = new(owner, 10, 2), second = new(owner, 10, 2);
        using Renderable a = Node(first, OT_SCENE_TEXT_VIEW), b = Node(second, OT_SCENE_TEXT_VIEW);
        using Renderable c = Node(first, OT_SCENE_EDITOR), d = Node(second, OT_SCENE_EDITOR);
        using TextBuffer text = new(owner) { Text = "text" }, unrelated = new(owner) { Text = "keep" };
        using TextBufferView tv = text.CreateView(), tv2 = text.CreateView(), other = unrelated.CreateView();
        using EditBuffer edit = new(owner) { Text = "edit" };
        using EditorView ev = edit.CreateView(10, 1), ev2 = edit.CreateView(10, 1);
        TextBufferView.Bind(owner, a.NodeHandle, tv);
        EditorView.Bind(owner, c.NodeHandle, ev);
        Assert.ThrowsExactly<NativeContextBusyException>(() => TextBufferView.Bind(owner, b.NodeHandle, tv));
        Assert.ThrowsExactly<NativeContextBusyException>(() => EditorView.Bind(owner, d.NodeHandle, ev));
        Assert.AreEqual("text", SceneHarness.Present(first, 10, 2).GetText(0, 0, 4));
        Assert.AreEqual("edit", first.Session.CaptureFrame().GetText(0, 1, 4));

        // Node destruction and explicit unbind do not destroy a native view.
        a.Dispose();
        EditorView.Bind(owner, c.NodeHandle, null);
        TextBufferView.Bind(owner, b.NodeHandle, tv);
        EditorView.Bind(owner, d.NodeHandle, ev);
        Assert.AreEqual("text", SceneHarness.Present(second, 10, 2).GetText(0, 0, 4));
        Assert.AreEqual("edit", second.Session.CaptureFrame().GetText(0, 1, 4));

        tv.SetWrapMode(WrapMode.Character);
        Assert.ThrowsExactly<InvalidOperationException>(() => tv.SetViewport(2, 0, 4, 2));
        TextBufferView.Bind(owner, b.NodeHandle, null);
        tv.SetViewport(2, 0, 4, 2); // Explicit unbind removed the scene's policy.
        Assert.ThrowsExactly<InvalidOperationException>(() => TextBufferView.Bind(owner, b.NodeHandle, tv));
        tv.SetViewport(0, 0, 4, 2);
        TextBufferView.Bind(owner, b.NodeHandle, tv);
        TextBufferView.Bind(owner, b.NodeHandle, tv2);
        tv.SetViewport(2, 0, 4, 2); // Replacing a view also removes its old binding policy.
        tv.SetViewport(0, 0, 4, 2);
        TextBufferView.Bind(owner, b.NodeHandle, tv);

        ot_handle[] handles = [Handle(tv), Handle(tv2), Handle(ev), Handle(ev2)];
        text.Dispose(); edit.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = tv.VirtualLineCount);
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = tv2.HasSelection);
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = ev.VisualCursor);
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = ev2.LogicalCursor);
        owner.Invoke(() =>
        {
            var state = owner.Native.State;
            for (int i = 0; i < handles.Length; i++)
            {
                ot_handle handle = handles[i];
                var info = ot_editor_view_info.Init();
                int status = i < 2 ? Native.ot_text_buffer_view_get_info(state.Pointer, &handle, &info)
                    : Native.ot_editor_view_get_selection(state.Pointer, &handle, &info);
                Assert.AreEqual(OT_STALE_HANDLE, status, "Native retired this exact dependent handle");
            }
        });
        tv.Dispose(); tv2.Dispose(); ev.Dispose(); ev2.Dispose();
        CellFrame cleared = SceneHarness.Present(second, 10, 2);
        Assert.AreEqual("    ", cleared.GetText(0, 0, 4));
        Assert.AreEqual("    ", cleared.GetText(0, 1, 4));
        TextBufferView.Bind(owner, b.NodeHandle, other);
        other.SetWrapMode(WrapMode.Character);
        Assert.ThrowsExactly<InvalidOperationException>(() => other.SetViewport(2, 0, 4, 2));
        Assert.AreEqual("keep", SceneHarness.Present(second, 10, 2).GetText(0, 0, 4));
        second.Dispose();
        other.SetViewport(2, 0, 4, 2);
        Assert.AreEqual(1, other.VirtualLineCount, "Session destruction only unbinds");
    }

    [TestMethod]
    public void SharedStyleUpdateLineRangeQueriesAndDisposalUseNativePaint()
    {
        using ResourceContext owner = new(), foreign = new();
        using SyntaxStyle styles = new(owner), wrong = new(foreign);
        using TextBuffer text = new(owner) { Text = "a界\nbc" };
        using TextBufferView tv = text.CreateView();
        using EditBuffer edit = new(owner) { Text = "a界\nbc" };
        using EditorView ev = edit.CreateView(6, 2);
        using OptimizedBuffer b = new(owner, 6, 2), wrongBuffer = new(foreign, 6, 2);
        Assert.AreEqual(NativeHandleFailure.WrongContext, Assert.ThrowsExactly<NativeHandleException>(() => text.SetSyntaxStyle(wrong)).Failure);
        Assert.AreEqual(NativeHandleFailure.WrongContext, Assert.ThrowsExactly<NativeHandleException>(() => ev.Draw(wrongBuffer)).Failure);
        Assert.AreEqual(NativeHandleFailure.WrongContext, Assert.ThrowsExactly<NativeHandleException>(() => tv.Draw(wrongBuffer)).Failure);
        text.SetStyle(Color.White, Color.Black); edit.SetStyle(Color.White, Color.Black);
        text.SetSyntaxStyle(styles); edit.SetSyntaxStyle(styles);
        Color red = Color.Rgb(255, 0, 0), green = Color.Rgb(0, 255, 0);
        var accent = styles.Register("éc", new(red));
        Assert.AreEqual(accent.Id, styles.Resolve("éc")?.Id);
        Assert.IsNull(styles.Resolve("unknown"));
        Assert.AreEqual(1u, styles.Count);
        text.AddHighlight(1, 4, accent, reference: 3);
        edit.AddHighlight(1, 4, accent, reference: 3);
        edit.AddLineHighlight(1, 1, 2, accent, priority: 4, reference: 7);
        text.AddLineHighlight(1, 1, 2, accent, priority: 4, reference: 7);
        CollectionAssert.AreEqual(new[] { new TextHighlight(0, 1, accent.Id, 2, 3), new TextHighlight(1, 2, accent.Id, 4, 7) }, edit.GetLineHighlights(1).ToArray());
        CollectionAssert.AreEqual(text.GetLineHighlights(1).ToArray(), edit.GetLineHighlights(1).ToArray());
        text.ClearLineHighlights(1); edit.RemoveHighlights(7);
        Assert.AreEqual(0, text.GetLineHighlights(1).Count);
        Assert.AreEqual(3, edit.GetLineHighlights(1).Single().Reference);
        Assert.AreEqual(accent.Id, styles.Register("éc", new(green)).Id);
        tv.SetViewport(0, 0, 6, 2);
        tv.Draw(b);
        Assert.AreEqual(green, b.Capture()[1, 0].Foreground);
        ev.Draw(b);
        Assert.AreEqual(green, b.Capture()[0, 1].Foreground);
        styles.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => text.AddHighlight(0, 1, accent));
        b.Clear(Color.Black); tv.Draw(b); ev.Draw(b);
        Assert.AreEqual(Color.White, b.Capture()[0, 1].Foreground);
        text.Dispose(); edit.Dispose();
    }

    [TestMethod]
    public void LiveViewKeepsDocumentAndStyleDuringCompaction()
    {
        using ResourceContext owner = new();
        using TextBufferView view = MakeView(owner);
        EditEventTests.Compact();
        using OptimizedBuffer b = new(owner, 6, 2);
        view.Draw(b);
        Assert.AreEqual("text", b.Capture().GetText(0, 0, 4));
        Assert.AreEqual(Color.Rgb(255, 0, 0), b.Capture()[0, 0].Foreground);
        view.Dispose();
        Assert.AreEqual("text", view.Document.Text, "A view does not own document destruction");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static TextBufferView MakeView(ResourceContext owner)
    {
        TextBuffer text = new(owner) { Text = "text" };
        SyntaxStyle styles = new(owner);
        text.SetSyntaxStyle(styles);
        text.AddHighlight(0, 4, styles.Register("red", new(Color.Rgb(255, 0, 0))));
        return text.CreateView();
    }

    private static Renderable Node(RenderContext scene, uint kind)
    {
        Renderable node = new(scene, null, kind) { Layout = new() { Width = 10, Height = 1 } };
        scene.Root.Add(node);
        return node;
    }

    private static ot_handle Handle(NativeResource resource) => resource.Use(NativeOperation.Read, static (_, handle) => handle);
}
