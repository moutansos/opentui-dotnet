using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Renderables;

public partial class EditBufferRenderable
{
    // One action path for widget defaults and external command bindings. InputRenderable's
    // virtual editing and submit behavior still applies to both paths.
    internal bool PerformEditingAction(TextareaAction action) => action switch
    {
        TextareaAction.MoveLeft => MoveEditorHorizontal(false, false),
        TextareaAction.MoveRight => MoveEditorHorizontal(true, false),
        TextareaAction.MoveUp => MoveEditorVertical(false, false),
        TextareaAction.MoveDown => MoveEditorVertical(true, false),
        TextareaAction.SelectLeft => MoveEditorHorizontal(false, true),
        TextareaAction.SelectRight => MoveEditorHorizontal(true, true),
        TextareaAction.SelectUp => MoveEditorVertical(false, true),
        TextareaAction.SelectDown => MoveEditorVertical(true, true),
        TextareaAction.LineHome => MoveEditorLineBoundary(false, false),
        TextareaAction.LineEnd => MoveEditorLineBoundary(true, false),
        TextareaAction.SelectLineHome => MoveEditorLineBoundary(false, true),
        TextareaAction.SelectLineEnd => MoveEditorLineBoundary(true, true),
        TextareaAction.VisualLineHome => MoveEditorVisualLineBoundary(false, false),
        TextareaAction.VisualLineEnd => MoveEditorVisualLineBoundary(true, false),
        TextareaAction.SelectVisualLineHome => MoveEditorVisualLineBoundary(false, true),
        TextareaAction.SelectVisualLineEnd => MoveEditorVisualLineBoundary(true, true),
        TextareaAction.BufferHome => MoveEditorBufferBoundary(false, false),
        TextareaAction.BufferEnd => MoveEditorBufferBoundary(true, false),
        TextareaAction.SelectBufferHome => MoveEditorBufferBoundary(false, true),
        TextareaAction.SelectBufferEnd => MoveEditorBufferBoundary(true, true),
        TextareaAction.DeleteLine => DeleteEditorLine(),
        TextareaAction.DeleteToLineEnd => DeleteToEditorLineBoundary(true),
        TextareaAction.DeleteToLineStart => DeleteToEditorLineBoundary(false),
        TextareaAction.Backspace => BackspaceEditor(),
        TextareaAction.Delete => DeleteEditorCharacter(),
        TextareaAction.Newline => InsertEditorNewLine(),
        TextareaAction.Undo => this is TextareaRenderable textarea ? textarea.Undo() : UndoEditor(),
        TextareaAction.Redo => this is TextareaRenderable textarea ? textarea.Redo() : RedoEditor(),
        TextareaAction.WordForward => MoveEditorWord(true, false),
        TextareaAction.WordBackward => MoveEditorWord(false, false),
        TextareaAction.SelectWordForward => MoveEditorWord(true, true),
        TextareaAction.SelectWordBackward => MoveEditorWord(false, true),
        TextareaAction.DeleteWordForward => DeleteEditorWord(true),
        TextareaAction.DeleteWordBackward => DeleteEditorWord(false),
        TextareaAction.SelectAll => SelectWholeEditor(),
        TextareaAction.Submit => this is TextareaRenderable textarea && textarea.Submit(),
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    private bool MoveEditorCursor(bool select, bool? collapseToEnd, Action move) => Edit(() =>
    {
        if (!select && collapseToEnd is bool toEnd && view.Selection is { } selection && selection.End > selection.Start)
        {
            edit.SetCursorByOffset(toEnd ? selection.End : selection.Start, respectVirtual: false);
            ClearEditorSelection();
        }
        else
        {
            uint anchor = edit.CursorPosition.Offset;
            move();
            if (select) ExtendEditorSelection(anchor, edit.CursorPosition.Offset);
            else ClearEditorSelection();
        }
        Publish(EditorChangeKind.Cursor);
        return true;
    });

    private protected bool MoveEditorHorizontal(bool right, bool select) =>
        MoveEditorCursor(select, right, () => edit.MoveHorizontal(right, respectVirtual: !select));

    private protected bool MoveEditorVertical(bool down, bool select) =>
        MoveEditorCursor(select, null, () => view.MoveVertical(down, respectVirtual: !select));

    private protected bool MoveEditorWord(bool forward, bool select) => MoveEditorCursor(select, forward, () =>
    {
        LogicalCursor boundary = forward ? edit.NextWordBoundary() : edit.PrevWordBoundary();
        edit.SetCursorByOffset(boundary.Offset, respectVirtual: !select);
    });

    private protected bool MoveEditorLineBoundary(bool end, bool select) => MoveEditorCursor(select, end, () =>
    {
        LogicalCursor caret = edit.CursorPosition;
        if (!end && (caret.Column > 0 || caret.Row == 0))
        {
            edit.Cursor = (caret.Row, 0);
            return;
        }

        if (!end) edit.Cursor = (caret.Row - 1, 0);
        else if (caret.Column == edit.EndOfLine.Column && caret.Row + 1 < edit.LineCount) edit.Cursor = (caret.Row + 1, 0);
        LogicalCursor boundary = edit.EndOfLine;
        edit.Cursor = (boundary.Row, boundary.Column);
    });

    private protected bool MoveEditorVisualLineBoundary(bool end, bool select) => MoveEditorCursor(select, end, () =>
    {
        if (end) view.GotoVisualLineEnd();
        else
        {
            VisualCursor boundary = view.VisualLineStart;
            edit.Cursor = (boundary.LogicalRow, boundary.LogicalColumn);
        }
    });

    private protected bool MoveEditorBufferBoundary(bool end, bool select) => MoveEditorCursor(select, end, () =>
    {
        if (end) edit.GotoLine(uint.MaxValue);
        else edit.Cursor = (0, 0);
    });

    private protected bool SelectWholeEditor() => Edit(() =>
    {
        ClearEditorSelection();
        edit.Cursor = (0, 0);
        return MoveEditorBufferBoundary(true, true);
    });

    private protected bool DeleteEditorLine() => ChangeEditorContent(() =>
    {
        ClearEditorSelection();
        edit.DeleteLine();
    });

    private protected bool DeleteToEditorLineBoundary(bool end) => ChangeEditorContent(() =>
    {
        LogicalCursor cursor = edit.CursorPosition;
        if (end)
        {
            LogicalCursor boundary = edit.EndOfLine;
            if (boundary.Column > cursor.Column || boundary.Row > cursor.Row) DeleteDocumentRange(cursor, boundary);
        }
        else if (cursor.Column > 0) DeleteDocumentRange(new(cursor.Row, 0, edit.GetLineStartOffset(cursor.Row)), cursor);
        else if (cursor.Row > 0) edit.Backspace();
        ClearEditorSelection();
    });

    private protected bool DeleteEditorWord(bool forward) => ChangeEditorContent(() =>
    {
        if (DeleteEditorSelection()) return;
        LogicalCursor cursor = edit.CursorPosition;
        LogicalCursor boundary = forward ? edit.NextWordBoundary() : edit.PrevWordBoundary();
        if (forward && boundary.Offset > cursor.Offset) DeleteDocumentRange(cursor, boundary);
        else if (!forward && boundary.Offset < cursor.Offset) DeleteDocumentRange(boundary, cursor);
        ClearEditorSelection();
    });

    private protected bool UndoEditor() => ChangeEditorContent(() => { ClearEditorSelection(); edit.Undo(); });
    private protected bool RedoEditor() => ChangeEditorContent(() => { ClearEditorSelection(); edit.Redo(); });

    private protected bool InsertEditorNewLine() => Edit(() =>
    {
        if (!AllowsNewLine) return false;
        NewLine();
        return true;
    });

    private bool BackspaceEditor() { Backspace(); return true; }
    private bool DeleteEditorCharacter() { Delete(); return true; }

    private bool ChangeEditorContent(Action change) => Edit(() =>
    {
        change();
        Publish(EditorChangeKind.Content);
        return true;
    });
}
