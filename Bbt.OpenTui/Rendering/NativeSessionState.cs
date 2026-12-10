using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Bbt.OpenTui.Interop;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Rendering;

internal enum SplitCommand : uint { Reset = 0, Synchronize = 1, OutputOffset = 2, RenderOffset = 3, Transition = 4, ClearTransition = 5 }

// The owner and timer may retain this independent state, NEVER a public facade, registration,
// ResourceContext, Stream or application writer. Only accepted in-flight I/O retains its transport.
internal sealed partial class NativeSessionState : INativeSessionDriver, IClipboardTerminalPath
{
    private readonly NativeOwnerState owner;
    private readonly ot_handle handle;
    private readonly WeakReference<SessionOutput> output;
    private readonly SessionOptions options;
    private readonly bool windowsConsole;
    private readonly NativeSessionShutdown shutdown;
    internal ScenePropertyStream Properties { get; }
    private ot_handle root;
    private ITimer? timer;
    private ulong? lifecyclePumpDeadline;
    private int scheduled;
    private int abandoned;
    private volatile bool destroyed;
    private bool closing, inFlight, hostTerminal, detached, postedStdout, cancelAfterPost, tryPostedStdout;
    private uint storageEpoch;
    private long postedSince;
    private ulong activeFrame;
    private CellFrame? presented, candidate;
    private ulong candidateEndpoint;
    private TaskCompletionSource<CellFrame?>? presentation;
    private TaskCompletionSource? closeCompletion;
    private TaskCompletionSource? outputIdleCompletion;
    private readonly TaskCompletionSource terminalReady = NewCompletion();
    private SessionState lastState;
    private TerminalState lastTerminal;
    private volatile Exception? failure;
    private WeakReference<Action>? outputObserver;
    internal ulong DeliveryVersion { get; private set; }
    internal bool OutputIdle { get; private set; } // A checked IDLE sample, invalidated by new output work.
    internal Exception? OutputFailure => failure;
    internal void ObserveOutput(Action? observer)
    {
        owner.VerifyOperation(NativeOperation.Control);
        outputObserver = observer is null ? null : new(observer);
    }
    private void OutputChanged()
    {
        // This observer only posts a host turn. Application events never run in the pump.
        if (outputObserver?.TryGetTarget(out Action? observer) == true) observer();
    }
    internal SessionPumpResult LastPump { get; private set; }
    internal long PumpTurns { get; private set; }
    internal WidthMethod WidthMethod { get; private set; }
    internal bool IsDestroyed => destroyed;
    internal TerminalState RetiredTerminalState => lastTerminal; // Read only after acquiring IsDestroyed.
    internal bool AcceptsSceneOperations => !closing && !destroyed;
    internal bool TransportCancellationPending => cancelAfterPost;
    internal bool HasRetainedFrame => activeFrame != 0;
    internal uint StorageEpoch => storageEpoch; // Owner only.
    // Owner-only observation for the manual-clock harness, not another pump or timer.
    internal TimeSpan? LifecyclePumpDelay => lifecyclePumpDeadline is { } deadline ? UntilPumpDeadline(deadline) : null;
    internal (bool Pending, bool InFlight, TimeSpan? PumpDelay, SessionPumpStatus LastPump, Exception? Failure) OutputWork
    {
        get
        {
            owner.VerifyOwner();
            // WAIT_UNTIL is returned only with an empty native output queue. Its deadline
            // is work but not pressure. New output also queues a turn to refresh this sample.
            TimeSpan? delay = LifecyclePumpDelay;
            // Failed output cannot be unblocked by a writer notification. A copied write/flush,
            // however, still owns its transport fence until the worker settles on the owner.
            return (!destroyed && (HasOutstandingTransport || (failure is null && !OutputIdle && delay is null)),
                HasOutstandingTransport, delay, LastPump.Status, failure);
        }
    }
    internal Task TerminalReady => terminalReady.Task;
    public bool HasOutstandingTransport => inFlight || postedStdout;
    private static TaskCompletionSource NewCompletion() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal NativeSessionState(NativeOwnerState owner, ot_handle handle, SessionOutput output, SessionOptions options, bool windowsConsole)
    {
        this.owner = owner; this.handle = handle; this.output = new(output); this.options = options;
        this.windowsConsole = windowsConsole;
        tryPostedStdout = output.UsePostedStdout;
        shutdown = new(handle, options.WorkBudget) { Driver = this };
        Properties = new(owner);
    }

    internal unsafe void Attach(int width, int height, SessionRendererOptions renderer, byte[]? environment, uint entryCount)
    {
        ot_handle session = handle;
        if (environment is null)
        {
            ot_session_renderer_options attach = ot_session_renderer_options.Init();
            attach.width = (uint)width; attach.height = (uint)height; attach.remote = renderer.Remote ? 1u : 0;
            owner.Check(Native.ot_session_attach_renderer(owner.Pointer, &session, &attach), "ot_session_attach_renderer", session);
        }
        else
        {
            ot_session_renderer_env_options attach = ot_session_renderer_env_options.Init();
            attach.width = (uint)width; attach.height = (uint)height; attach.remote_mode = (uint)renderer.RemoteMode;
            attach.entry_count = entryCount; attach.byte_count = (uint)environment.Length;
            fixed (byte* bytes = environment)
                owner.Check(Native.ot_session_attach_renderer_with_env(owner.Pointer, &session, &attach, bytes), "ot_session_attach_renderer_with_env", session);
        }
        // One canonical real root, created BEFORE any other node. #89 will attach managed identity
        // to this scene, not allocate another Session/root or retain a managed paint/layout engine.
        ot_handle rootValue = default;
        owner.Check(Native.ot_scene_create_node(owner.Pointer, &session, OT_SCENE_ROOT, 1, &rootValue), "ot_scene_create_node root", session);
        root = rootValue;
        owner.Register(root, NativeResourceKind.SceneNode, owningSession: session);
        WidthMethod = (WidthMethod)Capabilities().UnicodeWidthMethod;
        if (renderer.KittyImageTransport != KittyImageTransport.Raw) SetKittyImageTransport(renderer.KittyImageTransport);
        owner.RegisterSession(shutdown);
        OutputIdle = true; // Fresh attachment admits no output or lifecycle work.
    }

