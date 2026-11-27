using System.Runtime.InteropServices;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui;

/// <summary>Exact native packed RGBA channels, including palette/default intent metadata.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 2)]
public readonly record struct Color(ushort PackedRed, ushort PackedGreen, ushort PackedBlue, ushort PackedAlpha)
{
    public byte Red => (byte)PackedRed;
    public byte Green => (byte)PackedGreen;
    public byte Blue => (byte)PackedBlue;
    public byte Alpha => (byte)PackedAlpha;
    public static Color Rgb(byte red, byte green, byte blue, byte alpha = 255) => new(red, green, blue, alpha);
    public static Color Black => Rgb(0, 0, 0);
    public static Color White => Rgb(255, 255, 255);
    public static Color Transparent => Rgb(0, 0, 0, 0);

    // The checked ABI packs slot and intent into the red and green high bytes.
    // buffer.zig:validateColor accepts exactly canonical metadata; snapshots use
    // the low bytes and need not match the palette slot's RGB.
    internal void ValidatePacked(string parameter)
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
        return Rgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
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
