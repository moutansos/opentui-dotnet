using System.Text;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui;

/// <summary>An output snapshot accepted by the host. Text is present for plain output, absent for a rendered scene.</summary>
public sealed class ExternalOutputEventArgs(string? text, bool capturedStdout, int columns, int rows) : EventArgs
{
    public string? Text { get; } = text;
    public bool CapturedStdout { get; } = capturedStdout;
    public int Columns { get; } = columns;
    public int Rows { get; } = rows;
}

public sealed partial class CliRenderer
{
    private sealed record Viewport(int Columns, int Rows, int FooterRows, uint PinnedOffset);
    private abstract record SplitOutput;
    private sealed record Snapshot(OptimizedBuffer Buffer, int Columns, uint Flags, ulong Bytes) : SplitOutput
    {
        internal bool NotificationPending { get; set; }
    }
    private sealed record ReplayReset(bool ClearSavedLines) : SplitOutput;
    private const int SplitQueueLimit = 64, CaptureTextLimit = 65_536;
    private volatile Viewport viewport;
    private int footerHeight;
    private uint splitOffset, presentedSplitOffset;
    private uint presentedFooterRows;
    private int? splitSeed;
    private ITimer? splitSeedTimer;
    private bool awaitingSplitSeed, applyingResize, buildingScrollback, clearSplitFooterOnExit, splitSuspendPending, splitRepaintPending;
    private bool splitTransitionQueued, splitPositionChangedWithoutPaint;
    private readonly Queue<SplitOutput> splitOutput = new();
    private int splitResizeEntries;
    private readonly HashSet<ScrollbackSurface> scrollbackSurfaces = [];
    private ulong splitBytes;
    private string captureTail = "";
    private CaptureControl captureControl;

