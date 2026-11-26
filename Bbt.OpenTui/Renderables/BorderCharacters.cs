using System.Text;

namespace Bbt.OpenTui.Renderables;

/// <summary>Custom border glyphs. Each rune must be printable and occupy one cell according to the native scene.</summary>
/// <remarks>Use a space for a blank border cell. Junctions form part of the native set even though a box only draws its corners and edges.</remarks>
public readonly record struct BorderCharacters(
    Rune TopLeft, Rune TopRight, Rune BottomLeft, Rune BottomRight,
    Rune Horizontal, Rune Vertical, Rune TopT, Rune BottomT, Rune LeftT, Rune RightT, Rune Cross);
