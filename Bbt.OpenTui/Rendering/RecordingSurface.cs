using System.Text;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Renderables;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Rendering;

/// <summary>Write-only drawing for one paint phase. Coordinates are absolute frame cells.
/// The surface expires when the synchronous phase returns. Cell/span reads, stack readback,
/// Unicode encoding and changing the destination's RespectAlpha are unavailable.</summary>
public sealed unsafe class RecordingSurface
{
    private readonly NativeOwnerState owner;
    private volatile SceneRecording? recording;
    private RenderContext.RecordingRetirement? retirements;
    private readonly CellRect bounds, clip;
    private readonly float opacity;

    internal RecordingSurface(NativeOwnerState owner, SceneRecording recording, ot_scene_paint_slot slot,
        RenderContext.RecordingRetirement retirements)
    {
        this.owner = owner;
        this.recording = recording;
        this.retirements = retirements;
        bounds = new ScenePaintBox(slot.paint).Cells;
        clip = new(slot.clip_x, slot.clip_y, checked((int)slot.clip_width), checked((int)slot.clip_height));
        opacity = slot.opacity;
    }

    internal void Revoke() { recording = null; retirements = null; }

    private SceneRecording Writer
    {
        get
        {
            SceneRecording writer = recording ?? throw new ObjectDisposedException(nameof(RecordingSurface));
            if (!owner.CheckAccess || !owner.InRecording)
                throw new InvalidOperationException("Paint recording requires its synchronous owner callback.");
            return writer;
        }
    }

    /// <summary>The node's prepared paint rectangle, which may be newer than its last notified Bounds.</summary>
    public CellRect Bounds { get { _ = Writer; return bounds; } }
    public CellRect Clip { get { _ = Writer; return clip; } }
    public float InheritedOpacity { get { _ = Writer; return opacity; } }

    // A built-in phase may decorate a different node while preserving its own paint
    // position. Skip pending targets now, and qualify the phase against later requests.
    internal bool RequireLiveTarget(Renderable target)
    {
        var writer = Writer;
        if (retirements!.Contains(target)) return false;
        writer.RequireLiveTarget(target.NativeNumber);
        return true;
    }

    /// <summary>Request checked retirement of a live non-root node and its subtree after recording,
    /// before playback. This is not immediate disposal. Later phases of those nodes are skipped.</summary>
    public void RequestRetirement(Renderable node)
    {
        _ = Writer;
        retirements!.Request(node, owner);
    }

    /// <summary>Request checked retirement of a live, independently owned buffer in this Context.
    /// Node-owned surfaces cannot be retired separately. Later compositions of a pending source do nothing.</summary>
    public void RequestRetirement(OptimizedBuffer source)
    {
        _ = Writer;
        retirements!.Request(source, owner);
    }

    /// <summary>Clears the whole destination, ignoring the slot's clip and opacity.</summary>
    public void Clear(Color background) => Writer.Draw(OptimizedBuffer.ClearRecord(background));

    public void FillRect(int x, int y, int width, int height, Color background)
    {
        var writer = Writer;
        OptimizedBuffer.Rectangle(x, y, width, height);
        writer.Draw(OptimizedBuffer.FillRecord(x, y, width, height, background));
    }

    public void DrawText(string text, int x, int y, Color foreground, Color? background = null,
        TextAttributes attributes = TextAttributes.None) => Writer.Draw(
            OptimizedBuffer.TextRecord(x, y, foreground, background, attributes), OptimizedBuffer.Encode(text, nameof(text)));

    /// <summary>Record text fitted by native display cells. Width zero draws nothing.</summary>
    public void DrawTextFit(string text, int x, int y, int width, Color foreground, Color? background = null,
        bool ellipsis = false, TextAttributes attributes = TextAttributes.None)
    {
        var writer = Writer;
        var draw = OptimizedBuffer.TextFitRecord(x, y, width, foreground, background, ellipsis, attributes);
        ArgumentNullException.ThrowIfNull(text);
        if (width != 0) writer.Draw(draw, OptimizedBuffer.Encode(text, nameof(text)));
    }

