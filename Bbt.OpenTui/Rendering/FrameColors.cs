using System.Text;
using Bbt.OpenTui.Interop;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Rendering;

/// <summary>Scoped read/write access to the colors of a DONE draft. Colors are returned by value;
/// writes update RGBA samples while preserving the destination's terminal color intent.</summary>
public readonly unsafe ref struct FrameColors
{
    private const uint CharacterTagMask = 0xc0000000;
    private const uint ImageTag = 0x40000000;
    private const uint GraphemeTag = 0x80000000;
    private const uint ContinuationTag = 0xc0000000;
    private readonly NativeOwnerState owner;
    private readonly ot_handle target, lease;
    private readonly ot_scene_frame_request frame;
    private readonly ReadOnlySpan<uint> characters, attributes;
    internal readonly Span<Color> Foreground, Background;
    public int Width { get; }
    public int Height { get; }
    internal int Count => Foreground.Length;

    internal FrameColors(NativeOwnerState owner, ot_handle target, ot_scene_frame_request frame, ot_buffer_lease_snapshot snapshot)
    {
        this.owner = owner;
        this.target = target;
        this.frame = frame;
        lease = snapshot.lease;
        Width = checked((int)snapshot.width);
        Height = checked((int)snapshot.height);
        int count = checked(Width * Height);
        characters = new((void*)snapshot.char_ptr, count);
        attributes = new((void*)snapshot.attributes_ptr, count);
        Foreground = new((void*)snapshot.fg_ptr, count);
        Background = new((void*)snapshot.bg_ptr, count);
    }

    public Color GetForeground(int x, int y) => Foreground[Validate(x, y)];
    public Color GetBackground(int x, int y) => Background[Validate(x, y)];
    public bool IsContinuation(int x, int y) => IsContinuation(Validate(x, y));

    public void SetForeground(int x, int y, Color color) => Set(Foreground, Validate(x, y), color);
    public void SetBackground(int x, int y, Color color) => Set(Background, Validate(x, y), color);

    private void Set(Span<Color> plane, int index, Color color)
    {
        if (IsImage(index)) throw new NotSupportedException("Cannot rewrite the colors of an image cell.");
        plane[index] = WithSamples(plane[index], color);
    }

    private int Validate(int x, int y)
    {
        if (owner is null) throw new InvalidOperationException("Colors require an active frame lease.");
        owner.VerifyOperation(NativeOperation.Mutation);
        if ((uint)x >= (uint)Width) throw new ArgumentOutOfRangeException(nameof(x));
        if ((uint)y >= (uint)Height) throw new ArgumentOutOfRangeException(nameof(y));
        // User code may have closed/cancelled/resized the draft since the last access.
        ot_handle handle = lease;
        owner.Check(Native.ot_buffer_lease_validate(owner.Pointer, &handle), "ot_buffer_lease_validate", handle);
        return y * Width + x;
    }

    internal bool IsImage(int index) => (characters[index] & CharacterTagMask) == ImageTag;
    internal bool IsGrapheme(int index) => characters[index] >= GraphemeTag;
    internal bool IsContinuation(int index) => (characters[index] & CharacterTagMask) == ContinuationTag;
    internal bool IsUnlinkedScalar(int index) => (characters[index] & CharacterTagMask) == 0 && attributes[index] <= byte.MaxValue;
    internal bool IsPlainAscii(int index) => characters[index] is >= ' ' and <= '~' && IsUnlinkedScalar(index);
    internal Rune PlainCharacter(int index) => new((int)characters[index]);
    internal TextAttributes Attributes(int index) => (TextAttributes)attributes[index];

    internal void SetCell(int x, int y, Rune character, Color foreground, Color background, TextAttributes style)
    {
        ot_scene_frame_request ticket = frame;
        BufferDrawing.CellCore(owner, target, BufferDrawing.CellRecord(OT_BUFFER_DRAW_CELL,
            x, y, character, foreground, background, style), &ticket);
    }

    internal void ApplyMatrix(ReadOnlySpan<float> matrix, ReadOnlySpan<float> mask, bool hasMask, float strength, ColorMatrixChannel channel)
    {
        // The checked native matrix changes selected entries to explicit RGB. Save only cells
        // with metadata and restore their original upper bits over the transformed samples.
        var fg = channel != ColorMatrixChannel.Background ? SaveIntent(Foreground) : null;
        var bg = channel != ColorMatrixChannel.Foreground ? SaveIntent(Background) : null;
        ot_scene_frame_request ticket = frame;
        BufferDrawing.MatrixCore(owner, target, &ticket, matrix, mask, hasMask, strength, channel);
        RestoreIntent(Foreground, fg);
        RestoreIntent(Background, bg);
    }

    private static List<(int Index, Color Original)>? SaveIntent(ReadOnlySpan<Color> plane)
    {
        List<(int Index, Color Original)>? tagged = null;
        for (int i = 0; i < plane.Length; i++)
        {
            Color color = plane[i];
            if (color.Intent != ColorIntent.Rgb) (tagged ??= []).Add((i, color));
        }
        return tagged;
    }

    private static void RestoreIntent(Span<Color> plane, List<(int Index, Color Original)>? tagged)
    {
        if (tagged is null) return;
        foreach (var cell in tagged) plane[cell.Index] = WithSamples(cell.Original, plane[cell.Index]);
    }

    internal static Color WithSamples(Color original, Color samples) => new(
        (ushort)((original.PackedRed & ~OT_COLOR_CHANNEL_MASK) | samples.Red),
        (ushort)((original.PackedGreen & ~OT_COLOR_CHANNEL_MASK) | samples.Green),
        (ushort)((original.PackedBlue & ~OT_COLOR_CHANNEL_MASK) | samples.Blue),
        (ushort)((original.PackedAlpha & ~OT_COLOR_CHANNEL_MASK) | samples.Alpha));
}
