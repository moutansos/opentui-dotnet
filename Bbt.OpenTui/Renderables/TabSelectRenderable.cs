using System.Collections.ObjectModel;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Renderables;

/// <summary>Horizontal tab navigation and activation actions.</summary>
public enum TabSelectAction { MoveLeft, MoveRight, SelectCurrent }

/// <summary>Non-generic defaults for <see cref="TabSelectRenderable{TValue}"/>.</summary>
public static class TabSelectRenderable
{
    /// <summary>Left/[ and Right/] navigate; Enter/Linefeed activate. Keypad keys match through shared aliases.</summary>
    public static IReadOnlyList<KeyBinding<TabSelectAction>> DefaultKeyBindings { get; } = Array.AsReadOnly<KeyBinding<TabSelectAction>>(
    [
        new("left", TabSelectAction.MoveLeft), new("[", TabSelectAction.MoveLeft),
        new("right", TabSelectAction.MoveRight), new("]", TabSelectAction.MoveRight),
        new("enter", TabSelectAction.SelectCurrent), new("linefeed", TabSelectAction.SelectCurrent),
    ]);

    internal static KeyBindingMap<TabSelectAction> DefaultKeyMap { get; } = new(DefaultKeyBindings);
}

/// <summary>A focusable horizontal strip using the same typed options and selection policy as SelectRenderable.
/// Navigation changes the active option; Enter activates it. Applications own content panels and switching policy.</summary>
public class TabSelectRenderable<TValue> : Renderable
{
    private static readonly Color ScrollArrowColor = Color.Rgb(0xaa, 0xaa, 0xaa);
    private readonly OptionSelection<TValue> selection = new();
    private int tabWidth = 20;
    private bool showDescription = true, showUnderline = true, showScrollArrows = true, wrapSelection;
    private Color backgroundColor = Color.Transparent, textColor = Color.White;
    private Color focusedBackgroundColor = Color.Rgb(0x1a, 0x1a, 0x1a), focusedTextColor = Color.White;
    private Color selectedBackgroundColor = Color.Rgb(0x33, 0x44, 0x55), selectedTextColor = Color.Rgb(0xff, 0xff, 0);
    private Color selectedDescriptionColor = Color.Rgb(0xcc, 0xcc, 0xcc);
    private ReadOnlyCollection<KeyBinding<TabSelectAction>> keyBindings = ReadOnlyCollection<KeyBinding<TabSelectAction>>.Empty;
    private IReadOnlyDictionary<string, string> keyAliasMap = ReadOnlyDictionary<string, string>.Empty;
    private KeyBindingMap<TabSelectAction> keyMap = TabSelectRenderable.DefaultKeyMap;
    private EventHandler<SelectionChangedEventArgs<TValue>>? selectionChanged;
    private EventHandler<ItemSelectedEventArgs<TValue>>? itemSelected;

    public TabSelectRenderable(RenderContext context, string? id = null)
        : base(context, id, OT_SCENE_CUSTOM, OT_SCENE_HOOK_RENDER_SELF, initiallyFocusable: true)
    {
        try
        {
            SetMeasureProvider(Measure);
        }
        catch (Exception primary)
        {
            try { Dispose(); }
            catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
            throw;
        }
    }

    protected override bool CanHaveChildren => false;

    /// <summary>An owned read-only copy. Replacement retains/clamps the index and notifies effective index or option changes,
    /// exactly as SelectRenderable does. Empty options have index 0 and no selected option.</summary>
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

    /// <summary>Assignment clamps into the options present. Set Options first in an initializer.</summary>
    public int SelectedIndex
    {
        get => Read(() => selection.Index);
        set => Mutate(() => NotifySelection(selection.Select(value)));
    }

    public SelectOption<TValue>? SelectedOption => Read(() => selection.Current);

    /// <summary>Effective active-option changes, after state storage and invalidation; never activation.</summary>
    public event EventHandler<SelectionChangedEventArgs<TValue>> SelectionChanged
    {
        add => Mutate(() => { selectionChanged += value; });
        remove => Mutate(() => { selectionChanged -= value; });
    }

    /// <summary>Activation of the current option, without changing the active index.</summary>
    public event EventHandler<ItemSelectedEventArgs<TValue>> ItemSelected
    {
        add => Mutate(() => { itemSelected += value; });
        remove => Mutate(() => { itemSelected -= value; });
    }

