using System.Text;
using Bbt.OpenTui.Interop;

namespace Bbt.OpenTui.Rendering;

/// <summary>Native offscreen cell buffer. Coordinates and dimensions are terminal cells, zero-based.</summary>
public sealed unsafe class OptimizedBuffer : NativeResource
{
    // Native cell encoding: the highest two bits identify the cell kind.
    private const uint CellTagMask = 0xc0000000;
    private const uint ContinuationTag = 0xc0000000;
    private const uint PackedGraphemeTag = 0x80000000;
    private const uint ImageTag = 0x40000000;

    private readonly bool borrowed;

    public OptimizedBuffer(int width, int height, bool respectAlpha = false, WidthMethod widthMethod = WidthMethod.Unicode)
        : base(Create(width, height, respectAlpha, widthMethod), Native.DestroyBuffer) { }

    internal OptimizedBuffer(uint id, NativeResource owner) : base(id, null, owner) { borrowed = true; }

    private static uint Create(int width, int height, bool alpha, WidthMethod method)
    {
        Dimensions(width, height);
        if (!Enum.IsDefined(method)) throw new ArgumentOutOfRangeException(nameof(method));
        lock (NativeRuntime.Gate) { NativeRuntime.EnsureLoaded(); return Native.CreateBuffer((uint)width, (uint)height, (byte)(alpha ? 1 : 0), (byte)method, null, 0); }
    }

    internal static void Dimensions(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        _ = checked(width * height);
    }

    public int Width { get { lock (NativeRuntime.Gate) return checked((int)Native.Width(Id)); } }
    public int Height { get { lock (NativeRuntime.Gate) return checked((int)Native.Height(Id)); } }

    public void Clear(Color background) { lock (NativeRuntime.Gate) Native.Clear(Id, &background); }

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
        var utf8 = Encoding.UTF8.GetBytes(text);
        var bg = background.GetValueOrDefault();
        lock (NativeRuntime.Gate) fixed (byte* p = utf8) Native.DrawText(Id, p, (uint)utf8.Length, (uint)x, (uint)y, &foreground, background.HasValue ? &bg : null, (uint)attributes);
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

    public void PopClip() { lock (NativeRuntime.Gate) Native.PopClip(Id); }

    public void PushOpacity(float opacity)
    {
        if (!float.IsFinite(opacity) || opacity < 0 || opacity > 1) throw new ArgumentOutOfRangeException(nameof(opacity));
        lock (NativeRuntime.Gate) Native.PushOpacity(Id, opacity);
    }

    public void PopOpacity() { lock (NativeRuntime.Gate) Native.PopOpacity(Id); }

    public void DrawBox(int x, int y, int width, int height, Color border, Color background, bool fill = true, string? title = null)
    {
        Dimensions(width, height);
        uint* chars = stackalloc uint[] { '┌', '┐', '└', '┘', '─', '│', '┬', '┴', '├', '┤', '┼' };
        var bytes = Encoding.UTF8.GetBytes(title ?? "");
        lock (NativeRuntime.Gate) fixed (byte* p = bytes) Native.DrawBox(Id, x, y, (uint)width, (uint)height, chars, fill ? 31u : 15u, &border, &background, &border, p, (uint)bytes.Length, null, 0);
    }

    /// <summary>Copies exact cell data. Packed graphemes are resolved by native exports, never interpreted as code points.</summary>
    public CellFrame Capture()
    {
        lock (NativeRuntime.Gate)
        {
            uint id = Id;
            int width = Width, height = Height;
            var cells = new Cell[checked(width * height)];
            uint* chars = Native.Chars(id); Color* fg = Native.Foreground(id); Color* bg = Native.Background(id); uint* attrs = Native.Attributes(id);
            OptimizedBuffer? scratch = null;

            try
            {
                for (int i = 0; i < cells.Length; i++)
                {
                    uint code = chars[i];
                    uint tag = code & CellTagMask;
                    bool continuation = tag == ContinuationTag;
                    string text;
                    if (continuation) text = "";
                    else if (tag == PackedGraphemeTag)
                    {
                        // The ABI resolves a whole buffer, not a pool ID. Isolate the complete
                        // cluster through native composition, then resolve it. No managed UAX
                        // segmentation assumptions and no private pool layouts are involved.
                        int extent = (int)((code >> 28) & 3) + 1;
                        if (scratch is null) scratch = new OptimizedBuffer(extent, 1);
                        else if (scratch.Width != extent) scratch.Resize(extent, 1);
                        scratch.Clear(Color.Transparent);
                        Native.Compose(scratch.Id, 0, 0, id, (uint)(i % width), (uint)(i / width), (uint)extent, 1);
                        text = scratch.GetText();
                    }
                    else if (tag == ImageTag)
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
            var bytes = new byte[checked((int)Native.ResolvedSize(id) + Height)];
            fixed (byte* p = bytes)
            {
                uint count = Native.Resolve(id, p, (uint)bytes.Length, (byte)(lineBreaks ? 1 : 0));
                return Encoding.UTF8.GetString(bytes, 0, checked((int)count));
            }
        }
    }
}
