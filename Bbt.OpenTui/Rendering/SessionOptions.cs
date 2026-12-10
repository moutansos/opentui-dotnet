using System.Buffers.Binary;
using System.Text;
using Bbt.OpenTui.Interop;

namespace Bbt.OpenTui.Rendering;

public sealed record SessionOptions
{
    public uint ChunkSize { get; init; } = 4096;
    public ulong MaxBytes { get; init; } = 1_048_576;
    public uint SpanCapacity { get; init; } = 512;
    public uint ControlCapacity { get; init; } = 4096;
    public uint WorkBudget { get; init; } = 8;
    public int OutputReadCapacity { get; init; } = 16_384;
    public uint DrainMaxBytes { get; init; } = 16_384;

    internal void Validate()
    {
        if (ChunkSize == 0 || MaxBytes == 0 || MaxBytes % ChunkSize != 0 || MaxBytes / ChunkSize > uint.MaxValue
            || SpanCapacity == 0 || WorkBudget == 0 || OutputReadCapacity <= 0 || OutputReadCapacity > 1_048_576
            || DrainMaxBytes == 0 || DrainMaxBytes > 1_048_576)
            throw new ArgumentOutOfRangeException(nameof(SessionOptions), "Positive bounded work/output capacities and whole chunks are required.");
        ulong reservedChunks = ((ulong)ControlCapacity + ChunkSize - 1) / ChunkSize;
        if (reservedChunks >= MaxBytes / ChunkSize || reservedChunks >= SpanCapacity)
            throw new ArgumentOutOfRangeException(nameof(ControlCapacity), "Control reservation must leave ordinary chunk and span capacity.");
    }

    internal (uint ChunkSize, ulong MaxBytes) WindowsConsoleStorage()
    {
        // Mirror the pin's empty-queue atomic byte limit. All ordinary output,
        // including an entire encoded frame, is staged and published atomically.
        // Keep its size limit while making it fit within a single ordinary chunk.
        ulong originalReserved = ((ulong)ControlCapacity + ChunkSize - 1) / ChunkSize;
        ulong ordinary = Math.Min(MaxBytes / ChunkSize, SpanCapacity) - originalReserved;
        uint chunk = (uint)Math.Min(ordinary * ChunkSize, uint.MaxValue);
        ulong reserved = ((ulong)ControlCapacity + chunk - 1) / chunk;
        return (chunk, (reserved + 1) * chunk);
    }
}

public enum SessionRemoteMode { Auto = 0, Local = 1, Remote = 2 }

public sealed record SessionRendererOptions
{
    public bool Remote { get; init; }
    /// <summary>Null selects basic attach_renderer and its independent Remote boolean. A supplied list,
    /// including an empty list, uses with_env: copied hints only, never process environment.</summary>
    public IReadOnlyList<KeyValuePair<string, string>>? Environment { get; init; } = [];
    public SessionRemoteMode RemoteMode { get; init; } = SessionRemoteMode.Auto;
    public KittyImageTransport KittyImageTransport { get; init; }

    internal byte[]? EncodeEnvironment()
    {
        if (!Enum.IsDefined(RemoteMode)) throw new ArgumentOutOfRangeException(nameof(RemoteMode));
        if (!Enum.IsDefined(KittyImageTransport)) throw new ArgumentOutOfRangeException(nameof(KittyImageTransport));
        if (Environment is null) return null;
        if (Environment.Count > NativeConstants.OT_SESSION_ENV_ENTRIES_MAX) throw new ArgumentOutOfRangeException(nameof(Environment));
        using MemoryStream payload = new();
        Span<byte> lengths = stackalloc byte[8];
        foreach (var pair in Environment)
        {
            if (string.IsNullOrEmpty(pair.Key) || pair.Key.Contains('=') || pair.Key.Contains('\0') || pair.Value is null || pair.Value.Contains('\0'))
                throw new ArgumentException("Environment keys must be nonempty and contain neither NUL nor '='; values exclude NUL.", nameof(Environment));
            int key = Encoding.UTF8.GetByteCount(pair.Key), value = Encoding.UTF8.GetByteCount(pair.Value);
            if (payload.Length + 8L + key + value > NativeConstants.OT_SESSION_ENV_BYTES_MAX) throw new ArgumentOutOfRangeException(nameof(Environment));
            BinaryPrimitives.WriteUInt32LittleEndian(lengths, (uint)key);
            BinaryPrimitives.WriteUInt32LittleEndian(lengths[4..], (uint)value);
            payload.Write(lengths); payload.Write(Encoding.UTF8.GetBytes(pair.Key)); payload.Write(Encoding.UTF8.GetBytes(pair.Value));
        }
        return payload.ToArray();
    }
}

[Flags]
public enum TerminalOptions : uint
{
    None = 0, AlternateScreen = 1, Mouse = 2, MouseMovement = 4, ClearOnClose = 8,
    ReplySentinel = 16, SyncAlways = 32, SyncNever = 64, HostMultiplexer = 128
}

public enum SessionState : uint { Open = 0, Closing = 1, Closed = 2, Failed = 3, Cancelled = 4 }
public enum TerminalState : uint { Uninitialized, SettingUp, Active, Suspending, Suspended, Resuming, Closing, Restored, Failed, Cancelled }
public enum SessionPumpStatus : uint { Idle, Again, OutputPending, WaitUntil, Closed }
public readonly record struct SessionPumpResult(SessionPumpStatus Status, ulong DeadlineNanoseconds);
public readonly record struct RendererState(int Width, int Height, ulong PresentedFrames, bool FramePending,
    uint ImageUploadsPending, uint DroppedFrames, uint DroppedFrameBytes);

/// <summary>Legacy values are preserved; native outcomes are mapped explicitly, never cast.</summary>
public enum FrameStatus : byte { Rendered = 0, Skipped = 1, Pending = 2, Failed = 3 }

/// <summary>Commit admission is separate from actual presentation. Skipped/failed attempts have
/// a completed null presentation; transport errors fault the accepted presentation task.</summary>
public sealed record FrameSubmission(FrameStatus Status, Task<CellFrame?> Presentation);

public readonly record struct CursorState(uint X, uint Y, bool Visible);

public sealed record TerminalCapabilities(bool Rgb, bool Ansi256, bool Hyperlinks, byte UnicodeWidthMethod, string Name, string Version)
{
    public uint Flags { get; init; }
    public uint Multiplexer { get; init; }
    public uint ImageProtocol { get; init; }
    public uint Osc52Support { get; init; }
    public uint KittyKeyboardFlags { get; init; }
    public bool KittyKeyboard { get; init; }
    public bool KittyGraphics { get; init; }
    public bool Sixel { get; init; }
    public bool SgrPixels { get; init; }
    public bool FocusTracking { get; init; }
    public bool BracketedPaste { get; init; }
    public bool SynchronizedOutput { get; init; }
    public bool ColorSchemeUpdates { get; init; }
    public bool ExplicitWidth { get; init; }
    public bool Osc52 { get; init; }
    public bool Notifications { get; init; }
    /// <summary>The terminal replied to the OSC 7501 program status query.</summary>
    public bool ProgramStatus { get; init; }
    public bool Remote { get; init; }
    public bool FromXtVersion { get; init; }
}
