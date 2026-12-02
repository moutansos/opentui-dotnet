using System.Collections.Immutable;
using System.Runtime.InteropServices;
using static Bbt.OpenTui.TreeSitter.Native;
using static Bbt.OpenTui.TreeSitter.TreeSitterFileTypes;

namespace Bbt.OpenTui.TreeSitter;

// Confined to a serial parser work queue. The only objects crossing to the
// dispatcher are immutable managed snapshots; all native pointers stay here.
internal sealed class HighlightWorker : IDisposable
{
    private readonly Dictionary<string, ParserEntry> parsers = new()
    {
        ["javascript"] = new("tree_sitter_javascript"),
        ["typescript"] = new("tree_sitter_typescript"),
        ["typescriptreact"] = new("tree_sitter_tsx"),
        ["markdown"] = new("tree_sitter_markdown"),
        ["markdown_inline"] = new("tree_sitter_markdown_inline"),
        ["zig"] = new("tree_sitter_zig")
    };
    private readonly Dictionary<string, string> aliases = new() { ["javascriptreact"] = "javascript" };
    private readonly Dictionary<string, string> extensions = new();
    private readonly Dictionary<string, string> fileNames = new();
    private readonly Dictionary<long, Document> documents = new();

    private sealed record ParserEntry(string? BundledExport, TreeSitterParser? Registration = null)
    {
        internal Grammar? Loaded;
    }

    private sealed record Document(long Version, string FileType, string? Source = null, nint Tree = 0);
    private readonly record struct Injection(int Start, int End, string Language);

    internal string? Resolve(string fileTypeOrPath)
    {
        string token = fileTypeOrPath.Trim().ToLowerInvariant();
        string name = BaseName(token);
        string ext = LastExtension(name);
        return ResolveExact(token) ?? fileNames.GetValueOrDefault(name) ?? extensions.GetValueOrDefault(ext)
            ?? FindMapped(FromPath(token)) ?? extensions.GetValueOrDefault(ExtensionToken(token)) ?? FindMapped(FromExtension(token));
    }

    private string? FindMapped(string? token) => token is null ? null : ResolveExact(token);

    private string? ResolveExact(string token) => parsers.ContainsKey(token) ? token : aliases.GetValueOrDefault(token);

    private Grammar GetGrammar(string fileType)
    {
        ParserEntry entry = parsers[fileType];
        return entry.Loaded ??= Grammar.Bundled(fileType, entry.BundledExport!);
    }

    internal bool Preload(string fileType)
    {
        string? canonical = Resolve(fileType);
        if (canonical is null) return false;
        _ = GetGrammar(canonical);
        return true;
    }

    internal void Register(TreeSitterParser input, CancellationToken token)
    {
        string fileType = RequireToken(input.FileType);
        ArgumentNullException.ThrowIfNull(input.Library);
        ArgumentNullException.ThrowIfNull(input.Highlights);
        ArgumentException.ThrowIfNullOrWhiteSpace(input.LanguageExport);
        TreeSitterParser registration = input with
        {
            FileType = fileType,
            Aliases = Normalize(input.Aliases, RequireToken).Remove(fileType),
            Extensions = Normalize(input.Extensions, ext => RequireToken(ExtensionToken(ext))),
            FileNames = Normalize(input.FileNames, RequireFileName),
            InjectionInfoStrings = input.InjectionInfoStrings.ToImmutableDictionary(pair => RequireToken(pair.Key), pair => RequireToken(pair.Value)),
            InjectionNodeTypes = input.InjectionNodeTypes.ToImmutableDictionary(pair => pair.Key, pair => RequireToken(pair.Value), StringComparer.Ordinal)
        };

        foreach (string name in registration.Aliases.Prepend(fileType))
            if (ResolveExact(name) is string existing && existing != fileType)
                throw new ArgumentException($"Tree-sitter name '{name}' is already registered to '{existing}'.");
        ValidateBindings(extensions, registration.Extensions, fileType);
        ValidateBindings(fileNames, registration.FileNames, fileType);
        Grammar grammar = Grammar.Local(registration, token);
        if (token.IsCancellationRequested)
        {
            grammar.Dispose();
            token.ThrowIfCancellationRequested();
        }

        if (parsers.TryGetValue(fileType, out ParserEntry? previous))
        {
            // Trees hold pointers into the grammar. Retain the document versions so
            // replacement cannot admit a stale result; the next update parses afresh.
            foreach ((long id, Document document) in documents)
            {
                if (document.FileType != fileType || document.Tree == 0) continue;
                ts_tree_delete(document.Tree);
                documents[id] = new(document.Version, fileType);
            }
            previous.Loaded?.Dispose();
        }

        UpdateBindings(aliases, registration.Aliases, fileType);
        UpdateBindings(extensions, registration.Extensions, fileType);
        UpdateBindings(fileNames, registration.FileNames, fileType);
        parsers[fileType] = new(null, registration) { Loaded = grammar };
    }

