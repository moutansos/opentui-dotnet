using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Tests.Text;

[TestClass]
public sealed class ExtmarksTests
{
    [TestMethod]
    public void TypedRangesAreSharedAndUseDeterministicHalfOpenBoundaries()
    {
        using ResourceContext owner = new();
        using EditBuffer document = new(owner) { Text = "abcdef" };
        using EditorView view = document.CreateView(10, 2), sibling = document.CreateView(10, 2);
        ExtmarksController marks = view.Extmarks;
        Assert.AreSame(marks, document.Extmarks);
        Assert.AreSame(marks, sibling.Extmarks);
        uint type = marks.RegisterType("mention");
        Assert.AreEqual(type, marks.RegisterType("mention"));
        Assert.AreEqual(type, marks.GetTypeId("mention"));
        Assert.AreEqual("mention", marks.GetTypeName(type));
        Assert.IsNull(marks.GetTypeName(0));

        object metadata = new();
        uint outer = marks.Create(new(1, 5, TypeId: type, Data: "abc", Metadata: metadata));
        uint inner = marks.Create(new(2, 4, TypeId: type));
        uint point = marks.Create(new(4, 4));
        var snapshot = marks.Get(outer)!.Value;
        CollectionAssert.AreEqual(new[] { outer, inner }, marks.GetAtOffset(2).Select(mark => mark.Id).ToArray());
        CollectionAssert.AreEqual(new[] { outer }, marks.GetAtOffset(4).Select(mark => mark.Id).ToArray());
        CollectionAssert.AreEqual(new[] { outer, inner }, marks.GetAllForTypeId(type).Select(mark => mark.Id).ToArray());
        Assert.AreEqual("abc", snapshot.Data);
        Assert.AreSame(metadata, snapshot.Metadata);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => marks.Create(new(0, 7)));
        Assert.ThrowsExactly<ArgumentException>(() => marks.Create(new(0, 1, TypeId: type + 1)));

        document.SetCursorByOffset(1);
        document.Insert("X");
        AssertRange(marks, outer, 2, 6);
        AssertRange(marks, inner, 3, 5);
        AssertRange(marks, point, 5, 5);
        document.SetCursorByOffset(6);
        document.Insert("Y");
        AssertRange(marks, outer, 2, 6); // Insert at the end is outside the half-open range.
        document.DeleteRange(0, 5, 0, 3); // Reverse endpoints. Fully covers the inner mark.
        AssertRange(marks, outer, 2, 4);
        Assert.IsNull(marks.Get(inner));
        AssertRange(marks, point, 3, 3);
        Assert.AreEqual((1u, 5u), (snapshot.Start, snapshot.End));
        document.Undo();
        AssertRange(marks, inner, 3, 5);
        document.Redo();
        Assert.IsNull(marks.Get(inner));

