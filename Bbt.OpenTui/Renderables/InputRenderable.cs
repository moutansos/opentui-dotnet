using System.Globalization;
using System.Text;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Renderables;

/// <summary>A snapshot of an input's value when an edit, commit or Enter activation occurred.</summary>
public sealed class InputValueEventArgs : EventArgs
{
    internal InputValueEventArgs(string value) => Value = value;
    public string Value { get; }
}

/// <summary>A one-row, unwrapped textarea using the same native buffer, selection, history and actions.
/// Length limits count .NET extended grapheme clusters (StringInfo text elements), not UTF-16 units or cells.</summary>
public class InputRenderable : TextareaRenderable
{
    public sealed class InputOptions
    {
        public string Value { get; set; } = "";
        public int MinLength { get; set; }
        public int MaxLength { get; set; } = 1000;
        public string Placeholder { get; set; } = "";
        public Color? BackgroundColor { get; set; }
        public Color? TextColor { get; set; }
        public Color? FocusedBackgroundColor { get; set; }
        public Color? FocusedTextColor { get; set; }
        public Color? PlaceholderColor { get; set; }
        public IReadOnlyList<KeyBinding<TextareaAction>>? KeyBindings { get; set; }
        public IReadOnlyDictionary<string, string>? KeyAliasMap { get; set; }
    }

    public new static IReadOnlyList<KeyBinding<TextareaAction>> DefaultKeyBindings { get; } =
        Array.AsReadOnly<KeyBinding<TextareaAction>>(
        [
            .. TextareaRenderable.DefaultKeyBindings.Where(binding => binding.Action != TextareaAction.Newline),
            new("enter", TextareaAction.Submit),
            new("linefeed", TextareaAction.Submit),
        ]);

    public new static KeyBindingMap<TextareaAction> DefaultKeyMap { get; } = new(DefaultKeyBindings);
    protected override IReadOnlyList<KeyBinding<TextareaAction>> EditingDefaults => DefaultKeyBindings;

    private int minLength, maxLength = 1000;
    private string observedValue = "", committedValue = "";
    // Number of legitimate redo checkpoints before the rejected operation's internal branch.
    // Null means there is no rejected-operation boundary. Native owns all actual history/text.
    private int? redoStepsBeforeRejected;
    private EventHandler<InputValueEventArgs>? inputChanged, valueCommitted, enterPressed;

    public InputRenderable(RenderContext context, string? id = null) : this(context, id, null) { }
    public InputRenderable(RenderContext context, InputOptions options) : this(context, null, options) { }

    public InputRenderable(RenderContext context, string? id, InputOptions? options)
        : base(context, id, ToTextareaOptions(options), DefaultKeyBindings,
            node => ((InputRenderable)node).Initialize(options), SingleLineLayout(new()), WrapMode.None) { }

    private void Initialize(InputOptions? options)
    {
        minLength = options?.MinLength ?? 0;
        maxLength = options?.MaxLength ?? 1000;
        string value = Truncate(Normalize(options?.Value ?? ""), maxLength);
        if (value.Length != 0)
        {
            EditorDocument.Text = value;
            EditorDocument.Cursor = (0, EditorDocument.EndOfLine.Column);
        }
        observedValue = committedValue = EditorDocument.Text;
    }

    private static TextareaOptions ToTextareaOptions(InputOptions? options)
    {
        int min = options?.MinLength ?? 0, max = options?.MaxLength ?? 1000;
        ValidateLengths(min, max);
        if (options is not null) ArgumentNullException.ThrowIfNull(options.Value);
        return new()
        {
            Placeholder = Normalize(options?.Placeholder ?? ""),
            BackgroundColor = options?.BackgroundColor,
            TextColor = options?.TextColor,
            FocusedBackgroundColor = options?.FocusedBackgroundColor,
            FocusedTextColor = options?.FocusedTextColor,
            PlaceholderColor = options?.PlaceholderColor,
            KeyBindings = options?.KeyBindings,
            KeyAliasMap = options?.KeyAliasMap,
        };
    }

    /// <summary>Replacement strips line separators, truncates at a whole grapheme, clears selection/history,
    /// and places the caret at the native line end. An effective change raises InputChanged, but does not commit.
    /// Assigning the same normalized value does nothing.</summary>
    public string Value { get => Text; set => Text = value; }

