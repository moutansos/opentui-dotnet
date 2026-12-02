using System.Collections.Immutable;

namespace Bbt.OpenTui.Text;

/// <summary>A syntax capture with half-open UTF-16 offsets in the original source.</summary>
public readonly record struct CodeHighlight(int Start, int End, string Group, string? InjectionLanguage = null,
    bool ContainsInjection = false, string? Conceal = null, string? ConcealLines = null);

/// <summary>Produces syntax captures for a CodeRenderable without depending on a particular parser.</summary>
public interface ICodeHighlighter
{
    /// <summary>The owner to which this highlighter belongs.</summary>
    ResourceContext ResourceContext { get; }

    /// <summary>Receives a complete snapshot off the UI thread. Return null if the file type is unsupported.</summary>
    ValueTask<ImmutableArray<CodeHighlight>?> HighlightAsync(string content, string filetype, CancellationToken cancellationToken);
}
