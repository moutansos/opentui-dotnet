using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui;

/// <summary>Identifies a scheduled commit and its status at the event's observation point.</summary>
public sealed class FrameRenderedEventArgs(long frameId, TimeSpan elapsed, FrameStatus status) : EventArgs
{
    public long FrameId { get; } = frameId;
    public TimeSpan Elapsed { get; } = elapsed;
    public FrameStatus Status { get; } = status;
}
