using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Tests.Harness;

public sealed class RendererHarness(int width, int height) : IDisposable
{
    public Renderer Renderer { get; } = new(width, height);

    /// <summary>Real native DONE draft + checked drawing/commit + memory delivery fence.
    /// Not callable on the owner: presentation completion is distinct from dispatch completion.</summary>
    public FrameSnapshot RenderOnce(Action<FrameDrawingSurface> draw, bool force = false)
    {
        if (Renderer.ResourceContext.CheckAccess()) throw new InvalidOperationException("Cannot wait for presentation on its owner.");
        FrameSubmission frame = Renderer.RenderOnce(draw, force);
        return new(frame.Presentation.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult()
            ?? throw new InvalidOperationException($"Frame was not accepted: {frame.Status}"));
    }

    public FrameSnapshot CaptureFrame() => new(Renderer.CaptureFrame());
    public void Resize(int width, int height) => Renderer.Resize(width, height);
    public void Dispose() => Renderer.Dispose();
}
