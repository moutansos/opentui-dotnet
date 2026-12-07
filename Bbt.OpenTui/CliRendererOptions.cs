using Bbt.OpenTui.Input;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui;

public enum SynchronizedOutputPolicy { Auto, Always, Never }
public enum ScreenMode { AlternateScreen, MainScreen, SplitFooter }
public enum ExternalOutputMode { Passthrough, CaptureStdout }

/// <summary>Immutable host settings.</summary>
public sealed record CliRendererOptions
{
    /// <summary>Screen selected at construction. Null preserves the terminal factory's alternateScreen argument.</summary>
    public ScreenMode? ScreenMode { get; init; }

    /// <summary>Requested split-footer rows, capped at the available terminal height.</summary>
    public int FooterHeight { get; init; } = 12;

    /// <summary>Defaults to CaptureStdout in split-footer mode and Passthrough elsewhere.</summary>
    public ExternalOutputMode? ExternalOutputMode { get; init; }

    /// <summary>Opt in to the console overlay. An owned terminal also captures Console.Out and Console.Error.</summary>
    public ConsoleMode ConsoleMode { get; init; } = ConsoleMode.Disabled;

    public ConsoleOverlayOptions ConsoleOverlay { get; init; } = new();

    /// <summary>Maximum scheduled frame attempts per second (1–1000), including skipped commits.</summary>
    public int TargetFps { get; init; } = 30;

    /// <summary>Number of presented host-frame timings to retain (0–4096). Zero disables the history.</summary>
    public int MaxStatSamples { get; init; }

    /// <summary>Sample managed memory at most once per interval, when a frame presents. Zero disables sampling.</summary>
    public TimeSpan MemorySnapshotInterval { get; init; }

    /// <summary>Initial native statistics overlay visibility. Null allows OTUI_SHOW_STATS to supply the setting.</summary>
    public bool? DebugOverlayEnabled { get; init; }

    /// <summary>Initial native statistics overlay corner. Null preserves the Session's corner (bottom right by default).</summary>
    public DebugOverlayCorner? DebugOverlayCorner { get; init; }

    /// <summary>Monotonic timestamps and timers used for hosted pacing, input and held scrollbar arrows.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    public TerminalInputOptions Input { get; init; } = new();

    /// <summary>Terminal frame synchronization policy. Auto uses native detection and remote transport policy.</summary>
    public SynchronizedOutputPolicy SynchronizedOutput { get; init; }

    /// <summary>Initial Kitty transmission mode. Null preserves the Session's selection (raw on a new Session).</summary>
    public KittyImageTransport? KittyImageTransport { get; init; }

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
