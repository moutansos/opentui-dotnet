using System.Runtime.InteropServices;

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
