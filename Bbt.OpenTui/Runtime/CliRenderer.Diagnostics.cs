using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Runtime;

namespace Bbt.OpenTui;

public sealed partial class CliRenderer
{
    private readonly bool? initialOverlayEnabled;

    /// <summary>An optional process-wide .NET GC snapshot collected on the owner after presentation.
    /// Configure <see cref="CliRendererOptions.MemorySnapshotInterval"/> to enable it.</summary>
    public event EventHandler<ManagedMemorySnapshot>? MemorySnapshot;

    /// <summary>Read scheduler state during a run on the Context owner. Does not wait for output.</summary>
    public SchedulerState GetSchedulerState()
    {
        VerifyAccess();
        var work = PendingWork;
        return work.Scheduler with { HasDeferredHostWork = work.HasDeferredWork };
    }

    /// <summary>Read an owned snapshot of host and native statistics. Requires owner access during the run.</summary>
    public RendererStats GetStats() { VerifyAccess(); return scheduler!.GetStats(); }

    public NativeRenderStats GetNativeStats() { VerifyAccess(); return renderer.GetStats(); }

    /// <summary>Reset host counters and samples. Native frame counters, frame IDs and scheduling are unchanged.</summary>
    public void ResetStats() { VerifyAccess(); scheduler!.ResetStats(); }

    /// <summary>Schedule a paced frame that re-encodes the whole viewport.</summary>
    public void RequestFullRepaint() { VerifyAccess(); scheduler!.RequestFullRepaint(); }

    public DebugOverlayState DebugOverlay { get { VerifyAccess(); return renderer.DebugOverlay; } }

    /// <summary>Change native overlay intent and request a frame when it changes.</summary>
    public void ConfigureDebugOverlay(bool? enabled = null, DebugOverlayCorner? corner = null)
    {
        VerifyAccess();
        DebugOverlayState previous = renderer.DebugOverlay;
        DebugOverlayState next = new(enabled ?? previous.Enabled, corner ?? previous.Corner);
        if (next == previous) return;
        renderer.SetDebugOverlay(next.Enabled, next.Corner);
        if (next.Enabled && !previous.Enabled) scheduler!.UpdateNativeOverlay();
        Context.RequestRender();
    }

    public void ToggleDebugOverlay() => ConfigureDebugOverlay(enabled: !DebugOverlay.Enabled);

    /// <summary>Ask native to dump its presented hit tokens to the current working directory.</summary>
    public void DumpHitGrid() { VerifyAccess(); renderer.DumpHitGrid(); }

    private static bool? ReadOverlayEnvironment() => Environment.GetEnvironmentVariable("OTUI_SHOW_STATS") switch
    {
        null => null,
        { } value => value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1" ||
            value.Equals("on", StringComparison.OrdinalIgnoreCase) || value.Equals("yes", StringComparison.OrdinalIgnoreCase),
    };

    private void InitializeRenderDiagnostics()
    {
        DebugOverlayState previous = renderer.DebugOverlay;
        DebugOverlayState initial = new(initialOverlayEnabled ?? previous.Enabled, options.DebugOverlayCorner ?? previous.Corner);
        if (initial != previous) renderer.SetDebugOverlay(initial.Enabled, initial.Corner);
        if (initial.Enabled) scheduler!.UpdateNativeOverlay();
    }

    internal void PublishMemorySnapshot(ManagedMemorySnapshot snapshot)
    {
        if (MemorySnapshot is not { } handlers) return;
        foreach (EventHandler<ManagedMemorySnapshot> handler in handlers.GetInvocationList())
        {
            if (stopping.IsCancellationRequested) break;
            handler(this, snapshot);
        }
    }
}

/// <summary>A process-wide .NET GC estimate, independent of native allocator diagnostics.</summary>
public sealed record ManagedMemorySnapshot(long HeapUsedBytes, long HeapCommittedBytes);

/// <summary>Host statistics since startup or the last reset, alongside the Session's lifetime native statistics.</summary>
public sealed record RendererStats(NativeRenderStats Native, long FrameAttempts, long PresentedFrames, uint FramesPerSecond,
    TimeSpan LastFrameCallbackTime, TimeSpan LastFrameTime, IReadOnlyList<TimeSpan> FrameTimes,
    TimeSpan AverageFrameTime, TimeSpan MinFrameTime, TimeSpan MaxFrameTime, ManagedMemorySnapshot? Memory);
