using Bbt.OpenTui.Input;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Runtime;
using Bbt.OpenTui.Text;
using Microsoft.Extensions.Logging;

namespace Bbt.OpenTui;

/// <summary>The host's finished-frame console overlay. UI operations require the active host owner.</summary>
public sealed class TerminalConsole
{
    private const int DisplayLineLimit = 3_000;
    private const string CopyLabel = "[Copy]";
    private static readonly Color Background = Color.Rgb(25, 25, 28),
        TitleBackground = Color.Rgb(42, 49, 61), SelectionBackground = Color.Rgb(48, 88, 145);
    private readonly CliRenderer host;
    private volatile bool visible;
    private bool focused, followTail = true;
    private int percent, top, maxTop, historyPulse;
    private ConsolePosition position;
    private OptimizedBuffer? buffer;
    private TextBuffer? document;
    private TextBufferView? view;
    private WidthMethod documentWidthMethod;
    private long documentRevision = -1;
    private CellPoint? dragAnchor;
    private Panel? mapping, candidate, presented;

    // This is the one overlay rectangle, not an application scene node or hit model.
    // Native determines the wrapping, viewport rows, and selection within it.
    private readonly record struct Panel(CellRect Bounds, int Top, long Revision, WidthMethod WidthMethod, bool CopyButton)
    {
        internal CellRect Body => new(Bounds.X, Bounds.Y + 1, Bounds.Width, Bounds.Height - 1);
    }

    internal TerminalConsole(CliRenderer host, ConsoleOverlayOptions options)
    {
        this.host = host;
        position = options.Position;
        percent = options.SizePercent;
        focused = visible = options.StartVisible;
    }

    internal ConsoleHistory History { get; } = new();
    internal bool HasFocus => focused;
    internal void Start() => History.Start(HistoryChanged);
    public bool IsVisible { get { host.VerifyConsoleAccess(); return visible; } }
    public bool IsFocused { get { host.VerifyConsoleAccess(); return focused; } }

    /// <summary>The rectangle of the last presented overlay, in frame cells (footer-local in split mode).</summary>
    public CellRect? PresentedBounds { get { host.VerifyConsoleAccess(); return presented?.Bounds; } }

    /// <summary>Raised only for an explicit Copy key or button action with nonempty native selection.
    /// The application chooses a destination and owns any asynchronous clipboard operation.</summary>
    public event EventHandler<string>? CopyRequested;

    public ConsolePosition Position
    {
        get { host.VerifyConsoleAccess(); return position; }
        set
        {
            host.VerifyConsoleAccess();
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            if (position == value) return;
            position = value;
            GeometryChanged();
        }
    }

