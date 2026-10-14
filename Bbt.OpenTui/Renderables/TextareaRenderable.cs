using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Renderables;

/// <summary> Keyboard actions of <see cref="TextareaRenderable" />. </summary>
public enum TextareaAction
{
    MoveLeft,
    MoveRight,
    MoveUp,
    MoveDown,
    SelectLeft,
    SelectRight,
    SelectUp,
    SelectDown,
    LineHome,
    LineEnd,
    SelectLineHome,
    SelectLineEnd,
    VisualLineHome,
    VisualLineEnd,
    SelectVisualLineHome,
    SelectVisualLineEnd,
    BufferHome,
    BufferEnd,
    SelectBufferHome,
    SelectBufferEnd,
    DeleteLine,
    DeleteToLineEnd,
    DeleteToLineStart,
    Backspace,
    Delete,
    Newline,
    Undo,
    Redo,
    WordForward,
    WordBackward,
    SelectWordForward,
    SelectWordBackward,
    DeleteWordForward,
    DeleteWordBackward,
    SelectAll,
    Submit
}

/// <summary> Payload for <see cref="TextareaRenderable.Submit" />. </summary>
public sealed class TextareaSubmitEventArgs : EventArgs
{
}

/// <summary> A resizable multiline editing widget built on <see cref="EditBufferRenderable" />. </summary>
public class TextareaRenderable : EditBufferRenderable
{
    public sealed class TextareaOptions
    {
        public string? InitialValue { get; set; }
        public Color? BackgroundColor { get; set; }
        public Color? TextColor { get; set; }
        public Color? FocusedBackgroundColor { get; set; }
        public Color? FocusedTextColor { get; set; }
        public string? Placeholder { get; set; }
        public Color? PlaceholderColor { get; set; }
        public Color? SelectionBackgroundColor { get; set; }
        public Color? SelectionForegroundColor { get; set; }
        public IReadOnlyList<KeyBinding<TextareaAction>>? KeyBindings { get; set; }
        public IReadOnlyDictionary<string, string>? KeyAliasMap { get; set; }
        public Action<TextareaSubmitEventArgs>? OnSubmit { get; set; }
    }

