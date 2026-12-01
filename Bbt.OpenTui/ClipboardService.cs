using System.Buffers.Binary;
using System.Text;
using Bbt.OpenTui.Interop;

namespace Bbt.OpenTui;

public enum ClipboardSelection { Clipboard = 0, Primary = 1 }
public enum ClipboardDestination { TerminalOnly, HostOnly, BestAvailable, All }

public enum ClipboardHostStatus
{
    NotAttempted, Read, Empty, Written, Cleared, Unsupported, Cancelled, TimedOut, LimitExceeded, Failed,
}

public enum ClipboardTerminalStatus { NotAttempted, Accepted, Unsupported, Inactive, Rejected }

/// <summary>Clipboard MIME essence and bytes copied from the native result. Valid after the Context closes.</summary>
public sealed record ClipboardRepresentation(string MimeType, ReadOnlyMemory<byte> Data);

/// <summary>NativeErrorCode is the clipboard diagnostic code, separate from a checked native status.</summary>
public readonly record struct ClipboardHostResult(ClipboardHostStatus Status,
    ClipboardRepresentation? Representation = null, uint? NativeErrorCode = null, string? Diagnostic = null);

/// <summary>Accepted means OSC 52 bytes were queued. It does not confirm delivery or terminal acceptance.</summary>
public readonly record struct ClipboardTerminalResult(ClipboardTerminalStatus Status, NativeErrorInfo? Error = null);

/// <summary>Independent outcomes: an accepted destination is retained even if the other rejects.</summary>
public readonly record struct ClipboardMutationResult(ClipboardHostResult Host, ClipboardTerminalResult Terminal);

public sealed record ClipboardOptions
{
    public int MaxReadBytes { get; init; } = 8 * 1024 * 1024;
    public int MaxWriteBytes { get; init; } = 8 * 1024 * 1024;
    public uint MaxImagePixels { get; init; } = 64 * 1024 * 1024;
    public uint MaxConversionBytes { get; init; } = 512 * 1024 * 1024;
    public int MaxConcurrentOperations { get; init; } = 16;
    public uint MaxProviderTransfers { get; init; } = 16;
    /// <summary>Cooperative host deadline in milliseconds; zero returns an immediate timeout without starting native clipboard work.</summary>
    public uint TimeoutMilliseconds { get; init; } = 1000;
    public string? WaylandSeat { get; init; }

    internal byte[] Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegative(MaxReadBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxReadBytes, Array.MaxLength);
        ArgumentOutOfRangeException.ThrowIfNegative(MaxWriteBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxWriteBytes, Array.MaxLength);
        if (MaxConcurrentOperations is < 1 or > 64) throw new ArgumentOutOfRangeException(nameof(MaxConcurrentOperations));
        if (MaxProviderTransfers is < 1 or > 64) throw new ArgumentOutOfRangeException(nameof(MaxProviderTransfers));
        return WaylandSeat is null or "" ? [] : ClipboardService.EncodeText(WaylandSeat, 255, nameof(WaylandSeat));
    }
}

internal enum ClipboardOperation { Read, Write, Clear }

internal interface IClipboardTerminal
{
    IClipboardTerminalPath GetClipboardTerminal();
}

// Owner-thread-only Session state; it cannot retain a Session facade or a transport.
internal interface IClipboardTerminalPath
{
    bool ClipboardIsRemote { get; }
    ClipboardTerminalResult WriteClipboard(ClipboardSelection selection, byte[] bytes);
}