    internal void DrawLabelFit(string text, int x, int y, int width, Color foreground)
    {
        if (!TextIntersectsClip(x, y, width) || text.Length == 0) return;
        DrawTextFit(OptimizedBuffer.Encode(text, nameof(text)), x, y, width, foreground, ellipsis: false);
    }

    // A disjoint fitted row cannot affect playback. Intersect only to reject it;
    // keep the full origin and width for native fitting of every intersecting row.
    internal bool TextIntersectsClip(int x, int y, int width)
    {
        _ = Writer;
        return width > 0 && clip.Width > 0 && y >= clip.Y && y < (long)clip.Y + clip.Height
            && x < (long)clip.X + clip.Width && (long)x + width > clip.X;
    }

    internal void DrawTextFit(ReadOnlySpan<byte> utf8, int x, int y, int width, Color foreground, bool ellipsis)
    {
        var writer = Writer;
        // An explicit transparent background blends over the cells already painted.
        var draw = OptimizedBuffer.TextRecord(x, y, foreground, Color.Transparent, TextAttributes.None);
        draw.max_width = (uint)width;
        if (ellipsis) draw.header.flags |= OT_BUFFER_DRAW_FIT_ELLIPSIS;
        writer.Draw(draw, utf8);
    }

    /// <summary>Record a clipped, unblended cell overwrite.</summary>
    public void SetCell(int x, int y, Rune character, Color foreground, Color background,
        TextAttributes attributes = TextAttributes.None) => Writer.Draw(
            BufferDrawing.CellRecord(OT_BUFFER_DRAW_CELL, x, y, character, foreground, background, attributes));

    public void SetCellWithAlphaBlending(int x, int y, Rune character, Color foreground, Color background,
        TextAttributes attributes = TextAttributes.None) => Writer.Draw(
            BufferDrawing.CellRecord(OT_BUFFER_DRAW_CELL_BLEND, x, y, character, foreground, background, attributes));

    public void DrawChar(Rune character, int x, int y, Color foreground, Color background,
        TextAttributes attributes = TextAttributes.None) => Writer.Draw(
            BufferDrawing.CellRecord(OT_BUFFER_DRAW_CHAR, x, y, character, foreground, background, attributes));

    /// <summary>Record one glyph from a live same-Context resource encoded before the paint phase.</summary>
    public void DrawChar(EncodedUnicode text, int glyphIndex, int x, int y, Color foreground, Color background,
        TextAttributes attributes = TextAttributes.None)
    {
        var writer = Writer;
        ArgumentNullException.ThrowIfNull(text);
        ot_handle handle = text.BorrowHandle(owner);
        text.ValidateIndex(glyphIndex);
        BufferDrawing.ValidateStyle(foreground, background, attributes);
        writer.Unicode(text, handle, glyphIndex, x, y, foreground, background, attributes);
    }

    /// <inheritdoc cref="OptimizedBuffer.DrawGrid"/>
    public void DrawGrid(ReadOnlySpan<int> columns, ReadOnlySpan<int> rows, Color foreground, Color background,
        bool drawInner = true, bool drawOuter = true, BorderStyle borderStyle = BorderStyle.Single,
        ReadOnlySpan<Rune> borderCharacters = default)
    {
        var writer = Writer;
        var options = BufferDrawing.GridOptions(columns, rows, foreground, background, drawInner, drawOuter,
            borderStyle, borderCharacters, owner.RenderCellsMax);
        writer.Grid(options, columns, rows);
    }

    /// <inheritdoc cref="OptimizedBuffer.DrawPackedBuffer"/>
    public void DrawPackedBuffer(ReadOnlySpan<byte> data, int x, int y, int width, int height) =>
        Writer.Packed(BufferDrawing.PackedCells(data, width, height), x, y, width, height);

    /// <inheritdoc cref="OptimizedBuffer.DrawSupersampleBuffer"/>
    public void DrawSupersampleBuffer(ReadOnlySpan<byte> pixels, int x, int y, SupersampleFormat format, int bytesPerRow)
    {
        var writer = Writer;
        BufferDrawing.ValidateSupersample(pixels, format, bytesPerRow);
        writer.Supersample(pixels, x, y, format, bytesPerRow);
    }

