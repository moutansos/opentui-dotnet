using System.Runtime.InteropServices;
using Bbt.OpenTui.Interop;

namespace Bbt.OpenTui;

internal sealed class ResourceHandle : SafeHandle
{
    private readonly Action<uint>? release;

    internal ResourceHandle(uint value, Action<uint>? release) : base(0, true)
    {
        if (value == 0) throw new InvalidOperationException("Native resource creation failed.");
        this.release = release;
        SetHandle((nint)value);
    }

    public override bool IsInvalid => handle == 0;
    internal uint Id => (uint)handle;

    protected override bool ReleaseHandle()
    {
        lock (NativeRuntime.Gate) release?.Invoke((uint)handle);
        return true;
    }
}

/// <summary>Deterministically disposed native resource. Operations are serialized across this library.</summary>
public abstract class NativeResource : IDisposable
{
    private readonly ResourceHandle handle;
    private readonly NativeResource? owner;
    private readonly int ownerGeneration;
    internal int Generation { get; private set; }

    internal NativeResource(uint id, Action<uint>? release, NativeResource? owner = null)
    {
        handle = new(id, release);
        this.owner = owner;
        ownerGeneration = owner?.Generation ?? 0;
    }

    internal uint Id
    {
        get
        {
            ObjectDisposedException.ThrowIf(handle.IsClosed, this);
            if (owner is not null)
            {
                _ = owner.Id; // Check liveness before epoch currency so disposal throws ObjectDisposedException.
                if (owner.Generation != ownerGeneration) throw new InvalidOperationException("Native borrowed view was invalidated. Obtain a new view.");
            }
            return handle.Id;
        }
    }

    // Renderer is the only producer of borrowed-view epoch changes; ResourceHandle owns liveness.
    internal void InvalidateViews() => Generation++;

    public void Dispose()
    {
        lock (NativeRuntime.Gate) handle.Dispose();
        GC.SuppressFinalize(this);
    }
}
