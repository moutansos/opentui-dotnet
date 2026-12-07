using System.Text;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Renderables;

public sealed record EmbeddedTerminalOptions
{
    public int? Columns { get; init; }
    public int? Rows { get; init; }
    public uint MaxScrollback { get; init; } = 10_000;
    public bool TransparentBackground { get; init; }
    public bool Selectable { get; init; } = true;
    public LayoutOptions? Layout { get; init; }
}

public enum EmbeddedTerminalDataSource { Input, Response }

public sealed class EmbeddedTerminalDataEventArgs : EventArgs
{
    internal EmbeddedTerminalDataEventArgs(byte[] bytes, EmbeddedTerminalDataSource source) => (Bytes, Source) = (bytes, source);
    public ReadOnlyMemory<byte> Bytes { get; }
    public EmbeddedTerminalDataSource Source { get; }
}

public sealed class EmbeddedTerminalResizeEventArgs : EventArgs
{
    internal EmbeddedTerminalResizeEventArgs(int columns, int rows) => (Columns, Rows) = (columns, rows);
    public int Columns { get; }
    public int Rows { get; }
}

/// <summary>A focusable native scene leaf whose surface contains a VT emulator's grid.</summary>
public sealed class EmbeddedTerminalRenderable : BufferedRenderable
{
    private NativeEmbeddedTerminal? terminal;
    private OptimizedBuffer? composedSurface;
    private long composedRevision = -1, composedAttempt, projectedRevision = -1;
    private bool selectableByDefault;
    private EventHandler<EmbeddedTerminalDataEventArgs>? data;
    private Queue<(EmbeddedTerminalDataEventArgs Data, Func<bool>? Interrupted)>? pendingData;
    private bool deliveringData;
    private Func<bool>? dataInterruption;
    private EventHandler<EmbeddedTerminalResizeEventArgs>? terminalResized;
    private EventHandler? screenChanged;

    public EmbeddedTerminalRenderable(RenderContext context, EmbeddedTerminalOptions? options = null, string? id = null)
        : this(context, Initial.Create(options ?? new()), id) { }

    private EmbeddedTerminalRenderable(RenderContext context, Initial initial, string? id)
        : base(context, id, respectAlpha: true, ushort.MaxValue, initial.Layout, focusable: true,
            initialize: (node, _) => ((EmbeddedTerminalRenderable)node).Initialize(initial),
            abortInitialization: static node => ((EmbeddedTerminalRenderable)node).ReleaseTerminal()) { }

    private sealed record Initial(EmbeddedTerminalOptions Options, LayoutOptions Layout, int Columns, int Rows)
    {
        internal static Initial Create(EmbeddedTerminalOptions options)
        {
            LayoutOptions? layout = options.Layout;
            int columns = options.Columns ?? InitialDimension(layout?.Width, 80);
            int rows = options.Rows ?? InitialDimension(layout?.Height, 24);
            NativeEmbeddedTerminal.ValidateSize(columns, rows);
            return new(options, layout ?? new() { Width = columns, Height = rows }, columns, rows);
        }

        private static int InitialDimension(LayoutValue? dimension, int fallback) =>
            dimension is { Unit: LayoutUnit.Point } fixedSize && fixedSize.Value == MathF.Truncate(fixedSize.Value) &&
                fixedSize.Value is >= 1 and <= ushort.MaxValue ? (int)fixedSize.Value : fallback;
    }

    private void Initialize(Initial initial)
    {
        terminal = new(Context.ResourceContext, initial.Columns, initial.Rows, initial.Options.MaxScrollback);
        terminal.TransparentBackground = initial.Options.TransparentBackground;
        selectableByDefault = initial.Options.Selectable;
        GotFocus += ForwardFocus;
        LostFocus += ForwardFocus;
    }

    private protected override bool SelectableByDefault => selectableByDefault;
    protected override bool CanHaveChildren => false;

    public (int Columns, int Rows) Size => Read(() => terminal!.Size);
    public int Columns => Size.Columns;
    public int Rows => Size.Rows;

    public bool TransparentBackground
    {
        get => Read(() => terminal!.TransparentBackground);
        set => Mutate(() =>
        {
            if (terminal!.TransparentBackground == value) return;
            terminal.TransparentBackground = value;
            RequestRender();
        });
    }