    public static IReadOnlyList<KeyBinding<TextareaAction>> DefaultKeyBindings { get; } = Array.AsReadOnly(new KeyBinding<TextareaAction>[]
    {
        new("left", TextareaAction.MoveLeft),
        new("right", TextareaAction.MoveRight),
        new("up", TextareaAction.MoveUp),
        new("down", TextareaAction.MoveDown),
        new("left", KeyModifiers.Shift, TextareaAction.SelectLeft),
        new("right", KeyModifiers.Shift, TextareaAction.SelectRight),
        new("up", KeyModifiers.Shift, TextareaAction.SelectUp),
        new("down", KeyModifiers.Shift, TextareaAction.SelectDown),
        new("home", TextareaAction.BufferHome),
        new("end", TextareaAction.BufferEnd),
        new("home", KeyModifiers.Shift, TextareaAction.SelectBufferHome),
        new("end", KeyModifiers.Shift, TextareaAction.SelectBufferEnd),
        new("a", KeyModifiers.Control, TextareaAction.LineHome),
        new("e", KeyModifiers.Control, TextareaAction.LineEnd),
        new("a", KeyModifiers.Control | KeyModifiers.Shift, TextareaAction.SelectLineHome),
        new("e", KeyModifiers.Control | KeyModifiers.Shift, TextareaAction.SelectLineEnd),
        new("a", KeyModifiers.Meta, TextareaAction.VisualLineHome),
        new("e", KeyModifiers.Meta, TextareaAction.VisualLineEnd),
        new("a", KeyModifiers.Meta | KeyModifiers.Shift, TextareaAction.SelectVisualLineHome),
        new("e", KeyModifiers.Meta | KeyModifiers.Shift, TextareaAction.SelectVisualLineEnd),
        new("a", KeyModifiers.Alt, TextareaAction.VisualLineHome),
        new("e", KeyModifiers.Alt, TextareaAction.VisualLineEnd),
        new("a", KeyModifiers.Alt | KeyModifiers.Shift, TextareaAction.SelectVisualLineHome),
        new("e", KeyModifiers.Alt | KeyModifiers.Shift, TextareaAction.SelectVisualLineEnd),
        new("f", KeyModifiers.Control, TextareaAction.MoveRight),
        new("b", KeyModifiers.Control, TextareaAction.MoveLeft),
        new("w", KeyModifiers.Control, TextareaAction.DeleteWordBackward),
        new("backspace", KeyModifiers.Control, TextareaAction.DeleteWordBackward),
        new("d", KeyModifiers.Meta, TextareaAction.DeleteWordForward),
        new("delete", KeyModifiers.Meta, TextareaAction.DeleteWordForward),
        new("delete", KeyModifiers.Control, TextareaAction.DeleteWordForward),
        new("d", KeyModifiers.Control | KeyModifiers.Shift, TextareaAction.DeleteLine),
        new("k", KeyModifiers.Control, TextareaAction.DeleteToLineEnd),
        new("u", KeyModifiers.Control, TextareaAction.DeleteToLineStart),
        new("backspace", TextareaAction.Backspace),
        new("backspace", KeyModifiers.Shift, TextareaAction.Backspace),
        new("d", KeyModifiers.Control, TextareaAction.Delete),
        new("delete", TextareaAction.Delete),
        new("delete", KeyModifiers.Shift, TextareaAction.Delete),
        new("enter", TextareaAction.Newline),
        new("enter", KeyModifiers.Meta, TextareaAction.Submit),
        new("-", KeyModifiers.Control, TextareaAction.Undo),
        new(".", KeyModifiers.Control, TextareaAction.Redo),
        new("z", KeyModifiers.Super, TextareaAction.Undo),
        new("z", KeyModifiers.Super | KeyModifiers.Shift, TextareaAction.Redo),
        new("f", KeyModifiers.Meta, TextareaAction.WordForward),
        new("b", KeyModifiers.Meta, TextareaAction.WordBackward),
        new("right", KeyModifiers.Meta, TextareaAction.WordForward),
        new("left", KeyModifiers.Meta, TextareaAction.WordBackward),
        new("right", KeyModifiers.Control, TextareaAction.WordForward),
        new("left", KeyModifiers.Control, TextareaAction.WordBackward),
        new("right", KeyModifiers.Alt, TextareaAction.WordForward),
        new("left", KeyModifiers.Alt, TextareaAction.WordBackward),
        new("f", KeyModifiers.Meta | KeyModifiers.Shift, TextareaAction.SelectWordForward),
        new("b", KeyModifiers.Meta | KeyModifiers.Shift, TextareaAction.SelectWordBackward),
        new("right", KeyModifiers.Meta | KeyModifiers.Shift, TextareaAction.SelectWordForward),
        new("left", KeyModifiers.Meta | KeyModifiers.Shift, TextareaAction.SelectWordBackward),
        new("left", KeyModifiers.Super, TextareaAction.VisualLineHome),
        new("right", KeyModifiers.Super, TextareaAction.VisualLineEnd),
        new("up", KeyModifiers.Super, TextareaAction.BufferHome),
        new("down", KeyModifiers.Super, TextareaAction.BufferEnd),
        new("left", KeyModifiers.Super | KeyModifiers.Shift, TextareaAction.SelectVisualLineHome),
        new("right", KeyModifiers.Super | KeyModifiers.Shift, TextareaAction.SelectVisualLineEnd),
        new("up", KeyModifiers.Super | KeyModifiers.Shift, TextareaAction.SelectBufferHome),
        new("down", KeyModifiers.Super | KeyModifiers.Shift, TextareaAction.SelectBufferEnd),
        new("a", KeyModifiers.Super, TextareaAction.SelectAll),
    });

