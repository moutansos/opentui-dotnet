using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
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
        public StyledText? StyledPlaceholder { get; set; }
        public Color? PlaceholderColor { get; set; }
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
        new("backspace", KeyModifiers.Meta, TextareaAction.DeleteWordBackward),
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
        new("linefeed", TextareaAction.Newline),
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
    private bool editorFocused;
    private string? placeholder;
    private Color placeholderColor;
    private bool initialValueSet;
    private EventHandler<TextareaSubmitEventArgs>? submitHandlers;
    private StyledText? styledPlaceholder;

    private int mappingSuspensions;
    private IReadOnlyList<KeyBinding<TextareaAction>> keyBindings = Array.Empty<KeyBinding<TextareaAction>>();
    private IReadOnlyDictionary<string, string> keyAliasMap = new Dictionary<string, string>();
    private KeyBindingMap<TextareaAction> keyMap = null!;

    public TextareaRenderable(RenderContext context, string? id = null)
        : this(context, id, null) { }

    public TextareaRenderable(RenderContext context, TextareaOptions options)
        : this(context, null, options) { }

    public TextareaRenderable(RenderContext context, string? id, TextareaOptions? options)
        : this(context, id, options, DefaultKeyBindings) { }

    private protected TextareaRenderable(RenderContext context, string? id, TextareaOptions? options,
        IReadOnlyList<KeyBinding<TextareaAction>> defaults, Action<TextareaRenderable>? initialize = null,
        LayoutOptions? layout = null, WrapMode wrap = WrapMode.Word)
        : base(context, id, node => ((TextareaRenderable)node).Initialize(options, defaults, initialize), layout, wrap) { }

    private void Initialize(TextareaOptions? options, IReadOnlyList<KeyBinding<TextareaAction>> defaults, Action<TextareaRenderable>? initialize)
    {
        Color text = options?.TextColor ?? Color.White;
        Color back = options?.BackgroundColor ?? Color.Transparent;
        text.ValidatePacked(nameof(TextareaOptions.TextColor));
        back.ValidatePacked(nameof(TextareaOptions.BackgroundColor));
        Color focusedText = options?.FocusedTextColor ?? text;
        Color focusedBack = options?.FocusedBackgroundColor ?? back;
        focusedText.ValidatePacked(nameof(TextareaOptions.FocusedTextColor));
        focusedBack.ValidatePacked(nameof(TextareaOptions.FocusedBackgroundColor));
        unfocusedForeground = text;
        unfocusedBackground = back;
        focusedForeground = focusedText;
        focusedBackground = focusedBack;
        styledPlaceholder = options?.StyledPlaceholder;
        placeholder = styledPlaceholder?.ToString() ?? options?.Placeholder;
        placeholderColor = options?.PlaceholderColor ?? Color.Rgb(0x66, 0x66, 0x66);
        ApplyPlaceholder(placeholder, styledPlaceholder, placeholderColor);

        SetStyle(text, back, TextAttributes.None, invalidate: false);

        keyAliasMap = new Dictionary<string, string>(options?.KeyAliasMap ?? new Dictionary<string, string>(), StringComparer.Ordinal).AsReadOnly();
        keyBindings = options?.KeyBindings is null ? Array.Empty<KeyBinding<TextareaAction>>() : Array.AsReadOnly(options.KeyBindings.ToArray());
        keyMap = BuildKeyMap(defaults, keyBindings, keyAliasMap);

        if (options?.OnSubmit is { } handler)
        {
            submitHandlers += (_, __) => handler(new TextareaSubmitEventArgs());
        }

        if (options?.InitialValue is { } value)
        {
            ResetText(value);
            initialValueSet = true;
        }

        initialize?.Invoke(this);
    }

    // ---------- colors ----------
    internal override void ApplyAcceptedFocus(bool value)
    {
        if (editorFocused == value) return;
        editorFocused = value;
        if (!EditorDocument.IsLive || !Context.Session.AcceptsSceneOperations) return;
        SetStyle(value ? focusedForeground : unfocusedForeground, value ? focusedBackground : unfocusedBackground,
            Attributes, invalidate: false);
    }

    // shadow properties for unfocused colors
    public new Color Foreground
    {
        get => Read(() => unfocusedForeground);
        set => Mutate(() =>
        {
            value.ValidatePacked(nameof(value));
            if (!editorFocused) SetStyle(value, unfocusedBackground, Attributes);
            unfocusedForeground = value;
        });
    }

    public new Color Background
    {
        get => Read(() => unfocusedBackground);
        set => Mutate(() =>
        {
            value.ValidatePacked(nameof(value));
            if (!editorFocused) SetStyle(unfocusedForeground, value, Attributes);
            unfocusedBackground = value;
        });
    }

    public Color TextColor
    {
        get => Foreground;
        set { Foreground = value; }
    }

    public Color BackgroundColor
    {
        get => Background;
        set { Background = value; }
    }

    public Color FocusedForeground
    {
        get => Read(() => focusedForeground);
        set => Mutate(() =>
        {
            value.ValidatePacked(nameof(value));
            if (editorFocused) SetStyle(value, focusedBackground, Attributes);
            focusedForeground = value;
        });
    }

    public Color FocusedBackground
    {
        get => Read(() => focusedBackground);
        set => Mutate(() =>
        {
            value.ValidatePacked(nameof(value));
            if (editorFocused) SetStyle(focusedForeground, value, Attributes);
            focusedBackground = value;
        });
    }

    public Color FocusedForegroundColor
    {
        get => FocusedForeground;
        set { FocusedForeground = value; }
    }

    public Color FocusedBackgroundColor
    {
        get => FocusedBackground;
        set { FocusedBackground = value; }
    }

    public virtual string? Placeholder
    {
        get => Read(() => placeholder);
        set => Mutate(() =>
        {
            if (styledPlaceholder is null && placeholder == value) return;
            ApplyPlaceholder(value, null, placeholderColor);
            styledPlaceholder = null;
            placeholder = value;
            Context.Invalidate();
        });
    }

    /// <summary>Explicit styles go to the native placeholder. Null clears it; assigning Placeholder switches to plain text.</summary>
    public virtual StyledText? StyledPlaceholder
    {
        get => Read(() => styledPlaceholder);
        set => Mutate(() =>
        {
            string? plain = value?.ToString();
            ApplyPlaceholder(plain, value, placeholderColor);
            styledPlaceholder = value;
            placeholder = plain;
            Context.Invalidate();
        });
    }

    public Color PlaceholderColor
    {
        get => Read(() => placeholderColor);
        set => Mutate(() =>
        {
            if (placeholderColor == value) return;
            if (styledPlaceholder is null) ApplyPlaceholder(placeholder, null, value);
            placeholderColor = value;
            Context.Invalidate();
        });
    }

    // ---------- key bindings ----------
    public static KeyBindingMap<TextareaAction> DefaultKeyMap { get; } = new(DefaultKeyBindings);

    protected virtual IReadOnlyList<KeyBinding<TextareaAction>> EditingDefaults => DefaultKeyBindings;

    public IReadOnlyList<KeyBinding<TextareaAction>> KeyBindings
    {
        get => Read(() => keyBindings);
        set => Mutate(() =>
        {
            ArgumentNullException.ThrowIfNull(value);
            KeyBinding<TextareaAction>[] copy = [.. value];
            keyMap = BuildKeyMap(EditingDefaults, copy, keyAliasMap);
            keyBindings = Array.AsReadOnly(copy);
        });
    }

    public IReadOnlyDictionary<string, string> KeyAliasMap
    {
        get => Read(() => keyAliasMap);
        set => Mutate(() =>
        {
            ArgumentNullException.ThrowIfNull(value);
            Dictionary<string, string> copy = new(value, StringComparer.Ordinal);
            keyMap = BuildKeyMap(EditingDefaults, keyBindings, copy);
            keyAliasMap = copy.AsReadOnly();
        });
    }

    public KeyBindingMap<TextareaAction> KeyMap => Read(() => keyMap);

    private static KeyBindingMap<TextareaAction> BuildKeyMap(IReadOnlyList<KeyBinding<TextareaAction>> defaults,
        IReadOnlyList<KeyBinding<TextareaAction>> bindings, IReadOnlyDictionary<string, string> aliases)
    {
        var map = new KeyBindingMap<TextareaAction>(defaults, bindings, aliases);
        foreach (var binding in map.Bindings)
            if (!Enum.IsDefined(binding.Action)) throw new ArgumentOutOfRangeException(nameof(bindings));
        return map;
    }

    public virtual string? InitialValue
    {
        get => Text;
        set => EditDocumentReplacement(() =>
        {
            if (!initialValueSet && value is not null)
            {
                // Reserve the one-shot assignment before delivering a reentrant native notification.
                ResetText(value);
                initialValueSet = true;
                Publish(EditorChangeKind.Content);
            }
        });
    }

    // ---------- events ----------
    public event EventHandler<TextareaSubmitEventArgs> Submitted
    {
        add => Mutate(() => submitHandlers += value);
        remove => Mutate(() => submitHandlers -= value);
    }

    // ---------- movements ----------
    public bool MoveLeft(bool select = false) => MoveEditorHorizontal(false, select);
    public void MoveCursorLeft(bool select = false) => MoveLeft(select);
    public bool MoveRight(bool select = false) => MoveEditorHorizontal(true, select);
    public void MoveCursorRight(bool select = false) => MoveRight(select);
    public bool MoveUp(bool select = false) => MoveEditorVertical(false, select);
    public void MoveCursorUp(bool select = false) => MoveUp(select);
    public bool MoveDown(bool select = false) => MoveEditorVertical(true, select);
    public void MoveCursorDown(bool select = false) => MoveDown(select);
    public bool MoveWordForward(bool select = false) => MoveEditorWord(true, select);
    public bool MoveWordBackward(bool select = false) => MoveEditorWord(false, select);
    public bool GotoLineHome(bool select = false) => MoveEditorLineBoundary(false, select);
    public bool GotoLineEnd(bool select = false) => MoveEditorLineBoundary(true, select);
    public bool GotoVisualLineHome(bool select = false) => MoveEditorVisualLineBoundary(false, select);
    public bool GotoVisualLineEnd(bool select = false) => MoveEditorVisualLineBoundary(true, select);
    public bool GotoBufferHome(bool select = false) => MoveEditorBufferBoundary(false, select);
    public bool GotoBufferEnd(bool select = false) => MoveEditorBufferBoundary(true, select);
    public bool SelectAll() => SelectWholeEditor();

    // move cursor helpers used by action map names
    public new bool MoveToLineStart() { base.MoveToLineStart(); return true; }
    public new bool MoveToLineEnd() { base.MoveToLineEnd(); return true; }

    // ---------- deletions ----------
    public bool DeleteLine() => DeleteEditorLine();
    public bool DeleteToLineEnd() => DeleteToEditorLineBoundary(true);
    public bool DeleteToLineStart() => DeleteToEditorLineBoundary(false);

    public new bool Backspace() { base.Backspace(); return true; }
    public new bool Delete() { base.Delete(); return true; }

    public new bool InsertText(string text)
    {
        base.InsertText(text);
        return true;
    }

    public new bool NewLine() => InsertEditorNewLine();
    public bool DeleteWordForward() => DeleteEditorWord(true);
    public bool DeleteWordBackward() => DeleteEditorWord(false);
    public virtual bool Undo() => UndoEditor();
    public virtual bool Redo() => RedoEditor();

    public virtual bool Submit() => Mutate(() =>
    {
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
    });

    // ---------- input ----------
    internal Action SuspendKeyMappings()
    {
        mappingSuspensions++;
        return () => mappingSuspensions--;
    }

    protected override void OnKeyDown(KeyEventArgs key)
    {
        if (key.Kind == KeyEventKind.Release || Traits.Suspend) return;
        if (mappingSuspensions == 0 && keyMap.TryGetAction(key, out TextareaAction action))
        {
            PerformEditingAction(action);
            return;
        }

        if ((key.Modifiers & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Super | KeyModifiers.Hyper)) == 0)
        {
            if (key.Key == "space")
            {
                InsertText(" ");
                return;
            }

            if (key.Text is { Length: > 0 } text && !text.Any(char.IsControl)) InsertText(text);
        }
    }

    protected override void OnPaste(PasteEventArgs paste)
    {
        InsertText(paste.Text);
    }

    private void ApplyPlaceholder(string? text, StyledText? styled, Color color) => EditorTextView.SetPlaceholder(styled ??
        (string.IsNullOrEmpty(text) ? new StyledText() : new StyledText([StyledText.Fg(color, text)])));

    protected override void DisposeResources()
    {
        submitHandlers = null;
        base.DisposeResources();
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
}
