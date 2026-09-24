namespace Bbt.OpenTui.Runtime;

/// <summary>One run-scoped input producer. RunAsync must finish on cancellation before Dispose restores input state.</summary>
internal interface IHostInput : IDisposable
{
    Task RunAsync(Action<ReadOnlyMemory<byte>> input, Action<TerminalSize> resize, CancellationToken cancellationToken);
}
