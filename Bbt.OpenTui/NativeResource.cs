using Bbt.OpenTui.Interop;

namespace Bbt.OpenTui;

/// <summary>A Context-owned resource. Native identity is a complete 16-byte checked handle, never an IntPtr.
/// Locally disposed wrappers throw ObjectDisposedException; native identity errors remain typed failures.</summary>
public abstract class NativeResource : IDisposable
{
    private readonly NativeRegistration registration;
    public ResourceContext ResourceContext { get; }

    internal NativeResource(ResourceContext owner, NativeRegistration registration)
    {
        if (!registration.BelongsTo(owner.Native.State))
            throw new ArgumentException("The resource must retain its registration's canonical ResourceContext.", nameof(owner));
        ResourceContext = owner;
        this.registration = registration;
    }

    internal T Use<T>(NativeOperation operation, Func<NativeOwnerState, ot_handle, T> action) =>
        ResourceContext.Native.Invoke(operation, state =>
        {
            try { return action(state, registration.GetHandle(state)); }
            finally { GC.KeepAlive(this); }
        });

    internal bool IsLive => registration.IsLive;

    // Used on the owner when encoding a borrowed argument, without entering native or dispatching.
    internal ot_handle BorrowHandle(NativeOwnerState state)
    {
        state.VerifyOwner();
        return registration.GetHandle(state);
    }

    internal void RequireSameContext(NativeResource other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (!ReferenceEquals(ResourceContext, other.ResourceContext))
            throw ResourceContext.Native.State.Error(NativeConstants.OT_WRONG_CONTEXT, "managed same-Context check", other.registration.Record.Handle, query: false);
    }

    public void Dispose() => registration.Dispose();

    internal void RetireFromRecording(bool coalesceBufferRelease = false) => registration.RetireFromRecording(coalesceBufferRelease);
}
