using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Renderables;

/// <summary>Native logical and wrapped row information, for consumers such as line-number gutters.</summary>
public interface ILineInfoProvider
{
    /// <summary>Unwrapped logical row count of the current view, including an active placeholder.</summary>
    uint LineCount { get; }
    int VirtualLineCount { get; }
    double ScrollY { get; }

    /// <summary>All visual rows, including those outside the viewport.</summary>
    IReadOnlyList<TextLineInfo> GetLogicalLineInfo();

    /// <summary>Copies a window of virtual rows, independent of scrolling, including native wrap indices.
    /// Providers with a bounded native query can override the default whole-document copy.</summary>
    IReadOnlyList<TextLineInfo> GetLineInfo(int startLine, int lineCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(startLine);
        ArgumentOutOfRangeException.ThrowIfNegative(lineCount);
        return lineCount == 0 ? [] : Slice(GetLogicalLineInfo(), startLine, lineCount);
    }

    /// <summary>Returns up to <paramref name="lineCount"/> zero-based logical source row numbers,
    /// starting at the zero-based virtual row <paramref name="startLine"/>, independent of scrolling.</summary>
    IReadOnlyList<uint> GetLineSources(int startLine, int lineCount);

    internal static IReadOnlyList<TextLineInfo> Slice(IReadOnlyList<TextLineInfo> rows, int start, int count)
    {
        int length = Math.Min(count, rows.Count - start);
        if (length <= 0) return [];
        if (start == 0 && length == rows.Count) return rows;
        TextLineInfo[] result = new TextLineInfo[length];
        for (int i = 0; i < length; i++) result[i] = rows[start + i];
        return Array.AsReadOnly(result);
    }

    internal static IReadOnlyList<uint> Sources(IReadOnlyList<TextLineInfo> rows)
    {
        uint[] sources = new uint[rows.Count];
        for (int i = 0; i < sources.Length; i++) sources[i] = rows[i].SourceLine;
        return Array.AsReadOnly(sources);
    }
}