    private static ImmutableArray<string> Normalize(ImmutableArray<string> values, Func<string, string> normalize) =>
        values.IsDefaultOrEmpty ? [] : values.Select(normalize).Distinct(StringComparer.Ordinal).ToImmutableArray();

    private static string RequireToken(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        string normalized = value.Trim().ToLowerInvariant();
        if (normalized.Any(char.IsWhiteSpace) || normalized.Contains('/') || normalized.Contains('\\') || normalized.Contains('\0'))
            throw new ArgumentException($"Invalid Tree-sitter file type or extension '{value}'.");
        return normalized;
    }

    private static string RequireFileName(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (value.Contains('/') || value.Contains('\\') || value.Contains('\0'))
            throw new ArgumentException($"Expected a Tree-sitter basename, got '{value}'.");
        return value.Trim().ToLowerInvariant();
    }

    private static void ValidateBindings(Dictionary<string, string> bindings, ImmutableArray<string> names, string fileType)
    {
        foreach (string name in names)
            if (bindings.TryGetValue(name, out string? mapped) && mapped != fileType)
                throw new ArgumentException($"Tree-sitter name '{name}' is already registered to '{mapped}'.");
    }

    private static void UpdateBindings(Dictionary<string, string> bindings, ImmutableArray<string> names, string fileType)
    {
        foreach (string old in bindings.Where(pair => pair.Value == fileType).Select(pair => pair.Key).ToArray()) bindings.Remove(old);
        foreach (string name in names) bindings[name] = fileType;
    }

    internal bool CloseDocument(long id)
    {
        if (!documents.Remove(id, out Document? previous)) return false;
        if (previous.Tree != 0) ts_tree_delete(previous.Tree);
        return true;
    }

    internal TreeSitterHighlight Highlight(string text, string fileType, long? id, long? version, CancellationToken token)
    {
        Document? previous = id is long key ? documents.GetValueOrDefault(key) : null;
        if (previous is not null && version <= previous.Version)
            throw new ArgumentOutOfRangeException(nameof(version), version, "Tree-sitter document versions must increase.");

        string? canonical = Resolve(fileType);
        if (canonical is null)
        {
            token.ThrowIfCancellationRequested();
            if (id is long unknownKey) Commit(unknownKey, new(version!.Value, fileType), previous);
            return new(text, fileType, false, [], id, version);
        }

        Grammar grammar = GetGrammar(canonical);
        // Pinned Markdown grammar needs a newline to recognize a final closing fence.
        string source = canonical == "markdown" && parsers[canonical].BundledExport is not null && text.EndsWith("```", StringComparison.Ordinal)
            ? text + "\n" : text;
        nint oldTree = 0, tree = 0;
        try
        {
            if (previous?.FileType == canonical && previous.Tree != 0)
            {
                oldTree = ts_tree_copy(previous.Tree);
                if (!string.Equals(previous.Source, source, StringComparison.Ordinal))
                    ts_tree_edit(oldTree, Grammar.EditBetween(previous.Source!, source, token));
            }
            tree = grammar.Parse(source, oldTree, token);
            ImmutableArray<TreeSitterCapture> captures = CaptureHighlights(grammar, canonical, tree, source, text.Length, token);
            token.ThrowIfCancellationRequested();
            if (id is long documentKey)
            {
                Commit(documentKey, new(version!.Value, canonical, source, tree), previous);
                tree = 0; // Transfer to the retained document only after parsing and queries succeed.
            }
            return new(text, canonical, true, captures, id, version, oldTree != 0);
        }
        finally
        {
            if (tree != 0) ts_tree_delete(tree);
            if (oldTree != 0) ts_tree_delete(oldTree);
        }
    }

    private void Commit(long id, Document next, Document? previous)
    {
        documents[id] = next;
        if (previous?.Tree is nint old && old != 0) ts_tree_delete(old);
    }

