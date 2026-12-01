using System.Runtime.InteropServices;
using System.Runtime.ExceptionServices;
using System.Text;
using Bbt.OpenTui.Interop;

namespace Bbt.OpenTui.Rendering;

// Internal deterministic managed-failure seam, NOT native allocator fault injection.
internal enum BufferCaptureFault { None, AfterAcquire, ReleaseThenFail, ResizeThenRead }

internal static unsafe class BufferCapture
{
    internal static CellFrame Copy(NativeOwnerState state, ot_handle buffer, WidthMethod method,
        bool rejectImages, BufferCaptureFault fault = BufferCaptureFault.None,
        ot_scene_frame_request? frame = null, uint which = NativeConstants.OT_SESSION_BUFFER_NEXT)
    {
        state.VerifyOperation(NativeOperation.Mutation); // Acquiring a lease is NOT a measurement-safe read.
        ot_buffer_lease_snapshot snapshot = ot_buffer_lease_snapshot.Init();
        if (frame is { } request)
            state.Check(Native.ot_scene_frame_acquire_buffer_lease(state.Pointer, &buffer, &request, which, &snapshot),
                "ot_scene_frame_acquire_buffer_lease", buffer);
        else
            state.Check(Native.ot_buffer_acquire_lease(state.Pointer, &buffer, &snapshot), "ot_buffer_acquire_lease", buffer);
        // From here, ALL exits (even allocation/checked conversion failure or stale storage) release.
        Exception? primary = null;
        CellFrame? result = null;
        try
        {
            if (fault == BufferCaptureFault.ReleaseThenFail)
                state.Check(Native.ot_buffer_lease_release(state.Pointer, &snapshot.lease), "test early lease release", snapshot.lease);
            if (fault is BufferCaptureFault.AfterAcquire or BufferCaptureFault.ReleaseThenFail)
                throw new InvalidOperationException("Injected managed failure after real lease acquisition.");
            if (fault == BufferCaptureFault.ResizeThenRead)
                state.Check(Native.ot_buffer_resize(state.Pointer, &buffer, snapshot.width + 1, snapshot.height), "test retire leased storage", buffer);

            int width = checked((int)snapshot.width), height = checked((int)snapshot.height);
            OptimizedBuffer.Dimensions(width, height);
            int count = checked(width * height);
            uint size = 0;
            state.Check(Native.ot_buffer_lease_get_real_char_size(state.Pointer, &snapshot.lease, 0, &size),
                "ot_buffer_lease_get_real_char_size", snapshot.lease);
            byte[] bytes = new byte[checked((int)size)];
            byte[] lengths = new byte[count];
            uint written = 0;
            fixed (byte* data = bytes) fixed (byte* cellLengths = lengths)
                state.Check(Native.ot_buffer_lease_write_resolved_chars(state.Pointer, &snapshot.lease, data,
                    size, 0, cellLengths, (uint)count, &written), "ot_buffer_lease_write_resolved_chars", snapshot.lease);
            if (written != size) throw new InvalidDataException("Native resolved size/write mismatch.");

            Cell[] cells = new Cell[count];
            uint* chars = (uint*)snapshot.char_ptr;
            Color* foreground = (Color*)snapshot.fg_ptr, background = (Color*)snapshot.bg_ptr;
            uint* attributes = (uint*)snapshot.attributes_ptr;
            int offset = 0;
            for (int i = 0; i < count; i++)
            {
                // Tags only: no private pool ID, extent or grapheme layout is decoded here.
                uint tag = chars[i] & 0xc0000000;
                if (rejectImages && tag == 0x40000000)
                    throw new NotSupportedException("Image-cell snapshots are not yet supported.");
                int length = lengths[i];
                int end = checked(offset + length);
                if (end > bytes.Length) throw new InvalidDataException("Native cell lengths exceed resolved bytes.");
                cells[i] = new(Encoding.UTF8.GetString(bytes, offset, length), foreground[i], background[i],
                    (TextAttributes)attributes[i], tag == 0xc0000000);
                offset = end;
            }
            if (offset != bytes.Length) throw new InvalidDataException("Native cell lengths do not sum to resolved bytes.");
            // Record the native asset RID (same normalization as the strict loader), not e.g. arch-x64.
            string rid = OperatingSystem.IsLinux()
                ? "linux" + (RuntimeInformation.RuntimeIdentifier.Contains("musl", StringComparison.Ordinal) ? "-musl" : "")
                    + "-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()
                : RuntimeInformation.RuntimeIdentifier;
            result = new(width, height, cells, NativeDiagnostics.Version, rid, method);
        }
        catch (Exception error) { primary = error; }
        finally
        {
            Release(state, snapshot.lease, primary);
        }
        if (primary is not null) ExceptionDispatchInfo.Capture(primary).Throw();
        return result!;
    }

    // Keep the catch in its own method, not lexically inside a finally. The pinned SDK's
    // ILLink removed that nested handler in trimmed JIT (verified by inspecting emitted EH
    // tables), losing the primary error. This shape is exercised in all three verifier modes.
    internal static void Release(NativeOwnerState state, ot_handle lease, Exception? primary)
    {
        try { state.Check(Native.ot_buffer_lease_release(state.Pointer, &lease), "ot_buffer_lease_release", lease); }
        catch (Exception cleanup)
        {
            if (primary is not null) throw new AggregateException(primary, cleanup);
            throw;
        }
    }
}
