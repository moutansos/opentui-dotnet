using System.Text;
using Bbt.OpenTui.Interop;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Rendering;

/// <summary>Context-owned offscreen cells. Signed drawing origins are clipped by native code.
/// Related resources must share the explicit canonical owner; this is not a Session frame adapter.</summary>
public sealed unsafe partial class OptimizedBuffer : NativeResource
{
    // Only native-accepted dimensions are cached. Every access is dispatched and checks lifetime.
    private int width, height;
    private readonly WidthMethod widthMethod;
    internal bool IsNodeSurface { get; }
    public WidthMethod WidthMethod => Use(NativeOperation.Read, (_, _) => widthMethod);

    public OptimizedBuffer(ResourceContext owner, int width, int height, bool respectAlpha = false,
        WidthMethod widthMethod = WidthMethod.Unicode)
        : this(owner, width, height, respectAlpha, widthMethod, isNodeSurface: false) { }

    internal OptimizedBuffer(ResourceContext owner, int width, int height, bool respectAlpha, WidthMethod widthMethod, bool isNodeSurface)
        : this(owner, Create(owner, width, height, respectAlpha, widthMethod), isNodeSurface) { }

    private OptimizedBuffer(ResourceContext owner, Creation created, bool isNodeSurface) : base(owner, created.Registration)
    {
        width = created.Width; height = created.Height; widthMethod = created.Method;
        IsNodeSurface = isNodeSurface;
    }

    private sealed record Creation(NativeRegistration Registration, int Width, int Height, WidthMethod Method);

    private static Creation Create(ResourceContext owner, int width, int height, bool alpha, WidthMethod method)
    {
        ArgumentNullException.ThrowIfNull(owner);
        Dimensions(width, height);
        if (!Enum.IsDefined(method)) throw new ArgumentOutOfRangeException(nameof(method));
        // Creation, registration and publication of all construction state share one owner operation.
        // CreateResource cleans up if registration or publication throws (preserving both errors).
        return owner.Native.CreateResource(NativeResourceKind.Buffer, (ot_context* context, ot_handle* result) =>
        {
            ot_buffer_options options = ot_buffer_options.Init();
            options.width = (uint)width; options.height = (uint)height;
            options.width_method = (uint)method;
            options.flags = alpha ? OT_BUFFER_RESPECT_ALPHA : 0;
            return Native.ot_buffer_create(context, &options, result);
        }, registration => new Creation(registration, width, height, method));
    }

    internal static void Dimensions(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        _ = checked(width * height);
    }

    internal static void Rectangle(int x, int y, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        _ = checked(x + width); _ = checked(y + height);
    }

    public int Width => Use(NativeOperation.Read, (_, _) => width);
    public int Height => Use(NativeOperation.Read, (_, _) => height);

    public void Clear(Color background) => Use(NativeOperation.Mutation, (state, handle) =>
    {
        ClearCore(state, handle, null, background);
        return 0;
    });

    internal static void ClearCore(NativeOwnerState state, ot_handle handle, ot_scene_frame_request* frame, Color background)
    {
        var draw = ClearRecord(background);
        state.Check(Native.ot_buffer_draw(state.Pointer, &handle, frame, &draw.header, null, null, 0, null, 0), "ot_buffer_draw clear", handle);
    }

    internal static ot_buffer_draw_clear ClearRecord(Color background)
    {
        ot_buffer_draw_clear draw = ot_buffer_draw_clear.Init();
        draw.header.operation = OT_BUFFER_DRAW_CLEAR;
        Pack(draw.background, background);
        return draw;
    }

    /// <summary>Same size is a no-op. A successful size change clears to opaque black;
    /// native clips/opacity persist. Failure preserves the accepted dimensions and cells.</summary>
    public void Resize(int width, int height)
    {
        Dimensions(width, height);
        Use(NativeOperation.Mutation, (state, handle) =>
        {
            state.Check(Native.ot_buffer_resize(state.Pointer, &handle, (uint)width, (uint)height), "ot_buffer_resize", handle);
            this.width = width; this.height = height;
            return 0;
        });
    }

    /// <summary>One atomic native text draw, at most 65,536 UTF-8 bytes. .NET unpaired
    /// surrogates use UTF-8 replacement fallback. Null background uses the existing background;
    /// explicit transparent background is still supplied to native. Only low eight style bits are draw inputs.</summary>
    public void DrawText(string text, int x, int y, Color foreground, Color? background = null, TextAttributes attributes = TextAttributes.None)
    {
        byte[] utf8 = Encode(text, nameof(text));
        Use(NativeOperation.Mutation, (state, handle) =>
        {
            TextCore(state, handle, null, utf8, x, y, foreground, background, attributes);
            return 0;
        });
    }

