using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.TreeSitter;

/// <summary>File type lookups from OpenTUI 0.8.4. A mapping does not install a grammar.</summary>
public static class TreeSitterFileTypes
{
    public static string? FromExtension(string extension) => CodeFileTypes.FromExtension(extension);
    public static string? FromPath(string path) => CodeFileTypes.FromPath(path);
    public static string? FromInfoString(string infoString) => CodeFileTypes.FromInfoString(infoString);
}
