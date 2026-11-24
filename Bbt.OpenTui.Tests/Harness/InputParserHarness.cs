using Bbt.OpenTui.Input;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Runtime;

namespace Bbt.OpenTui.Tests.Harness;

// Calls the hosted parser wrapper directly when a test needs to observe internal reply records.
// Uses the same real Session, owner and manual clock as the shared host tests, with no transport controls.
internal sealed class InputParserHarness : IDisposable
{
    private readonly ManualTimeProvider clock = new();
    private readonly NativeSession session;
    private readonly HostInputDecoder decoder;
    private readonly Queue<Action> ready = new();
    private readonly bool kitty;
    private readonly TimeSpan timeout;
    internal int ExpectedCursorReports { get; private set; }

    internal InputParserHarness(TerminalInputParserMode mode, List<InputEventArgs> events,
        TerminalInputOptions? options = null, bool kitty = false, int cursorReports = 0)
    {
        options = (options ?? new()) with { ParserMode = mode };
        timeout = mode == TerminalInputParserMode.Native ? TimeSpan.FromMilliseconds(20) : options.EscapeTimeout;
        this.kitty = kitty;
        ExpectedCursorReports = cursorReports;
        session = new(4, 2, timeProvider: clock);
        decoder = new(session, options, clock, ready.Enqueue, input =>
        {
            events.Add(input);
            if (input is TerminalReplyEventArgs { Kind: TerminalReplyKind.CursorPosition } && ExpectedCursorReports > 0)
            {
                ExpectedCursorReports--;
                Expect();
            }
        }, () => false, shadow: null);
        OnOwner(Expect);
    }

    private void Expect() => decoder.Expect(false, ExpectedCursorReports, kitty);
    private void OnOwner(Action action) => session.ResourceContext.Invoke(action);

    internal void Feed(ReadOnlySpan<byte> bytes)
    {
        byte[] copy = bytes.ToArray();
        OnOwner(() => decoder.Feed(copy));
    }

    internal void ExpireEscape() => OnOwner(() =>
    {
        clock.Advance(timeout);
        while (ready.TryDequeue(out Action? action)) action();
    });

    internal void Complete() => OnOwner(() => { decoder.Complete(); decoder.Reset(); Expect(); });
    internal void Reset() => OnOwner(() => { decoder.Reset(); Expect(); });
    internal void ResetMouse() => OnOwner(decoder.ResetMouse);
    public void Dispose() { try { OnOwner(decoder.Dispose); } finally { session.Dispose(); } }
}
