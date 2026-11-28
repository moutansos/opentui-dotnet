using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Tests.Harness;

/// <summary>An offscreen Context-owned buffer, with no Session or presentation semantics.</summary>
public sealed class BufferHarness : IDisposable
{
    private readonly bool ownsOwner;
    public ResourceContext Owner { get; }
    public OptimizedBuffer Buffer { get; }

    public BufferHarness(int width, int height, WidthMethod method = WidthMethod.Unicode)
        : this(new ResourceContext(), width, height, method, ownsOwner: true) { }

    public BufferHarness(ResourceContext owner, int width, int height, WidthMethod method = WidthMethod.Unicode)
        : this(owner, width, height, method, ownsOwner: false) { }

    private BufferHarness(ResourceContext owner, int width, int height, WidthMethod method, bool ownsOwner)
    {
        Owner = owner; this.ownsOwner = ownsOwner;
        try { Buffer = new(owner, width, height, widthMethod: method); }
        catch (Exception primary)
        {
            if (ownsOwner)
                try { owner.Dispose(); } catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
            throw;
        }
    }

    public FrameSnapshot Draw(Action<OptimizedBuffer> draw)
    {
        ArgumentNullException.ThrowIfNull(draw);
        FrameSnapshot? frame = null;
        // Callback AND capture are one operation, not separately queued native commands.
        Owner.Invoke(() => { draw(Buffer); frame = CaptureFrame(); });
        return frame!;
    }

    /// <summary>Copies resolved cells from a checked buffer lease, releasing it before returning.</summary>
    public FrameSnapshot CaptureFrame() => new(Buffer.Capture());

    public void Dispose()
    {
        Exception? primary = null;
        try { Buffer.Dispose(); }
        catch (Exception error) { primary = error; throw; }
        finally
        {
            if (ownsOwner) CloseOwner(primary);
        }
    }

    private void CloseOwner(Exception? primary)
    {
        try { Owner.Dispose(); }
        catch (Exception cleanup)
        {
            if (primary is not null) throw new AggregateException(primary, cleanup);
            throw;
        }
    }
}
