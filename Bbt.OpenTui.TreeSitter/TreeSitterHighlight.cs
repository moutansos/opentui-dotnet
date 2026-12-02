using System.Collections.Immutable;

namespace Bbt.OpenTui.TreeSitter;

/// <summary>One query capture with half-open UTF-16 offsets in the original text, including zero-width captures.</summary>
public readonly record struct TreeSitterCapture(int Start, int End, string Group, string? InjectionLanguage = null,
    bool ContainsInjection = false, string? Conceal = null, string? ConcealLines = null);

/// <summary>An owned snapshot. Overlapping and duplicate captures are retained in query order at a shared start.</summary>
public sealed record TreeSitterHighlight(string Text, string FileType, bool HasParser, ImmutableArray<TreeSitterCapture> Captures,
    long? DocumentId = null, long? Version = null, bool UsedPreviousTree = false);