    private Color unfocusedForeground;
    private Color unfocusedBackground;
    private Color focusedForeground;
    private Color focusedBackground;
    private string? placeholder;
    private Color placeholderColor;
    private Color selectionBackground = Color.Rgb(0x26, 0x4f, 0x78);
    private Color selectionForeground = Color.White;
    private bool initialValueSet;
    private EventHandler<TextareaSubmitEventArgs>? submitHandlers;

    private readonly Dictionary<TextareaAction, Func<bool>> actionHandlers;
    private IReadOnlyList<KeyBinding<TextareaAction>> keyBindings = Array.Empty<KeyBinding<TextareaAction>>();
    private IReadOnlyDictionary<string, string> keyAliasMap = new Dictionary<string, string>();
    private KeyBindingMap<TextareaAction> keyMap;

    public TextareaRenderable(RenderContext context, string? id = null)
        : this(context, id, null) { }

    public TextareaRenderable(RenderContext context, TextareaOptions options)
        : this(context, null, options) { }

    public TextareaRenderable(RenderContext context, string? id, TextareaOptions? options)
        : base(context, id)
    {
        Color text = options?.TextColor ?? Color.White;
        Color back = options?.BackgroundColor ?? Color.Transparent;
        unfocusedForeground = text;
        unfocusedBackground = back;
        focusedForeground = options?.FocusedTextColor ?? text;
        focusedBackground = options?.FocusedBackgroundColor ?? back;
        placeholder = options?.Placeholder;
        placeholderColor = options?.PlaceholderColor ?? Color.Rgb(0x66, 0x66, 0x66);
        selectionBackground = options?.SelectionBackgroundColor ?? Color.Rgb(0x26, 0x4f, 0x78);
        selectionForeground = options?.SelectionForegroundColor ?? Color.White;

        base.Foreground = text;
        base.Background = back;

        keyAliasMap = new Dictionary<string, string>(options?.KeyAliasMap ?? new Dictionary<string, string>(), StringComparer.Ordinal);
        keyBindings = options?.KeyBindings is null ? Array.Empty<KeyBinding<TextareaAction>>() : [.. options.KeyBindings];
        keyMap = new KeyBindingMap<TextareaAction>(DefaultKeyBindings, keyBindings, keyAliasMap);

        actionHandlers = new Dictionary<TextareaAction, Func<bool>>
        {
            [TextareaAction.MoveLeft] = () => MoveLeft(),
            [TextareaAction.MoveRight] = () => MoveRight(),
            [TextareaAction.MoveUp] = () => MoveUp(false),
            [TextareaAction.MoveDown] = () => MoveDown(false),
            [TextareaAction.SelectLeft] = () => MoveLeft(true),
            [TextareaAction.SelectRight] = () => MoveRight(true),
            [TextareaAction.SelectUp] = () => MoveUp(true),
            [TextareaAction.SelectDown] = () => MoveDown(true),
            [TextareaAction.LineHome] = () => GotoLineHome(false),
            [TextareaAction.LineEnd] = () => GotoLineEnd(false),
            [TextareaAction.SelectLineHome] = () => GotoLineHome(true),
            [TextareaAction.SelectLineEnd] = () => GotoLineEnd(true),
            [TextareaAction.VisualLineHome] = () => GotoVisualLineHome(false),
            [TextareaAction.VisualLineEnd] = () => GotoVisualLineEnd(false),
            [TextareaAction.SelectVisualLineHome] = () => GotoVisualLineHome(true),
            [TextareaAction.SelectVisualLineEnd] = () => GotoVisualLineEnd(true),
            [TextareaAction.BufferHome] = () => GotoBufferHome(false),
            [TextareaAction.BufferEnd] = () => GotoBufferEnd(false),
            [TextareaAction.SelectBufferHome] = () => GotoBufferHome(true),
            [TextareaAction.SelectBufferEnd] = () => GotoBufferEnd(true),
            [TextareaAction.DeleteLine] = () => DeleteLine(),
            [TextareaAction.DeleteToLineEnd] = () => DeleteToLineEnd(),
            [TextareaAction.DeleteToLineStart] = () => DeleteToLineStart(),
            [TextareaAction.Backspace] = () => Backspace(),
            [TextareaAction.Delete] = () => Delete(),
            [TextareaAction.Newline] = () => { NewLine(); return true; },
            [TextareaAction.Undo] = () => Undo(),
            [TextareaAction.Redo] = () => Redo(),
            [TextareaAction.WordForward] = () => MoveWordForward(false),
            [TextareaAction.WordBackward] = () => MoveWordBackward(false),
            [TextareaAction.SelectWordForward] = () => MoveWordForward(true),
            [TextareaAction.SelectWordBackward] = () => MoveWordBackward(true),
            [TextareaAction.DeleteWordForward] = () => DeleteWordForward(),
            [TextareaAction.DeleteWordBackward] = () => DeleteWordBackward(),
            [TextareaAction.SelectAll] = () => SelectAll(),
            [TextareaAction.Submit] = () => Submit(),
        };

        if (options?.OnSubmit is { } handler)
        {
            submitHandlers += (_, __) => handler(new TextareaSubmitEventArgs());
        }

        if (options?.InitialValue is { } value)
        {
            Text = value;
            initialValueSet = true;
        }

        UpdateColors();
    }

