using System.Globalization;
using System.Text.RegularExpressions;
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
            .. TextareaRenderable.DefaultKeyBindings.Where(binding => binding.Key != "enter" || binding.Modifiers != KeyModifiers.None),
            new("enter", TextareaAction.Submit),
            new("linefeed", TextareaAction.Submit),
        ]);

    public new static KeyBindingMap<TextareaAction> DefaultKeyMap { get; } = new(DefaultKeyBindings);
    protected override IReadOnlyList<KeyBinding<TextareaAction>> EditingDefaults => DefaultKeyBindings;

    private static readonly Regex AnsiSequences = new(
        @"\x1B(?:\[[0-?]*[ -/]*[@-~]|[\]PX^_][\s\S]*?(?:\x07|\x1B\\)|[@-_])|\x9B[0-?]*[ -/]*[@-~]",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private int minLength, maxLength = 1000;
    private string observedValue = "", committedValue = "";
    private bool initializing = true;
    // Number of legitimate redo checkpoints before the rejected operation's internal branch.
    // Null means there is no rejected-operation boundary. Native owns all actual history/text.
    private int? redoStepsBeforeRejected;
    private EventHandler<InputValueEventArgs>? inputChanged, valueCommitted, enterPressed;

    public InputRenderable(RenderContext context, string? id = null) : this(context, id, null) { }
    public InputRenderable(RenderContext context, InputOptions options) : this(context, null, options) { }

    public InputRenderable(RenderContext context, string? id, InputOptions? options)
        : base(context, id, ToTextareaOptions(options))
    {
        minLength = options?.MinLength ?? 0;
        maxLength = options?.MaxLength ?? 1000;
        Layout = new();
        base.WrapMode = WrapMode.None;
        // Rebuild with the input defaults, including when applications later replace bindings/aliases.
        KeyBindings = options?.KeyBindings ?? Array.Empty<KeyBinding<TextareaAction>>();
        Value = options?.Value ?? "";
        observedValue = committedValue = Value;
        GotFocus += (_, _) => committedValue = Value;
        initializing = false;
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
        set
        {
            CheckMutable();
            ArgumentNullException.ThrowIfNull(value);
            string next = Truncate(Normalize(value), maxLength);
            if (base.Text == next) return;
            redoStepsBeforeRejected = null;
            ReplaceText(next);
            View.ClearSelection();
            Buffer.Cursor = (0, Buffer.EndOfLine.Column);
            Publish(EditorChangeKind.Content);
        }
    }

    /// <summary>Input has no separate initial-value state. Set Value to replace its text.</summary>
    public override string? InitialValue { get => Value; set { CheckMutable(); } }

    public override string? Placeholder
    {
        get => base.Placeholder;
        set => base.Placeholder = Normalize(value ?? "");
    }

    /// <summary>Height/min/max height are always one cell; vertical padding and flex growth/shrink are disabled.
    /// Width, horizontal padding, margins and positioning remain application-controlled.</summary>
    public override LayoutOptions Layout
    {
        get => base.Layout;
        set
        {
            CheckMutable();
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            base.Layout = value with
            {
                Height = 1, MinHeight = 1, MaxHeight = 1, FlexGrow = 0, FlexShrink = 0,
                Padding = value.Padding with { Top = 0, Bottom = 0 },
            };
        }
    }

    /// <summary>Inputs never wrap. Other defined modes are ignored, including via a base reference.</summary>
    public override WrapMode WrapMode
    {
        get => base.WrapMode;
        set
        {
            CheckMutable();
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            base.WrapMode = WrapMode.None;
        }
    }

    /// <summary>Minimum grapheme count for Submit/Enter (inclusive). Does not block edits or blur commits.</summary>
    public int MinLength
    {
        get { Check(); return minLength; }
        set { CheckMutable(); ValidateLengths(value, maxLength); minLength = value; }
    }

    /// <summary>Maximum grapheme count (inclusive). Zero permits only empty text. Reducing the limit truncates
    /// the value if necessary and clears history so Undo/Redo cannot restore an out-of-bounds document.</summary>
    public int MaxLength
    {
        get { Check(); return maxLength; }
        set
        {
            CheckMutable();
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
        }
    }

    /// <summary>Raised synchronously once per effective widget edit/replacement, including delete/undo/redo.
    /// No-ops and caret movement do not notify. The inherited Changed event remains the native drained signal.</summary>
    public event EventHandler<InputValueEventArgs> InputChanged
    {
        add { Check(); inputChanged += value; }
        remove { Check(); inputChanged -= value; }
    }

    /// <summary>Raised for a changed value on successful Submit, focus switching, explicit blur, hide or detach.
    /// Disposal and becoming unfocusable do not commit. A commit precedes EnterPressed/LostFocus.</summary>
    public event EventHandler<InputValueEventArgs> ValueCommitted
    {
        add { Check(); valueCommitted += value; }
        remove { Check(); valueCommitted -= value; }
    }

    /// <summary>Raised on every successful Submit/Enter, even when the value has not changed.</summary>
    public event EventHandler<InputValueEventArgs> EnterPressed
    {
        add { Check(); enterPressed += value; }
        remove { Check(); enterPressed -= value; }
    }

    protected override bool AllowsNewLine => false;

    protected override string PrepareInsertion(string text) => Normalize(text);

    protected override void InsertPreparedText(string text)
    {
        (uint Start, uint End)? selection = View.Selection;
        uint caret = CursorOffset;
        string original = Value;
        if (selection is not null)
        {
            View.DeleteSelection();
            View.ClearSelection();
        }
        string remaining = Value;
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
            if (Length(Value) <= maxLength)
            {
                redoStepsBeforeRejected = null;
                return;
            }
            Buffer.Undo(); // No callbacks/layout can observe the oversized trial.
            if (Value != remaining) throw new InvalidOperationException("Native input insertion could not be rolled back.");
        }
        if (remaining != original)
        {
            Buffer.Undo();
            if (Value != original) throw new InvalidOperationException("Native input selection deletion could not be rolled back.");
        }
        Buffer.SetCursorByOffset(caret);
        if (selection is { } range) Select(range.Start, range.End, Color.Rgb(0x26, 0x4f, 0x78), Color.White);
        redoStepsBeforeRejected = 0;
    }

    public override bool Undo()
    {
        CheckMutable();
        View.ClearSelection();
        if (Buffer.CanUndo)
        {
            Buffer.Undo();
            if (redoStepsBeforeRejected is { } steps) redoStepsBeforeRejected = steps + 1;
        }
        Publish(EditorChangeKind.Content);
        return true;
    }

    /// <summary>Replays valid native history. Returns false without changing text/selection at a rejected
    /// operation's redo boundary; neither trial insertions nor temporary selection deletions are exposed.</summary>
    public override bool Redo()
    {
        CheckMutable();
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
        View.ClearSelection();
        Publish(EditorChangeKind.Content);
        return true;
    }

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
            ReplaceText(constrained);
            redoStepsBeforeRejected = null;
            View.ClearSelection();
            Buffer.SetCursorByOffset(Math.Min(caret, Buffer.EndOfLine.Offset));
        }
        // Any new native edit (including a no-op deletion checkpoint) replaces its redo branch.
        // Movement leaves it intact. History traversal maintains the boundary count above.
        if (!Buffer.CanRedo) redoStepsBeforeRejected = null;
        // Snapshot and report the completed widget mutation before base.Publish can synchronously
        // invoke reentrant Changed handlers for hidden/detached editors.
        try { NotifyInput(); }
        finally { if (!IsDisposed) base.Publish(kind); }
    }

    private void NotifyInput()
    {
        string current = Value;
        if (current == observedValue) return;
        observedValue = current;
        if (!initializing) Raise(inputChanged, new(current));
    }

    protected override void OnPaste(PasteEventArgs paste) => InsertText(AnsiSequences.Replace(paste.Text, ""));

    protected override void CommitFocusedValue(FocusChangeReason reason) => Commit(Value);

    private void Commit(string current)
    {
        if (current == committedValue) return;
        committedValue = current;
        Raise(valueCommitted, new(current));
    }

    public override bool Submit()
    {
        CheckMutable();
        string current = Value;
        int length = Length(current);
        if (length < minLength || length > maxLength) return false;
        Commit(current);
        if (IsDisposed) return true;
        Raise(enterPressed, new(current));
        if (!IsDisposed) base.Submit();
        return true;
    }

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
