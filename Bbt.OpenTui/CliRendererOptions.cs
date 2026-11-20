using Bbt.OpenTui.Input;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui;

/// <summary>Immutable scheduling settings, shared by memory and terminal hosts.</summary>
public sealed record CliRendererOptions
{
    /// <summary>Maximum scheduled frame attempts per second (1–1000), including skipped commits.</summary>
    public int TargetFps { get; init; } = 30;

    /// <summary>Monotonic timestamps and one-shot timers used for frame scheduling.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    public TerminalInputOptions Input { get; init; } = new();

    internal uint MaxLayoutRounds { get; init; } = NativeSession.DefaultLayoutRounds;
    internal uint MaxHostRequests { get; init; } = NativeSession.DefaultHostRequests;
}
