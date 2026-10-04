using Bbt.OpenTui.Input;

namespace Bbt.OpenTui.Runtime;

// Parser and timer actions execute on the UI dispatcher; stale timer work cannot split a later sequence.
internal sealed class HostInputDecoder(TerminalInputOptions options, TimeProvider clock,
    Action<Action> post, Action<InputEventArgs> emit, Func<bool> interrupted) : IDisposable
{
    private readonly TerminalInputParser parser = new(options, emit, interrupted);
    private ITimer? timer;
    private long version;

    internal TerminalInputParser Parser => parser;

    /// <summary>While startup replies are expected, an unfinished reply waits this long instead of the Escape timeout,
    /// so replies split by a slow link are not resolved as typing. Zero disables the extension.</summary>
    internal TimeSpan ReplyTimeout { get; set; }

    internal void Feed(ReadOnlySpan<byte> bytes) { parser.Feed(bytes); UpdateTimeout(); }
    internal void Complete() { CancelTimer(); parser.Complete(); }

    private void CancelTimer() { version++; timer?.Dispose(); timer = null; }
    private void UpdateTimeout()
    {
        CancelTimer();
        if (interrupted()) { parser.Reset(); return; }
        if (!parser.NeedsEscapeTimeout) return;
        long current = version;
        TimeSpan timeout = parser.PendingReply && ReplyTimeout > options.EscapeTimeout ? ReplyTimeout : options.EscapeTimeout;
        timer = clock.CreateTimer(_ => post(() =>
        {
            if (current != version) return;
            parser.ExpireEscape();
            UpdateTimeout();
        }), null, timeout, Timeout.InfiniteTimeSpan);
    }

    public void Dispose() { CancelTimer(); parser.Reset(); }
}
