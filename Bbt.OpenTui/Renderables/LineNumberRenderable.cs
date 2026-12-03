using System.Collections.Immutable;
using System.Globalization;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Renderables;

/// <summary>Optional text and foreground on either side of a logical line number.</summary>
public readonly record struct LineSign(string? Before = null, Color? BeforeColor = null,
    string? After = null, Color? AfterColor = null);

/// <summary>Backgrounds for every visual row of a logical line. A gutter-only color also
/// supplies a 20% darker content background; pass transparent to suppress either fill.</summary>
public readonly record struct LineColorConfig(Color? Gutter = null, Color? Content = null)
{
    public static implicit operator LineColorConfig(Color color) => new(Gutter: color);
}

/// <summary>Gutter measurements in terminal cells. The sign columns are additional to MinWidth.</summary>
public sealed record GutterLayout(int MinWidth = 3, int PaddingLeft = 1, int PaddingRight = 1,
    int MinDigits = 0, int MinAfterWidth = 0);

/// <summary>Adds a left gutter to one child renderable implementing <see cref="ILineInfoProvider"/>.</summary>
public sealed class LineNumberRenderable : Renderable
{
    private static readonly Color DefaultForeground = Color.Rgb(0x88, 0x88, 0x88);
    // Whole-cell widths through this value are exactly representable by the Yoga float style.
    private const int MaximumWidth = 1 << 24;
    private sealed record SignText(byte[] Utf8, int Width);

    private sealed class GutterSpace(LineNumberRenderable owner) : Renderable(owner.Context)
    {
        internal override Renderable PointerIdentity => owner;
    }

    private readonly GutterSpace gutter = null!;
    private GutterLayout gutterLayout = new();
    private Color foreground = DefaultForeground, background = Color.Transparent;
    private bool showLineNumbers = true;
    private int lineNumberOffset;
    private ImmutableHashSet<uint> hiddenNumbers = [];
    private ImmutableDictionary<uint, int> numbers = ImmutableDictionary<uint, int>.Empty;
    private ImmutableDictionary<uint, LineColorConfig> colors = ImmutableDictionary<uint, LineColorConfig>.Empty;
    private ImmutableDictionary<uint, LineSign> signs = ImmutableDictionary<uint, LineSign>.Empty;
    private Dictionary<string, SignText> signText = new(StringComparer.Ordinal);
    private WidthMethod signWidthMethod;
    private int beforeWidth, afterWidth, remappedDigits;

    // A diff's projected padding rows have no number and cannot widen its gutter.
    internal bool ExplicitLineNumbersOnly { get; init; }

    public LineNumberRenderable(RenderContext context, string? id = null) : base(context, recordSelf: true, id)
    {
        try
        {
            // A native flex item reserves columns. The target drives the row's natural height.
            // The private part shares the wrapper's pointer identity and never enters selection.
            gutter = new(this);
            Mutate(() =>
            {
                ReplaceLayout(new() { FlexDirection = FlexDirection.Row, Overflow = Overflow.Hidden });
                gutter.Layout = new() { Width = 0, MaxWidth = LayoutValue.Percent(100), FlexShrink = 0, AlignSelf = Align.Stretch };
                gutter.Visible = false;
                AddStructuralChild(gutter);
                RegisterLifecycle();
            });
        }
        catch (Exception primary)
        {
            List<Exception> failures = [primary];
            if (gutter is not null) RenderContext.TryCleanup(gutter.Dispose, failures);
            RenderContext.TryCleanup(Dispose, failures);
            RenderContext.ThrowCleanup(failures);
        }
    }

    public LineNumberRenderable(RenderContext context, Renderable target, string? id = null) : this(context, id)
    {
        try { Add(target); }
        catch (Exception primary)
        {
            List<Exception> failures = [primary];
            RenderContext.TryCleanup(ClearTarget, failures);
            // A failed constructor must not dispose a caller-supplied target.
            if (IsDisposed || Target is null) RenderContext.TryCleanup(Dispose, failures);
            RenderContext.ThrowCleanup(failures);
        }
    }

    // Derive membership from accepted native moves. Reparents and recorded retirement can
    // unlink the child without calling this facade's Remove or raising attachment callbacks.
    private Renderable? TargetCore => StructuralChildAt(1);
    public Renderable? Target => IsDisposed ? null : Read(() => TargetCore);
    public override IReadOnlyList<Renderable> Children => IsDisposed ? [] :
        Read<IReadOnlyList<Renderable>>(() => TargetCore is { } target ? Array.AsReadOnly(new[] { target }) : []);

    public override Renderable? GetRenderable(string id) => Read(() =>
    {
        ArgumentNullException.ThrowIfNull(id);
        return TargetCore is { } target && target.Id == id ? target : null;
    });

