using System.Buffers;
using System.Text;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Renderables;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Rendering;

public enum EmbeddedTerminalCursorStyle { Bar, Block, Underline, HollowBlock }

/// <summary>The emulator cursor from the most recent compose, in zero-based grid cells.</summary>
public readonly record struct EmbeddedTerminalCursor(CellPoint Position, bool Visible, bool Blinking, bool WideTail,
    EmbeddedTerminalCursorStyle Style, Color? Color);

/// <summary>Rows above the live viewport (zero at live output), total rows, and visible rows.</summary>
public readonly record struct EmbeddedTerminalScroll(uint Offset, uint Total, uint Visible);

/// <summary>A Context-owned VT emulator and input encoder. Applications own any child and PTY.</summary>
public sealed unsafe partial class NativeEmbeddedTerminal : NativeResource
{
    private const int MaxIoBytes = 1024 * 1024;
    private (int Columns, int Rows) size;
    private bool transparentBackground;

    /// <param name="owner">The Context used by all targets composed into.</param>
    /// <param name="columns">Initial grid width in cells.</param>
    /// <param name="rows">Initial grid height in cells.</param>
    /// <param name="maxScrollback">Native scrollback budget in bytes; zero disables history.</param>
    public NativeEmbeddedTerminal(ResourceContext owner, int columns = 80, int rows = 24, uint maxScrollback = 10_000)
        : base(owner, Create(owner, columns, rows, maxScrollback)) => size = (columns, rows);