    /// <summary>The same constrained replacement operation as Value, also through an editor base reference.</summary>
    public override string Text
    {
        get => base.Text;
        set => EditDocumentReplacement(() =>
        {
            ArgumentNullException.ThrowIfNull(value);
            string next = Truncate(Normalize(value), maxLength);
            if (base.Text == next) return;
            redoStepsBeforeRejected = null;
            ResetText(next);
            Buffer.Cursor = (0, Buffer.EndOfLine.Column);
            Publish(EditorChangeKind.Content);
        });
    }

    /// <summary>Constrained undoable replacement; assignment through Value or Text clears history.</summary>
    public override void ReplaceText(string text) => EditDocumentReplacement(() =>
    {
        ArgumentNullException.ThrowIfNull(text);
        string next = Truncate(Normalize(text), maxLength);
        if (base.Text == next) return;
        Buffer.ReplaceText(next);
        redoStepsBeforeRejected = null;
        ResetSelectionProjection();
        Buffer.Cursor = (0, Buffer.EndOfLine.Column);
        Publish(EditorChangeKind.Content);
    });

    /// <summary>Input has no separate initial-value state. Set Value to replace its text.</summary>
    public override string? InitialValue { get => Value; set => Mutate(() => { }); }

    public override string? Placeholder
    {
        get => base.Placeholder;
        set => base.Placeholder = Normalize(value ?? "");
    }

    /// <summary>Single-line inputs accept plain placeholders only.</summary>
    public override StyledText? StyledPlaceholder
    {
        get => base.StyledPlaceholder;
        set => Mutate(() =>
        {
            if (value is not null) throw new NotSupportedException("Input placeholders are plain text.");
            base.StyledPlaceholder = null;
        });
    }

    /// <summary>Height/min/max height are always one cell; vertical padding and flex growth/shrink are disabled.
    /// Width, horizontal padding, margins and positioning remain application-controlled.</summary>
    public override LayoutOptions Layout
    {
        get => base.Layout;
        set => Mutate(() =>
        {
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            base.Layout = SingleLineLayout(value);
        });
    }

    private static LayoutOptions SingleLineLayout(LayoutOptions value) => value with
    {
        Height = 1, MinHeight = 1, MaxHeight = 1, FlexGrow = 0, FlexShrink = 0,
        Padding = value.Padding with { Top = 0, Bottom = 0 },
    };