    internal void Verify(bool ordinary = true)
    {
        owner.VerifyOperation(ordinary ? NativeOperation.Mutation : NativeOperation.Control);
        ObjectDisposedException.ThrowIf(destroyed || (ordinary && closing), typeof(NativeSession));
    }

    internal T WithHandle<T>(Func<NativeOwnerState, ot_handle, T> action)
    { Verify(); return action(owner, handle); }

    internal unsafe ot_input_drain FeedInput(ReadOnlySpan<byte> bytes, ulong now, ot_input_event[] records, byte[] payload)
    {
        Verify();
        ot_handle value = handle;
        ot_input_drain drain = ot_input_drain.Init();
        fixed (byte* input = bytes, data = payload)
        fixed (ot_input_event* events = records)
            owner.Check(Native.ot_session_input_feed(owner.Pointer, &value, input, (uint)bytes.Length, now,
                events, (uint)records.Length, data, (uint)payload.Length, &drain), "ot_session_input_feed", value);
        return drain;
    }
    internal T WithScene<T>(Func<NativeOwnerState, ot_handle, ot_handle, T> action, NativeOperation operation)
    {
        owner.VerifyOperation(operation);
        ObjectDisposedException.ThrowIf(!AcceptsSceneOperations, typeof(NativeSession));
        return action(owner, handle, root);
    }

    public void FlushSceneProperties()
    {
        // The checked native Session may fail before the managed pump/close flags notice (e.g.
        // negative output completion). Only open Sessions admit scene mutation. Keep their
        // queued writes until regular disposal; never turn a sibling's transport loss into a
        // property fault. A native state-query error still propagates through Check.
        if (closing || destroyed || !Properties.HasPending) return;
        SessionState state = State();
        switch (state)
        {
            case SessionState.Open: Properties.Flush(); break;
            case SessionState.Closing or SessionState.Closed or SessionState.Failed or SessionState.Cancelled: break;
            default: throw new InvalidDataException($"Unknown native Session state {state}.");
        }
    }

    internal unsafe void MeasureScene()
    {
        Verify();
        ot_handle session = handle, node = root;
        owner.FlushSceneProperties();
        CheckAfterMeasurement(Native.ot_scene_measure_layout(owner.Pointer, &session, &node), "ot_scene_measure_layout", node);
    }

    private void CheckAfterMeasurement(int status, string operation, ot_handle resource)
    {
        // Capture the checked status before cleanup or querying the Context again; drain errors
        // here even when inside another owner boundary that observes the operation's failure.
        if (status != OT_OK)
        {
            NativeException native = owner.Error(status, operation, resource);
            try { owner.ThrowCallbackErrors(); }
            catch (Exception callback) { throw new AggregateException(native, callback); }
            throw native;
        }
        owner.ThrowCallbackErrors();
    }

    internal unsafe SessionState State()
    {
        owner.VerifyOperation(NativeOperation.Control);
        if (destroyed) return lastState;
        Verify(false); ot_handle value = handle; uint state = 0;
        owner.Check(Native.ot_session_get_state(owner.Pointer, &value, &state), "ot_session_get_state", value);
        return lastState = (SessionState)state;
    }
    internal unsafe TerminalState Terminal()
    {
        owner.VerifyOperation(NativeOperation.Control);
        if (destroyed) return lastTerminal;
        Verify(false); ot_handle value = handle; uint state = 0;
        owner.Check(Native.ot_session_get_terminal_state(owner.Pointer, &value, &state), "ot_session_get_terminal_state", value);
        return lastTerminal = (TerminalState)state;
    }
    internal unsafe RendererState RendererState()
    {
        Verify(false); ot_handle value = handle; ot_session_renderer_state state = ot_session_renderer_state.Init();
        owner.Check(Native.ot_session_get_renderer_state(owner.Pointer, &value, &state), "ot_session_get_renderer_state", value);
        return new(checked((int)state.width), checked((int)state.height), state.frame_count, state.frame_pending != 0,
            state.image_uploads_pending, state.dropped_frames, state.dropped_frame_bytes);
    }
    private unsafe ot_session_capabilities ReadCapabilities()
    {
        Verify(false); ot_handle value = handle; ot_session_capabilities caps = ot_session_capabilities.Init();
        owner.Check(Native.ot_session_get_capabilities(owner.Pointer, &value, &caps), "ot_session_get_capabilities", value);
        return caps;
    }

    internal unsafe TerminalCapabilities Capabilities()
    {
        ot_session_capabilities caps = ReadCapabilities();
        if (caps.term_name_len > 64 || caps.term_version_len > 32 || caps.width_method > 3)
            throw new InvalidDataException("Native capability snapshot has invalid bounds.");
        return new((caps.flags & OT_CAP_RGB) != 0, (caps.flags & OT_CAP_ANSI256) != 0, (caps.flags & OT_CAP_HYPERLINKS) != 0,
            checked((byte)caps.width_method), Encoding.UTF8.GetString(caps.term_name, checked((int)caps.term_name_len)),
            Encoding.UTF8.GetString(caps.term_version, checked((int)caps.term_version_len)))
        {
            Flags = caps.flags, Multiplexer = caps.multiplexer, ImageProtocol = caps.image_protocol, Osc52Support = caps.osc52_support,
            KittyKeyboardFlags = caps.kitty_keyboard_flags, KittyKeyboard = (caps.flags & OT_CAP_KITTY_KEYBOARD) != 0,
            KittyGraphics = (caps.flags & OT_CAP_KITTY_GRAPHICS) != 0, Sixel = (caps.flags & OT_CAP_SIXEL) != 0,
            SgrPixels = (caps.flags & OT_CAP_SGR_PIXELS) != 0, FocusTracking = (caps.flags & OT_CAP_FOCUS_TRACKING) != 0,
            BracketedPaste = (caps.flags & OT_CAP_BRACKETED_PASTE) != 0, SynchronizedOutput = (caps.flags & OT_CAP_SYNC) != 0,
            ColorSchemeUpdates = (caps.flags & OT_CAP_COLOR_SCHEME_UPDATES) != 0, ExplicitWidth = (caps.flags & OT_CAP_EXPLICIT_WIDTH) != 0,
            Osc52 = (caps.flags & OT_CAP_OSC52) != 0, Notifications = (caps.flags & OT_CAP_NOTIFICATIONS) != 0,
            ProgramStatus = (caps.flags & OT_CAP_PROGRAM_STATUS) != 0,
            Remote = (caps.flags & OT_CAP_REMOTE) != 0, FromXtVersion = caps.term_from_xtversion != 0
        };
    }