    // ---------- colors ----------
    private void UpdateColors()
    {
        base.Background = Focused ? focusedBackground : unfocusedBackground;
        base.Foreground = Focused ? focusedForeground : unfocusedForeground;
    }

    public new void Focus()
    {
        base.Focus();
        UpdateColors();
    }

    public new void Blur()
    {
        base.Blur();
        if (!IsDisposed) UpdateColors();
    }

    // shadow properties for unfocused colors
    public new Color Foreground
    {
        get { Check(); return unfocusedForeground; }
        set
        {
            CheckMutable();
            if (unfocusedForeground == value) return;
            unfocusedForeground = value;
            UpdateColors();
        }
    }

    public new Color Background
    {
        get { Check(); return unfocusedBackground; }
        set
        {
            CheckMutable();
            if (unfocusedBackground == value) return;
            unfocusedBackground = value;
            UpdateColors();
        }
    }

    public Color TextColor
    {
        get { Check(); return Foreground; }
        set { Foreground = value; }
    }

    public Color BackgroundColor
    {
        get { Check(); return Background; }
        set { Background = value; }
    }

    public Color FocusedForeground
    {
        get { Check(); return focusedForeground; }
        set
        {
            CheckMutable();
            if (focusedForeground == value) return;
            focusedForeground = value;
            UpdateColors();
        }
    }

    public Color FocusedBackground
    {
        get { Check(); return focusedBackground; }
        set
        {
            CheckMutable();
            if (focusedBackground == value) return;
            focusedBackground = value;
            UpdateColors();
        }
    }

    public Color FocusedForegroundColor
    {
        get { Check(); return FocusedForeground; }
        set { FocusedForeground = value; }
    }

    public Color FocusedBackgroundColor
    {
        get { Check(); return FocusedBackground; }
        set { FocusedBackground = value; }
    }

    public string? Placeholder
    {
        get { Check(); return placeholder; }
        set
        {
            CheckMutable();
            if (placeholder == value) return;
            placeholder = value;
            RequestRender();
        }
    }

    public Color PlaceholderColor
    {
        get { Check(); return placeholderColor; }
        set
        {
            CheckMutable();
            if (placeholderColor == value) return;
            placeholderColor = value;
            RequestRender();
        }
    }

    public Color SelectionBackgroundColor
    {
        get { Check(); return selectionBackground; }
        set
        {
            CheckMutable();
            if (selectionBackground == value) return;
            selectionBackground = value;
            RequestRender();
        }
    }

    public Color SelectionForegroundColor
    {
        get { Check(); return selectionForeground; }
        set
        {
            CheckMutable();
            if (selectionForeground == value) return;
            selectionForeground = value;
            RequestRender();
        }
    }

    public Color SelectionTextColor
    {
        get { Check(); return SelectionForegroundColor; }
        set { SelectionForegroundColor = value; }
    }

