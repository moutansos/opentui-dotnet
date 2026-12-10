using Bbt.OpenTui.Input;
using Bbt.OpenTui.Interop;

namespace Bbt.OpenTui.Rendering;

/// <summary>Output facade over one canonical checked Session/scene. There are no naked borrowed
/// CurrentBuffer/NextBuffer adapters. Direct drawing uses a scoped DONE draft.</summary>
public sealed class Renderer : IDisposable, IAsyncDisposable
{
    private readonly bool ownsSession;
    private readonly NativeSession session;
    private bool disposed;
    public NativeSession Session { get { ObjectDisposedException.ThrowIf(disposed, this); return session; } }
    public ResourceContext ResourceContext => Session.ResourceContext;
    public Renderer(int width, int height) : this(new NativeSession(width, height), true) { }
    public Renderer(ResourceContext owner, int width, int height, SessionOutput? output = null,
        SessionOptions? options = null, SessionRendererOptions? renderer = null)
        : this(new NativeSession(owner, width, height, output, options, renderer), true) { }
    /// <summary>Borrow exactly this Session; disposal of this facade does not close the borrowed Session.</summary>
    public Renderer(NativeSession session) : this(session, false) { }
    private Renderer(NativeSession session, bool ownsSession)
    { this.session = session ?? throw new ArgumentNullException(nameof(session)); this.ownsSession = ownsSession; }
    /// <summary>Creates a low-level terminal renderer. On Windows use <c>CliRenderer.CreateTerminal</c>
    /// to acquire and restore the Win32 console modes.</summary>
    public static Renderer CreateTerminal(int width, int height, bool alternateScreen = true) =>
        CreateTerminal(width, height, alternateScreen, KittyKeyboardFlags.Disambiguate | KittyKeyboardFlags.AlternateKeys);
    /// <inheritdoc cref="CreateTerminal(int, int, bool)"/>
    public static Renderer CreateTerminal(int width, int height, bool alternateScreen, KittyKeyboardFlags kittyKeyboard)
    {
        if (OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Renderer.CreateTerminal does not manage Windows console modes. Use CliRenderer.CreateTerminal on Windows.");
        Renderer renderer = new(new NativeSession(width, height, SessionOutput.StandardOutput()), true);
        try { renderer.Session.SetupTerminal(alternateScreen ? TerminalOptions.AlternateScreen : TerminalOptions.None, (uint)kittyKeyboard); return renderer; }
        catch (Exception primary)
        {
            try { renderer.Dispose(); } catch (Exception cleanup) { throw new AggregateException(primary, cleanup); }
            throw;
        }
    }
    public FrameDraft BeginFrame(Color? background = null, bool useMouse = false) => Session.BeginFrame(background, useMouse);
    /// <summary>Atomic native draft preparation/drawing/commit, NOT a presentation fence.</summary>
    public FrameSubmission RenderOnce(Action<FrameDrawingSurface> draw, bool force = false, Color? background = null, bool useMouse = false)
    {
        ArgumentNullException.ThrowIfNull(draw);
        FrameSubmission? result = null;
        ResourceContext.Invoke(() =>
        {
            FrameDraft? frame = null;
            OptimizedBuffer.RunScope(
                () => { frame = BeginFrame(background, useMouse); },
                () => frame!.Dispose(),
                () => { draw(frame!.Surface); result = frame.Commit(force); });
        });
        return result!;
    }
    public CellFrame CaptureFrame() => Session.CaptureFrame();
    public NativeRenderStats GetStats() => Session.GetStats();
    public DebugOverlayState DebugOverlay => Session.DebugOverlay;
    public void SetDebugOverlay(bool enabled, DebugOverlayCorner corner = DebugOverlayCorner.BottomRight) => Session.SetDebugOverlay(enabled, corner);
    public void DumpHitGrid() => Session.DumpHitGrid();
    public TerminalCapabilities Capabilities => Session.Capabilities;
    public void Resize(int width, int height) => Session.ResizeRenderer(width, height);
    /// <summary>Sets cursor intent in one-based viewport coordinates, including for memory frames.</summary>
    public void SetCursor(int x, int y, bool visible) => Session.SetCursor(x, y, visible);
    public void SetCursorPosition(int x, int y, bool visible = true) => Session.SetCursorPosition(x, y, visible);
    public void SetCursorStyle(CursorShape shape, bool blinking = false) => Session.SetCursorStyle(shape, blinking);
    public void SetCursorColor(Color color) => Session.SetCursorColor(color);
    public CursorState Cursor
    {
        get
        {
            TerminalCursorState state = GetCursorState();
            return new(state.X, state.Y, state.Visible);
        }
    }
    public TerminalCursorState GetCursorState() => Session.GetCursorState();
    public void SetMousePointer(MousePointerShape shape) => Session.SetMousePointer(shape);
    public void SetTerminalTitle(string title) => Session.SetTerminalTitle(title);
    public void ResetTerminalBackground() => Session.ResetTerminalBackground();
    public bool TriggerNotification(string message, string? title = null) => Session.TriggerNotification(message, title);
    public bool SetProgramStatus(ProgramStatus status) => Session.SetProgramStatus(status);
    public void ProcessCapabilityResponse(ReadOnlySpan<byte> response) => Session.ProcessCapabilityResponse(response);
    public void EnableMouse(bool movement = true) => Session.EnableMouse(movement);
    public void DisableMouse() => Session.DisableMouse();
    public void RestoreTerminalModes() => Session.RestoreTerminalModes();
    public unsafe uint CheckHit(int x, int y) => Session.WithHandle((owner, handle) =>
    {
        uint number = 0;
        owner.Check(Native.ot_scene_hit_test(owner.Pointer, &handle, x, y, &number), "ot_scene_hit_test", handle);
        return number;
    });
    public void Dispose()
    {
        if (disposed) return;
        NativeRuntime.VerifyOutsideStandaloneLayoutCallback();
        NativeOwnerState.Current?.VerifyOperation(NativeOperation.Release);
        if (ownsSession) session.Dispose();
        disposed = true;
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        NativeRuntime.VerifyOutsideStandaloneLayoutCallback();
        NativeOwnerState.Current?.VerifyOperation(NativeOperation.Release);
        if (ownsSession) await session.DisposeAsync().ConfigureAwait(false);
        disposed = true;
    }
}