    /// <inheritdoc cref="OptimizedBuffer.DrawGrayscaleBuffer"/>
    public void DrawGrayscaleBuffer(ReadOnlySpan<float> intensities, int x, int y, int width, int height,
        Color? foreground = null, Color? background = null, bool supersampled = false) =>
        Writer.Grayscale(BufferDrawing.GrayscaleSamples(intensities, width, height, foreground, background),
            x, y, width, height, foreground, background, supersampled);

    public void DrawBox(int x, int y, int width, int height, Color border, Color background, bool fill = true, string? title = null) =>
        DrawBox(x, y, width, height, new BoxDrawingOptions
        { Border = BorderSides.All, BorderColor = border, BackgroundColor = background, ShouldFill = fill, Title = title });

    public void DrawBox(int x, int y, int width, int height, BoxDrawingOptions options)
    {
        var writer = Writer;
        var titles = OptimizedBuffer.PrepareBox(x, y, width, height, options);
        writer.Draw(OptimizedBuffer.BoxRecord(x, y, width, height, options), titles.Top, titles.Bottom);
    }

    /// <summary>Record composition of a live same-Context owned buffer. Native reads its cells at playback.</summary>
    public void Compose(OptimizedBuffer source, int x, int y, int sourceX = 0, int sourceY = 0,
        int? sourceWidth = null, int? sourceHeight = null)
    {
        var writer = Writer;
        ArgumentNullException.ThrowIfNull(source);
        ot_handle handle = source.BorrowHandle(owner);
        var draw = OptimizedBuffer.ComposeRecord(x, y, sourceX, sourceY, sourceWidth, sourceHeight);
        if (retirements!.Contains(source)) return;
        writer.Draw(draw, source: handle, retained: source);
    }

    public void PushClip(int x, int y, int width, int height)
    {
        var writer = Writer;
        OptimizedBuffer.Rectangle(x, y, width, height);
        writer.Stack(OT_BUFFER_STACK_PUSH_SCISSOR, x, y, width, height);
    }
    public void PopClip() => Writer.Stack(OT_BUFFER_STACK_POP_SCISSOR);
    public void ClearClips() => Writer.Stack(OT_BUFFER_STACK_CLEAR_SCISSORS);
    public void PushOpacity(float opacity)
    {
        var writer = Writer;
        if (!float.IsFinite(opacity)) throw new ArgumentOutOfRangeException(nameof(opacity));
        writer.Stack(OT_BUFFER_STACK_PUSH_OPACITY, opacity: opacity);
    }
    public void PopOpacity() => Writer.Stack(OT_BUFFER_STACK_POP_OPACITY);
    public void ClearOpacity() => Writer.Stack(OT_BUFFER_STACK_CLEAR_OPACITY);

    public void WithClip(int x, int y, int width, int height, Action<RecordingSurface> draw)
    {
        ArgumentNullException.ThrowIfNull(draw);
        OptimizedBuffer.RunScope(() => PushClip(x, y, width, height), PopClip, () => draw(this));
    }
    public void WithOpacity(float opacity, Action<RecordingSurface> draw)
    {
        ArgumentNullException.ThrowIfNull(draw);
        OptimizedBuffer.RunScope(() => PushOpacity(opacity), PopOpacity, () => draw(this));
    }

    /// <summary>Transform the whole frame regardless of clip or opacity. A uniform effect selects all cells.</summary>
    public void ApplyColorMatrix(ReadOnlySpan<float> matrix, float strength = 1, ColorMatrixChannel channel = ColorMatrixChannel.Both) =>
        Writer.Matrix(matrix, default, false, strength, channel, owner.RenderCellsMax);

    /// <summary>Transform cells selected by (x,y,weight) float triples, ignoring clip and opacity.
    /// An empty mask selects no cells; native ignores incomplete triples and invalid coordinates.</summary>
    public void ApplyColorMatrix(ReadOnlySpan<float> matrix, ReadOnlySpan<float> mask, float strength = 1,
        ColorMatrixChannel channel = ColorMatrixChannel.Both) => Writer.Matrix(matrix, mask, true, strength, channel, owner.RenderCellsMax);
}
