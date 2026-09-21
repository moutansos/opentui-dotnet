using System.Text;
using Bbt.OpenTui.Interop;

namespace Bbt.OpenTui.Rendering;

/// <summary>Native offscreen cell buffer. Coordinates and dimensions are terminal cells, zero-based.</summary>
public sealed unsafe class OptimizedBuffer : NativeResource
{
    // Native cell encoding: the highest two bits identify the cell kind.
    private const uint CELL_TAG_MASK = 0xc0000000;
    private const uint CONTINUATION_TAG = 0xc0000000;
    private const uint PACKED_GRAPHEME_TAG = 0x80000000;
    private const uint IMAGE_TAG = 0x40000000;

    private readonly bool borrowed;

    public OptimizedBuffer(int width, int height, bool respectAlpha = false, WidthMethod widthMethod = WidthMethod.Unicode)
        : base(Create(width, height, respectAlpha, widthMethod), Native.DestroyBuffer) { }

    internal OptimizedBuffer(uint id, NativeResource owner) : base(id, null, owner) { borrowed = true; }

    private static uint Create(int width, int height, bool alpha, WidthMethod method)
    {
        Dimensions(width, height);
        if (!Enum.IsDefined(method)) throw new ArgumentOutOfRangeException(nameof(method));

        lock (NativeRuntime.Gate)
        {
            NativeRuntime.EnsureLoaded();
            return Native.CreateBuffer((uint)width, (uint)height, (byte)(alpha ? 1 : 0), method, null, 0);
        }
    }

    internal static void Dimensions(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        _ = checked(width * height);
    }

    public int Width
    {
        get
        {
            lock (NativeRuntime.Gate)
                return checked((int)Native.Width(Id));
        }
    }

    public int Height
    {
        get
        {
            lock (NativeRuntime.Gate)
                return checked((int)Native.Height(Id));
        }
    }

    public void Clear(Color background)
    {
        lock (NativeRuntime.Gate)
            Native.Clear(Id, &background);
    }

    public void Resize(int width, int height)
    {
        Dimensions(width, height);

        lock (NativeRuntime.Gate)
        {
            _ = Id;
            if (borrowed) throw new InvalidOperationException("Resize borrowed buffers through their renderer.");
            Native.ResizeBuffer(Id, (uint)width, (uint)height);
        }
    }

    public void DrawText(string text, int x, int y, Color foreground, Color? background = null, TextAttributes attributes = TextAttributes.None)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfNegative(x); ArgumentOutOfRangeException.ThrowIfNegative(y);
        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        Color bg = background.GetValueOrDefault();

