using System.Globalization;
using System.Runtime.InteropServices;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui;

public enum ColorIntent { Rgb = 0, Indexed = 1, Default = 2 }

/// <summary>Exact native packed RGBA channels, including palette/default intent metadata.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 2)]
public readonly record struct Color(ushort PackedRed, ushort PackedGreen, ushort PackedBlue, ushort PackedAlpha)
{
    public byte Red => (byte)PackedRed;
    public byte Green => (byte)PackedGreen;
    public byte Blue => (byte)PackedBlue;
    public byte Alpha => (byte)PackedAlpha;
    public ColorIntent Intent => (ColorIntent)(PackedGreen >> (int)OT_COLOR_META_SHIFT);
    public byte? PaletteIndex => Intent == ColorIntent.Indexed ? (byte)(PackedRed >> (int)OT_COLOR_META_SHIFT) : null;
    public static Color Rgb(byte red, byte green, byte blue, byte alpha = 255) => new(red, green, blue, alpha);
    public static Color Black => Rgb(0, 0, 0);
    public static Color White => Rgb(255, 255, 255);
    public static Color Transparent => Rgb(0, 0, 0, 0);

    /// <summary>Quantizes normalized RGBA. Finite values clamp to [0,1]; non-finite values become zero.</summary>
    public static Color FromValues(double red, double green, double blue, double alpha = 1) =>
        Rgb(Quantize(red), Quantize(green), Quantize(blue), Quantize(alpha));

    private static byte Quantize(double value) =>
        (byte)Math.Round(ClampUnit(value) * 255, MidpointRounding.AwayFromZero);

    private static double ClampUnit(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;

    /// <summary>Creates RGB from hue in degrees and normalized saturation and value. Hue wraps at 360°.</summary>
    public static Color FromHsv(double hue, double saturation, double value, double alpha = 1)
    {
        if (!double.IsFinite(hue)) throw new ArgumentOutOfRangeException(nameof(hue));
        double sector = hue % 360 / 60;
        if (sector < 0) sector += 6;
        int index = (int)sector;
        double fraction = sector - index;
        double s = ClampUnit(saturation), v = ClampUnit(value);
        double low = v * (1 - s);
        double falling = v * (1 - fraction * s);
        double rising = v * (1 - (1 - fraction) * s);
        return index switch
        {
            1 => FromValues(falling, v, low, alpha),
            2 => FromValues(low, v, rising, alpha),
            3 => FromValues(low, falling, v, alpha),
            4 => FromValues(rising, low, v, alpha),
            5 => FromValues(v, low, falling, alpha),
            _ => FromValues(v, rising, low, alpha),
        };
    }

    /// <summary>Creates terminal ANSI-256 intent with a conventional RGB snapshot, or a supplied RGBA snapshot.</summary>
    public static Color FromIndex(int index, Color? snapshot = null)
    {
        if ((uint)index > 255) throw new ArgumentOutOfRangeException(nameof(index));
        return (snapshot ?? AnsiSnapshot(index)).WithIntent(OT_COLOR_INDEXED, index);
    }

    /// <summary>Uses the terminal default for the drawing channel, with an opaque white fallback snapshot.</summary>
    public static Color DefaultForeground(Color? snapshot = null) => (snapshot ?? White).WithIntent(OT_COLOR_DEFAULT);

    /// <summary>Uses the terminal default for the drawing channel, with an opaque black fallback snapshot.</summary>
    public static Color DefaultBackground(Color? snapshot = null) => (snapshot ?? Black).WithIntent(OT_COLOR_DEFAULT);

    private Color WithIntent(uint intent, int slot = 0) => new(
        (ushort)(Red | (slot << (int)OT_COLOR_META_SHIFT)),
        (ushort)(Green | (intent << (int)OT_COLOR_META_SHIFT)), Blue, Alpha);

    internal static Color AnsiSnapshot(int index)
    {
        ReadOnlySpan<uint> ansi16 = [0x000000, 0x800000, 0x008000, 0x808000, 0x000080, 0x800080, 0x008080, 0xc0c0c0,
            0x808080, 0xff0000, 0x00ff00, 0xffff00, 0x0000ff, 0xff00ff, 0x00ffff, 0xffffff];
        if (index < ansi16.Length) return FromRgb24(ansi16[index]);
        if (index >= 232)
        {
            byte gray = (byte)(8 + (index - 232) * 10);
            return Rgb(gray, gray, gray);
        }
        ReadOnlySpan<byte> levels = [0, 95, 135, 175, 215, 255];
        int cube = index - 16;
        return Rgb(levels[cube / 36], levels[cube / 6 % 6], levels[cube % 6]);
    }

    /// <summary>Parses the pinned named palette or RGB/RGBA hex, with an optional leading '#'.</summary>
    /// <exception cref="FormatException">The value is neither a known name nor a valid hex color.</exception>
    public static Color Parse(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return TryFromHex(value, out Color color) ? color : FromName(value);
    }

    /// <summary>Parses 3, 4, 6 or 8 hexadecimal digits in RGB(A) order, optionally prefixed by '#'.</summary>
    public static Color FromHex(string hex)
    {
        ArgumentNullException.ThrowIfNull(hex);
        if (!TryFromHex(hex, out Color color)) throw new FormatException($"Invalid OpenTUI hex color '{hex}'.");
        return color;
    }

    private static bool TryFromHex(ReadOnlySpan<char> hex, out Color color)
    {
        color = default;
        if (!hex.IsEmpty && hex[0] == '#') hex = hex[1..];
        if (hex.Length is not (3 or 4 or 6 or 8)) return false;
        foreach (char digit in hex)
            if (!char.IsAsciiHexDigit(digit)) return false;
        uint packed = uint.Parse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        color = hex.Length switch
        {
            3 => Rgb(Expand(packed >> 8), Expand(packed >> 4), Expand(packed)),
            4 => Rgb(Expand(packed >> 12), Expand(packed >> 8), Expand(packed >> 4), Expand(packed)),
            6 => FromRgb24(packed),
            _ => FromRgb24(packed >> 8, (byte)packed),
        };
        return true;
    }

    private static byte Expand(uint nibble) => (byte)((nibble & 15) * 17);
    private static Color FromRgb24(uint rgb, byte alpha = 255) => Rgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, alpha);

    /// <summary>Formats the RGBA snapshot as lowercase #rrggbb or #rrggbbaa. Hex does not encode terminal intent.</summary>
    public string ToHex() => Alpha == 255 ? $"#{Red:x2}{Green:x2}{Blue:x2}" : $"#{Red:x2}{Green:x2}{Blue:x2}{Alpha:x2}";

    // The checked ABI packs slot and intent into the red and green high bytes.
    // buffer.zig:validateColor accepts exactly canonical metadata; snapshots use
    // the low bytes and need not match the palette slot's RGB.
    /// <summary>Checks that the packed channels and color intent are accepted by the native drawing API.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The packed color is invalid.</exception>
    public void ValidatePacked(string parameter)
    {
        uint intent = (uint)PackedGreen >> (int)OT_COLOR_META_SHIFT;
        if (((uint)(PackedBlue | PackedAlpha) & ~OT_COLOR_CHANNEL_MASK) != 0 || intent > OT_COLOR_DEFAULT ||
            (intent != OT_COLOR_INDEXED && ((uint)PackedRed & ~OT_COLOR_CHANNEL_MASK) != 0))
            throw new ArgumentOutOfRangeException(parameter, "Invalid packed OpenTUI color metadata.");
    }

    /// <summary>Resolves the pinned OpenTUI color names (case-insensitive), including transparent and bright variants.</summary>
    /// <exception cref="FormatException">The name is not in the OpenTUI palette.</exception>
    public static Color FromName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        // The CSS_COLOR_NAMES palette in Core 0.8.4 lib/RGBA.ts. These are RGB
        // snapshots, not ANSI indices or terminal default-color intents.
        string key = name.ToLowerInvariant();
        if (key == "transparent") return Transparent;
        uint rgb = key switch
        {
            "black" => 0x000000, "white" or "brightwhite" => 0xffffff,
            "red" => 0xff0000, "green" => 0x008000, "blue" => 0x0000ff, "yellow" => 0xffff00,
            "cyan" or "aqua" => 0x00ffff, "magenta" or "fuchsia" => 0xff00ff, "silver" => 0xc0c0c0,
            "gray" or "grey" => 0x808080, "maroon" => 0x800000, "olive" => 0x808000, "lime" => 0x00ff00,
            "teal" => 0x008080, "navy" => 0x000080, "purple" => 0x800080, "orange" => 0xffa500,
            "brightblack" => 0x666666, "brightred" => 0xff6666, "brightgreen" => 0x66ff66,
            "brightblue" => 0x6666ff, "brightyellow" => 0xffff66, "brightcyan" => 0x66ffff, "brightmagenta" => 0xff66ff,
            _ => throw new FormatException($"Unknown OpenTUI color name '{name}'."),
        };
        return FromRgb24(rgb);
    }
}

[Flags]
public enum TextAttributes : uint
{
    None = 0,
    Bold = 1,
    Dim = 2,
    Italic = 4,
    Underline = 8,
    Blink = 16,
    Inverse = 32,
    Hidden = 64,
    Strikethrough = 128
}

public enum WidthMethod : byte
{
    WcWidth = 0,
    Unicode = 1,
    NoZwj = 2,
    UnicodeWide = 3
}
