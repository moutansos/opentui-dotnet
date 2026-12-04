using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using Bbt.OpenTui.Interop;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Rendering;

/// <summary>Checked Session/scene/renderer/output ownership. Memory construction is inert: no
/// stdin, terminal setup, mode changes, geometry ioctls or output. Transport is fixed for life.</summary>
/// <remarks>Terminal cursor and pointer setters validate their arguments and do nothing before terminal setup.</remarks>
public sealed class NativeSession : IDisposable, IAsyncDisposable, IClipboardTerminal
{
    internal const uint DefaultLayoutRounds = 8, DefaultHostRequests = 65_536;
    private readonly NativeRegistration registration;
    private readonly NativeSessionState state;
    private readonly SessionOutput output; // The state/owner keep only a weak transport reference.
    private readonly bool ownsContext;
    private readonly ulong splitCopyLimit;
    private DebugOverlayState debugOverlay = new(false, DebugOverlayCorner.BottomRight);
    // Facade-only scene and observer. The owner ledger, output pump and release mailbox never retain them.
    private sealed record SceneRegistration(object Scene, Action LayoutCompleted, Action Retire, Action Discard);
    private SceneRegistration? managedScene;
    // Kept by the facade until an explicit closer observes it, even if the first wait expires.
    private ExceptionDispatchInfo? sceneRetirementFailure;
    internal object? ManagedScene => managedScene?.Scene; // Context owner only.

    internal T RegisterManagedScene<T>(object scene, Func<T> createRoot, Action layoutCompleted, Action retire, Action discard) => WithScene((_, _, _) =>
    {
        lock (admissionGate)
        {
            ObjectDisposedException.ThrowIf(ReferenceEquals(admission, CallerClosing), this);
            if (managedScene is not null) throw new InvalidOperationException("This Session already has a managed scene.");
            T root = createRoot();
            Volatile.Write(ref managedScene, new(scene, layoutCompleted, retire, discard));
            return root;
        }
    });

    public ResourceContext ResourceContext { get; }
    /// <summary>Explicit clipboard access using this Session for OSC 52 and its ResourceContext for host operations.</summary>
    public ClipboardService Clipboard { get; }
    internal bool IsDestroyed => state.IsDestroyed || ResourceContext.Native.State.IsNativeDestroyed;
    internal bool AcceptsSceneOperations => state.AcceptsSceneOperations; // owner only
    internal bool TransportCancellationPending => state.TransportCancellationPending; // owner only

    /// <summary>Own one complete resource group; never an ambient owner or one owner per buffer.</summary>
    public NativeSession(int width, int height, SessionOutput? output = null, SessionOptions? options = null,
        SessionRendererOptions? renderer = null, TimeProvider? timeProvider = null)
        : this(CreateOwned(width, height, output, options, renderer, timeProvider)) { }

    /// <summary>Borrow the canonical owner. Disposing this Session restores/destroys only its group,
    /// never the borrowed ResourceContext or unrelated buffers/documents.</summary>
    public NativeSession(ResourceContext owner, int width, int height, SessionOutput? output = null,
        SessionOptions? options = null, SessionRendererOptions? renderer = null)
        : this(Create(owner, false, width, height, output, options, renderer)) { }

