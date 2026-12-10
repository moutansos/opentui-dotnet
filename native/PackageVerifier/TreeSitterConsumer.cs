using System.Xml.Linq;

internal static class TreeSitterConsumer
{
    internal static void Prepare(string directory, string version, string nugetConfig)
    {
        File.WriteAllText(Path.Combine(directory, "Directory.Build.props"), "<Project />");
        File.WriteAllText(Path.Combine(directory, "Directory.Packages.props"), "<Project />");
        XDocument config = XDocument.Parse(nugetConfig);
        config.Descendants("packageSource").Single(element => (string?)element.Attribute("key") == "local")
            .Add(new XElement("package", new XAttribute("pattern", "Bbt.OpenTui.TreeSitter")));
        config.Save(Path.Combine(directory, "NuGet.Config"));
        File.WriteAllText(Path.Combine(directory, "Consumer.csproj"), $$"""
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><TreatWarningsAsErrors>true</TreatWarningsAsErrors></PropertyGroup>
          <ItemGroup><PackageReference Include="Bbt.OpenTui.TreeSitter" Version="[{{version}}]" /></ItemGroup>
        </Project>
        """);
        File.WriteAllText(Path.Combine(directory, "Program.cs"), """
        using System.Security.Cryptography;
        using Bbt.OpenTui;
        using Bbt.OpenTui.Renderables;
        using Bbt.OpenTui.Text;
        using Bbt.OpenTui.TreeSitter;

        using ResourceContext owner = new();
        await using TreeSitterClient client = new(owner);
        if (args.Contains("--expect-load-failure"))
        {
            try { await client.PreloadParserAsync("typescript"); return 9; }
            catch (Exception ex) when (ex is DllNotFoundException or InvalidDataException)
            { Console.WriteLine("EXPECTED: " + ex.Message); return 0; }
        }

        foreach (string fileType in new[] { "javascript", "typescript", "typescriptreact", "markdown", "markdown_inline", "zig" })
            if (!await client.PreloadParserAsync(fileType)) throw new Exception(fileType);

        const string source = "# Title\n\n```typescript\nconst x = 42;\n```";
        int callbacks = 0;
        TreeSitterHighlight first = await client.UpdateDocumentAsync(1, 1, source, "doc.MD", result =>
        {
            if (!owner.CheckAccess() || result.FileType != "markdown") throw new Exception("owner publication");
            callbacks++;
        });
        if (callbacks != 1 || !first.Captures.Any(c => c is { Start: 23, End: 28, Group: "keyword", InjectionLanguage: "typescript" }))
            throw new Exception("Markdown injection");
        TreeSitterHighlight next = await client.UpdateDocumentAsync(1, 2, source.Replace("42", "999", StringComparison.Ordinal), ".md");
        if (!next.UsedPreviousTree || !next.Captures.Any(c => c.Group == "number" && next.Text[c.Start..c.End] == "999"))
            throw new Exception("incremental reparse");
        TreeSitterHighlight test = await client.HighlightAsync("interface Test { value: string }", "typescript");
        if (!test.Captures.Any(c => c is { Start: 24, End: 30, Group: "type.builtin" }))
            throw new Exception("TypeScript captures");
        if (!await client.CloseDocumentAsync(1)) throw new Exception("document release");

        using (RenderContext scene = new(owner, 24, 4))
        {
            Color accent = Color.Rgb(35, 180, 235);
            using SyntaxStyle style = SyntaxStyle.FromTheme([new(["keyword"], new(accent, Attributes: TextAttributes.Bold))], owner);
            const string url = "https://opentui.com/code";
            int hooks = 0;
            using CodeRenderable code = new(scene)
            {
                Content = "const value = \"👩‍💻\";", Filetype = "ts", SyntaxStyle = style, DrawUnstyledText = false, Streaming = true,
                OnHighlight = (captures, _, _) =>
                {
                    if (!owner.CheckAccess() || !captures.Any(c => c.Group == "keyword")) throw new Exception("Code capture hook");
                    hooks++;
                    return ValueTask.FromResult<System.Collections.Immutable.ImmutableArray<CodeHighlight>?>(null);
                },
                OnChunks = (text, context, _) =>
                {
                    if (!owner.CheckAccess() || context.SourceRanges.Length != text.Chunks.Count) throw new Exception("Code chunk hook");
                    hooks++;
                    return ValueTask.FromResult<StyledText?>(new StyledText(text.Chunks.Select(c => c.Text == "const" ? StyledText.Link(url, c) : c)));
                },
                Highlighter = client,
            };
            scene.Root.Add(code);
            await code.HighlightingDone;
            var frame = await scene.Render().Presentation ?? throw new Exception("Code presentation");
            if (frame.GetText(0, 0, 5) != "const" || frame[0, 0].Foreground != accent || scene.GetLinkAt(new(0, 0)) != url)
                throw new Exception("Code styled native cells/link");
            code.Content += "\nconst second = 2;";
            await code.HighlightingDone;
            frame = await scene.Render().Presentation ?? throw new Exception("Code append presentation");
            if (hooks != 4 || code.LineCount != 2 || frame.GetText(0, 1, 17) != "const second = 2;" || frame[0, 1].Foreground != accent)
                throw new Exception("Code streaming snapshot");
        }

        if (args.Contains("--check-user-parser"))
        {
            string library = Path.Combine(AppContext.BaseDirectory,
                OperatingSystem.IsWindows() ? "bbt-opentui-tree-sitter.dll" : "libbbt-opentui-tree-sitter.so");
            string query = Path.Combine(AppContext.BaseDirectory, "consumer-highlights.scm");
            await File.WriteAllTextAsync(query, "(identifier) @consumer.registered");
            await client.RegisterParserAsync(new("consumer", Asset(library), "tree_sitter_javascript", Asset(query)) { Extensions = ["probe"] });
            TreeSitterHighlight local = await client.HighlightAsync("const answer = 42;", "file.probe");
            if (!local.Captures.Any(c => c.Group == "consumer.registered" && local.Text[c.Start..c.End] == "answer"))
                throw new Exception("local parser registration");
        }
        Console.WriteLine("OK");
        return 0;

        static TreeSitterAsset Asset(string path) => new(path, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), "package consumer test fixture");
        """);
    }
}
