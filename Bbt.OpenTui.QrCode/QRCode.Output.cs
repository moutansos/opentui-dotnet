// Adapted from OpenTUI qrcode.render.ts (MIT); see NOTICE.md.
using System.Security;
using System.Text;

namespace Bbt.OpenTui.QrCode;

public sealed partial class QRCode
{
    /// <summary>Serializes two terminal columns per module. ANSI output uses explicit black and white backgrounds.</summary>
    public string ToTerminalString(int border = MinimumQuietZone, bool ansi = false, bool invert = false)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(border, MinimumQuietZone);
        int extent = checked(Size + 2 * border);
        StringBuilder output = new();
        string dark = ansi ? "\x1b[40m  " : "██";
        string light = ansi ? "\x1b[47m  " : "  ";
        if (invert) (dark, light) = (light, dark);
        for (int y = 0; y < extent; y++)
        {
            if (y != 0) output.Append('\n');
            for (int x = 0; x < extent; x++)
                output.Append((uint)(y - border) < Size && (uint)(x - border) < Size && modules[y - border][x - border] ? dark : light);
            if (ansi) output.Append("\x1b[0m");
        }
        return output.ToString();
    }

    /// <summary>Serializes an SVG with a light background and horizontal runs of dark modules.</summary>
    public string ToSvgString(int border = MinimumQuietZone, double moduleSize = 1, string lightColor = "#FFFFFF", string darkColor = "#000000")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(border, MinimumQuietZone);
        ArgumentNullException.ThrowIfNull(lightColor);
        ArgumentNullException.ThrowIfNull(darkColor);
        double dimension = (Size + border * 2d) * moduleSize;
        if (moduleSize <= 0 || !double.IsFinite(dimension)) throw new ArgumentOutOfRangeException(nameof(moduleSize));
        StringBuilder output = new();
        output.Append(FormattableString.Invariant($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {dimension} {dimension}\" width=\"{dimension}\" height=\"{dimension}\" shape-rendering=\"crispEdges\">"));
        output.Append("<rect width=\"100%\" height=\"100%\" fill=\"").Append(SecurityElement.Escape(lightColor)).Append("\"/><path d=\"");
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size;)
            {
                if (!modules[y][x]) { x++; continue; }
                int start = x;
                while (x < Size && modules[y][x]) x++;
                double width = (x - start) * moduleSize;
                output.Append(FormattableString.Invariant($"M{(start + (double)border) * moduleSize},{(y + (double)border) * moduleSize}h{width}v{moduleSize}h-{width}z"));
            }
        }
        return output.Append("\" fill=\"").Append(SecurityElement.Escape(darkColor)).Append("\"/></svg>").ToString();
    }
}