        view.Dispose();
        AssertRange(sibling.Extmarks, outer, 2, 4);
        document.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => marks.Get(outer));
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = sibling.Extmarks);
    }

    [TestMethod]
    public void UnicodeLengthsAndNoOpEditsKeepNativeHistoryInStep()
    {
        using ResourceContext owner = new();
        using EditBuffer document = new(owner) { Text = "a界\nB👩‍💻C" };
        ExtmarksController marks = document.Extmarks;
        uint emoji = marks.Create(new(5, 7));
        document.Undo();
        document.Insert("");
        document.DeleteRange(0, 0, 0, 0);
        Assert.IsFalse(document.CanUndo);
        document.Insert("\t界\r\n");
        Assert.AreEqual("\t界\na界\nB👩‍💻C", document.Text);
        AssertRange(marks, emoji, 10, 12);
        document.SetCursorByOffset(12);
        document.Backspace();
        Assert.AreEqual("\t界\na界\nBC", document.Text);
        Assert.IsNull(marks.Get(emoji));
        document.Undo();
        AssertRange(marks, emoji, 10, 12);
        document.Undo();
        AssertRange(marks, emoji, 5, 7);
        document.Redo();
        AssertRange(marks, emoji, 10, 12);
        document.SetCursorByOffset(0);
        document.NewLine();
        Assert.IsFalse(document.CanRedo);
        AssertRange(marks, emoji, 11, 13);
        document.GotoLine(document.LineCount - 1);
        document.DeleteLine();
        Assert.IsNull(marks.Get(emoji));
        document.Undo();
        AssertRange(marks, emoji, 11, 13);

        document.Text = "eX";
        Assert.IsEmpty(marks.GetAll());
        uint suffix = marks.Create(new(1, 2));
        Assert.IsGreaterThan(emoji, suffix);
        document.SetCursorByOffset(1);
        document.Insert("\u0301");
        Assert.AreEqual("e\u0301X", document.Text);
        AssertRange(marks, suffix, 1, 2);
        document.Undo();
        Assert.AreEqual("eX", document.Text);
        AssertRange(marks, suffix, 1, 2);
        document.Redo();
        Assert.AreEqual("e\u0301X", document.Text);
        document.ReplaceText("new");
        Assert.IsEmpty(marks.GetAll());
        document.Undo();
        AssertRange(marks, suffix, 1, 2);
        document.Redo();
        Assert.IsEmpty(marks.GetAll());
    }

    [TestMethod]
    public void SelectionReplacementUsesTwoNativeCheckpointsBeforeAnyObserverRuns()
    {
        using ResourceContext owner = new();
        using EditBuffer document = new(owner) { Text = "ab界cd" };
        using EditorView view = document.CreateView(12, 2);
        var marks = document.Extmarks;
        uint removed = marks.Create(new(2, 4));
        uint suffix = marks.Create(new(4, 6));
        List<(EditChangeKind Kind, string Text, uint Start, bool Removed)> events = [];
        document.Changed += (_, kind) => events.Add((kind, document.Text, marks.Get(suffix)!.Value.Start, marks.Get(removed) is null));

        view.Select(2, 4);
        view.ReplaceSelection("XY");
        CollectionAssert.AreEqual(new[] { EditChangeKind.CursorChanged, EditChangeKind.ContentChanged,
            EditChangeKind.CursorChanged, EditChangeKind.ContentChanged }, events.Select(item => item.Kind).ToArray());
        Assert.IsTrue(events.All(item => (item.Text, item.Start, item.Removed) == ("abXYcd", 4u, true)));
        events.Clear();

        document.Undo();
        Assert.AreEqual("abcd", document.Text);
        AssertRange(marks, suffix, 2, 4);
        Assert.IsTrue(events.All(item => (item.Text, item.Start, item.Removed) == ("abcd", 2u, true)));
        CollectionAssert.AreEqual(new[] { EditChangeKind.CursorChanged, EditChangeKind.ContentChanged, EditChangeKind.HistoryCursorChanged },
            events.Select(item => item.Kind).ToArray());
        document.Undo();
        Assert.AreEqual("ab界cd", document.Text);
        AssertRange(marks, removed, 2, 4);
        document.Redo();
        document.Redo();
        Assert.AreEqual("abXYcd", document.Text);
        AssertRange(marks, suffix, 4, 6);

        view.Select(0, 2);
        view.DeleteSelection();
        Assert.AreEqual("XYcd", document.Text);
        AssertRange(marks, suffix, 2, 4);
    }

    [TestMethod]
    public void ClearFollowsNativeHistoryAndLateParticipationDoesNotGuessRanges()
    {
        using ResourceContext owner = new();
        using EditBuffer document = new(owner) { Text = "abc" };
        document.Insert("A");
        var marks = document.Extmarks;
        uint late = marks.Create(new(1, 4));
        document.Undo();
        Assert.AreEqual("abc", document.Text);
        Assert.IsNull(marks.Get(late));
        document.Redo();
        AssertRange(marks, late, 1, 4);

        document.Insert("B");
        document.Insert("C");
        document.Undo();
        Assert.AreEqual("ABabc", document.Text);
        document.Clear();
        Assert.AreEqual("", document.Text);
        Assert.IsFalse(document.CanRedo);
        Assert.IsEmpty(marks.GetAll());
        document.Undo();
        Assert.AreEqual("Aabc", document.Text);
        AssertRange(marks, late, 1, 4);
        document.Redo();
        Assert.AreEqual("ABabc", document.Text);
        AssertRange(marks, late, 2, 5);
        document.Redo();
        Assert.AreEqual("ABCabc", document.Text);
        AssertRange(marks, late, 3, 6);
        document.ClearHistory();
        document.Undo();
        AssertRange(marks, late, 3, 6);
    }

    [TestMethod]
    [DataRow("界")]
    [DataRow("\t")]
    public void VirtualLeftAndVisualUpUseThePrecedingNativeCaretStop(string prefix)
    {
        using ResourceContext owner = new();
        using EditBuffer document = new(owner) { Text = prefix + "XYz" };
        using EditorView view = document.CreateView(2, 5);
        view.SetWrapMode(WrapMode.Character);
        Assert.AreEqual(2u, document.MeasureText(prefix));
        document.Extmarks.Create(new(2, 4, Virtual: true));

        List<(EditChangeKind Kind, uint Offset)> events = [];
        document.Changed += (_, kind) => events.Add((kind, document.CursorPosition.Offset));
        document.Cursor = (0, 4);
        events.Clear();
        document.MoveLeft();
        Assert.AreEqual(0u, document.CursorPosition.Offset);
        CollectionAssert.AreEqual(new[] { (EditChangeKind.CursorChanged, 0u), (EditChangeKind.CursorChanged, 0u) }, events);

        document.Cursor = (0, 4);
        events.Clear();
        view.SetCursorByOffset(3);
        CollectionAssert.AreEqual(new[] { (EditChangeKind.CursorChanged, 0u) }, events);

        document.Cursor = (0, 4);
        Assert.AreEqual(2u, view.VisualCursor.VisualRow);
        view.MoveUpVisual();
        Assert.AreEqual(0u, view.CursorOffset);
        Assert.AreEqual(0u, view.VisualCursor.VisualColumn);
        view.MoveDownVisual();
        Assert.AreEqual(4u, view.CursorOffset, "Moving down must progress when the left stop is the origin");
        Assert.AreEqual(prefix + "XYz", document.Text);
        Assert.IsFalse(document.CanUndo);
    }

    [TestMethod]
    public void VisualDownChecksProgressAfterWalkingOverlappingRanges()
    {
        using ResourceContext owner = new();
        using EditBuffer document = new(owner) { Text = "aa[abcd]z" };
        using EditorView view = document.CreateView(2, 5);
        view.SetWrapMode(WrapMode.Character);
        var marks = document.Extmarks;
        marks.Create(new(2, 8, Virtual: true));
        view.MoveDownVisual();
        Assert.AreEqual(1u, view.CursorOffset, "Keep the nearer left stop if it advances");

        marks.Create(new(1, 3, Virtual: true));
        document.Cursor = (0, 0);
        view.MoveDownVisual();
        Assert.AreEqual(8u, view.CursorOffset);

        marks.Create(new(7, 9, Virtual: true));
        document.Cursor = (0, 0);
        view.MoveDownVisual();
        Assert.AreEqual(9u, view.CursorOffset, "The fallback must also walk overlapping ends");
        view.MoveDownVisual();
        Assert.AreEqual(9u, view.CursorOffset);
        Assert.IsFalse(document.CanUndo);
    }

    [TestMethod]
    [DataRow("forward")]
    [DataRow("backward")]
    [DataRow("range")]
    [DataRow("selection")]
    [DataRow("replacement")]
    public void DeletingANewlineRetiresItsMarkWhenAJoinOffsetsTheLostWidth(string command)
    {
        const string original = "☺\n\uFE0FZ", joined = "☺\uFE0FZ";
        using ResourceContext owner = new();
        using EditBuffer document = new(owner) { Text = original };
        using EditorView view = document.CreateView(8, 2);
        using SyntaxStyle styles = new(owner);
        var newlineStyle = styles.Register("newline", new(Color.White, Attributes: TextAttributes.Bold));
        var suffixStyle = styles.Register("suffix", new(Color.White, Attributes: TextAttributes.Underline));
        document.SetSyntaxStyle(styles);
        var marks = document.Extmarks;
        uint newline = marks.Create(new(1, 2, Style: newlineStyle));
        uint suffix = marks.Create(new(2, 3, Style: suffixStyle));
        Assert.AreEqual(3u, document.DocumentLength);
        document.SetCursorByOffset(command == "backward" ? 2u : 1u);
        view.Select(1, 2);

        List<EditChangeKind> events = [];
        document.Changed += (_, kind) =>
        {
            events.Add(kind);
            AssertRange(marks, suffix, 2, 3);
            bool deleted = document.Text == joined;
            Assert.AreEqual(deleted, marks.Get(newline) is null);
            if (!deleted) AssertRange(marks, newline, 1, 2);
            Assert.IsEmpty(document.GetLineHighlights(deleted ? 1u : 0u));
            TextHighlight highlight = document.GetLineHighlights(deleted ? 0u : 1u).Single();
            Assert.AreEqual(deleted ? (2u, 3u, suffixStyle.Id) : (0u, 1u, suffixStyle.Id),
                (highlight.Start, highlight.End, highlight.StyleId));
        };

        switch (command)
        {
            case "forward": document.Delete(); break;
            case "backward": document.Backspace(); break;
            case "range": document.DeleteRange(1, 0, 0, 1); break;
            case "selection": view.DeleteSelection(); break;
            case "replacement": view.ReplaceSelection(""); break;
            default: throw new AssertFailedException($"Unknown edit command: {command}.");
        }
        Assert.AreEqual(joined, document.Text);
        Assert.AreEqual(3u, document.DocumentLength);
        CollectionAssert.AreEqual(new[] { EditChangeKind.CursorChanged, EditChangeKind.ContentChanged }, events);

        EditChangeKind[] history = [EditChangeKind.CursorChanged, EditChangeKind.ContentChanged, EditChangeKind.HistoryCursorChanged];
        events.Clear();
        document.Undo();
        Assert.AreEqual(original, document.Text);
        CollectionAssert.AreEqual(history, events);
        events.Clear();
        document.Redo();
        Assert.AreEqual(joined, document.Text);
        CollectionAssert.AreEqual(history, events);
    }

    [TestMethod]
    public void SelectedReplacementSavesTheSameWidthDeletedStateBeforeTheInsertionStep()
    {
        using ResourceContext owner = new();
        using EditBuffer document = new(owner) { Text = "☺\n\uFE0FZ" };
        using EditorView view = document.CreateView(8, 2);
        uint newline = document.Extmarks.Create(new(1, 2)), suffix = document.Extmarks.Create(new(2, 3));
        view.Select(1, 2);
        view.ReplaceSelection("X");
        Assert.AreEqual("☺X\uFE0FZ", document.Text);
        Assert.IsNull(document.Extmarks.Get(newline));

        document.Undo();
        Assert.AreEqual("☺\uFE0FZ", document.Text);
        Assert.IsNull(document.Extmarks.Get(newline));
        AssertRange(document.Extmarks, suffix, 2, 3);
        document.Undo();
        Assert.AreEqual("☺\n\uFE0FZ", document.Text);
        AssertRange(document.Extmarks, newline, 1, 2);
        AssertRange(document.Extmarks, suffix, 2, 3);
        document.Redo();
        document.Redo();
        Assert.AreEqual("☺X\uFE0FZ", document.Text);
        Assert.IsNull(document.Extmarks.Get(newline));
    }

    [TestMethod]
    [DataRow("x", 6u, "abcdefgh\nx12345678")]
    [DataRow("x界y", 2u, "abcdefgh\nxy\n12345678")]
    public void ForwardDeleteUndoRestoresTheNativePreferredColumnWithOrWithoutMarks(string middle, uint preferred, string deleted)
    {
        using ResourceContext owner = new();
        string original = $"abcdefgh\n{middle}\n12345678";

        LogicalCursor Run(bool track)
        {
            using EditBuffer document = new(owner) { Text = original };
            uint? id = track ? document.Extmarks.Create(new(0, 1)) : null;
            document.Cursor = (0, preferred);
            document.MoveDown();
            Assert.AreEqual((1u, 1u), document.Cursor);
            document.Delete();
            Assert.AreEqual(deleted, document.Text);
            document.Undo();
            Assert.AreEqual(original, document.Text);
            Assert.AreEqual((1u, 1u), document.Cursor);
            Assert.IsFalse(document.CanUndo, "The forward delete must create only one history point");
            Assert.IsTrue(document.CanRedo);
            if (id is { } mark) AssertRange(document.Extmarks, mark, 0, 1);
            document.MoveDown();
            return document.CursorPosition;
        }

        LogicalCursor baseline = Run(false);
        Assert.AreEqual((2u, preferred), (baseline.Row, baseline.Column));
        Assert.AreEqual(baseline, Run(true));
    }

    [TestMethod]
    [DataRow(WidthMethod.Unicode, "\u200B界Z", 0u, 2u)]
    [DataRow(WidthMethod.Unicode, "\tZ", 0u, 8u)]
    [DataRow(WidthMethod.Unicode, "\u0085Z", 0u, 4u)]
    [DataRow(WidthMethod.UnicodeWide, "☺\uFE0FZ", 0u, 2u)]
    [DataRow(WidthMethod.NoZwj, "👩‍💻Z", 0u, 2u)]
    [DataRow(WidthMethod.WcWidth, "👩‍💻Z", 0u, 2u)]
    [DataRow(WidthMethod.WcWidth, "👩‍💻Z", 2u, 4u)]
    public void ReadOnlyCharacterBoundsMatchNativeMovesWithoutDisturbingTheEditor(WidthMethod method, string text, uint start, uint end)
    {
        using ResourceContext owner = new();
        using EditBuffer document = new(owner, method) { Text = text, TabWidth = 8 };
        using EditorView view = document.CreateView(10, 2);
        view.Select(0, document.DocumentLength);
        var selection = view.Selection;
        document.SetCursorByOffset(start);
        document.MoveRight();
        Assert.AreEqual(end, document.CursorPosition.Offset, "Checked native character movement is the reference");
        var cursor = document.CursorPosition;
        List<EditChangeKind> events = [];
        document.Changed += (_, kind) => events.Add(kind);

        Assert.AreEqual(end, document.NextCharacterOffset(start));
        Assert.AreEqual(start, document.PreviousCharacterBoundaryAt(end));
        for (uint interior = start + 1; interior < end; interior++)
            Assert.AreEqual(end, document.NextCharacterOffset(interior));
        Assert.AreEqual(cursor, document.CursorPosition);
        Assert.AreEqual(selection, view.Selection);
        Assert.IsEmpty(events);
        Assert.IsFalse(document.CanUndo || document.CanRedo);
    }

    private static void AssertRange(ExtmarksController marks, uint id, uint start, uint end)
    {
        Extmark mark = marks.Get(id) ?? throw new AssertFailedException($"Missing extmark {id}.");
        Assert.AreEqual((start, end), (mark.Start, mark.End));
    }
}
