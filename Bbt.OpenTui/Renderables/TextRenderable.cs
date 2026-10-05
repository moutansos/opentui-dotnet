using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Renderables;

/// <summary>Plain text measured and drawn by native text buffers. Rich-text children are not part of this subset.</summary>
public sealed class TextRenderable : Renderable
{
    private readonly TextBuffer text;
    private readonly TextBufferView view;
    private string content = "";
    private Color foreground = Color.White, background = Color.Transparent;
    private TextAttributes attributes;
    private WrapMode wrapMode = WrapMode.Word;

    public TextRenderable(RenderContext context, string? id = null) : base(context, id)
    {
        try
        {
            text = new();
            view = text.CreateView();
            view.SetWrapMode(wrapMode);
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

    public string Content
    {
        get { Check(); return content; }
        set
        {
            CheckMutable();
            ArgumentNullException.ThrowIfNull(value);
            if (content == value) return;

            text.Text = value;
            ApplyStyle();
            content = value;
            LayoutNode.MarkDirty();
            RequestRender();
        }
    }

    public Color Foreground
    {
        get { Check(); return foreground; }
        set
        {
            Set(ref foreground, value);
            ApplyStyle();
        }
    }

    public Color Background
    {
        get { Check(); return background; }
        set
        {
            Set(ref background, value);
            ApplyStyle();
        }
    }

    public TextAttributes Attributes
    {
        get { Check(); return attributes; }
        set
        {
            Set(ref attributes, value);
            ApplyStyle();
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

            view.SetWrapMode(value);
            wrapMode = value;
            LayoutNode.MarkDirty();
            RequestRender();
        }
    }

    private void ApplyStyle() => text.SetStyle(foreground, background, attributes);

    private LayoutSize Measure(float width, MeasureMode widthMode, float height, MeasureMode heightMode)
    {
        // Preserve zero: native uses it for intrinsic measurement, including when Yoga
        // provides a zero-width constraint. A pretend one-cell viewport inflates height.
        int available = widthMode == MeasureMode.Undefined ? 0 : Math.Max(0, checked((int)MathF.Floor(width)));
        TextMeasurement result = view.Measure(available, 0);

        static float Constrain(float measured, float constraint, MeasureMode mode) => mode switch
        {
            MeasureMode.Exactly => constraint,
            MeasureMode.AtMost => Math.Min(measured, constraint),
            _ => measured
        };

        return new(Constrain(result.MaximumWidth, width, widthMode), Constrain(result.LineCount, height, heightMode));
    }

    private int viewportWidth, viewportHeight;

    protected override void OnGeometryChanged(GeometryChangedEventArgs change)
    {
        // Padding changes the content box without changing the border box, and a collapsed
        // box must replace the previous viewport before the next paint reads it.
        ContentViewport(change.Bounds, out int _, out int _, out int width, out int height);
        width = Math.Max(0, width);
        height = Math.Max(0, height);
        if (width == viewportWidth && height == viewportHeight) return;
        viewportWidth = width;
        viewportHeight = height;
        if (width > 0 && height > 0) view.SetViewport(0, 0, width, height);
    }

    protected override void RenderSelf(OptimizedBuffer buffer)
    {
        ContentViewport(Bounds, out int x, out int y, out int width, out int height);
        if (width <= 0 || height <= 0) return;

        buffer.PushClip(x, y, width, height);
        try
        {
            view.Draw(buffer, x, y);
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
        view?.Dispose();
        text?.Dispose();
    }
}