    private ImmutableArray<TreeSitterCapture> CaptureHighlights(Grammar grammar, string fileType, nint tree, string source, int length, CancellationToken token)
    {
        List<TreeSitterCapture> result = [];
        List<Injection> injections = [];
        AddCaptures(grammar.Highlights, tree, source, 0, length, null, token, result);
        int parentCaptureCount = result.Count;
        if (grammar.Injections is Query injectionQuery)
        {
            HashSet<Injection> seen = [];
            injectionQuery.VisitMatches(tree, source, token, (match, pattern) =>
            {
                foreach (Injection injection in FindInjections(injectionQuery, match, pattern, fileType, source, length))
                    if (seen.Add(injection)) injections.Add(injection);
            });

            foreach (Injection injection in injections)
            {
                token.ThrowIfCancellationRequested();
                Grammar child = GetGrammar(ResolveExact(injection.Language)!);
                ReadOnlySpan<char> slice = source.AsSpan(injection.Start, injection.End - injection.Start);
                nint childTree = child.Parse(slice, 0, token);
                try { AddCaptures(child.Highlights, childTree, slice, injection.Start, length, injection.Language, token, result); }
                finally { ts_tree_delete(childTree); }
            }
        }

        MarkContainers(result, parentCaptureCount, injections, token);
        return result.OrderBy(capture => capture.Start).ToImmutableArray();
    }

    private static void AddCaptures(Query query, nint tree, ReadOnlySpan<char> source, int offset, int length, string? language,
        CancellationToken token, List<TreeSitterCapture> result) => query.VisitCaptures(tree, source, token, (capture, pattern) =>
    {
        int start = Math.Min(length, offset + Query.Start(capture.Node));
        int end = Math.Min(length, offset + Query.End(capture.Node));
        result.Add(new(start, end, query.CaptureName(capture), language, Conceal: pattern.Conceal, ConcealLines: pattern.ConcealLines));
    });

    private unsafe List<Injection> FindInjections(Query query, Match match, Query.Pattern pattern, string fileType, string source, int length)
    {
        List<Injection> result = [];
        if (pattern.UnsupportedInjection) return result;
        string? info = null;
        for (int i = 0; i < match.CaptureCount; i++)
        {
            Capture capture = match.Captures[i];
            if (query.CaptureName(capture) is "injection.language" or "_lang")
                info = Query.Text(source, capture.Node).ToString();
        }

        TreeSitterParser? registered = parsers[fileType].Registration;
        for (int i = 0; i < match.CaptureCount; i++)
        {
            Capture capture = match.Captures[i];
            if (query.CaptureName(capture) != "injection.content") continue;
            string nodeType = Marshal.PtrToStringUTF8(ts_node_type(capture.Node))!;
            string? target = registered?.InjectionNodeTypes.GetValueOrDefault(nodeType);
            if (target is null && info is not null)
            {
                string token = InfoToken(info);
                target = registered?.InjectionInfoStrings.GetValueOrDefault(token) ?? (token == "jsx" ? "javascriptreact" : null)
                    ?? (ResolveExact(token) is not null ? token : Resolve(token));
            }
            target ??= pattern.Language;
            if (target is null || ResolveExact(target) is null) continue;

            int start = Query.Start(capture.Node), end = Math.Min(length, Query.End(capture.Node));
            if (start < end) result.Add(new(start, end, target));
        }
        return result;
    }

    private static void MarkContainers(List<TreeSitterCapture> captures, int count, List<Injection> injections, CancellationToken token)
    {
        if (injections.Count == 0) return;
        injections.Sort((a, b) => a.Start.CompareTo(b.Start));
        int[] largestEnd = new int[injections.Count];
        int end = 0;
        for (int i = 0; i < injections.Count; i++) largestEnd[i] = end = Math.Max(end, injections[i].End);

        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            TreeSitterCapture capture = captures[i];
            int next = LowerBound(injections, capture.Start);
            string? language = null;
            bool contains = false;
            for (int j = next - 1; j >= 0 && largestEnd[j] >= capture.End; j--)
                if (injections[j].End >= capture.End) { language = injections[j].Language; break; }
            for (int j = next; language is null && j < injections.Count && injections[j].Start <= capture.End; j++)
            {
                Injection child = injections[j];
                if (child.Start == capture.Start && child.End >= capture.End) language = child.Language;
                else if (child.End <= capture.End) { contains = true; break; }
            }
            if (language is not null || contains) captures[i] = capture with { InjectionLanguage = language, ContainsInjection = contains };
        }
    }

    private static int LowerBound(List<Injection> injections, int start)
    {
        int low = 0, high = injections.Count;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (injections[middle].Start < start) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    public void Dispose()
    {
        foreach (Document document in documents.Values)
            if (document.Tree != 0) ts_tree_delete(document.Tree);
        documents.Clear();
        foreach (ParserEntry parser in parsers.Values) parser.Loaded?.Dispose();
        parsers.Clear();
    }
}
