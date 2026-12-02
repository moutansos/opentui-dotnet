using System.Globalization;
using System.Runtime.CompilerServices;

namespace Bbt.OpenTui.Text;

/// <summary>Null colors/link inherit; attributes accumulate with bitwise OR in inline nodes.</summary>
public readonly record struct TextStyle(Color? Foreground = null, Color? Background = null,
    TextAttributes Attributes = TextAttributes.None, string? Link = null)
{
    internal TextStyle Inherit(TextStyle parent) => new(Foreground ?? parent.Foreground,
        Background ?? parent.Background, Attributes | parent.Attributes, Link ?? parent.Link);
}

public sealed record StyledChunk(string Text, TextStyle Style = default)
{
    public static implicit operator StyledChunk(string text) => new(text);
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

    /// <summary>Adds links to visible bare HTTP(S) URLs, including URLs split across chunks.
    /// Existing links are preserved. An optional theme supplies the <c>markup.link.label</c> style.</summary>
    public StyledText DetectLinks(SyntaxStyle? syntaxStyle = null) => BareLinks.Detect(this, syntaxStyle);

    /// <summary>Composes literal text, formatted values, styled chunks and other styled text without flattening their styles.</summary>
    public static StyledText Compose(StyledTextInterpolatedStringHandler text) => text.Build();

    public static StyledChunk Bold(StyledChunk chunk) => WithAttributes(TextAttributes.Bold, chunk);
    public static StyledChunk WithAttributes(TextAttributes attributes, StyledChunk chunk) => Apply(chunk, new(Attributes: attributes));
    public static StyledChunk Fg(Color color, StyledChunk chunk) => Apply(chunk, new(Foreground: color));
    public static StyledChunk Fg(string name, StyledChunk chunk) => Fg(Color.FromName(name), chunk);
    public static StyledChunk Bg(Color color, StyledChunk chunk) => Apply(chunk, new(Background: color));
    public static StyledChunk Bg(string name, StyledChunk chunk) => Bg(Color.FromName(name), chunk);
    public static StyledChunk Link(string url, StyledChunk chunk)
    {
        ArgumentNullException.ThrowIfNull(url);
        return Apply(chunk, new(Link: url));
    }

    private static StyledChunk Apply(StyledChunk chunk, TextStyle style)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        return chunk with { Style = style.Inherit(chunk.Style) };
    }
}

/// <summary>Compiler-facing handler used by <see cref="StyledText.Compose"/>.</summary>
[InterpolatedStringHandler]
public ref struct StyledTextInterpolatedStringHandler(int literalLength, int formattedCount)
{
    private readonly List<StyledChunk> chunks = new(formattedCount + (literalLength != 0 ? 1 : 0));

    public void AppendLiteral(string text) => chunks.Add(new(text));
    public void AppendFormatted(StyledChunk chunk) => chunks.Add(chunk);
    public void AppendFormatted(StyledText text) => chunks.AddRange(text.Chunks);
    public void AppendFormatted<T>(T value, string? format = null) => AppendLiteral(value is IFormattable formatted
        ? formatted.ToString(format, CultureInfo.CurrentCulture) ?? ""
        : value?.ToString() ?? "");

    internal StyledText Build() => chunks is null ? new StyledText() : new StyledText(chunks);
}
