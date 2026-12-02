using System.Runtime.InteropServices;
using Bbt.OpenTui.Interop;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Rendering;

// One attempt-local stream. Backing ulong elements give the checked ABI an eight-byte aligned base.
// Keep actual resource facades (not just handles) alive through acknowledgement/cancellation.
internal sealed unsafe class SceneRecording : IDisposable
{
    private ulong[] words = [];
    private int length;
    private HashSet<NativeResource>? resources;
    private uint slot, phase;
    private bool pendingSlot;
    private int phaseStart;
    private uint phaseTarget;
    private List<(uint Target, int Start, int End)>? dependentPhases;
    internal ReadOnlySpan<byte> Bytes => MemoryMarshal.AsBytes(words.AsSpan())[..length];

    internal void StartPhase(uint slot, uint phase)
    {
        this.slot = slot;
        this.phase = phase;
        pendingSlot = true;
    }

    internal void RequireLiveTarget(uint target)
    {
        if (!pendingSlot || phaseTarget != 0 || target == 0)
            throw new InvalidOperationException("A paint phase must declare its target dependency before drawing.");
        phaseTarget = target;
        phaseStart = length;
    }

    internal void CompletePhase()
    {
        if (phaseTarget == 0) return;
        if (length > phaseStart) (dependentPhases ??= []).Add((phaseTarget, phaseStart, length));
        phaseTarget = 0;
    }

    internal void OmitRetiringPhases(Predicate<uint> isRetiring)
    {
        if (dependentPhases is null) return;
        // Whole phases include their SLOT prefix and any stack operations. Compact the
        // retained ranges in place after callbacks finish, with no changes to slot indices.
        Span<byte> bytes = MemoryMarshal.AsBytes(words.AsSpan())[..length];
        int consumed = 0, written = 0;
        foreach (var (target, start, end) in dependentPhases)
        {
            if (!isRetiring(target)) continue;
            bytes[consumed..start].CopyTo(bytes[written..]);
            written += start - consumed;
            consumed = end;
        }
        if (consumed == 0) return;
        bytes[consumed..].CopyTo(bytes[written..]);
        length = written + length - consumed;
    }

    internal void Draw<T>(T draw, ReadOnlySpan<byte> top = default, ReadOnlySpan<byte> bottom = default,
        ot_handle source = default, NativeResource? retained = null) where T : unmanaged
    {
        if (top.Length > OT_BUFFER_TEXT_BYTES_MAX || bottom.Length > OT_BUFFER_TEXT_BYTES_MAX)
            throw new ArgumentException("Recorded text payload exceeds the native byte limit.");
        ot_scene_record_draw record = new() { source = source, text_length = (uint)top.Length, bottom_length = (uint)bottom.Length };
        int size = checked(sizeof(ot_scene_record_draw) + sizeof(T) + top.Length + bottom.Length);
        // Do not publish a command if adding its lifetime root fails.
        if (retained is not null) RetainForCommand(retained, size);
        var bytes = ReserveCommand(size);
        record.header = Header(bytes, OT_SCENE_RECORD_DRAW);
        MemoryMarshal.Write(bytes, in record);
        var payload = bytes[sizeof(ot_scene_record_draw)..];
        MemoryMarshal.Write(payload, in draw);
        top.CopyTo(payload[sizeof(T)..]);
        bottom.CopyTo(payload[(sizeof(T) + top.Length)..]);
    }

    internal void Stack(uint operation, int x = 0, int y = 0, int width = 0, int height = 0, float opacity = 1)
    {
        ot_scene_record_stack record = new() { operation = operation, x = x, y = y, width = (uint)width, height = (uint)height, opacity = opacity };
        var bytes = ReserveCommand(sizeof(ot_scene_record_stack));
        record.header = Header(bytes, OT_SCENE_RECORD_STACK);
        MemoryMarshal.Write(bytes, in record);
    }

    internal void Grid(ot_buffer_grid_options options, ReadOnlySpan<int> columns, ReadOnlySpan<int> rows)
    {
        ot_scene_record_grid record = new() { options = options, column_count = (uint)columns.Length, row_count = (uint)rows.Length };
        Append(OT_SCENE_RECORD_GRID, record, columns, rows);
    }

    internal void Packed(ReadOnlySpan<byte> data, int x, int y, int width, int height)
    {
        ot_scene_record_packed record = new()
        { x = x, y = y, width = (uint)width, height = (uint)height, byte_count = (uint)data.Length };
        Append(OT_SCENE_RECORD_PACKED, record, data);
    }

    internal void Supersample(ReadOnlySpan<byte> pixels, int x, int y, SupersampleFormat format, int bytesPerRow)
    {
        ot_scene_record_supersample record = new()
        { x = x, y = y, format = (uint)format, stride = (uint)bytesPerRow, byte_count = (uint)pixels.Length };
        Append(OT_SCENE_RECORD_SUPERSAMPLE, record, pixels);
    }

