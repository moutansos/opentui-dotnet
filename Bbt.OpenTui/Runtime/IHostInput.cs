namespace Bbt.OpenTui.Runtime;

/// <summary>One run-scoped input lease. Each reader must finish on cancellation before leaving raw mode.
/// LeaveRawMode restores input state but retains the exclusive lease until Dispose.</summary>
internal interface IHostInput : IDisposable
{
    void Reserve() { }
    void EnterRawMode() { }
    void LeaveRawMode() { }
    Task? WatchDisconnectAsync(CancellationToken cancellationToken) => null;
    // Await each handoff before the next read. The optional resize acknowledgment runs on the
    // owner once it accepts the request, even if presentation defers applying the new size.
    // A stale reader turn never acknowledges a resize.
    Task RunAsync(Func<ReadOnlyMemory<byte>, Task> input, Func<TerminalSize, Action?, Task> resize, CancellationToken cancellationToken);
}
