using System.Text.RegularExpressions;

internal static partial class ReadmeSample
{
    private const string Marker = "<!-- package-verifier-sample -->";

    internal static (string Imports, string Body) Extract(string guide)
    {
        string[] lines = guide.ReplaceLineEndings("\n").Split('\n');
        int marker = Array.FindIndex(lines, line => line.Trim() == Marker);
        if (marker < 0) throw new InvalidDataException($"Testing README is missing its runnable sample marker: {Marker}");
        if (marker != Array.FindLastIndex(lines, line => line.Trim() == Marker))
            throw new InvalidDataException("Testing README has more than one runnable sample marker.");

        int opening = marker + 1;
        while (opening < lines.Length && string.IsNullOrWhiteSpace(lines[opening])) opening++;
        string fence = opening < lines.Length ? lines[opening].Trim() : "";
        int fenceLength = fence.TakeWhile(character => character == '`').Count();
        if (fenceLength < 3 || !fence[fenceLength..].Trim().Equals("csharp", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Testing README runnable sample marker must be followed by a fenced C# block.");

        int closing = Array.FindIndex(lines, opening + 1, line =>
        {
            string delimiter = line.Trim();
            return delimiter.Length >= fenceLength && delimiter.All(character => character == '`');
        });
        if (closing < 0) throw new InvalidDataException("Testing README runnable C# sample is missing its closing fence.");

        int start = opening + 1, body = start;
        for (int line = start; line < closing; line++)
        {
            if (IsBlankOrComment(lines[line])) continue;
            if (!UsingDirective().IsMatch(lines[line])) break;
            body = line + 1;
        }
        if (lines[body..closing].All(IsBlankOrComment))
            throw new InvalidDataException("Testing README runnable C# sample has no executable body.");

        return (string.Join('\n', lines[start..body]), string.Join('\n', lines[body..closing]));
    }

    private static bool IsBlankOrComment(string line) => string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith("//", StringComparison.Ordinal);

    // The README uses single-line namespace imports. A using declaration or statement stays in the body.
    [GeneratedRegex(@"^\s*(?:global\s+)?using\s+(?:static\s+)?(?:[\w@]+\s*=\s*)?(?:global::)?[\w@]+(?:\s*\.\s*[\w@]+)*\s*;\s*(?://.*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex UsingDirective();

    internal static void VerifyFixtures()
    {
        const string body = "using var timer = MakeTimer();\nawait CheckAsync(timer);";
        const string imports = "using Bbt.OpenTui.Testing;\nusing Timer = System.Threading.Timer; // optional alias";
        Expect("```csharp\nnot the selected sample\n```\n" + Marker + "\r\n\r\n  ```` CSharp \t\r\n" + imports + "\r\n" + body + "\r\n ```` ", imports, body);
        Expect(Marker + "\n```csharp\n" + body + "\n```", "", body);
        Expect(Marker + "\n```csharp\n" + imports + "\n\n" + body + "\n```", imports, "\n" + body);
        Reject("```csharp\n" + body + "\n```", "marker");
        Reject(Marker + "\n```text\n" + body + "\n```", "fenced C# block");
        Reject(Marker + "\n````csharp\n" + body + "\n```", "closing fence");
        Reject(Marker + "\n```csharp\n" + imports + "\n```", "executable body");
        Console.WriteLine("Testing README sample extraction fixtures passed");

        static void Expect(string guide, string imports, string body)
        {
            if (Extract(guide) != (imports, body)) throw new InvalidDataException("Testing README sample extraction changed the imports or body.");
        }

        static void Reject(string guide, string message)
        {
            try { Extract(guide); }
            catch (InvalidDataException error) when (error.Message.Contains(message, StringComparison.Ordinal)) { return; }
            throw new InvalidDataException($"Testing README sample extraction did not reject a missing {message}.");
        }
    }
}
