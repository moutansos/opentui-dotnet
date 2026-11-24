using Bbt.OpenTui.Input;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Runtime;

// All parser work, including timer actions and dispatch, is on the canonical owner.
internal sealed class HostInputDecoder : IDisposable
{
    private readonly NativeSession session;
    private readonly NativeOwnerState owner;
    private readonly TerminalInputOptions options;
    private readonly TimeProvider clock;
    private readonly Action<Action> post;
    private readonly Func<bool> interrupted;
    private readonly InputShadow? shadow;
    private readonly TerminalInputParser? managed;
    private NativeInputDecoder? native;
    private NativeInputDecoder? failedShadowParser; // Still owes reset if the borrowed Session remains live.
    private readonly InputTimer managedTimer = new(), nativeTimer = new();
    private bool busy, observingSegment;
    private Exception? pendingShadowFailure;

    internal HostInputDecoder(NativeSession session, TerminalInputOptions options, TimeProvider clock,
        Action<Action> post, Action<InputEventArgs> emit, Func<bool> interrupted, InputShadow? shadow)
    {
        this.session = session;
        owner = session.ResourceContext.Native.State;
        this.options = options;
        this.clock = clock;
        this.post = post;
        this.interrupted = interrupted;
        this.shadow = shadow;
        if (options.ParserMode != TerminalInputParserMode.Native)
            managed = new(options, input => { shadow?.Managed(input); emit(input); }, interrupted);
        if (options.ParserMode != TerminalInputParserMode.Managed)
            native = new(session, options, shadow is null ? emit : shadow.Native, interrupted);
    }

    internal void Expect(bool startup, int cursorReports, bool kitty)
    {
        if (managed is not null)
        {
            managed.AwaitingStartupReply = startup;
            managed.ExpectedCursorReports = cursorReports;
            managed.KittyKeyboard = kitty;
        }
        try { if (pendingShadowFailure is null) native?.Expect(startup, cursorReports != 0, kitty); }
        catch (Exception error) when (ShadowFailure(error)) { }
    }

    internal void Feed(ReadOnlySpan<byte> bytes)
    {
        if (busy) throw new InvalidOperationException("Raw input cannot be fed recursively.");
        busy = true;
        try
        {
            ulong now = native is null ? 0 : owner.NowNanoseconds;
            while (!bytes.IsEmpty && !interrupted())
            {
                // End before the next ESC so the one delivering lane can admit a capability
                // or DA1 reply before parsing the next wire sequence. Bound each checked drain.
                int length = Math.Min(bytes.Length, 128);
                int nextEscape = bytes[1..length].IndexOf((byte)27);
                if (nextEscape >= 0) length = nextEscape + 1;
                ReadOnlySpan<byte> segment = bytes[..length];
                if (shadow is null)
                {
                    native?.Feed(segment, now);
                    managed?.Feed(segment);
                }
                else FeedShadowSegment(segment, now);
                bytes = bytes[length..];
            }
            UpdateTimers(updateManaged: true, updateNative: true);
        }
        finally { busy = false; }
    }

    private void FeedShadowSegment(ReadOnlySpan<byte> bytes, ulong now)
    {
        var mark = shadow!.Mark();
        observingSegment = true;
        bool completed = false;
        try
        {
            try { native?.Feed(bytes, now); }
            catch (Exception error) when (ShadowFailure(error)) { }
            managed!.Feed(bytes);
            completed = !interrupted();
        }
        finally
        {
            observingSegment = false;
            // A stopping handler can interrupt the primary lane before it consumes the segment.
            // Do not turn the speculative suffix into apparent differences or faults.
            if (!completed) shadow.DiscardSince(mark);
            Exception? failure = pendingShadowFailure;
            pendingShadowFailure = null;
            if (completed && failure is not null) ShadowFailure(failure);
        }
        shadow.Compare();
    }

