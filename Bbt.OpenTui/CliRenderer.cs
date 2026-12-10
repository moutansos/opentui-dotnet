using Bbt.OpenTui.Input;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Runtime;
using Bbt.OpenTui.Text;
using System.Runtime.InteropServices;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui;

/// <summary>Hosts one persistent tree on a serialized UI thread. A host can be run once.</summary>
public sealed partial class CliRenderer : IAsyncDisposable
{
    private readonly object gate = new();
    private readonly object admissionIdentity = new();
    private object? activeAdmission;
    private readonly CancellationTokenSource stopping = new();
    private readonly Func<IHostInput>? createInput;
    private readonly bool ownsContext, ownsRenderer;
    private readonly CliRendererOptions options;
    private readonly EventHandler<FocusChangedEventArgs> focusChanged;
    private readonly EventHandler<SelectionChangedEventArgs> selectionChanged;
    private EventHandler<SelectionChangedEventArgs>? selectionHandlers;
    private readonly Action outputObserver;
    private readonly bool? setupAlternateScreen;
    private readonly bool terminalDimensions;
    private readonly bool headlessKittyInput; // Synthetic input can already use Kitty without negotiating on a terminal.
    private readonly int startupCursorReports;
    private readonly bool hostMultiplexer;
    private FrameScheduler? scheduler;
    private HostInputDecoder? decoder;
    private readonly InputShadow? inputShadow;
    private ITimer? capabilityTimer;
    private bool awaitingStartupDa1;
    private int cursorReportsRemaining;
    private TerminalCapabilities? capabilities;
    private bool publishingCapabilities, capabilitiesPulseQueued;
    private readonly Queue<byte[]?> terminalControls = new(); // null = restore modes; at most one pending.
    private bool restoreQueued;
    private ulong? controlsBlockedAt, mouseBlockedAt;
    private const int ReplyQueueLimit = 32, CapabilityPacketLimit = 4096;
    private KittyKeyboardFlags negotiatedKitty;
    private bool useMouse, mouseEnabled, restoreModesOnFocus;
    private bool? terminalFocused;
    private PointerRouter? pointers;
    private int readerGeneration;
    private bool inputPaused;
    private volatile bool transportLost;
    private TaskCompletionSource? completion;
    private Task? disposal;
    private readonly Renderer renderer;
    private bool accepting, disposed;
    private bool acquired, finished, pulseQueued, initialStarted, terminalSetupRequested;
    private IHostInput? input;
    private TerminalSize? pendingResize;
    private Task? inputTask;
    private Task? disconnectWatch;
    private CancellationTokenSource? readerCancellation;
    private PosixSignalRegistration? interruptSignal, terminateSignal;
    private (bool Resume, TaskCompletionSource Completion)? transition;
    private bool resumeSizeSampled;
    private CancellationTokenRegistration cancellationRegistration;
    private NativeOwnerState Owner => Context.ResourceContext.Native.State;

    /// <summary>Creates an owned context and memory backend. No terminal operations are performed.</summary>
    public CliRenderer(int width, int height, CliRendererOptions? options = null)
        : this(CreateScene(width, height, options), null, true, options, initialSize: new(width, height)) { }

    /// <summary>Supplied resources are borrowed and must outlive the host, including asynchronous shutdown.</summary>
    public CliRenderer(Renderer renderer, RenderContext? context = null, CliRendererOptions? options = null)
        : this(BorrowScene(renderer, context, options), renderer, false, options) { }

