using System.Collections.Immutable;
using System.Globalization;

namespace Bbt.OpenTui.Renderables;

internal enum PatchLineKind { Context, Removed, Added }

internal readonly record struct PatchLine(string Text, PatchLineKind Kind, int OldNumber, int NewNumber);

// The viewer consumes one file. Counts, rather than header-looking text inside a hunk,
// delimit its payload. EOL markers annotate the preceding line but never consume a row.
internal sealed record UnifiedPatch(string? OldPath, string? NewPath, ImmutableArray<ImmutableArray<PatchLine>> Hunks)
{
    private const string NoNewline = "\\ No newline at end of file";
    private const string FileSeparator = "===================================================================";

    internal static UnifiedPatch? Parse(string patch)
    {
        if (string.IsNullOrWhiteSpace(patch)) return null;

        string[] lines = patch.Split('\n');
        for (int i = 0; i < lines.Length; i++)
            if (lines[i].EndsWith('\r')) lines[i] = lines[i][..^1];
        lines[0] = lines[0].TrimStart('\uFEFF');

        string? oldPath = null, newPath = null, renameFrom = null, renameTo = null;
        var hunks = ImmutableArray.CreateBuilder<ImmutableArray<PatchLine>>();
        bool gitHeader = false, fileHeaders = false, recognized = false;
        for (int i = 0; i < lines.Length;)
        {
            string line = lines[i];
            if (IsGnuDirectoryStatus(line))
            {
                // Recursive diff reports unmatched entries without a file header or hunk.
                i++;
                continue;
            }
            if (line.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                if (recognized) break;
                gitHeader = recognized = true;
            }
            else if (line.StartsWith("diff ", StringComparison.Ordinal) ||
                line.StartsWith("Index: ", StringComparison.Ordinal) || line == FileSeparator)
            {
                // GNU recursive diffs label each file with the diff command. jsdiff can
                // emit an index, an underline, or both. Require actual file headers after
                // any of them so a loose preamble cannot hide invalid hunk payload.
                int headers = i + 1;
                if (line.StartsWith("Index: ", StringComparison.Ordinal) && headers < lines.Length && lines[headers] == FileSeparator)
                    headers++;
                if (headers + 1 >= lines.Length || !lines[headers].StartsWith("--- ", StringComparison.Ordinal) ||
                    !lines[headers + 1].StartsWith("+++ ", StringComparison.Ordinal))
                    throw Error(i, "Expected --- and +++ file headers after the patch preamble.");
                if (recognized) break;
                i = headers;
                continue;
            }
            else if (line.StartsWith("--- ", StringComparison.Ordinal))
            {
                if (i + 1 == lines.Length || !lines[i + 1].StartsWith("+++ ", StringComparison.Ordinal))
                    throw Error(i, "Expected a +++ file header after the --- header.");
                if (fileHeaders || hunks.Count != 0) break;
                oldPath = FilePath(line);
                newPath = FilePath(lines[++i]);
                if (oldPath.Length == 0 || newPath.Length == 0) throw Error(i, "Missing file path.");
                fileHeaders = recognized = true;
            }
            else if (line.StartsWith("@@", StringComparison.Ordinal))
            {
                hunks.Add(ReadHunk(lines, ref i));
                recognized = true;
                continue;
            }
            else if (gitHeader && !fileHeaders && hunks.Count == 0)
            {
                if (line.StartsWith("rename from ", StringComparison.Ordinal)) renameFrom = line[12..];
                else if (line.StartsWith("rename to ", StringComparison.Ordinal)) renameTo = line[10..];
                else if (line.StartsWith("GIT binary patch", StringComparison.Ordinal) ||
                    line.StartsWith("Binary files ", StringComparison.Ordinal)) break;
                else if (line.Length != 0 && !IsGitMetadata(line)) throw Error(i, "Unexpected Git patch metadata.");
            }
            else if (line.Length != 0)
            {
                throw Error(i, "Expected a unified file or hunk header.");
            }
            i++;
        }

        if ((renameFrom is null) != (renameTo is null) || renameFrom is "" || renameTo is "")
            throw new FormatException("Expected both rename from and rename to paths.");
        if (!recognized) return null;
        return new(renameFrom ?? oldPath, renameTo ?? newPath, hunks.ToImmutable());
    }