    private static NativeRegistration Create(ResourceContext owner, int columns, int rows, uint scrollback)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ValidateSize(columns, rows);
        return owner.Native.CreateResource(NativeResourceKind.EmbeddedTerminal, (context, output) =>
        {
            var options = ot_embedded_terminal_options.Init();
            options.cols = (uint)columns;
            options.rows = (uint)rows;
            options.max_scrollback = scrollback;
            return Native.ot_embedded_terminal_create(context, &options, output);
        }, registration => registration);
    }

    internal static void ValidateSize(int columns, int rows)
    {
        if (columns is < 1 or > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(columns));
        if (rows is < 1 or > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(rows));
    }

    public (int Columns, int Rows) Size => Use(NativeOperation.Read, (_, _) => size);

    /// <summary>Use the host's default terminal background for default child cells. Explicit colors are retained.</summary>
    public bool TransparentBackground
    {
        get => Use(NativeOperation.Read, (_, _) => transparentBackground);
        set => Use(NativeOperation.Mutation, (owner, handle) =>
        {
            if (transparentBackground != value)
            {
                Command(owner, handle, OT_EMBEDDED_TERMINAL_SET_TRANSPARENT_BACKGROUND, value ? 1 : 0);
                transparentBackground = value;
            }
            return 0;
        });
    }

    /// <summary>Feed bytes from the child; partial UTF-8 and escape sequences persist across calls.</summary>
    public void Write(ReadOnlySpan<byte> bytes) => WriteOwned(bytes.ToArray());
    public void Write(string text) => WriteOwned(Encoding.UTF8.GetBytes(text));

    internal void WriteOwned(byte[] bytes) => Use(NativeOperation.Mutation, (owner, handle) =>
    {
        int offset = 0;
        do
        {
            // Native keeps partial escape sequences and UTF-8 across writes.
            int count = Math.Min(MaxIoBytes, bytes.Length - offset);
            fixed (byte* input = bytes.AsSpan(offset, count))
                owner.Check(Native.ot_embedded_terminal_write(owner.Pointer, &handle, input, (uint)count),
                    "ot_embedded_terminal_write", handle);
            offset += count;
        }
        while (offset < bytes.Length);
        return 0;
    });

    /// <summary>Reflow the emulator's grid, without resizing any application-owned PTY.</summary>
    public void Resize(int columns, int rows) => Use(NativeOperation.Mutation, (owner, handle) =>
    {
        ValidateSize(columns, rows);
        if (size != (columns, rows))
        {
            owner.Check(Native.ot_embedded_terminal_resize(owner.Pointer, &handle, (uint)columns, (uint)rows),
                "ot_embedded_terminal_resize", handle);
            size = (columns, rows);
            Command(owner, handle, OT_EMBEDDED_TERMINAL_INVALIDATE);
        }
        return 0;
    });

    /// <summary>Copy and consume the queued replies. If the 1 MiB queue overflowed, retry once to read its retained prefix.</summary>
    public byte[] DrainResponses() => DrainResponses(acceptTruncated: false);

    internal byte[] DrainResponses(bool acceptTruncated) => Use(NativeOperation.Mutation, (owner, handle) =>
    {
        const string operation = "ot_embedded_terminal_drain_responses";
        byte[] rented = ArrayPool<byte>.Shared.Rent(MaxIoBytes);
        uint count = 0;
        try
        {
            fixed (byte* output = rented)
            {
                int status = Native.ot_embedded_terminal_drain_responses(owner.Pointer, &handle, output, MaxIoBytes, &count);
                if (acceptTruncated && status == OT_OUTPUT_BACKPRESSURE)
                    status = Native.ot_embedded_terminal_drain_responses(owner.Pointer, &handle, output, MaxIoBytes, &count);
                owner.Check(status, operation, handle);
            }
            return rented.AsSpan(0, checked((int)count)).ToArray();
        }
        finally { ArrayPool<byte>.Shared.Return(rented); }
    });

    /// <summary>Draw the full grid into a same-Context native buffer at a signed, clipped origin.</summary>
    public void ComposeTo(OptimizedBuffer target, int x = 0, int y = 0) => ComposeTo(target, x, y, invalidate: true);

    internal void ComposeTo(OptimizedBuffer target, int x, int y, bool invalidate)
    {
        RequireSameContext(target);
        Use(NativeOperation.Mutation, (owner, handle) =>
        {
            ot_handle destination = target.BorrowHandle(owner);
            try
            {
                if (invalidate) Command(owner, handle, OT_EMBEDDED_TERMINAL_INVALIDATE);
                owner.Check(Native.ot_embedded_terminal_compose(owner.Pointer, &handle, &destination, null, x, y),
                    "ot_embedded_terminal_compose", handle);
            }
            finally { GC.KeepAlive(target); }
            return 0;
        });
    }

    public EmbeddedTerminalCursor? Cursor => Use<EmbeddedTerminalCursor?>(NativeOperation.Read, (owner, handle) =>
    {
        var cursor = ot_embedded_terminal_cursor.Init();
        owner.Check(Native.ot_embedded_terminal_cursor_get(owner.Pointer, &handle, &cursor),
            "ot_embedded_terminal_cursor_get", handle);
        return cursor.has_value == 0 ? null : new(new((int)cursor.x, (int)cursor.y), cursor.visible != 0,
            cursor.blinking != 0, cursor.wide_tail != 0, (EmbeddedTerminalCursorStyle)cursor.style,
            cursor.color_has_value != 0 ? Color.Rgb((byte)cursor.color_r, (byte)cursor.color_g, (byte)cursor.color_b) : null);
    });

    public EmbeddedTerminalScroll GetScroll() => Use<EmbeddedTerminalScroll>(NativeOperation.Read, (owner, handle) =>
    {
        var scroll = ot_embedded_terminal_scrollbar.Init();
        owner.Check(Native.ot_embedded_terminal_scrollbar_get(owner.Pointer, &handle, &scroll),
            "ot_embedded_terminal_scrollbar_get", handle);
        return new(scroll.offset, scroll.total, scroll.visible);
    });

    /// <summary>Scroll by signed rows; negative deltas move towards older output.</summary>
    public void Scroll(int delta) => Command(OT_EMBEDDED_TERMINAL_SCROLL, delta);
    public void Invalidate() => Command(OT_EMBEDDED_TERMINAL_INVALIDATE);
    public void ClearSelection() => Command(OT_EMBEDDED_TERMINAL_CLEAR_SELECTION);

    /// <summary>Select two inclusive viewport endpoints, in zero-based cells.</summary>
    public void SetSelection(CellPoint start, CellPoint end) => Use(NativeOperation.Mutation, (owner, handle) =>
    {
        owner.Check(Native.ot_embedded_terminal_set_selection(owner.Pointer, &handle,
            checked((uint)start.X), checked((uint)start.Y), checked((uint)end.X), checked((uint)end.Y)),
            "ot_embedded_terminal_set_selection", handle);
        return 0;
    });

    public string GetSelectedText() => Encoding.UTF8.GetString(ReadBytes("ot_embedded_terminal_get_selected_text",
        static (owner, handle, bytes, capacity, count) => Native.ot_embedded_terminal_get_selected_text(owner, handle, bytes, capacity, count)));

    internal bool HasSelectedText => Use(NativeOperation.Mutation, (owner, handle) =>
    {
        uint count = 0;
        owner.Check(Native.ot_embedded_terminal_get_selected_text(owner.Pointer, &handle, null, 0, &count),
            "ot_embedded_terminal_get_selected_text", handle);
        return count != 0;
    });

    private void Command(uint command, int argument = 0) => Use(NativeOperation.Mutation, (owner, handle) =>
    {
        Command(owner, handle, command, argument);
        return 0;
    });

    private static void Command(NativeOwnerState owner, ot_handle handle, uint command, int argument = 0) =>
        owner.Check(Native.ot_embedded_terminal_command(owner.Pointer, &handle, command, argument),
            "ot_embedded_terminal_command", handle);

    private delegate int CopyBytes(ot_context* owner, ot_handle* handle, byte* output, uint capacity, uint* count);

    private byte[] ReadBytes(string operation, CopyBytes copy) => Use(NativeOperation.Mutation, (owner, handle) =>
    {
        uint count = 0;
        owner.Check(copy(owner.Pointer, &handle, null, 0, &count), operation, handle);
        if (count == 0) return [];
        byte[] result = new byte[checked((int)count)];
        fixed (byte* output = result)
            owner.Check(copy(owner.Pointer, &handle, output, (uint)result.Length, &count), operation, handle);
        if (count != result.Length) throw new InvalidDataException($"{operation} returned a different byte count on the same owner turn.");
        return result;
    });

    private static void CheckInputLength(int length) =>
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, MaxIoBytes, "byteCount");

    internal static byte[] CopyInput(ReadOnlySpan<byte> bytes)
    {
        CheckInputLength(bytes.Length);
        return bytes.ToArray();
    }

    internal static byte[] EncodeInput(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        CheckInputLength(Encoding.UTF8.GetByteCount(text));
        return Encoding.UTF8.GetBytes(text);
    }
}
