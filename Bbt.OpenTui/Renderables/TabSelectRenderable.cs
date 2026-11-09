using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;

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
    private readonly TextBuffer text;
    private readonly TextBufferView view;
    private readonly Dictionary<string, string> normalizedLabels = new(StringComparer.Ordinal);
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

    public TabSelectRenderable(RenderContext context, string? id = null) : base(context, id)
    {
        try
        {
            Focusable = true;
            text = new();
            view = text.CreateView();
            view.SetWrapMode(WrapMode.None);
            LayoutNode.SetMeasureFunc(Measure);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    protected override bool CanHaveChildren => false;

    /// <summary>An owned read-only copy. Replacement retains/clamps the index and notifies effective index or option changes,
    /// exactly as SelectRenderable does. Empty options have index 0 and no selected option.</summary>
    public IReadOnlyList<SelectOption<TValue>> Options
    {
        get { Check(); return selection.Options; }
        set
        {
            CheckMutable();
            SelectionChangedEventArgs<TValue>? change = selection.Replace(value);
            normalizedLabels.Clear();
            if (change is null) RequestRender();
            else NotifySelection(change);
        }
    }

    /// <summary>Assignment clamps into the options present. Set Options first in an initializer.</summary>
    public int SelectedIndex
    {
        get { Check(); return selection.Index; }
        set { CheckMutable(); NotifySelection(selection.Select(value)); }
    }

    public SelectOption<TValue>? SelectedOption { get { Check(); return selection.Current; } }

    /// <summary>Effective active-option changes, after state storage and invalidation; never activation.</summary>
    public event EventHandler<SelectionChangedEventArgs<TValue>> SelectionChanged
    {
        add { Check(); selectionChanged += value; }
        remove { Check(); selectionChanged -= value; }
    }

    /// <summary>Activation of the current option, without changing the active index.</summary>
    public event EventHandler<ItemSelectedEventArgs<TValue>> ItemSelected
    {
        add { Check(); itemSelected += value; }
        remove { Check(); itemSelected -= value; }
    }

    /// <summary>Positive tab width in cells, including a one-cell margin on either side. Defaults to 20.</summary>
    public int TabWidth
    {
        get { Check(); return tabWidth; }
        set { CheckMutable(); ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value); Set(ref tabWidth, value); }
    }

    public Color BackgroundColor { get { Check(); return backgroundColor; } set => Set(ref backgroundColor, value); }
    public Color TextColor { get { Check(); return textColor; } set => Set(ref textColor, value); }
    public Color FocusedBackgroundColor { get { Check(); return focusedBackgroundColor; } set => Set(ref focusedBackgroundColor, value); }
    public Color FocusedTextColor { get { Check(); return focusedTextColor; } set => Set(ref focusedTextColor, value); }
    public Color SelectedBackgroundColor { get { Check(); return selectedBackgroundColor; } set => Set(ref selectedBackgroundColor, value); }
    public Color SelectedTextColor { get { Check(); return selectedTextColor; } set => Set(ref selectedTextColor, value); }
    public Color SelectedDescriptionColor { get { Check(); return selectedDescriptionColor; } set => Set(ref selectedDescriptionColor, value); }

    /// <summary>Draws the active option's description below the strip. Defaults to true; changes intrinsic height.</summary>
    public bool ShowDescription { get { Check(); return showDescription; } set => SetHeightFlag(ref showDescription, value); }
    /// <summary>Draws a second-row underline beneath the active tab. Defaults to true; changes intrinsic height.</summary>
    public bool ShowUnderline { get { Check(); return showUnderline; } set => SetHeightFlag(ref showUnderline, value); }
    /// <summary>Overlays ‹/› at strip edges when options are hidden on that side. Defaults to true.</summary>
    public bool ShowScrollArrows { get { Check(); return showScrollArrows; } set => Set(ref showScrollArrows, value); }
    /// <summary>Navigation past an end jumps to the opposite end. Defaults to false.</summary>
    public bool WrapSelection { get { Check(); return wrapSelection; } set => Set(ref wrapSelection, value); }

    /// <summary>Overrides merged over the defaults, with exact modifier matching.</summary>
    public IReadOnlyList<KeyBinding<TabSelectAction>> KeyBindings
    {
        get { Check(); return keyBindings; }
        set
        {
            CheckMutable();
            ArgumentNullException.ThrowIfNull(value);
            KeyBinding<TabSelectAction>[] copy = [.. value];
            keyMap = new(TabSelectRenderable.DefaultKeyBindings, copy, keyAliasMap);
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
            keyMap = new(TabSelectRenderable.DefaultKeyBindings, keyBindings, copy);
            keyAliasMap = copy.AsReadOnly();
        }
    }

    public KeyBindingMap<TabSelectAction> KeyMap { get { Check(); return keyMap; } }

    public void MoveLeft() { CheckMutable(); NotifySelection(selection.Move(-1, wrapSelection)); }
    public void MoveRight() { CheckMutable(); NotifySelection(selection.Move(1, wrapSelection)); }

    public void SelectCurrent()
    {
        CheckMutable();
        if (selection.Current is { } option) Raise(itemSelected, new ItemSelectedEventArgs<TValue>(selection.Index, option));
    }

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
        CheckMutable();
        if (flag == value) return;
        flag = value;
        LayoutNode.MarkDirty();
        RequestRender();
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

    protected override void RenderSelf(OptimizedBuffer buffer)
    {
        CellRect bounds = Bounds;
        WidgetFrame frame = new(buffer, buffer.Width, buffer.Height);
        frame.Fill(bounds.X, bounds.Y, bounds.Width, bounds.Height, Focused ? focusedBackgroundColor : backgroundColor);
        int left = (int)MathF.Round(LayoutNode.GetComputedPadding(LayoutEdge.Left));
        int top = (int)MathF.Round(LayoutNode.GetComputedPadding(LayoutEdge.Top));
        int width = bounds.Width - left - (int)MathF.Round(LayoutNode.GetComputedPadding(LayoutEdge.Right));
        int height = bounds.Height - top - (int)MathF.Round(LayoutNode.GetComputedPadding(LayoutEdge.Bottom));
        if (width <= 0 || height <= 0 || selection.Options.Count == 0) return;
        int x = bounds.X + left, y = bounds.Y + top;
        int visible = Math.Max(1, width / tabWidth), offset = selection.WindowOffset(visible);

        buffer.PushClip(x, y, width, height);
        try
        {
            for (int column = 0; column < visible && offset + column < selection.Options.Count; column++)
            {
                int tabX = x + column * tabWidth, actualWidth = Math.Min(tabWidth, width - column * tabWidth);
                bool selected = offset + column == selection.Index;
                Color nameColor = selected ? selectedTextColor : Focused ? focusedTextColor : textColor;
                if (selected) frame.Fill(tabX, y, actualWidth, 1, selectedBackgroundColor);
                DrawLabel(frame, selection.Options[offset + column].Name, tabX + 1, y, actualWidth - 2, nameColor);
                if (selected && showUnderline && height >= 2)
                    frame.Text(new string('▬', actualWidth), tabX, y + 1, nameColor, selectedBackgroundColor);
            }

            int descriptionRow = showUnderline ? 2 : 1;
            if (showDescription && height > descriptionRow)
                DrawLabel(frame, selection.Current!.Description, x + 1, y + descriptionRow, width - 2, selectedDescriptionColor);
            if (showScrollArrows)
            {
                if (offset > 0) frame.Text("‹", x, y, ScrollArrowColor);
                if (offset + visible < selection.Options.Count) frame.Text("›", x + width - 1, y, ScrollArrowColor);
            }
        }
        finally { buffer.PopClip(); }
    }

    private void DrawLabel(WidgetFrame frame, string value, int x, int y, int width, Color color)
    {
        if (width <= 0 || x < 0 || y < 0 || x >= frame.Width || y >= frame.Height) return;
        text.Text = Truncate(value, width);
        text.SetStyle(color, Color.Transparent);
        view.SetViewport(0, 0, width, 1);
        // The text view uses the same native segmentation as measurement. DrawText's fast path at
        // this pin mishandles standalone zero-column clusters; also contain every label to its slot.
        frame.Buffer.PushClip(x, y, width, 1);
        try { view.Draw(frame.Buffer, x, y); }
        finally { frame.Buffer.PopClip(); }
    }

    private string NormalizeLabel(string value)
    {
        if (normalizedLabels.TryGetValue(value, out string? normalized)) return normalized;
        string original = value;
        int lineEnd = value.AsSpan().IndexOfAny("\r\n\v\f\u0085\u2028\u2029");
        if (lineEnd >= 0) value = value[..lineEnd];
        value = value.Replace('\t', ' ');
        StringBuilder? filtered = null;
        TextElementEnumerator elements = StringInfo.GetTextElementEnumerator(value);
        while (elements.MoveNext())
        {
            string element = elements.GetTextElement();
            // At this native pin standalone zero-column clusters have no drawable cell. Omit them
            // before both truncation and painting, preserving combining/ZWJ clusters with a base.
            if (element[0] is >= ' ' and <= '~' || MeasureWidth(element) > 0) filtered?.Append(element);
            else filtered ??= new(value[..elements.ElementIndex]);
        }
        normalized = filtered?.ToString() ?? value;
        normalizedLabels.Add(original, normalized); // Bounded by current options; replacement clears it.
        return normalized;
    }

    // Native measurement decides display width; StringInfo limits cuts to complete extended graphemes.
    // Binary search measures prefixes, never a second managed wcwidth table. Labels occupy one physical line.
    private string Truncate(string value, int width)
    {
        if (width <= 0 || value.Length == 0) return "";
        value = NormalizeLabel(value);
        if (MeasureWidth(value) <= width) return value;
        int[] starts = StringInfo.ParseCombiningCharacters(value);
        int low = 0, high = starts.Length;
        while (low < high)
        {
            int middle = low + (high - low + 1) / 2;
            int end = middle == starts.Length ? value.Length : starts[middle];
            if (MeasureWidth(value[..end]) <= width - 1) low = middle;
            else high = middle - 1;
        }
        return value[..(low == starts.Length ? value.Length : starts[low])] + "…";
    }

    private uint MeasureWidth(string value)
    {
        text.Text = value;
        return view.Measure(0, 0).MaximumWidth;
    }

    protected override void DisposeResources()
    {
        selectionChanged = null;
        itemSelected = null;
        normalizedLabels.Clear();
        LayoutNode.SetMeasureFunc(null);
        view?.Dispose();
        text?.Dispose();
    }
}
