using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui;

/// <summary>A completed scheduled frame attempt. Skipped attempts retain dirty state for a paced retry.</summary>
public sealed class FrameRenderedEventArgs(long frameId, TimeSpan elapsed, FrameStatus status) : EventArgs
{
    public long FrameId { get; } = frameId;
    public TimeSpan Elapsed { get; } = elapsed;
    public FrameStatus Status { get; } = status;
}