    internal unsafe void Resize(int width, int height)
    {
        Verify(); ot_handle value = handle;
        RendererState before = RendererState();
        owner.Check(Native.ot_session_resize_renderer(owner.Pointer, &value, (uint)width, (uint)height), "ot_session_resize_renderer", value);
        if (before.Width != width || before.Height != height) storageEpoch++;
    }
    internal void ClaimHostTerminal()
    {
        Verify();
        hostTerminal = true;
    }
    internal void MarkDetached() { Verify(); detached = true; }
    internal unsafe void SetScreen(bool alternate, int width, int height, byte[]? trailing)
    {
        Verify(); ot_handle value = handle;
        RendererState before = RendererState();
        fixed (byte* bytes = trailing)
            owner.Check(Native.ot_session_set_screen(owner.Pointer, &value, alternate ? 1u : 0, (uint)width, (uint)height,
                bytes, (uint)(trailing?.Length ?? 0)), "ot_session_set_screen", value);
        if (before.Width != width || before.Height != height) storageEpoch++;
        ScheduleOutputWork();
    }

    internal unsafe uint ControlSplit(SplitCommand command, uint first = 0, uint second = 0, uint third = 0,
        uint fourth = 0, uint fifth = 0, uint sixth = 0)
    {
        Verify();
        ot_handle value = handle;
        ot_split_control options = ot_split_control.Init();
        options.command = (uint)command;
        options.arguments[0] = first;
        options.arguments[1] = second;
        options.arguments[2] = third;
        options.arguments[3] = fourth;
        options.arguments[4] = fifth;
        options.arguments[5] = sixth;
        uint offset = 0;
        owner.Check(Native.ot_session_split_control(owner.Pointer, &value, &options, &offset), "ot_session_split_control", value);
        return offset;
    }

    internal unsafe void SynchronizeDetached(ot_handle parent)
    {
        Verify();
        ot_handle value = handle;
        owner.Check(Native.ot_session_sync_detached(owner.Pointer, &value, &parent), "ot_session_sync_detached", value);
        WidthMethod = (WidthMethod)Capabilities().UnicodeWidthMethod;
    }
    internal unsafe void Setup(TerminalOptions flags, uint kittyFlags, bool fromHost = false)
    {
        Verify();
        if (detached) throw new InvalidOperationException("A detached scrollback Session cannot set up a terminal.");
        if (hostTerminal && !fromHost) throw new InvalidOperationException("CliRenderer owns terminal setup for this Session.");
        if (tryPostedStdout) tryPostedStdout = SessionOutput.CanPostHostedStdout();
        ot_handle value = handle; ot_session_terminal_options setup = ot_session_terminal_options.Init();
        setup.flags = (uint)flags; setup.kitty_keyboard_flags = kittyFlags;
        owner.Check(Native.ot_session_setup_terminal(owner.Pointer, &value, &setup), "ot_session_setup_terminal", value);
        shutdown.TerminalNeedsRestoration = true;
        ScheduleOutputWork();
    }
    internal unsafe void ChangeTerminal(bool resume)
    {
        Verify(); ot_handle value = handle;
        owner.Check(resume ? Native.ot_session_resume(owner.Pointer, &value) : Native.ot_session_suspend(owner.Pointer, &value),
            resume ? "ot_session_resume" : "ot_session_suspend", value);
        if (!resume) StopKittyPoll(); // Suspend revokes file transport in native.
        shutdown.TerminalNeedsRestoration = true;
        ScheduleOutputWork();
    }
    internal unsafe void Control(uint kind, uint argument, ReadOnlySpan<byte> bytes)
    {
        Verify(); ot_handle value = handle; ot_session_control_options control = ot_session_control_options.Init();
        control.kind = kind; control.argument = argument;
        fixed (byte* payload = bytes)
            owner.Check(Native.ot_session_control(owner.Pointer, &value, &control, payload, (uint)bytes.Length), "ot_session_control", value);
        // Cursor commands only change native intent; the frame encoder emits the bytes.
        if (kind == OT_CONTROL_CURSOR) return;
        WidthMethod = (WidthMethod)Capabilities().UnicodeWidthMethod;
        ScheduleOutputWork();
    }

    internal void TerminalControl(uint kind, ReadOnlySpan<byte> bytes)
    {
        Verify();
        if (Terminal() == TerminalState.Uninitialized) return;
        Control(kind, 0, bytes);
    }

    private bool SupportsTerminalControl(uint capability) =>
        Terminal() == TerminalState.Active && (ReadCapabilities().flags & capability) != 0;

    bool IClipboardTerminalPath.ClipboardIsRemote => (ReadCapabilities().flags & OT_CAP_REMOTE) != 0;

    unsafe ClipboardTerminalResult IClipboardTerminalPath.WriteClipboard(ClipboardSelection selection, byte[] bytes)
    {
        owner.VerifyOperation(NativeOperation.Mutation);
        if (destroyed || closing || State() != SessionState.Open || Terminal() != TerminalState.Active)
            return new(ClipboardTerminalStatus.Inactive);
        // ABI 2 itself can emit optimistically; this service requires a positive Ms capability.
        const uint supported = 1; // ot_session_capabilities.osc52_support, distinct from heuristic flags.
        if (ReadCapabilities().osc52_support != supported) return new(ClipboardTerminalStatus.Unsupported);
        ot_handle value = handle;
        uint written = 0;
        fixed (byte* payload = bytes)
            owner.Check(Native.ot_session_clipboard(owner.Pointer, &value, (uint)selection,
                payload, (uint)bytes.Length, &written), "ot_session_clipboard", value);
        if (written == 0) return new(ClipboardTerminalStatus.Rejected);
        ScheduleOutputWork();
        return new(ClipboardTerminalStatus.Accepted);
    }

