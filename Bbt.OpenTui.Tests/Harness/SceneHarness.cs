using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Tests.Harness;

internal static class SceneHarness
{
    internal static CellFrame Present(RenderContext scene, int width, int height)
    {
        if (scene.ResourceContext.CheckAccess()) throw new InvalidOperationException("Cannot wait for presentation on its owner.");
        scene.Session.ResizeRenderer(width, height);
        FrameSubmission submission = scene.Render(Color.Black);
        return submission.Presentation.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult()
            ?? throw new InvalidOperationException($"Scene frame was not accepted: {submission.Status}");
    }

    internal static OptimizedBuffer CopyDraft(RenderContext scene, int width, int height, Color background)
    {
        scene.Session.ResizeRenderer(width, height);
        OptimizedBuffer result = new(scene.ResourceContext, width, height, respectAlpha: true);
        try
        {
            using FrameDraft draft = scene.Session.BeginFrame(background);
            draft.CopyTo(result);
            return result;
        }
        catch { result.Dispose(); throw; }
    }
}
