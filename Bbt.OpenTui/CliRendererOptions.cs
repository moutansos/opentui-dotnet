using Bbt.OpenTui.Input;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui;

public enum SynchronizedOutputPolicy { Auto, Always, Never }

/// <summary>Immutable scheduling settings, shared by memory and terminal hosts.</summary>
public sealed record CliRendererOptions
{
    /// <summary>Maximum scheduled frame attempts per second (1–1000), including skipped commits.</summary>
    public int TargetFps { get; init; } = 30;

    /// <summary>Monotonic timestamps and timers used for hosted pacing, input and held scrollbar arrows.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    public TerminalInputOptions Input { get; init; } = new();

    /// <summary>Terminal frame synchronization policy. Auto uses native detection and remote transport policy.</summary>
    public SynchronizedOutputPolicy SynchronizedOutput { get; init; }

    /// <summary>True/false forces remote/local detection; null lets the Session infer it from its environment hints.</summary>
    public bool? Remote { get; init; }

    /// <summary>Terminal detection hints, copied at construction. Null forwards selected local hints
    /// (none if Remote is true); an explicitly empty map forwards nothing.</summary>
    public IReadOnlyDictionary<string, string>? Environment { get; init; }

    /// <summary>Consume a Ctrl+C press and stop normally instead of dispatching it as a key.</summary>
    public bool ExitOnCtrlC { get; init; }

    /// <summary>For process terminals, intercept SIGINT and SIGTERM while owning the terminal and stop normally.</summary>
    public bool ExitOnSignals { get; init; }

    internal uint MaxLayoutRounds { get; init; } = NativeSession.DefaultLayoutRounds;
    internal uint MaxHostRequests { get; init; } = NativeSession.DefaultHostRequests;
}