    internal unsafe bool TriggerNotification(string message, string? title)
    {
        Verify();
        if (!SupportsTerminalControl(OT_CAP_NOTIFICATIONS)) return false;
        title ??= "";
        if (message.Length > OT_SESSION_CONTROL_PACKET_BYTES || title.Length > OT_SESSION_CONTROL_PACKET_BYTES - message.Length)
            return false;
        UTF8Encoding utf8 = TerminalControlEncoding.Utf8;
        byte[] body, heading;
        try
        {
            if (utf8.GetByteCount(message) + utf8.GetByteCount(title) > OT_SESSION_CONTROL_PACKET_BYTES) return false;
            body = utf8.GetBytes(message);
            heading = utf8.GetBytes(title);
        }
        catch (EncoderFallbackException) { return false; }
        ot_handle value = handle;
        uint written = 0;
        fixed (byte* bodyBytes = body, titleBytes = heading)
            owner.Check(Native.ot_session_notification(owner.Pointer, &value, bodyBytes, (uint)body.Length,
                titleBytes, (uint)heading.Length, &written), "ot_session_notification", value);
        if (written == 0) return false;
        ScheduleOutputWork();
        return true;
    }

    internal bool SetProgramStatus(byte[] bytes)
    {
        Verify();
        if (!SupportsTerminalControl(OT_CAP_PROGRAM_STATUS)) return false;
        try { Control(OT_CONTROL_PROGRAM_STATUS, 0, bytes); }
        catch (NativeException error) when (error.Error.Status == OT_OUTPUT_BACKPRESSURE) { return false; }
        return true;
    }

    internal unsafe void Write(byte[] bytes)
    {
        Verify(); ot_handle value = handle;
        if (detached) throw new InvalidOperationException("A detached scrollback Session has no output.");
        RequireHostTerminalActive();
        if (windowsConsole)
        {
            // Reject raw partial scalars before admission. Native frames and control
            // packets publish complete data; no console ticket needs the next publication.
            try { _ = TerminalControlEncoding.Utf8.GetCharCount(bytes); }
            catch (DecoderFallbackException error) { throw new InvalidDataException("Each Windows console write must contain complete, valid UTF-8 scalars.", error); }
        }
        fixed (byte* payload = bytes)
            owner.Check(Native.ot_session_write(owner.Pointer, &value, payload, (uint)bytes.Length), "ot_session_write", value);
        ScheduleOutputWork();
    }
    private void RequireHostTerminalActive()
    {
        if (hostTerminal && Terminal() != TerminalState.Active)
            throw new InvalidOperationException("Hosted terminal output requires an active terminal lease.");
    }
    internal byte[] MemoryBytes(bool clear = false)
    {
        Verify(false);
        if (!output.TryGetTarget(out SessionOutput? target) || target.Memory is null) throw new InvalidOperationException("This Session does not use memory output.");
        byte[] bytes = target.Memory.ToArray();
        if (clear) target.Memory.SetLength(0);
        return bytes;
    }

    internal ulong LastSceneDoneFrame { get; private set; }

    internal unsafe (ot_scene_frame_request Request, uint Epoch)? Begin(Color background, bool useMouse, Func<uint>? getExcludedHitNumber,
        Func<ot_scene_frame_request, ot_scene_frame_geometry, bool>? handleRequest, uint layoutRounds, uint hostRequests,
        Func<SceneRecording, ot_scene_paint_slot[], bool>? recordPaint, Func<bool>? beforePlayback)
    {
        Verify(); ot_handle value = handle;
        RequireHostTerminalActive();
        ot_scene_frame_options frameOptions = ot_scene_frame_options.Init();
        OptimizedBuffer.Pack(frameOptions.background, background);
        frameOptions.use_mouse = useMouse ? 1u : 0;
        frameOptions.max_layout_rounds = layoutRounds; frameOptions.max_host_requests = hostRequests;
        ot_scene_frame_request request = ot_scene_frame_request.Init();
        bool retained = false;
        bool useSteps = handleRequest is not null || recordPaint is not null;
        SceneRecording? recording = null;
        try
        {
            while (true)
            {
                ot_scene_frame_request next = ot_scene_frame_request.Init();
                ot_scene_frame_geometry geometry = ot_scene_frame_geometry.Init();
                owner.FlushSceneProperties();
                if (recording is not null && beforePlayback?.Invoke() == false)
                {
                    CancelDraft(request);
                    return null;
                }
                // Preparation can change capture while a request is outstanding. Only the
                // attempt limits, not these paint options, must stay fixed on acknowledgement.
                frameOptions.excluded_hit_num = useMouse ? getExcludedHitNumber?.Invoke() ?? 0 : 0;
                int status;
                if (!useSteps)
                    status = Native.ot_scene_paint(owner.Pointer, &value, frameOptions.background, frameOptions.use_mouse, frameOptions.excluded_hit_num, &next);
                else
                {
                    ReadOnlySpan<byte> bytes = recording is null ? default : recording.Bytes;
                    fixed (byte* data = bytes)
                        status = Native.ot_scene_frame_step_with_geometry(owner.Pointer, &value, retained ? &request : null,
                            &frameOptions, data, (uint)bytes.Length, &next, &geometry);
                }
                if (status == OT_OK)
                {
                    request = next; // Keep all fields, including when managed measurement reported a failure.
                    activeFrame = request.frame_id;
                    if (request.kind == OT_SCENE_FRAME_DONE) LastSceneDoneFrame = activeFrame;
                    retained = true;
                }
                CheckAfterMeasurement(status, useSteps ? "ot_scene_frame_step_with_geometry" : "ot_scene_paint", value);
                if (recording is not null && request.kind != OT_SCENE_FRAME_DONE)
                    throw new InvalidDataException("Native RECORD acknowledgement did not finish painting.");
                if (request.kind == OT_SCENE_FRAME_DONE) return (request, storageEpoch);
                if (!request.session.Equals(value) || !request.root.Equals(root))
                    throw new InvalidDataException("Native frame returned a request for another Session or root.");
                if (request.kind == OT_SCENE_FRAME_RECORD)
                {
                    if (recordPaint is null) throw new InvalidDataException("Native frame returned RECORD without a paint handler.");
                    uint count = 0, copied = 0;
                    owner.Check(Native.ot_scene_frame_get_paint_slots(owner.Pointer, &value, &request, null, 0, &count), "count paint slots", value);
                    var slots = new ot_scene_paint_slot[checked((int)count)];
                    fixed (ot_scene_paint_slot* data = slots)
                        owner.Check(Native.ot_scene_frame_get_paint_slots(owner.Pointer, &value, &request, data, count, &copied), "copy paint slots", value);
                    if (count == 0 || copied != count) throw new InvalidDataException("Native RECORD returned an invalid slot count.");
                    recording = new();
                    if (recordPaint(recording, slots)) continue;
                }
                else
                {
                    if (handleRequest is null) throw new InvalidDataException("Native frame returned an unhandled request.");
                    if (handleRequest(request, geometry)) continue;
                }
                CancelDraft(request);
                return null;
            }
        }
        catch (Exception primary)
        {
            // A native error after accepting a reply can already have retired the attempt.
            // Rejected replies, host callbacks and preflush failures can still leave it live.
            try { if (retained) CancelDraft(request, allowRetired: true); }
            catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
            throw;
        }
        finally { recording?.Dispose(); }
    }
    internal void VerifyDraft(ot_scene_frame_request request, uint epoch)
    {
        Verify();
        if (activeFrame != request.frame_id || epoch != storageEpoch)
            throw new InvalidOperationException("Draft view was consumed, cancelled, or invalidated by resize.");
    }
    internal T UseDraft<T>(ot_scene_frame_request request, uint epoch, Func<NativeOwnerState, ot_handle, ot_scene_frame_request, T> action)
    { VerifyDraft(request, epoch); return action(owner, handle, request); }
    internal unsafe void CancelDraft(ot_scene_frame_request request, bool allowRetired = false)
    {
        owner.VerifyOperation(NativeOperation.Control);
        if (destroyed || closing || activeFrame != request.frame_id) return;
        ot_handle value = handle;
        int status = Native.ot_scene_frame_cancel(owner.Pointer, &value, request.frame_id);
        if (!allowRetired || status != OT_STALE_FRAME) owner.Check(status, "ot_scene_frame_cancel", value);
        activeFrame = 0;
    }
    internal CellFrame CaptureDraft(ResourceContext context, ot_scene_frame_request request, uint epoch)
    {
        VerifyDraft(request, epoch);
        return CopyDraft(context, request, RendererState());
    }

