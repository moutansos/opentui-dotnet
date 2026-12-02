using System.Runtime.InteropServices;
using System.Text;
using static Bbt.OpenTui.TreeSitter.Native;
using Regex = System.Text.RegularExpressions.Regex;
using RegexOptions = System.Text.RegularExpressions.RegexOptions;
using RegexParseException = System.Text.RegularExpressions.RegexParseException;

namespace Bbt.OpenTui.TreeSitter;

internal sealed unsafe class Query : IDisposable
{
    private const int CaptureStep = 1;
    private const int StringStep = 2;
    private static readonly Regex SupportedLuaPattern = new(@"\A\^?(?:(?:[\w/!:#.]|\[\^?(?:[\w*-]|%d)+\])[*+]?)*\$?\z",
        RegexOptions.CultureInvariant | RegexOptions.ECMAScript, TimeSpan.FromMilliseconds(250));
    private readonly nint handle;
    private readonly string[] names;
    private readonly Pattern[] patterns;

    internal Query(nint language, string label, byte[] source)
    {
        fixed (byte* bytes = source)
        {
            handle = ts_query_new(language, bytes, (uint)source.Length, out uint offset, out int error);
            if (handle == 0) throw new InvalidDataException($"Tree-sitter query '{label}' was rejected (error {error} at UTF-8 byte {offset}).");
        }

        try
        {
            names = new string[ts_query_capture_count(handle)];
            for (uint i = 0; i < names.Length; i++)
                names[i] = Encoding.UTF8.GetString(ts_query_capture_name_for_id(handle, i, out int size), size);
            patterns = new Pattern[ts_query_pattern_count(handle)];
            for (uint i = 0; i < patterns.Length; i++) patterns[i] = ReadPattern(i);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal string CaptureName(Capture capture) => names[capture.Index];

    internal void VisitCaptures(nint tree, ReadOnlySpan<char> source, CancellationToken token, Action<Capture, Pattern> visit) =>
        Visit(tree, source, token, true, (match, index, pattern) => visit(match.Captures[index], pattern));

    internal void VisitMatches(nint tree, ReadOnlySpan<char> source, CancellationToken token, Action<Match, Pattern> visit) =>
        Visit(tree, source, token, false, (match, _, pattern) => visit(match, pattern));

    private void Visit(nint tree, ReadOnlySpan<char> source, CancellationToken token, bool captures, Action<Match, uint, Pattern> visit)
    {
        token.ThrowIfCancellationRequested();
        nint cursor = ts_query_cursor_new();
        GCHandle cancellation = default;
        try
        {
            cancellation = GCHandle.Alloc(token);
            Options options = Cancellation(cancellation);
            ts_query_cursor_exec_with_options(cursor, handle, ts_tree_root_node(tree), &options);
            uint index = 0;
            Match match;
            while ((captures ? ts_query_cursor_next_capture(cursor, out match, out index) : ts_query_cursor_next_match(cursor, out match)) != 0)
            {
                token.ThrowIfCancellationRequested();
                Pattern pattern = patterns[match.PatternIndex];
                if (pattern.Accepts(match, source)) visit(match, index, pattern);
            }
            token.ThrowIfCancellationRequested();
            if (ts_query_cursor_did_exceed_match_limit(cursor) != 0)
                throw new InvalidDataException("Tree-sitter query exceeded the native match limit.");
        }
        finally
        {
            ts_query_cursor_delete(cursor);
            if (cancellation.IsAllocated) cancellation.Free();
        }
    }

    private Pattern ReadPattern(uint index)
    {
        Pattern result = new();
        PredicateStep* steps = ts_query_predicates_for_pattern(handle, index, out uint size);
        int start = 0;
        for (int end = 0; end < size; end++)
        {
            if (steps[end].Type != 0) continue;
            ReadDirective(result, new ReadOnlySpan<PredicateStep>(steps + start, end - start));
            start = end + 1;
        }
        return result;
    }

    private string Literal(PredicateStep step) => Encoding.UTF8.GetString(ts_query_string_value_for_id(handle, step.ValueId, out int size), size);

    private void ReadDirective(Pattern pattern, ReadOnlySpan<PredicateStep> steps)
    {
        if (steps.Length == 0) return;
        if (steps[0].Type != StringStep) throw new InvalidDataException("Tree-sitter predicates must begin with a literal operator.");
        string op = Literal(steps[0]);
        switch (op)
        {
            case "set!":
                if (steps.Length is < 2 or > 3 || steps[1].Type != StringStep || (steps.Length == 3 && steps[2].Type != StringStep))
                    throw BadPredicate(op);
                string value = steps.Length == 3 ? Literal(steps[2]) : "";
                switch (Literal(steps[1]))
                {
                    case "conceal": pattern.Conceal = value; break;
                    case "conceal_lines": pattern.ConcealLines = value; break;
                    case "injection.language": pattern.Language = value; break;
                    case "injection.combined": pattern.UnsupportedInjection = true; break;
                }
                break;
            case "offset!": pattern.UnsupportedInjection = true; break;
            case "eq?": case "not-eq?": case "any-eq?": case "any-not-eq?":
                RequireComparison(op, steps);
                pattern.Predicates.Add(new(steps[1].ValueId, op.StartsWith("any-", StringComparison.Ordinal), !op.Contains("not-", StringComparison.Ordinal),
                    steps[2].Type == CaptureStep ? steps[2].ValueId : null, steps[2].Type == StringStep ? [Literal(steps[2])] : [], null));
                break;
            case "any-of?": case "not-any-of?":
                if (steps.Length < 2 || steps[1].Type != CaptureStep) throw BadPredicate(op);
                string[] values = new string[steps.Length - 2];
                for (int i = 0; i < values.Length; i++)
                {
                    if (steps[i + 2].Type != StringStep) throw BadPredicate(op);
                    values[i] = Literal(steps[i + 2]);
                }
                pattern.Predicates.Add(new(steps[1].ValueId, false, op == "any-of?", null, values, null, Membership: true));
                break;
            case "match?": case "not-match?": case "any-match?": case "any-not-match?":
            case "lua-match?": case "not-lua-match?": case "any-lua-match?": case "not-any-lua-match?":
                RequireComparison(op, steps);
                if (steps[2].Type != StringStep) throw BadPredicate(op);
                string expression = Literal(steps[2]);
                bool isLua = op.Contains("lua-", StringComparison.Ordinal);
                if (isLua)
                {
                    // Upstream only translates the subset used by its bundled queries.
                    if (!SupportedLuaPattern.IsMatch(expression)) break;
                    expression = expression.Replace("%d", "0-9", StringComparison.Ordinal).Replace(".", @"[\s\S]", StringComparison.Ordinal);
                    if (expression.EndsWith('$')) expression = expression[..^1] + @"\z";
                }
                Regex regex;
                try { regex = new(expression, RegexOptions.ECMAScript | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250)); }
                catch (RegexParseException) when (isLua)
                {
                    // The upstream worker keeps an untranslatable Lua predicate (e.g. [z-a])
                    // as custom metadata, so it does not filter captures or fail the query.
                    break;
                }
                bool any = op.StartsWith("any-", StringComparison.Ordinal) || op == "not-any-lua-match?";
                pattern.Predicates.Add(new(steps[1].ValueId, any, !op.Contains("not-", StringComparison.Ordinal), null, [], regex));
                break;
            // Contextual predicates (#is-not? local) and editor-specific directives are metadata in the pinned worker.
        }
    }

    private static void RequireComparison(string op, ReadOnlySpan<PredicateStep> steps)
    {
        if (steps.Length != 3 || steps[1].Type != CaptureStep) throw BadPredicate(op);
    }

    private static InvalidDataException BadPredicate(string op) => new($"Invalid Tree-sitter query predicate #{op}.");

    internal static int Start(Node node) => checked((int)(ts_node_start_byte(node) / sizeof(char)));
    internal static int End(Node node) => checked((int)(ts_node_end_byte(node) / sizeof(char)));
    internal static ReadOnlySpan<char> Text(ReadOnlySpan<char> source, Node node) => source[Start(node)..End(node)];

    public void Dispose() => ts_query_delete(handle);

    internal sealed class Pattern
    {
        internal List<TextPredicate> Predicates { get; } = [];
        internal string? Conceal;
        internal string? ConcealLines;
        internal string? Language;
        internal bool UnsupportedInjection;

        internal bool Accepts(Match match, ReadOnlySpan<char> source)
        {
            foreach (TextPredicate predicate in Predicates)
                if (!predicate.Accepts(match, source)) return false;
            return true;
        }
    }

    internal sealed record TextPredicate(uint CaptureIndex, bool Any, bool Positive, uint? OtherCapture, string[] Literals, Regex? Regex, bool Membership = false)
    {
        internal bool Accepts(Match match, ReadOnlySpan<char> source)
        {
            bool found = false;
            for (int i = 0; i < match.CaptureCount; i++)
            {
                Capture capture = match.Captures[i];
                if (capture.Index != CaptureIndex) continue;
                found = true;
                bool passes = Compare(Text(source, capture.Node), match, source);
                if (Membership && !passes) return !Positive;
                if (!Membership && passes == Any) return Any;
            }
            if (Membership || (!found && Regex is not null)) return found == Positive;
            return !Any;
        }

        private bool Compare(ReadOnlySpan<char> text, Match match, ReadOnlySpan<char> source)
        {
            if (Regex is not null) return Regex.IsMatch(text) == Positive;
            if (OtherCapture is uint other)
            {
                for (int i = 0; i < match.CaptureCount; i++)
                    if (match.Captures[i].Index == other && text.SequenceEqual(Text(source, match.Captures[i].Node)) == Positive)
                        return true;
                return false;
            }
            foreach (string value in Literals)
                if (text.SequenceEqual(value)) return Membership || Positive;
            return !Membership && !Positive;
        }
    }
}