    public ScreenMode ScreenMode { get; }
    public ExternalOutputMode ExternalOutputMode { get; }
    /// <summary>Requested footer height. Set on the owner during a split-footer run; the effective height is capped by the terminal.</summary>
    public int FooterHeight
    {
        get => Volatile.Read(ref footerHeight);
        set
        {
            VerifyAccess();
            lock (gate) VerifyAccepting();
            if (ScreenMode != ScreenMode.SplitFooter || stopping.IsCancellationRequested)
                throw new InvalidOperationException("Footer height changes require an active split-footer run.");
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, ushort.MaxValue);
            if (value == footerHeight) return;
            Volatile.Write(ref footerHeight, value);
            QueueResize(pendingResize ?? new(TerminalWidth, TerminalHeight));
            ApplyPendingResize();
        }
    }
    public int Width => viewport.Columns;
    public int Height => viewport.FooterRows;
    public int TerminalWidth => viewport.Columns;
    public int TerminalHeight => viewport.Rows;

    /// <summary>Explicit application stdout route. Use this writer for capture or ordered passthrough.
    /// It does not replace Console.Out, stderr, or process file descriptors.</summary>
    public TextWriter ExternalOutputWriter { get; }
    /// <summary>Raised on the owner after enqueue and before native submission. Stop may suppress queued notifications.</summary>
    public event EventHandler<ExternalOutputEventArgs>? ExternalOutput;

    /// <summary>Queues plain text above the footer, with native Unicode wrapping. An empty string writes a blank line.</summary>
    public void WriteToScrollback(string text)
    {
        VerifyScrollbackAccess();
        ArgumentNullException.ThrowIfNull(text);
        CaptureControl control = default;
        string plain = NormalizeCarriageReturns(StripOutputControls(text, ref control), flush: true);
        FlushCapturedLine();
        QueueText(plain, captured: false);
    }

    /// <summary>Builds one detached scene at the current terminal width and queues its painted cells above the footer.</summary>
    public void WriteToScrollback(int height, Action<RenderContext> build, Color? background = null,
        bool startOnNewLine = true, bool trailingNewline = true)
    {
        ArgumentNullException.ThrowIfNull(build);
        VerifyScrollbackAccess();
        using ScrollbackSurface surface = CreateScrollbackSurface(height);
        BuildScrollback(() => build(surface.Context));
        surface.Append(background, startOnNewLine, trailingNewline);
    }

    /// <summary>Creates a reusable detached native scene with the same resource owner. Append paints it at the current width.</summary>
    public ScrollbackSurface CreateScrollbackSurface(int height)
    {
        VerifyScrollbackAccess();
        CheckSnapshot(Width, height);
        NativeSession session = new(Context.ResourceContext, Width, height);
        try
        {
            session.MarkDetached();
            session.SynchronizeDetached(Context.Session);
            ScrollbackSurface surface = new(this, RenderContext.ForSession(session), height);
            scrollbackSurfaces.Add(surface);
            return surface;
        }
        catch (Exception primary)
        {
            try { session.RetireDetached(); }
            catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
            throw;
        }
    }

    /// <summary>Queues a replay boundary after prior scrollback: clears the display, optionally saved lines,
    /// and resets the native append cursor before repainting the footer.</summary>
    public void ResetSplitFooterForReplay(bool clearSavedLines = false)
    {
        VerifyScrollbackAccess();
        if (!terminalSetupRequested) throw new InvalidOperationException("Replay reset requires an active terminal.");
        FlushCapturedLine();
        CheckQueue();
        splitOutput.Enqueue(new ReplayReset(clearSavedLines));
        Context.RequestRender();
    }

    private Viewport MakeViewport(int width, int height, int requested)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        if (ScreenMode == ScreenMode.SplitFooter) ArgumentOutOfRangeException.ThrowIfGreaterThan(height, ushort.MaxValue);
        int rows = ScreenMode == ScreenMode.SplitFooter ? Math.Min(height, requested) : height;
        OptimizedBuffer.Dimensions(width, rows);
        return new(width, height, rows, (uint)(height - rows));
    }

    private void SetInitialViewport(TerminalSize size, bool alternate)
    {
        Viewport next = MakeViewport(size.Width, size.Height, FooterHeight);
        Context.Session.SetScreen(alternate, next.Columns, next.FooterRows);
        if (ScreenMode == ScreenMode.SplitFooter)
        {
            Context.Session.ResetSplit(0, next.PinnedOffset);
            if (ExternalOutputMode == ExternalOutputMode.Passthrough)
            {
                Context.Session.SetSplitOffset(next.PinnedOffset);
                splitOffset = next.PinnedOffset;
            }
        }
        viewport = next;
    }

    private bool ApplyViewport(TerminalSize size)
    {
        Viewport next = MakeViewport(size.Width, size.Height, FooterHeight);
        if (ScreenMode != ScreenMode.SplitFooter) renderer.Resize(next.Columns, next.FooterRows);
        else
        {
            // Width reflow or a moving/shrinking footer can leave cells in its former region.
            // Admit the clear and the dimensions together through checked set_screen.
            Viewport previous = viewport;
            bool clear = clearSplitFooterOnExit && (next.Columns < previous.Columns || next.FooterRows < previous.FooterRows ||
                (ExternalOutputMode == ExternalOutputMode.Passthrough && next.PinnedOffset != previous.PinnedOffset));
            byte[]? trailing = clear ? Encoding.ASCII.GetBytes(FormattableString.Invariant($"\x1b[{Math.Min(presentedSplitOffset + 1, (uint)next.Rows)};1H\x1b[J")) : null;
            try { Context.Session.SetScreen(false, next.Columns, next.FooterRows, trailing); }
            catch (NativeException error) when (error.Error.Status == OT_OUTPUT_BACKPRESSURE && !Context.Session.OutputIdle)
            { return false; }
            ClearSplitTransition();
            if (ExternalOutputMode == ExternalOutputMode.Passthrough)
                Context.Session.SetSplitOffset(next.PinnedOffset);
            splitOffset = Context.Session.SynchronizeSplit(next.PinnedOffset);
            if (terminalSetupRequested && clearSplitFooterOnExit && ExternalOutputMode == ExternalOutputMode.CaptureStdout &&
                next.Rows == previous.Rows && next.Columns == previous.Columns && next.PinnedOffset < presentedSplitOffset &&
                presentedSplitOffset + 1 + presentedFooterRows <= ushort.MaxValue && next.Rows < ushort.MaxValue)
            {
                // A growing footer takes visible output rows. Ask native to move them into
                // history in the same transaction that first paints the enlarged footer.
                uint before = Context.Session.GetSplitOutputOffset(presentedSplitOffset);
                uint after = Context.Session.GetSplitOutputOffset(next.PinnedOffset);
                if (before > after)
                {
                    Context.Session.ScrollSplitViewport(presentedSplitOffset + 1, presentedFooterRows,
                        splitOffset + 1, (uint)next.FooterRows, before - after);
                    splitTransitionQueued = true;
                }
            }
            splitRepaintPending |= clear || splitOffset != presentedSplitOffset;
            splitPositionChangedWithoutPaint = splitOffset != presentedSplitOffset;
            scheduler!.RequestFullRepaint();
        }
        viewport = next;
        return true;
    }

    private static int CursorReportRow(byte[] bytes)
    {
        int start = bytes[0] == 0x9b ? 1 : 2;
        if (start < bytes.Length && bytes[start] == '?') start++;
        int row = 0;
        for (int index = start; index < bytes.Length && bytes[index] is >= (byte)'0' and <= (byte)'9'; index++)
            row = Math.Min(ushort.MaxValue, row * 10 + bytes[index] - '0');
        return row;
    }

    private bool FinishSplitStartup()
    {
        if (!awaitingSplitSeed) return true;
        if (splitSeed is not { } row)
        {
            TimeSpan maximum = TimeSpan.FromMilliseconds(120);
            splitSeedTimer ??= options.TimeProvider.CreateTimer(_ => Deliver(() =>
            {
                splitSeed ??= 0;
                OnOutputProgress();
            }), null, options.Input.CapabilityTimeout < maximum ? options.Input.CapabilityTimeout : maximum, Timeout.InfiniteTimeSpan);
            return false;
        }
        awaitingSplitSeed = false;
        splitSeedTimer?.Dispose(); splitSeedTimer = null;
        splitOffset = Context.Session.ResetSplit((uint)row, viewport.PinnedOffset);
        return true;
    }

    private void UpdateSplitPosition()
    {
        if (ScreenMode == ScreenMode.SplitFooter && Context.Session.AcceptsSceneOperations && Context.Session.OutputFailure is null)
        {
            presentedSplitOffset = splitOffset = Context.Session.SynchronizeSplit(viewport.PinnedOffset);
            presentedFooterRows = (uint)Height;
            splitRepaintPending = false;
        }
    }

    private void ClearSplitFooter()
    {
        if (!clearSplitFooterOnExit || Context.Session.TerminalState != TerminalState.Active) return;
        ClearSplitTransition();
        uint clearOffset = splitPositionChangedWithoutPaint ? presentedSplitOffset : Context.Session.SynchronizeSplit(viewport.PinnedOffset);
        Context.Session.Write(Encoding.ASCII.GetBytes(FormattableString.Invariant($"\x1b[r\x1b[0m\x1b[{Math.Min(clearOffset + 1, (uint)TerminalHeight)};1H\x1b[J")));
        clearSplitFooterOnExit = false;
    }

    private void ClearSplitTransition()
    {
        if (!splitTransitionQueued) return;
        Context.Session.ClearSplitTransition();
        splitTransitionQueued = false;
    }

    private void VerifyScrollbackAccess()
    {
        VerifyAccess();
        lock (gate) VerifyAccepting();
        if (!initialStarted || stopping.IsCancellationRequested || inputPaused || buildingScrollback ||
            ExternalOutputMode != ExternalOutputMode.CaptureStdout || !Context.Session.AcceptsSceneOperations || Context.Session.OutputFailure is not null)
            throw new InvalidOperationException("Scrollback requires an active split-footer capture run outside another scrollback operation.");
    }

    private void BuildScrollback(Action build)
    {
        buildingScrollback = true;
        try { build(); }
        finally { buildingScrollback = false; }
    }

    private void CheckQueue(ulong bytes = 0)
    {
        if (splitOutput.Count >= SplitQueueLimit || bytes > Context.Session.SplitCopyLimit - splitBytes)
            throw new InvalidOperationException("The scrollback queue is full. Wait for frame delivery before appending more output.");
    }

    private ulong CheckSnapshot(int width, int height)
    {
        OptimizedBuffer.Dimensions(width, height);
        ulong bytes = (ulong)width * (uint)height * 24; // ABI 2 bounds snapshot copies by cells × 24.
        if (bytes > Context.Session.SplitCopyLimit)
            throw new ArgumentOutOfRangeException(nameof(height), "The snapshot exceeds the native split copy limit.");
        return bytes;
    }

    internal void AppendScrollback(ScrollbackSurface surface, Color background, uint flags)
    {
        VerifyScrollbackAccess();
        FlushCapturedLine();
        AppendScene(surface.Context, surface.Height, background, flags);
    }

    internal void RetireScrollback(ScrollbackSurface surface)
    {
        Owner.VerifyOperation(NativeOperation.Release);
        if (buildingScrollback) throw new InvalidOperationException("Cannot dispose a surface during scrollback preparation.");
        if (!scrollbackSurfaces.Remove(surface)) return;
        surface.Context.Session.RetireDetached();
    }

    private void AppendScene(RenderContext scene, int height, Color background, uint flags, string? text = null, bool captured = false,
        bool closingOutput = false)
    {
        int width = Width;
        ulong bytes = CheckSnapshot(width, height);
        CheckQueue(bytes);
        NativeSession session = scene.Session;
        session.ResizeRenderer(width, height);
        session.SynchronizeDetached(Context.Session);
        OptimizedBuffer buffer = new(Context.ResourceContext, width, height, widthMethod: session.WidthMethod);
        Snapshot snapshot = new(buffer, width, flags, bytes);
        try
        {
            BuildScrollback(() => scene.CopyScrollbackFrame(buffer, background));
            if (!closingOutput) VerifyScrollbackAccess();
            splitOutput.Enqueue(snapshot);
            splitBytes += bytes;
        }
        catch (Exception primary)
        {
            try { buffer.Dispose(); }
            catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
            throw;
        }
        if (closingOutput) return;
        if (ExternalOutput is null) Context.RequestRender();
        else
        {
            snapshot.NotificationPending = true;
            ExternalOutputEventArgs change = new(text, captured, width, height);
            Deliver(() =>
            {
                try
                {
                    if (ExternalOutput is not { } handlers) return;
                    foreach (EventHandler<ExternalOutputEventArgs> handler in handlers.GetInvocationList())
                    {
                        if (stopping.IsCancellationRequested || TryStopOnTerminalCancellation()) break;
                        handler(this, change);
                    }
                }
                finally
                {
                    snapshot.NotificationPending = false;
                    if (!stopping.IsCancellationRequested && !TryStopOnTerminalCancellation() && Context.Session.AcceptsSceneOperations)
                    {
                        Context.RequestRender();
                        if (splitSuspendPending) QueueOutputPulse();
                    }
                }
            });
        }
    }

    private void QueueText(string plain, bool captured, bool closingOutput = false)
    {
        // TextWriter accepts arbitrary UTF-16, including a lone surrogate on Flush.
        try { _ = TextCoordinates.Utf8.GetByteCount(plain); }
        catch (EncoderFallbackException) { plain = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(plain)); }
        int length = plain.EndsWith('\n') ? plain.Length - 1 : plain.Length;
        string content = plain[..length];
        using TextBuffer document = new(Context.ResourceContext, Context.Session.WidthMethod);
        document.Text = content;
        using TextBufferView view = document.CreateView();
        view.SetWrapMode(WrapMode.Character);
        int height = Math.Max(1, checked((int)view.Measure(Width, 0).LineCount));
        CheckQueue(CheckSnapshot(Width, height));
        NativeSession detached = new(Context.ResourceContext, Width, height);
        OptimizedBuffer.RunScope(static () => { }, detached.RetireDetached, () =>
        {
            detached.MarkDetached();
            RenderContext scene = RenderContext.ForSession(detached);
            TextRenderable label = new(scene)
            {
                WrapMode = WrapMode.Character, Foreground = Color.DefaultForeground(), Content = content,
            };
            scene.Root.Add(label);
            AppendScene(scene, height, Color.DefaultBackground(), flags: 3, plain, captured, closingOutput);
        });
    }

    private int SplitFramePrefix => pendingResize.HasValue ? splitResizeEntries : splitOutput.Count;

    internal bool PrepareSplitFrame()
    {
        if (pendingResize.HasValue && splitResizeEntries == 0 && !Context.Session.OutputIdle) return false;
        while (SplitFramePrefix != 0 && splitOutput.Peek() is ReplayReset reset)
        {
            try { ApplyReplayReset(reset); }
            catch (NativeException error) when (error.Error.Status == OT_OUTPUT_BACKPRESSURE && !Context.Session.OutputIdle)
            { return false; }
        }
        return true;
    }

    private void ApplyReplayReset(ReplayReset reset)
    {
        Context.Session.Write(reset.ClearSavedLines ? "\x1b[r\x1b[0m\x1b[H\x1b[2J\x1b[3J\x1b[H"u8 : "\x1b[r\x1b[0m\x1b[H\x1b[2J\x1b[H"u8);
        ClearSplitTransition();
        splitOffset = Context.Session.ResetSplit(0, viewport.PinnedOffset);
        clearSplitFooterOnExit = false;
        splitRepaintPending = true;
        DequeueSplitOutput();
        if (!stopping.IsCancellationRequested) scheduler!.RequestFullRepaint();
    }

    private SplitOutput DequeueSplitOutput()
    {
        if (splitResizeEntries != 0) splitResizeEntries--;
        return splitOutput.Dequeue();
    }

    private ot_split_snapshot[] SplitBatch(int limit, bool closingOutput = false) => splitOutput.Take(limit)
        .TakeWhile(item => item is Snapshot snapshot && (closingOutput || !snapshot.NotificationPending))
        .Cast<Snapshot>().Select(snapshot => snapshot.Buffer.Use(NativeOperation.Read, (_, handle) => new ot_split_snapshot
        { buffer = handle, row_columns = (uint)snapshot.Columns, flags = snapshot.Flags })).ToArray();

    private void RetireSplitBatch(int count)
    {
        List<Exception> errors = [];
        for (int index = 0; index < count; index++)
        {
            if (DequeueSplitOutput() is not Snapshot snapshot) continue;
            splitBytes -= snapshot.Bytes;
            RenderContext.TryCleanup(snapshot.Buffer.Dispose, errors);
        }
        RenderContext.ThrowCleanup(errors);
    }

    internal FrameSubmission SubmitSplitFrame(FrameDraft frame, bool force, Action<Exception> reportCleanup)
    {
        ot_split_snapshot[] batch = SplitBatch(SplitFramePrefix);
        FrameSubmission result = frame.CommitScene(force, batch, viewport.PinnedOffset);
        ObserveSplitFrameAdmission(result.Status);
        // Native has copied all accepted snapshots; skipped snapshots still belong to the FIFO.
        if (result.Status != FrameStatus.Skipped)
        {
            try { RetireSplitBatch(batch.Length); }
            catch (Exception error) { reportCleanup(error); }
        }
        if (splitOutput.Count != 0) Context.RequestRender();
        return result;
    }

    private void ObserveSplitFrameAdmission(FrameStatus status)
    {
        if (status is not (FrameStatus.Rendered or FrameStatus.Pending)) return;
        splitTransitionQueued = splitPositionChangedWithoutPaint = false;
        clearSplitFooterOnExit = terminalSetupRequested;
    }

    private async Task FinishSplitOutputAsync(List<Exception> errors, Func<TimeSpan> remaining)
    {
        TimeProvider clock = options.TimeProvider;
        try
        {
            if (transportLost || Context.Session.OutputFailure is not null || Context.IsDisposed) return;
            bool more = await Context.ResourceContext.Native.ControlAsync(_ => HasSplitOutput())
                .WaitAsync(remaining(), clock).ConfigureAwait(false);
            while (more)
            {
                await Context.Session.WaitForOutputIdleAsync().WaitAsync(remaining(), clock).ConfigureAwait(false);
                more = await Context.ResourceContext.Native.ControlAsync(_ =>
                {
                    if (!HasSplitOutput()) return false;
                    if (splitOutput.Count == 0) FlushCapturedLine(closingOutput: true);
                    if (splitOutput.Count == 0) { ClearSplitFooter(); clearSplitFooterOnExit = false; return true; }
                    FlushSplitHead(closingOutput: true);
                    return true;
                }).WaitAsync(remaining(), clock).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (TryIgnoreSplitCloseError(error)) { }
        catch (Exception error) { errors.Add(error); }
        finally
        {
            try
            {
                await Context.ResourceContext.Native.ControlAsync(_ => { RetireSplitBatch(splitOutput.Count); return 0; })
                    .WaitAsync(remaining(), clock).ConfigureAwait(false);
            }
            catch (ObjectDisposedException) when (Context.IsDisposed) { }
            catch (Exception error) { errors.Add(error); }
        }
    }

    private bool HasSplitOutput() => Context.Session.AcceptsSceneOperations &&
        (splitOutput.Count != 0 || captureTail.Length != 0 || clearSplitFooterOnExit);

    private void FlushSplitHead(bool closingOutput = false)
    {
        if (splitOutput.Peek() is ReplayReset reset) { ApplyReplayReset(reset); return; }
        ot_split_snapshot[] batch = SplitBatch(splitOutput.Count, closingOutput);
        if (batch.Length == 0) return; // Wait for the deferred enqueue notification on the owner.
        FrameStatus result = Context.Session.AppendSplit(batch, viewport.PinnedOffset);
        if (result != FrameStatus.Skipped) RetireSplitBatch(batch.Length);
        if (result is FrameStatus.Failed or FrameStatus.Skipped)
            throw new IOException("Native scrollback submission failed while the footer was not painting.");
        splitTransitionQueued = splitPositionChangedWithoutPaint = false;
    }

    private bool TryIgnoreSplitCloseError(Exception error) => transportLost || (terminalDimensions && IsOutputLoss(error));

    private void RouteExternalOutput(string text, bool flush) => Context.Mutate(() =>
    {
        VerifyAccess();
        lock (gate) VerifyAccepting();
        if (!initialStarted || stopping.IsCancellationRequested || inputPaused || buildingScrollback)
            throw new InvalidOperationException("The stdout route requires an active, unpaused host.");
        if (ExternalOutputMode == ExternalOutputMode.Passthrough)
        {
            if (text.Length == 0) return;
            Context.Session.Write(Encoding.UTF8.GetBytes(text));
            if (ScreenMode == ScreenMode.SplitFooter) scheduler!.RequestFullRepaint();
            return;
        }
        CaptureControl control = captureControl;
        string combined = NormalizeCarriageReturns(captureTail + StripOutputControls(text, ref control), flush);
        int complete = flush ? combined.Length : combined.LastIndexOf('\n') + 1;
        if (combined.Length > CaptureTextLimit) throw new ArgumentOutOfRangeException(nameof(text), "Captured text exceeds the per-write limit.");
        if (complete > 0) QueueText(combined[..complete], captured: true);
        captureControl = control;
        captureTail = combined[complete..];
    });

    private void FlushCapturedLine(bool closingOutput = false)
    {
        if (captureTail.Length == 0) return;
        string tail = NormalizeCarriageReturns(captureTail, flush: true);
        if (tail.Length != 0) QueueText(tail, captured: true, closingOutput);
        captureTail = "";
    }

    private static string NormalizeCarriageReturns(string text, bool flush)
    {
        if (!text.Contains('\r')) return text;
        StringBuilder normalized = new(text.Length);
        int rowStart = 0;
        for (int position = 0; position < text.Length; position++)
        {
            char ch = text[position];
            if (ch == '\r')
            {
                if (position + 1 == text.Length) { if (!flush) normalized.Append(ch); }
                else if (text[position + 1] != '\n') normalized.Length = rowStart;
                continue;
            }
            normalized.Append(ch);
            if (ch == '\n') rowStart = normalized.Length;
        }
        return normalized.ToString();
    }

    private enum CaptureControl { Text, Escape, EscapeIntermediate, Csi, ControlString, StringEscape }

    // This is text framing for the explicit writer, not a terminal emulator. Escape/control
    // strings are consumed even when fragmented. Native text owns glyph widths and wrapping.
    private static string StripOutputControls(string source, ref CaptureControl control)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(source.Length, CaptureTextLimit);
        StringBuilder plain = new(source.Length);
        foreach (char ch in source)
        {
            switch (control)
            {
                case CaptureControl.Text:
                    control = ch switch
                    {
                        '\x1b' => CaptureControl.Escape, '\u009b' => CaptureControl.Csi,
                        '\u0090' or '\u0098' or '\u009d' or '\u009e' or '\u009f' => CaptureControl.ControlString,
                        _ => CaptureControl.Text,
                    };
                    if (control == CaptureControl.Text && (!char.IsControl(ch) || ch is '\n' or '\t' or '\r')) plain.Append(ch);
                    break;
                case CaptureControl.Escape:
                    control = ch switch
                    {
                        '[' => CaptureControl.Csi,
                        ']' or 'P' or 'X' or '^' or '_' => CaptureControl.ControlString,
                        >= ' ' and <= '/' => CaptureControl.EscapeIntermediate,
                        _ => CaptureControl.Text,
                    };
                    break;
                case CaptureControl.Csi:
                case CaptureControl.EscapeIntermediate:
                    if (ch == '\x1b') control = CaptureControl.Escape;
                    else if (ch >= (control == CaptureControl.Csi ? '@' : '0')) control = CaptureControl.Text;
                    break;
                case CaptureControl.ControlString:
                case CaptureControl.StringEscape:
                    control = ch is '\a' or '\u009c' || (control == CaptureControl.StringEscape && ch == '\\')
                        ? CaptureControl.Text : ch == '\x1b' ? CaptureControl.StringEscape : CaptureControl.ControlString;
                    break;
            }
        }
        return plain.ToString();
    }

    private sealed class HostOutputWriter(CliRenderer host) : TextWriter
    {
        public override Encoding Encoding => Encoding.UTF8;
        public override void Write(char value) => host.RouteExternalOutput(value.ToString(), flush: false);
        public override void Write(string? value) { if (value is not null) host.RouteExternalOutput(value, flush: false); }
        public override void Write(ReadOnlySpan<char> buffer) => Write(buffer.ToString());
        public override void Write(char[] buffer, int index, int count) => Write(buffer.AsSpan(index, count));
        public override void WriteLine() => Write(NewLine);
        public override void WriteLine(string? value) => Write(value + NewLine);
        public override void Flush() => host.RouteExternalOutput("", flush: true);
    }
}
