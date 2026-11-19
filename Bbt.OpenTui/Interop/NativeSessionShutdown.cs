using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Interop;

internal readonly record struct NativeShutdownTurn(bool Again = false, TimeSpan? Delay = null);

// Implementations contain only independent state: no facade, registration or user I/O.
internal interface INativeSessionDriver
{
    bool HasOutstandingTransport { get; }
    void CloseRequested();
    void NativeDestroyed();
    void FlushSceneProperties();
}

/// <summary>State-only shutdown participant for #88, NOT a Session transport. Future Session state
/// must update copied-output/restoration observations on the owner and signal WakeClose after ACKs.
/// Close requests restoration; cancel is an explicit transport-loss decision and never means restored.
/// Drop-output does not complete a copied prefix, release a lease, or bypass restoration.</summary>
internal sealed class NativeSessionShutdown(ot_handle handle, uint workBudget = 8)
{
    private bool closeRequested, destroyed, pumped;
    private ulong lastNow;
    internal bool CopiedOutputPending { get; set; }
    internal bool TerminalNeedsRestoration { get; set; }
    private uint pumpStatus;
    private TaskCompletionSource progress = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task NextProgress => progress.Task;
    internal uint PumpStatus => pumpStatus;
    internal bool RestorationCompleted { get; private set; }
    internal bool Cancelled { get; private set; }
    private bool transportFailed;
    internal INativeSessionDriver? Driver { get; set; }
    internal bool HasOutstandingTransport => Driver?.HasOutstandingTransport == true;
    internal void ObservePump(uint status) => pumpStatus = status;
    internal bool Matches(ot_handle value) => handle.context_id == value.context_id && handle.slot == value.slot && handle.generation == value.generation;
    internal void MarkDestroyed()
    {
        if (destroyed) return;
        destroyed = true;
        INativeSessionDriver? retired = Driver;
        Driver = null; // A long-lived Context must not retain retired driver state/captures/tasks.
        retired?.NativeDestroyed();
        progress.TrySetResult();
    }

    internal NativeShutdownTurn Advance(NativeOwnerState owner, ulong now)
    {
        owner.VerifyOperation(NativeOperation.Control);
        TaskCompletionSource previous = progress;
        progress = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try { return AdvanceCore(owner, now); }
        finally { previous.TrySetResult(); }
    }

    private unsafe NativeShutdownTurn AdvanceCore(NativeOwnerState owner, ulong now)
    {
        if (workBudget == 0) throw new ArgumentOutOfRangeException(nameof(workBudget));
        if (destroyed) return default;
        if (Driver is not null)
        {
            // The production Session has exactly one pump scheduler/timer. The raw seam below
            // remains unchanged for owners without a transport driver (including #85 tests).
            Driver.CloseRequested();
            return default;
        }
        if (pumped && now < lastNow) throw new InvalidOperationException("Session pump time cannot go backwards.");
        ot_handle value = handle;
        uint current = 0;
        owner.Check(Native.ot_session_get_state(owner.Pointer, &value, &current), "ot_session_get_state", value);
        if (current == OT_SESSION_CANCELLED_STATE)
        {
            Cancelled = true; CopiedOutputPending = false;
            if (HasOutstandingTransport) return default;
            // The caller explicitly cancelled on transport loss. Do not claim restoration or release leases.
            owner.Check(Native.ot_session_destroy(owner.Pointer, &value), "ot_session_destroy cancelled", value);
            owner.RetireSession(value); MarkDestroyed();
            return default;
        }
        transportFailed = current == OT_SESSION_FAILED;
        if (!closeRequested)
        {
            owner.Check(Native.ot_session_close(owner.Pointer, &value), "ot_session_close", value);
            closeRequested = true;
        }
        ot_session_pump_result result = ot_session_pump_result.Init();
        owner.Check(Native.ot_session_pump(owner.Pointer, &value, now, workBudget, &result), "ot_session_pump", value);
        lastNow = now; pumped = true; pumpStatus = result.status;
        switch (result.status)
        {
            case OT_PUMP_AGAIN: return new(Again: true);
            case OT_PUMP_WAIT_UNTIL:
                ulong delta = result.deadline_ns > now ? result.deadline_ns - now : 0;
                return new(Delay: TimeSpan.FromTicks(checked((long)(delta / 100 + (delta % 100 == 0 ? 0UL : 1UL)))));
            case OT_PUMP_CLOSED:
                if (HasOutstandingTransport) return default;
                uint lifecycle = 0;
                owner.Check(Native.ot_session_get_state(owner.Pointer, &value, &lifecycle), "ot_session_get_state", value);
                Cancelled = lifecycle == OT_SESSION_CANCELLED_STATE;
                RestorationCompleted |= TerminalNeedsRestoration && lifecycle == OT_SESSION_CLOSED_STATE;
                if (RestorationCompleted) TerminalNeedsRestoration = false;
                owner.Check(Native.ot_session_destroy(owner.Pointer, &value), "ot_session_destroy", value);
                owner.RetireSession(value);
                MarkDestroyed();
                return default;
            case OT_PUMP_OUTPUT_PENDING:
            case OT_PUMP_IDLE: return default;
            default: throw new InvalidDataException("Unknown native pump status " + result.status);
        }
    }

    internal void Describe(List<NativeContextBlocker> blockers)
    {
        if (destroyed) return;
        NativeResourceIdentity identity = new(handle.context_id, handle.slot, handle.generation);
        if (HasOutstandingTransport) blockers.Add(new("Accepted host transport work has not settled", identity));
        if (CopiedOutputPending) blockers.Add(new("Unacknowledged copied output prefix", identity));
        if (pumpStatus == OT_PUMP_OUTPUT_PENDING) blockers.Add(new("Session awaits output delivery", identity));
        if (TerminalNeedsRestoration) blockers.Add(new("Terminal restoration not completed", identity));
        if (transportFailed) blockers.Add(new("Failed transport requires an explicit host cancellation decision", identity));
    }
}
