namespace Bbt.OpenTui.Runtime;

/// <summary>One run-scoped input lease. Each reader must finish on cancellation before leaving raw mode.
/// LeaveRawMode restores input state but retains the exclusive lease until Dispose.</summary>
internal interface IHostInput : IDisposable
{
    void Reserve() { }
    void EnterRawMode() { }
    void LeaveRawMode() { }
    Task? WatchDisconnectAsync(CancellationToken cancellationToken) => null;
    // Await each handoff before the next read. Completion means the owner processed or discarded
    // that chunk, not that application output has been delivered. Cancellation releases the wait.
    Task RunAsync(Func<ReadOnlyMemory<byte>, Task> input, Action<TerminalSize> resize, CancellationToken cancellationToken);
}
