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
    public static Renderer CreateTerminal(int width, int height, bool alternateScreen = true)
    {
        lock (NativeRuntime.Gate)
        {
            Renderer renderer = new(width, height, true);
            try
            {
                Native.SetupTerminal(renderer.Id, (byte)(alternateScreen ? 1 : 0));
                return renderer;
            }
            catch
            {
                renderer.Dispose();
                throw;
            }
        }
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
                );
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

public sealed record TerminalCapabilities(bool Rgb, bool Ansi256, bool Hyperlinks, byte UnicodeWidthMethod, string Name, string Version);

/// <summary>Native render outcome: `renderer.zig` RenderStatus rendered/skipped.</summary>
public enum FrameStatus : byte
{
    Rendered = 0,
    Skipped = 1
}
