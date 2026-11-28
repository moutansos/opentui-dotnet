using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Renderables;

/// <summary>Native logical and wrapped row information, for consumers such as line-number gutters.</summary>
public interface ILineInfoProvider
{
    uint LineCount { get; }
    int VirtualLineCount { get; }
    double ScrollY { get; }

    /// <summary>All visual rows, including those outside the viewport.</summary>
    IReadOnlyList<TextLineInfo> GetLogicalLineInfo();

    /// <summary>Returns up to <paramref name="lineCount"/> zero-based logical source row numbers,
    /// starting at the zero-based virtual row <paramref name="startLine"/>, independent of scrolling.</summary>
    IReadOnlyList<uint> GetLineSources(int startLine, int lineCount);
}
