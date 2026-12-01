using Bbt.OpenTui.Interop;

namespace Bbt.OpenTui;

public sealed record ResourceContextOptions
{
    /// <summary>Initial slot capacity, NOT a fixed object limit.</summary>
    public uint ObjectCapacity { get; init; } = 4096;
    /// <summary>Maximum cells in each buffer/renderer, NOT a total Context memory budget.</summary>
    public uint RenderCellsMax { get; init; } = 1_000_000;
    public ClipboardOptions Clipboard { get; init; } = new();
}

/// <summary>
/// Canonical owner for related native resources. All operations run on one persistent OS thread.
/// Explicit disposal invalidates ordinary children. A busy close retains the Context for control
/// operations and retry; it never implicitly cancels terminal restoration or acknowledges output.
/// </summary>
public sealed class ResourceContext : IDisposable, IAsyncDisposable
{
    internal NativeContext Native { get; }
    public ResourceContext(ResourceContextOptions? options = null) : this(options ?? new(), TimeProvider.System) { }
    /// <summary>Use one monotonic host clock for this owner, including Session and close pumps.</summary>
    public ResourceContext(TimeProvider timeProvider, ResourceContextOptions? options = null)
        : this(options ?? new(), timeProvider ?? throw new ArgumentNullException(nameof(timeProvider))) { }
    internal ResourceContext(ResourceContextOptions options, TimeProvider clock)
    {
        Native = new(options, clock);
        Clipboard = new(this);
    }
    /// <summary>The Context-owned host clipboard. Accessing this property does not start the native service.</summary>
    public ClipboardService Clipboard { get; }
    public bool CheckAccess() => Native.State.CheckAccess;

    /// <summary>Execute one whole operation on the owner. Do not hold application locks across this call.
    /// Synchronous cross-owner calls are rejected rather than risking A → B → A deadlock.</summary>
    public void Invoke(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        Native.Invoke(NativeOperation.Mutation, _ => { action(); return 0; });
    }

    /// <summary>FIFO dispatch. Cancellation cancels waiting, not an operation already admitted.</summary>
    public Task InvokeAsync(Action action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        return Native.InvokeAsync(NativeOperation.Mutation, _ => { action(); return 0; }).WaitAsync(cancellationToken);
    }

    /// <summary>Zero capacity peeks pressure. Never implicitly drains diagnostics on an error.</summary>
    public NativeDiagnosticBatch DrainDiagnostics(uint capacity = 64) => Native.DrainDiagnostics(capacity);

    /// <summary>Copies the URL of a live link ID in this Context. Unknown or retired IDs are rejected.
    /// Resolve while the native text or surface retaining the link is live; a cell snapshot does not retain the pool entry.</summary>
    public string GetLinkUrl(uint linkId) => Native.Invoke(NativeOperation.Read, state => CopyLinkUrl(state, linkId, allowRetired: false)!);

    internal static unsafe string? CopyLinkUrl(NativeOwnerState owner, uint linkId, bool allowRetired)
    {
        owner.VerifyOperation(NativeOperation.Read);
        // The checked ABI bounds a URL to 512 bytes; copy once, without borrowing native memory.
        const int capacity = 512;
        byte* bytes = stackalloc byte[capacity];
        uint count = 0;
        int status = Interop.Native.ot_context_get_link_url(owner.Pointer, linkId, bytes, capacity, &count);
        if (allowRetired && status == NativeConstants.OT_INVALID_ARGUMENT) return null;
        owner.Check(status, "ot_context_get_link_url");
        if (count > capacity) throw new InvalidDataException("Native link URL exceeds the checked ABI bound.");
        return System.Text.Encoding.UTF8.GetString(new ReadOnlySpan<byte>(bytes, (int)count));
    }

    /// <summary>One immediate close attempt. BUSY reports blockers instead of polling or hanging.</summary>
    public void Dispose()
    {
        Native.Close();
        GC.SuppressFinalize(this);
    }

    /// <summary>Bounded wait (five seconds by default). Timeout/cancellation leaves a reusable closing
    /// owner; call again after completing output/restoration or releasing leases. Cannot interrupt a
    /// blocking native/application callback and never aborts its OS thread.</summary>
    public ValueTask DisposeAsync() => CloseAsync(TimeSpan.FromSeconds(5));
    public async ValueTask CloseAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        await Native.CloseAsync(timeout, cancellationToken).ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }

    // Posting only: no P/Invoke, application code, wait, resurrection or allocation of work items.
    ~ResourceContext() => Native?.State.Abandon();
}
