using Bbt.OpenTui.Interop;

namespace Bbt.OpenTui.Text;

// Native borrows the attached table. This is kept by the resource wrapper, not the owner ledger.
// Only the owner accesses SyntaxStyle, including release after successful native retirement.
internal class TextResourceState : NativeRetirementState
{
    internal SyntaxStyle? SyntaxStyle { get; set; }
    internal override void Retire() => SyntaxStyle = null;
}

internal sealed class TextResourceState<THandler> : TextResourceState where THandler : Delegate
{
    private readonly Lock gate = new();
    private THandler? handlers;
    private bool retired;

    // Event setup does not dispatch. A short resource-local lock serializes it with actual
    // retirement; no owner dispatch or handler invocation can occur while the lock is held.
    internal void Add(NativeResource resource, THandler? handler)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(retired || !resource.IsLive, resource);
            handlers = (THandler?)Delegate.Combine(handlers, handler);
        }
    }

    internal void Remove(THandler? handler)
    {
        lock (gate) handlers = (THandler?)Delegate.Remove(handlers, handler);
    }

    internal THandler? Snapshot()
    {
        lock (gate) return handlers;
    }

    internal override void Retire()
    {
        lock (gate)
        {
            retired = true;
            handlers = null;
            base.Retire();
        }
    }
}
