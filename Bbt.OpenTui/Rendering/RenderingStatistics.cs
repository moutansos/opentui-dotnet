using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Rendering;

public enum DebugOverlayCorner : uint { TopLeft, TopRight, BottomLeft, BottomRight }

public readonly record struct DebugOverlayState(bool Enabled, DebugOverlayCorner Corner);

/// <summary>Native reasons for leaving the retained paint or diff path. Multiple reasons can apply.</summary>
[Flags]
public enum FullFrameReasons : uint
{
    None = 0,
    Forced = OT_SCENE_FULL_PATH_FORCED,
    Screen = OT_SCENE_FULL_PATH_SCREEN,
    Images = OT_SCENE_FULL_PATH_IMAGES,
    Tainted = OT_SCENE_FULL_PATH_TAINTED,
    Unretained = OT_SCENE_FULL_PATH_UNRETAINED,
    Options = OT_SCENE_FULL_PATH_OPTIONS,
    NonLocal = OT_SCENE_FULL_PATH_NON_LOCAL,
}

/// <summary>Work in the last presented native scene frame. FrameId is a native ticket, not a host frame ID.</summary>
public readonly record struct NativeFrameWork(ulong FrameId, ulong CandidateVisits, ulong PaintVisits,
    ulong ViewPreparations, ulong GeometryReads, ulong YogaSolves, ulong FeedbackOperations, ulong VisibilitySteps,
    ulong ViewportChildRefreshes, ulong OverlapTests, ulong MembersPainted, ulong MemberCells, ulong CellsCleared,
    ulong HitCellsWritten, ulong HitCellsCleared, ulong HitCellsCompared, ulong RowsCompared, ulong RowsDiffed,
    FullFrameReasons FullPathReasons, uint HostRequests, uint LayoutRounds, uint DamageRows);

/// <summary>Native presentation counters and timings. Null timings were not reported by the Session.
/// <see cref="OutputWriteTime"/> measures enqueue into the native output feed and excludes terminal delivery.</summary>
public sealed record NativeRenderStats(ulong FrameCount, uint CellsUpdated, uint AverageCellsUpdated,
    TimeSpan LastFrameInterval, TimeSpan AverageFrameInterval, TimeSpan? RenderTime, TimeSpan? OutputWriteTime,
    NativeFrameWork FrameWork);