    private unsafe CellFrame CopyDraft(ResourceContext context, ot_scene_frame_request request, RendererState size)
    {
        // A frame-qualified lease of NEXT *or* CURRENT taints retained paint in 0.8.4,
        // even for a read. Copy the exact DONE draft instead, and lease only offscreen
        // storage. Both the lease and buffer are released before commit.
        OptimizedBuffer? scratch = null;
        CellFrame? copy = null;
        OptimizedBuffer.RunScope(
            () => scratch = new(context, size.Width, size.Height, widthMethod: WidthMethod),
            () => scratch!.Dispose(),
            () =>
            {
                scratch!.Use(NativeOperation.Mutation, (state, target) =>
                {
                    ot_handle session = handle;
                    ot_scene_frame_request ticket = request;
                    state.Check(Native.ot_scene_frame_copy_buffer(state.Pointer, &session, &ticket, &target), "ot_scene_frame_copy_buffer", session);
                    return 0;
                });
                copy = scratch.Capture();
            });
        return copy!;
    }

    internal unsafe FrameSubmission Commit(ResourceContext context, ot_scene_frame_request request, uint epoch, bool force,
        ot_split_snapshot[]? snapshots, uint pinned)
    {
        VerifyDraft(request, epoch); ot_handle value = handle;
        RendererState size = RendererState();
        CellFrame copy = CopyDraft(context, request, size);
        ulong endpoint = checked(size.PresentedFrames + 1);
        uint outcome = uint.MaxValue;
        if (snapshots is null)
            owner.Check(Native.ot_scene_frame_commit(owner.Pointer, &value, &request, force ? 1u : 0, &outcome), "ot_scene_frame_commit", value);
        else outcome = RenderSplit(&request, snapshots, pinned, force);
        activeFrame = 0; // OT_OK consumes EVERY outcome. An ot_status exception above preserves it.
        FrameStatus status = RenderStatus(outcome);
        if (status is FrameStatus.Skipped or FrameStatus.Failed) return new(status, Task.FromResult<CellFrame?>(null));
        candidate = copy; candidateEndpoint = endpoint;
        presentation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<CellFrame?> completion = presentation.Task;
        ObservePresentation();
        ScheduleOutputWork();
        return new(status, completion);
    }

    internal unsafe FrameStatus AppendSplit(ot_split_snapshot[] snapshots, uint pinned)
    {
        Verify();
        // A null-frame PENDING can refer to an earlier submission. Never claim it for this batch.
        if (RendererState().FramePending) throw new InvalidOperationException("A presentation is already pending.");
        FrameStatus result = RenderStatus(RenderSplit(null, snapshots, pinned, false));
        if (result is FrameStatus.Rendered or FrameStatus.Pending) ScheduleOutputWork();
        return result;
    }

    private unsafe uint RenderSplit(ot_scene_frame_request* request, ot_split_snapshot[] snapshots, uint pinned, bool force)
    {
        ot_handle value = handle;
        uint outcome = uint.MaxValue;
        fixed (ot_split_snapshot* records = snapshots)
            owner.Check(Native.ot_session_render_split(owner.Pointer, &value, request, records, (uint)snapshots.Length,
                pinned, force ? 1u : 0, &outcome), "ot_session_render_split", value);
        return outcome;
    }

    private static FrameStatus RenderStatus(uint outcome) => outcome switch
    {
        OT_RENDER_PRESENTED => FrameStatus.Rendered, OT_RENDER_PENDING => FrameStatus.Pending,
        OT_RENDER_SKIPPED => FrameStatus.Skipped, OT_RENDER_FAILED => FrameStatus.Failed,
        _ => throw new InvalidDataException("Unknown native render outcome " + outcome)
    };
    internal CellFrame Capture()
    { Verify(); return PresentedFrame ?? throw new InvalidOperationException("No frame has been presented."); }

    internal CellFrame? PresentedFrame { get { owner.VerifyOwner(); return presented; } }

    private void ObservePresentation()
    {
        if (candidate is null) return;
        if (State() is SessionState.Failed or SessionState.Cancelled) return;
        RendererState renderer = RendererState();
        if (renderer.PresentedFrames < candidateEndpoint) return;
        ImageUploadsPending = renderer.ImageUploadsPending;
        // Native frame_count is the actual frame endpoint, even if later controls are still queued.
        presented = candidate; candidate = null;
        presentation!.TrySetResult(presented); presentation = null;
    }

