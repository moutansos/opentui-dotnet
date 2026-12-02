using System.Text.RegularExpressions;

namespace Bbt.OpenTui.Text;

internal static partial class BareLinks
{
    // ECMAScript whitespace, plus the delimiters used by OpenTUI 0.8.4.
    [GeneratedRegex("[Hh][Tt][Tt][Pp][Ss]?://[^\\u0009-\\u000D \\u00A0\\u1680\\u2000-\\u200A\\u2028\\u2029\\u202F\\u205F\\u3000\\uFEFF<>\"`]+")]
    private static partial Regex Urls();

    internal static StyledText Detect(StyledText text, SyntaxStyle? syntaxStyle)
    {
        string content = text.ToString();
        var ranges = new List<(int Start, int End, string Url)>();
        foreach (Match match in Urls().Matches(content))
        {
            ReadOnlySpan<char> url = content.AsSpan(match.Index, match.Length);
            int extraCloses = url.Count(')') - url.Count('(');
            int length = url.Length;
            while (length > 0)
            {
                char last = url[length - 1];
                if (last == ')' && extraCloses > 0) extraCloses--;
                else if (!".,!?;:]}'".Contains(last)) break;
                length--;
            }
            ranges.Add((match.Index, match.Index + length, url[..length].ToString()));
        }
        if (ranges.Count == 0) return text;

        TextStyle label = syntaxStyle?.MergeStyles("markup.link.label") ?? default;
        List<StyledChunk> result = new(text.Chunks.Count);
        int offset = 0, index = 0;
        bool changed = false;
        foreach (StyledChunk chunk in text.Chunks)
        {
            int start = offset;
            offset += chunk.Text.Length;
            if (chunk.Text.Length == 0 || chunk.Style.Link is { Length: > 0 })
            {
                result.Add(chunk);
                continue;
            }

            int position = start;
            while (position < offset && index < ranges.Count)
            {
                var range = ranges[index];
                if (range.End <= position) { index++; continue; }
                if (range.Start >= offset) break;

                int linkStart = Math.Max(position, range.Start);
                int linkEnd = Math.Min(offset, range.End);
                if (position < linkStart) result.Add(chunk with { Text = chunk.Text[(position - start)..(linkStart - start)] });
                result.Add(new(chunk.Text[(linkStart - start)..(linkEnd - start)], (label with { Link = range.Url }).Inherit(chunk.Style)));
                changed = true;
                position = linkEnd;
            }

            if (position == start) result.Add(chunk);
            else if (position < offset) result.Add(chunk with { Text = chunk.Text[(position - start)..] });
        }
        return changed ? new(result) : text;
    }
}