    private static ImmutableArray<PatchLine> ReadHunk(string[] lines, ref int index)
    {
        ReadOnlySpan<char> header = lines[index];
        const string Prefix = "@@ -";
        if (!header.StartsWith(Prefix, StringComparison.Ordinal)) throw Error(index, "Invalid hunk header.");
        header = header[Prefix.Length..];
        if (!ReadRange(ref header, out int oldStart, out int oldCount) ||
            !header.StartsWith(" +", StringComparison.Ordinal)) throw Error(index, "Invalid old hunk range.");
        header = header[2..];
        if (!ReadRange(ref header, out int newStart, out int newCount) ||
            !header.StartsWith(" @@", StringComparison.Ordinal)) throw Error(index, "Invalid new hunk range.");
        if (header.Length > 3 && header[3] is not (' ' or '\t')) throw Error(index, "Invalid hunk header delimiter.");

        var result = ImmutableArray.CreateBuilder<PatchLine>();
        int oldRemaining = oldCount, newRemaining = newCount;
        bool canMark = false;
        index++;
        while (index < lines.Length)
        {
            string line = lines[index];
            if (line == NoNewline)
            {
                if (!canMark) throw Error(index, "A no-newline marker must follow a hunk line.");
                canMark = false;
                index++;
                continue;
            }
            if (oldRemaining == 0 && newRemaining == 0) break;
            canMark = true;
            string text = line.Length == 0 ? "" : line[1..];
            switch (line.Length == 0 ? '\0' : line[0])
            {
                case ' ' when oldRemaining > 0 && newRemaining > 0:
                    result.Add(new(text, PatchLineKind.Context, oldStart + (oldCount - oldRemaining--),
                        newStart + (newCount - newRemaining--)));
                    break;
                case '-' when oldRemaining > 0:
                    result.Add(new(text, PatchLineKind.Removed, oldStart + (oldCount - oldRemaining--), 0));
                    break;
                case '+' when newRemaining > 0:
                    result.Add(new(text, PatchLineKind.Added, 0, newStart + (newCount - newRemaining--)));
                    break;
                default:
                    throw Error(index, "Hunk lines do not match the declared old/new counts.");
            }
            index++;
        }
        if (oldRemaining != 0 || newRemaining != 0) throw Error(index, "The patch ended inside a hunk.");
        return result.ToImmutable();
    }

    private static bool ReadRange(ref ReadOnlySpan<char> header, out int start, out int count)
    {
        count = 1;
        if (!ReadNumber(ref header, out start)) return false;
        if (!header.IsEmpty && header[0] == ',')
        {
            header = header[1..];
            if (!ReadNumber(ref header, out count)) return false;
        }
        return count == 0 || start > 0 && (long)start + count - 1 <= int.MaxValue;
    }

    private static bool ReadNumber(ref ReadOnlySpan<char> header, out int number)
    {
        int end = 0;
        while (end < header.Length && char.IsAsciiDigit(header[end])) end++;
        bool valid = int.TryParse(header[..end], NumberStyles.None, CultureInfo.InvariantCulture, out number);
        header = header[end..];
        return valid;
    }

    private static string FilePath(string header)
    {
        int tab = header.IndexOf('\t', 4);
        return tab < 0 ? header[4..] : header[4..tab];
    }

    private static bool IsGnuDirectoryStatus(string line)
    {
        const string Prefix = "Only in ";
        const string Separator = ": ";
        if (!line.StartsWith(Prefix, StringComparison.Ordinal) || line.Length < Prefix.Length + Separator.Length + 2)
            return false;

        // Leave at least one character for both the directory and the entry name.
        int separator = line.IndexOf(Separator, Prefix.Length + 1, StringComparison.Ordinal);
        return separator >= 0 && separator + Separator.Length < line.Length;
    }

    private static bool IsGitMetadata(string line) => line.StartsWith("index ", StringComparison.Ordinal) ||
        line.StartsWith("old mode ", StringComparison.Ordinal) || line.StartsWith("new mode ", StringComparison.Ordinal) ||
        line.StartsWith("new file mode ", StringComparison.Ordinal) || line.StartsWith("deleted file mode ", StringComparison.Ordinal) ||
        line.StartsWith("similarity index ", StringComparison.Ordinal) || line.StartsWith("dissimilarity index ", StringComparison.Ordinal) ||
        line.StartsWith("copy from ", StringComparison.Ordinal) || line.StartsWith("copy to ", StringComparison.Ordinal);

    private static FormatException Error(int index, string message) => new($"Line {index + 1}: {message}");
}
