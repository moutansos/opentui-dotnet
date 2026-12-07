using System.Text.Json;
using Bbt.OpenTui.Rendering;

namespace Bbt.OpenTui.Fonts;

/// <summary>The seven cfonts bitmap faces shipped by OpenTUI 0.8.4.</summary>
public static class CFonts
{
    private static readonly Lazy<ASCIIFontFace> tiny = new(() => Load("tiny"));
    private static readonly Lazy<ASCIIFontFace> block = new(() => Load("block"));
    private static readonly Lazy<ASCIIFontFace> shade = new(() => Load("shade"));
    private static readonly Lazy<ASCIIFontFace> slick = new(() => Load("slick"));
    private static readonly Lazy<ASCIIFontFace> huge = new(() => Load("huge"));
    private static readonly Lazy<ASCIIFontFace> grid = new(() => Load("grid"));
    private static readonly Lazy<ASCIIFontFace> pallet = new(() => Load("pallet"));

    public static ASCIIFontFace Tiny => tiny.Value;
    public static ASCIIFontFace Block => block.Value;
    public static ASCIIFontFace Shade => shade.Value;
    public static ASCIIFontFace Slick => slick.Value;
    public static ASCIIFontFace Huge => huge.Value;
    public static ASCIIFontFace Grid => grid.Value;
    public static ASCIIFontFace Pallet => pallet.Value;

    private static ASCIIFontFace Load(string name)
    {
        using Stream stream = typeof(CFonts).Assembly.GetManifestResourceStream($"Bbt.OpenTui.Fonts.CFonts.{name}.json")
            ?? throw new InvalidDataException($"Missing cfonts bitmap face: {name}.");
        using JsonDocument document = JsonDocument.Parse(stream);
        JsonElement root = document.RootElement;
        var glyphs = new Dictionary<char, string[]>();
        foreach (JsonProperty entry in root.GetProperty("chars").EnumerateObject())
            glyphs.Add(entry.Name.Single(), entry.Value.EnumerateArray().Select(row => row.GetString()!).ToArray());
        return new(root.GetProperty("lines").GetInt32(), root.GetProperty("letterspace_size").GetInt32(), glyphs);
    }
}
