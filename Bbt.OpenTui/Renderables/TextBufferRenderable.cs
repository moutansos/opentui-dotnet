using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;
using System.Text;

namespace Bbt.OpenTui.Renderables;

/// <summary>Shared native text-buffer measurement, viewport and painting. A single Yoga leaf owns the whole flow.</summary>
public abstract class TextBufferRenderable : Renderable
{
    protected TextBuffer TextBuffer { get; private set; } = null!;
    protected TextBufferView TextView { get; private set; } = null!;
    private Color foreground = Color.White, background = Color.Transparent;
    private TextAttributes attributes;
    private WrapMode wrapMode = WrapMode.Word;

    protected TextBufferRenderable(RenderContext context, string? id = null) : base(context, id)
    {
        try
        {
            TextBuffer = new();
            TextView = TextBuffer.CreateView();
            TextView.SetWrapMode(wrapMode);
            ApplyStyle();
            LayoutNode.SetMeasureFunc(Measure);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    protected override bool CanHaveChildren => false;

    private bool selectable = true;
    private long selectionRevision;
    public bool Selectable
    {
        get { Check(); return selectable; }
        set { CheckMutable(); Set(ref selectable, value); if (!value) Context.Selection.TargetUnavailable(this); }
    }
    internal override bool SupportsSelection => selectable && !truncate;
    internal override long SelectionRevision => selectionRevision;
    internal override uint SelectionLength { get { EnsureText(); return checked(TextBuffer.DisplayLength + TextBuffer.LineCount - 1); } }
    internal override CellRect SelectionBounds
    {
        get { ContentViewport(Bounds, out int x, out int y, out int width, out int height); return new(x, y, Math.Max(0, width), Math.Max(0, height)); }
    }
    internal override uint SelectionOffsetAt(CellPoint point) => TextSelectionGeometry.OffsetAt(TextView.GetLogicalLineInfo(),
        new(point.X - SelectionBounds.X, point.Y - SelectionBounds.Y), SelectionLength);
    internal override string ExtractSelection(uint start, uint end) { EnsureText(); return TextBuffer.GetTextRange(start, end); }
    internal override void ProjectSelection(SelectedTextRange? range)
    {
        if (range is { } value) TextView.Select(value.Start, value.End, Color.Rgb(0x26, 0x4f, 0x78), Color.White);
        else TextView.ClearSelection();
    }

    public Color Foreground
    {
        get { Check(); return foreground; }
        set
        {
            CheckMutable();
            if (foreground == value) return;
            Set(ref foreground, value);
            ApplyStyle();
            OnStyleChanged();
        }
    }

    public Color Background
    {
        get { Check(); return background; }
        set
        {
            CheckMutable();
            if (background == value) return;
            Set(ref background, value);
            ApplyStyle();
            OnStyleChanged();
        }
    }

    public TextAttributes Attributes
    {
        get { Check(); return attributes; }
        set
        {
            CheckMutable();
            if (attributes == value) return;
            Set(ref attributes, value);
            ApplyStyle();
            OnStyleChanged();
        }
    }

    public WrapMode WrapMode
    {
        get { Check(); return wrapMode; }
        set
        {
            CheckMutable();
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            if (wrapMode == value) return;

            TextView.SetWrapMode(value);
            wrapMode = value;
            LayoutNode.MarkDirty();
            RequestRender();
        }
    }

    private bool truncate;
    private Rune? tabIndicator;
    private Color tabIndicatorColor = Color.White;

    public bool Truncate
    {
        get { Check(); return truncate; }
        set { CheckMutable(); if (truncate == value) return; TextView.SetTruncate(value); truncate = value; InvalidateText(); }
    }

    public byte TabWidth
    {
        get { Check(); return TextBuffer.TabWidth; }
        set
        {
            CheckMutable();
            byte previous = TextBuffer.TabWidth;
            TextBuffer.TabWidth = value;
            if (TextBuffer.TabWidth != previous) OnTextMetricsChanged();
        }
    }

    public Rune? TabIndicator
    {
        get { Check(); return tabIndicator; }
        set { CheckMutable(); if (tabIndicator == value) return; TextView.SetTabIndicator(value); tabIndicator = value; RequestRender(); }
    }

    public Color TabIndicatorColor
    {
        get { Check(); return tabIndicatorColor; }
        set { CheckMutable(); TextView.SetTabIndicatorColor(value); tabIndicatorColor = value; RequestRender(); }
    }

    public IReadOnlyList<TextLineInfo> GetLineInfo() { Check(); EnsureText(); return TextView.GetLineInfo(); }
    public IReadOnlyList<TextLineInfo> GetLogicalLineInfo() { Check(); EnsureText(); return TextView.GetLogicalLineInfo(); }
    public TextMeasurement MeasureText(int width = 0, int height = 0) { Check(); EnsureText(); return TextView.Measure(width, height); }

    protected virtual void OnStyleChanged() { }
    protected virtual void OnTextMetricsChanged() => InvalidateText();
    protected virtual void EnsureText() { }
    internal override void PrepareLayout() => EnsureText();
    protected void InvalidateText() { selectionRevision++; LayoutNode.MarkDirty(); RequestRender(); }
    private void ApplyStyle() => TextBuffer.SetStyle(foreground, background, attributes);

    private LayoutSize Measure(float width, MeasureMode widthMode, float height, MeasureMode heightMode)
    {
        EnsureText();
        // Preserve zero: native uses it for intrinsic measurement, including when Yoga
        // provides a zero-width constraint. A pretend one-cell viewport inflates height.
        int available = widthMode == MeasureMode.Undefined ? 0 : Math.Max(0, checked((int)MathF.Floor(width)));
        TextMeasurement result = TextView.Measure(available, 0);

        static float Constrain(float measured, float constraint, MeasureMode mode) => mode switch
        {
            MeasureMode.Exactly => constraint,
            MeasureMode.AtMost => Math.Min(measured, constraint),
            _ => measured
        };

        return new(Constrain(result.MaximumWidth, width, widthMode), Constrain(result.LineCount, height, heightMode));
    }

    private int viewportWidth, viewportHeight;

    internal override void SynchronizeBounds(int x, int y)
    {
        base.SynchronizeBounds(x, y);
        // Computed padding can change while the border-box rectangle stays the same.
        SynchronizeViewport(Bounds);
    }

    protected override void OnGeometryChanged(GeometryChangedEventArgs change)
        => SynchronizeViewport(change.Bounds);

    private void SynchronizeViewport(CellRect bounds)
    {
        // Padding changes the content box without changing the border box, and a collapsed
        // box must replace the previous viewport before the next paint reads it.
        ContentViewport(bounds, out int _, out int _, out int width, out int height);
        width = Math.Max(0, width);
        height = Math.Max(0, height);
        if (width == viewportWidth && height == viewportHeight) return;
        viewportWidth = width;
        viewportHeight = height;
        if (width > 0 && height > 0) TextView.SetViewport(0, 0, width, height);
    }

    protected override void RenderSelf(OptimizedBuffer buffer)
    {
        ContentViewport(Bounds, out int x, out int y, out int width, out int height);
        if (width <= 0 || height <= 0) return;

        buffer.PushClip(x, y, width, height);
        try
        {
            TextView.Draw(buffer, x, y);
        }
        finally
        {
            buffer.PopClip();
        }
    }

    private void ContentViewport(CellRect bounds, out int x, out int y, out int width, out int height)
    {
        int left = (int)MathF.Round(LayoutNode.GetComputedPadding(LayoutEdge.Left));
        int top = (int)MathF.Round(LayoutNode.GetComputedPadding(LayoutEdge.Top));
        width = bounds.Width - left - (int)MathF.Round(LayoutNode.GetComputedPadding(LayoutEdge.Right));
        height = bounds.Height - top - (int)MathF.Round(LayoutNode.GetComputedPadding(LayoutEdge.Bottom));
        x = checked(bounds.X + left);
        y = checked(bounds.Y + top);
    }

    protected override void DisposeResources()
    {
        LayoutNode.SetMeasureFunc(null);
        TextView?.Dispose();
        TextBuffer?.Dispose();
    }
}