    internal static void TextCore(NativeOwnerState state, ot_handle handle, ot_scene_frame_request* frame, byte[] utf8,
        int x, int y, Color foreground, Color? background, TextAttributes attributes)
    {
        TextCore(state, handle, frame, TextRecord(x, y, foreground, background, attributes), utf8);
    }

    internal static void TextCore(NativeOwnerState state, ot_handle handle, ot_scene_frame_request* frame,
        ot_buffer_draw_text_record draw, ReadOnlySpan<byte> utf8)
    {
        fixed (byte* bytes = utf8)
            state.Check(Native.ot_buffer_draw(state.Pointer, &handle, frame, &draw.header, null,
                bytes, (uint)utf8.Length, null, 0), "ot_buffer_draw text", handle);
    }

    internal static ot_buffer_draw_text_record TextRecord(int x, int y, Color foreground, Color? background, TextAttributes attributes)
    {
        ot_buffer_draw_text_record draw = ot_buffer_draw_text_record.Init();
        draw.header.operation = OT_BUFFER_DRAW_TEXT;
        draw.header.flags = background.HasValue ? OT_BUFFER_DRAW_HAS_BACKGROUND : 0;
        draw.x = x; draw.y = y; draw.attributes = (uint)attributes;
        Pack(draw.foreground, foreground);
        Pack(draw.background, background.GetValueOrDefault());
        return draw;
    }

    internal static ot_buffer_draw_text_record TextFitRecord(int x, int y, int width, Color foreground, Color? background,
        bool ellipsis, TextAttributes attributes)
    {
        Rectangle(x, y, width, 0);
        BufferDrawing.ValidateStyle(foreground, background, attributes);
        var draw = TextRecord(x, y, foreground, background, attributes);
        draw.max_width = (uint)width;
        if (ellipsis) draw.header.flags |= OT_BUFFER_DRAW_FIT_ELLIPSIS;
        return draw;
    }

    /// <summary>Zero extents draw nothing; negative extents are rejected.</summary>
    public void FillRect(int x, int y, int width, int height, Color background)
    {
        Rectangle(x, y, width, height);
        Use(NativeOperation.Mutation, (state, handle) =>
        {
            FillCore(state, handle, null, x, y, width, height, background);
            return 0;
        });
    }

    internal static void FillCore(NativeOwnerState state, ot_handle handle, ot_scene_frame_request* frame,
        int x, int y, int width, int height, Color background)
    {
        var draw = FillRecord(x, y, width, height, background);
        state.Check(Native.ot_buffer_draw(state.Pointer, &handle, frame, &draw.header, null, null, 0, null, 0), "ot_buffer_draw fill", handle);
    }

    internal static ot_buffer_draw_fill FillRecord(int x, int y, int width, int height, Color background)
    {
        ot_buffer_draw_fill draw = ot_buffer_draw_fill.Init();
        draw.header.operation = OT_BUFFER_DRAW_FILL;
        draw.x = x; draw.y = y; draw.width = (uint)width; draw.height = (uint)height;
        Pack(draw.background, background);
        return draw;
    }

    /// <summary>Compose same-owner native cells/pool references. Omitted extents mean remaining
    /// source dimensions; explicitly zero extents draw nothing. Source RespectAlpha controls blending.</summary>
    public void Compose(OptimizedBuffer source, int x, int y) => Compose(source, x, y, 0, 0);

    public void Compose(OptimizedBuffer source, int x, int y, int sourceX = 0, int sourceY = 0,
        int? sourceWidth = null, int? sourceHeight = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (ReferenceEquals(this, source)) throw new ArgumentException("Source and destination must differ.", nameof(source));
        RequireSameContext(source);
        var command = ComposeRecord(x, y, sourceX, sourceY, sourceWidth, sourceHeight);
        Use(NativeOperation.Mutation, (state, handle) => source.Use(NativeOperation.Read, (_, sourceHandle) =>
        {
            ComposeCore(state, handle, null, command, sourceHandle);
            return 0;
        }));
    }

    internal static void ComposeCore(NativeOwnerState state, ot_handle handle, ot_scene_frame_request* frame,
        ot_buffer_draw_compose draw, ot_handle source) =>
        state.Check(Native.ot_buffer_draw(state.Pointer, &handle, frame, &draw.header, &source,
            null, 0, null, 0), "ot_buffer_draw compose", handle);

