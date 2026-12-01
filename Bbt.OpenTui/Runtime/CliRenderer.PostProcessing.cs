using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui;

public sealed partial class CliRenderer
{
    private readonly List<Action<FrameDrawingSurface, TimeSpan>> postProcesses = [];

    /// <summary>Reports a post-process callback failure on the owner after the draft is cancelled.
    /// The last presentation is preserved and a later frame can still run.</summary>
    public event EventHandler<Exception>? PostProcessFailed;

    /// <summary>Registers a synchronous callback after native paint and before commit. The surface is
    /// owner-only and expires when the callback returns. Registration does not request frames.</summary>
    public void AddPostProcess(Action<FrameDrawingSurface, TimeSpan> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        MutateRegistration(() => { postProcesses.Add(callback); return 0; });
    }

    /// <summary>Removes all registrations equal to the supplied callback. Changes to the callback list
    /// take effect on the next frame. Removing a callback can retry scrollback held by a failed draft.</summary>
    public void RemovePostProcess(Action<FrameDrawingSurface, TimeSpan> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        MutateRegistration(() =>
        {
            if (postProcesses.RemoveAll(registered => registered == callback) != 0 && splitOutput.Count != 0)
                scheduler?.RetryFailedPostProcess();
            return 0;
        });
    }

    internal bool HasPostProcesses => postProcesses.Count != 0;

    internal void InvokePostProcesses(FrameDraft draft, TimeSpan elapsed, Func<bool> interrupted)
    {
        foreach (var callback in postProcesses.ToArray())
        {
            if (interrupted()) break;
            FrameDrawingSurface surface = new(draft, Owner);
            try { callback(surface, elapsed); }
            catch (Exception primary) { throw new PostProcessCallbackException(primary); }
            finally { surface.Revoke(); }
        }
    }

    internal void ReportPostProcessFailure(Exception error) => PostProcessFailed?.Invoke(this, error);
}
