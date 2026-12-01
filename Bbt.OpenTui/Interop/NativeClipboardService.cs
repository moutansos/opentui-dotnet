using System.Text;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Interop;

// State only: the timer and owner do not retain the ResourceContext or Session facades.
internal sealed class NativeClipboardService(NativeOwnerState owner, ClipboardOptions options, byte[] seat)
{
    private sealed class Operation(ClipboardOperation kind, CancellationToken token, Action<ClipboardHostResult> complete)
    {
        internal readonly ClipboardOperation Kind = kind;
        internal readonly CancellationToken Token = token;
        internal readonly Action<ClipboardHostResult> Complete = complete;
        internal ot_handle Handle;
        internal bool CancellationSent;
        internal ClipboardHostResult? Result;
    }

    private readonly List<Operation> pending = new(options.MaxConcurrentOperations);
    private Timer? timer;
    private bool created, shuttingDown;
    private int pollPosted, shutdownBackoff;
    internal bool IsCreated => created; // Owner thread only.
    internal int MaxWriteBytes => options.MaxWriteBytes;

    internal unsafe void Start(ClipboardOperation kind, ClipboardSelection selection, byte[] bytes, CancellationToken token,
        Action<ClipboardHostResult> complete)
    {
        owner.VerifyOperation(NativeOperation.Mutation);
        if (token.IsCancellationRequested) { complete(new(ClipboardHostStatus.Cancelled)); return; }
        if (options.TimeoutMilliseconds == 0) { complete(new(ClipboardHostStatus.TimedOut)); return; }
        if (!created)
        {
            fixed (byte* seatName = seat)
                if (Native.ot_clipboard_service_create(owner.Pointer, (uint)options.MaxConcurrentOperations,
                    options.MaxProviderTransfers, seatName, (uint)seat.Length) != 0)
                {
                    complete(Failed("Native clipboard service creation failed."));
                    return;
                }
            created = true;
        }

        Operation operation = new(kind, token, complete);
        ot_handle handle = default;
        byte status;
        fixed (byte* payload = bytes)
            status = kind switch
            {
                ClipboardOperation.Read => Native.ot_clipboard_read_operation_start(owner.Pointer, payload, (uint)bytes.Length,
                    (byte)selection, (uint)options.MaxReadBytes, options.MaxImagePixels, options.MaxConversionBytes, options.TimeoutMilliseconds, &handle),
                ClipboardOperation.Write => Native.ot_clipboard_write_operation_start(owner.Pointer, payload, (uint)bytes.Length,
                    (byte)selection, options.TimeoutMilliseconds, &handle),
                ClipboardOperation.Clear => Native.ot_clipboard_clear_operation_start(owner.Pointer, (byte)selection, options.TimeoutMilliseconds, &handle),
                _ => throw new ArgumentOutOfRangeException(nameof(kind)),
            };
        if (status != OT_CLIPBOARD_START_OK)
        {
            complete(new(status == OT_CLIPBOARD_START_LIMIT_EXCEEDED ? ClipboardHostStatus.LimitExceeded : ClipboardHostStatus.Failed,
                Diagnostic: $"Native clipboard start returned {status}."));
            return;
        }

        operation.Handle = handle;
        pending.Add(operation);
        Schedule(0);
    }

    private void Schedule(int milliseconds)
    {
        // Native deadlines use the platform clock, independent of the Session's injectable frame clock.
        if (timer is null)
        {
            using var flow = ExecutionContext.IsFlowSuppressed() ? default : ExecutionContext.SuppressFlow();
            timer = new Timer(static state => ((NativeClipboardService)state!).PostPoll(), this, Timeout.Infinite, Timeout.Infinite);
        }
        timer.Change(milliseconds, Timeout.Infinite);
    }

    private void PostPoll()
    {
        if (Interlocked.Exchange(ref pollPosted, 1) != 0) return;
        try
        {
            _ = owner.InvokeAsync(NativeOperation.Control, _ =>
            {
                Interlocked.Exchange(ref pollPosted, 0);
                if (!created) return 0;
                if (!shuttingDown) Poll();
                else
                {
                    try { if (AdvanceShutdown()) owner.WakeClose(); }
                    catch (Exception error) { owner.ReportCloseFailure(error); }
                }
                return 0;
            }, control: true, defer: true);
        }
        catch (ObjectDisposedException) { /* A timer callback raced successful Context destruction. */ }
    }