    // Expiring startup changes native expectations without emitting; an empty feed reconciles
    // any deferred unit. The two parsers have independent clocks/deadlines in Shadow mode.
    internal void StartupBackstop()
    {
        if (interrupted()) return;
        ResolveTimeout(isNative: true, forceDeadline: false);
        UpdateTimers(updateManaged: true, updateNative: false);
    }

    internal void Complete()
    {
        managedTimer.Cancel(); nativeTimer.Cancel();
        if (busy) throw new InvalidOperationException("Raw input cannot be completed recursively.");
        busy = true;
        try
        {
            try { native?.Complete(); }
            catch (Exception error) when (ShadowFailure(error)) { }
            managed?.Complete();
            shadow?.Compare(final: true);
        }
        finally { busy = false; }
    }

    private bool ShadowFailure(Exception error)
    {
        if (shadow is null || error is not (IOException or NativeException or ObjectDisposedException)) return false;
        if (observingSegment) { pendingShadowFailure ??= error; return true; }
        shadow!.Fault(error is NativeException nativeError ? $"status {nativeError.Error.Status}" : error.Message);
        nativeTimer.Cancel();
        failedShadowParser ??= native;
        native = null;
        return true;
    }

    private void ResolveTimeout(bool isNative, bool forceDeadline)
    {
        if (interrupted()) return;
        busy = true;
        try
        {
            if (isNative)
            {
                if (native is { } parser)
                {
                    ulong now = owner.NowNanoseconds;
                    try { parser.Feed([], forceDeadline ? Math.Max(now, parser.Deadline) : now); }
                    catch (Exception error) when (ShadowFailure(error)) { }
                }
            }
            else managed?.ExpireEscape();
            shadow?.Compare();
            UpdateTimers(updateManaged: !isNative, updateNative: isNative);
        }
        finally { busy = false; }
    }

    private void UpdateTimers(bool updateManaged, bool updateNative)
    {
        bool stopped = interrupted();
        if (updateManaged)
        {
            managedTimer.Cancel();
            if (!stopped && managed is { NeedsEscapeTimeout: true } && !(managed.AwaitingStartupReply && managed.PendingReply))
                managedTimer.Arm(clock, options.EscapeTimeout, post, () => ResolveTimeout(isNative: false, forceDeadline: false));
        }
        if (updateNative)
        {
            nativeTimer.Cancel();
            if (!stopped && native is { Deadline: > 0 } parser)
            {
                ulong now = owner.NowNanoseconds;
                ulong remaining = parser.Deadline > now ? parser.Deadline - now : 0;
                nativeTimer.Arm(owner.Clock, TimeSpan.FromTicks((long)((remaining + 99) / 100)), post,
                    () => ResolveTimeout(isNative: true, forceDeadline: true));
            }
        }
    }

    internal void ResetMouse() { managed?.ResetMouse(); native?.ResetMouse(); }

    internal void Reset()
    {
        managedTimer.Cancel(); nativeTimer.Cancel();
        managed?.Reset();
        if (managed is not null) { managed.AwaitingStartupReply = false; managed.ExpectedCursorReports = 0; }
        if ((native ?? failedShadowParser) is { } parser)
        {
            bool available = session.AcceptsSceneOperations && session.OutputFailure is null && session.State == SessionState.Open;
            try { parser.Reset(available); }
            catch (Exception error) when (ShadowFailure(error)) { }
        }
        shadow?.Compare(final: true);
    }

    public void Dispose() => Reset();

    private sealed class InputTimer
    {
        private ITimer? timer;
        private long version;

        internal void Cancel() { version++; timer?.Dispose(); timer = null; }

        internal void Arm(TimeProvider clock, TimeSpan delay, Action<Action> post, Action expire)
        {
            long current = version;
            timer = clock.CreateTimer(_ => post(() => { if (current == version) expire(); }), null, delay, Timeout.InfiniteTimeSpan);
        }
    }
}