    // ---------- key bindings ----------
    public static KeyBindingMap<TextareaAction> DefaultKeyMap { get; } = new(DefaultKeyBindings);

    public IReadOnlyList<KeyBinding<TextareaAction>> KeyBindings
    {
        get { Check(); return keyBindings; }
        set
        {
            CheckMutable();
            ArgumentNullException.ThrowIfNull(value);
            KeyBinding<TextareaAction>[] copy = [.. value];
            keyMap = new(DefaultKeyBindings, copy, keyAliasMap);
            keyBindings = Array.AsReadOnly(copy);
        }
    }

    public IReadOnlyDictionary<string, string> KeyAliasMap
    {
        get { Check(); return keyAliasMap; }
        set
        {
            CheckMutable();
            ArgumentNullException.ThrowIfNull(value);
            Dictionary<string, string> copy = new(value, StringComparer.Ordinal);
            keyMap = new(DefaultKeyBindings, keyBindings, copy);
            keyAliasMap = copy.AsReadOnly();
        }
    }

    public KeyBindingMap<TextareaAction> KeyMap { get { Check(); return keyMap; } }

    public string? InitialValue
    {
        get => Text;
        set
        {
            if (!initialValueSet && value is not null)
            {
                Text = value;
                initialValueSet = true;
            }
        }
    }

    // ---------- events ----------
    public event EventHandler<TextareaSubmitEventArgs> Submitted
    {
        add { Check(); submitHandlers += value; }
        remove { Check(); submitHandlers -= value; }
    }

    // ---------- editing helpers ----------

    private bool CollapseSelection(bool toStart)
    {
        (uint Start, uint End)? sel = View.Selection;
        if (sel is { } selection && selection.End > selection.Start)
        {
            Buffer.SetCursorByOffset(toStart ? selection.Start : selection.End);
            View.ClearSelection();
            RequestRender();
            return true;
        }
        return false;
    }

    private void UpdateSelection(uint anchor, uint current, bool selecting)
    {
        if (!selecting) return;
        if (current == anchor)
        {
            View.ClearSelection();
            return;
        }
        uint start = Math.Min(anchor, current);
        uint end = Math.Max(anchor, current);
        View.Select(start, end, selectionBackground, selectionForeground);
        RequestRender();
    }

    private bool PublishCursor() { Publish(EditorChangeKind.Cursor); return true; }
    private bool PublishContent() { Publish(EditorChangeKind.Content); return true; }

    // ---------- movements ----------
    public bool MoveLeft(bool select = false)
    {
        CheckMutable();
        if (!select && CollapseSelection(true)) return PublishCursor();
        uint anchor = (uint)Buffer.CursorPosition.Offset;
        Buffer.MoveLeft();
        if (select) UpdateSelection(anchor, (uint)Buffer.CursorPosition.Offset, true);
        else View.ClearSelection();
        return PublishCursor();
    }

    public void MoveCursorLeft(bool select = false) => MoveLeft(select);

    public bool MoveRight(bool select = false)
    {
        CheckMutable();
        if (!select && CollapseSelection(false)) return PublishCursor();
        uint anchor = (uint)Buffer.CursorPosition.Offset;
        Buffer.MoveRight();
        if (select) UpdateSelection(anchor, (uint)Buffer.CursorPosition.Offset, true);
        else View.ClearSelection();
        return PublishCursor();
    }

    public void MoveCursorRight(bool select = false) => MoveRight(select);

    public bool MoveUp(bool select = false)
    {
        CheckMutable();
        uint anchor = (uint)Buffer.CursorPosition.Offset;
        View.MoveUpVisual();
        if (select) UpdateSelection(anchor, (uint)Buffer.CursorPosition.Offset, true);
        else View.ClearSelection();
        return PublishCursor();
    }

    public void MoveCursorUp(bool select = false) => MoveUp(select);

