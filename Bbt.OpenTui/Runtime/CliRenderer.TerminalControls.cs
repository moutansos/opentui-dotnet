using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui;

public sealed partial class CliRenderer
{
    /// <summary>Explicit host clipboard operations and checked OSC 52 output on this host's Session.</summary>
    public ClipboardService Clipboard => Context.Session.Clipboard;

    /// <summary>Native cursor intent in one-based viewport cells. Requires UI access during the run.</summary>
    public TerminalCursorState GetCursorState() { VerifyAccess(); return renderer.GetCursorState(); }

    /// <summary>Updates position and visibility in one-based viewport cells, relative to the footer in split mode.</summary>
    public void SetCursorPosition(int x, int y, bool visible = true)
    {
        VerifyAccess();
        renderer.SetCursorPosition(x, y, visible);
        RequestTerminalControlFrame();
    }

    public void SetCursorStyle(CursorShape shape, bool blinking = false)
    {
        VerifyAccess();
        renderer.SetCursorStyle(shape, blinking);
        RequestTerminalControlFrame();
    }

    public void SetCursorColor(Color color)
    {
        VerifyAccess();
        renderer.SetCursorColor(color);
        RequestTerminalControlFrame();
    }

    public void SetMousePointer(MousePointerShape shape)
    {
        VerifyAccess();
        renderer.SetMousePointer(shape);
        RequestTerminalControlFrame();
    }

    public void SetTerminalTitle(string title) { VerifyAccess(); renderer.SetTerminalTitle(title); }

    public void ResetTerminalBackground() { VerifyAccess(); renderer.ResetTerminalBackground(); }

    /// <summary>True if accepted for output on an active terminal. This does not confirm display.</summary>
    public bool TriggerNotification(string message, string? title = null)
    { VerifyAccess(); return renderer.TriggerNotification(message, title); }

    /// <summary>True if accepted for output on an active terminal that replied to the OSC 7501 query.</summary>
    public bool SetProgramStatus(ProgramStatus status) { VerifyAccess(); return renderer.SetProgramStatus(status); }

    private void RequestTerminalControlFrame()
    {
        if (Context.Session.TerminalState == TerminalState.Active) RequestRender();
    }
}
