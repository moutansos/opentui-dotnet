using System.Text;
using Bbt.OpenTui.Interop;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Rendering;

/// <summary>Byte order for 8-bit, four-channel supersample pixels.</summary>
public enum SupersampleFormat : uint { Bgra8Unorm = 0, Rgba8Unorm = 1 }

/// <summary>Which cell colors a matrix transforms.</summary>
public enum ColorMatrixChannel : uint { Foreground = 1, Background = 2, Both = 3 }

// Shared validation and checked operations. Native determines clip, opacity, glyph width,
// and which samples are visible; this code only validates the input and marshals its layout.
internal static unsafe class BufferDrawing
{
    internal static void ValidateStyle(Color foreground, Color? background, TextAttributes attributes)
    {
        foreground.ValidatePacked(nameof(foreground));
        background?.ValidatePacked(nameof(background));
        if (((uint)attributes & ~255u) != 0) throw new ArgumentOutOfRangeException(nameof(attributes));
    }

    internal static ot_buffer_draw_cell CellRecord(uint operation, int x, int y, Rune character,
        Color foreground, Color background, TextAttributes attributes)
    {
        ValidateStyle(foreground, background, attributes);
        ot_buffer_draw_cell draw = ot_buffer_draw_cell.Init();
        draw.header.operation = operation;
        draw.x = x;
        draw.y = y;
        draw.character = (uint)character.Value;
        draw.attributes = (uint)attributes;
        OptimizedBuffer.Pack(draw.foreground, foreground);
        OptimizedBuffer.Pack(draw.background, background);
        return draw;
    }

    internal static void CellCore(NativeOwnerState owner, ot_handle target, ot_buffer_draw_cell draw, ot_scene_frame_request* frame = null) =>
        owner.Check(Native.ot_buffer_draw(owner.Pointer, &target, frame, &draw.header, null, null, 0, null, 0),
            "ot_buffer_draw cell", target);

    internal static ReadOnlySpan<uint> BorderCharacters(BorderStyle style) => style switch
    {
        BorderStyle.Double => ['╔', '╗', '╚', '╝', '═', '║', '╦', '╩', '╠', '╣', '╬'],
        BorderStyle.Rounded => ['╭', '╮', '╰', '╯', '─', '│', '┬', '┴', '├', '┤', '┼'],
        BorderStyle.Heavy => ['┏', '┓', '┗', '┛', '━', '┃', '┳', '┻', '┣', '┫', '╋'],
        _ => ['┌', '┐', '└', '┘', '─', '│', '┬', '┴', '├', '┤', '┼']
    };

    internal static ot_buffer_grid_options GridOptions(ReadOnlySpan<int> columns, ReadOnlySpan<int> rows,
        Color foreground, Color background, bool drawInner, bool drawOuter, BorderStyle borderStyle,
        ReadOnlySpan<Rune> borderCharacters, uint cellsMax)
    {
        ValidateOffsets(columns, cellsMax, nameof(columns));
        ValidateOffsets(rows, cellsMax, nameof(rows));
        ValidateStyle(foreground, background, TextAttributes.None);
        if (!Enum.IsDefined(borderStyle)) throw new ArgumentOutOfRangeException(nameof(borderStyle));

        ot_buffer_grid_options options = ot_buffer_grid_options.Init();
        options.flags = (drawInner ? OT_BUFFER_GRID_INNER : 0) | (drawOuter ? OT_BUFFER_GRID_OUTER : 0);
        OptimizedBuffer.Pack(options.foreground, foreground);
        OptimizedBuffer.Pack(options.background, background);
        if (borderCharacters.IsEmpty) BorderCharacters(borderStyle).CopyTo(new Span<uint>(options.border_chars, 11));
        else
        {
            if (borderCharacters.Length != 11) throw new ArgumentException("A grid requires 11 border characters.", nameof(borderCharacters));
            for (int i = 0; i < borderCharacters.Length; i++) options.border_chars[i] = (uint)borderCharacters[i].Value;
        }
        return options;
    }

    private static void ValidateOffsets(ReadOnlySpan<int> offsets, uint cellsMax, string parameter)
    {
        if ((long)offsets.Length > (long)cellsMax + 1)
            throw new ArgumentException("Grid offsets exceed the Context cell limit plus one.", parameter);
        for (int i = 1; i < offsets.Length; i++)
            if (offsets[i] <= offsets[i - 1]) throw new ArgumentException("Grid offsets must be strictly increasing.", parameter);
    }

    internal static void GridCore(NativeOwnerState owner, ot_handle handle, ot_buffer_grid_options options,
        ReadOnlySpan<int> columns, ReadOnlySpan<int> rows)
    {
        fixed (int* columnOffsets = columns, rowOffsets = rows)
            owner.Check(Native.ot_buffer_draw_grid(owner.Pointer, &handle, null, &options,
                columnOffsets, (uint)columns.Length, rowOffsets, (uint)rows.Length), "ot_buffer_draw_grid", handle);
    }

