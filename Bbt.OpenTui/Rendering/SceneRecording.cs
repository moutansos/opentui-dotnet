using System.Runtime.InteropServices;
using Bbt.OpenTui.Interop;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Rendering;

/// <summary>Which cell colors a matrix transforms.</summary>
public enum ColorMatrixChannel : uint { Foreground = 1, Background = 2, Both = 3 }

// One attempt-local stream. Backing ulong elements give the checked ABI an eight-byte aligned base.
// Keep actual resource facades (not just handles) alive through acknowledgement/cancellation.
internal sealed unsafe class SceneRecording : IDisposable
{
    private ulong[] words = [];
    private int length;
    private HashSet<NativeResource>? resources;
    private uint slot, phase;
    private bool pendingSlot;
    internal ReadOnlySpan<byte> Bytes => MemoryMarshal.AsBytes(words.AsSpan())[..length];

    internal void StartPhase(uint slot, uint phase)
    {
        this.slot = slot;
        this.phase = phase;
        pendingSlot = true;
    }

    internal void Draw<T>(T draw, ReadOnlySpan<byte> top = default, ReadOnlySpan<byte> bottom = default,
        ot_handle source = default, NativeResource? retained = null) where T : unmanaged
    {
        if (top.Length > OT_BUFFER_TEXT_BYTES_MAX || bottom.Length > OT_BUFFER_TEXT_BYTES_MAX)
            throw new ArgumentException("Recorded text payload exceeds the native byte limit.");
        ot_scene_record_draw record = new() { source = source, text_length = (uint)top.Length, bottom_length = (uint)bottom.Length };
        int size = checked(sizeof(ot_scene_record_draw) + sizeof(T) + top.Length + bottom.Length);
        // Do not publish a command if adding its lifetime root fails.
        if (retained is not null)
        {
            _ = CheckedEnd(length, size + (pendingSlot ? sizeof(ot_scene_record_slot) : 0));
            (resources ??= new(ReferenceEqualityComparer.Instance)).Add(retained);
        }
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

    internal void Matrix(ReadOnlySpan<float> matrix, ReadOnlySpan<float> mask, bool hasMask, float strength, ColorMatrixChannel channel)
    {
        if (matrix.Length != 16) throw new ArgumentException("A color matrix requires 16 values.", nameof(matrix));
        foreach (float value in matrix)
            if (!float.IsFinite(value)) throw new ArgumentException("Matrix values must be finite.", nameof(matrix));
        if (!float.IsFinite(strength)) throw new ArgumentOutOfRangeException(nameof(strength));
        if (channel is < ColorMatrixChannel.Foreground or > ColorMatrixChannel.Both) throw new ArgumentOutOfRangeException(nameof(channel));
        var bytes = ReserveCommand(sizeof(ot_scene_record_color_matrix) + (long)mask.Length * sizeof(float));
        ot_scene_record_color_matrix record = new()
        { header = Header(bytes, OT_SCENE_RECORD_COLOR_MATRIX), strength = strength, channel = (uint)channel,
          has_mask = hasMask ? 1u : 0u, mask_count = (uint)mask.Length };
        matrix.CopyTo(new Span<float>(record.matrix, 16));
        MemoryMarshal.Write(bytes, in record);
        MemoryMarshal.AsBytes(mask).CopyTo(bytes[sizeof(ot_scene_record_color_matrix)..]);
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
        words = [];
        length = 0;
        pendingSlot = false;
    }
}
