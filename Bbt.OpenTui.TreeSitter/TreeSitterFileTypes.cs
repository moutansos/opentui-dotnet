namespace Bbt.OpenTui.TreeSitter;

/// <summary>File type lookups from OpenTUI 0.8.4. A mapping does not install a grammar.</summary>
public static class TreeSitterFileTypes
{
    // packages/core/src/lib/tree-sitter/resolve-ft.ts at d4a2af24 (OpenTUI MIT).
    private static readonly Dictionary<string, string> Extensions = new(StringComparer.Ordinal)
    {
        ["astro"] = "astro",
        ["bash"] = "bash",
        ["c"] = "c",
        ["cc"] = "cpp",
        ["cjs"] = "javascript",
        ["clj"] = "clojure",
        ["cljs"] = "clojure",
        ["cljc"] = "clojure",
        ["cpp"] = "cpp",
        ["cxx"] = "cpp",
        ["cs"] = "csharp",
        ["cts"] = "typescript",
        ["ctsx"] = "typescriptreact",
        ["dart"] = "dart",
        ["diff"] = "diff",
        ["edn"] = "clojure",
        ["go"] = "go",
        ["gemspec"] = "ruby",
        ["groovy"] = "groovy",
        ["h"] = "c",
        ["handlebars"] = "handlebars",
        ["hbs"] = "handlebars",
        ["hpp"] = "cpp",
        ["hxx"] = "cpp",
        ["h++"] = "cpp",
        ["hh"] = "cpp",
        ["hrl"] = "erlang",
        ["hs"] = "haskell",
        ["htm"] = "html",
        ["html"] = "html",
        ["ini"] = "ini",
        ["js"] = "javascript",
        ["jsx"] = "javascriptreact",
        ["jl"] = "julia",
        ["json"] = "json",
        ["ksh"] = "bash",
        ["kt"] = "kotlin",
        ["kts"] = "kotlin",
        ["latex"] = "latex",
        ["less"] = "less",
        ["lua"] = "lua",
        ["markdown"] = "markdown",
        ["md"] = "markdown",
        ["mdown"] = "markdown",
        ["mkd"] = "markdown",
        ["mjs"] = "javascript",
        ["ml"] = "ocaml",
        ["mli"] = "ocaml",
        ["mts"] = "typescript",
        ["mtsx"] = "typescriptreact",
        ["patch"] = "diff",
        ["php"] = "php",
        ["pl"] = "perl",
        ["pm"] = "perl",
        ["ps1"] = "powershell",
        ["psm1"] = "powershell",
        ["py"] = "python",
        ["pyi"] = "python",
        ["r"] = "r",
        ["rb"] = "ruby",
        ["rake"] = "ruby",
        ["rs"] = "rust",
        ["ru"] = "ruby",
        ["sass"] = "sass",
        ["sc"] = "scala",
        ["scala"] = "scala",
        ["scss"] = "scss",
        ["sh"] = "bash",
        ["sql"] = "sql",
        ["svelte"] = "svelte",
        ["swift"] = "swift",
        ["ts"] = "typescript",
        ["tsx"] = "typescriptreact",
        ["tex"] = "latex",
        ["toml"] = "toml",
        ["vue"] = "vue",
        ["vim"] = "vim",
        ["xml"] = "xml",
        ["xsl"] = "xsl",
        ["yaml"] = "yaml",
        ["yml"] = "yaml",
        ["zig"] = "zig",
        ["zon"] = "zig",
        ["zsh"] = "bash",
        ["c++"] = "cpp",
        ["erl"] = "erlang",
        ["exs"] = "elixir",
        ["ex"] = "elixir",
        ["elm"] = "elm",
        ["fsharp"] = "fsharp",
        ["fs"] = "fsharp",
        ["fsx"] = "fsharp",
        ["fsscript"] = "fsharp",
        ["fsi"] = "fsharp",
        ["java"] = "java",
        ["css"] = "css",
    };

    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
    {
        [".bash_aliases"] = "bash",
        [".bash_logout"] = "bash",
        [".bash_profile"] = "bash",
        [".bashrc"] = "bash",
        [".kshrc"] = "bash",
        [".profile"] = "bash",
        [".vimrc"] = "vim",
        [".zlogin"] = "bash",
        [".zlogout"] = "bash",
        [".zprofile"] = "bash",
        [".zshenv"] = "bash",
        [".zshrc"] = "bash",
        ["appfile"] = "ruby",
        ["berksfile"] = "ruby",
        ["brewfile"] = "ruby",
        ["cheffile"] = "ruby",
        ["containerfile"] = "dockerfile",
        ["dockerfile"] = "dockerfile",
        ["fastfile"] = "ruby",
        ["gemfile"] = "ruby",
        ["gnumakefile"] = "make",
        ["gvimrc"] = "vim",
        ["guardfile"] = "ruby",
        ["makefile"] = "make",
        ["podfile"] = "ruby",
        ["rakefile"] = "ruby",
        ["thorfile"] = "ruby",
        ["vagrantfile"] = "ruby",
    };
    public static string? FromExtension(string extension) => Extensions.GetValueOrDefault(ExtensionToken(extension));

    public static string? FromPath(string path)
    {
        string name = BaseName(path);
        return Names.GetValueOrDefault(name) ?? FromExtension(LastExtension(name));
    }

    public static string? FromInfoString(string infoString)
    {
        string token = InfoToken(infoString);
        string extension = ExtensionToken(token);
        if (extension.Length == 0) return null;
        return Names.GetValueOrDefault(token) ?? Names.GetValueOrDefault(extension) ?? FromPath(extension)
            ?? FromExtension(extension) ?? extension;
    }

    internal static string BaseName(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        string normalized = path.Trim().Replace('\\', '/').TrimEnd('/');
        return normalized[(normalized.LastIndexOf('/') + 1)..].ToLowerInvariant();
    }

    internal static string LastExtension(string name)
    {
        int dot = name.LastIndexOf('.');
        return dot < 0 ? "" : name[(dot + 1)..];
    }

    internal static string ExtensionToken(string extension)
    {
        ArgumentNullException.ThrowIfNull(extension);
        string token = extension.Trim().ToLowerInvariant();
        return token.StartsWith('.') ? token[1..] : token;
    }

    internal static string InfoToken(string infoString)
    {
        ArgumentNullException.ThrowIfNull(infoString);
        ReadOnlySpan<char> trimmed = infoString.AsSpan().Trim();
        int end = 0;
        while (end < trimmed.Length && !char.IsWhiteSpace(trimmed[end])) end++;
        return trimmed[..end].ToString().ToLowerInvariant();
    }
}
