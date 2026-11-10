using System.Collections.ObjectModel;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Renderables;

/// <summary>One list or tab entry. <see cref="Value"/> is the application's typed payload, returned with selection and activation events.</summary>
public sealed record SelectOption<TValue>(string Name, string Description, TValue Value)
{
    public string Name { get; init => field = value ?? throw new ArgumentNullException(nameof(Name)); }
        = Name ?? throw new ArgumentNullException(nameof(Name));

    public string Description { get; init => field = value ?? throw new ArgumentNullException(nameof(Description)); }
        = Description ?? throw new ArgumentNullException(nameof(Description));
}

/// <summary>Keyboard actions of <see cref="SelectRenderable{TValue}"/>: upstream <c>move-up</c>, <c>move-down</c>,
/// <c>move-up-fast</c>, <c>move-down-fast</c> and <c>select-current</c>.</summary>
public enum SelectAction { MoveUp, MoveDown, MoveUpFast, MoveDownFast, SelectCurrent }

/// <summary>Non-generic members shared by every <see cref="SelectRenderable{TValue}"/>.</summary>
public static class SelectRenderable
{
    /// <summary>Up/<c>k</c> and Down/<c>j</c> move one option, Shift+Up/Down move <c>FastScrollStep</c> options,
    /// and Enter or Linefeed activate the selected option. Keypad Enter and arrows match through <see cref="KeyAliases.Default"/>.</summary>
    public static IReadOnlyList<KeyBinding<SelectAction>> DefaultKeyBindings { get; } = Array.AsReadOnly(new KeyBinding<SelectAction>[]
    {
        new("up", SelectAction.MoveUp),
        new("k", SelectAction.MoveUp),
        new("down", SelectAction.MoveDown),
        new("j", SelectAction.MoveDown),
        new("up", KeyModifiers.Shift, SelectAction.MoveUpFast),
        new("down", KeyModifiers.Shift, SelectAction.MoveDownFast),
        new("enter", SelectAction.SelectCurrent),
        new("linefeed", SelectAction.SelectCurrent),
    });

    /// <summary>Maps are immutable, so selects without custom bindings or aliases share this one.</summary>
    internal static KeyBindingMap<SelectAction> DefaultKeyMap { get; } = new(DefaultKeyBindings);
}

/// <summary>The selection changed: its index, or the option at an unchanged index after <c>Options</c> was replaced.
/// Raised after the new state is stored and a render is requested.</summary>
public sealed class SelectionChangedEventArgs<TValue> : EventArgs
{
    internal SelectionChangedEventArgs(int previousIndex, int index, SelectOption<TValue>? option)
    {
        PreviousIndex = previousIndex;
        Index = index;
        Option = option;
    }

    /// <summary>The index before the change. Equal to <see cref="Index"/> when replacement changed only the option.</summary>
    public int PreviousIndex { get; }
    public int Index { get; }
    /// <summary>The option now selected, or null when there are no options.</summary>
    public SelectOption<TValue>? Option { get; }
}

/// <summary>The selected option was activated (Enter by default). Activation does not change the selection.</summary>
public sealed class ItemSelectedEventArgs<TValue> : EventArgs
{
    internal ItemSelectedEventArgs(int index, SelectOption<TValue> option)
    {
        Index = index;
        Option = option;
    }

    public int Index { get; }
    public SelectOption<TValue> Option { get; }
}

