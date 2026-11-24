namespace Bbt.OpenTui.Runtime;

/// <summary>One run-scoped input lease. Each reader must finish on cancellation before leaving raw mode.
/// LeaveRawMode restores input state but retains the exclusive lease until Dispose.</summary>
internal interface IHostInput : IDisposable
{
    void Reserve() { }
    void EnterRawMode() { }
    void LeaveRawMode() { }
    Task? WatchDisconnectAsync(CancellationToken cancellationToken) => null;
    Task RunAsync(Action<ReadOnlyMemory<byte>> input, Action<TerminalSize> resize, CancellationToken cancellationToken);
}