    internal Task WhenOutputIdle()
    {
        owner.VerifyOperation(NativeOperation.Control);
        if (failure is { } error) return Task.FromException(error);
        if (closing || destroyed) return Task.FromException(new ObjectDisposedException(nameof(NativeSession)));
        if (OutputIdle) return Task.CompletedTask;
        return (outputIdleCompletion ??= NewCompletion()).Task;
    }

    internal Task BeginClose()
    {
        owner.VerifyOperation(NativeOperation.Control);
        if (destroyed) return Task.CompletedTask;
        if (closeCompletion is null || closeCompletion.Task.IsFaulted) closeCompletion = NewCompletion();
        closing = true; activeFrame = 0;
        failure = null; // Explicit new generation; old failed tasks keep their original errors.
        Schedule();
        return closeCompletion.Task;
    }
    public void CloseRequested()
    {
        owner.VerifyOwner();
        if (destroyed) return;
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        if (!closing) { closing = true; activeFrame = 0; Schedule(); }
        if (!destroyed) { _ = State(); _ = Terminal(); }
    }
    internal unsafe void DropOutput()
    {
        Verify(false); ot_handle value = handle;
        owner.Check(Native.ot_session_drop_output(owner.Pointer, &value), "ot_session_drop_output", value);
        closing = true; activeFrame = 0;
        // Drop can discard the accepted frame endpoint. Never publish its candidate afterward.
        candidate = null; presentation?.TrySetResult(null); presentation = null;
        Schedule(); owner.WakeClose();
    }
    internal unsafe void Cancel()
    {
        Verify(false); ot_handle value = handle;
        if (postedStdout)
        {
            // Native cancellation abandons the writer without a join. Do not release the
            // host lease while this prefix could still write to the terminal.
            cancelAfterPost = true; closing = true; activeFrame = 0; failure = null;
            OutputChanged();
            Schedule();
            return;
        }
        owner.Check(Native.ot_session_cancel(owner.Pointer, &value), "ot_session_cancel", value);
        closing = true; activeFrame = 0; failure = null;
        candidate = null; presentation?.TrySetResult(null); presentation = null;
        shutdown.TerminalNeedsRestoration = false;
        if (output.TryGetTarget(out SessionOutput? target)) target.CancelHostedStdout();
        OutputIdle = false;
        outputIdleCompletion?.TrySetCanceled(); outputIdleCompletion = null;
        OutputChanged();
        Schedule(); owner.WakeClose();
    }
    internal unsafe SessionPumpStatus PumpExit()
    {
        Verify(false); ot_handle value = handle; uint status = 0;
        owner.Check(Native.ot_session_pump_exit(owner.Pointer, &value, &status), "ot_session_pump_exit (process exit only)", value);
        closing = true; activeFrame = 0;
        return (SessionPumpStatus)status;
    }

    internal void Schedule()
    {
        if (destroyed || failure is not null || Interlocked.Exchange(ref scheduled, 1) != 0) return;
        try
        {
            Task<int> turn = owner.InvokeAsync(NativeOperation.Control, _ =>
            {
                Interlocked.Exchange(ref scheduled, 0);
                if (!destroyed && failure is null) Drive();
                return 0;
            }, control: true, defer: true);
            _ = ObserveTurnAsync(turn);
        }
        catch (ObjectDisposedException) { Interlocked.Exchange(ref scheduled, 0); }
    }

    private void ScheduleOutputWork()
    {
        OutputIdle = false;
        Schedule();
    }
    internal void CloseRequestedFromFinalizer()
    {
        Volatile.Write(ref abandoned, 1);
        Schedule(); // Mailbox posting only; never native/user I/O or a wait on the finalizer.
    }
    private static async Task ObserveTurnAsync(Task turn)
    {
        try { await turn.ConfigureAwait(false); }
        catch (Exception) { /* Drive published on owner before yielding; also observe rejected post-destroy work. */ }
    }

    internal SessionPumpResult Drive()
    {
        Verify(false);
        try { return DriveCore(); }
        catch (Exception error) { Fail(error); throw; }
    }

    private unsafe SessionPumpResult DriveCore()
    {
        lifecyclePumpDeadline = null;
        if (Volatile.Read(ref abandoned) != 0) { closing = true; activeFrame = 0; }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        if (closing) StopKittyPoll();
        ot_handle value = handle;
        uint postedBytes = 0;
        if (postedStdout)
        {
            uint posted = 0;
            int status = Native.ot_session_post_stdout(owner.Pointer, &value, 0, 0, &posted, &postedBytes);
            SetPostedStdout(status == OT_OK && posted == OT_STDOUT_IN_FLIGHT);
            if (postedStdout)
            {
                if (!closing && kittyMode == KittyImageTransport.File) WatchKittyFiles();
                ArmPostedPoll();
                return LastPump;
            }
            if (cancelAfterPost) { cancelAfterPost = false; Cancel(); }
            else owner.Check(status, "ot_session_post_stdout collect", value);
            if (postedBytes != 0) { DeliveryVersion++; owner.WakeClose(); }
            ObservePresentation();
        }
        SessionState state = State();
        if (state == SessionState.Cancelled)
        {
            if (!inFlight) Destroy();
            return LastPump = new(SessionPumpStatus.Closed, 0);
        }
        if (closing && state == SessionState.Open)
            owner.Check(Native.ot_session_close(owner.Pointer, &value), "ot_session_close", value);
        else if (state == SessionState.Open && kittyMode == KittyImageTransport.File) WatchKittyFiles();
        ot_session_pump_result pump = ot_session_pump_result.Init();
        owner.Check(Native.ot_session_pump(owner.Pointer, &value, owner.NowNanoseconds, options.WorkBudget, &pump), "ot_session_pump", value);
        if (pump.status > OT_PUMP_CLOSED) throw new InvalidDataException("Unknown native pump status " + pump.status);
        PumpTurns++;
        shutdown.ObservePump(pump.status);
        LastPump = new((SessionPumpStatus)pump.status, pump.deadline_ns);
        OutputIdle = pump.status == OT_PUMP_IDLE && !inFlight;
        if (pump.status == OT_PUMP_CLOSED)
        {
            if (closing && !inFlight) Destroy();
            return LastPump;
        }
        uint written = inFlight || (tryPostedStdout && pump.status != OT_PUMP_OUTPUT_PENDING) ? 0 : Drain();
        ObservePresentation();
        switch (Terminal())
        {
            case TerminalState.Active:
                if (!closing && OutputIdle && kittyProbeDeferred) StartDeferredKittyProbe();
                terminalReady.TrySetResult();
                break;
            case TerminalState.Suspended: shutdown.TerminalNeedsRestoration = false; break;
        }
        if (OutputIdle) { outputIdleCompletion?.TrySetResult(); outputIdleCompletion = null; }
        timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        if (postedStdout) ArmPostedPoll();
        else if (written != 0 || pump.status == OT_PUMP_AGAIN) Schedule();
        else if (pump.status == OT_PUMP_WAIT_UNTIL)
        {
            lifecyclePumpDeadline = pump.deadline_ns;
            ArmPump(UntilPumpDeadline(pump.deadline_ns));
        }
        // The output pump does not poll IDLE or OUTPUT_PENDING; Kitty files have a separate clock alarm.
        if (written != 0) owner.WakeClose();
        if (written != 0) DeliveryVersion++;
        OutputChanged();
        return LastPump;
    }

