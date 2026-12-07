using System.Collections.ObjectModel;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Renderables;

/// <summary>One list or tab entry. <see cref="Value"/> is the application's typed payload, returned with selection and activation events.</summary>
public sealed record SelectOption<TValue>(string Name, string Description, TValue Value)
{
    private readonly string name = Name ?? throw new ArgumentNullException(nameof(Name));
    private readonly string description = Description ?? throw new ArgumentNullException(nameof(Description));

    public string Name { get => name; init => name = value ?? throw new ArgumentNullException(nameof(Name)); }
    public string Description { get => description; init => description = value ?? throw new ArgumentNullException(nameof(Description)); }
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
/// with native text or bitmap ink into its paint bounds. The select has no intrinsic size: give it a height, as upstream does.</summary>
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
    private ASCIIFontFace? font;
    private ReadOnlyCollection<KeyBinding<SelectAction>> keyBindings = ReadOnlyCollection<KeyBinding<SelectAction>>.Empty;
    private IReadOnlyDictionary<string, string> keyAliasMap = ReadOnlyDictionary<string, string>.Empty;
    private KeyBindingMap<SelectAction> keyMap = SelectRenderable.DefaultKeyMap;
    private EventHandler<SelectionChangedEventArgs<TValue>>? selectionChanged;
    private EventHandler<ItemSelectedEventArgs<TValue>>? itemSelected;

    /// <summary>Creates a focusable select with no options.</summary>
    public SelectRenderable(RenderContext context, string? id = null)
        : base(context, id, OT_SCENE_CUSTOM, OT_SCENE_HOOK_RENDER_SELF, initiallyFocusable: true) { }

    protected override bool CanHaveChildren => false;

    /// <summary>An owned read-only copy of the assigned options. Replacement keeps a still-valid index and clamps it
    /// otherwise (to 0 when empty). <see cref="SelectionChanged"/> is raised when that changes the index or the selected
    /// option; an equal option at the same index raises nothing.</summary>
    public IReadOnlyList<SelectOption<TValue>> Options
    {
        get => Read(() => selection.Options);
        set => Mutate(() =>
        {
            SelectionChangedEventArgs<TValue>? change = selection.Replace(value);
            if (change is null) RequestRender();
            else NotifySelection(change);
        });
    }

    /// <summary>The selected index, 0 when there are no options. Assignment clamps into range and raises
    /// <see cref="SelectionChanged"/> when the index changes. In an initializer, assign <see cref="Options"/> first.</summary>
    public int SelectedIndex
    {
        get => Read(() => selection.Index);
        set => Mutate(() => NotifySelection(selection.Select(value)));
    }

    /// <summary>The option at <see cref="SelectedIndex"/>, or null when there are no options.</summary>
    public SelectOption<TValue>? SelectedOption => Read(() => selection.Current);

    /// <summary>Raised after navigation, assignment or option replacement changes <see cref="SelectedIndex"/> or
    /// <see cref="SelectedOption"/>. Movement that stays on the same index, such as Up on the first option, raises nothing.</summary>
    public event EventHandler<SelectionChangedEventArgs<TValue>> SelectionChanged
    {
        add => Mutate(() => { selectionChanged += value; });
        remove => Mutate(() => { selectionChanged -= value; });
    }

    /// <summary>Raised by <see cref="SelectCurrent"/> (Enter by default) when an option exists.</summary>
    public event EventHandler<ItemSelectedEventArgs<TValue>> ItemSelected
    {
        add => Mutate(() => { itemSelected += value; });
        remove => Mutate(() => { itemSelected -= value; });
    }

    public Color BackgroundColor { get => Read(() => backgroundColor); set => Mutate(() => Set(ref backgroundColor, value)); }
    public Color TextColor { get => Read(() => textColor); set => Mutate(() => Set(ref textColor, value)); }
    public Color FocusedBackgroundColor { get => Read(() => focusedBackgroundColor); set => Mutate(() => Set(ref focusedBackgroundColor, value)); }
    public Color FocusedTextColor { get => Read(() => focusedTextColor); set => Mutate(() => Set(ref focusedTextColor, value)); }
    public Color SelectedBackgroundColor { get => Read(() => selectedBackgroundColor); set => Mutate(() => Set(ref selectedBackgroundColor, value)); }
    public Color SelectedTextColor { get => Read(() => selectedTextColor); set => Mutate(() => Set(ref selectedTextColor, value)); }
    public Color DescriptionColor { get => Read(() => descriptionColor); set => Mutate(() => Set(ref descriptionColor, value)); }
    public Color SelectedDescriptionColor { get => Read(() => selectedDescriptionColor); set => Mutate(() => Set(ref selectedDescriptionColor, value)); }