    /// <summary>Positive tab width in cells, including a one-cell margin on either side. Defaults to 20.</summary>
    public int TabWidth
    {
        get => Read(() => tabWidth);
        set => Mutate(() => { ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value); Set(ref tabWidth, value); });
    }

    public Color BackgroundColor { get => Read(() => backgroundColor); set => Mutate(() => Set(ref backgroundColor, value)); }
    public Color TextColor { get => Read(() => textColor); set => Mutate(() => Set(ref textColor, value)); }
    public Color FocusedBackgroundColor { get => Read(() => focusedBackgroundColor); set => Mutate(() => Set(ref focusedBackgroundColor, value)); }
    public Color FocusedTextColor { get => Read(() => focusedTextColor); set => Mutate(() => Set(ref focusedTextColor, value)); }
    public Color SelectedBackgroundColor { get => Read(() => selectedBackgroundColor); set => Mutate(() => Set(ref selectedBackgroundColor, value)); }
    public Color SelectedTextColor { get => Read(() => selectedTextColor); set => Mutate(() => Set(ref selectedTextColor, value)); }
    public Color SelectedDescriptionColor { get => Read(() => selectedDescriptionColor); set => Mutate(() => Set(ref selectedDescriptionColor, value)); }

    /// <summary>Draws the active option's description below the strip. Defaults to true; changes intrinsic height.</summary>
    public bool ShowDescription { get => Read(() => showDescription); set => Mutate(() => SetHeightFlag(ref showDescription, value)); }
    /// <summary>Draws a second-row underline beneath the active tab. Defaults to true; changes intrinsic height.</summary>
    public bool ShowUnderline { get => Read(() => showUnderline); set => Mutate(() => SetHeightFlag(ref showUnderline, value)); }
    /// <summary>Overlays ‹/› at strip edges when options are hidden on that side. Defaults to true.</summary>
    public bool ShowScrollArrows { get => Read(() => showScrollArrows); set => Mutate(() => Set(ref showScrollArrows, value)); }
    /// <summary>Navigation past an end jumps to the opposite end. Defaults to false.</summary>
    public bool WrapSelection { get => Read(() => wrapSelection); set => Mutate(() => Set(ref wrapSelection, value)); }

    /// <summary>Overrides merged over the defaults, with exact modifier matching.</summary>
    public IReadOnlyList<KeyBinding<TabSelectAction>> KeyBindings
    {
        get => Read(() => keyBindings);
        set => Mutate(() =>
        {
            ArgumentNullException.ThrowIfNull(value);
            KeyBinding<TabSelectAction>[] copy = [.. value];
            keyMap = new(TabSelectRenderable.DefaultKeyBindings, copy, keyAliasMap);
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
            keyMap = new(TabSelectRenderable.DefaultKeyBindings, keyBindings, copy);
            keyAliasMap = copy.AsReadOnly();
        });
    }

    public KeyBindingMap<TabSelectAction> KeyMap => Read(() => keyMap);

    public void MoveLeft() => Mutate(() => NotifySelection(selection.Move(-1, wrapSelection)));
    public void MoveRight() => Mutate(() => NotifySelection(selection.Move(1, wrapSelection)));

    public void SelectCurrent() => Mutate(() =>
    {
        if (selection.Current is { } option) Raise(itemSelected, new ItemSelectedEventArgs<TValue>(selection.Index, option));
    });

    protected override void OnKeyDown(KeyEventArgs key)
    {
        if (!keyMap.TryGetAction(key, out TabSelectAction action)) return;
        switch (action)
        {
            case TabSelectAction.MoveLeft: MoveLeft(); break;
            case TabSelectAction.MoveRight: MoveRight(); break;
            case TabSelectAction.SelectCurrent: SelectCurrent(); break;
        }
    }

    private void NotifySelection(SelectionChangedEventArgs<TValue>? change)
    {
        if (change is null) return;
        RequestRender();
        Raise(selectionChanged, change);
    }

    private void Raise<T>(EventHandler<T>? handlers, T args) where T : EventArgs
    {
        if (handlers is null) return;
        foreach (EventHandler<T> handler in handlers.GetInvocationList().Cast<EventHandler<T>>())
        {
            if (IsDisposed) return;
            handler(this, args);
        }
    }

    private void SetHeightFlag(ref bool flag, bool value)
    {
        if (flag == value) return;
        InvalidateIntrinsicSize();
        Set(ref flag, value);
    }

    private LayoutSize Measure(float width, MeasureMode widthMode, float height, MeasureMode heightMode)
    {
        int rows = 1 + (showUnderline ? 1 : 0) + (showDescription ? 1 : 0);
        return new(widthMode == MeasureMode.Exactly ? width : 0, heightMode switch
        {
            MeasureMode.Exactly => height,
            MeasureMode.AtMost => Math.Min(rows, height),
            _ => rows
        });
    }

    protected override void RenderSelf(RecordingSurface surface)
    {
        (int x, int y, int width, int height) = surface.Bounds;
        if (width == 0 || height == 0) return;
        bool focused = Focused;
        Color background = focused ? focusedBackgroundColor : backgroundColor;
        int visible = Math.Max(1, width / tabWidth);
        int offset = selection.WindowOffset(visible);
        int selectedOffset = (selection.Index - offset) * tabWidth;
        int selectedWidth = Math.Min(tabWidth, width - selectedOffset);
        int selectedRows = showUnderline && height >= 2 ? 2 : 1;

        // Leave the opaque highlight out of the base fill so inherited opacity blends it once.
        if (selection.Current is not null && selectedBackgroundColor.Alpha == byte.MaxValue)
        {
            surface.FillRect(x, y, selectedOffset, selectedRows, background);
            int after = selectedOffset + selectedWidth;
            surface.FillRect(x + after, y, width - after, selectedRows, background);
            surface.FillRect(x, y + selectedRows, width, height - selectedRows, background);
        }
        else surface.FillRect(x, y, width, height, background);

        int count = selection.Options.Count;
        Color baseText = focused ? focusedTextColor : textColor;
        for (int column = 0; column < visible && column < count - offset; column++)
        {
            int index = offset + column;
            int tabOffset = column * tabWidth;
            int actualWidth = Math.Min(tabWidth, width - tabOffset);
            bool selected = index == selection.Index;
            Color nameColor = selected ? selectedTextColor : baseText;
            if (selected)
            {
                surface.FillRect(x + tabOffset, y, actualWidth, selectedRows, selectedBackgroundColor);
                if (selectedRows == 2) DrawUnderline(surface, x + tabOffset, y + 1, actualWidth, nameColor);
            }
            DrawLabel(surface, selection.Options[index].Name, x + tabOffset + 1, y, actualWidth - 2, nameColor);
        }

        int descriptionRow = showUnderline ? 2 : 1;
        if (showDescription && height > descriptionRow && selection.Current is { } option)
            DrawLabel(surface, option.Description, x + 1, y + descriptionRow, width - 2, selectedDescriptionColor);
        if (showScrollArrows)
        {
            if (offset > 0) surface.DrawTextFit("‹", x, y, 1, ScrollArrowColor);
            if (visible < count - offset) surface.DrawTextFit("›", x + width - 1, y, 1, ScrollArrowColor);
        }
    }

    private static void DrawUnderline(RecordingSurface surface, int x, int y, int width, Color color)
    {
        // Limit the generated one-cell pattern to the native clip. The tab's logical width
        // can be much wider than the viewport, for example inside a horizontal scroll box.
        CellRect clip = surface.Clip;
        if (y < clip.Y || y >= clip.Y + clip.Height) return;
        int left = Math.Max(x, clip.X);
        int right = Math.Min(x + width, clip.X + clip.Width);
        const int maxGlyphsPerDraw = (int)OT_BUFFER_TEXT_BYTES_MAX / 3; // U+25AC is three UTF-8 bytes.
        for (int column = left; column < right; )
        {
            int length = Math.Min(right - column, maxGlyphsPerDraw);
            surface.DrawTextFit(new string('▬', length), column, y, length, color);
            column += length;
        }
    }

    private static void DrawLabel(RecordingSurface surface, string value, int x, int y, int width, Color color)
    {
        if (width <= 0) return;
        // Keep the C# label's first-line and single-space tab policy. Native performs all fitting.
        int lineEnd = value.AsSpan().IndexOfAny("\r\n\v\f\u0085\u2028\u2029");
        if (lineEnd >= 0) value = value[..lineEnd];
        surface.DrawTextFit(value.Replace('\t', ' '), x, y, width, color, ellipsis: true);
    }

    protected override void DisposeResources()
    {
        selectionChanged = null;
        itemSelected = null;
    }
}