/// <summary>A focusable list of options with one selected index, a keyboard-driven default and typed events.
/// Navigation raises <see cref="SelectionChanged"/>; activation raises <see cref="ItemSelected"/>. Options are drawn
/// with native text into the content box. The select has no intrinsic size: give it a height, as upstream does.</summary>
public class SelectRenderable<TValue> : Renderable
{
    private static readonly Color ScrollIndicatorColor = Color.Rgb(0x66, 0x66, 0x66);
    private readonly OptionSelection<TValue> selection = new();
    private Color backgroundColor = Color.Transparent;
    private Color textColor = Color.White;
    private Color focusedBackgroundColor = Color.Rgb(0x1a, 0x1a, 0x1a);
    private Color focusedTextColor = Color.White;
    private Color selectedBackgroundColor = Color.Rgb(0x33, 0x44, 0x55);
    private Color selectedTextColor = Color.Rgb(0xff, 0xff, 0x00);
    private Color descriptionColor = Color.Rgb(0x88, 0x88, 0x88);
    private Color selectedDescriptionColor = Color.Rgb(0xcc, 0xcc, 0xcc);
    private bool showScrollIndicator, wrapSelection;
    private bool showDescription = true, showSelectionIndicator = true;
    private int itemSpacing, fastScrollStep = 5;
    private ReadOnlyCollection<KeyBinding<SelectAction>> keyBindings = ReadOnlyCollection<KeyBinding<SelectAction>>.Empty;
    private IReadOnlyDictionary<string, string> keyAliasMap = ReadOnlyDictionary<string, string>.Empty;
    private KeyBindingMap<SelectAction> keyMap = SelectRenderable.DefaultKeyMap;
    private EventHandler<SelectionChangedEventArgs<TValue>>? selectionChanged;
    private EventHandler<ItemSelectedEventArgs<TValue>>? itemSelected;

    /// <summary>Creates a focusable select with no options.</summary>
    public SelectRenderable(RenderContext context, string? id = null) : base(context, id) => Focusable = true;

    protected override bool CanHaveChildren => false;

    /// <summary>An owned read-only copy of the assigned options. Replacement keeps a still-valid index and clamps it
    /// otherwise (to 0 when empty). <see cref="SelectionChanged"/> is raised when that changes the index or the selected
    /// option; an equal option at the same index raises nothing.</summary>
    public IReadOnlyList<SelectOption<TValue>> Options
    {
        get { Check(); return selection.Options; }
        set
        {
            CheckMutable();
            SelectionChangedEventArgs<TValue>? change = selection.Replace(value);
            if (change is null) RequestRender();
            else NotifySelection(change);
        }
    }

    /// <summary>The selected index, 0 when there are no options. Assignment clamps into range and raises
    /// <see cref="SelectionChanged"/> when the index changes. In an initializer, assign <see cref="Options"/> first.</summary>
    public int SelectedIndex
    {
        get { Check(); return selection.Index; }
        set
        {
            CheckMutable();
            NotifySelection(selection.Select(value));
        }
    }

    /// <summary>The option at <see cref="SelectedIndex"/>, or null when there are no options.</summary>
    public SelectOption<TValue>? SelectedOption { get { Check(); return Current; } }

    /// <summary>Raised after navigation, assignment or option replacement changes <see cref="SelectedIndex"/> or
    /// <see cref="SelectedOption"/>. Movement that stays on the same index, such as Up on the first option, raises nothing.</summary>
    public event EventHandler<SelectionChangedEventArgs<TValue>> SelectionChanged
    {
        add { Check(); selectionChanged += value; }
        remove { Check(); selectionChanged -= value; }
    }

    /// <summary>Raised by <see cref="SelectCurrent"/> (Enter by default) when an option exists.</summary>
    public event EventHandler<ItemSelectedEventArgs<TValue>> ItemSelected
    {
        add { Check(); itemSelected += value; }
        remove { Check(); itemSelected -= value; }
    }

    public Color BackgroundColor { get { Check(); return backgroundColor; } set => Set(ref backgroundColor, value); }
    public Color TextColor { get { Check(); return textColor; } set => Set(ref textColor, value); }
    public Color FocusedBackgroundColor { get { Check(); return focusedBackgroundColor; } set => Set(ref focusedBackgroundColor, value); }
    public Color FocusedTextColor { get { Check(); return focusedTextColor; } set => Set(ref focusedTextColor, value); }
    public Color SelectedBackgroundColor { get { Check(); return selectedBackgroundColor; } set => Set(ref selectedBackgroundColor, value); }
    public Color SelectedTextColor { get { Check(); return selectedTextColor; } set => Set(ref selectedTextColor, value); }
    public Color DescriptionColor { get { Check(); return descriptionColor; } set => Set(ref descriptionColor, value); }
    public Color SelectedDescriptionColor { get { Check(); return selectedDescriptionColor; } set => Set(ref selectedDescriptionColor, value); }