    public int SizePercent
    {
        get { host.VerifyConsoleAccess(); return percent; }
        set
        {
            host.VerifyConsoleAccess();
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 10);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 100);
            if (percent == value) return;
            percent = value;
            GeometryChanged();
        }
    }

    /// <summary>Creates an independently disposable provider for this host. Log messages are accepted only during its run.</summary>
    public ILoggerProvider CreateLoggerProvider(LogLevel minimumLevel = LogLevel.Trace)
    {
        if (!Enum.IsDefined(minimumLevel)) throw new ArgumentOutOfRangeException(nameof(minimumLevel));
        return new ConsoleLoggerProvider(History, minimumLevel);
    }

    public void Toggle()
    {
        host.VerifyConsoleAccess();
        if (focused) Hide();
        else Show();
    }

    public void Show()
    {
        host.VerifyConsoleAccess();
        if (focused) return;
        visible = focused = true;
        host.RequestRender();
    }

    public void Hide()
    {
        host.VerifyConsoleAccess();
        if (!visible) return;
        visible = focused = false;
        followTail = true;
        ClearSelection();
        host.RequestRender();
    }

    public void Blur()
    {
        host.VerifyConsoleAccess();
        if (!focused) return;
        focused = false;
        CancelDrag();
        host.RequestRender();
    }

    /// <summary>Copies the native selection into an owned string. This does not access any clipboard.</summary>
    public string GetSelectedText()
    {
        host.VerifyConsoleAccess();
        return visible && mapping == presented && presented is { Body.Height: > 0 } ? view?.GetSelectedText() ?? "" : "";
    }

    /// <summary>Explicitly writes a nonempty selection using the host's checked clipboard service.</summary>
    public Task<ClipboardMutationResult?> CopySelectionAsync(ClipboardDestination destination,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(destination)) throw new ArgumentOutOfRangeException(nameof(destination));
        string text = GetSelectedText();
        return text.Length == 0 ? Task.FromResult<ClipboardMutationResult?>(null) : CopyAsync(text);

        async Task<ClipboardMutationResult?> CopyAsync(string selection) =>
            await host.Clipboard.WriteTextAsync(selection, destination, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private void HistoryChanged()
    {
        if (!visible || Interlocked.Exchange(ref historyPulse, 1) != 0) return;
        host.QueueConsoleUpdate(() =>
        {
            Volatile.Write(ref historyPulse, 0);
            if (visible && dragAnchor is null && documentRevision != History.Revision) host.RequestRender();
        });
    }

    private void GeometryChanged()
    {
        CancelDrag();
        if (visible) host.RequestRender();
    }

    internal bool CancelDrag()
    {
        if (dragAnchor is null) return false;
        dragAnchor = null;
        return true;
    }

    private void ClearSelection()
    {
        CancelDrag();
        view?.ClearLocalSelection();
    }

    internal void HandleKey(KeyEventArgs key)
    {
        switch (key.Key, key.Modifiers)
        {
            case ("escape", KeyModifiers.None): Blur(); break;
            case ("up", KeyModifiers.None): Scroll(-1); break;
            case ("down", KeyModifiers.None): Scroll(1); break;
            case ("pageup", KeyModifiers.None): Scroll(-PageRows); break;
            case ("pagedown", KeyModifiers.None): Scroll(PageRows); break;
            case ("home", KeyModifiers.None) or ("up", KeyModifiers.Shift): Scroll(-DisplayLineLimit); break;
            case ("end", KeyModifiers.None) or ("down", KeyModifiers.Shift): Scroll(DisplayLineLimit); break;
            case ("p", KeyModifiers.Control): Position = (ConsolePosition)(((int)position + 3) % 4); break;
            case ("o", KeyModifiers.Control): Position = (ConsolePosition)(((int)position + 1) % 4); break;
            case ("+", KeyModifiers.None or KeyModifiers.Shift) or ("=", KeyModifiers.Shift): SizePercent = Math.Min(100, percent + 5); break;
            case ("-", KeyModifiers.None): SizePercent = Math.Max(10, percent - 5); break;
            case ("c", KeyModifiers.Control | KeyModifiers.Shift): RequestCopy(); break;
            default: return;
        }
        key.PreventDefault();
    }

    private int PageRows => Math.Max(1, (presented?.Bounds.Height ?? 1) - 1);

    private void Scroll(int delta)
    {
        bool cancelledDrag = CancelDrag();
        int next = Math.Clamp(top + delta, 0, maxTop);
        followTail = next == maxTop;
        if (next != top || cancelledDrag)
        {
            top = next;
            host.RequestRender();
        }
    }

    private void RequestCopy()
    {
        if (CopyRequested is not { } handlers || GetSelectedText() is not { Length: > 0 } text) return;
        long selection = view!.SelectionRevision;
        foreach (EventHandler<string> handler in handlers.GetInvocationList())
        {
            if (!visible || !focused || host.ConsoleInputInterrupted || view.SelectionRevision != selection) break;
            handler(this, text);
        }
    }

    internal bool Covers(CellPoint point) => presented is { } panel && panel.Bounds.Contains(point);

    internal bool HandleMouse(MouseEventArgs mouse, CellPoint point)
    {
        if (presented is not { } panel) return false;
        bool inside = panel.Bounds.Contains(point);
        bool leftRelease = mouse.Kind == MouseEventKind.Up && mouse.Button is MouseButton.Left or MouseButton.None;
        bool extending = dragAnchor.HasValue && (leftRelease || mouse is { Kind: MouseEventKind.Drag, Button: MouseButton.Left });
        if (!inside && !extending)
        {
            if (focused && mouse is { Kind: MouseEventKind.Down, Button: MouseButton.Left }) Blur();
            return false;
        }
        if (!visible) return true;

        if (mouse.Kind == MouseEventKind.Scroll && mouse.Scroll is ScrollDirection.Up or ScrollDirection.Down)
        {
            int steps = (int)Math.Min(Math.Ceiling(mouse.ScrollDelta), DisplayLineLimit);
            if (steps == 0) return true;
            Scroll(mouse.Scroll == ScrollDirection.Up ? -steps : steps);
        }
        else if (mouse is { Kind: MouseEventKind.Down, Button: MouseButton.Left })
        {
            Show();
            if (panel.CopyButton && point.Y == panel.Bounds.Y && point.X >= panel.Bounds.X + panel.Bounds.Width - CopyLabel.Length)
                RequestCopy();
            else if (panel == mapping && panel.Body.Contains(point))
            {
                CellPoint start = ToBody(panel.Body, point);
                dragAnchor = start;
                view!.SetLocalSelection(start.X, start.Y, start.X, start.Y, SelectionBackground);
                host.RequestRender();
            }
        }
        else if (extending)
        {
            CellPoint start = dragAnchor!.Value;
            if (leftRelease) CancelDrag();
            if (panel == mapping)
            {
                CellPoint end = ToBody(panel.Body, point);
                view!.UpdateLocalSelection(start.X, start.Y, end.X, end.Y, SelectionBackground);
            }
            host.RequestRender();
        }
        return true;
    }

    private static CellPoint ToBody(CellRect body, CellPoint point) => new(
        Math.Clamp(point.X - body.X, 0, body.Width - 1), Math.Clamp(point.Y - body.Y, 0, body.Height - 1));

    internal void Paint(FrameDrawingSurface surface, int width, int height)
    {
        candidate = null;
        if (!visible) return;
        CellRect bounds = GetBounds(width, height);
        WidthMethod widthMethod = host.Context.Session.WidthMethod;
        if (buffer is not null && buffer.WidthMethod != widthMethod)
        {
            buffer.Dispose();
            buffer = null;
        }
        buffer ??= new(host.Context.ResourceContext, bounds.Width, bounds.Height, widthMethod: widthMethod);
        if (buffer.Width != bounds.Width || buffer.Height != bounds.Height) buffer.Resize(bounds.Width, bounds.Height);
        candidate = Draw(buffer, bounds, failure: false);
        surface.Compose(buffer, bounds.X, bounds.Y);
    }

    internal void Presented() => presented = candidate;

    internal void PaintFailure(OptimizedBuffer destination, Exception error)
    {
        CancelDrag();
        string type = error.GetType().Name;
        string message;
        try { message = error.Message; }
        catch (Exception) { message = "The exception did not provide a readable message."; }
        History.Log(LogLevel.Critical, type, message, null);
        followTail = true;
        Draw(destination, new(0, 0, destination.Width, destination.Height), failure: true);
    }

    private CellRect GetBounds(int width, int height)
    {
        int columns = Math.Max(1, (int)((long)width * percent / 100));
        int rows = Math.Max(1, (int)((long)height * percent / 100));
        return position switch
        {
            ConsolePosition.Top => new(0, 0, width, rows),
            ConsolePosition.Right => new(width - columns, 0, columns, height),
            ConsolePosition.Left => new(0, 0, columns, height),
            _ => new(0, height - rows, width, rows),
        };
    }

    private Panel Draw(OptimizedBuffer target, CellRect bounds, bool failure)
    {
        int rows = bounds.Height - 1;
        WidthMethod widthMethod = target.WidthMethod;
        bool copyButton = !failure && rows > 0 && CopyRequested is not null && bounds.Width >= CopyLabel.Length + 18;
        bool sameBounds = mapping?.Bounds == bounds;
        if (!sameBounds) CancelDrag();
        if (rows > 0)
        {
            EnsureDocument(widthMethod);
            RefreshDocument();
            if (!sameBounds || mapping?.Revision != documentRevision || mapping?.Top != top)
                PrepareViewport(bounds.Width, rows);
        }
        target.Clear(Background);
        target.FillRect(0, 0, bounds.Width, 1, TitleBackground);
        target.DrawText(failure ? "Console: host failure" : focused ? "Console (Focused)" : "Console", 0, 0, Color.White, TitleBackground);
        if (copyButton)
            target.DrawText(CopyLabel, bounds.Width - CopyLabel.Length, 0, view?.HasSelection == true ? Color.White : Color.Rgb(140, 145, 149), TitleBackground);
        if (rows > 0) view!.Draw(target, 0, 1);
        return (mapping = new(bounds, top, documentRevision, widthMethod, copyButton)).Value;
    }

    private void EnsureDocument(WidthMethod widthMethod)
    {
        if (view is not null && widthMethod == documentWidthMethod) return;
        document?.Dispose(); // The checked document owns and invalidates its view.
        view = null;
        mapping = null;
        documentRevision = -1;
        CancelDrag();
        document = new(host.Context.ResourceContext, widthMethod);
        view = document.CreateView();
        view.SetWrapMode(WrapMode.Character);
        documentWidthMethod = widthMethod;
    }

    private void RefreshDocument()
    {
        if (dragAnchor.HasValue || documentRevision == History.Revision) return;
        var snapshot = History.Snapshot();
        view!.ClearLocalSelection();
        document!.SetStyledText(new StyledText(snapshot.Lines.Select((line, index) => new StyledChunk(
            index == snapshot.Lines.Length - 1 ? line.Text : line.Text + "\n", new TextStyle(Foreground: LogColor(line.Level))))));
        documentRevision = snapshot.Revision;
    }

    private void PrepareViewport(int width, int rows)
    {
        view!.SetWrapWidth((uint)width);
        int count = view.VirtualLineCount;
        int first = Math.Max(0, count - DisplayLineLimit);
        maxTop = Math.Max(0, count - first - rows);
        top = followTail ? maxTop : Math.Min(top, maxTop);
        view.SetViewport(0, first + top, width, rows);
    }

    private static Color LogColor(LogLevel level) => level switch
    {
        LogLevel.Trace or LogLevel.Debug => Color.Rgb(175, 181, 195),
        LogLevel.Information => Color.Rgb(115, 226, 232),
        LogLevel.Warning => Color.Rgb(255, 222, 96),
        LogLevel.Error or LogLevel.Critical => Color.Rgb(255, 134, 134),
        _ => Color.White,
    };

    internal void ReleaseDrawing(List<Exception> errors)
    {
        RenderContext.TryCleanup(() => view?.Dispose(), errors);
        RenderContext.TryCleanup(() => document?.Dispose(), errors);
        RenderContext.TryCleanup(() => buffer?.Dispose(), errors);
        view = null;
        document = null;
        buffer = null;
        CopyRequested = null;
    }
}