    /// <summary>Inputs never wrap. Other defined modes are ignored, including via a base reference.</summary>
    public override WrapMode WrapMode
    {
        get => base.WrapMode;
        set => Mutate(() =>
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            base.WrapMode = WrapMode.None;
        });
    }

    /// <summary>Minimum grapheme count for Submit/Enter (inclusive). Does not block edits or blur commits.</summary>
    public int MinLength
    {
        get => Read(() => minLength);
        set => Mutate(() => { ValidateLengths(value, maxLength); minLength = value; });
    }

    /// <summary>Maximum grapheme count (inclusive). Zero permits only empty text. Reducing the limit truncates
    /// the value if necessary and clears history so Undo/Redo cannot restore an out-of-bounds document.</summary>
    public int MaxLength
    {
        get => Read(() => maxLength);
        set => Edit(() =>
        {
            ValidateLengths(minLength, value);
            if (maxLength == value) return;
            bool reduced = value < maxLength;
            maxLength = value;
            if (reduced)
            {
                Buffer.ClearHistory();
                redoStepsBeforeRejected = null;
                Value = Value;
            }
        });
    }

    /// <summary>Raised synchronously once per effective widget edit/replacement, including delete/undo/redo.
    /// No-ops and caret movement do not notify. The inherited Changed event remains the native drained signal.</summary>
    public event EventHandler<InputValueEventArgs> InputChanged
    {
        add => Mutate(() => inputChanged += value);
        remove => Mutate(() => inputChanged -= value);
    }

    /// <summary>Raised for a changed value on successful Submit, focus switching, explicit blur, hide or detach.
    /// Disposal and becoming unfocusable do not commit. A commit precedes EnterPressed/LostFocus.</summary>
    public event EventHandler<InputValueEventArgs> ValueCommitted
    {
        add => Mutate(() => valueCommitted += value);
        remove => Mutate(() => valueCommitted -= value);
    }

    /// <summary>Raised on every successful Submit/Enter, even when the value has not changed.</summary>
    public event EventHandler<InputValueEventArgs> EnterPressed
    {
        add => Mutate(() => enterPressed += value);
        remove => Mutate(() => enterPressed -= value);
    }

    protected override bool AllowsNewLine => false;

    protected override string PrepareInsertion(string text) => Normalize(text);

    private protected override void DeleteSelectedText(uint start, uint end) =>
        CompleteDeletion(DeleteWithTerminalTail(start, end, () => base.DeleteSelectedText(start, end)));

    private protected override void DeleteDocumentRange(LogicalCursor start, LogicalCursor end) =>
        CompleteDeletion(DeleteWithTerminalTail(start.Offset, end.Offset, () => base.DeleteDocumentRange(start, end)));

    private protected override void BackspaceAtCaret()
    {
        uint end = CursorOffset;
        if (end == 0 || end != Buffer.DocumentLength)
        {
            base.BackspaceAtCaret();
            return;
        }
        CompleteDeletion(DeleteWithTerminalTail(Buffer.PreviousCharacterBoundary.Offset, end, base.BackspaceAtCaret));
    }

    private protected override void DeleteAtCaret()
    {
        var cursor = LogicalCursor;
        uint end = Buffer.DocumentLength;
        // The native cursor unit can differ from the grapheme copied by the range API.
        // Probe its end only if there is a separately stored tail to protect.
        CompleteDeletion(DeleteWithTerminalTail(cursor.Offset, end, base.DeleteAtCaret,
            () => end - cursor.Offset == 1 || Buffer.ProbeNextCharacterOffset(cursor) == end));
    }

    private void CompleteDeletion((string Prefix, string Tail, uint Caret)? deleted)
    {
        if (deleted is { } remainder) RecordDeletion(remainder.Prefix + remainder.Tail, remainder.Caret);
    }

    private void RecordDeletion(string remaining, uint caret)
    {
        Buffer.ReplaceText(remaining);
        Buffer.SetCursorByOffset(caret);
    }

    private (string Prefix, string Tail, uint Caret)? DeleteWithTerminalTail(uint start, uint end, Action delete,
        Func<bool>? reachesTerminal = null)
    {
        // At document end the pin splits by weight with left bias, so all terminal
        // zero-weight leaves go into the deleted side. The full checked display
        // range identifies the omitted terminal bytes before any edit.
        // A range starting at zero keeps native semantics (including a full clear).
        if (start == 0 || start >= end || end != Buffer.DocumentLength)
        {
            delete();
            return null;
        }
        string original = EditorDocument.Text;
        string? tail = GetTerminalTail(original, end);
        if (tail is not null && reachesTerminal?.Invoke() == false) tail = null;
        delete();
        if (tail is null) return null;
        string remaining = EditorDocument.Text;
        if (remaining == original) return null;

        uint caret = CursorOffset;
        Buffer.Undo();
        if (EditorDocument.Text != original) throw new InvalidOperationException("Native input deletion could not be rolled back.");
        // If a subsequent checked replacement fails, the widget must never replay
        // the destructive trial now at the native redo head.
        redoStepsBeforeRejected = 0;
        return (remaining, tail, caret);
    }

    private string? GetTerminalTail(string original, uint end)
    {
        // In pinned extractTextBetweenOffsets, findByWeight(0) skips leading
        // zero-weight leaves, then the walk copies whole leaves until the final
        // display column. Only the two edges can be omitted; the copy between
        // them is contiguous. ABI 2 doesn't return its byte position: require
        // a unique exact match before using the bytes following it.
        string displayRange = Buffer.GetTextRange(0, end);
        if (displayRange.Length == 0 || displayRange.Length >= original.Length) return null;
        int first = original.IndexOf(displayRange, StringComparison.Ordinal);
        if (first < 0 || first != original.LastIndexOf(displayRange, StringComparison.Ordinal)) return null;
        int afterRange = first + displayRange.Length;
        return afterRange < original.Length ? original[afterRange..] : null;
    }

    protected override void InsertPreparedText(string text)
    {
        (uint Start, uint End)? selection = View.Selection;
        uint caret = CursorOffset;
        string original = EditorDocument.Text;
        bool placeholderSelection = selection is { } rangeOutside && rangeOutside.End > Buffer.DocumentLength;
        if (!placeholderSelection && selection is { } selected)
        {
            var deleted = DeleteWithTerminalTail(selected.Start, selected.End, View.DeleteSelection);
            ClearEditorSelection();
            if (deleted is { } remainder)
            {
                if (TryInsertBeforeTerminalTail(remainder.Prefix, remainder.Tail, text, remainder.Caret, replacedSelection: true)) return;
                Buffer.SetCursorByOffset(caret);
                Select(selected.Start, selected.End, View.SelectionBackground, View.SelectionForeground);
                redoStepsBeforeRejected = 0;
                return;
            }
        }
        string remaining = EditorDocument.Text;
        int[] boundaries = StringInfo.ParseCombiningCharacters(text);
        // Only the splice boundaries can merge incoming clusters with existing ones. Trial the bounded
        // candidate in the SAME native editor, then inspect its complete text. Display-column ranges
        // cannot locate all zero-column chunk boundaries, so never use them to predict/construct a splice.
        int capacity = Math.Max(0, maxLength - Length(remaining));
        int count = (int)Math.Min(boundaries.Length, (long)capacity + 2);
        for (; count > 0; count--)
        {
            string candidate = count == boundaries.Length ? text : text[..boundaries[count]];
            Buffer.Insert(candidate);
            if (Length(EditorDocument.Text) <= maxLength)
            {
                if (placeholderSelection) ClearEditorSelection();
                redoStepsBeforeRejected = null;
                return;
            }
            Buffer.Undo(); // No callbacks/layout can observe the oversized trial.
            if (EditorDocument.Text != remaining) throw new InvalidOperationException("Native input insertion could not be rolled back.");
        }
        if (remaining != original)
        {
            Buffer.Undo();
            if (EditorDocument.Text != original) throw new InvalidOperationException("Native input selection deletion could not be rolled back.");
        }
        Buffer.SetCursorByOffset(caret);
        if (selection is null && caret != 0 && caret == Buffer.DocumentLength && GetTerminalTail(original, caret) is { } tail)
        {
            if (TryInsertBeforeTerminalTail(original[..^tail.Length], tail, text, caret, replacedSelection: false)) return;
        }
        if (selection is { } range) Select(range.Start, range.End, View.SelectionBackground, View.SelectionForeground);
        redoStepsBeforeRejected = 0;
    }

    private bool TryInsertBeforeTerminalTail(string prefix, string tail, string text, uint deletionCaret, bool replacedSelection)
    {
        // The checked range proved the terminal bytes, which have no separate caret
        // position. Use undoable replace for this bounded one-row case only.
        int[] boundaries = StringInfo.ParseCombiningCharacters(text);
        string deleted = prefix + tail;
        int capacity = Math.Max(0, maxLength - Length(deleted));
        for (int count = (int)Math.Min(boundaries.Length, (long)capacity + 2); count > 0; count--)
        {
            string inserted = count == boundaries.Length ? text : text[..boundaries[count]];
            string next = prefix + inserted + tail;
            if (Length(next) > maxLength) continue;
            if (replacedSelection)
                RecordDeletion(deleted, deletionCaret);
            Buffer.ReplaceText(next);
            Buffer.SetCursorByOffset(Buffer.EndOfLine.Offset);
            redoStepsBeforeRejected = null;
            return true;
        }
        return false;
    }

    public override bool Undo() => Edit(() =>
    {
        ClearEditorSelection();
        if (Buffer.CanUndo)
        {
            Buffer.Undo();
            if (redoStepsBeforeRejected is { } steps) redoStepsBeforeRejected = steps + 1;
        }
        Publish(EditorChangeKind.Content);
        return true;
    });

    /// <summary>Replays valid native history. Returns false without changing text/selection at a rejected
    /// operation's redo boundary; neither trial insertions nor temporary selection deletions are exposed.</summary>
    public override bool Redo() => Edit(() =>
    {
        if (redoStepsBeforeRejected == 0) return false;
        uint caret = CursorOffset;
        string previous = Value;
        bool canRedo = Buffer.CanRedo;
        Buffer.Redo();
        if (Length(Value) > maxLength)
        {
            // An undone trial may be the native redo branch. Keep valid history, but do not expose
            // that trial or truncate an unrelated suffix when applications invoke the widget action.
            Buffer.Undo();
            if (Value != previous) throw new InvalidOperationException("Native input redo could not be rolled back.");
            Buffer.SetCursorByOffset(caret);
            redoStepsBeforeRejected = 0;
            Publish(EditorChangeKind.Content);
            return false;
        }
        if (canRedo && redoStepsBeforeRejected is { } steps) redoStepsBeforeRejected = steps - 1;
        ClearEditorSelection();
        Publish(EditorChangeKind.Content);
        return true;
    });

    protected override void Publish(EditorChangeKind kind)
    {
        // Native and .NET may segment a cross-insertion ZWJ sequence differently. Even deletion can
        // increase our documented grapheme count. Repair before any observer sees the edit, and drop
        // history so undo/redo cannot expose an out-of-bounds intermediate native document.
        string current = Value;
        string constrained = Truncate(Normalize(current), maxLength);
        if (current != constrained)
        {
            uint caret = CursorOffset;
            ResetText(constrained);
            redoStepsBeforeRejected = null;
            Buffer.SetCursorByOffset(Math.Min(caret, Buffer.EndOfLine.Offset));
        }
        // Any new native edit (including a no-op deletion checkpoint) replaces its redo branch.
        // Movement leaves it intact. History traversal maintains the boundary count above.
        if (!Buffer.CanRedo) redoStepsBeforeRejected = null;
        // Snapshot and report the completed widget mutation before the outer edit scope delivers
        // the queued native invalidation signals, including on hidden or detached inputs.
        try { NotifyInput(); }
        finally { if (!IsDisposed) base.Publish(kind); }
    }

    private void NotifyInput()
    {
        string current = Value;
        if (current == observedValue) return;
        observedValue = current;
        EditorDocument.BeforeNotifications(() => Raise(inputChanged, new(current)));
    }

    protected override void OnPaste(PasteEventArgs paste) => InsertText(StripAnsi(paste.Text));

    // Same paste filtering as the old runtime regex, without rooting the dynamic
    // regular expression compiler in the trimmed/headless widget path.
    private static string StripAnsi(string text)
    {
        StringBuilder? result = null;
        int copied = 0;
        bool noStringTerminator = false;
        for (int i = 0; i < text.Length;)
        {
            int end = i;
            if (text[i] == '\u009b') end = CsiEnd(text, i + 1);
            else if (text[i] == '\x1b' && i + 1 < text.Length)
            {
                char next = text[i + 1];
                if (next is >= '@' and <= '_') end = i + 2; // Includes an incomplete 7-bit CSI/string introducer.
                if (next == '[' && CsiEnd(text, i + 2) is var csi && csi >= 0) end = csi;
                if (!noStringTerminator && next is (']' or 'P' or 'X' or '^' or '_'))
                {
                    noStringTerminator = true;
                    for (int j = i + 2; j < text.Length; j++)
                    {
                        if (text[j] != '\a' && (text[j] != '\x1b' || j + 1 == text.Length || text[j + 1] != '\\')) continue;
                        end = j + (text[j] == '\a' ? 1 : 2);
                        noStringTerminator = false;
                        break;
                    }
                }
            }
            if (end <= i) { i++; continue; }
            (result ??= new StringBuilder(text.Length)).Append(text, copied, i - copied);
            copied = i = end;
        }
        return result is null ? text : result.Append(text, copied, text.Length - copied).ToString();
    }

    private static int CsiEnd(string text, int at)
    {
        while (at < text.Length && text[at] is >= '0' and <= '?') at++;
        while (at < text.Length && text[at] is >= ' ' and <= '/') at++;
        return at < text.Length && text[at] is >= '@' and <= '~' ? at + 1 : -1;
    }

    protected override void CommitFocusedValue(FocusChangeReason reason) => Commit(Value);

    internal override Action? PrepareFocusGain()
    {
        if (!EditorDocument.IsLive) return null;
        string baseline = Value;
        return () => committedValue = baseline;
    }

    private void Commit(string current)
    {
        if (current == committedValue) return;
        committedValue = current;
        Raise(valueCommitted, new(current));
    }

    public override bool Submit() => Mutate(() =>
    {
        string current = Value;
        int length = Length(current);
        if (length < minLength || length > maxLength) return false;
        Commit(current);
        if (IsDisposed) return true;
        Raise(enterPressed, new(current));
        if (!IsDisposed) base.Submit();
        return true;
    });

    private void Raise(EventHandler<InputValueEventArgs>? handlers, InputValueEventArgs args)
    {
        if (handlers is null) return;
        foreach (EventHandler<InputValueEventArgs> handler in handlers.GetInvocationList())
        {
            if (IsDisposed) return;
            handler(this, args);
        }
    }

    private static int Length(string value) => StringInfo.ParseCombiningCharacters(value).Length;

    private static string Truncate(string value, int limit)
    {
        int[] boundaries = StringInfo.ParseCombiningCharacters(value);
        return boundaries.Length <= limit ? value : value[..boundaries[limit]];
    }

    private static string Normalize(string value) => value.Replace("\r", "").Replace("\n", "")
        .Replace("\v", "").Replace("\f", "").Replace("\u0085", "").Replace("\u2028", "").Replace("\u2029", "");

    private static void ValidateLengths(int min, int max)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(min);
        ArgumentOutOfRangeException.ThrowIfNegative(max);
        if (min > max) throw new ArgumentException("MinLength cannot exceed MaxLength.");
    }

    protected override void DisposeResources()
    {
        inputChanged = valueCommitted = enterPressed = null;
        base.DisposeResources();
    }
}