    /// <summary>Draws a one-cell thumb in the last column when the options do not all fit. Defaults to false.</summary>
    public bool ShowScrollIndicator { get { Check(); return showScrollIndicator; } set => Set(ref showScrollIndicator, value); }

    /// <summary>Moving past either end jumps to the other end instead of stopping. Defaults to false.</summary>
    public bool WrapSelection { get { Check(); return wrapSelection; } set => Set(ref wrapSelection, value); }

    /// <summary>Draws each description on the line below its name. Defaults to true.</summary>
    public bool ShowDescription { get { Check(); return showDescription; } set => Set(ref showDescription, value); }

    /// <summary>Draws <c>▶</c> before the selected name and reserves its two-cell gutter on every row. Defaults to true.</summary>
    public bool ShowSelectionIndicator { get { Check(); return showSelectionIndicator; } set => Set(ref showSelectionIndicator, value); }

    /// <summary>Blank lines after each option. Defaults to 0.</summary>
    public int ItemSpacing
    {
        get { Check(); return itemSpacing; }
        set
        {
            CheckMutable();
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            Set(ref itemSpacing, value);
        }
    }

    /// <summary>Options moved by the fast actions (Shift+Up/Down by default). Defaults to 5.</summary>
    public int FastScrollStep
    {
        get { Check(); return fastScrollStep; }
        set
        {
            CheckMutable();
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            fastScrollStep = value;
        }
    }

    /// <summary>Application bindings merged over <see cref="SelectRenderable.DefaultKeyBindings"/>. A binding for a default
    /// chord replaces it; other defaults stay. Assigning rebuilds the key map.</summary>
    public IReadOnlyList<KeyBinding<SelectAction>> KeyBindings
    {
        get { Check(); return keyBindings; }
        set
        {
            CheckMutable();
            ArgumentNullException.ThrowIfNull(value);
            KeyBinding<SelectAction>[] copy = [.. value];
            keyMap = new(SelectRenderable.DefaultKeyBindings, copy, keyAliasMap);
            keyBindings = Array.AsReadOnly(copy);
        }
    }

    /// <summary>Custom aliases merged over <see cref="KeyAliases.Default"/> for both bindings and incoming keys.</summary>
    public IReadOnlyDictionary<string, string> KeyAliasMap
    {
        get { Check(); return keyAliasMap; }
        set
        {
            CheckMutable();
            ArgumentNullException.ThrowIfNull(value);
            Dictionary<string, string> copy = new(value, StringComparer.Ordinal);
            keyMap = new(SelectRenderable.DefaultKeyBindings, keyBindings, copy);
            keyAliasMap = copy.AsReadOnly();
        }
    }

    /// <summary>The effective bindings and aliases this select resolves keys with.</summary>
    public KeyBindingMap<SelectAction> KeyMap { get { Check(); return keyMap; } }

    /// <summary>Moves up by <paramref name="steps"/>. Past the start it stops on the first option, or jumps to the last when wrapping.</summary>
    public void MoveUp(int steps = 1)
    {
        CheckMutable();
        ArgumentOutOfRangeException.ThrowIfNegative(steps);
        NotifySelection(selection.Move(-(long)steps, wrapSelection));
    }

    /// <summary>Moves down by <paramref name="steps"/>. Past the end it stops on the last option, or jumps to the first when wrapping.</summary>
    public void MoveDown(int steps = 1)
    {
        CheckMutable();
        ArgumentOutOfRangeException.ThrowIfNegative(steps);
        NotifySelection(selection.Move(steps, wrapSelection));
    }

    /// <summary>Raises <see cref="ItemSelected"/> for the selected option. Does nothing when there are no options.</summary>
    public void SelectCurrent()
    {
        CheckMutable();
        if (Current is not { } option) return;
        Raise(itemSelected, new ItemSelectedEventArgs<TValue>(selection.Index, option));
    }

