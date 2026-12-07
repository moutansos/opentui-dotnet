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
    private readonly OwnerTimer managedTimer = new(), nativeTimer = new();
    private long managedTimerArmedAt;
    private bool busy, observingSegment;
    private bool expectColor, expectPixels;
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

    internal bool ExpectingKittyImageReply { get; private set; }

    internal void Expect(bool startup, int cursorReports, bool kitty, bool color = false, bool pixels = false, bool kittyImageReply = false)
    {
        bool expiringService = expectColor && !color || expectPixels && !pixels || ExpectingKittyImageReply && !kittyImageReply;
        expectColor = color;
        expectPixels = pixels;
        ExpectingKittyImageReply = kittyImageReply;
        if (managed is not null)
        {
            managed.AwaitingStartupReply = startup;
            managed.AwaitingColorReply = color;
            managed.AwaitingPixelReply = pixels;
            managed.AwaitingKittyImageReply = kittyImageReply;
            managed.ExpectedCursorReports = cursorReports;
            managed.KittyKeyboard = kitty;
        }
        try { if (pendingShadowFailure is null) native?.Expect(startup, cursorReports != 0, kitty, color, pixels, kittyImageReply); }
        catch (Exception error) when (ShadowFailure(error)) { }
        if (expiringService) post(() =>
        {
            managed?.EndStartupDeferral();
            ResolveTimeout(isNative: true);
        });
    }

    internal void Feed(ReadOnlySpan<byte> bytes)
    {
        if (busy) throw new InvalidOperationException("Raw input cannot be fed recursively.");
        busy = true;
        try
        {
            ulong now = native is null ? 0 : owner.NowNanoseconds;
            // An input turn can run ahead of the posted timer callback. Mark an already-due
            // reply prefix before accepting a byte, without changing ordinary Escape order.
            if (!bytes.IsEmpty) SettleDueManagedStartupPrefix();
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
        finally { EndShadowSegment(mark, completed); }
        shadow.Compare();
    }

    private void EndShadowSegment((int Managed, int Native) mark, bool completed)
    {
        observingSegment = false;
        // A stopping handler can interrupt primary delivery, including recovered input at EOF.
        // Do not turn the speculative suffix into apparent differences or faults.
        if (!completed) shadow!.DiscardSince(mark);
        Exception? failure = pendingShadowFailure;
        pendingShadowFailure = null;
        if (completed && failure is not null) ShadowFailure(failure);
    }

    // Runs on the owner before clearing startup expectations or accepting a fresh byte.
    // OnEscapeTimeout only marks deferral under this guard; it cannot call input handlers.
    internal void SettleDueManagedStartupPrefix()
    {
        if (managed is { WaitingForReplyTimeout: true } && ManagedEscapeRemaining() <= TimeSpan.Zero)
            managed.OnEscapeTimeout();
    }

    // Expiring startup changes native expectations without emitting; an empty feed reconciles
    // any deferred unit. The two parsers have independent clocks/deadlines in Shadow mode.
    internal void StartupBackstop()
    {
        if (interrupted()) return;
        ResolveTimeout(isNative: true);
        managed?.EndStartupDeferral();
        // A prefix that wasn't due (or an ordinary Escape) keeps its original timer/deadline.
        if (managed is not { NeedsEscapeTimer: true }) managedTimer.Cancel();
    }

    internal void Complete()
    {
        managedTimer.Cancel(); nativeTimer.Cancel();
        if (busy) throw new InvalidOperationException("Raw input cannot be completed recursively.");
        busy = true;
        try
        {
            if (shadow is null)
            {
                native?.Complete();
                managed?.Complete();
                return;
            }
            var mark = shadow.Mark();
            observingSegment = true;
            bool completed = false;
            try
            {
                try { native?.Complete(); }
                catch (Exception error) when (ShadowFailure(error)) { }
                managed!.Complete();
                completed = !interrupted();
            }
            finally { EndShadowSegment(mark, completed); }
            shadow.Compare(final: true);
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

    private void ResolveTimeout(bool isNative)
    {
        if (interrupted()) return;
        busy = true;
        try
        {
            if (isNative)
            {
                if (native is { } parser)
                {
                    // A timer is only a wakeup. A future timestamp would survive parser reset
                    // in the native Session and reject real input from a subsequent host.
                    try { parser.Feed([], owner.NowNanoseconds); }
                    catch (Exception error) when (ShadowFailure(error)) { }
                }
            }
            else if (managed is { NeedsEscapeTimer: true })
            {
                TimeSpan remaining = ManagedEscapeRemaining();
                if (remaining > TimeSpan.Zero)
                {
                    // Waking is not expiry. Keep the original start timestamp so another
                    // input turn still sees the same deadline, and invalidate this wakeup.
                    managedTimer.Cancel();
                    ArmManagedTimer(remaining);
                    return;
                }
                managed.OnEscapeTimeout();
            }
            shadow?.Compare();
            UpdateTimers(updateManaged: !isNative, updateNative: isNative);
        }
        finally { busy = false; }
    }

    private TimeSpan ManagedEscapeRemaining() => options.EscapeTimeout - clock.GetElapsedTime(managedTimerArmedAt);

    private void ArmManagedTimer(TimeSpan remaining) => managedTimer.Arm(clock,
        TimeSpan.FromMilliseconds(Math.Ceiling(remaining.TotalMilliseconds)), post, () => ResolveTimeout(isNative: false));

    private void UpdateTimers(bool updateManaged, bool updateNative)
    {
        bool stopped = interrupted();
        if (updateManaged)
        {
            managedTimer.Cancel();
            if (!stopped && managed is { NeedsEscapeTimer: true })
            {
                managedTimerArmedAt = clock.GetTimestamp();
                ArmManagedTimer(options.EscapeTimeout);
            }
        }
        if (updateNative)
        {
            nativeTimer.Cancel();
            if (!stopped && native is { Deadline: > 0 } parser)
            {
                ulong now = owner.NowNanoseconds;
                ulong remaining = parser.Deadline > now ? parser.Deadline - now : 0;
                // System.Threading.Timer truncates fractional milliseconds. A positive
                // residual must never schedule an immediate wakeup loop on an early callback.
                const ulong nanosPerMillisecond = 1_000_000;
                ulong milliseconds = remaining / nanosPerMillisecond + (remaining % nanosPerMillisecond == 0 ? 0UL : 1UL);
                nativeTimer.Arm(owner.Clock, TimeSpan.FromMilliseconds((long)milliseconds), post,
                    () => ResolveTimeout(isNative: true));
            }
        }
    }

    internal void ResetMouse() { managed?.ResetMouse(); native?.ResetMouse(); }

    internal void Reset()
    {
        managedTimer.Cancel(); nativeTimer.Cancel();
        managed?.Reset();
        expectColor = expectPixels = ExpectingKittyImageReply = false;
        if (managed is not null)
        {
            managed.AwaitingStartupReply = managed.AwaitingColorReply = managed.AwaitingPixelReply = false;
            managed.AwaitingKittyImageReply = false;
            managed.ExpectedCursorReports = 0;
        }
        if ((native ?? failedShadowParser) is { } parser)
        {
            bool available = session.AcceptsSceneOperations && session.OutputFailure is null && session.State == SessionState.Open;
            try { parser.Reset(available); }
            catch (Exception error) when (ShadowFailure(error)) { }
        }
        shadow?.Compare(final: true);
    }

    public void Dispose() => Reset();
}

internal sealed class OwnerTimer
{
    private ITimer? timer;
    private long version;
    internal bool IsArmed => timer is not null;

    internal void Cancel()
    {
        version++;
        ITimer? old = timer;
        timer = null;
        old?.Dispose();
    }

    internal void Arm(TimeProvider clock, TimeSpan delay, Action<Action> post, Action expire)
    {
        Cancel();
        long current = version;
        timer = clock.CreateTimer(_ => post(() => { if (current == version) expire(); }), null, delay, Timeout.InfiniteTimeSpan);
    }
}