    internal void Grayscale(ReadOnlySpan<float> intensities, int x, int y, int width, int height,
        Color? foreground, Color? background, bool supersampled)
    {
        ot_scene_record_grayscale record = new()
        {
            x = x, y = y, width = (uint)width, height = (uint)height, sample_count = (uint)intensities.Length,
            flags = (foreground.HasValue ? OT_SCENE_RECORD_GRAYSCALE_FOREGROUND : 0)
                | (background.HasValue ? OT_SCENE_RECORD_GRAYSCALE_BACKGROUND : 0)
                | (supersampled ? OT_SCENE_RECORD_GRAYSCALE_SUPERSAMPLED : 0),
        };
        OptimizedBuffer.Pack(record.foreground, foreground.GetValueOrDefault());
        OptimizedBuffer.Pack(record.background, background.GetValueOrDefault());
        Append(OT_SCENE_RECORD_GRAYSCALE, record, intensities);
    }

    internal void Unicode(EncodedUnicode text, ot_handle source, int glyphIndex, int x, int y,
        Color foreground, Color background, TextAttributes attributes)
    {
        ot_scene_record_unicode record = new() { unicode = source, index = (uint)glyphIndex, x = x, y = y, attributes = (uint)attributes };
        OptimizedBuffer.Pack(record.foreground, foreground);
        OptimizedBuffer.Pack(record.background, background);
        RetainForCommand(text, sizeof(ot_scene_record_unicode));
        Append(OT_SCENE_RECORD_UNICODE, record, ReadOnlySpan<byte>.Empty);
    }

    internal void Matrix(ReadOnlySpan<float> matrix, ReadOnlySpan<float> mask, bool hasMask, float strength, ColorMatrixChannel channel,
        uint cellsMax = uint.MaxValue)
    {
        BufferDrawing.ValidateMatrix(matrix, mask, strength, channel, cellsMax);
        ot_scene_record_color_matrix record = new()
        { strength = strength, channel = (uint)channel, has_mask = hasMask ? 1u : 0u, mask_count = (uint)mask.Length };
        matrix.CopyTo(new Span<float>(record.matrix, 16));
        Append(OT_SCENE_RECORD_COLOR_MATRIX, record, mask);
    }

    private void Append<TRecord, TElement>(uint operation, TRecord record, ReadOnlySpan<TElement> payload,
        ReadOnlySpan<TElement> second = default) where TRecord : unmanaged where TElement : unmanaged
    {
        var bytes = ReserveCommand(sizeof(TRecord) + ((long)payload.Length + second.Length) * sizeof(TElement));
        MemoryMarshal.Write(bytes, in record);
        // All checked records begin with an ot_scene_record_header.
        var header = Header(bytes, operation);
        MemoryMarshal.Write(bytes, in header);
        var first = MemoryMarshal.AsBytes(payload);
        first.CopyTo(bytes[sizeof(TRecord)..]);
        MemoryMarshal.AsBytes(second).CopyTo(bytes[(sizeof(TRecord) + first.Length)..]);
    }

    private void RetainForCommand(NativeResource resource, int size)
    {
        _ = CheckedEnd(length, (long)size + (pendingSlot ? sizeof(ot_scene_record_slot) : 0));
        (resources ??= new(ReferenceEqualityComparer.Instance)).Add(resource);
    }

    private static ot_scene_record_header Header(Span<byte> bytes, uint operation) => new() { size = (uint)bytes.Length, operation = operation };

    private Span<byte> ReserveCommand(long bytes)
    {
        int prefix = pendingSlot ? sizeof(ot_scene_record_slot) : 0;
        int end = CheckedEnd(length, checked(bytes + prefix));
        int needed = end / sizeof(ulong);
        if (needed > words.Length)
            Array.Resize(ref words, Math.Max(needed, Math.Min((int)OT_SCENE_RECORD_BYTES_MAX / sizeof(ulong), Math.Max(32, words.Length * 2))));
        var result = MemoryMarshal.AsBytes(words.AsSpan())[length..end];
        // Only append into zero-initialized, never reused storage. Padding stays zero.
        length = end;
        if (!pendingSlot) return result;
        pendingSlot = false;
        ot_scene_record_slot record = new() { slot = slot, phase = phase, header = Header(result[..prefix], OT_SCENE_RECORD_SLOT) };
        MemoryMarshal.Write(result, in record);
        return result[prefix..];
    }

    internal static int CheckedEnd(int length, long bytes)
    {
        if ((uint)length > OT_SCENE_RECORD_BYTES_MAX || bytes < 0 || bytes > OT_SCENE_RECORD_BYTES_MAX - length)
            throw new InvalidOperationException("Paint recording exceeds the native 64 MiB limit.");
        long end = length + ((bytes + 7) & ~7L);
        if (end > OT_SCENE_RECORD_BYTES_MAX) throw new InvalidOperationException("Paint recording exceeds the native 64 MiB limit.");
        return (int)end;
    }

    public void Dispose()
    {
        GC.KeepAlive(resources); // Native playback or explicit cancellation has returned.
        resources = null;
        dependentPhases = null;
        phaseTarget = 0;
        words = [];
        length = 0;
        pendingSlot = false;
    }
}