    /// <summary>Runs the bound action for a press or repeat that reached this focused select without a prevented default.</summary>
    protected override void OnKeyDown(KeyEventArgs key)
    {
        if (!keyMap.TryGetAction(key, out SelectAction action)) return;
        switch (action)
        {
            case SelectAction.MoveUp: MoveUp(); break;
            case SelectAction.MoveDown: MoveDown(); break;
            case SelectAction.MoveUpFast: MoveUp(fastScrollStep); break;
            case SelectAction.MoveDownFast: MoveDown(fastScrollStep); break;
            case SelectAction.SelectCurrent: SelectCurrent(); break;
        }
    }

    private SelectOption<TValue>? Current => selection.Current;

    private int LinesPerItem => (showDescription ? 2 : 1) + itemSpacing;

    private void NotifySelection(SelectionChangedEventArgs<TValue>? change)
    {
        if (change is null) return;
        RequestRender();
        Raise(selectionChanged, change);
    }

    private void Raise<T>(EventHandler<T>? handlers, T change) where T : EventArgs
    {
        if (handlers is null) return;
        foreach (EventHandler<T> handler in handlers.GetInvocationList().Cast<EventHandler<T>>())
        {
            // A handler that disposes this select ends delivery; later listeners never see a disposed sender.
            if (IsDisposed) return;
            handler(this, change);
        }
    }

    protected override void RenderSelf(OptimizedBuffer buffer)
    {
        CellRect bounds = Bounds;
        WidgetFrame frame = new(buffer, buffer.Width, buffer.Height);
        bool focused = Focused;
        frame.Fill(bounds.X, bounds.Y, bounds.Width, bounds.Height, focused ? focusedBackgroundColor : backgroundColor);

        int left = (int)MathF.Round(LayoutNode.GetComputedPadding(LayoutEdge.Left));
        int top = (int)MathF.Round(LayoutNode.GetComputedPadding(LayoutEdge.Top));
        int width = bounds.Width - left - (int)MathF.Round(LayoutNode.GetComputedPadding(LayoutEdge.Right));
        int height = bounds.Height - top - (int)MathF.Round(LayoutNode.GetComputedPadding(LayoutEdge.Bottom));
        if (width <= 0 || height <= 0 || selection.Options.Count == 0) return;
        int x = bounds.X + left, y = bounds.Y + top;

        int lines = LinesPerItem;
        // The window is a function of the selection, the option count and the current content height, so
        // replacement and resize need no stored scroll state. Upstream centres the selection the same way.
        int visible = Math.Max(1, height / lines);
        int offset = selection.WindowOffset(visible);
        int gutter = showSelectionIndicator ? 2 : 0;
        Color baseText = focused ? focusedTextColor : textColor;

        buffer.PushClip(x, y, width, height);
        try
        {
            for (int row = 0; row < visible && offset + row < selection.Options.Count; row++)
            {
                int index = offset + row;
                SelectOption<TValue> option = selection.Options[index];
                bool selected = index == selection.Index;
                int itemY = y + row * lines;
                // An option taller than the content box is clipped rather than omitted.
                if (selected) frame.Fill(x, itemY, width, lines - itemSpacing, selectedBackgroundColor);
                string indicator = gutter == 0 ? "" : selected ? "▶ " : "  ";
                frame.Text(indicator + option.Name, x + 1, itemY, selected ? selectedTextColor : baseText);
                if (showDescription)
                    frame.Text(option.Description, x + 1 + gutter, itemY + 1, selected ? selectedDescriptionColor : descriptionColor);
            }

            if (showScrollIndicator && selection.Options.Count > visible)
            {
                float progress = offset / (float)(selection.Options.Count - visible);
                // Upstream's track leaves the first row free; a box too short for that track splits every row evenly.
                int thumb = height >= 3
                    ? 1 + (int)MathF.Floor(progress * (height - 2))
                    : (int)MathF.Round(progress * (height - 1), MidpointRounding.AwayFromZero);
                frame.Text("█", x + width - 1, y + Math.Clamp(thumb, 0, height - 1), ScrollIndicatorColor);
            }
        }
        finally
        {
            buffer.PopClip();
        }
    }

    protected override void DisposeResources()
    {
        selectionChanged = null;
        itemSelected = null;
    }
}
