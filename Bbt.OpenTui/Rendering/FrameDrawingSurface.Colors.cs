using System.Runtime.ExceptionServices;
using Bbt.OpenTui.Interop;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Rendering;

/// <summary>A synchronous color operation on one retained DONE draft.</summary>
public delegate void FrameColorOperation(FrameColors cells);

public sealed partial class FrameDrawingSurface
{
    /// <summary>Copies the candidate cells, including resolved text. The copy does not imply presentation.</summary>
    public CellFrame Capture() => Use((_, _, _) => draft.Capture());

    /// <summary>Reads or rewrites the candidate colors under a frame-qualified lease. Raw color changes
    /// ignore drawing clips and opacity. Use the draft's drawing operations for blended overlays.</summary>
    public unsafe void WithColors(FrameColorOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        Use((owner, target, frame) =>
        {
            ot_buffer_lease_snapshot snapshot = ot_buffer_lease_snapshot.Init();
            owner.Check(Native.ot_scene_frame_acquire_buffer_lease(owner.Pointer, &target, &frame,
                OT_SESSION_BUFFER_NEXT, &snapshot), "ot_scene_frame_acquire_buffer_lease", target);
            Exception? primary = null;
            try { operation(new(owner, target, frame, snapshot)); }
            catch (Exception error) { primary = error; }
            finally { BufferCapture.Release(owner, snapshot.lease, primary); }
            if (primary is not null) ExceptionDispatchInfo.Capture(primary).Throw();
            return 0;
        });
    }

    /// <summary>Applies a row-major RGBA matrix over the draft, preserving terminal color intent.</summary>
    public void ApplyColorMatrix(ReadOnlySpan<float> matrix, float strength = 1, ColorMatrixChannel channel = ColorMatrixChannel.Both) =>
        ApplyMatrix(matrix, default, false, strength, channel);

    /// <summary>Applies a matrix to (x, y, weight) triples, preserving terminal color intent. An empty mask selects no cells.</summary>
    public void ApplyColorMatrix(ReadOnlySpan<float> matrix, ReadOnlySpan<float> mask, float strength = 1,
        ColorMatrixChannel channel = ColorMatrixChannel.Both) => ApplyMatrix(matrix, mask, true, strength, channel);

    private void ApplyMatrix(ReadOnlySpan<float> matrix, ReadOnlySpan<float> mask, bool hasMask, float strength, ColorMatrixChannel channel)
    {
        BufferDrawing.ValidateMatrix(matrix, mask, strength, channel, draft.ResourceContext.Native.State.RenderCellsMax);
        float[] coefficients = matrix.ToArray(), selection = mask.ToArray();
        WithColors(cells => cells.ApplyMatrix(coefficients, selection, hasMask, strength, channel));
    }
}
