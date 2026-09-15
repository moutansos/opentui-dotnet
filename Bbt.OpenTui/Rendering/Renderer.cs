using Bbt.OpenTui.Interop;
using System.Text;

namespace Bbt.OpenTui.Rendering;

/// <summary>Explicit native frame lifecycle with memory output. No terminal setup, probing, or scheduling.</summary>
public sealed unsafe class Renderer : NativeResource
{
    public Renderer(int width, int height) : this(width, height, false, false) { }
    private Renderer(int width, int height, bool terminal, bool moshCompatibility) : base(Create(width, height, terminal, moshCompatibility), h => Native.DestroyRenderer(h, 0)) { }
    /// <summary>Explicitly opts into native stdout output and terminal setup. Dispose to restore terminal modes.</summary>
    public static Renderer CreateTerminal(int width, int height, bool alternateScreen = true) =>
        CreateTerminal(width, height, alternateScreen, moshCompatibility: false);
    /// <summary>Creates a terminal renderer, optionally repositioning after graphemes to keep borders aligned over mosh.</summary>
    /// <remarks>The mosh profile uses the native screen-compatible output path with Unicode buffer widths.</remarks>
    public static Renderer CreateTerminal(int width, int height, bool alternateScreen, bool moshCompatibility)
    {
        lock (NativeRuntime.Gate)
        {
            var renderer = new Renderer(width, height, true, moshCompatibility);
            try
            {
                Native.SetupTerminal(renderer.Id, (byte)(alternateScreen ? 1 : 0));
                return renderer;
            }
            catch { renderer.Dispose(); throw; }
        }
    }
    private static uint Create(int width, int height, bool terminal, bool moshCompatibility)
    {
        OptimizedBuffer.Dimensions(width, height);
        lock (NativeRuntime.Gate)
        {
            NativeRuntime.EnsureLoaded();
            uint id = Native.CreateRenderer((uint)width, (uint)height, (byte)(terminal ? 0 : 1), 1, 0);
            if (id != 0)
            {
                try
                {
                    Native.UseThread(id, 0); Native.ClearOnShutdown(id, 0);
                    if (moshCompatibility)
                    {
                        // This pin has no explicit-cursor capability setter. Its screen profile
                        // enables absolute positioning after graphemes and conservative protocols.
                        // Keep Unicode layout consistent with managed text/editor/offscreen buffers.
                        SetEnvironment(id, "TERM"u8, "screen"u8);
                        SetEnvironment(id, "OPENTUI_FORCE_UNICODE"u8, "1"u8);
                        SetEnvironment(id, "OPENTUI_FORCE_EXPLICIT_WIDTH"u8, "0"u8);
                        SetEnvironment(id, "OPENTUI_GRAPHICS"u8, "0"u8);
                    }
                }
                catch { Native.DestroyRenderer(id, 0); throw; }
            }
            return id;
        }
    }
    private static void SetEnvironment(uint id, ReadOnlySpan<byte> key, ReadOnlySpan<byte> value)
    {
        fixed (byte* k = key) fixed (byte* v = value)
            if (Native.SetTerminalEnvVar(id, k, (uint)key.Length, v, (uint)value.Length) == 0)
                throw new InvalidOperationException("Native terminal compatibility configuration failed.");
    }
    /// <summary>Borrowed buffer, invalid after render, resize or renderer disposal.</summary>
    public OptimizedBuffer NextBuffer { get { lock (NativeRuntime.Gate) return new(Native.NextBuffer(Id), this); } }
    public OptimizedBuffer CurrentBuffer { get { lock (NativeRuntime.Gate) return new(Native.CurrentBuffer(Id), this); } }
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
    public CellFrame CaptureFrame() { lock (NativeRuntime.Gate) { using var buffer = CurrentBuffer; return buffer.Capture(); } }
    public TerminalCapabilities Capabilities
    {
        get
        {
            lock (NativeRuntime.Gate)
            {
                Native.Capabilities(Id, out var caps);
                return new(caps.Rgb != 0, caps.Ansi256 != 0, caps.Hyperlinks != 0, caps.Unicode,
                    Encoding.UTF8.GetString(caps.Name, checked((int)caps.NameLength)),
                    Encoding.UTF8.GetString(caps.Version, checked((int)caps.VersionLength)))
                    { ExplicitCursorPositioning = caps.ExplicitCursorPositioning != 0 };
            }
        }
    }
    public void Resize(int width, int height)
    {
        OptimizedBuffer.Dimensions(width, height);
        lock (NativeRuntime.Gate) { Native.ResizeRenderer(Id, (uint)width, (uint)height); InvalidateViews(); }
    }
    public void SetBackground(Color color) { lock (NativeRuntime.Gate) Native.SetBackground(Id, &color); }
    /// <summary>Native cursor coordinates are one-based terminal positions.</summary>
    public void SetCursor(int x, int y, bool visible) { lock (NativeRuntime.Gate) Native.Cursor(Id, x, y, (byte)(visible ? 1 : 0)); }
    public void AddHitRegion(int x, int y, int width, int height, uint id)
    {
        OptimizedBuffer.Dimensions(width, height);
        lock (NativeRuntime.Gate) Native.AddHit(Id, x, y, (uint)width, (uint)height, id);
    }
    public uint CheckHit(int x, int y)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(x); ArgumentOutOfRangeException.ThrowIfNegative(y);
        lock (NativeRuntime.Gate) return Native.Hit(Id, (uint)x, (uint)y);
    }
}

public sealed record TerminalCapabilities(bool Rgb, bool Ansi256, bool Hyperlinks, byte UnicodeWidthMethod, string Name, string Version)
{
    public bool ExplicitCursorPositioning { get; init; }
}

/// <summary>Native render outcome: `renderer.zig` RenderStatus rendered/skipped.</summary>
public enum FrameStatus : byte { Rendered = 0, Skipped = 1 }