    private sealed record Creation(ResourceContext Owner, bool Owns, NativeRegistration Registration, NativeSessionState State, SessionOutput Output, ulong SplitCopyLimit);
    private NativeSession(Creation created)
    {
        ResourceContext = created.Owner; ownsContext = created.Owns; registration = created.Registration;
        state = created.State; output = created.Output;
        splitCopyLimit = created.SplitCopyLimit;
        Clipboard = new(ResourceContext, this);
    }
    private static Creation CreateOwned(int width, int height, SessionOutput? output, SessionOptions? options,
        SessionRendererOptions? renderer, TimeProvider? clock)
    {
        ResourceContext owner = clock is null ? new() : new(clock);
        try { return Create(owner, true, width, height, output, options, renderer); }
        catch (Exception primary)
        {
            try { owner.Dispose(); }
            catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
            throw;
        }
    }
    private static unsafe Creation Create(ResourceContext owner, bool owns, int width, int height, SessionOutput? output,
        SessionOptions? options, SessionRendererOptions? renderer)
    {
        NativeRuntime.VerifyOutsideStandaloneLayoutCallback();
        ArgumentNullException.ThrowIfNull(owner); OptimizedBuffer.Dimensions(width, height);
        options ??= new(); options.Validate(); renderer ??= new(); output ??= SessionOutput.MemoryOutput();
        if (output.Kind == SessionOutput.OutputKind.StandardOutput && options.DrainMaxBytes < 4)
            throw new ArgumentOutOfRangeException(nameof(options), "Native stdout drain requires at least four bytes; byte writers only require a positive budget.");
        byte[]? environment = renderer.EncodeEnvironment();
        uint entries = checked((uint)(renderer.Environment?.Count ?? 0));
        // Everything retained after attachment is copied native truth; no borrowed environment.
        output.Bind();
        return owner.Native.CreateResource<Creation>(NativeResourceKind.Session, (ot_context* context, ot_handle* result) =>
        {
            ot_session_options native = ot_session_options.Init();
            native.chunk_size = options.ChunkSize; native.max_bytes = options.MaxBytes;
            native.span_capacity = options.SpanCapacity; native.control_capacity = options.ControlCapacity;
            return Native.ot_session_create(context, &native, result);
        }, registration =>
        {
            NativeOwnerState worker = owner.Native.State;
            NativeSessionState state = new(worker, registration.GetHandle(worker), output, options);
            state.Attach(width, height, renderer, environment, entries);
            return new(owner, owns, registration, state, output, options.MaxBytes);
        });
    }

    internal T Invoke<T>(Func<NativeSessionState, T> action) => ResourceContext.Native.Invoke(NativeOperation.Mutation, owner =>
    { registration.GetHandle(owner); state.Verify(); return action(state); });
    internal T Control<T>(Func<NativeSessionState, T> action) => ResourceContext.Native.Control(_ => action(state));
    internal T WithHandle<T>(Func<NativeOwnerState, ot_handle, T> action) => Invoke(core => core.WithHandle(action));
    internal ot_input_drain FeedInputOnOwner(ReadOnlySpan<byte> bytes, ulong now, ot_input_event[] records, byte[] payload)
    {
        NativeOwnerState owner = ResourceContext.Native.State;
        owner.VerifyOperation(NativeOperation.Mutation);
        registration.GetHandle(owner);
        return state.FeedInput(bytes, now, records, payload);
    }
    internal T WithScene<T>(Func<NativeOwnerState, ot_handle, ot_handle, T> action, NativeOperation operation = NativeOperation.Mutation) =>
        ResourceContext.Native.Invoke(operation, owner =>
        { registration.GetHandle(owner); return state.WithScene(action, operation); });
    internal ScenePropertyStream SceneProperties => state.Properties;
    internal ulong DeliveryVersion => state.DeliveryVersion; // owner only
    internal bool OutputIdle => state.OutputIdle; // owner only
    internal (bool Pending, bool InFlight, TimeSpan? PumpDelay, SessionPumpStatus LastPump, Exception? Failure) OutputWork => state.OutputWork;
    internal CellFrame? PresentedFrame => state.PresentedFrame; // Owner-side diagnostics; no probing of native buffers.
    internal Exception? OutputFailure => state.OutputFailure;
    internal void ObserveOutput(Action? observer) => state.ObserveOutput(observer); // owner only
    public SessionState State => Control(core => core.State());
    /// <summary>The checked terminal phase, including the last observed phase after Session retirement.</summary>
    public TerminalState TerminalState
    {
        get
        {
            if (state.IsDestroyed) return state.RetiredTerminalState;
            try { return Control(core => core.Terminal()); }
            catch (ObjectDisposedException) when (state.IsDestroyed) { return state.RetiredTerminalState; }
        }
    }
    public RendererState RendererState => Control(core => core.RendererState());
    public TerminalCapabilities Capabilities => Invoke(core => core.Capabilities());
    IClipboardTerminalPath IClipboardTerminal.GetClipboardTerminal() => Invoke(core =>
    {
        if (PreparingScene || IsDetached)
            throw new InvalidOperationException("Session clipboard access requires an attached Session outside frame preparation.");
        lock (admissionGate) ObjectDisposedException.ThrowIf(ReferenceEquals(admission, CallerClosing), this);
        ObjectDisposedException.ThrowIf(core.State() != SessionState.Open, this);
        return core;
    });
    public WidthMethod WidthMethod => Invoke(core => core.WidthMethod);
    public void ResizeRenderer(int width, int height)
    { OptimizedBuffer.Dimensions(width, height); Invoke(core => { core.Resize(width, height); return 0; }); }
    public void SetupTerminal(TerminalOptions options = TerminalOptions.AlternateScreen, uint kittyKeyboardFlags = 5) =>
        Invoke(core => { core.Setup(options, kittyKeyboardFlags); return 0; });
    internal void ClaimHostTerminal(object host) => Invoke(core =>
    {
        lock (admissionGate)
        {
            if (terminalHost is not null || admission is not null)
                throw new InvalidOperationException("A Session already claimed by a host or closing cannot be made an owned terminal.");
            core.ClaimHostTerminal();
            terminalHost = host;
        }
        return 0;
    });
    internal void SetupHostTerminal(object host, TerminalOptions options, uint kittyKeyboardFlags) =>
        Invoke(core => { VerifyTerminalHost(host); core.Setup(options, kittyKeyboardFlags, fromHost: true); return 0; });
    internal void SuspendTerminal() => Invoke(core => { core.ChangeTerminal(resume: false); return 0; });
    internal void ResumeTerminal() => Invoke(core => { core.ChangeTerminal(resume: true); return 0; });
    internal void SetScreen(bool alternate, int width, int height, byte[]? trailing = null) =>
        Invoke(core => { core.SetScreen(alternate, width, height, trailing); return 0; });
    internal ulong SplitCopyLimit => splitCopyLimit;
    internal uint ResetSplit(uint seed, uint pinned) => Invoke(core => core.ControlSplit(SplitCommand.Reset, seed, pinned));
    internal uint SynchronizeSplit(uint pinned) => Invoke(core => core.ControlSplit(SplitCommand.Synchronize, pinned));
    internal uint GetSplitOutputOffset(uint offset) => Invoke(core => core.ControlSplit(SplitCommand.OutputOffset, offset));
    internal void SetSplitOffset(uint offset) => Invoke(core => core.ControlSplit(SplitCommand.RenderOffset, offset));
    internal void ScrollSplitViewport(uint sourceTop, uint sourceHeight, uint targetTop, uint targetHeight, uint scrollRows) =>
        Invoke(core => core.ControlSplit(SplitCommand.Transition, 1, sourceTop, sourceHeight, targetTop, targetHeight, scrollRows));
    internal void ClearSplitTransition() => Invoke(core => core.ControlSplit(SplitCommand.ClearTransition));
    internal FrameStatus AppendSplit(ot_split_snapshot[] snapshots, uint pinned) =>
        Invoke(core => core.AppendSplit(snapshots, pinned));