    private unsafe void Poll()
    {
        SendCancellations();
        byte drain = Native.ot_clipboard_service_drain(owner.Pointer);
        if (drain > 1)
        {
            FailPending($"Native clipboard drain returned {drain}.");
            return;
        }
        bool hadOperations = pending.Count != 0;
        PollOperations();
        // Linux still serves selections and outgoing transfers after a successful write.
        // Also run one drain after the last operation retires (e.g. to close idle Wayland).
        if (pending.Count != 0) Schedule(2);
        else if (drain == 1 || hadOperations) Schedule(8);
    }

    private unsafe void SendCancellations()
    {
        foreach (Operation operation in pending)
        {
            if (operation.CancellationSent || !operation.Token.IsCancellationRequested) continue;
            ot_handle handle = operation.Handle;
            uint cancelled = Native.ot_clipboard_operation_cancel(owner.Pointer, &handle);
            operation.CancellationSent = true;
            if (cancelled is not (OT_CLIPBOARD_CANCEL_REQUESTED or OT_CLIPBOARD_CANCEL_ALREADY_TERMINAL))
                operation.Result = Failed($"Native clipboard cancel returned {cancelled}.");
        }
    }

    private unsafe void PollOperations()
    {
        for (int i = 0; i < pending.Count;)
        {
            Operation operation = pending[i];
            ot_handle handle = operation.Handle;
            if (operation.Result is null)
            {
                byte status = Native.ot_clipboard_operation_poll(owner.Pointer, &handle);
                if (status == OT_CLIPBOARD_OPERATION_PENDING) { i++; continue; }
                try { operation.Result = ReadResult(operation.Kind, handle, status); }
                catch (Exception error) { operation.Result = Failed(error.Message); }
            }
            byte destroyed = Native.ot_clipboard_operation_destroy(owner.Pointer, &handle);
            if (destroyed == OT_CLIPBOARD_DESTROY_NOT_READY) { i++; continue; }
            pending.RemoveAt(i);
            operation.Complete(destroyed == OT_CLIPBOARD_DESTROY_DESTROYED
                ? operation.Result.Value : Failed($"Native clipboard operation destroy returned {destroyed}."));
        }
    }

    private static ClipboardHostResult Failed(string diagnostic) => new(ClipboardHostStatus.Failed, Diagnostic: diagnostic);

    private void FailPending(string diagnostic)
    {
        foreach (Operation operation in pending) operation.Complete(Failed(diagnostic));
        // If the service is still live, shutdown takes responsibility for retiring its operations.
        pending.Clear();
    }

    private unsafe ClipboardHostResult ReadResult(ClipboardOperation kind, ot_handle handle, uint status)
    {
        switch (status)
        {
            case OT_CLIPBOARD_OPERATION_EMPTY when kind == ClipboardOperation.Read: return new(ClipboardHostStatus.Empty);
            case OT_CLIPBOARD_OPERATION_WRITTEN when kind == ClipboardOperation.Write: return new(ClipboardHostStatus.Written);
            case OT_CLIPBOARD_OPERATION_CLEARED when kind == ClipboardOperation.Clear: return new(ClipboardHostStatus.Cleared);
            case OT_CLIPBOARD_OPERATION_UNSUPPORTED: return new(ClipboardHostStatus.Unsupported);
            case OT_CLIPBOARD_OPERATION_CANCELLED: return new(ClipboardHostStatus.Cancelled);
            case OT_CLIPBOARD_OPERATION_TIMED_OUT: return new(ClipboardHostStatus.TimedOut);
            case OT_CLIPBOARD_OPERATION_LIMIT_EXCEEDED: return new(ClipboardHostStatus.LimitExceeded);
            case OT_CLIPBOARD_OPERATION_READ when kind == ClipboardOperation.Read:
                byte[] mime = Copy(handle, 255, Native.ot_clipboard_operation_result_mime_length, Native.ot_clipboard_operation_result_mime_copy);
                byte[] data = Copy(handle, (uint)options.MaxReadBytes, Native.ot_clipboard_operation_result_data_length, Native.ot_clipboard_operation_result_data_copy);
                return new(ClipboardHostStatus.Read, new(Encoding.ASCII.GetString(mime), data));
            case OT_CLIPBOARD_OPERATION_FAILED:
                uint code = 0;
                CheckCopy(Native.ot_clipboard_operation_result_error_code(owner.Pointer, &handle, &code));
                byte[] diagnostic = Copy(handle, 4096, Native.ot_clipboard_operation_result_diagnostic_length, Native.ot_clipboard_operation_result_diagnostic_copy);
                return new(ClipboardHostStatus.Failed, NativeErrorCode: code, Diagnostic: Encoding.UTF8.GetString(diagnostic));
            default: return Failed($"Native clipboard {kind} returned unexpected operation status {status}.");
        }
    }