    public bool MoveDown(bool select = false)
    {
        CheckMutable();
        uint anchor = (uint)Buffer.CursorPosition.Offset;
        View.MoveDownVisual();
        if (select) UpdateSelection(anchor, (uint)Buffer.CursorPosition.Offset, true);
        else View.ClearSelection();
        return PublishCursor();
    }

    public void MoveCursorDown(bool select = false) => MoveDown(select);

    public bool MoveWordForward(bool select = false)
    {
        CheckMutable();
        if (!select && CollapseSelection(false)) return PublishCursor();
        uint anchor = (uint)Buffer.CursorPosition.Offset;
        LogicalCursor next = Buffer.NextWordBoundary();
        Buffer.SetCursorByOffset(next.Offset);
        if (select) UpdateSelection(anchor, (uint)Buffer.CursorPosition.Offset, true);
        else View.ClearSelection();
        return PublishCursor();
    }

    public bool MoveWordBackward(bool select = false)
    {
        CheckMutable();
        if (!select && CollapseSelection(true)) return PublishCursor();
        uint anchor = (uint)Buffer.CursorPosition.Offset;
        LogicalCursor previous = Buffer.PrevWordBoundary();
        Buffer.SetCursorByOffset(previous.Offset);
        if (select) UpdateSelection(anchor, (uint)Buffer.CursorPosition.Offset, true);
        else View.ClearSelection();
        return PublishCursor();
    }

    public bool GotoLineHome(bool select = false)
    {
        CheckMutable();
        if (!select && CollapseSelection(true)) return PublishCursor();
        uint anchor = (uint)Buffer.CursorPosition.Offset;
        VisualCursor caret = View.VisualCursor;
        if (caret.VisualColumn == 0 && caret.LogicalRow > 0)
        {
            Buffer.Cursor = (caret.LogicalRow - 1, 0);
            LogicalCursor eol = Buffer.EndOfLine;
            Buffer.Cursor = (eol.Row, eol.Column);
        }
        else
        {
            Buffer.Cursor = (caret.LogicalRow, 0);
        }
        if (select) UpdateSelection(anchor, (uint)Buffer.CursorPosition.Offset, true);
        else View.ClearSelection();
        return PublishCursor();
    }

    public bool GotoLineEnd(bool select = false)
    {
        CheckMutable();
        if (!select && CollapseSelection(false)) return PublishCursor();
        uint anchor = (uint)Buffer.CursorPosition.Offset;
        LogicalCursor cursor = Buffer.CursorPosition;
        LogicalCursor eol = Buffer.EndOfLine;
        if (cursor.Column != eol.Column || cursor.Row == uint.MaxValue)
        {
            Buffer.Cursor = (eol.Row, eol.Column);
        }
        else
        {
            uint previousRow = cursor.Row;
            Buffer.Cursor = (previousRow + 1, 0);
            if (Buffer.CursorPosition.Row != previousRow + 1)
            {
                Buffer.Cursor = (eol.Row, eol.Column);
            }
        }
        if (select) UpdateSelection(anchor, (uint)Buffer.CursorPosition.Offset, true);
        else View.ClearSelection();
        return PublishCursor();
    }

    public bool GotoVisualLineHome(bool select = false)
    {
        CheckMutable();
        if (!select && CollapseSelection(true)) return PublishCursor();
        uint anchor = (uint)Buffer.CursorPosition.Offset;
        VisualCursor sol = View.VisualLineStart;
        Buffer.Cursor = (sol.LogicalRow, sol.LogicalColumn);
        if (select) UpdateSelection(anchor, (uint)Buffer.CursorPosition.Offset, true);
        else View.ClearSelection();
        return PublishCursor();
    }

    public bool GotoVisualLineEnd(bool select = false)
    {
        CheckMutable();
        if (!select && CollapseSelection(false)) return PublishCursor();
        uint anchor = (uint)Buffer.CursorPosition.Offset;
        View.GotoVisualLineEnd();
        if (select) UpdateSelection(anchor, (uint)Buffer.CursorPosition.Offset, true);
        else View.ClearSelection();
        return PublishCursor();
    }