    internal bool IsDetached { get; private set; }
    internal void MarkDetached() { state.MarkDetached(); IsDetached = true; }
    internal void SynchronizeDetached(NativeSession parent) => parent.WithHandle((_, source) => Invoke(core =>
    {
        core.SynchronizeDetached(source);
        return 0;
    }));

    // The detached scene has no terminal or transport work; revoke it and its root on owner.
    internal void RetireDetached() => Control(core =>
    {
        if (core.IsDestroyed) return 0;
        AdmitCallerClose();
        RetireManagedScene();
        try { core.Cancel(); core.Drive(); }
        catch (Exception error) when (sceneRetirementFailure is not null)
        { throw new AggregateException(Interlocked.Exchange(ref sceneRetirementFailure, null)!.SourceException, error); }
        Interlocked.Exchange(ref sceneRetirementFailure, null)?.Throw();
        GC.SuppressFinalize(this);
        return 0;
    });
    internal async Task WaitForOutputIdleAsync() =>
        await (await ResourceContext.Native.ControlAsync(_ => state.WhenOutputIdle()).ConfigureAwait(false)).ConfigureAwait(false);
    public Task TerminalReady => state.TerminalReady;
    public Task SetupTerminalAsync(TerminalOptions options = TerminalOptions.AlternateScreen, uint kittyKeyboardFlags = 5, CancellationToken cancellationToken = default)
    {
        SetupTerminal(options, kittyKeyboardFlags);
        return TerminalReady.WaitAsync(cancellationToken);
    }
    public void ProcessCapabilityResponse(ReadOnlySpan<byte> response) => ProcessOwnedCapabilityResponse(response.ToArray());
    internal void ProcessOwnedCapabilityResponse(byte[] response) => SendControl(OT_CONTROL_CAPABILITY_RESPONSE, 0, response);