        lock (NativeRuntime.Gate) fixed (byte* p = utf8)
                Native.DrawText(Id, p, (uint)utf8.Length, (uint)x, (uint)y, &foreground, background.HasValue ? &bg : null, (uint)attributes);
    }

    public void FillRect(int x, int y, int width, int height, Color background)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(x); ArgumentOutOfRangeException.ThrowIfNegative(y);
        Dimensions(width, height);

        lock (NativeRuntime.Gate) Native.FillRect(Id, (uint)x, (uint)y, (uint)width, (uint)height, &background);
    }

    public void Compose(OptimizedBuffer source, int x, int y)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (ReferenceEquals(this, source)) throw new ArgumentException("Source and destination must differ.", nameof(source));

        lock (NativeRuntime.Gate) Native.Compose(Id, x, y, source.Id, 0, 0, (uint)source.Width, (uint)source.Height);
    }

    public void PushClip(int x, int y, int width, int height)
    {
        Dimensions(width, height);

        lock (NativeRuntime.Gate) Native.PushClip(Id, x, y, (uint)width, (uint)height);
    }

    public void PopClip()
    {
        lock (NativeRuntime.Gate) Native.PopClip(Id);
    }

    public void PushOpacity(float opacity)
    {
        if (!float.IsFinite(opacity) || opacity < 0 || opacity > 1) throw new ArgumentOutOfRangeException(nameof(opacity));
        lock (NativeRuntime.Gate) Native.PushOpacity(Id, opacity);
    }

    public void PopOpacity()
    {
        lock (NativeRuntime.Gate) Native.PopOpacity(Id);
    }

    public void DrawBox(int x, int y, int width, int height, Color border, Color background, bool fill = true, string? title = null) =>
        DrawBox(x, y, width, height, new BoxDrawingOptions
        {
            Border = BorderSides.All,
            BorderColor = border,
            BackgroundColor = background,
            ShouldFill = fill,
            Title = title
        });

    /// <summary>Draws a box, clipping signed coordinates to the buffer and active clip rectangle.</summary>
    public void DrawBox(int x, int y, int width, int height, BoxDrawingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Dimensions(width, height);
        options.Validate();
        // Native computes exclusive ends using signed 32-bit arithmetic.
        _ = checked(x + width);
        _ = checked(y + height);
        ReadOnlySpan<uint> chars = options.BorderStyle switch
        {
            BorderStyle.Double => ['╔', '╗', '╚', '╝', '═', '║', '╦', '╩', '╠', '╣', '╬'],
            BorderStyle.Rounded => ['╭', '╮', '╰', '╯', '─', '│', '┬', '┴', '├', '┤', '┼'],
            BorderStyle.Heavy => ['┏', '┓', '┗', '┛', '━', '┃', '┳', '┻', '┣', '┫', '╋'],
            _ => ['┌', '┐', '└', '┘', '─', '│', '┬', '┴', '├', '┤', '┼']
        };
        uint flags = (uint)options.Border | (options.ShouldFill ? 16u : 0u)
            | ((uint)options.TitleAlignment << 5) | ((uint)options.BottomTitleAlignment << 7);
        byte[] top = Encoding.UTF8.GetBytes(options.Title ?? "");
        byte[] bottom = Encoding.UTF8.GetBytes(options.BottomTitle ?? "");
        Color border = options.BorderColor;
        Color background = options.BackgroundColor;
        Color titleColor = options.TitleColor ?? border;
        lock (NativeRuntime.Gate)
            fixed (uint* c = chars)
            fixed (byte* t = top)
            fixed (byte* b = bottom)
                Native.DrawBox(Id, x, y, (uint)width, (uint)height, c, flags, &border, &background,
                    &titleColor, t, (uint)top.Length, b, (uint)bottom.Length);
    }

    /// <summary>Copies exact cell data. Packed graphemes are resolved by native exports, never interpreted as code points.</summary>
    public CellFrame Capture()
    {
        lock (NativeRuntime.Gate)
        {
            uint id = Id;
            int width = Width, height = Height;
            Cell[] cells = new Cell[checked(width * height)];
            uint* chars = Native.Chars(id);
            Color* fg = Native.Foreground(id);
            Color* bg = Native.Background(id);
            uint* attrs = Native.Attributes(id);
            OptimizedBuffer? scratch = null;

            try
            {
                for (int i = 0; i < cells.Length; i++)
                {
                    uint code = chars[i];
                    uint tag = code & CELL_TAG_MASK;
                    bool continuation = tag == CONTINUATION_TAG;
                    string text;
                    if (continuation) text = "";
                    else if (tag == PACKED_GRAPHEME_TAG)
                    {
                        // The ABI resolves a whole buffer, not a pool ID. Isolate the complete
                        // cluster through native composition, then resolve it. No managed UAX
                        // segmentation assumptions and no private pool layouts are involved.
                        int extent = (int)((code >> 28) & 3) + 1;
                        if (scratch is null) scratch = new(extent, 1);
                        else if (scratch.Width != extent) scratch.Resize(extent, 1);
                        scratch.Clear(Color.Transparent);
                        Native.Compose(scratch.Id, 0, 0, id, (uint)(i % width), (uint)(i / width), (uint)extent, 1);
                        text = scratch.GetText();
                    }
                    else if (tag == IMAGE_TAG)
                        throw new NotSupportedException("Image-cell snapshots are not yet supported.");
                    else text = code == 0 || !Rune.IsValid((int)code) ? " " : new Rune((int)code).ToString();
                    cells[i] = new(text, fg[i], bg[i], (TextAttributes)attrs[i], continuation);
                }
            }
            finally
            {
                scratch?.Dispose();
            }

            return new CellFrame(width, height, cells);
        }
    }

    /// <summary>Native resolved UTF-8 text; continuation cells emit no text. Preserves spaces.</summary>
    public string GetText(bool lineBreaks = false)
    {
        lock (NativeRuntime.Gate)
        {
            uint id = Id;
            byte[] bytes = new byte[checked((int)Native.ResolvedSize(id) + Height)];
            fixed (byte* p = bytes)
            {
                uint count = Native.Resolve(id, p, (uint)bytes.Length, (byte)(lineBreaks ? 1 : 0));
                return Encoding.UTF8.GetString(bytes, 0, checked((int)count));
            }
        }
    }
}