    public override LayoutOptions Layout
    {
        get => base.Layout;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            base.Layout = value with { FlexDirection = FlexDirection.Row, FlexWrap = FlexWrap.NoWrap, Overflow = Overflow.Hidden };
        }
    }

    public override int Add(Renderable child, int? index = null) => Mutate(() =>
    {
        ArgumentNullException.ThrowIfNull(child);
        if (child is not ILineInfoProvider) throw new ArgumentException("The target must implement ILineInfoProvider.", nameof(child));
        if (TargetCore is { } target && !ReferenceEquals(target, child))
            throw new InvalidOperationException("A line-number gutter can wrap only one target. Clear the current target first.");
        if (index is < 0 || index > (TargetCore is null ? 0 : 1)) throw new ArgumentOutOfRangeException(nameof(index));
        AddStructuralChild(child, 1);
        RefreshWidth();
        return 0;
    });

    public override int InsertBefore(Renderable child, Renderable? anchor = null) => Mutate(() =>
    {
        if (anchor is not null && !ReferenceEquals(anchor, TargetCore))
            throw new ArgumentException("Anchor must be the current target.", nameof(anchor));
        return Add(child, 0);
    });

    public override bool Remove(Renderable child) => Mutate(() =>
    {
        ArgumentNullException.ThrowIfNull(child);
        if (!ReferenceEquals(child, TargetCore)) return false;
        bool removed = base.Remove(child);
        RefreshWidth();
        return removed;
    });

    /// <summary>Detaches the target without disposing it or losing gutter settings.</summary>
    public void ClearTarget() => Mutate(() => { if (TargetCore is { } target) Remove(target); });

    public bool ShowLineNumbers
    {
        get => Read(() => showLineNumbers);
        set => Mutate(() =>
        {
            if (showLineNumbers == value) return;
            showLineNumbers = value;
            RefreshWidth();
            RequestRender();
        });
    }

    public Color Foreground
    {
        get => Read(() => foreground);
        set => Mutate(() => { value.ValidatePacked(nameof(value)); Set(ref foreground, value); });
    }

    public Color Background
    {
        get => Read(() => background);
        set => Mutate(() => { value.ValidatePacked(nameof(value)); Set(ref background, value); });
    }

    public GutterLayout GutterLayout
    {
        get => Read(() => gutterLayout);
        set => Mutate(() =>
        {
            if (gutterLayout == value) return;
            ValidateLayout(value);
            gutterLayout = value;
            Remeasure();
        });
    }

    public int LineNumberOffset
    {
        get => Read(() => lineNumberOffset);
        set => Mutate(() =>
        {
            if (lineNumberOffset == value) return;
            lineNumberOffset = value;
            Remeasure();
        });
    }

    /// <summary>Zero-based logical rows whose numbers are hidden. Signs and backgrounds remain.</summary>
    public IReadOnlySet<uint> HideLineNumbers
    {
        get => Read(() => hiddenNumbers);
        set => Mutate(() =>
        {
            ArgumentNullException.ThrowIfNull(value);
            Set(ref hiddenNumbers, value.ToImmutableHashSet());
        });
    }

    /// <summary>Explicit numbers keyed by zero-based logical row. The offset does not apply to these values.</summary>
    public IReadOnlyDictionary<uint, int> LineNumbers
    {
        get => Read(() => numbers);
        set => Mutate(() =>
        {
            ArgumentNullException.ThrowIfNull(value);
            numbers = value.ToImmutableDictionary();
            remappedDigits = 0;
            foreach (int number in numbers.Values) remappedDigits = Math.Max(remappedDigits, Number(number).Length);
            Remeasure();
        });
    }

    public IReadOnlyDictionary<uint, LineColorConfig> LineColors
    {
        get => Read(() => colors);
        set => Mutate(() =>
        {
            ArgumentNullException.ThrowIfNull(value);
            var next = value.ToImmutableDictionary();
            foreach (LineColorConfig color in next.Values) ValidateColor(color);
            Set(ref colors, next);
        });
    }

    public IReadOnlyDictionary<uint, LineSign> LineSigns
    {
        get => Read(() => signs);
        set => Mutate(() =>
        {
            ArgumentNullException.ThrowIfNull(value);
            ChangeSigns(value.ToImmutableDictionary());
        });
    }

    public void SetLineColor(uint line, LineColorConfig color) => Mutate(() =>
    {
        ValidateColor(color);
        Set(ref colors, colors.SetItem(line, color));
    });

    public void ClearLineColor(uint line) => Mutate(() => Set(ref colors, colors.Remove(line)));
    public void SetLineSign(uint line, LineSign sign) => Mutate(() => ChangeSigns(signs.SetItem(line, sign)));
    public void ClearLineSign(uint line) => Mutate(() => ChangeSigns(signs.Remove(line)));

    internal static void ValidateLayout(GutterLayout value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!ValidWidth(value.MinWidth) || !ValidWidth(value.PaddingLeft) || !ValidWidth(value.PaddingRight) ||
            !ValidWidth(value.MinDigits) || !ValidWidth(value.MinAfterWidth)) throw new ArgumentOutOfRangeException(nameof(value));

        static bool ValidWidth(int width) => (uint)width <= MaximumWidth;
    }

    internal static void ValidateColor(LineColorConfig color)
    {
        color.Gutter?.ValidatePacked(nameof(color));
        color.Content?.ValidatePacked(nameof(color));
    }

    private void ChangeSigns(ImmutableDictionary<uint, LineSign> next)
    {
        if (ReferenceEquals(signs, next)) return;
        PrepareSigns(next, Context.Session.WidthMethod);
        Remeasure();
    }

    private void PrepareSigns(ImmutableDictionary<uint, LineSign> next, WidthMethod method)
    {
        Dictionary<string, SignText> measured = new(StringComparer.Ordinal);
        int before = 0, after = 0;
        foreach (LineSign sign in next.Values)
        {
            sign.BeforeColor?.ValidatePacked(nameof(LineSigns));
            sign.AfterColor?.ValidatePacked(nameof(LineSigns));
            before = Math.Max(before, Measure(sign.Before));
            after = Math.Max(after, Measure(sign.After));
        }
        (signs, signText, signWidthMethod, beforeWidth, afterWidth) = (next, measured, method, before, after);

        int Measure(string? text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            if (measured.TryGetValue(text, out SignText? existing)) return existing.Width;
            if (method == signWidthMethod && signText.TryGetValue(text, out existing))
            {
                measured.Add(text, existing);
                return existing.Width;
            }

            byte[] utf8 = OptimizedBuffer.Encode(text, nameof(LineSigns));
            int width = utf8.Length;
            if (!utf8.All(cell => cell is >= 0x20 and <= 0x7e))
            {
                using EncodedUnicode encoded = EncodedUnicode.Create(Context.ResourceContext, utf8, method);
                width = encoded.GlyphWidths.Sum();
            }
            measured.Add(text, new(utf8, width));
            return width;
        }
    }

    private void Remeasure()
    {
        RefreshWidth();
        RequestRender();
    }

    // Native preparation may run a follow-up Yoga solve if the document crosses a digit
    // boundary. Width depends on logical count, so changing it cannot feed back through wrapping.
    protected override void OnLifecyclePass()
    {
        if (signs.Count != 0)
        {
            WidthMethod method = Context.Session.WidthMethod;
            if (method != signWidthMethod) PrepareSigns(signs, method);
        }
        RefreshWidth();
    }

    private static bool HasLineInfo(Renderable? target) => target is { Visible: true } and not
        (TextFlowRenderable { HasSelectionView: false } or EditBufferRenderable { HasSelectionView: false });

    private int CalculateWidth(Renderable? target)
    {
        if (!showLineNumbers || target is not ILineInfoProvider provider || !HasLineInfo(target)) return 0;
        int digits = Math.Max(Math.Max(gutterLayout.MinDigits, remappedDigits), 1);
        if (!ExplicitLineNumbersOnly)
            digits = Math.Max(digits, Math.Max(Number(1L + lineNumberOffset).Length, Number((long)provider.LineCount + lineNumberOffset).Length));
        long bodyWidth = Math.Max(gutterLayout.MinWidth, (long)digits + gutterLayout.PaddingLeft + gutterLayout.PaddingRight);
        return (int)Math.Min(MaximumWidth, bodyWidth + beforeWidth + Math.Max(afterWidth, gutterLayout.MinAfterWidth));
    }

    private void RefreshWidth()
    {
        if (IsDisposed) return; // An attachment callback can dispose the wrapper after an accepted edit.
        int width = CalculateWidth(TargetCore);
        LayoutOptions layout = gutter.Layout;
        if (layout.Width.Value != width) gutter.Layout = layout with { Width = width };
        if (gutter.Visible != (width != 0)) gutter.Visible = width != 0;
    }

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    protected override void RenderSelf(RecordingSurface surface)
    {
        Renderable? target = TargetCore;
        CellRect clip = Intersect(surface.Bounds, surface.Clip);
        if (clip.Width == 0) return;
        if (target is not null && !surface.RequireLiveTarget(target)) return;

        // Native UPDATE runs at most once per node per attempt. A later child's update can
        // cross a digit boundary after ours. Use the accepted width for this recording and
        // explicitly schedule a follow-up so the changed width cannot be stranded at idle.
        if (gutter.Layout.Width.Value != CalculateWidth(target)) RequestRender();
        if (target is not ILineInfoProvider provider || !HasLineInfo(target)) return;

        CellRect content = target.ObservePaintBox().Cells;
        CellRect gutterBounds = showLineNumbers ? gutter.ObservePaintBox().Cells : default;
        CellRect gutterArea = Intersect(gutterBounds, clip);
        CellRect contentArea = colors.Count == 0 ? default : Intersect(content, clip);
        if (gutterArea.Width == 0 && contentArea.Width == 0) return;

        int first = gutterArea.Width == 0 ? contentArea.Y : contentArea.Width == 0 ? gutterArea.Y : Math.Min(gutterArea.Y, contentArea.Y);
        int end = Math.Max(gutterArea.Y + gutterArea.Height, contentArea.Y + contentArea.Height);
        first = Math.Max(first, content.Y);
        end = (int)Math.Min(end, (long)content.Y + content.Height);
        IReadOnlyList<TextLineInfo> rows = [];
        if (first < end)
        {
            long start = checked((int)provider.ScrollY) + (long)first - content.Y;
            if (start <= int.MaxValue) rows = provider.GetLineInfo((int)start, end - first);
        }

        for (int y = contentArea.Y; y < contentArea.Y + contentArea.Height; y++)
        {
            int index = y - first;
            if ((uint)index < rows.Count && colors.TryGetValue(rows[index].SourceLine, out LineColorConfig color) &&
                (color.Content ?? Darken(color.Gutter)) is { Alpha: > 0 } fill)
                surface.FillRect(contentArea.X, y, contentArea.Width, 1, fill);
        }

        if (gutterArea.Width == 0) return;
        surface.PushClip(gutterArea.X, gutterArea.Y, gutterArea.Width, gutterArea.Height);
        try
        {
            for (int y = gutterArea.Y; y < gutterArea.Y + gutterArea.Height; y++)
            {
                int index = y - first;
                TextLineInfo? row = (uint)index < rows.Count ? rows[index] : null;
                Color fill = row is { } line && colors.TryGetValue(line.SourceLine, out LineColorConfig color)
                    ? color.Gutter ?? Color.Transparent : Color.Transparent;
                if (fill.Alpha < 255 && background.Alpha > 0) surface.FillRect(gutterArea.X, y, gutterArea.Width, 1, background);
                if (fill.Alpha > 0) surface.FillRect(gutterArea.X, y, gutterArea.Width, 1, fill);
                if (row is { WrapIndex: 0 } leading) DrawNumber(surface, gutterBounds, gutterArea, y, leading.SourceLine);
            }
        }
        finally { surface.PopClip(); }
    }

    private void DrawNumber(RecordingSurface surface, CellRect bounds, CellRect clip, int y, uint line)
    {
        signs.TryGetValue(line, out LineSign sign);
        int after = bounds.Width - gutterLayout.PaddingRight - Math.Max(afterWidth, gutterLayout.MinAfterWidth);
        if (beforeWidth <= bounds.Width)
            DrawSign(sign.Before, sign.BeforeColor, beforeWidth, rightAlign: true);
        if (after >= beforeWidth)
            DrawSign(sign.After, sign.AfterColor, after, rightAlign: false);

        bool remapped = numbers.TryGetValue(line, out int numberValue);
        if ((remapped || !ExplicitLineNumbersOnly) && !hiddenNumbers.Contains(line))
        {
            string number = Number(remapped ? numberValue : 1L + line + lineNumberOffset);
            int column = after - number.Length;
            if (column >= (long)beforeWidth + gutterLayout.PaddingLeft && Intersects(column, number.Length))
                surface.DrawText(number, bounds.X + column, y, foreground, Color.Transparent);
        }

        void DrawSign(string? text, Color? color, int column, bool rightAlign)
        {
            if (string.IsNullOrEmpty(text)) return;
            SignText measured = signText[text];
            if (rightAlign) column -= measured.Width;
            if (Intersects(column, measured.Width))
                surface.DrawTextFit(measured.Utf8, bounds.X + column, y, measured.Width, color ?? foreground, ellipsis: false);
        }

        bool Intersects(int column, int width) => width > 0 && (long)bounds.X + column < (long)clip.X + clip.Width &&
            (long)bounds.X + column + width > clip.X;
    }

    private static Color? Darken(Color? color) => color is { } value
        ? Color.FromValues(value.Red * 0.8 / 255, value.Green * 0.8 / 255, value.Blue * 0.8 / 255, value.Alpha / 255.0) : null;

    private static CellRect Intersect(CellRect a, CellRect b)
    {
        int x = Math.Max(a.X, b.X), y = Math.Max(a.Y, b.Y);
        long right = Math.Min((long)a.X + a.Width, (long)b.X + b.Width);
        long bottom = Math.Min((long)a.Y + a.Height, (long)b.Y + b.Height);
        return right > x && bottom > y ? new(x, y, (int)(right - x), (int)(bottom - y)) : default;
    }
}