    /// <summary>Bytes to write to the child, including replies to terminal queries. Runs on the Context owner.</summary>
    public event EventHandler<EmbeddedTerminalDataEventArgs> Data
    {
        add => Mutate(() => data += value);
        remove => Mutate(() => data -= value);
    }

    /// <summary>The emulator accepted a different grid size. Resize the PTY to match. Runs on the Context owner.</summary>
    public event EventHandler<EmbeddedTerminalResizeEventArgs> TerminalResized
    {
        add => Mutate(() => terminalResized += value);
        remove => Mutate(() => terminalResized -= value);
    }

    /// <summary>A successful compose into the node surface, during native preparation on the Context owner.</summary>
    public event EventHandler ScreenChanged
    {
        add => Mutate(() => screenChanged += value);
        remove => Mutate(() => screenChanged -= value);
    }

    /// <summary>Feed child output, deliver queued replies, and request a frame.</summary>
    public void Write(ReadOnlySpan<byte> bytes) => WriteOwned(bytes.ToArray());
    public void Write(string text) => WriteOwned(Encoding.UTF8.GetBytes(text));

    private void WriteOwned(byte[] bytes) => Mutate(() =>
    {
        if (bytes.Length == 0) return;
        BeginViewportChange();
        try { terminal!.WriteOwned(bytes); }
        finally { FinishViewportChange(); } // Native may have applied a prefix even if a write failed.
        FlushResponses();
    });

    public byte[] EncodeKey(KeyEventArgs key) => Mutate(() => terminal!.EncodeKey(key));
    public byte[] EncodePaste(ReadOnlySpan<byte> bytes)
    {
        byte[] copy = NativeEmbeddedTerminal.CopyInput(bytes);
        return Mutate(() => terminal!.EncodePasteOwned(copy));
    }

    public EmbeddedTerminalScroll GetScroll() => Read(() => terminal!.GetScroll());
    public EmbeddedTerminalCursor? Cursor => Read(() => terminal!.Cursor);

    /// <summary>A copy of the last composed native surface, or null before the first compose.</summary>
    public CellFrame? CaptureScreen() => Read(() => composedSurface?.Capture());

    public void Scroll(int delta) => Mutate(() =>
    {
        if (delta == 0) return;
        BeginViewportChange();
        try { terminal!.Scroll(delta); }
        finally { FinishViewportChange(); }
    });
    public void Invalidate() => Mutate(() => { terminal!.Invalidate(); RequestRender(); });

    private protected override void DrawSurface(OptimizedBuffer buffer, Func<bool> interrupted)
    {
        if (!IsEffectivelyVisibleCore || interrupted()) return;
        int width = buffer.Width, height = buffer.Height;
        bool resized = terminal!.Size != (width, height);
        if (resized)
        {
            composedSurface = null; // The buffer's old cells were discarded during surface resize.
            BeginViewportChange();
            var failures = new List<Exception>();
            RenderContext.TryCleanup(() => terminal.Resize(width, height), failures);
            bool accepted = failures.Count == 0;
            RenderContext.TryCleanup(() => Context.Selection.TerminalViewportChanged(this), failures);
            // The PTY resize describes an accepted emulator mutation. Deliver it on
            // this owner turn even if selection cleanup hid the node or paused painting.
            if (accepted)
            {
                RenderContext.TryCleanup(() => NotifyResize(width, height), failures);
                if (CanNotifyPty) RenderContext.TryCleanup(() => FlushResponses(), failures);
            }
            RenderContext.ThrowCleanup(failures);
            if (!IsEffectivelyVisibleCore || IsDisposed || interrupted()) return;
        }
        else if (composedAttempt == Context.FrameAttempt && ReferenceEquals(composedSurface, buffer))
        {
            // A resize acknowledgement can follow this attempt's UPDATE for the
            // same buffer. Output written by ScreenChanged belongs to a later frame.
            return;
        }

        terminal.ComposeTo(buffer, 0, 0, invalidate: resized || !ReferenceEquals(composedSurface, buffer));
        composedSurface = buffer;
        composedRevision = SelectionSourceRevision;
        composedAttempt = Context.FrameAttempt;
        if (screenChanged is not { } handlers) return;
        foreach (EventHandler handler in handlers.GetInvocationList())
        {
            if (!IsEffectivelyVisibleCore || IsDisposed || interrupted()) break;
            handler(this, EventArgs.Empty);
        }
    }