    /// <summary>Optional bitmap font for option names. Null uses native text. Descriptions and indicators stay normal text.</summary>
    public ASCIIFontFace? Font
    {
        get => Read(() => font);
        set => Mutate(() => Set(ref font, value));
    }

    /// <summary>Draws a one-cell thumb in the last column when the options do not all fit. Defaults to false.</summary>
    public bool ShowScrollIndicator { get => Read(() => showScrollIndicator); set => Mutate(() => Set(ref showScrollIndicator, value)); }

    /// <summary>Moving past either end jumps to the other end instead of stopping. Defaults to false.</summary>
    public bool WrapSelection { get => Read(() => wrapSelection); set => Mutate(() => Set(ref wrapSelection, value)); }

    /// <summary>Draws each description on the line below its name. Defaults to true.</summary>
    public bool ShowDescription { get => Read(() => showDescription); set => Mutate(() => Set(ref showDescription, value)); }

    /// <summary>Draws <c>▶</c> before the selected name and reserves its two-cell gutter on every row. Defaults to true.</summary>
    public bool ShowSelectionIndicator { get => Read(() => showSelectionIndicator); set => Mutate(() => Set(ref showSelectionIndicator, value)); }

    /// <summary>Blank lines after each option. Defaults to 0.</summary>
    public int ItemSpacing
    {
        get => Read(() => itemSpacing);
        set => Mutate(() =>
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            Set(ref itemSpacing, value);
        });
    }

    /// <summary>Options moved by the fast actions (Shift+Up/Down by default). Defaults to 5.</summary>
    public int FastScrollStep
    {
        get => Read(() => fastScrollStep);
        set => Mutate(() =>
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            fastScrollStep = value;
        });
    }

    /// <summary>Application bindings merged over <see cref="SelectRenderable.DefaultKeyBindings"/>. A binding for a default
    /// chord replaces it; other defaults stay. Assigning rebuilds the key map.</summary>
    public IReadOnlyList<KeyBinding<SelectAction>> KeyBindings
    {
        get => Read(() => keyBindings);
        set => Mutate(() =>
        {
            ArgumentNullException.ThrowIfNull(value);
            KeyBinding<SelectAction>[] copy = [.. value];
            keyMap = new(SelectRenderable.DefaultKeyBindings, copy, keyAliasMap);
            keyBindings = Array.AsReadOnly(copy);
        });
    }

    /// <summary>Custom aliases merged over <see cref="KeyAliases.Default"/> for both bindings and incoming keys.</summary>
    public IReadOnlyDictionary<string, string> KeyAliasMap
    {
        get => Read(() => keyAliasMap);
        set => Mutate(() =>
        {
            ArgumentNullException.ThrowIfNull(value);
            Dictionary<string, string> copy = new(value, StringComparer.Ordinal);
            keyMap = new(SelectRenderable.DefaultKeyBindings, keyBindings, copy);
            keyAliasMap = copy.AsReadOnly();
        });
    }

    /// <summary>The effective bindings and aliases this select resolves keys with.</summary>
    public KeyBindingMap<SelectAction> KeyMap => Read(() => keyMap);

    /// <summary>Moves up by <paramref name="steps"/>. Past the start it stops on the first option, or jumps to the last when wrapping.</summary>
    public void MoveUp(int steps = 1) => Mutate(() =>
    {
        ArgumentOutOfRangeException.ThrowIfNegative(steps);
        NotifySelection(selection.Move(-(long)steps, wrapSelection));
    });

    /// <summary>Moves down by <paramref name="steps"/>. Past the end it stops on the last option, or jumps to the first when wrapping.</summary>
    public void MoveDown(int steps = 1) => Mutate(() =>
    {
        ArgumentOutOfRangeException.ThrowIfNegative(steps);
        NotifySelection(selection.Move(steps, wrapSelection));
    });

    /// <summary>Raises <see cref="ItemSelected"/> for the selected option. Does nothing when there are no options.</summary>
    public void SelectCurrent() => Mutate(() =>
    {
        if (selection.Current is { } option) Raise(itemSelected, new ItemSelectedEventArgs<TValue>(selection.Index, option));
    });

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

    protected override void RenderSelf(RecordingSurface surface)
    {
        (int x, int y, int width, int height) = surface.Bounds;
        CellRect clip = surface.Clip;
        long top = Math.Max(y, clip.Y);
        long bottom = Math.Min((long)y + height, (long)clip.Y + clip.Height);
        if (top >= bottom || !surface.TextIntersectsClip(x, (int)top, width)) return;
        bool focused = Focused;
        Color background = focused ? focusedBackgroundColor : backgroundColor;
        ASCIIFontFace? face = font;
        int nameRows = face?.Height ?? 1;
        int optionRows = nameRows + (showDescription ? 1 : 0);
        long itemRows = (long)optionRows + itemSpacing;
        int visible = Math.Max(1, (int)(height / itemRows));
        int offset = selection.WindowOffset(visible);
        int count = selection.Options.Count;
        int highlighted = y + (int)((selection.Index - offset) * itemRows);
        int highlightedRows = Math.Min(optionRows, y + height - highlighted);

        // Leave opaque selected rows out of the base fill so inherited opacity blends them once.
        if (count > 0 && selectedBackgroundColor.Alpha == byte.MaxValue)
        {
            surface.FillRect(x, y, width, highlighted - y, background);
            int after = highlighted + highlightedRows;
            surface.FillRect(x, after, width, y + height - after, background);
        }
        else surface.FillRect(x, y, width, height, background);

        int thumb = -1;
        if (showScrollIndicator && count > visible)
        {
            double progress = offset / (double)(count - visible);
            // Upstream leaves the first track row free; a shorter track splits the rows evenly.
            thumb = height >= 3
                ? 1 + (int)Math.Floor(progress * (height - 2))
                : (int)Math.Round(progress * (height - 1), MidpointRounding.AwayFromZero);
        }

        int gutter = showSelectionIndicator ? 2 : 0;
        CellPoint? reserved = thumb >= 0 ? new(x + width - 1, y + thumb) : null;
        Color baseText = focused ? focusedTextColor : textColor;
        // The native viewport limits recording work, not the logical selection window.
        int firstRow = (int)((top - y) / itemRows);
        int endRow = (int)((bottom - 1 - y) / itemRows) + 1;
        int stop = Math.Min(endRow, Math.Min(visible, count - offset));
        for (int row = firstRow; row < stop; row++)
        {
            int index = offset + row;
            SelectOption<TValue> option = selection.Options[index];
            bool selected = index == selection.Index;
            int line = (int)(row * itemRows);
            if (selected) surface.FillRect(x, y + line, width, highlightedRows, selectedBackgroundColor);
            string indicator = gutter == 0 ? "" : selected ? "▶ " : "  ";
            int nameWidth = width - 1 - (line == thumb ? 1 : 0);
            Color nameColor = selected ? selectedTextColor : baseText;
            if (face is null)
                OptionLabel.Draw(surface, option.Name, x + 1, y + line, nameWidth, nameColor, prefix: indicator);
            else
            {
                surface.DrawLabelFit(indicator, x + 1, y + line, Math.Min(gutter, nameWidth), nameColor);
                int nameX = x + 1 + gutter;
                int left = Math.Max(nameX, clip.X);
                long right = Math.Min((long)x + width, (long)clip.X + clip.Width);
                var inkClip = new CellRect(left, (int)top, (int)Math.Max(0, right - left), (int)(bottom - top));
                face.Draw(option.Name, nameX, y + line, inkClip, [nameColor], Color.Transparent,
                    (column, rowY, scalar, fg, bg) => surface.SetCellWithAlphaBlending(column, rowY, scalar, fg, bg), reserved: reserved);
            }
            if (showDescription && (long)line + nameRows < height)
            {
                int descriptionLine = line + nameRows;
                int descriptionWidth = width - 1 - gutter - (descriptionLine == thumb ? 1 : 0);
                OptionLabel.Draw(surface, option.Description, x + 1 + gutter, y + descriptionLine, descriptionWidth,
                    selected ? selectedDescriptionColor : descriptionColor);
            }
        }
        if (thumb >= 0) surface.DrawLabelFit("█", x + width - 1, y + thumb, 1, ScrollIndicatorColor);
    }

    protected override void DisposeResources()
    {
        selectionChanged = null;
        itemSelected = null;
    }
}