    internal void SendTerminalQuery(uint kind, byte[] bytes) => SendControl(kind, 0, bytes);

    internal unsafe void SetTerminalPalette(Color[] palette, Color foreground, Color background, uint epoch) => WithHandle((owner, handle) =>
    {
        Color fg = foreground, bg = background;
        fixed (Color* colors = palette)
            owner.Check(Native.ot_session_set_palette_state(owner.Pointer, &handle, (ushort*)colors, (uint)palette.Length,
                (ushort*)&fg, (ushort*)&bg, epoch), "ot_session_set_palette_state", handle);
        return 0;
    });

    internal unsafe void SetTerminalImageResolution(int columns, int rows, int width, int height) => WithHandle((owner, handle) =>
    {
        owner.Check(Native.ot_session_set_image_resolution(owner.Pointer, &handle, (uint)columns, (uint)rows,
            (uint)width, (uint)height), "ot_session_set_image_resolution", handle);
        return 0;
    });
    /// <summary>Queues a title change; the checked Session requires an active terminal.</summary>
    public void SetTitle(string title)
    {
        ArgumentNullException.ThrowIfNull(title);
        SendControl(OT_CONTROL_TITLE, 0, Encoding.UTF8.GetBytes(title));
    }

    /// <summary>Queues a title change on an active terminal. Before terminal setup, validates the title and does nothing.</summary>
    public void SetTerminalTitle(string title)
    {
        ArgumentNullException.ThrowIfNull(title);
        byte[] bytes = TerminalControlEncoding.Text(title, (int)OT_SESSION_CONTROL_PACKET_BYTES - 5, nameof(title));
        Invoke(core => { core.TerminalControl(OT_CONTROL_TITLE, bytes); return 0; });
    }

    /// <summary>Queues an explicit reset of the terminal's default background (OSC 111).</summary>
    public void ResetTerminalBackground() => Invoke(core => { core.TerminalControl(OT_CONTROL_RESET_BACKGROUND, []); return 0; });

    /// <summary>Returns whether the active Session queued the notification, not whether the terminal displayed it.</summary>
    public bool TriggerNotification(string message, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        return Invoke(core => core.TriggerNotification(message, title));
    }

    /// <summary>Returns whether a terminal that reported OSC 7501 support accepted the report for output.</summary>
    public bool SetProgramStatus(ProgramStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        byte[] payload = TerminalControlEncoding.EncodeProgramStatus(status);
        return Invoke(core => core.SetProgramStatus(payload));
    }

    public void EnableMouse(bool movement = true) => SendControl(OT_CONTROL_MOUSE, movement ? 2u : 1, []);
    public void DisableMouse() => SendControl(OT_CONTROL_MOUSE, 0, []);
    public void RestoreTerminalModes() => SendControl(OT_CONTROL_RESTORE_MODES, 0, []);
    public void SetKittyKeyboardFlags(uint flags) => SendControl(OT_CONTROL_KITTY_KEYBOARD_FLAGS, flags, []);
    /// <summary>Updates terminal cursor intent in one-based viewport coordinates. Values below one clamp to one.
    /// Does nothing before terminal setup.</summary>
    public void SetCursorPosition(int x, int y, bool visible = true)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(x, ushort.MaxValue + 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(y, ushort.MaxValue + 1);
        UpdateCursorPosition(x, y, visible, terminalOnly: true);
    }

    // Renderer.SetCursor preserves native validation and works without terminal setup.
    internal void SetCursor(int x, int y, bool visible) => UpdateCursorPosition(x, y, visible, terminalOnly: false);

    private void UpdateCursorPosition(int x, int y, bool visible, bool terminalOnly) =>
        UpdateCursor(new() { fields = OT_CURSOR_POSITION, x = x, y = y, visible = visible ? (byte)1 : (byte)0 }, terminalOnly);