    public bool GotoBufferHome(bool select = false)
    {
        CheckMutable();
        if (!select && CollapseSelection(true)) return PublishCursor();
        uint anchor = (uint)Buffer.CursorPosition.Offset;
        Buffer.Cursor = (0, 0);
        if (select) UpdateSelection(anchor, (uint)Buffer.CursorPosition.Offset, true);
        else View.ClearSelection();
        return PublishCursor();
    }

    public bool GotoBufferEnd(bool select = false)
    {
        CheckMutable();
        if (!select && CollapseSelection(false)) return PublishCursor();
        uint anchor = (uint)Buffer.CursorPosition.Offset;
        Buffer.GotoLine(uint.MaxValue);
        if (select) UpdateSelection(anchor, (uint)Buffer.CursorPosition.Offset, true);
        else View.ClearSelection();
        return PublishCursor();
    }

    public bool SelectAll()
    {
        CheckMutable();
        View.ClearSelection();
        Buffer.Cursor = (0, 0);
        return GotoBufferEnd(true);
    }

    // move cursor helpers used by action map names
    public new bool MoveToLineStart()
    {
        CheckMutable();
        VisualCursor start = View.VisualLineStart;
        Buffer.Cursor = (start.LogicalRow, start.LogicalColumn);
        return PublishCursor();
    }
    public new bool MoveToLineEnd()
    {
        CheckMutable();
        View.GotoVisualLineEnd();
        return PublishCursor();
    }

    // ---------- deletions ----------
    public bool DeleteLine()
    {
        CheckMutable();
        View.ClearSelection();
        Buffer.DeleteLine();
        return PublishContent();
    }

    public bool DeleteToLineEnd()
    {
        CheckMutable();
        viewCheck();
        LogicalCursor cursor = Buffer.CursorPosition;
        LogicalCursor eol = Buffer.EndOfLine;
        if (eol.Column > cursor.Column || eol.Row > cursor.Row)
        {
            Buffer.DeleteRange(cursor.Row, cursor.Column, eol.Row, eol.Column);
        }
        View.ClearSelection();
        return PublishContent();
    }

    public bool DeleteToLineStart()
    {
        CheckMutable();
        LogicalCursor cursor = Buffer.CursorPosition;
        if (cursor.Column > 0)
        {
            Buffer.DeleteRange(cursor.Row, 0, cursor.Row, cursor.Column);
        }
        else if (cursor.Row > 0)
        {
            Buffer.Backspace();
        }
        View.ClearSelection();
        return PublishContent();
    }

    public new bool Backspace()
    {
        CheckMutable();
        if (!DeleteSelectionCore()) Buffer.Backspace();
        return PublishContent();
    }

    public new bool Delete()
    {
        CheckMutable();
        if (!DeleteSelectionCore()) Buffer.Delete();
        return PublishContent();
    }

    private bool DeleteSelectionCore()
    {
        (uint Start, uint End)? selection = View.Selection;
        if (selection is null || selection.Value.End <= selection.Value.Start) return false;
        View.DeleteSelection();
        View.ClearSelection();
        return true;
    }

    public bool DeleteSelection()
    {
        if (!DeleteSelectionCore()) return false;
        Publish(EditorChangeKind.Content);
        return true;
    }

    public new bool InsertText(string text)
    {
        CheckMutable();
        ArgumentNullException.ThrowIfNull(text);
        if (DeleteSelectionCore()) { }
        else { }
        base.InsertText(text);
        return true;
    }

    public new bool NewLine()
    {
        CheckMutable();
        DeleteSelectionCore();
        base.NewLine();
        View.ClearSelection();
        return true;
    }

    public bool DeleteWordForward()
    {
        CheckMutable();
        if (DeleteSelectionCore()) return PublishContent();
        LogicalCursor current = Buffer.CursorPosition;
        LogicalCursor next = Buffer.NextWordBoundary();
        if (next.Offset > current.Offset)
        {
            Buffer.DeleteRange(current.Row, current.Column, next.Row, next.Column);
        }
        View.ClearSelection();
        return PublishContent();
    }