    private static RenderContext BorrowScene(Renderer renderer, RenderContext? context, CliRendererOptions? options)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        if (context is not null) return context;
        Validate(options);
        return RenderContext.ForSession(renderer.Session);
    }

    private static RenderContext CreateScene(int width, int height, CliRendererOptions? options)
    {
        var settings = Validate(options);
        return new(new NativeSession(width, InitialViewportHeight(height, settings), timeProvider: settings.TimeProvider));
    }

    private static int InitialViewportHeight(int height, CliRendererOptions settings)
    {
        if (settings.ScreenMode != ScreenMode.SplitFooter) return height;
        ArgumentOutOfRangeException.ThrowIfGreaterThan(height, ushort.MaxValue);
        return Math.Min(height, settings.FooterHeight);
    }

    private static CliRendererOptions Validate(CliRendererOptions? options)
    {
        options ??= new();
        ArgumentNullException.ThrowIfNull(options.TimeProvider);
        ArgumentNullException.ThrowIfNull(options.Input);
        if (!Enum.IsDefined(options.SynchronizedOutput)) throw new ArgumentOutOfRangeException(nameof(options.SynchronizedOutput));
        if (options.KittyImageTransport is { } imageTransport && !Enum.IsDefined(imageTransport))
            throw new ArgumentOutOfRangeException(nameof(options.KittyImageTransport));
        if (options.ScreenMode is { } screen && !Enum.IsDefined(screen)) throw new ArgumentOutOfRangeException(nameof(options.ScreenMode));
        if (options.ExternalOutputMode is { } external && !Enum.IsDefined(external)) throw new ArgumentOutOfRangeException(nameof(options.ExternalOutputMode));
        if (!Enum.IsDefined(options.ConsoleMode)) throw new ArgumentOutOfRangeException(nameof(options.ConsoleMode));
        ArgumentNullException.ThrowIfNull(options.ConsoleOverlay);
        options.ConsoleOverlay.Validate();
        ArgumentOutOfRangeException.ThrowIfLessThan(options.FooterHeight, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.FooterHeight, ushort.MaxValue);
        if (options.ExternalOutputMode == ExternalOutputMode.CaptureStdout && options.ScreenMode != ScreenMode.SplitFooter)
            throw new ArgumentException("Stdout capture requires split-footer mode.", nameof(options));
        options.Input.Validate();
        ArgumentOutOfRangeException.ThrowIfLessThan(options.TargetFps, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.TargetFps, 1000);
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxStatSamples);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.MaxStatSamples, 4096);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MemorySnapshotInterval, TimeSpan.Zero);
        if (options.DebugOverlayCorner is { } corner && !Enum.IsDefined(corner))
            throw new ArgumentOutOfRangeException(nameof(options.DebugOverlayCorner));
        ArgumentOutOfRangeException.ThrowIfZero(options.MaxLayoutRounds);
        ArgumentOutOfRangeException.ThrowIfZero(options.MaxHostRequests);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.MaxLayoutRounds, NativeSession.DefaultLayoutRounds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.MaxHostRequests, NativeSession.DefaultHostRequests);
        return options;
    }

    internal CliRenderer(RenderContext context, Renderer? renderer, bool ownsContext, CliRendererOptions? options,
        Func<IHostInput>? createInput = null, bool? setupAlternateScreen = null, bool terminalDimensions = false,
        int startupCursorReports = 3, bool hostMultiplexer = false, TerminalSize? initialSize = null, bool headlessKittyInput = false)
    {
        this.options = Validate(options);
        initialOverlayEnabled = this.options.DebugOverlayEnabled ?? ReadOverlayEnvironment();
        ScreenMode = this.options.ScreenMode ?? (setupAlternateScreen == false ? ScreenMode.MainScreen : ScreenMode.AlternateScreen);
        ExternalOutputMode = this.options.ExternalOutputMode ?? (ScreenMode == ScreenMode.SplitFooter ? ExternalOutputMode.CaptureStdout : ExternalOutputMode.Passthrough);
        if (ScreenMode == ScreenMode.SplitFooter && !ownsContext)
            throw new ArgumentException("Split-footer mode requires the host to own its scene's Session.", nameof(options));
        if (this.options.Input.ParserMode == TerminalInputParserMode.Shadow) inputShadow = new();
        if (setupAlternateScreen is not null && !ownsContext)
            throw new ArgumentException("Terminal setup requires the host to own the scene's Session.", nameof(ownsContext));
        if (headlessKittyInput && (setupAlternateScreen is not null || terminalDimensions || createInput is null))
            throw new ArgumentException("Headless Kitty input requires a supplied input source without terminal setup.", nameof(headlessKittyInput));
        this.headlessKittyInput = headlessKittyInput;
        if (renderer is not null && !ReferenceEquals(context.Session, renderer.Session))
            throw new InvalidOperationException("Renderer and scene must share the same Session.");
        if (setupAlternateScreen is not null) context.Session.ClaimHostTerminal(admissionIdentity);
        this.renderer = renderer ?? new(context.Session);
        ownsRenderer = renderer is null;
        this.createInput = createInput;
        this.setupAlternateScreen = setupAlternateScreen is null ? null : ScreenMode == ScreenMode.AlternateScreen;
        this.terminalDimensions = terminalDimensions;
        this.startupCursorReports = startupCursorReports;
        this.hostMultiplexer = hostMultiplexer;
        useMouse = this.options.Input.UseMouse;
        this.ownsContext = ownsContext;
        Context = context;
        if (this.options.ConsoleMode == ConsoleMode.Overlay) ConsoleOverlay = new(this, this.options.ConsoleOverlay);
        AnimationClock = new(context, this.options.TimeProvider, () => scheduler?.UpdateSchedule());
        RendererState initial = context.Session.RendererState;
        viewport = MakeViewport(initialSize?.Width ?? initial.Width, initialSize?.Height ?? initial.Height, this.options.FooterHeight);
        if (initial.Height != viewport.FooterRows) context.Session.ResizeRenderer(viewport.Columns, viewport.FooterRows);
        footerHeight = this.options.FooterHeight;
        ExternalOutputWriter = new HostOutputWriter(this);
        focusChanged = (_, change) =>
            Context.NotifyFocusSubscribers(this, FocusChanged, change, change.Current, () => stopping.IsCancellationRequested);
        selectionChanged = (_, change) => Context.Selection.NotifySubscribers(this, selectionHandlers, change,
            () => stopping.IsCancellationRequested);
        outputObserver = QueueOutputPulse;
    }

    /// <summary>Defers terminal setup until RunAsync. The native backend owns ANSI setup/restoration;
    /// the managed input source owns the process terminal's input and console modes. On Windows,
    /// keep the stdout handle present at creation open until the renderer is disposed.</summary>
    public static CliRenderer CreateTerminal(bool alternateScreen = true, CliRendererOptions? options = null)
    {
        SessionOutput output = SessionOutput.HostedStandardOutput(posted: options?.ScreenMode == ScreenMode.SplitFooter);
        return CreateTerminal(output, () => new TerminalInput(output.Windows), alternateScreen, options, terminalDimensions: true);
    }

    internal static CliRenderer CreateTerminal(SessionOutput output, Func<IHostInput> input, bool alternateScreen,
        CliRendererOptions? options, bool terminalDimensions = false, int width = 1, int height = 1, SessionOptions? sessionOptions = null)
    {
        var settings = Validate(options);
        var environment = settings.Environment?.ToArray() ?? (terminalDimensions && settings.Remote != true ? LocalEnvironment() : []);
        SessionRendererOptions hints = new()
        {
            Environment = environment,
            RemoteMode = settings.Remote switch { true => SessionRemoteMode.Remote, false => SessionRemoteMode.Local, _ => SessionRemoteMode.Auto },
        };
        bool skipWidthProbes = environment.Any(pair => pair.Key == "OPENTUI_FORCE_EXPLICIT_WIDTH" && pair.Value is "0" or "false");
        bool multiplexer = terminalDimensions && new[] { "TMUX", "STY", "ZELLIJ" }.Any(key => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key)));
        RenderContext scene = new(new NativeSession(width, InitialViewportHeight(height, settings), output, sessionOptions, hints, settings.TimeProvider));
        return new(scene, null, true, settings, input, alternateScreen, terminalDimensions, skipWidthProbes ? 1 : 3, multiplexer, new(width, height));
    }

    // Same detection allowlist as pinned Core. Neither an explicit client map nor Remote=true
    // implicitly forwards the process environment; a host multiplexer is a separate hint.
    private static KeyValuePair<string, string>[] LocalEnvironment() =>
        (from key in new[] { "TMPDIR", "SSH_CONNECTION", "SSH_CLIENT", "SSH_TTY", "MOSH_CONNECTION", "TMUX", "ZELLIJ", "ZELLIJ_SESSION_NAME",
            "ZELLIJ_PANE_ID", "TERM", "OPENTUI_GRAPHICS", "OPENTUI_IMAGE_PROTOCOL", "TERM_PROGRAM", "TERM_PROGRAM_VERSION", "TERM_FEATURES",
            "VTE_VERSION", "XTERM_VERSION", "KONSOLE_VERSION", "FORCE_HYPERLINK", "ALACRITTY_SOCKET", "ALACRITTY_LOG", "COLORTERM",
            "TERMUX_VERSION", "VHS_RECORD", "OPENTUI_FORCE_WCWIDTH", "OPENTUI_FORCE_UNICODE", "OPENTUI_FORCE_NOZWJ", "OPENTUI_FORCE_EXPLICIT_WIDTH",
            "OPENTUI_NOTIFICATION_PROTOCOL", "OPENTUI_NOTIFICATIONS", "WT_SESSION", "STY", "WSL_DISTRO_NAME", "WSL_INTEROP" }
         let value = Environment.GetEnvironmentVariable(key) where value is not null select KeyValuePair.Create(key, value)).ToArray();

    public RenderContext Context { get; }
    public KittyImageTransport KittyImageTransport
    {
        get => Context.Session.KittyImageTransport;
        set => Context.Session.KittyImageTransport = value;
    }
    public KittyImageTransportStatus KittyImageTransportStatus => Context.Session.KittyImageTransportStatus;
    public void CancelKittyImageTransport() => Context.Session.CancelKittyImageTransport();
    internal Renderer Backend => renderer;
    public Renderable Root => Context.Root;
    /// <summary>The context's single focused renderable, or null. Not terminal window focus.</summary>
    public Renderable? Focused => Context.Focused;
    public bool CheckAccess() => Context.ResourceContext.CheckAccess();
    public void VerifyAccess()
    {
        if (!CheckAccess() || !acquired) throw new InvalidOperationException("This operation requires the owner during an active host run.");
        Owner.VerifyOperation(NativeOperation.Mutation);
    }

    /// <summary>Delivered on the UI thread after the viewport is resized, before the next paint.
    /// Includes initial viewport dimensions. Handler failures stop the host and fault RunAsync.</summary>
    public event EventHandler<TerminalSize>? Resized;
    /// <summary>Delivered on the Context owner at the frame's actual presentation endpoint.</summary>
    public event EventHandler<FrameRenderedEventArgs>? FrameRendered;
    /// <summary>Delivered on the Context owner after native commit, including Pending, Skipped and Failed.
    /// A preparation cancelled or failed before commit does not raise this event.</summary>
    public event EventHandler<FrameRenderedEventArgs>? FrameAttempted;
    /// <summary>Normalized presses/repeats, on the UI thread. PreventDefault does not stop listeners.</summary>
    public event EventHandler<KeyEventArgs>? KeyDown;
    /// <summary>Normalized releases: kitty keyboard with EventTypes negotiated, or injected events. Legacy bytes cannot report releases.</summary>
    public event EventHandler<KeyEventArgs>? KeyUp;
    internal event Action<KeyEventArgs>? PreviewKey;
    internal event Action? OwnerRunEnded;
    internal TimeProvider OwnerClock => options.TimeProvider;
    internal bool IsRunEnded => finished || Context.IsDisposed;
    internal bool InputDispatchInterrupted => stopping.IsCancellationRequested || TryStopOnTerminalCancellation();
    internal bool HasKittyInput => headlessKittyInput || capabilities?.KittyKeyboard == true;
    /// <summary>One logical bracketed paste, including complete Unicode text.</summary>
    public event EventHandler<PasteEventArgs>? Paste;
    /// <summary>Terminal mouse reports, on the UI thread, while <see cref="UseMouse"/> is true.</summary>
    public event EventHandler<MouseEventArgs>? Mouse;
    /// <summary>Terminal window focus changes (DEC mode 1004), deduplicated. Not widget focus.</summary>
    public event EventHandler<TerminalFocusEventArgs>? TerminalFocusChanged;
    /// <summary>The tree's focused renderable changed. Raised after the previous node's blur and the new node's focus notification.</summary>
    public event EventHandler<FocusChangedEventArgs>? FocusChanged;
    /// <summary>Effective selection changes during this host's run. The Context publishes the same snapshot.</summary>
    public event EventHandler<SelectionChangedEventArgs>? Selection
    {
        add { lock (gate) { if (value is not null && selectionHandlers?.GetInvocationList().Contains(value) != true) selectionHandlers += value; } }
        remove { lock (gate) selectionHandlers -= value; }
    }

    /// <summary>Gets the shared selection on the owner during an active run.</summary>
    public SelectionChangedEventArgs? GetSelection() { VerifySelectionAccess(); return Context.Selection.GetSelection(); }

    public void ClearSelection() { VerifySelectionAccess(); Context.Selection.Clear(); }

    /// <summary>Starts selection at the given presented screen cell.</summary>
    public bool StartSelection(Renderable target, CellPoint position, SelectionBehavior behavior = SelectionBehavior.Cell)
    {
        VerifySelectionAccess();
        return Context.Selection.Start(target, position, behavior);
    }

    public void UpdateSelection(CellPoint position, bool finishDragging = false)
    {
        VerifySelectionAccess();
        Context.Selection.Update(position, finishDragging);
    }

    private void VerifySelectionAccess()
    {
        VerifyAccess();
        if (stopping.IsCancellationRequested || inputPaused || Context.Session.PreparingScene)
            throw new InvalidOperationException("Host selection requires an active, unpaused run outside frame preparation.");
    }
    /// <summary>Raised on the UI thread when a processed terminal reply changes the native capability snapshot.</summary>
    public event EventHandler<TerminalCapabilities>? CapabilitiesChanged;
    /// <summary>Reads and clears bounded, ordered shadow-parser differences, including those finalized at shutdown.
    /// Shadow comparisons do not invoke any input, diagnostic or terminal-control handlers.</summary>
    public InputParserDifferences DrainInputParserDifferences() => inputShadow?.Drain() ?? new([], 0);
    internal event Action<ReadOnlyMemory<byte>>? InputReceived;

    internal void InjectInput(ReadOnlyMemory<byte> bytes)
    {
        VerifyAccess();
        if (!scheduler!.CanDispatchInput() || (inputPaused && transition is not { Resume: true })) return;
        InputReceived?.Invoke(bytes);
        UpdateKittyImageReplyExpectation();
        decoder!.Feed(bytes.Span);
    }

    internal void InjectInput(InputEventArgs input)
    {
        VerifyAccess();
        DispatchInput(input.Copy(), wire: false);
    }

    internal void CompleteInput() { VerifyAccess(); if (scheduler!.CanDispatchInput() && !inputPaused) decoder!.Complete(); }

    /// <summary>Passive owner-thread observation, including work waiting on startup or terminal I/O.</summary>
    internal (SchedulerState Scheduler, bool Ending, bool HasDeferredWork, bool FinishingTransition) PendingWork
    {
        get
        {
            Owner.VerifyOwner();
            bool ending;
            lock (gate) ending = !accepting;
            // Initial resize/capability callbacks run before the scheduler is ready to paint.
            return (acquired ? scheduler!.State : default, ending,
                 !ending && (scheduler?.IsReady != true || scheduler.HasDeferredVideoObservation || pendingResize is not null || transition is not null ||
                     terminalControls.Count != 0 || mouseBlockedAt is not null || splitOutput.Count != 0),
                !ending && transition is { Resume: false } && inputTask is not null);
        }
    }

    private void DispatchInput(InputEventArgs input, bool wire = true)
    {
        bool routeMouse = input is MouseEventArgs && useMouse;
        long mouseEpoch = routeMouse ? pointers!.MouseEpoch : 0;
        if (!scheduler!.CanDispatchInput(publishDuePresentation: routeMouse || (ConsoleOverlay is not null && input is KeyEventArgs))) return;
        if (inputPaused && input is not TerminalReplyEventArgs) return;
        switch (input)
        {
            case KeyEventArgs { Key: "c", Modifiers: KeyModifiers.Control, Kind: KeyEventKind.Press } when options.ExitOnCtrlC:
                Stop(); break;
            case KeyEventArgs key:
                if (!wire || !HandleRawInput(key.RawBytes)) NotifyInput(key.Kind == KeyEventKind.Release ? KeyUp : KeyDown, key);
                break;
            case PasteEventArgs paste: NotifyInput(Paste, paste); break;
            case MouseEventArgs mouse:
                if (routeMouse && useMouse) pointers?.Dispatch(this, mouse, Mouse, mouseEpoch, presentedSplitOffset,
                    ScreenMode == ScreenMode.SplitFooter ? new(Width, splitRepaintPending ? 0 : Height) : null);
                else if (wire && !routeMouse) HandleRawInput(mouse.RawBytes);
                break;
            case TerminalFocusEventArgs focus: ChangeTerminalFocus(focus); break;
            case TerminalReplyEventArgs reply:
                if (!ProcessReply(reply) && wire && !inputPaused)
                    HandleRawInput(reply.Bytes, reply.Bytes.AsSpan().StartsWith("\x1b]"u8));
                break;
        }
        if (!TryStopOnTerminalCancellation() && !stopping.IsCancellationRequested &&
            (Context.Session.OutputFailure is not null || !Context.Session.AcceptsSceneOperations))
            scheduler.CanDispatchInput();
    }

    internal bool TryStopOnTerminalCancellation()
    {
        var session = Context.Session;
        if (setupAlternateScreen is null || session.AcceptsSceneOperations ||
            (!session.TransportCancellationPending && session.TerminalState != TerminalState.Cancelled)) return false;
        transportLost = true;
        RequestStop();
        return true;
    }

    private void ChangeTerminalFocus(TerminalFocusEventArgs focus)
    {
        // Some terminals drop DEC private modes while unfocused; re-send them when focus returns.
        if (!focus.IsFocused) restoreModesOnFocus = true;
        else if (restoreModesOnFocus)
        {
            restoreModesOnFocus = false;
            if (!restoreQueued && Context.Session.TerminalState == TerminalState.Active)
            {
                terminalControls.Enqueue(null);
                restoreQueued = true;
                FlushTerminalControls();
            }
        }
        if (terminalFocused == focus.IsFocused) return;
        terminalFocused = focus.IsFocused;
        if (!focus.IsFocused) pointers?.ForgetForwardedPresses();
        NotifyInput(TerminalFocusChanged, focus);
    }

    private bool ProcessReply(TerminalReplyEventArgs reply)
    {
        if (reply.Kind == TerminalReplyKind.Fragment) return true;
        // Graphics file replies and capability-probe APCs share the introducer. Give
        // native transport first refusal; an unrecognized ID can still be a capability reply.
        if (reply.Bytes.Length <= CapabilityPacketLimit && reply.Bytes.AsSpan().StartsWith("\x1b_G"u8) &&
            Context.Session.ProcessOwnedKittyImageReply(reply.Bytes) != KittyImageReply.Ignored)
        {
            UpdateKittyImageReplyExpectation();
            return true;
        }
        if (reply.Kind == TerminalReplyKind.Other) return HandleTerminalServiceReply(reply.Bytes);
        if (reply.Kind == TerminalReplyKind.CursorPosition)
        {
            if (cursorReportsRemaining == 0) return false;
            if (awaitingSplitSeed && splitSeed is null)
            {
                splitSeed = CursorReportRow(reply.Bytes);
                QueueOutputPulse();
            }
            cursorReportsRemaining--;
            UpdateInputExpectations();
        }
        else if (reply.Kind == TerminalReplyKind.Capability && awaitingStartupDa1 && TerminalReply.IsDa1(reply.Bytes))
        {
            // This is an input boundary, not a control-output delivery fence. End expectations
            // immediately, even if the ordered native control queue has to retry this packet.
            EndStartupReplies();
        }
        if (reply.Bytes.Length <= CapabilityPacketLimit && terminalControls.Count - (restoreQueued ? 1 : 0) < ReplyQueueLimit)
        {
            terminalControls.Enqueue(reply.Bytes); // The parser (or normalized injection) already owns a byte[] copy.
            FlushTerminalControls();
        }
        return true;
    }

    private void FlushTerminalControls()
    {
        NativeSession session = Context.Session;
        if (controlsBlockedAt == session.DeliveryVersion && !session.OutputIdle) return;
        while (!stopping.IsCancellationRequested && terminalControls.TryPeek(out byte[]? bytes))
        {
            bool accepted = false;
            if (session.TerminalState is TerminalState.Active or TerminalState.SettingUp or TerminalState.Resuming)
            {
                try
                {
                    if (bytes is not null) session.ProcessOwnedCapabilityResponse(bytes);
                    else session.RestoreTerminalModes();
                    accepted = true;
                }
                catch (NativeException error) when (error.Error.Status == OT_OUTPUT_BACKPRESSURE ||
                    (bytes is not null && error.Error.Status == OT_INVALID_PHASE))
                {
                    // The pinned ABI rejects atomically. A full queue or unpublished setup query can
                    // clear on delivery. An identical rejection against checked IDLE cannot.
                    if (!session.OutputIdle) { controlsBlockedAt = session.DeliveryVersion; return; }
                }
                catch (NativeException error) when (bytes is not null && error.Error.Status is OT_INVALID_ARGUMENT or OT_CONTROL_PACKET_LIMIT)
                { /* The managed classifier also recognizes unsupported/invalid replies. */ }
            }
            terminalControls.Dequeue();
            controlsBlockedAt = null;
            if (bytes is null) restoreQueued = false;
            else if (accepted) RefreshProtocols(notify: true);
        }
    }

    private void DiscardTerminalControls()
    {
        terminalControls.Clear();
        restoreQueued = false;
        controlsBlockedAt = mouseBlockedAt = null;
    }

    private void RefreshProtocols(bool notify = false)
    {
        TerminalCapabilities? previous = capabilities;
        TerminalCapabilities latest = Context.Session.Capabilities;
        if (previous == latest) return;
        capabilities = latest;
        negotiatedKitty = capabilities.KittyKeyboard ? (KittyKeyboardFlags)capabilities.KittyKeyboardFlags : KittyKeyboardFlags.None;
        UpdateInputExpectations();
        if (terminalSetupRequested) QueueOutputPulse();
        if (!notify || previous is null) return;
        scheduler?.RequestFullRepaint(); // Detected output features (sync, explicit width…) change the encoding.
        if (capabilitiesPulseQueued) return;
        if (!publishingCapabilities) PublishCapabilities();
        else
        {
            capabilitiesPulseQueued = true;
            Deliver(() => { capabilitiesPulseQueued = false; PublishCapabilities(); });
        }
    }

    private void PublishCapabilities()
    {
        if (CapabilitiesChanged is not { } handlers) return;
        TerminalCapabilities snapshot = capabilities!;
        publishingCapabilities = true;
        try
        {
            foreach (EventHandler<TerminalCapabilities> handler in handlers.GetInvocationList())
            {
                if (stopping.IsCancellationRequested || TryStopOnTerminalCancellation() || !ReferenceEquals(snapshot, capabilities)) break;
                handler(this, snapshot);
            }
        }
        finally { publishingCapabilities = false; }
    }

    private void ExpectStartupReplies()
    {
        startupThemeOutstanding = true; // Native setup sends OSC 10/11 even without the DA1 sentinel.
        awaitingStartupDa1 = options.Input.CapabilityTimeout > TimeSpan.Zero;
        cursorReportsRemaining = awaitingStartupDa1 ? startupCursorReports : 0;
        UpdateInputExpectations();
    }

    private void UpdateInputExpectations() => decoder!.Expect(awaitingStartupDa1, cursorReportsRemaining,
        headlessKittyInput || negotiatedKitty != KittyKeyboardFlags.None, startupThemeOutstanding || themeOutstanding || paletteProbe is { IndexedSent: > 0 },
        pixelOutstanding && !pixelExpired, Context.Session.AwaitingKittyImageReply);

    private void UpdateKittyImageReplyExpectation()
    {
        if (decoder!.ExpectingKittyImageReply != Context.Session.AwaitingKittyImageReply) UpdateInputExpectations();
    }

    private void EndStartupReplies()
    {
        if (awaitingSplitSeed && splitSeed is null) { splitSeed = 0; QueueOutputPulse(); }
        capabilityTimer?.Dispose();
        capabilityTimer = null;
        awaitingStartupDa1 = false;
        cursorReportsRemaining = 0;
        UpdateInputExpectations();
        QueueOutputPulse();
    }

    private void ArmCapabilityTimeout()
    {
        if (!awaitingStartupDa1) return;
        capabilityTimer = options.TimeProvider.CreateTimer(_ => Deliver(() =>
        {
            if (!awaitingStartupDa1 || !scheduler!.CanDispatchInput()) return;
            // Both deadlines can be due on this turn even if the Escape callback is still queued.
            decoder!.SettleDueManagedStartupPrefix();
            EndStartupReplies();
            decoder.StartupBackstop();
        }), null, options.Input.CapabilityTimeout, Timeout.InfiniteTimeSpan);
    }

    private void ApplyMouse()
    {
        NativeSession session = Context.Session;
        if (!acquired || useMouse == mouseEnabled || session.TerminalState != TerminalState.Active ||
            (mouseBlockedAt == session.DeliveryVersion && !session.OutputIdle)) return;
        try
        {
            if (useMouse) session.EnableMouse(options.Input.MouseMovement);
            else session.DisableMouse();
        }
        catch (NativeException error) when (error.Error.Status == OT_OUTPUT_BACKPRESSURE && !session.OutputIdle)
        { mouseBlockedAt = session.DeliveryVersion; return; }
        mouseBlockedAt = null;
        mouseEnabled = useMouse;
    }

    /// <summary>Requests mouse reporting. Initially <c>options.Input.UseMouse</c>. Set before RunAsync or on the UI thread.
    /// Disabling cancels pointer capture and clears the decoder's pressed buttons. Reports already in flight are discarded.</summary>
    public bool UseMouse
    {
        get => Volatile.Read(ref useMouse);
        set
        {
            VerifyCallbackAdmission();
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (completion is null) { useMouse = value; return; }
            }
            VerifyAccess();
            bool changed = useMouse != value;
            useMouse = value;
            if (!changed) { ApplyMouse(); return; }
            List<Exception> failures = [];
            RenderContext.TryCleanup(() => decoder?.ResetMouse(), failures);
            if (!value)
            {
                RenderContext.TryCleanup(() => { if (ConsoleOverlay?.CancelDrag() == true) RequestRender(); }, failures);
                RenderContext.TryCleanup(() => pointers?.ResetMouse(), failures);
            }
            RenderContext.TryCleanup(ApplyMouse, failures);
            RenderContext.ThrowCleanup(failures);
        }
    }

    /// <summary>The renderer's requested kitty flags once native reports support, otherwise None (legacy/modifyOtherKeys).
    /// Only available on the UI thread while running.</summary>
    public KittyKeyboardFlags NegotiatedKittyKeyboard { get { VerifyAccess(); return negotiatedKitty; } }

    /// <summary>Changes the flags requested from the active terminal. Requires UI access and terminal ownership.</summary>
    public void SetKittyKeyboardFlags(KittyKeyboardFlags flags)
    {
        VerifyAccess();
        if (!terminalSetupRequested || Context.Session.TerminalState != TerminalState.Active)
            throw new InvalidOperationException("Changing kitty flags requires an active terminal owned by this host.");
        Context.Session.SetKittyKeyboardFlags((uint)flags);
        RefreshProtocols(notify: true);
    }

    /// <summary>Last reported terminal focus, or null before any focus report. Only available on the UI thread while running.</summary>
    public bool? TerminalFocused { get { VerifyAccess(); return terminalFocused; } }

    private void NotifyInput<T>(EventHandler<T>? handlers, T input) where T : InputEventArgs
    {
        // Keyboard and paste freeze their target and its listener list at entry. A focus change
        // during delivery never receives this event, and PreventDefault does not skip listeners.
        bool consoleFocused = ConsoleOverlay?.HasFocus == true;
        Renderable? target = !consoleFocused && input is (KeyEventArgs or PasteEventArgs) ? EligibleFocus() : null;
        Delegate[]? widgetHandlers = target?.CaptureInputHandlers(input);
        input.Target = target;
        try
        {
            if (!consoleFocused && input is KeyEventArgs preview && PreviewKey is { } previews)
            {
                foreach (Action<KeyEventArgs> listener in previews.GetInvocationList())
                {
                    listener(preview);
                    if (input.PropagationStopped || InputDispatchInterrupted) return;
                }
            }
            if (handlers is not null)
            {
                foreach (EventHandler<T> handler in handlers.GetInvocationList())
                {
                    handler(this, input);
                    if (input.PropagationStopped || InputDispatchInterrupted) return;
                }
            }
            if (consoleFocused && ConsoleOverlay!.HasFocus && !input.DefaultPrevented &&
                input is KeyEventArgs { Kind: not KeyEventKind.Release } key)
                ConsoleOverlay.HandleKey(key);
            if (target is not null && ConsoleOverlay?.HasFocus != true && ReferenceEquals(Context.Focused, target) && target.IsFocusEligible)
                target.DeliverInput(input, widgetHandlers, () => InputDispatchInterrupted);
        }
        finally
        {
            input.CurrentTarget = null;
        }
    }

    internal Renderable? EligibleFocus()
    {
        Renderable? target = Context.Focused;
        return target is not null && target.IsFocusEligible ? target : null;
    }

    /// <summary>Runs until Stop or cancellation. Cancellation is a normal stop. Startup, Post,
    /// input and rendering failures fault the returned task after shutdown has completed.</summary>
    public Task RunAsync(CancellationToken cancellationToken = default) => RunHostedAsync(null, cancellationToken);

    internal Task RunHostedAsync(Action? mount, CancellationToken cancellationToken)
    {
        VerifyCallbackAdmission();
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            ObjectDisposedException.ThrowIf(Context.IsDisposed, Context);
            if (completion is not null) throw new InvalidOperationException("A host can only run once.");
            if (!Context.Session.TryAcquireHost(admissionIdentity)) throw new InvalidOperationException("The Session already has an active host or is closing.");
            activeAdmission = admissionIdentity;
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            accepting = true;
            PostInternal(() => Initialize(cancellationToken, mount));
            return completion.Task;
        }
    }

    /// <summary>Queues a synchronous callback. An unhandled exception stops the host.</summary>
    public void Post(Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        VerifyCallbackAdmission();
        lock (gate) { VerifyAccepting(); PostInternal(callback); }
    }

    /// <summary>Queues a synchronous callback and observes its failure without stopping the host.
    /// Perform asynchronous work outside the dispatcher, then dispatch the resulting tree mutation.</summary>
    public Task InvokeAsync(Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        VerifyCallbackAdmission();
        bool inline = CheckAccess();
        lock (gate)
        {
            VerifyAccepting();
            if (!inline)
            {
                CancellationToken token = stopping.Token;
                TaskCompletionSource result = new(TaskCreationOptions.RunContinuationsAsynchronously);
                Task turn = Owner.InvokeAsync(NativeOperation.Mutation, _ =>
                {
                    if (token.IsCancellationRequested) result.TrySetCanceled(token);
                    else callback();
                    return 0;
                }, defer: true);
                // Native owner work faults on exceptions (including a user-thrown OCE).
                // A discarded host invocation, on the other hand, must be a cancelled task.
                _ = CompleteInvocationAsync(turn, result);
                return result.Task;
            }
        }
        return Context.ResourceContext.InvokeAsync(callback);
    }

    private static async Task CompleteInvocationAsync(Task turn, TaskCompletionSource result)
    {
        try
        {
            await turn.ConfigureAwait(false);
            result.TrySetResult();
        }
        catch (Exception error) { result.TrySetException(error); }
    }

    private void VerifyAccepting()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!accepting) throw new InvalidOperationException("The host is not running.");
    }

    private static void VerifyCallbackAdmission()
    {
        NativeRuntime.VerifyOutsideStandaloneLayoutCallback();
        NativeOwnerState.Current?.VerifyOperation(NativeOperation.Mutation);
    }

    private void Deliver(Action callback)
    {
        lock (gate)
            if (accepting) PostInternal(callback);
    }

    private Task PostInternal(Action callback) => PostHostTurn(NativeOperation.Mutation, () =>
    {
        try { if (!stopping.IsCancellationRequested) callback(); }
        catch (Exception error) { Finish(error); }
    }, OnWorkRejected);

    private void OnWorkRejected(ObjectDisposedException error)
    {
        lock (gate)
        {
            if (!accepting) return; // A stop that has already claimed admission owns its failure and finish turn.
            accepting = false;
            QueueFinish(error);
        }
    }

    private void QueueFinish(Exception? primary) =>
        _ = PostHostTurn(NativeOperation.Control, () => Finish(primary),
            error => _ = Task.Run(() => FinishWithoutOwnerAsync(primary, error)));

    private Task PostHostTurn(NativeOperation operation, Action callback, Action<ObjectDisposedException> rejected)
    {
        try
        {
            // Always FIFO, even if called by an owner timer/output notification or another callback.
            Task turn = Owner.InvokeAsync(operation, _ =>
            {
                callback();
                return 0;
            }, control: operation == NativeOperation.Control, defer: true);
            return ObserveHostTurnAsync(turn, rejected);
        }
        catch (ObjectDisposedException error)
        {
            rejected(error);
            return Task.CompletedTask;
        }
    }

    private static async Task ObserveHostTurnAsync(Task turn, Action<ObjectDisposedException> rejected)
    {
        // Context close can start in an empty owner queue, admit a deferred control turn
        // during destruction, and reject it at thread exit before its delegate ever ran.
        try { await turn.ConfigureAwait(false); }
        catch (ObjectDisposedException error) { rejected(error); }
    }

    /// <summary>Requests shutdown without disposing the context. Safe from any thread, including callbacks.</summary>
    public void Stop()
    {
        VerifyCallbackAdmission();
        RequestStop();
    }

    internal void NotifyTransportLost()
    {
        transportLost = true;
        RequestStop();
    }

    private void RequestStop()
    {
        lock (gate)
        {
            if (!accepting) return;
            accepting = false;
        }
        Exception? failure = null;
        try { stopping.Cancel(); }
        catch (Exception error) { failure = error; }
        lock (gate) QueueFinish(failure);
    }

    /// <summary>Starts continuous frames within the active run and resumes paused scheduling. Requires UI access.</summary>
    public void Start() { VerifyAccess(); scheduler!.Start(); }

    /// <summary>Suspends automatic frames and frame callbacks, retaining dirty state and live registrations. Dispatch and input continue.</summary>
    public void Pause() { VerifyAccess(); scheduler!.Pause(); }

    /// <summary>Resumes the previous demand-driven or explicitly started mode. Paused time is excluded from callback elapsed time.</summary>
    public void Resume() { VerifyAccess(); scheduler!.Resume(); }

    /// <summary>Suspends an active terminal host. Completes after native restoration, reader shutdown and termios
    /// restoration. Cancellation only cancels the wait once the request is accepted. Await outside callbacks.</summary>
    public Task SuspendAsync(CancellationToken cancellationToken = default) => ChangeTerminalAsync(false, cancellationToken);

    /// <summary>Re-enters raw mode and resumes a suspended terminal host without sending new startup queries.
    /// Completes after native resume and mode changes from pending resize callbacks are delivered. Await outside callbacks.</summary>
    public Task ResumeAsync(CancellationToken cancellationToken = default) => ChangeTerminalAsync(true, cancellationToken);

    private async Task ChangeTerminalAsync(bool resume, CancellationToken cancellationToken)
    {
        VerifyCallbackAdmission();
        cancellationToken.ThrowIfCancellationRequested();
        Task<Task> request;
        lock (gate)
        {
            VerifyAccepting();
            // A callback can enqueue a transition, but the native request must not run inside frame preparation.
            request = Owner.InvokeAsync(NativeOperation.Mutation, _ =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                stopping.Token.ThrowIfCancellationRequested();
                return BeginTerminalTransition(resume);
            }, defer: true);
        }
        // The deferred turn checks cancellation before admission. Once admitted, the transition owns its
        // endpoint independent of this caller (including any other callers sharing that endpoint).
        Task settled = await request.WaitAsync(cancellationToken).ConfigureAwait(false);
        await settled.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private Task BeginTerminalTransition(bool resume)
    {
        if (!terminalSetupRequested || !initialStarted)
            throw new InvalidOperationException("Terminal transitions require completed terminal setup owned by this host.");
        if (transition is { } pending)
            return pending.Resume == resume ? pending.Completion.Task : throw new InvalidOperationException("Another terminal transition is pending.");
        TerminalState phase = Context.Session.TerminalState;
        if (phase == (resume ? TerminalState.Active : TerminalState.Suspended)) return Task.CompletedTask;
        if (phase != (resume ? TerminalState.Suspended : TerminalState.Active))
            throw new InvalidOperationException($"Cannot change terminal state from {phase}.");
        TaskCompletionSource settled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (resume)
        {
            AcquireConsoleCapture(); // A rejected process lease must not touch terminal modes.
            try { input?.EnterRawMode(); Context.Session.ResumeTerminal(); }
            catch (TerminalDisconnectedException)
            {
                transportLost = true;
                Finish();
                return Task.FromCanceled(stopping.Token);
            }
            catch (Exception primary)
            {
                try
                {
                    if (Context.Session.TerminalState != TerminalState.Suspended) Finish(primary);
                    else { input?.LeaveRawMode(); ReleaseConsoleCapture(); }
                }
                catch (Exception cleanup) { Finish(new AggregateException(primary, cleanup)); }
                throw;
            }
            transition = (resume, settled);
            resumeSizeSampled = false;
            try { StartReader(); }
            catch (Exception error) { Finish(error); throw; }
        }
        else
        {
            if (ScreenMode == ScreenMode.SplitFooter) splitSuspendPending = true;
            else Context.Session.SuspendTerminal();
            transition = (resume, settled);
            try
            {
                inputPaused = true;
                scheduler!.SetTerminalPaused(true);
                ++readerGeneration; // Invalidate data/EOF/resize from the old reader, including deferred owner work.
                readerCancellation?.Cancel();
                if (disconnectWatch is null && input?.WatchDisconnectAsync(stopping.Token) is { } watch)
                    disconnectWatch = ObserveDisconnectAsync(watch);
                capabilityTimer?.Dispose();
                capabilityTimer = null;
                awaitingStartupDa1 = false;
                cursorReportsRemaining = 0;
                ResetTerminalServices();
                decoder!.Reset(); // Reset partial sequences and timers; the same decoder is reused on resume.
                terminalFocused = null;
                restoreModesOnFocus = false;
                DiscardTerminalControls();
                ConsoleOverlay?.CancelDrag();
                pointers?.Suspend();
                if (inputTask is { } reader) _ = PulseAfterReaderAsync(reader);
                if (splitSuspendPending) QueueOutputPulse();
            }
            catch (Exception error) { Finish(error); throw; }
        }
        return settled.Task;
    }

    private async Task ObserveDisconnectAsync(Task watch)
    {
        try { await watch.ConfigureAwait(false); }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { return; }
        catch (TerminalDisconnectedException) { /* Some drivers report disconnection as a poll error. */ }
        catch { RequestStop(); throw; }
        transportLost = true;
        RequestStop();
    }

    private async Task PulseAfterReaderAsync(Task reader)
    {
        try { await reader.ConfigureAwait(false); }
        catch (Exception) { /* FinishTransportAsync observes the reader failure. */ }
        Deliver(OnOutputProgress);
    }

    /// <summary>Requests continuous frames until the lease is disposed. Use before RunAsync or on the UI thread.</summary>
    public IDisposable RequestLive() => RegisterLive(null);

    /// <summary>Registers a synchronous pre-layout callback and requests live frames until its lease is disposed.
    /// The first callback after idle/resume receives zero elapsed time. Use before RunAsync or on the UI thread.</summary>
    public IDisposable AddFrameCallback(Action<TimeSpan> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        return RegisterLive(callback);
    }

    private IDisposable RegisterLive(Action<TimeSpan>? callback)
    {
        return Context.Mutate(() =>
        {
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (completion is not null && !accepting) throw new InvalidOperationException("The host is stopping or stopped.");
                return Context.RegisterLive(null, callback, host: this);
            }
        });
    }

    /// <summary>Marks the tree dirty on the UI thread, coalescing mutations into a paced frame.</summary>
    public void RequestRender()
    {
        if (!CheckAccess() || !acquired) throw new InvalidOperationException("This operation requires the owner during an active host run.");
        Context.RequestRender();
    }

    /// <summary>Requests a resize in terminal cells. During preparation or pending presentation, only the latest size
    /// is applied, after the active work and before the next frame.</summary>
    public void Resize(int width, int height)
    {
        VerifyAccess();
        _ = MakeViewport(width, height, FooterHeight);
        QueueResize(new(width, height));
        ApplyPendingResize();
    }

    private void QueueResize(TerminalSize size)
    {
        // The first request fences the current FIFO prefix. Coalescing a newer size must
        // not extend that prefix with writes from later frame or presentation callbacks.
        if (!pendingResize.HasValue) splitResizeEntries = splitOutput.Count;
        pendingResize = size;
        // Resize cannot apply until the old-width prefix has been submitted. A cancelled
        // post-process can have put that work to sleep without consuming the FIFO.
        if (splitResizeEntries != 0) scheduler?.RetryFailedPostProcess();
    }

    private void ApplyPendingResize() => ApplyPendingResizeCore(whileResuming: false);

    private bool ApplyPendingResizeCore(bool whileResuming)
    {
        if (pendingResize is not { } size || applyingResize || !initialStarted || (inputPaused && !whileResuming) || stopping.IsCancellationRequested ||
            Context.Session.PreparingScene || scheduler!.HasUnpublishedFrame ||
            Context.Session.RendererState.FramePending || (splitResizeEntries != 0 && !whileResuming)) return false;
        int resizeEntries = splitResizeEntries;
        pendingResize = null;
        splitResizeEntries = 0;
        applyingResize = true;
        try
        {
            TerminalSize previous = new(TerminalWidth, TerminalHeight);
            if (!ApplyViewport(size)) { pendingResize = size; splitResizeEntries = resizeEntries; return false; }
            if (size != previous && !whileResuming) RequestPixelResolution();
            Context.MarkSelectionGeometryChanged();
            Context.RequestRender();
            Resized?.Invoke(this, new(Width, Height));
            if (pendingResize is not null && !whileResuming) QueueOutputPulse();
            return true;
        }
        finally { applyingResize = false; }
    }

    /// <summary>Returns the last delivered native frame. Call through InvokeAsync while running.</summary>
    public CellFrame CaptureFrame() { VerifyAccess(); return renderer.CaptureFrame(); }

    /// <summary>Native backend capability snapshot. Requires UI access during a run.</summary>
    public TerminalCapabilities Capabilities { get { VerifyAccess(); return renderer!.Capabilities; } }

    private void Initialize(CancellationToken cancellationToken, Action? mount)
    {
        cancellationRegistration = cancellationToken.UnsafeRegister(static self => ((CliRenderer)self!).RequestStop(), this);
        if (stopping.IsCancellationRequested) return;
        Context.Session.RequireNoRetainedDraft();
        acquired = true;
        Context.HostStopping = stopping.Token;
        Context.WidgetFocusChanged += focusChanged;
        Context.Selection.Changed += selectionChanged;
        decoder = new(Context.Session, options.Input, options.TimeProvider,
            action => Deliver(() => { if (scheduler!.CanDispatchInput()) action(); }), input => DispatchInput(input),
            () => stopping.IsCancellationRequested, inputShadow);
        pointers = new(Context, () => stopping.IsCancellationRequested, SchedulePointerHold, ConsoleOverlay);
        Context.HoverReleased += pointers.HoverEnded;
        scheduler = new(Context, this, options, Deliver, frame => FrameAttempted?.Invoke(this, frame), frame =>
        {
            UpdateSplitPosition();
            ConsoleOverlay?.Presented();
            Context.Selection.Presented();
            pointers.Recheck(presentedSplitOffset); // Revalidates admission before the hit query and between callbacks.
            FrameRendered?.Invoke(this, frame);
        }, () => stopping.IsCancellationRequested, ApplyPendingResize);
        InitializeRenderDiagnostics();
        Context.Session.ObserveOutput(outputObserver);
        RefreshProtocols();
        input = createInput?.Invoke();
        input?.Reserve();
        ConsoleOverlay?.Start();
        if (setupAlternateScreen is not null && !stopping.IsCancellationRequested) AcquireConsoleCapture();
        if (terminalDimensions && options.ExitOnSignals)
        {
            interruptSignal = PosixSignalRegistration.Create(PosixSignal.SIGINT, HandleSignal);
            terminateSignal = PosixSignalRegistration.Create(PosixSignal.SIGTERM, HandleSignal);
        }
        if (stopping.IsCancellationRequested) return;
        input?.EnterRawMode();
        if (stopping.IsCancellationRequested) return;
        if (options.KittyImageTransport is { } imageTransport) KittyImageTransport = imageTransport;
        if (setupAlternateScreen is { } alternate)
        {
            TerminalSize size = SampleTerminalSize();
            SetInitialViewport(size, alternate);
            TerminalOptions flags = alternate ? TerminalOptions.AlternateScreen : TerminalOptions.None;
            if (options.Input.CapabilityTimeout > TimeSpan.Zero) flags |= TerminalOptions.ReplySentinel;
            if (useMouse) flags |= TerminalOptions.Mouse | (options.Input.MouseMovement ? TerminalOptions.MouseMovement : 0);
            if (hostMultiplexer) flags |= TerminalOptions.HostMultiplexer;
            flags |= options.SynchronizedOutput switch
            {
                SynchronizedOutputPolicy.Always => TerminalOptions.SyncAlways,
                SynchronizedOutputPolicy.Never => TerminalOptions.SyncNever,
                _ => TerminalOptions.None,
            };
            terminalSetupRequested = true;
            Context.Session.SetupHostTerminal(admissionIdentity, flags, (uint)options.Input.KittyKeyboard);
            mouseEnabled = useMouse;
            awaitingSplitSeed = ScreenMode == ScreenMode.SplitFooter && ExternalOutputMode == ExternalOutputMode.CaptureStdout &&
                options.Input.CapabilityTimeout > TimeSpan.Zero;
            ExpectStartupReplies();
        }
        else if (ScreenMode == ScreenMode.SplitFooter) SetInitialViewport(new(TerminalWidth, TerminalHeight), alternate: false);
        mount?.Invoke();
        if (stopping.IsCancellationRequested) return;
        StartReader(); // The native query pump is already queued, and raw mode precedes all terminal output.
        OnOutputProgress();
    }

    private ITimer SchedulePointerHold(TimeSpan due, Action callback) =>
        options.TimeProvider.CreateTimer(_ => Deliver(() =>
        {
            if (useMouse && !inputPaused && scheduler!.CanDispatchInput()) callback();
        }), null, due, Timeout.InfiniteTimeSpan);

    private void HandleSignal(PosixSignalContext signal)
    {
        signal.Cancel = true;
        RequestStop();
    }

    private TerminalSize SampleTerminalSize() => terminalDimensions && input is TerminalInput terminal
        ? terminal.GetSize() : new(TerminalWidth, TerminalHeight);

    private void StartReader()
    {
        if (input is null) return;
        int generation = ++readerGeneration;
        readerCancellation = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
        CancellationToken token = readerCancellation.Token;
        int received = 0;
        Task reading = input.RunAsync(bytes =>
        {
            if (token.IsCancellationRequested || bytes.IsEmpty) return Task.CompletedTask;
            lock (gate)
            {
                if (!accepting) return Task.CompletedTask;
                byte[] copy = bytes.ToArray();
                Interlocked.Exchange(ref received, 1);
                return PostInternal(() => { if (generation == readerGeneration) InjectInput(copy); });
            }
        }, (size, admitted) =>
        {
            lock (gate)
                return accepting && !token.IsCancellationRequested
                    ? PostInternal(() =>
                    {
                        if (generation != readerGeneration) return;
                        Resize(size.Width, size.Height);
                        admitted?.Invoke();
                    })
                    : Task.CompletedTask;
        }, token);
        inputTask = ObserveInputAsync(reading, generation, token, () => Volatile.Read(ref received) != 0);
    }

    private void QueueOutputPulse()
    {
        if (pulseQueued || !acquired || stopping.IsCancellationRequested) return;
        pulseQueued = true;
        Deliver(() => { pulseQueued = false; OnOutputProgress(); });
    }

    private void OnOutputProgress()
    {
        if (stopping.IsCancellationRequested || TryStopOnTerminalCancellation()) return;
        scheduler!.OutputProgress(); // Expose native output errors during setup as well.
        if (stopping.IsCancellationRequested) return;
        UpdateKittyImageReplyExpectation();
        FlushTerminalControls();
        if (stopping.IsCancellationRequested || TryStopOnTerminalCancellation()) return;
        ApplyMouse();
        if (transition is { } pending)
        {
            if (splitSuspendPending)
            {
                if (!Context.Session.OutputIdle) return;
                if (splitOutput.Any(static item => item is ReplayReset))
                {
                    FlushSplitHead(); // Accepted replay must clear while this host still owns the active screen.
                    return;
                }
                ClearSplitFooter();
                Context.Session.SuspendTerminal();
                splitSuspendPending = false;
            }
            if (Context.Session.TerminalState != (pending.Resume ? TerminalState.Active : TerminalState.Suspended)) return;
            if (!pending.Resume)
            {
                if (inputTask is { IsCompleted: false }) return;
                if (inputTask is { IsFaulted: true }) { Finish(); return; }
                input?.LeaveRawMode();
                ReleaseConsoleCapture();
                readerCancellation?.Dispose();
                readerCancellation = null;
                inputTask = null;
            }
            else
            {
                RefreshProtocols(notify: true);
                // Active fences native resume, not a subsequent control packet. The ABI has no
                // per-control endpoint, so wait for a checked IDLE pump after the correction.
                if (stopping.IsCancellationRequested || TryStopOnTerminalCancellation() ||
                    useMouse != mouseEnabled || !Context.Session.OutputIdle) return;
                if (!resumeSizeSampled)
                {
                    resumeSizeSampled = true;
                    if (terminalDimensions) QueueResize(SampleTerminalSize());
                }
                bool resized = ApplyPendingResizeCore(whileResuming: true);
                // Resized may accept controls or stop/revoke the host. Keep input and frames
                // paused until those controls settle as well. The applied resize is consumed;
                // another pump does not repeat its callbacks or resample the terminal size.
                if (stopping.IsCancellationRequested || TryStopOnTerminalCancellation() ||
                    useMouse != mouseEnabled || !Context.Session.OutputIdle) return;
                if (pendingResize is not null)
                {
                    // A handler can request another size. Defer it rather than nesting callbacks;
                    // if none was applied, the earlier presentation will supply the next pulse.
                    if (resized) QueueOutputPulse();
                    return;
                }
                decoder!.Reset(); // Bytes admitted during resume must not leave typing fragments behind its fence.
                UpdateInputExpectations();
                inputPaused = false;
                RequestPixelResolution();
                themeRequested = true;
                scheduler.RequestFullRepaint();
                scheduler.SetTerminalPaused(false);
            }
            if (stopping.IsCancellationRequested) return; // A resize/capability callback stopped the run.
            transition = null;
            pending.Completion.TrySetResult();
        }
        if (initialStarted) { PumpTerminalServices(); return; }
        if (Context.Session.TerminalState != TerminalState.Uninitialized && !Context.Session.TerminalReady.IsCompletedSuccessfully) return;
        if (!FinishSplitStartup()) return;
        RendererState size = Context.Session.RendererState;
        if (ScreenMode != ScreenMode.SplitFooter)
            viewport = MakeViewport(size.Width, size.Height, FooterHeight);
        initialStarted = true;
        RefreshProtocols(notify: true);
        if (stopping.IsCancellationRequested || TryStopOnTerminalCancellation()) return;
        ApplyMouse();
        ArmCapabilityTimeout();
        RequestPixelResolution();
        if (pendingResize.HasValue && !size.FramePending) ApplyPendingResize();
        else Resized?.Invoke(this, new(Width, Height));
        scheduler.RenderInitial();
    }

    private bool TryBeginFinish()
    {
        lock (gate)
        {
            if (finished) return false;
            finished = true;
            accepting = false;
            return true;
        }
    }

    private void Finish(Exception? primary = null)
    {
        if (!TryBeginFinish()) return;
        if (terminalDimensions && (primary is TerminalDisconnectedException ||
            (IsOutputLoss(primary) && ReferenceEquals(primary, Context.Session.OutputFailure))))
        {
            transportLost = true;
            primary = null;
        }
        List<Exception> errors = primary is null ? [] : [primary];
        FinishManagedRun(errors);
        if (acquired)
        {
            RenderContext.TryCleanup(() => Context.Session.ObserveOutput(null), errors);
            Context.WidgetFocusChanged -= focusChanged;
            Context.Selection.RemoveHostSubscriber(selectionChanged);
            if (pointers is not null) Context.HoverReleased -= pointers.HoverEnded;
            pointers = null;
            RenderContext.TryCleanup(() => Context.SetCaptured(null), errors);
            RenderContext.TryCleanup(() => Context.Selection.Finish(), errors);
            Context.HostStopping = default;
            if (mouseEnabled && setupAlternateScreen is null)
                RenderContext.TryCleanup(renderer.DisableMouse, errors);
            acquired = false;
        }
        RenderContext.TryCleanup(() => Context.ReleaseLive(this), errors);
        foreach (ScrollbackSurface surface in scrollbackSurfaces.ToArray())
            RenderContext.TryCleanup(surface.Dispose, errors);
        if (ownsRenderer) RenderContext.TryCleanup(renderer.Dispose, errors); // This facade only borrows the Session.
        _ = FinishTransportAsync(errors);
    }

    private void FinishManagedRun(List<Exception> errors, ObjectDisposedException? ownerError = null)
    {
        RenderContext.TryCleanup(stopping.Cancel, errors);
        var ended = OwnerRunEnded;
        OwnerRunEnded = null;
        PreviewKey = null;
        if (ownerError is null && ended is not null)
            foreach (Action listener in ended.GetInvocationList()) RenderContext.TryCleanup(listener, errors);
        cancellationRegistration.Unregister();
        if (ownerError is null) transition?.Completion.TrySetCanceled(stopping.Token);
        else transition?.Completion.TrySetException(ownerError);
        transition = null;
        DiscardTerminalControls();
        RenderContext.TryCleanup(ResetTerminalServices, errors);
        themeReady.TrySetResult(ThemeMode);
        lock (gate) ClearRawInputHandlers();
        RenderContext.TryCleanup(() => capabilityTimer?.Dispose(), errors);
        RenderContext.TryCleanup(() => splitSeedTimer?.Dispose(), errors);
        RenderContext.TryCleanup(() => decoder?.Dispose(), errors);
        RenderContext.TryCleanup(() => scheduler?.Dispose(), errors);
        AnimationClock.Clear();
        postProcesses.Clear();
        pendingResize = null;
    }

    private async Task FinishTransportAsync(List<Exception> errors)
    {
        try { if (inputTask is not null) await inputTask.ConfigureAwait(false); }
        catch (Exception error) { if (!errors.Contains(error)) errors.Add(error); }
        try { if (disconnectWatch is not null) await disconnectWatch.ConfigureAwait(false); }
        catch (Exception error) { if (!errors.Contains(error)) errors.Add(error); }
        await FinishConsoleAsync(errors).ConfigureAwait(false);
        try
        {
            if (ScreenMode == ScreenMode.SplitFooter || terminalSetupRequested)
            {
                TimeSpan grace = TimeSpan.FromSeconds(5);
                long started = options.TimeProvider.GetTimestamp();
                TimeSpan Remaining() => TimeSpan.FromTicks(Math.Max(0, (grace - options.TimeProvider.GetElapsedTime(started)).Ticks));
                bool split = ScreenMode == ScreenMode.SplitFooter;
                if (split) await FinishSplitOutputAsync(errors, Remaining).ConfigureAwait(false);
                if (terminalSetupRequested)
                {
                    if (terminalDimensions && IsOutputLoss(Context.Session.OutputFailure)) transportLost = true;
                    bool expired = split && Remaining() == TimeSpan.Zero;
                    if (expired && !transportLost && !errors.Any(static error => error is TimeoutException))
                        errors.Add(new TimeoutException("The split-footer terminal shutdown exceeded its graceful deadline."));
                    if (transportLost || expired) await Context.Session.AbandonTransportAndWaitAsync(admissionIdentity).ConfigureAwait(false);
                    await Task.Run(() => Context.DisposeFromHost(admissionIdentity, split && !expired && !transportLost ? Remaining() : grace)).ConfigureAwait(false);
                }
            }
        }
        catch (Exception error)
        {
            // Loss can first surface while draining restoration. A failed graceful wait
            // (including a clock failure) does not own the right to release the terminal.
            if (!terminalDimensions || !IsOutputLoss(error)) errors.Add(error);
            if (terminalSetupRequested && !Context.Session.IsDestroyed)
            {
                try { await Context.Session.AbandonTransportAndWaitAsync(admissionIdentity).ConfigureAwait(false); }
                catch (Exception cleanup) { errors.Add(cleanup); }
            }
        }
        RenderContext.TryCleanup(ReleaseInputWhenSafe, errors);
        if (errors.Count == 0) completion!.TrySetResult();
        else completion!.TrySetException(errors);
    }

    private static bool IsOutputLoss(Exception? error) => error is NativeException { Error.Status: OT_OUTPUT_FAILED }
        or AggregateException { InnerExceptions: [HostedStdoutException, NativeException { Error.Status: OT_OUTPUT_FAILED }] };

    private void ReleaseInputWhenSafe()
    {
        if (terminalSetupRequested && !Context.Session.IsDestroyed) return;
        List<Exception> errors = [];
        IHostInput? lease = Interlocked.Exchange(ref input, null);
        RenderContext.TryCleanup(() => lease?.LeaveRawMode(), errors);
        RenderContext.TryCleanup(() => Interlocked.Exchange(ref interruptSignal, null)?.Dispose(), errors);
        RenderContext.TryCleanup(() => Interlocked.Exchange(ref terminateSignal, null)?.Dispose(), errors);
        RenderContext.TryCleanup(() => Interlocked.Exchange(ref readerCancellation, null)?.Dispose(), errors);
        RenderContext.TryCleanup(ReleaseConsoleCapture, errors);
        ConsoleOverlay?.History.Stop();
        // The process-wide stdin reservation is the final release, after signal handlers and output settle.
        RenderContext.TryCleanup(() => lease?.Dispose(), errors);
        ReleaseHostAdmission();
        RenderContext.ThrowCleanup(errors);
    }

    private async Task FinishWithoutOwnerAsync(Exception? primary, ObjectDisposedException ownerError)
    {
        // Retire managed state only after the last owner turn. A started Finish still owns teardown.
        await Owner.ThreadExited.ConfigureAwait(false);
        if (!TryBeginFinish()) return;
        List<Exception> errors = [primary ?? ownerError];
        FinishManagedRun(errors, ownerError);
        await FinishTransportAsync(errors).ConfigureAwait(false);
    }

    private void ReleaseHostAdmission()
    {
        if (Interlocked.Exchange(ref activeAdmission, null) is { } host) Context.Session.ReleaseHost(host);
    }

    private async Task ObserveInputAsync(Task reading, int generation, CancellationToken token, Func<bool> hasInput)
    {
        try
        {
            await reading.ConfigureAwait(false);
            if (!token.IsCancellationRequested)
                Deliver(() =>
                {
                    if (generation != readerGeneration) return;
                    if (hasInput()) CompleteInput();
                    Stop();
                });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (TerminalDisconnectedException)
        {
            transportLost = true;
            RequestStop();
        }
        catch (Exception error)
        {
            // Joining this task also joins failure notification; no detached continuation can
            // access the queue or cancellation source after disposal.
            Stop();
            if (error is OperationCanceledException)
                throw new IOException("The input source canceled unexpectedly.", error);
            throw;
        }
    }

    /// <summary>Stops and joins input/UI execution, then disposes owned resources. Call outside UI callbacks.
    /// RunAsync remains the observer of run failures; disposal is idempotent.</summary>
    public ValueTask DisposeAsync()
    {
        NativeRuntime.VerifyOutsideStandaloneLayoutCallback();
        if (NativeOwnerState.Current is not null) throw new InvalidOperationException("Call Stop in a UI callback and await disposal outside it.");
        lock (gate)
        {
            disposed = true;
            if (completion is null)
            {
                themeReady.TrySetResult(null);
                ClearRawInputHandlers();
            }
            return new(disposal ??= Task.Run(DisposeCoreAsync));
        }
    }

    private async Task DisposeCoreAsync()
    {
        Stop();
        if (completion is not null)
        {
            try { await completion.Task.ConfigureAwait(false); } catch { /* Observed by RunAsync's caller. */ }
        }
        else if (!Context.IsDisposed) Context.Mutate(() => { AnimationClock.Clear(); postProcesses.Clear(); Context.ReleaseLive(this); });
        else { AnimationClock.Clear(); postProcesses.Clear(); }
        if (ownsContext)
        {
            try
            {
                if (terminalSetupRequested && Volatile.Read(ref activeAdmission) is { } host) Context.DisposeFromHost(host);
                else Context.Dispose();
            }
            finally { ReleaseInputWhenSafe(); }
        }
        stopping.Dispose();
    }
}

/// <summary>Terminal dimensions in cells.</summary>
public readonly record struct TerminalSize(int Width, int Height);