    internal static ot_buffer_draw_compose ComposeRecord(int x, int y, int sourceX, int sourceY, int? sourceWidth, int? sourceHeight)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sourceX); ArgumentOutOfRangeException.ThrowIfNegative(sourceY);
        if (sourceWidth < 0) throw new ArgumentOutOfRangeException(nameof(sourceWidth));
        if (sourceHeight < 0) throw new ArgumentOutOfRangeException(nameof(sourceHeight));
        ot_buffer_draw_compose draw = ot_buffer_draw_compose.Init();
        draw.header.operation = OT_BUFFER_DRAW_COMPOSE;
        draw.header.flags = (sourceWidth.HasValue ? OT_BUFFER_DRAW_HAS_SOURCE_WIDTH : 0)
            | (sourceHeight.HasValue ? OT_BUFFER_DRAW_HAS_SOURCE_HEIGHT : 0);
        draw.x = x; draw.y = y; draw.source_x = (uint)sourceX; draw.source_y = (uint)sourceY;
        draw.source_width = (uint)sourceWidth.GetValueOrDefault(); draw.source_height = (uint)sourceHeight.GetValueOrDefault();
        return draw;
    }

    /// <summary>Pushes even an empty clip. Push/draw/pop are separate operations; wrap a
    /// multi-command scope in ResourceContext.Invoke to prevent unrelated producers interleaving.</summary>
    public void PushClip(int x, int y, int width, int height)
    {
        Rectangle(x, y, width, height);
        Stack(OT_BUFFER_STACK_PUSH_SCISSOR, x, y, width, height);
    }
    public void PopClip() => Stack(OT_BUFFER_STACK_POP_SCISSOR);
    public void ClearClips() => Stack(OT_BUFFER_STACK_CLEAR_SCISSORS);

    /// <summary>Finite values are clamped by native to [0,1]; nested opacity multiplies.</summary>
    public void PushOpacity(float opacity)
    {
        if (!float.IsFinite(opacity)) throw new ArgumentOutOfRangeException(nameof(opacity));
        Stack(OT_BUFFER_STACK_PUSH_OPACITY, opacity: opacity);
    }
    public void PopOpacity() => Stack(OT_BUFFER_STACK_POP_OPACITY);
    public void ClearOpacity() => Stack(OT_BUFFER_STACK_CLEAR_OPACITY);
    public float Opacity => Stack(OT_BUFFER_STACK_GET_OPACITY);

    /// <summary>Runs a balanced clip scope as one owner operation; preserves drawing and cleanup errors.</summary>
    public void WithClip(int x, int y, int width, int height, Action<OptimizedBuffer> draw) =>
        Scoped(() => PushClip(x, y, width, height), PopClip, draw);

    /// <summary>Runs a balanced opacity scope as one owner operation; preserves drawing and cleanup errors.</summary>
    public void WithOpacity(float opacity, Action<OptimizedBuffer> draw) =>
        Scoped(() => PushOpacity(opacity), PopOpacity, draw);

    private void Scoped(Action push, Action pop, Action<OptimizedBuffer> draw)
    {
        ArgumentNullException.ThrowIfNull(draw);
        ResourceContext.Invoke(() => RunScope(push, pop, () => draw(this)));
    }

    internal static void RunScope(Action push, Action pop, Action draw)
    {
        push(); // Failed pushes must not pop a pre-existing entry.
        Exception? primary = null;
        try { draw(); }
        catch (Exception error) { primary = error; throw; }
        finally { PopScope(pop, primary); }
    }

    // Separate handler from the finally body, also preserving aggregation after trimming.
    private static void PopScope(Action pop, Exception? primary)
    {
        try { pop(); }
        catch (Exception cleanup)
        {
            if (primary is not null) throw new AggregateException(primary, cleanup);
            throw;
        }
    }

    private float Stack(uint operation, int x = 0, int y = 0, int width = 0, int height = 0, float opacity = 1) =>
        Use(NativeOperation.Mutation, (state, handle) =>
            StackCore(state, handle, null, operation, x, y, width, height, opacity));

    internal static float StackCore(NativeOwnerState state, ot_handle handle, ot_scene_frame_request* frame,
        uint operation, int x = 0, int y = 0, int width = 0, int height = 0, float opacity = 1)
    {
        // Exact 0.8.4 implementation requires BOTH pointers, for EVERY selector (including pop/get/clip).
        float input = opacity, output = 1;
        state.Check(Native.ot_buffer_stack(state.Pointer, &handle, frame, operation, x, y,
            (uint)width, (uint)height, &input, &output), "ot_buffer_stack", handle);
        return output;
    }

    public void DrawBox(int x, int y, int width, int height, Color border, Color background, bool fill = true, string? title = null) =>
        DrawBox(x, y, width, height, new BoxDrawingOptions
        {
            Border = BorderSides.All, BorderColor = border, BackgroundColor = background, ShouldFill = fill, Title = title
        });

    /// <summary>Draws a box with native clipping. Each title independently allows 65,536 UTF-8 bytes.
    /// Native allocation failure during title drawing can partially modify a box; discard that draft.</summary>
    public void DrawBox(int x, int y, int width, int height, BoxDrawingOptions options)
    {
        var titles = PrepareBox(x, y, width, height, options);
        Use(NativeOperation.Mutation, (state, handle) =>
        {
            BoxCore(state, handle, null, x, y, width, height, options, titles.Top, titles.Bottom);
            return 0;
        });
    }

    internal static (byte[] Top, byte[] Bottom) PrepareBox(int x, int y, int width, int height, BoxDrawingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Rectangle(x, y, width, height);
        options.Validate();
        // Validate BOTH byte counts before allocating either byte array or dispatching any mutation.
        _ = ByteCount(options.Title ?? "", nameof(options.Title));
        _ = ByteCount(options.BottomTitle ?? "", nameof(options.BottomTitle));
        return (Encoding.UTF8.GetBytes(options.Title ?? ""), Encoding.UTF8.GetBytes(options.BottomTitle ?? ""));
    }

    internal static void BoxCore(NativeOwnerState state, ot_handle handle, ot_scene_frame_request* frame,
        int x, int y, int width, int height, BoxDrawingOptions options, byte[] top, byte[] bottom)
    {
        var draw = BoxRecord(x, y, width, height, options);
        fixed (byte* t = top) fixed (byte* b = bottom)
            state.Check(Native.ot_buffer_draw(state.Pointer, &handle, frame, &draw.header, null,
                t, (uint)top.Length, b, (uint)bottom.Length), "ot_buffer_draw box", handle);
    }

    internal static ot_buffer_draw_box BoxRecord(int x, int y, int width, int height, BoxDrawingOptions options)
    {
        ot_buffer_draw_box draw = ot_buffer_draw_box.Init();
        draw.header.operation = OT_BUFFER_DRAW_BOX;
        draw.x = x; draw.y = y; draw.width = (uint)width; draw.height = (uint)height;
        draw.packed_options = (uint)options.Border | (options.ShouldFill ? 16u : 0)
            | ((uint)options.TitleAlignment << 5) | ((uint)options.BottomTitleAlignment << 7);
        Pack(draw.foreground, options.BorderColor); Pack(draw.background, options.BackgroundColor);
        Pack(draw.title_color, options.TitleColor ?? options.BorderColor);
        BufferDrawing.BorderCharacters(options.BorderStyle).CopyTo(new Span<uint>(draw.border_chars, 11));
        return draw;
    }

    /// <summary>Owned immutable copy, resolved using native per-cell UTF-8 lengths. Image cells
    /// are rejected until faithful image snapshots exist; native quadrant fallback is not an image snapshot.</summary>
    public CellFrame Capture() => Use(NativeOperation.Mutation, (state, handle) => BufferCapture.Copy(state, handle, widthMethod, rejectImages: true));

    /// <summary>Native resolved text, preserving spaces and omitting continuation text. With
    /// lineBreaks, a LF follows EVERY row, including the last (unlike CellFrame.ToPlainText).
    /// Images, if present, use native text/quadrant fallback rather than faithful image capture.</summary>
    public string GetText(bool lineBreaks = false) => Use(NativeOperation.Mutation, (state, handle) =>
    {
        CellFrame frame = BufferCapture.Copy(state, handle, widthMethod, rejectImages: false);
        return lineBreaks ? frame.ToPlainText() + "\n" : string.Concat(frame.Cells.Select(cell => cell.Text));
    });

    private static int ByteCount(string text, string parameter)
    {
        int count = Encoding.UTF8.GetByteCount(text);
        if (count > OT_BUFFER_TEXT_BYTES_MAX)
            throw new ArgumentException("Text exceeds the 65,536 UTF-8 byte limit for one native buffer draw.", parameter);
        return count;
    }
    internal static byte[] Encode(string text, string parameter)
    {
        ArgumentNullException.ThrowIfNull(text);
        _ = ByteCount(text, parameter);
        return Encoding.UTF8.GetBytes(text);
    }
    internal static void Pack(ushort* destination, Color color)
    {
        destination[0] = color.PackedRed; destination[1] = color.PackedGreen;
        destination[2] = color.PackedBlue; destination[3] = color.PackedAlpha;
    }
}