    public bool DeleteWordBackward()
    {
        CheckMutable();
        if (DeleteSelectionCore()) return PublishContent();
        LogicalCursor current = Buffer.CursorPosition;
        LogicalCursor previous = Buffer.PrevWordBoundary();
        if (previous.Offset < current.Offset)
        {
            Buffer.DeleteRange(previous.Row, previous.Column, current.Row, current.Column);
        }
        View.ClearSelection();
        return PublishContent();
    }

    public bool Undo()
    {
        CheckMutable();
        View.ClearSelection();
        Buffer.Undo();
        return PublishContent();
    }

    public bool Redo()
    {
        CheckMutable();
        View.ClearSelection();
        Buffer.Redo();
        return PublishContent();
    }

    public bool Submit()
    {
        CheckMutable();
        if (submitHandlers is not null)
        {
            TextareaSubmitEventArgs args = new();
            foreach (EventHandler<TextareaSubmitEventArgs> handler in submitHandlers.GetInvocationList().Cast<EventHandler<TextareaSubmitEventArgs>>())
            {
                if (IsDisposed) return true;
                handler(this, args);
            }
        }
        return true;
    }

    private void viewCheck()
    {
        // no-op placeholder
    }

    // ---------- input ----------
    protected override void OnKeyDown(KeyEventArgs key)
    {
        if (key.Kind == KeyEventKind.Release) return;
        if (keyMap.TryGetAction(key, out TextareaAction action))
        {
            Func<bool> handler = actionHandlers[action];
            handler();
            return;
        }

        if ((key.Modifiers & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Super | KeyModifiers.Hyper)) == 0)
        {
            if (key.Key == "space")
            {
                InsertText(" ");
                return;
            }

            if (key.Text is { Length: > 0 })
            {
                int first = key.Text[0];
                if (first >= 32 && first != 127)
                {
                    InsertText(key.Text);
                }
            }
        }
    }

    protected override void OnPaste(PasteEventArgs paste)
    {
        InsertText(paste.Text);
    }

    // expose public alias
    public bool MoveCursorWordForward(bool select = false) => MoveWordForward(select);
    public bool MoveCursorWordBackward(bool select = false) => MoveWordBackward(select);
    public bool MoveCursorVisualLineHome(bool select = false) => GotoVisualLineHome(select);
    public bool MoveCursorVisualLineEnd(bool select = false) => GotoVisualLineEnd(select);
    public bool MoveCursorBufferHome(bool select = false) => GotoBufferHome(select);
    public bool MoveCursorBufferEnd(bool select = false) => GotoBufferEnd(select);
    public bool MoveCursorLineHome(bool select = false) => GotoLineHome(select);
    public bool MoveCursorLineEnd(bool select = false) => GotoLineEnd(select);
    public bool DeleteCharacters() => Delete();
    public bool DeleteCharactersBackward() => Backspace();
    public bool DeleteChar() => Delete();
    public bool DeleteCharBackward() => Backspace();
    public bool InsertChar(string text) => InsertText(text);
    public void GotoLine(int line) { CheckMutable(); View.ClearSelection(); Buffer.GotoLine((uint)Math.Max(0, line)); Publish(EditorChangeKind.Cursor); }
    public void GotoLine(uint line) { CheckMutable(); View.ClearSelection(); Buffer.GotoLine(line); Publish(EditorChangeKind.Cursor); }
    public void GotoLineStart() { CheckMutable(); View.ClearSelection(); Buffer.Cursor = (Buffer.CursorPosition.Row, 0); Publish(EditorChangeKind.Cursor); }
    public void GotoLineTextEnd() { CheckMutable(); View.ClearSelection(); LogicalCursor eol = Buffer.EndOfLine; Buffer.Cursor = (eol.Row, eol.Column); Publish(EditorChangeKind.Cursor); }
    public bool HasSelection() => View.Selection is { } s && s.End > s.Start;
}