    private void ArmPump(TimeSpan delay)
    {
        timer ??= owner.Clock.CreateTimer(static value => ((NativeSessionState)value!).Schedule(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        timer.Change(delay, Timeout.InfiniteTimeSpan);
    }

    private void SetPostedStdout(bool pending)
    {
        if (pending && !postedStdout) postedSince = owner.Clock.GetTimestamp();
        shutdown.CopiedOutputPending = postedStdout = pending;
    }

    private void ArmPostedPoll() => ArmPump(TimeSpan.FromMilliseconds(
        Math.Clamp(owner.Clock.GetElapsedTime(postedSince).TotalMilliseconds / 8, 1, 50)));

    private TimeSpan UntilPumpDeadline(ulong deadline)
    {
        ulong now = owner.NowNanoseconds;
        ulong delta = deadline > now ? deadline - now : 0;
        return TimeSpan.FromTicks(checked((long)(delta / 100 + (delta % 100 == 0 ? 0UL : 1UL))));
    }

    private unsafe uint Drain()
    {
        if (!output.TryGetTarget(out SessionOutput? target)) return 0; // Abandonment is not transport loss.
        ot_handle value = handle;
        uint written = 0;
        if (tryPostedStdout)
        {
            uint posted = 0;
            int status = Native.ot_session_post_stdout(owner.Pointer, &value, options.DrainMaxBytes, 0, &posted, &written);
            if (status != OT_UNSUPPORTED_RESOURCE)
            {
                owner.Check(status, "ot_session_post_stdout", value);
                SetPostedStdout(posted == OT_STDOUT_IN_FLIGHT);
                return written;
            }
            tryPostedStdout = false; // No delivery occurred. Permanently select the existing copied-output worker.
        }
        if (target.Windows is not null)
        {
            nint stdout = WindowsConsole.GetStdHandle(WindowsConsole.StandardOutput);
            bool console = WindowsConsole.GetConsoleMode(stdout, out _) != 0;
            int capacity = options.OutputReadCapacity;
            if (console)
            {
                capacity = -1;
                // Peek without acknowledging bytes. Copy only complete scalars so the
                // worker never has to acknowledge a buffered tail to get another ticket.
                owner.Check(Native.ot_session_drain_output(owner.Pointer, &value, (uint)Math.Max(4, options.OutputReadCapacity),
                    &written, &capacity, &MeasureConsolePrefix), "ot_session_drain_output console prefix", value);
                if (capacity < 0) return 0; // Empty queue.
                if (capacity == 0)
                {
                    // The inspection always includes at least four bytes if the span has them.
                    // 0.8.4 cannot copy across spans, or reveal the next span while a ticket
                    // is live. The bytes cannot reach WriteConsoleW without acknowledging an
                    // undelivered prefix or doing a potentially blocking drain on this owner.
                    throw new InvalidDataException("Windows console output encountered an incomplete UTF-8 scalar at a native span boundary.");
                }
            }
            QueueCopiedOutput(target, new byte[capacity], stdout, console);
            return 0;
        }
        switch (target.Kind)
        {
            case SessionOutput.OutputKind.StandardOutput:
                owner.Check(Native.ot_session_drain_stdout(owner.Pointer, &value, options.DrainMaxBytes, &written), "ot_session_drain_stdout", value);
                return written;
            case SessionOutput.OutputKind.Writer:
                WriterCall call = new(owner, target.Write!);
                GCHandle callback = GCHandle.Alloc(call);
                try
                {
                    int status = Native.ot_session_drain_output(owner.Pointer, &value, options.DrainMaxBytes, &written,
                        (void*)GCHandle.ToIntPtr(callback), &WriteCallback);
                    if (status != OT_OK)
                    {
                        NativeException native = owner.Error(status, "ot_session_drain_output", value);
                        if (call.Error is not null) throw new AggregateException(native, call.Error);
                        throw native;
                    }
                    if (call.Error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(call.Error).Throw();
                }
                finally { callback.Free(); }
                return written;
            default:
                byte[] bytes = new byte[options.OutputReadCapacity];
                if (target.Kind != SessionOutput.OutputKind.Memory)
                {
                    QueueCopiedOutput(target, bytes);
                    return 0;
                }
                ot_output_ticket ticket = ReadOutput(bytes);
                if (ticket.byte_count == 0) return 0;
                shutdown.CopiedOutputPending = true;
                try
                {
                    if (target.Memory!.Length + ticket.byte_count > target.MemoryLimit)
                        throw new IOException("Memory output retention limit exceeded.");
                    target.Memory.Write(bytes, 0, checked((int)ticket.byte_count));
                }
                catch (Exception memoryError)
                {
                    try
                    {
                        owner.Check(Native.ot_session_complete_output(owner.Pointer, &value, &ticket, 0), "ot_session_complete_output memory failure", value);
                        ot_session_pump_result failed = ot_session_pump_result.Init();
                        owner.Check(Native.ot_session_pump(owner.Pointer, &value, owner.NowNanoseconds, options.WorkBudget, &failed), "ot_session_pump after memory failure", value);
                    }
                    catch (Exception nativeError) { throw new AggregateException(memoryError, nativeError); }
                    finally { shutdown.CopiedOutputPending = false; }
                    throw;
                }
                owner.Check(Native.ot_session_complete_output(owner.Pointer, &value, &ticket, 1), "ot_session_complete_output memory", value);
                shutdown.CopiedOutputPending = false;
                return ticket.byte_count;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe long MeasureConsolePrefix(void* data, byte* bytes, uint count)
    {
        *(int*)data = WindowsStdout.CompleteUtf8Prefix(new ReadOnlySpan<byte>(bytes, (int)count));
        return 0;
    }

    private unsafe ot_output_ticket ReadOutput(byte[] bytes)
    {
        ot_handle value = handle;
        ot_output_ticket ticket = default;
        fixed (byte* buffer = bytes)
            owner.Check(Native.ot_session_read_output(owner.Pointer, &value, buffer, (uint)bytes.Length, &ticket), "ot_session_read_output", value);
        return ticket;
    }

    private void QueueCopiedOutput(SessionOutput target, byte[] bytes, nint stdout = 0, bool console = false)
    {
        ot_output_ticket ticket = ReadOutput(bytes);
        if (ticket.byte_count == 0) return;
        shutdown.CopiedOutputPending = inFlight = true;
        ThreadPool.UnsafeQueueUserWorkItem(static packet => { _ = WriteCopiedAsync(packet); },
            new StreamWrite(this, target, bytes, ticket, stdout, console), preferLocal: false);
    }

    private sealed class WriterCall(NativeOwnerState owner, SessionOutputWriter write)
    {
        internal readonly NativeOwnerState Owner = owner;
        internal readonly SessionOutputWriter Write = write;
        internal Exception? Error;
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe long WriteCallback(void* data, byte* bytes, uint count)
    {
        WriterCall call = (WriterCall)GCHandle.FromIntPtr((nint)data).Target!;
        try
        {
            using var phase = call.Owner.EnterCallback(NativeCallbackPhase.Writer);
            return call.Write(new ReadOnlySpan<byte>(bytes, checked((int)count)));
        }
        catch (Exception error) { call.Error = error; return -1; }
    }
    private sealed record StreamWrite(NativeSessionState State, SessionOutput Output, byte[] Bytes, ot_output_ticket Ticket,
        nint Stdout, bool Console);
    private static async Task WriteCopiedAsync(StreamWrite packet)
    {
        Exception? error = null;
        try
        {
            int count = checked((int)packet.Ticket.byte_count);
            if (packet.Output.Windows is { } windows)
                windows.Write(packet.Stdout, packet.Console, packet.Bytes.AsSpan(0, count));
            else if (packet.Output.Kind == SessionOutput.OutputKind.HostedStandardOutput)
                packet.Output.WriteHostedStdout(packet.Bytes.AsSpan(0, count));
            else
            {
                await packet.Output.Stream!.WriteAsync(packet.Bytes.AsMemory(0, count)).ConfigureAwait(false);
                await packet.Output.Stream.FlushAsync().ConfigureAwait(false);
            }
        }
        catch (Exception caught) { error = caught; }
        // No native span/pointer crossed await. The whole native output ticket is returned unchanged.
        try
        {
            await packet.State.owner.InvokeAsync(NativeOperation.Control, _ =>
            {
                packet.State.CompleteStream(packet.Ticket, error);
                return 0;
            }, control: true).ConfigureAwait(false);
        }
        catch (Exception completionError)
        {
            // CompleteStream captures errors on owner; admission failure is a lifetime invariant bug.
            packet.State.closeCompletion?.TrySetException(completionError);
        }
    }
    private unsafe void CompleteStream(ot_output_ticket ticket, Exception? transportError)
    {
        owner.VerifyOperation(NativeOperation.Control);
        try
        {
            ot_handle value = handle;
            SessionState state = State();
            if (state != SessionState.Cancelled)
            {
                owner.Check(Native.ot_session_complete_output(owner.Pointer, &value, &ticket, transportError is null ? 1u : 0), "ot_session_complete_output Stream", value);
                if (transportError is not null)
                {
                    // A negative ACK succeeds but permanently fails transport. Obtain the actual
                    // OT_OUTPUT_FAILED at its checked native boundary, retaining the original I/O error.
                    ot_session_pump_result pump = ot_session_pump_result.Init();
                    owner.Check(Native.ot_session_pump(owner.Pointer, &value, owner.NowNanoseconds, options.WorkBudget, &pump), "ot_session_pump after failed output", value);
                }
                ObservePresentation();
                if (transportError is null) DeliveryVersion++;
            }
        }
        catch (Exception nativeError) { Fail(transportError is null ? nativeError : new AggregateException(transportError, nativeError)); }
        finally
        {
            inFlight = false; shutdown.CopiedOutputPending = false;
            OutputChanged();
            Schedule(); owner.WakeClose();
        }
    }

    private void Fail(Exception error)
    {
        owner.VerifyOwner(); failure = error;
        candidate = null; presentation?.TrySetException(error); presentation = null;
        terminalReady.TrySetException(error);
        outputIdleCompletion?.TrySetException(error); outputIdleCompletion = null;
        closeCompletion?.TrySetException(error);
        timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        StopKittyPoll();
        lifecyclePumpDeadline = null;
        owner.ReportCloseFailure(error);
        OutputChanged();
    }
    private unsafe void Destroy()
    {
        if (HasOutstandingTransport) throw owner.Error(OT_CONTEXT_BUSY, "accepted host output has not settled", handle, query: false);
        ot_handle value = handle;
        _ = State(); _ = Terminal();
        owner.Check(Native.ot_session_destroy(owner.Pointer, &value), "ot_session_destroy", value);
        owner.RetireSession(value); // Only AFTER native acceptance; exact tracked nodes, never leases/buffers.
    }
    public void NativeDestroyed()
    {
        owner.VerifyOwner();
        Properties.Clear();
        destroyed = true; activeFrame = 0; candidate = null; presented = null;
        if (lastState is not SessionState.Cancelled) lastState = SessionState.Closed;
        if (!terminalReady.Task.IsCompleted) terminalReady.TrySetCanceled();
        outputIdleCompletion?.TrySetCanceled(); outputIdleCompletion = null;
        presentation?.TrySetResult(null); presentation = null;
        timer?.Dispose(); timer = null;
        StopKittyPoll();
        lifecyclePumpDeadline = null;
        closeCompletion?.TrySetResult();
        closeCompletion = null; failure = null;
        OutputChanged();
        owner.WakeClose();
    }
}