    private bool CanNotifyPty => terminal is { IsLive: true } && Context.Session.AcceptsSceneOperations &&
        Context.Session.OutputFailure is null && !Context.HostStopping.IsCancellationRequested;

    private void NotifyResize(int width, int height)
    {
        if (terminalResized is not { } handlers) return;
        var args = new EmbeddedTerminalResizeEventArgs(width, height);
        foreach (EventHandler<EmbeddedTerminalResizeEventArgs> handler in handlers.GetInvocationList())
        {
            if (!CanNotifyPty) break;
            handler(this, args);
        }
    }

    private void FlushResponses()
    {
        if (terminal is { } emulator) PublishData(emulator.DrainResponses(acceptTruncated: true), EmbeddedTerminalDataSource.Response);
    }

    private void PublishData(byte[] bytes, EmbeddedTerminalDataSource source, Func<bool>? interrupted = null)
    {
        if (bytes.Length == 0 || data is null) return;
        var queue = pendingData ??= new();
        queue.Enqueue((new(bytes, source), interrupted ?? dataInterruption));
        if (deliveringData) return;
        deliveringData = true;
        try
        {
            // Deliver a whole batch before any bytes produced by its listeners. Even a
            // listener that feeds child output inline must not overtake earlier PTY bytes.
            while (queue.TryDequeue(out var next))
            {
                dataInterruption = next.Interrupted;
                if (data is not { } handlers) continue;
                foreach (EventHandler<EmbeddedTerminalDataEventArgs> handler in handlers.GetInvocationList())
                {
                    if (!CanNotifyPty || dataInterruption?.Invoke() == true) return;
                    handler(this, next.Data);
                }
            }
        }
        finally
        {
            queue.Clear();
            dataInterruption = null;
            deliveringData = false;
        }
    }

    private void ForwardFocus(object? sender, FocusChangedEventArgs change)
    {
        if (terminal is not { IsLive: true } emulator || Context.IsDisposed || Context.IsOwnerTeardown) return;
        PublishData(emulator.EncodeFocus(ReferenceEquals(change.Current, this)), EmbeddedTerminalDataSource.Input);
    }

    protected override void OnKeyDown(KeyEventArgs key) => ForwardKey(key);
    protected override void OnKeyUp(KeyEventArgs key) => ForwardKey(key);

    private void ForwardKey(KeyEventArgs key)
    {
        byte[] output = terminal!.EncodeKey(key);
        if (output.Length == 0) return;
        key.PreventDefault();
        key.StopPropagation();
        PublishData(output, EmbeddedTerminalDataSource.Input);
    }

    protected override void OnPaste(PasteEventArgs paste)
    {
        byte[] output = terminal!.EncodePaste(paste.Bytes.Span);
        if (output.Length == 0) return;
        paste.PreventDefault();
        paste.StopPropagation();
        PublishData(output, EmbeddedTerminalDataSource.Input);
    }

    protected override void OnPointer(PointerEventArgs pointer)
    {
        MouseEventKind? kind = pointer.Kind switch
        {
            PointerEventKind.Down => MouseEventKind.Down, PointerEventKind.Up => MouseEventKind.Up,
            PointerEventKind.Move => MouseEventKind.Move, PointerEventKind.Drag => MouseEventKind.Drag,
            PointerEventKind.Scroll => MouseEventKind.Scroll, _ => null
        };
        if (kind is null || (kind == MouseEventKind.Scroll && !InsideGrid(pointer.LocalPosition))) return;
        Func<bool>? pressIsCurrent = kind == MouseEventKind.Down ? CapturePointerVisibility() : null;
        if (kind == MouseEventKind.Down && pointer.Button == MouseButton.Left)
        {
            Focus();
            if (!pressIsCurrent!() || pointer.Interrupted?.Invoke() == true) return;
        }
        MouseButton button = kind == MouseEventKind.Up && pointer.Button == MouseButton.None &&
            ReferenceEquals(Context.CapturedCore, this) ? Context.CapturedButton : pointer.Button;
        byte[] output = terminal!.EncodeMouse(kind.Value, pointer.LocalPosition, button, pointer.Modifiers, pointer.Scroll);
        if (output.Length != 0)
        {
            // Keep shared capture and selection defaults. Only ancestors stop receiving this report.
            pointer.StopPropagation();
            PublishData(output, EmbeddedTerminalDataSource.Input, pointer.Interrupted);
            if (button != MouseButton.None) pointer.ForwardedPressIsCurrent = pressIsCurrent;
        }
        else if (pointer.Scroll is ScrollDirection.Up or ScrollDirection.Down)
        {
            Scroll(pointer.Scroll == ScrollDirection.Up ? -3 : 3);
            pointer.PreventDefault();
            pointer.StopPropagation();
        }
    }

