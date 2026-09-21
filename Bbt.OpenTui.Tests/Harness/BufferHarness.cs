using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Tests.Harness;

public sealed class BufferHarness(int width, int height) : IDisposable
{
    public OptimizedBuffer Buffer { get; } = new(width, height);

    public FrameSnapshot Draw(Action<OptimizedBuffer> draw)
    {
        draw(Buffer);
        return new(Buffer.Capture());
    }

    public void Dispose() => Buffer.Dispose();
}