    private unsafe delegate byte ResultLength(ot_context* context, ot_handle* handle, uint* length);
    private unsafe delegate byte ResultCopy(ot_context* context, ot_handle* handle, byte* bytes, uint capacity);

    private unsafe byte[] Copy(ot_handle handle, uint limit, ResultLength getLength, ResultCopy copy)
    {
        uint length = 0;
        CheckCopy(getLength(owner.Pointer, &handle, &length));
        if (length > limit) throw new InvalidDataException("Native clipboard result exceeded its byte limit.");
        byte[] bytes = new byte[length];
        fixed (byte* target = bytes) CheckCopy(copy(owner.Pointer, &handle, target, length));
        return bytes;
    }

    private static void CheckCopy(byte status)
    {
        if (status != OT_CLIPBOARD_COPY_OK) throw new InvalidDataException($"Native clipboard result copy returned {status}.");
    }

    internal static int ShutdownRetryMilliseconds(int turn) => 1 << Math.Clamp(turn, 0, 7);

    // The clipboard timer keeps retiring workers even if an unrelated Session or resource
    // faults a Context close generation. No Context destroy until this service is destroyed.
    internal unsafe bool AdvanceShutdown()
    {
        owner.VerifyOperation(NativeOperation.Control);
        if (!created) return true;
        try
        {
            if (!shuttingDown)
            {
                uint begin = Native.ot_clipboard_service_begin_shutdown(owner.Pointer);
                if (begin is not (OT_CLIPBOARD_SHUTDOWN_PENDING or OT_CLIPBOARD_SHUTDOWN_READY))
                    throw new InvalidDataException($"Native clipboard begin shutdown returned {begin}.");
                shuttingDown = true;
            }
            PollOperations();
            byte readiness = Native.ot_clipboard_service_poll_shutdown(owner.Pointer);
            if (readiness == OT_CLIPBOARD_SHUTDOWN_PENDING) return RetryShutdown();
            if (readiness != OT_CLIPBOARD_SHUTDOWN_READY)
                throw new InvalidDataException($"Native clipboard poll shutdown returned {readiness}.");
            byte destroyed = Native.ot_clipboard_service_destroy(owner.Pointer);
            if (destroyed == OT_CLIPBOARD_DESTROY_NOT_READY) return RetryShutdown();
            if (destroyed != OT_CLIPBOARD_DESTROY_DESTROYED)
                throw new InvalidDataException($"Native clipboard service destroy returned {destroyed}.");
            created = false;
            timer?.Dispose();
            timer = null;
            FailPending("Native clipboard service retired before the operation produced a result.");
            return true;
        }
        catch (Exception error)
        {
            timer?.Change(Timeout.Infinite, Timeout.Infinite);
            FailPending(error.Message);
            throw;
        }
    }

    private bool RetryShutdown()
    {
        Schedule(ShutdownRetryMilliseconds(shutdownBackoff));
        shutdownBackoff = Math.Min(shutdownBackoff + 1, 7);
        return false;
    }
}
