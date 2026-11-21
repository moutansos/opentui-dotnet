using Bbt.OpenTui.Interop;

namespace Bbt.OpenTui;

public sealed record ResourceContextOptions
{
    /// <summary>Initial slot capacity, NOT a fixed object limit.</summary>
    public uint ObjectCapacity { get; init; } = 4096;
    /// <summary>Maximum cells in each buffer/renderer, NOT a total Context memory budget.</summary>
    public uint RenderCellsMax { get; init; } = 1_000_000;
}

/// <summary>
/// Canonical owner for related native resources. All operations run on one persistent OS thread.
/// Explicit disposal invalidates ordinary children. A busy close retains the Context for control
/// operations and retry; it never implicitly cancels terminal restoration or acknowledges output.
/// </summary>
public sealed class ResourceContext : IDisposable, IAsyncDisposable
{
    internal NativeContext Native { get; }
    public ResourceContext(ResourceContextOptions? options = null) => Native = new(options ?? new());
    /// <summary>Use one monotonic host clock for this owner, including Session and close pumps.</summary>
    public ResourceContext(TimeProvider timeProvider, ResourceContextOptions? options = null) =>
        Native = new(options ?? new(), timeProvider ?? throw new ArgumentNullException(nameof(timeProvider)));
    internal ResourceContext(ResourceContextOptions options, TimeProvider clock) => Native = new(options, clock);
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
    public unsafe string GetLinkUrl(uint linkId) => Native.Invoke(NativeOperation.Read, state =>
    {
        uint count;
        state.Check(Interop.Native.ot_context_get_link_url(state.Pointer, linkId, null, 0, &count), "ot_context_get_link_url");
        byte[] bytes = new byte[checked((int)count)];
        fixed (byte* data = bytes)
            state.Check(Interop.Native.ot_context_get_link_url(state.Pointer, linkId, data, count, &count), "ot_context_get_link_url");
        return System.Text.Encoding.UTF8.GetString(bytes, 0, checked((int)count));
    });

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
