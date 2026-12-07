using Bbt.OpenTui.Interop;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Rendering;

internal sealed partial class NativeSessionState
{
    private const ulong KittyPollIntervalNanoseconds = 1_000_000_000;
    private KittyImageTransport kittyMode;
    private bool kittyProbeDeferred;
    private ITimer? kittyPollTimer;
    private ulong? kittyPollDeadline;
    internal bool AwaitingKittyImageReply { get; private set; }
    internal ulong ImageDemandVersion { get; private set; }
    internal uint ImageUploadsPending { get; private set; }

    internal unsafe KittyImageTransportStatus GetKittyImageTransport()
    {
        ot_handle value = handle;
        ot_session_kitty_image_transport status = ot_session_kitty_image_transport.Init();
        owner.Check(Native.ot_session_get_kitty_image_transport(owner.Pointer, &value, &status), "ot_session_get_kitty_image_transport", value);
        return new((KittyImageTransport)status.requested, (KittyImageEncoding)status.effective, (KittyFileState)status.file_state,
            (KittyImageFallback)status.fallback, status.pending_files, status.pending_bytes);
    }

    internal unsafe void SetKittyImageTransport(KittyImageTransport mode)
    {
        // The native setter can consume an expiry's retry while trying to start a probe.
        // The deferred probe already gets its own idle turn; reassigning a mode is a no-op.
        if (kittyMode == mode) return;
        bool leavingFileMode = kittyMode == KittyImageTransport.File;
        ot_handle value = handle;
        owner.Check(Native.ot_session_set_kitty_image_transport(owner.Pointer, &value, (uint)mode), "ot_session_set_kitty_image_transport", value);
        kittyMode = mode;
        if (mode == KittyImageTransport.File)
        {
            KittyImageTransportStatus status = GetKittyImageTransport();
            kittyProbeDeferred = status.FileState == KittyFileState.Disabled;
            if (status.FileState == KittyFileState.Probing && kittyPollDeadline is null) ScheduleOutputWork();
            else if (kittyProbeDeferred && Terminal() == TerminalState.Active) Schedule();
            WatchKittyFiles(status);
        }
        else
        {
            kittyProbeDeferred = false;
            // A commit can create a file before the first output pump observes it. Capture
            // that pending work here even though later commits will use an inline mode.
            if (leavingFileMode) WatchKittyFiles();
        }
        RequestImageFrame();
    }

    private unsafe void StartDeferredKittyProbe()
    {
        // Native set can silently skip a probe under ordinary output pressure. Try once
        // at an active, idle boundary, also covering file mode selected before setup.
        kittyProbeDeferred = false;
        ot_handle value = handle;
        owner.Check(Native.ot_session_start_kitty_file_probe(owner.Pointer, &value), "ot_session_start_kitty_file_probe", value);
        KittyImageTransportStatus status = GetKittyImageTransport();
        if (status.FileState == KittyFileState.Probing) ScheduleOutputWork();
        WatchKittyFiles(status);
    }

    internal unsafe KittyImageReply ProcessKittyImageReply(ReadOnlySpan<byte> response)
    {
        ot_handle value = handle;
        uint result = 0;
        fixed (byte* bytes = response)
            owner.Check(Native.ot_session_process_kitty_image_reply(owner.Pointer, &value, bytes, (uint)response.Length, &result),
                "ot_session_process_kitty_image_reply", value);
        if (result == (uint)KittyImageReply.Retransmit) RequestImageFrame();
        if (result != 0 && ObserveKittyFiles() == 0) StopKittyPoll();
        return (KittyImageReply)result;
    }

    internal unsafe void CancelKittyImageTransport()
    {
        ot_handle value = handle;
        owner.Check(Native.ot_session_cancel_kitty_image_transport(owner.Pointer, &value, 0), "ot_session_cancel_kitty_image_transport", value);
        kittyProbeDeferred = false;
        if (ObserveKittyFiles() == 0) StopKittyPoll();
        RequestImageFrame();
    }

    private void RequestImageFrame()
    {
        ImageDemandVersion++;
        OutputChanged(); // Post through the existing weak host observer; no application callbacks here.
    }

    private void WatchKittyFiles(KittyImageTransportStatus? observed = null)
    {
        if (kittyPollDeadline is null && (observed ?? GetKittyImageTransport()).PendingFiles != 0)
            PollKittyFiles();
    }

    private uint ObserveKittyFiles()
    {
        KittyImageTransportStatus status = GetKittyImageTransport();
        ExpectKittyImageReply(status.PendingFiles != 0 && status.FileState is KittyFileState.Probing or KittyFileState.Ready);
        return status.PendingFiles;
    }

    private void ExpectKittyImageReply(bool awaiting)
    {
        if (AwaitingKittyImageReply == awaiting) return;
        AwaitingKittyImageReply = awaiting;
        OutputChanged();
    }

    private unsafe void PollKittyFiles()
    {
        ot_handle value = handle;
        ulong now = owner.NowNanoseconds;
        uint retry = 0;
        owner.Check(Native.ot_session_poll_kitty_image_transport(owner.Pointer, &value, now, &retry),
            "ot_session_poll_kitty_image_transport", value);
        if (retry != 0) RequestImageFrame();
        if (ObserveKittyFiles() == 0)
        {
            StopKittyPoll();
            return;
        }
        kittyPollDeadline = now + Math.Min(ulong.MaxValue - now, KittyPollIntervalNanoseconds);
        kittyPollTimer ??= owner.Clock.CreateTimer(static value => ((NativeSessionState)value!).QueueKittyPoll(), this,
            Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        kittyPollTimer.Change(UntilPumpDeadline(kittyPollDeadline.Value), Timeout.InfiniteTimeSpan);
    }

    private void QueueKittyPoll()
    {
        try
        {
            _ = ObserveTurnAsync(owner.InvokeAsync(NativeOperation.Control, _ =>
            {
                if (destroyed || closing || failure is not null || kittyPollDeadline is not { } deadline) return 0;
                try
                {
                    if (owner.NowNanoseconds >= deadline) PollKittyFiles();
                    else kittyPollTimer!.Change(UntilPumpDeadline(deadline), Timeout.InfiniteTimeSpan);
                }
                catch (Exception error) { Fail(error); throw; }
                return 0;
            }, control: true, defer: true));
        }
        catch (ObjectDisposedException) { }
    }

    private void StopKittyPoll()
    {
        kittyPollDeadline = null;
        kittyPollTimer?.Dispose();
        kittyPollTimer = null;
        ExpectKittyImageReply(false);
    }
}
