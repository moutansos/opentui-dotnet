using Bbt.OpenTui.Input;
using Bbt.OpenTui.Interop;
using System.Text;

namespace Bbt.OpenTui.Rendering;

/// <summary>Explicit native frame lifecycle with memory output. No terminal setup, probing, or scheduling.</summary>
public sealed unsafe class Renderer : NativeResource
{
    public Renderer(int width, int height) : this(width, height, false) { }
    private Renderer(int width, int height, bool terminal) :
        base(Create(width, height, terminal), h => Native.DestroyRenderer(h, 0))
    { }

    /// <summary>Explicitly opts into native stdout output and terminal setup. Dispose to restore terminal modes.</summary>
    public static Renderer CreateTerminal(int width, int height, bool alternateScreen = true) =>
        CreateTerminal(width, height, alternateScreen, KittyKeyboardFlags.Disambiguate | KittyKeyboardFlags.AlternateKeys);

    /// <summary>Terminal setup sends capability queries. Kitty keyboard flags are pushed only after the terminal
    /// reports support (fed back through <see cref="ProcessCapabilityResponse"/>); None keeps modifyOtherKeys.</summary>
    public static Renderer CreateTerminal(int width, int height, bool alternateScreen, KittyKeyboardFlags kittyKeyboard) =>
        Setup(new(width, height, true), alternateScreen, kittyKeyboard);

    /// <summary>Memory output with native terminal setup: queries and mode changes are written to memory.
    /// Lets tests drive negotiation through the production wrappers without a terminal.</summary>
    internal static Renderer CreateMemoryTerminal(int width, int height, KittyKeyboardFlags kittyKeyboard) =>
        Setup(new(width, height, false), false, kittyKeyboard);

    private static Renderer Setup(Renderer renderer, bool alternateScreen, KittyKeyboardFlags kittyKeyboard)
    {
        lock (NativeRuntime.Gate)
        {
            try
            {
                Native.SetKittyKeyboardFlags(renderer.Id, (byte)kittyKeyboard);
                Native.SetupTerminal(renderer.Id, (byte)(alternateScreen ? 1 : 0));
                renderer.TerminalSetup = true;
                return renderer;
            }
            catch
            {
                renderer.Dispose();
                throw;
            }
        }
    }

    /// <summary>True after native terminal setup sent startup capability queries.</summary>
    internal bool TerminalSetup { get; private set; }

    /// <summary>Requested kitty keyboard flags, used when support is detected. Changing them does not re-push an active mode.</summary>
    public KittyKeyboardFlags KittyKeyboardFlags
    {
        get { lock (NativeRuntime.Gate) return (KittyKeyboardFlags)Native.GetKittyKeyboardFlags(Id); }
        set { lock (NativeRuntime.Gate) Native.SetKittyKeyboardFlags(Id, (byte)value); }
    }

    /// <summary>Feeds one complete terminal reply (DECRPM, DA1, XTVERSION, kitty query, CPR…) to native detection.
    /// Native may answer with follow-up queries and enable newly detected modes.</summary>
    public void ProcessCapabilityResponse(ReadOnlySpan<byte> response)
    {
        lock (NativeRuntime.Gate)
            fixed (byte* pointer = response)
                Native.ProcessCapabilityResponse(Id, pointer, checked((uint)response.Length));
    }

    /// <summary>Enables SGR mouse reporting with button/drag tracking, plus all motion when requested.</summary>
    public void EnableMouse(bool movement = true)
    {
        lock (NativeRuntime.Gate) Native.EnableMouse(Id, (byte)(movement ? 1 : 0));
    }

    public void DisableMouse()
    {
        lock (NativeRuntime.Gate) Native.DisableMouse(Id);
    }

    /// <summary>Re-sends every active mode (mouse, focus, paste, kitty/modifyOtherKeys), e.g. after focus returns.</summary>
    public void RestoreTerminalModes()
    {
        lock (NativeRuntime.Gate) Native.RestoreTerminalModes(Id);
    }

    private static uint Create(int width, int height, bool terminal)
    {
        OptimizedBuffer.Dimensions(width, height);

        lock (NativeRuntime.Gate)
        {
            NativeRuntime.EnsureLoaded();
            uint id = Native.CreateRenderer((uint)width, (uint)height, (byte)(terminal ? 0 : 1), 1, 0);
            if (id != 0)
            {
                Native.UseThread(id, 0);
                Native.ClearOnShutdown(id, 0);
            }
            return id;
        }
    }

    /// <summary>Borrowed buffer, invalid after render, resize or renderer disposal.</summary>
    public OptimizedBuffer NextBuffer
    {
        get
        {
            lock (NativeRuntime.Gate)
                return new(Native.NextBuffer(Id), this);
        }
    }

    public OptimizedBuffer CurrentBuffer
    {
        get
        {
            lock (NativeRuntime.Gate)
                return new(Native.CurrentBuffer(Id), this);
        }
    }

    /// <summary>Commits the next buffer. A skipped frame is a normal backpressure outcome, not an error.</summary>
    public FrameStatus RenderOnce(bool force = false)
    {
        lock (NativeRuntime.Gate)
        {
            byte status = Native.Render(Id, (byte)(force ? 1 : 0));
            InvalidateViews();
            if (status > 1) throw new InvalidOperationException($"Native render failed: status {status}.");
            return (FrameStatus)status;
        }
    }