    /// <summary>Updates the cursor's shape and blinking intent for the next terminal frame.</summary>
    public void SetCursorStyle(CursorShape shape, bool blinking = false)
    {
        if (!Enum.IsDefined(shape)) throw new ArgumentOutOfRangeException(nameof(shape));
        UpdateCursor(new() { fields = OT_CURSOR_STYLE | OT_CURSOR_BLINKING, style = (byte)shape, blinking = blinking ? (byte)1 : (byte)0 });
    }

    /// <summary>Updates cursor color intent for the next terminal frame. The sequence uses the color's RGB channels.</summary>
    public unsafe void SetCursorColor(Color color)
    {
        color.ValidatePacked(nameof(color));
        ot_session_cursor_update update = new() { fields = OT_CURSOR_COLOR };
        OptimizedBuffer.Pack(update.color, color);
        UpdateCursor(update);
    }

    /// <summary>Updates mouse pointer intent for the next terminal frame, independently of mouse reporting.
    /// While focused, a built-in editor can set its own pointer on paint. Blur does not reset that pointer.</summary>
    public void SetMousePointer(MousePointerShape shape)
    {
        if (!Enum.IsDefined(shape)) throw new ArgumentOutOfRangeException(nameof(shape));
        UpdateCursor(new() { fields = OT_CURSOR_MOUSE_POINTER, mouse_pointer = (byte)shape });
    }