    private bool InsideGrid(CellPoint cell)
    {
        var (columns, rows) = terminal!.Size;
        return (uint)cell.X < (uint)columns && (uint)cell.Y < (uint)rows;
    }

    internal long SelectionSourceRevision { get; private set; }
    internal bool GestureDocumentChanged => projectedRevision != SelectionSourceRevision;
    internal bool SelectionContentPresented => composedRevision == SelectionSourceRevision && Context.IsPresentedAttempt(composedAttempt);

    private void BeginViewportChange()
    {
        // Ghostty can keep a selection on the other screen after a switch. Clear the
        // projection on the current screen before feeding any new VT bytes or reflowing.
        if (projectedRevision == SelectionSourceRevision) terminal!.ClearSelection();
        SelectionSourceRevision++;
        if (SelectableCore && IsPointerEligible) Context.MarkSelectionGeometryChanged();
    }

    private void FinishViewportChange()
    {
        RequestRender();
        Context.Selection.TerminalViewportChanged(this);
    }

    public override bool ShouldStartSelection(CellPoint position) => Read(() => CanProjectSelection && InsideGrid(position));
    public override bool HasSelection => Read(() => CanCopySelection && terminal!.HasSelectedText);
    public override string GetSelectedText() => Read(() => CanCopySelection ? terminal!.GetSelectedText() : "");

    internal bool CanProjectSelection => SelectableCore && IsPointerEligible && SelectionContentPresented && Context.SelectionGeometryPresented;

    // A projection was admitted against a presented viewport. A pending paint can
    // block new coordinates without changing the native range or bytes it selected.
    private bool CanCopySelection => SelectableCore && IsPointerEligible && HasNativeNode && !GestureDocumentChanged;

    public override void OnSelectionChanged(LocalSelection? selection) => Mutate(() =>
    {
        if (selection is { } local)
        {
            if (!CanProjectSelection) return;
            var (columns, rows) = terminal!.Size;
            CellPoint start = Endpoint(local.Anchor, columns, rows), end = Endpoint(local.Focus, columns, rows);
            if (start != end || local.Behavior != SelectionBehavior.Cell || terminal.HasSelectedText)
                terminal.SetSelection(start, end);
            projectedRevision = SelectionSourceRevision;
        }
        else
        {
            bool wasProjected = projectedRevision == SelectionSourceRevision;
            projectedRevision = -1;
            if (!wasProjected) return; // A viewport mutation already cleared the old native range.
            terminal!.ClearSelection();
        }
        RequestRender();
    });

    private static CellPoint Endpoint(SelectionPoint point, int columns, int rows)
    {
        if (point.Edge == SelectionEdge.Start || point.Position.Y < 0) return default;
        if (point.Edge == SelectionEdge.End || point.Position.Y >= rows) return new(columns - 1, rows - 1);
        return new(Math.Clamp(point.Position.X, 0, columns - 1), point.Position.Y);
    }

    protected override void DisposeResources() => ReleaseTerminal();

    private void ReleaseTerminal()
    {
        NativeEmbeddedTerminal? current = terminal;
        terminal = null;
        data = null;
        pendingData?.Clear();
        terminalResized = null;
        screenChanged = null;
        composedSurface = null;
        current?.Dispose();
    }
}
