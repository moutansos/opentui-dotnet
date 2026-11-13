namespace Bbt.OpenTui.Text;

/// <summary>Null colors/link inherit; attributes accumulate with bitwise OR in inline nodes.</summary>
public readonly record struct TextStyle(Color? Foreground = null, Color? Background = null,
    TextAttributes Attributes = TextAttributes.None, string? Link = null)
{
    internal TextStyle Inherit(TextStyle parent) => new(Foreground ?? parent.Foreground,
        Background ?? parent.Background, Attributes | parent.Attributes, Link ?? parent.Link);
}

public sealed record StyledChunk(string Text, TextStyle Style = default);

/// <summary>A style token belonging to one text buffer, not a transferable native handle.</summary>
public sealed class TextHighlightStyle
{
    internal TextHighlightStyle(TextBuffer owner, uint id) { Owner = owner; Id = id; }
    internal TextBuffer Owner { get; }
    internal uint Id { get; }
}

/// <summary>An immutable snapshot of chunks. Native text layout treats their concatenation as one flow.</summary>
public sealed class StyledText
{
    public StyledText(params IEnumerable<StyledChunk> chunks)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        StyledChunk[] snapshot = chunks.ToArray();
        foreach (StyledChunk chunk in snapshot)
        {
            ArgumentNullException.ThrowIfNull(chunk);
            ArgumentNullException.ThrowIfNull(chunk.Text);
            // A chunk may divide a grapheme, but not a UTF-16 surrogate pair.
            _ = TextCoordinates.Utf8.GetByteCount(chunk.Text);
        }
        Chunks = Array.AsReadOnly(snapshot);
    }

    public IReadOnlyList<StyledChunk> Chunks { get; }
    public override string ToString() => string.Concat(Chunks.Select(chunk => chunk.Text));
}
