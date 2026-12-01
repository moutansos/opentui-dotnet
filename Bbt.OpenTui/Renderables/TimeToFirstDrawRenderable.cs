using System.Globalization;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Renderables;

/// <summary>A one-line marker that samples the Context's monotonic clock when its first paint is recorded.</summary>
public sealed class TimeToFirstDrawRenderable : Renderable
{
    private TimeSpan? elapsed;
    private Color foreground = Color.Rgb(170, 170, 170);
    private string label = "Time to first draw";
    private int precision = 2;
    private string? line;

    public TimeToFirstDrawRenderable(RenderContext context, string? id = null)
        : base(context, id, OT_SCENE_CUSTOM, OT_SCENE_HOOK_RENDER_SELF,
            initialLayout: new() { Width = LayoutValue.Percent(100), Height = 1, FlexShrink = 0, AlignSelf = Align.Center }) { }

    /// <summary>Time from Context creation to this marker's first recorded draw. Null until it draws.
    /// A draw can be recorded before its frame is submitted, or even if it is later cancelled.</summary>
    public TimeSpan? Elapsed => Read(() => elapsed);

    /// <summary>Single-line label (up to 256 UTF-16 code units, with no control characters).</summary>
    public string Label
    {
        get => Read(() => label);
        set => Mutate(() =>
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Length > 256 || value.Any(char.IsControl))
                throw new ArgumentException("The first-draw label must be a single line of at most 256 characters.", nameof(value));
            _ = TextCoordinates.Utf8.GetByteCount(value);
            if (label == value) return;
            label = value;
            line = null;
            RequestRender();
        });
    }

    /// <summary>Fractional decimal digits (0–9) in the displayed milliseconds.</summary>
    public int Precision
    {
        get => Read(() => precision);
        set => Mutate(() =>
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 9);
            if (precision == value) return;
            precision = value;
            line = null;
            RequestRender();
        });
    }

    public Color Foreground
    {
        get => Read(() => foreground);
        set => Mutate(() =>
        {
            if (foreground == value) return;
            foreground = value;
            RequestRender();
        });
    }

    /// <summary>Clear the recorded time and request another draw. The clock's origin is unchanged.</summary>
    public void Reset() => Mutate(() =>
    {
        elapsed = null;
        line = null;
        RequestRender();
    });

    protected override void RenderSelf(RecordingSurface surface)
    {
        CellRect bounds = surface.Bounds;
        if (bounds.Height == 0 || !surface.TextIntersectsClip(bounds.X, bounds.Y, bounds.Width)) return;
        elapsed ??= Context.ResourceContext.Native.State.ElapsedSinceCreation;
        line ??= $"{label}: {elapsed.Value.TotalMilliseconds.ToString($"F{precision}", CultureInfo.InvariantCulture)}ms";
        surface.DrawTextFit(line, bounds.X, bounds.Y, bounds.Width, foreground, Color.Transparent);
    }
}
