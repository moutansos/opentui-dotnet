// Adapted from OpenTUI renderables/QRCode.ts (MIT); see NOTICE.md.
using System.Text;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.QrCode;

public enum QRCodeFitMode { Contain, None }

/// <summary>A native-scene leaf painting a square QR symbol with two vertical module pixels per cell.</summary>
public sealed class QRCodeRenderable : Renderable
{
    private QRCode symbol;
    private string content;
    private ErrorCorrectionLevel level = ErrorCorrectionLevel.M;
    private QrEncodeOptions encodeOptions = new();
    private int quietZone = QRCode.MinimumQuietZone, scale = 1;
    private QRCodeFitMode fit;
    private Color foreground = Color.Black, background = Color.White, fallbackColor = Color.White;
    private string fallbackContent = "";

    public QRCodeRenderable(RenderContext context, string content = "", string? id = null)
        : this(context, content, QRCode.EncodeText(content), id) { }

    private QRCodeRenderable(RenderContext context, string content, QRCode symbol, string? id)
        : base(context, recordSelf: true, id)
    {
        this.content = content;
        this.symbol = symbol;
        try
        {
            Layout = Layout with { AlignSelf = Align.FlexStart };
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

    public string Content { get => Read(() => content); set => Mutate(() => UpdateSymbol(value, level, encodeOptions)); }
    /// <summary>The requested level. <see cref="Symbol"/> exposes the level actually used.</summary>
    public ErrorCorrectionLevel ErrorCorrectionLevel { get => Read(() => level); set => Mutate(() => UpdateSymbol(content, value, encodeOptions)); }
    public QrEncodeOptions EncodeOptions { get => Read(() => encodeOptions); set => Mutate(() => UpdateSymbol(content, level, value)); }
    public QRCode Symbol => Read(() => symbol);
    public int Version => Read(() => symbol.Version);
    public int ModuleCount => Read(() => symbol.Size);

    public int QuietZone
    {
        get => Read(() => quietZone);
        set => Mutate(() =>
        {
            ValidateExtent(symbol.Size, value, scale);
            if (value == quietZone) return;
            quietZone = value;
            InvalidateIntrinsicSize();
        });
    }

    public int Scale
    {
        get => Read(() => scale);
        set => Mutate(() =>
        {
            ValidateExtent(symbol.Size, quietZone, value);
            if (value == scale) return;
            scale = value;
            InvalidateIntrinsicSize();
        });
    }

    public QRCodeFitMode Fit
    {
        get => Read(() => fit);
        set => Mutate(() =>
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            if (value == fit) return;
            fit = value;
            InvalidateIntrinsicSize();
        });
    }

    public Color ForegroundColor { get => Read(() => foreground); set => Mutate(() => SetColor(ref foreground, value)); }
    public Color BackgroundColor { get => Read(() => background); set => Mutate(() => SetColor(ref background, value)); }
    public Color FallbackColor { get => Read(() => fallbackColor); set => Mutate(() => SetColor(ref fallbackColor, value)); }

    private void SetColor(ref Color field, Color value)
    {
        value.ValidatePacked(nameof(value));
        Set(ref field, value);
    }

    /// <summary>Optional single-line printable ASCII label for a box too small for a scale-one code.</summary>
    public string FallbackContent
    {
        get => Read(() => fallbackContent);
        set => Mutate(() =>
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.AsSpan().IndexOfAnyExceptInRange(' ', '~') >= 0)
                throw new ArgumentException("Fallback content must be printable ASCII.", nameof(value));
            if (value == fallbackContent) return;
            fallbackContent = value;
            InvalidateIntrinsicSize();
        });
    }

    private void UpdateSymbol(string value, ErrorCorrectionLevel requested, QrEncodeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (value == content && requested == level && options == encodeOptions) return;
        QRCode next = QRCode.EncodeText(value, requested, options);
        ValidateExtent(next.Size, quietZone, scale);
        bool sizeChanged = next.Size != symbol.Size;
        (content, level, encodeOptions, symbol) = (value, requested, options, next);
        if (sizeChanged) InvalidateIntrinsicSize();
        else RequestRender();
    }

    private int TotalModules => symbol.Size + 2 * quietZone;

    private static void ValidateExtent(int size, int border, int requestedScale)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(border, QRCode.MinimumQuietZone);
        ArgumentOutOfRangeException.ThrowIfLessThan(requestedScale, 1);
        if (size + 2L * border > int.MaxValue / requestedScale)
            throw new ArgumentOutOfRangeException(nameof(requestedScale), "QR dimensions must fit in integer cell coordinates.");
    }

    private int ResolveScale(double width, double height)
    {
        if (fit == QRCodeFitMode.None) return scale;
        double widthScale = Math.Floor(width / TotalModules);
        double heightScale = Math.Floor(height * 2 / TotalModules);
        return (int)Math.Clamp(Math.Min(widthScale, heightScale), 0, scale);
    }

    private LayoutSize Measure(float width, MeasureMode widthMode, float height, MeasureMode heightMode)
    {
        double availableWidth = widthMode == MeasureMode.Undefined || float.IsNaN(width) ? double.PositiveInfinity : Math.Floor(width);
        double availableHeight = heightMode == MeasureMode.Undefined || float.IsNaN(height) ? double.PositiveInfinity : Math.Floor(height);
        int effective = ResolveScale(availableWidth, availableHeight);
        if (effective != 0)
        {
            int pixels = TotalModules * effective;
            return new(pixels, pixels / 2 + pixels % 2);
        }
        return fallbackContent.Length == 0 ? new(0, 0) : new((float)Math.Clamp(availableWidth, 0, fallbackContent.Length), 1);
    }

    protected override void RenderSelf(RecordingSurface surface)
    {
        CellRect bounds = surface.Bounds, clip = surface.Clip;
        if (bounds.Width <= 0 || bounds.Height <= 0 || clip.Width <= 0 || clip.Height <= 0) return;
        int effective = ResolveScale(bounds.Width, bounds.Height);
        if (effective == 0)
        {
            PaintFallback(surface, bounds, clip);
            return;
        }

        int pixels = TotalModules * effective;
        long left = (long)bounds.X + Math.Max(0, (bounds.Width - pixels) / 2);
        long topPixels = 2L * bounds.Y + Math.Max(0, (2L * bounds.Height - pixels) / 2);
        long startX = Math.Max(left, clip.X), startY = Math.Max(topPixels >> 1, clip.Y);
        long endX = Math.Min(Math.Min(left + pixels, (long)bounds.X + bounds.Width), (long)clip.X + clip.Width);
        long endY = Math.Min(Math.Min((topPixels + pixels + 1) >> 1, (long)bounds.Y + bounds.Height), (long)clip.Y + clip.Height);
        if (startX >= endX || startY >= endY) return;
        // Intersect only the drawing work with the native clip and own paint box. Keep the symbol's origin
        // in the original paint box so scrolling and clipping never move or squeeze the QR grid.
        for (long y = startY; y < endY;)
        {
            long topPixel = y * 2 - topPixels;
            int top = ModuleAt(topPixel, effective, out long nextTop);
            int bottom = ModuleAt(topPixel + 1, effective, out long nextBottom);
            // A band can end when either half reaches the next module row.
            long bandEnd = Math.Min(endY, y + (Math.Min(nextTop - topPixel, nextBottom - (topPixel + 1)) + 1) / 2);
            long runStart = startX;
            char glyph = ' ';
            for (long x = startX; x < endX;)
            {
                int moduleX = ModuleAt(x - left, effective, out long nextColumn);
                bool darkTop = moduleX >= 0 && top >= 0 && symbol.GetModule(moduleX, top);
                bool darkBottom = moduleX >= 0 && bottom >= 0 && symbol.GetModule(moduleX, bottom);
                char nextGlyph = darkTop ? (darkBottom ? '█' : '▀') : (darkBottom ? '▄' : ' ');
                if (nextGlyph != glyph)
                {
                    if (x > runStart) PaintRun(surface, glyph, (int)runStart, (int)y, (int)x, (int)bandEnd);
                    runStart = x;
                    glyph = nextGlyph;
                }
                x = Math.Min(endX, left + nextColumn);
            }
            if (endX > runStart) PaintRun(surface, glyph, (int)runStart, (int)y, (int)endX, (int)bandEnd);
            y = bandEnd;
        }
    }

    private void PaintRun(RecordingSurface surface, char glyph, int left, int top, int right, int bottom)
    {
        // A grid with only inner borders on one axis fills the run with the same scalar and
        // colors. Put the outer offsets just outside the painted cells. The native grid uses
        // the same cell blending (including packed color intent) and still applies the slot clip.
        int width = right - left, height = bottom - top;
        const int MaxBorders = 128;
        if ((long)width * height <= 4)
        {
            for (int y = top; y < bottom; y++)
                for (int x = left; x < right; x++)
                    surface.SetCellWithAlphaBlending(x, y, new(glyph), foreground, background);
            return;
        }

        Span<Rune> characters = stackalloc Rune[11];
        characters.Fill(new(glyph));
        bool horizontal = height <= width;
        ReadOnlySpan<int> edges = horizontal ? [left - 1, right - 1] : [top - 1, bottom - 1];
        Span<int> borders = stackalloc int[MaxBorders + 2];
        int start = horizontal ? top : left;
        int end = horizontal ? bottom : right;
        while (start < end)
        {
            int count = Math.Min(end - start, MaxBorders);
            for (int i = 0; i < count + 2; i++) borders[i] = start + (i - 1);
            ReadOnlySpan<int> lines = borders[..(count + 2)];
            surface.DrawGrid(horizontal ? edges : lines, horizontal ? lines : edges, foreground, background,
                drawInner: true, drawOuter: false, borderCharacters: characters);
            start += count;
        }
    }

    private void PaintFallback(RecordingSurface surface, CellRect bounds, CellRect clip)
    {
        int length = Math.Min(fallbackContent.Length, bounds.Width);
        long x = (long)bounds.X + (bounds.Width - length) / 2;
        long y = (long)bounds.Y + bounds.Height / 2;
        if (y < clip.Y || y >= (long)clip.Y + clip.Height) return;
        long end = Math.Min(x + length, (long)clip.X + clip.Width);
        for (long start = Math.Max(x, clip.X); start < end;)
        {
            // Native text draws accept at most 65,536 UTF-8 bytes (one byte per fallback cell).
            int count = (int)Math.Min(end - start, 65_536);
            int offset = (int)(start - x);
            surface.DrawText(fallbackContent.Substring(offset, count), (int)start, (int)y, fallbackColor, Color.Transparent);
            start += count;
        }
    }

    private int ModuleAt(long pixel, int effectiveScale, out long nextBoundary)
    {
        long first = (long)quietZone * effectiveScale;
        if (pixel < first) { nextBoundary = first; return -1; }
        long module = (pixel - first) / effectiveScale;
        if (module >= symbol.Size) { nextBoundary = (long)int.MaxValue + 2; return -1; }
        nextBoundary = first + (module + 1) * effectiveScale;
        return (int)module;
    }
}