    public CellFrame CaptureFrame()
    {
        lock (NativeRuntime.Gate)
        {
            using OptimizedBuffer buffer = CurrentBuffer;
            return buffer.Capture();
        }
    }

    public TerminalCapabilities Capabilities
    {
        get
        {
            lock (NativeRuntime.Gate)
            {
                Native.Capabilities(Id, out NativeCapabilities caps);
                return new(
                    Rgb: caps.Rgb != 0,
                    Ansi256: caps.Ansi256 != 0,
                    Hyperlinks: caps.Hyperlinks != 0,
                    UnicodeWidthMethod: (byte)caps.UnicodeWidthMethod,
                    Name: Encoding.UTF8.GetString(caps.Name, checked((int)caps.NameLength)),
                    Version: Encoding.UTF8.GetString(caps.Version, checked((int)caps.VersionLength))
                )
                {
                    KittyKeyboard = caps.KittyKeyboard != 0,
                    KittyGraphics = caps.KittyGraphics != 0,
                    Sixel = caps.Sixel != 0,
                    SgrPixels = caps.SgrPixels != 0,
                    FocusTracking = caps.FocusTracking != 0,
                    BracketedPaste = caps.BracketedPaste != 0,
                    SynchronizedOutput = caps.Sync != 0,
                    ColorSchemeUpdates = caps.ColorSchemeUpdates != 0,
                    ExplicitWidth = caps.ExplicitWidth != 0,
                    Osc52 = caps.Osc52 != 0,
                    Notifications = caps.Notifications != 0,
                    Remote = caps.Remote != 0,
                    FromXtVersion = caps.FromXtVersion != 0,
                };
            }
        }
    }

    public void Resize(int width, int height)
    {
        OptimizedBuffer.Dimensions(width, height);
        lock (NativeRuntime.Gate)
        {
            Native.ResizeRenderer(Id, (uint)width, (uint)height);
            InvalidateViews();
        }
    }

    public void SetBackground(Color color)
    {
        lock (NativeRuntime.Gate) Native.SetBackground(Id, &color);
    }

    /// <summary>Native cursor coordinates are one-based terminal positions.</summary>
    public void SetCursor(int x, int y, bool visible)
    {
        lock (NativeRuntime.Gate) Native.Cursor(Id, x, y, (byte)(visible ? 1 : 0));
    }

    /// <summary>The native cursor's one-based terminal position and visibility, useful after an editor places it.</summary>
    public CursorState Cursor
    {
        get
        {
            lock (NativeRuntime.Gate)
            {
                Native.GetCursorState(Id, out NativeCursorState state);
                return new(state.X, state.Y, state.Visible != 0);
            }
        }
    }

    public void AddHitRegion(int x, int y, int width, int height, uint id)
    {
        OptimizedBuffer.Dimensions(width, height);
        lock (NativeRuntime.Gate) Native.AddHit(Id, x, y, (uint)width, (uint)height, id);
    }

    /// <summary>Intersects later hit regions with this rectangle until <see cref="PopHitClip"/>.
    /// Paint uses the same clip stack as drawing, so a child outside an ancestor's visible region is not a hit.</summary>
    public void PushHitClip(int x, int y, int width, int height)
    {
        OptimizedBuffer.Dimensions(width, height);
        lock (NativeRuntime.Gate) Native.PushHitClip(Id, x, y, (uint)width, (uint)height);
    }

    public void PopHitClip()
    {
        lock (NativeRuntime.Gate) Native.PopHitClip(Id);
    }

    /// <summary>Drops every pending hit clip. Called before a paint pass so a failed frame cannot leak clips into the next one.</summary>
    public void ClearHitClips()
    {
        lock (NativeRuntime.Gate) Native.ClearHitClips(Id);
    }

    public uint CheckHit(int x, int y)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(x); ArgumentOutOfRangeException.ThrowIfNegative(y);
        lock (NativeRuntime.Gate) return Native.Hit(Id, (uint)x, (uint)y);
    }

}

/// <summary>A snapshot of the native terminal cursor. X and Y are one-based terminal positions.</summary>
public readonly record struct CursorState(uint X, uint Y, bool Visible);

/// <summary>Native capability snapshot. Detected values change as terminal replies are processed.</summary>
public sealed record TerminalCapabilities(bool Rgb, bool Ansi256, bool Hyperlinks, byte UnicodeWidthMethod, string Name, string Version)
{
    public bool KittyKeyboard { get; init; }
    public bool KittyGraphics { get; init; }
    public bool Sixel { get; init; }
    public bool SgrPixels { get; init; }
    public bool FocusTracking { get; init; }
    public bool BracketedPaste { get; init; }
    public bool SynchronizedOutput { get; init; }
    public bool ColorSchemeUpdates { get; init; }
    public bool ExplicitWidth { get; init; }
    public bool Osc52 { get; init; }
    public bool Notifications { get; init; }
    public bool Remote { get; init; }
    /// <summary>Name and version came from an XTVERSION reply rather than the environment.</summary>
    public bool FromXtVersion { get; init; }
}

/// <summary>Native render outcome: `renderer.zig` RenderStatus rendered/skipped.</summary>
public enum FrameStatus : byte
{
    Rendered = 0,
    Skipped = 1
}