    private void UpdateCursor(ot_session_cursor_update update, bool terminalOnly = true) => Invoke(core =>
    {
        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref update, 1));
        if (terminalOnly) core.TerminalControl(OT_CONTROL_CURSOR, bytes);
        else core.Control(OT_CONTROL_CURSOR, 0, bytes);
        return 0;
    });

    /// <summary>Reads native cursor intent, which may be different from the last delivered frame.</summary>
    public unsafe TerminalCursorState GetCursorState() => WithHandle<TerminalCursorState>((owner, session) =>
    {
        ot_scene_cursor_state result = ot_scene_cursor_state.Init();
        owner.Check(Native.ot_scene_get_cursor_state(owner.Pointer, &session, &result), "ot_scene_get_cursor_state", session);
        return new(result.x, result.y, result.visible != 0, (CursorShape)result.style, result.blinking != 0,
            Color.FromValues(result.r, result.g, result.b, result.a));
    });

    private void SendControl(uint kind, uint argument, byte[] bytes) => Invoke(core => { core.Control(kind, argument, bytes); return 0; });
    public void Write(ReadOnlySpan<byte> bytes) { byte[] copy = bytes.ToArray(); Invoke(core => { core.Write(copy); return 0; }); }
    public byte[] GetMemoryOutput() => Control(core => core.MemoryBytes());
    /// <summary>Take an owned transcript and clear the bounded memory sink. This is not a native
    /// manual-drain strategy and cannot ACK/replay bytes: memory delivery has already completed.</summary>
    public byte[] TakeMemoryOutput() => Control(core => core.MemoryBytes(clear: true));
    /// <summary>Maximum atomic ordinary write in an EMPTY queue, not current free capacity.</summary>
    public unsafe ulong WriteLimit => WithHandle((owner, session) =>
    {
        ulong limit = 0;
        owner.Check(Native.ot_session_get_write_limit(owner.Pointer, &session, &limit), "ot_session_get_write_limit", session);
        return limit;
    });

    // Admission does not dispatch to the Context thread. Identity tokens have no reference to the host.
    private static readonly object CallerClosing = new();
    private readonly object admissionGate = new();
    private object? admission, terminalHost;
    internal bool Hosted
    {
        get { lock (admissionGate) return admission is not null && !ReferenceEquals(admission, CallerClosing); }
    }
    internal bool TryAcquireHost(object host)
    {
        lock (admissionGate)
        {
            if (IsDetached) throw new InvalidOperationException("A detached scrollback Session cannot be hosted.");
            if (terminalHost is not null && !ReferenceEquals(terminalHost, host))
                throw new InvalidOperationException("An owned terminal Session cannot be rehosted or run by a borrower.");
            if (admission is not null) return false;
            admission = host;
            return true;
        }
    }
    internal void ReleaseHost(object host)
    {
        lock (admissionGate)
            if (ReferenceEquals(admission, host)) admission = null;
    }
    internal void AdmitCallerClose()
    {
        lock (admissionGate)
        {
            if (admission is not null && !ReferenceEquals(admission, CallerClosing))
                throw new InvalidOperationException("Stop and join the active host before closing its Session.");
            admission = CallerClosing;
        }
    }
    internal void VerifyTerminalHost(object host)
    {
        lock (admissionGate)
            if (!ReferenceEquals(admission, host) || !ReferenceEquals(terminalHost, host))
                throw new InvalidOperationException("This run does not own the active terminal Session reservation.");
    }
    internal bool PreparingScene { get; set; } // Canonical owner only.
    private int compositeTreeUpdateDepth;

    // Detached composite replacements can take several checked moves. Keep nested
    // frame/measure calls from observing partially committed placement.
    internal void UpdateCompositeTree(Action update)
    {
        compositeTreeUpdateDepth++;
        try { update(); }
        finally { compositeTreeUpdateDepth--; }
    }

    internal void CheckLayoutAdmission()
    {
        if (compositeTreeUpdateDepth != 0)
            throw new InvalidOperationException("Cannot enter layout or render during a composite tree update.");
    }

    internal ulong LastSceneDoneFrame => state.LastSceneDoneFrame; // Owner only; includes a DONE draft later cancelled.
    internal uint StorageEpoch => state.StorageEpoch; // Owner only.
    internal void RequireNoRetainedDraft() => Invoke(core => core.HasRetainedFrame
        ? throw new InvalidOperationException("Dispose or commit the existing frame draft before starting a host.") : 0);
    public FrameDraft BeginFrame(Color? background = null, bool useMouse = false) => Invoke(_ =>
    {
        if (Hosted || PreparingScene || IsDetached) throw new InvalidOperationException("The scene owns frame submission.");
        CheckLayoutAdmission();
        return BeginSceneFrame(background, useMouse)!;
    });
    internal FrameDraft? BeginSceneFrame(Color? background, bool useMouse, Func<uint>? getExcludedHitNumber = null,
        Func<ot_scene_frame_request, ot_scene_frame_geometry, bool>? handleRequest = null,
        uint layoutRounds = DefaultLayoutRounds, uint hostRequests = DefaultHostRequests, Action? painted = null,
        Func<SceneRecording, ot_scene_paint_slot[], bool>? recordPaint = null,
        Func<bool>? beforePlayback = null) => Invoke(core =>
    {
        if (core.Begin(background ?? Color.Black, useMouse, getExcludedHitNumber, handleRequest, layoutRounds,
                hostRequests, recordPaint, beforePlayback) is not { } draft) return null;
        try
        {
            if (painted is null) managedScene?.LayoutCompleted();
            else painted();
            return new FrameDraft(this, draft.Request, draft.Epoch);
        }
        catch (Exception primary)
        {
            try { core.CancelDraft(draft.Request); }
            catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
            throw;
        }
    });
    internal void MeasureScene() => Invoke(core => { core.MeasureScene(); managedScene?.LayoutCompleted(); return 0; });
    public CellFrame CaptureFrame() => Invoke(core => core.Capture());

    /// <summary>The current overlay intent. The overlay is added by native encoding, after draft capture.</summary>
    public DebugOverlayState DebugOverlay => Invoke(_ => debugOverlay);

    /// <summary>Sets native overlay intent for subsequent frames. Does not submit a frame or write output.</summary>
    public unsafe void SetDebugOverlay(bool enabled, DebugOverlayCorner corner = DebugOverlayCorner.BottomRight) => WithHandle((owner, handle) =>
    {
        if (!Enum.IsDefined(corner)) throw new ArgumentOutOfRangeException(nameof(corner));
        owner.Check(Native.ot_session_set_debug_overlay(owner.Pointer, &handle, enabled ? 1u : 0, (uint)corner),
            "ot_session_set_debug_overlay", handle);
        debugOverlay = new(enabled, corner);
        return 0;
    });

    internal unsafe void UpdateOverlayStats(TimeSpan frameTime, uint fps, TimeSpan callbackTime) => WithHandle((owner, handle) =>
    {
        owner.Check(Native.ot_session_update_stats(owner.Pointer, &handle, frameTime.TotalMilliseconds, fps,
            callbackTime.TotalMilliseconds), "ot_session_update_stats", handle);
        return 0;
    });

    internal unsafe void UpdateOverlayMemory(uint heapUsed, uint heapCommitted) => WithHandle((owner, handle) =>
    {
        owner.Check(Native.ot_session_update_memory_stats(owner.Pointer, &handle, heapUsed, heapCommitted, 0),
            "ot_session_update_memory_stats", handle);
        return 0;
    });

    /// <summary>Ask native to write its presented hit tokens (last digit per cell, or '.') to
    /// hitgrid_&lt;unix-seconds&gt;.txt in the working directory. Native file I/O is best effort.</summary>
    public unsafe void DumpHitGrid() => WithHandle((owner, handle) =>
    {
        owner.Check(Native.ot_session_dump_hit_grid(owner.Pointer, &handle), "ot_session_dump_hit_grid", handle);
        return 0;
    });

    /// <summary>Reads the native presentation counters without painting or waiting for output.</summary>
    public NativeRenderStats GetStats()
    {
        var stats = GetSceneStats();
        return new(stats.frame_count, stats.cells_updated, stats.average_cells_updated,
            TimeSpan.FromMicroseconds(stats.last_frame_time), TimeSpan.FromMicroseconds(stats.average_frame_time),
            stats.render_time_valid != 0 ? TimeSpan.FromMicroseconds(stats.render_time) : null,
            stats.stdout_write_time_valid != 0 ? TimeSpan.FromMicroseconds(stats.stdout_write_time) : null,
            new(stats.work_frame_id, stats.candidate_visits, stats.paint_visits, stats.view_preparations,
                stats.geometry_reads, stats.yoga_solves, stats.feedback_operations, stats.visibility_steps,
                stats.viewport_child_refreshes, stats.overlap_tests, stats.members_painted, stats.member_cells,
                stats.cells_cleared, stats.hit_cells_written, stats.hit_cells_cleared, stats.hit_cells_compared,
                stats.rows_compared, stats.rows_diffed, (FullFrameReasons)stats.full_path_reasons,
                stats.host_requests, stats.layout_rounds, stats.damage_rows));
    }

    internal unsafe void SetSceneDebugFlags(uint flags) => WithHandle((owner, handle) =>
    {
        owner.Check(Native.ot_scene_set_debug_flags(owner.Pointer, &handle, flags), "ot_scene_set_debug_flags", handle);
        return 0;
    });
    internal unsafe ot_scene_stats GetSceneStats() => WithHandle((owner, handle) =>
    {
        ot_scene_stats stats = ot_scene_stats.Init();
        owner.Check(Native.ot_scene_get_stats(owner.Pointer, &handle, &stats), "ot_scene_get_stats", handle);
        return stats;
    });
    public SessionPumpResult Pump() => Control(core => core.Drive());
    /// <summary>After a zero/partial synchronous writer or nonblocking stdout becomes writable,
    /// request a fair bounded owner turn. No active polling or recursive pumping.</summary>
    public void NotifyWritable() => Control(core => { core.Verify(false); core.Schedule(); return 0; });
    /// <summary>Explicit deadline policy. Preserves any outstanding copied prefix and restoration;
    /// it does NOT acknowledge that prefix or imply restoration completed.</summary>
    public void DropOutput() => Control(core => { RequireOutputTransport(); AdmitCallerClose(); core.DropOutput(); return 0; });
    /// <summary>Explicit transport-loss/abandon-restoration policy. Never reports restoration.</summary>
    public void CancelTransport() => Control(core => { RequireOutputTransport(); core.Cancel(); return 0; });
    /// <summary>Process exit fallback ONLY. Still requires ordered delivery; normal disposal uses close/pump.</summary>
    public SessionPumpStatus PumpProcessExit() => Control(core => { RequireOutputTransport(); AdmitCallerClose(); return core.PumpExit(); });

    private void RequireOutputTransport()
    {
        if (IsDetached) throw new InvalidOperationException("A detached scrollback Session has no output transport. Dispose its surface to retire it.");
    }

    public ValueTask CloseAsync(TimeSpan timeout, CancellationToken cancellationToken = default) => CloseCoreAsync(timeout, cancellationToken, host: null);

    private async ValueTask CloseCoreAsync(TimeSpan timeout, CancellationToken cancellationToken, object? host)
    {
        NativeRuntime.VerifyOutsideStandaloneLayoutCallback();
        if (ResourceContext.CheckAccess() || NativeOwnerState.Current is not null)
            throw new InvalidOperationException("Session shutdown cannot join its owner or synchronously cross another owner.");
        if (timeout < TimeSpan.Zero || timeout.TotalMilliseconds > uint.MaxValue - 1) throw new ArgumentOutOfRangeException(nameof(timeout));
        if (host is null) AdmitCallerClose();
        else VerifyTerminalHost(host);
        TimeProvider clock = ResourceContext.Native.State.Clock;
        long started = clock.GetTimestamp();
        try
        {
            if (!state.IsDestroyed || Volatile.Read(ref managedScene) is not null)
            {
                // Bound waiting for the dispatched close as well as its later native pumps.
                Task close = await RequestCloseTurn().WaitAsync(timeout, clock, cancellationToken).ConfigureAwait(false);
                await close.WaitAsync(Remaining(), clock, cancellationToken).ConfigureAwait(false);
            }
            if (ownsContext) await ResourceContext.CloseAsync(Remaining(), cancellationToken).ConfigureAwait(false);
            GC.SuppressFinalize(this);
        }
        catch (Exception error) when (error is not (TimeoutException or OperationCanceledException))
        {
            if (Interlocked.Exchange(ref sceneRetirementFailure, null) is { } sceneFailure)
                throw new AggregateException(sceneFailure.SourceException, error);
            throw;
        }
        finally { GC.KeepAlive(output); }
        cancellationToken.ThrowIfCancellationRequested();
        Interlocked.Exchange(ref sceneRetirementFailure, null)?.Throw();

        TimeSpan Remaining() => TimeSpan.FromTicks(Math.Max(0, (timeout - clock.GetElapsedTime(started)).Ticks));
    }

    // After a terminal host's bounded graceful attempt fails, wait for explicit abandonment
    // and retirement before releasing its input lease. A copied Stream write may still be in flight.
    internal async Task AbandonTransportAndWaitAsync(object host)
    {
        VerifyTerminalHost(host);
        Task close = await RequestCloseTurn(cancelTransport: true).ConfigureAwait(false);
        try { await close.ConfigureAwait(false); }
        finally { GC.KeepAlive(output); }
    }

    private async Task<Task> RequestCloseTurn(bool cancelTransport = false)
    {
        bool entered = false;
        try
        {
            return await ResourceContext.Native.ControlAsync(_ =>
            {
                entered = true;
                // Emergency transport retirement is also used after a graceful timeout.
                // The host's explicit close owns managed teardown and its error reporting.
                if (!cancelTransport) RetireManagedScene();
                else if (!state.IsDestroyed) state.Cancel();
                return state.BeginClose();
            }).ConfigureAwait(false);
        }
        catch (ObjectDisposedException) when (!entered && ResourceContext.Native.State.IsNativeDestroyed)
        {
            // A whole-Context close overtook this queued turn. Do not touch owner-only
            // managed state until the owner's last work has finished, and never run app cleanup here.
            await ResourceContext.Native.State.ThreadExited.ConfigureAwait(false);
            lock (admissionGate)
            {
                managedScene?.Discard();
                Volatile.Write(ref managedScene, null);
            }
            return Task.CompletedTask;
        }
    }

    private void RetireManagedScene()
    {
        if (managedScene is not { } scene) return;
        try { scene.Retire(); }
        catch (Exception error) { Volatile.Write(ref sceneRetirementFailure, ExceptionDispatchInfo.Capture(error)); }
        finally { Volatile.Write(ref managedScene, null); }
    }
    public void Dispose() => CloseAsync(TimeSpan.FromSeconds(5)).AsTask().GetAwaiter().GetResult();
    public ValueTask DisposeAsync() => CloseAsync(TimeSpan.FromSeconds(5));
    internal void DisposeFromHost(object host, TimeSpan? timeout = null) =>
        CloseCoreAsync(timeout ?? TimeSpan.FromSeconds(5), default, host).AsTask().GetAwaiter().GetResult();

    internal void PostCancel(ot_scene_frame_request ticket)
    {
        NativeSessionState core = state;
        try { _ = ResourceContext.Native.State.InvokeAsync(NativeOperation.Control, _ => { core.CancelDraft(ticket); return 0; }, control: true, defer: true); }
        catch (ObjectDisposedException) { }
    }
    ~NativeSession() => state?.CloseRequestedFromFinalizer();
}
