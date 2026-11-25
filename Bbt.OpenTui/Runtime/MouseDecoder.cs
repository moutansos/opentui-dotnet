using System.Text;
using Bbt.OpenTui.Input;

namespace Bbt.OpenTui.Runtime;

/// <summary>Decodes SGR (1006) and X10 mouse reports. Button state distinguishes drag from move.</summary>
internal sealed class MouseDecoder(MousePixelCellSize? pixelCellSize)
{
    private int pressed; // Bit per MouseButton.

    internal void Reset() => pressed = 0;

    /// <summary>CSI &lt; b ; x ; y (M|m), with either cell or pixel units declared by the source.</summary>
    internal MouseEventArgs? Sgr(ReadOnlySpan<byte> raw)
    {
        string[] fields = Encoding.ASCII.GetString(raw[3..^1]).Split(';');
        if (fields.Length != 3 || !Number(fields[0], out int code) || !Number(fields[1], out int x) || !Number(fields[2], out int y) || x < 1 || y < 1)
            return null;
        return Decode(code, x - 1, y - 1, raw[^1] == (byte)'m', raw, x10: false);
    }

    /// <summary>CSI M followed by three bytes offset by 32. Coordinates beyond 223 cannot be represented.</summary>
    internal MouseEventArgs? X10(ReadOnlySpan<byte> raw)
    {
        int code = raw[3] - 32, x = raw[4] == 0 ? 223 : raw[4] - 33, y = raw[5] == 0 ? 223 : raw[5] - 33;
        if (code < 0 || x < 0 || y < 0) return null;
        return Decode(code, x, y, false, raw, x10: true);
    }

    private MouseEventArgs? Decode(int code, int x, int y, bool release, ReadOnlySpan<byte> raw, bool x10)
    {
        if (code > 255) return null;
        int low = code & 3;
        KeyModifiers modifiers = ((code & 4) != 0 ? KeyModifiers.Shift : 0) | ((code & 8) != 0 ? KeyModifiers.Alt : 0) | ((code & 16) != 0 ? KeyModifiers.Control : 0);
        MouseButton button = (code & 128) != 0 ? (MouseButton)(8 + low) : low switch
        { 0 => MouseButton.Left, 1 => MouseButton.Middle, 2 => MouseButton.Right, _ => MouseButton.None };
        MousePixelPosition? pixels = null;
        InputProtocol protocol = x10 ? InputProtocol.X10Mouse : InputProtocol.SgrMouse;
        if (!x10 && pixelCellSize is { } size)
        {
            protocol = InputProtocol.SgrPixelMouse;
            pixels = new(x, y);
            x /= size.Width;
            y /= size.Height;
        }
        if ((code & 32) != 0)
        {
            MouseEventKind kind = button != MouseButton.None && pressed != 0 ? MouseEventKind.Drag : MouseEventKind.Move;
            return new(kind, x, y, button, modifiers, ScrollDirection.None, raw.ToArray(), protocol, 1, pixels);
        }
        if ((code & 64) != 0)
        {
            if (release) return null; // Wheel "releases" carry no information.
            ScrollDirection direction = low switch { 0 => ScrollDirection.Up, 1 => ScrollDirection.Down, 2 => ScrollDirection.Left, _ => ScrollDirection.Right };
            return new(MouseEventKind.Scroll, x, y, MouseButton.None, modifiers, direction, raw.ToArray(), protocol, 1, pixels);
        }
        // X10 reports an unidentified release as button 3.
        if (x10 && button == MouseButton.None)
        {
            pressed = 0;
            return new(MouseEventKind.Up, x, y, MouseButton.None, modifiers, ScrollDirection.None, raw.ToArray(), protocol);
        }
        if (button == MouseButton.None) return null;
        if (release) pressed &= ~(1 << (int)button);
        else pressed |= 1 << (int)button;
        return new(release ? MouseEventKind.Up : MouseEventKind.Down, x, y, button, modifiers, ScrollDirection.None, raw.ToArray(), protocol, 1, pixels);
    }

    private static bool Number(string value, out int result)
    {
        result = 0;
        return value.Length is > 0 and <= 10 && value.All(char.IsAsciiDigit) && int.TryParse(value, out result);
    }
}
