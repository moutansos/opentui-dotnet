using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Tests.Harness;

public sealed class RendererHarness(int width, int height) : IDisposable
{
    public Renderer Renderer { get; } = new(width, height);

    /// <summary>Clears next to black, draws, commits synchronously, copies current. No clock or scheduler.</summary>
    public FrameSnapshot RenderOnce(Action<OptimizedBuffer> draw, bool force = false)
    {
        using OptimizedBuffer next = Renderer.NextBuffer;
        next.Clear(Color.Black);
        draw(next);
        Renderer.RenderOnce(force);

        return CaptureFrame();
    }

    public FrameSnapshot CaptureFrame() => new(Renderer.CaptureFrame());
    public void Resize(int width, int height) => Renderer.Resize(width, height);
    public void Dispose() => Renderer.Dispose();
}