/// <summary>Explicit host clipboard access and optional OSC 52 output. The ResourceContext owns the host service.</summary>
public sealed class ClipboardService
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private readonly ResourceContext context;
    private readonly IClipboardTerminal? terminal;

    internal ClipboardService(ResourceContext context, IClipboardTerminal? terminal = null)
    { this.context = context; this.terminal = terminal; }

    /// <summary>Reads only the process host; does not dispatch paste events. MIME essences are in preference order.</summary>
    public Task<ClipboardHostResult> ReadAsync(IReadOnlyList<string> preferredTypes,
        ClipboardSelection selection = ClipboardSelection.Clipboard, CancellationToken cancellationToken = default)
    {
        ValidateSelection(selection);
        byte[] request = EncodeReadRequest(preferredTypes);
        TaskCompletionSource<ClipboardHostResult> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        return Dispatch(completion, owner =>
        {
            terminal?.GetClipboardTerminal();
            owner.Clipboard.Start(ClipboardOperation.Read, selection, request, cancellationToken, completion.SetResult);
        });
    }

    /// <summary>Writes nonempty Unicode text. Cancellation is cooperative and cannot retract an accepted write.</summary>
    /// <remarks>On X11, <see cref="ClipboardHostStatus.Cancelled"/> or <see cref="ClipboardHostStatus.TimedOut"/>
    /// can mean confirmation was abandoned after dispatch; the write may still take effect.</remarks>
    public Task<ClipboardMutationResult> WriteTextAsync(string text, ClipboardDestination destination,
        ClipboardSelection selection = ClipboardSelection.Clipboard, bool allowRemoteHost = false,
        CancellationToken cancellationToken = default) =>
        MutateAsync(ClipboardOperation.Write, text, destination, selection, allowRemoteHost, cancellationToken);

    /// <summary>Clears the chosen selections explicitly. Clipboard managers may retain earlier content.</summary>
    /// <remarks>On X11, cancellation or timeout after dispatch does not roll back a clear. On Wayland,
    /// <see cref="ClipboardHostStatus.Cleared"/> means the native client queued or flushed the request.
    /// It does not confirm compositor processing; immediate Context shutdown can discard a pending clear.</remarks>
    public Task<ClipboardMutationResult> ClearAsync(ClipboardDestination destination,
        ClipboardSelection selection = ClipboardSelection.Clipboard, bool allowRemoteHost = false,
        CancellationToken cancellationToken = default) =>
        MutateAsync(ClipboardOperation.Clear, null, destination, selection, allowRemoteHost, cancellationToken);

    private Task<ClipboardMutationResult> MutateAsync(ClipboardOperation kind, string? text,
        ClipboardDestination destination, ClipboardSelection selection, bool allowRemoteHost, CancellationToken token)
    {
        ValidateSelection(selection);
        if (!Enum.IsDefined(destination)) throw new ArgumentOutOfRangeException(nameof(destination));
        byte[] bytes = kind == ClipboardOperation.Write ? EncodeText(text, context.Native.State.Clipboard.MaxWriteBytes, nameof(text)) : [];
        TaskCompletionSource<ClipboardMutationResult> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        return Dispatch(completion, owner => StartMutation(owner, terminal?.GetClipboardTerminal(), completion,
            kind, destination, selection, allowRemoteHost, bytes, token));
    }

    private static void StartMutation(NativeOwnerState owner, IClipboardTerminalPath? terminal,
        TaskCompletionSource<ClipboardMutationResult> completion, ClipboardOperation kind, ClipboardDestination destination,
        ClipboardSelection selection, bool allowRemoteHost, byte[] bytes, CancellationToken token)
    {
        if (token.IsCancellationRequested)
        {
            completion.SetResult(default);
            return;
        }
        bool remote = terminal?.ClipboardIsRemote ?? false;
        bool useHost = destination switch
        {
            ClipboardDestination.HostOnly or ClipboardDestination.All => !remote || allowRemoteHost,
            ClipboardDestination.BestAvailable => !remote,
            _ => false,
        };
        bool useTerminal = destination is ClipboardDestination.TerminalOnly or ClipboardDestination.All ||
            (destination == ClipboardDestination.BestAvailable && remote);
        ClipboardTerminalResult terminalResult = useTerminal ? WriteTerminal(terminal, selection, bytes) : default;
        if (!useHost)
        {
            completion.SetResult(new(default, terminalResult));
            return;
        }
        // The completion capture has only copied arguments, the Context/Session states, and the
        // caller's completion source. It settles the public task before Context close can finish.
        owner.Clipboard.Start(kind, selection, bytes, token, hostResult =>
        {
            bool fallback = destination == ClipboardDestination.BestAvailable && terminal is not null &&
                owner.Phase == NativeOwnerPhase.Active && !token.IsCancellationRequested &&
                hostResult.Status is ClipboardHostStatus.Unsupported or ClipboardHostStatus.Failed;
            completion.SetResult(new(hostResult, fallback ? WriteTerminal(terminal, selection, bytes) : terminalResult));
        });
    }

    private static ClipboardTerminalResult WriteTerminal(IClipboardTerminalPath? terminal, ClipboardSelection selection, byte[] bytes)
    {
        try { return terminal?.WriteClipboard(selection, bytes) ?? new(ClipboardTerminalStatus.Unsupported); }
        catch (NativeException error) { return new(ClipboardTerminalStatus.Rejected, error.Error); }
    }

    private Task<T> Dispatch<T>(TaskCompletionSource<T> completion, Action<NativeOwnerState> action)
    {
        try
        {
            // Check the current callback even when an operation targets a different Context.
            NativeOwnerState.Current?.VerifyOperation(NativeOperation.Mutation);
            Task turn = context.Native.InvokeAsync(NativeOperation.Mutation, owner => { action(owner); return 0; });
            if (!turn.IsCompletedSuccessfully) _ = ObserveDispatchAsync(turn, completion);
        }
        catch (Exception error) { completion.TrySetException(error); }
        return completion.Task;
    }

    private static async Task ObserveDispatchAsync<T>(Task turn, TaskCompletionSource<T> completion)
    {
        try { await turn.ConfigureAwait(false); }
        catch (Exception error) { completion.TrySetException(error); }
    }

    private static void ValidateSelection(ClipboardSelection selection)
    {
        if (!Enum.IsDefined(selection)) throw new ArgumentOutOfRangeException(nameof(selection));
    }

    internal static byte[] EncodeText(string? text, int limit, string parameter)
    {
        ArgumentNullException.ThrowIfNull(text, parameter);
        if (text.Length > limit) throw new ArgumentOutOfRangeException(parameter);
        if (text.Length == 0 || text.AsSpan().Contains('\0'))
            throw new ArgumentException("Clipboard text must be nonempty and may not contain NUL.", parameter);
        try
        {
            if (Utf8.GetByteCount(text) > limit) throw new ArgumentOutOfRangeException(parameter);
            return Utf8.GetBytes(text);
        }
        catch (EncoderFallbackException error)
        { throw new ArgumentException("Clipboard text must be valid Unicode.", parameter, error); }
    }

    private static byte[] EncodeReadRequest(IReadOnlyList<string> types)
    {
        ArgumentNullException.ThrowIfNull(types);
        int count = types.Count;
        if (count is < 1 or > 64) throw new ArgumentOutOfRangeException(nameof(types), "Provide 1–64 MIME essences.");
        // Snapshot the ordered caller data before posting a turn; native copies this packet during start.
        string[] values = new string[count];
        int length = sizeof(uint);
        for (int i = 0; i < count; i++)
        {
            string? type = types[i];
            int slash = type?.IndexOf('/') ?? -1;
            if (type is null || type.Length > 255 || slash < 1 || slash == type.Length - 1)
                throw new ArgumentException("Expected a MIME essence of up to 255 ASCII bytes.", nameof(types));
            for (int j = 0; j < type.Length; j++)
                if (j != slash && !char.IsAsciiLetterOrDigit(type[j]) && !"!#$%&'*+.^_`|~-".Contains(type[j]))
                    throw new ArgumentException("MIME essences cannot contain parameters or non-token characters.", nameof(types));
            values[i] = type.ToLowerInvariant();
            length += sizeof(uint) + type.Length;
        }
        byte[] request = new byte[length];
        BinaryPrimitives.WriteUInt32LittleEndian(request, (uint)count);
        int offset = sizeof(uint);
        foreach (string value in values)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(offset), (uint)value.Length);
            offset += sizeof(uint);
            offset += Encoding.ASCII.GetBytes(value, request.AsSpan(offset));
        }
        return request;
    }
}