    internal static ReadOnlySpan<byte> PackedCells(ReadOnlySpan<byte> data, int width, int height)
    {
        const int bytesPerCell = 48;
        int bytes = checked(SourceCellCount(width, height) * bytesPerCell);
        if (data.Length < bytes || data.Length % bytesPerCell != 0)
            throw new ArgumentException("Packed data must contain complete 48-byte cells for the source dimensions.", nameof(data));
        return data[..bytes];
    }

    internal static void PackedCore(NativeOwnerState owner, ot_handle handle, ReadOnlySpan<byte> data,
        int x, int y, int width, int height)
    {
        fixed (byte* bytes = data)
            owner.Check(Native.ot_buffer_draw_packed(owner.Pointer, &handle, null, bytes, (uint)data.Length,
                x, y, (uint)width, (uint)height), "ot_buffer_draw_packed", handle);
    }

    internal static void ValidateSupersample(ReadOnlySpan<byte> pixels, SupersampleFormat format, int bytesPerRow)
    {
        if (format is not (SupersampleFormat.Bgra8Unorm or SupersampleFormat.Rgba8Unorm))
            throw new ArgumentOutOfRangeException(nameof(format));
        if (bytesPerRow <= 0 || bytesPerRow % 4 != 0) throw new ArgumentOutOfRangeException(nameof(bytesPerRow));
        if (pixels.Length % bytesPerRow != 0) throw new ArgumentException("Pixel data must contain complete rows.", nameof(pixels));
    }

    internal static void SupersampleCore(NativeOwnerState owner, ot_handle handle, ReadOnlySpan<byte> pixels,
        int x, int y, SupersampleFormat format, int bytesPerRow)
    {
        fixed (byte* bytes = pixels)
            owner.Check(Native.ot_buffer_draw_supersample(owner.Pointer, &handle, null, bytes, (uint)pixels.Length,
                x, y, (uint)format, (uint)bytesPerRow), "ot_buffer_draw_supersample", handle);
    }

    private static int SourceCellCount(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        return checked(width * height);
    }

    internal static ReadOnlySpan<float> GrayscaleSamples(ReadOnlySpan<float> intensities, int width, int height,
        Color? foreground, Color? background)
    {
        int count = SourceCellCount(width, height);
        if (intensities.Length < count) throw new ArgumentException("Grayscale data must contain every source sample.", nameof(intensities));
        foreground?.ValidatePacked(nameof(foreground));
        background?.ValidatePacked(nameof(background));
        return intensities[..count];
    }

    internal static void GrayscaleCore(NativeOwnerState owner, ot_handle handle, ReadOnlySpan<float> intensities,
        int x, int y, int width, int height, Color? foreground, Color? background, bool supersampled)
    {
        ushort* fg = stackalloc ushort[4];
        ushort* bg = stackalloc ushort[4];
        if (foreground is Color ink) OptimizedBuffer.Pack(fg, ink);
        if (background is Color backdrop) OptimizedBuffer.Pack(bg, backdrop);
        fixed (float* samples = intensities)
            owner.Check(Native.ot_buffer_draw_grayscale(owner.Pointer, &handle, null, samples, (uint)intensities.Length,
                x, y, (uint)width, (uint)height, foreground.HasValue ? fg : null, background.HasValue ? bg : null,
                supersampled ? 1u : 0u), "ot_buffer_draw_grayscale", handle);
    }

    internal static void ValidateMatrix(ReadOnlySpan<float> matrix, ReadOnlySpan<float> mask,
        float strength, ColorMatrixChannel channel, uint cellsMax)
    {
        if (matrix.Length != 16) throw new ArgumentException("A color matrix requires 16 values.", nameof(matrix));
        foreach (float value in matrix)
            if (!float.IsFinite(value)) throw new ArgumentException("Matrix values must be finite.", nameof(matrix));
        if (!float.IsFinite(strength)) throw new ArgumentOutOfRangeException(nameof(strength));
        if (channel is < ColorMatrixChannel.Foreground or > ColorMatrixChannel.Both) throw new ArgumentOutOfRangeException(nameof(channel));
        if (mask.Length / 3 > cellsMax) throw new ArgumentException("Mask triples exceed the Context cell limit.", nameof(mask));
    }

    internal static void MatrixCore(NativeOwnerState owner, ot_handle target, ot_scene_frame_request* frame,
        ReadOnlySpan<float> matrix, ReadOnlySpan<float> mask, bool hasMask, float strength, ColorMatrixChannel channel)
    {
        float emptyMask = 0;
        fixed (float* coefficients = matrix, cells = mask)
        {
            // A null pointer means uniform application. A supplied, empty mask affects no cells.
            float* selection = hasMask ? (mask.IsEmpty ? &emptyMask : cells) : null;
            owner.Check(Native.ot_buffer_color_matrix(owner.Pointer, &target, frame, coefficients, 16,
                selection, (uint)mask.Length, &strength, (uint)channel), "ot_buffer_color_matrix", target);
        }
    }
}
