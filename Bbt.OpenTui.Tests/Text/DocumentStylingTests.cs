using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Tests.Text;

[TestClass]
public sealed class DocumentStylingTests
{
    [TestMethod]
    public void ThemeUsesExactThenRootScopeAndMergesOverridesInOrder()
    {
        using ResourceContext owner = new();
        Color root = Color.Rgb(1, 2, 3), label = Color.Rgb(4, 5, 6), background = Color.Rgb(7, 8, 9);
        using SyntaxStyle theme = SyntaxStyle.FromTheme([
            new(["markup", "heading"], new(root, background, TextAttributes.Bold | TextAttributes.Dim)),
            new(["markup.link"], new(Color.White)),
            new(["markup.link.label"], new(Color.White, background, TextAttributes.Italic)),
            new(["markup.link.label"], new(label, Attributes: TextAttributes.Underline, ClearAttributes: TextAttributes.Bold)),
        ], owner);

        Assert.AreEqual(4u, theme.Count);
        Assert.AreEqual(theme.ResolveExact("markup")!.Id, theme.Resolve("markup.link.title")!.Id);
        Assert.AreEqual(theme.ResolveExact("markup.link.label")!.Id, theme.Resolve("markup.link.label")!.Id);
        Assert.IsNull(theme.ResolveExact("markup.link.title"));
        Assert.IsNull(theme.Resolve("Markup.link.label"));
        Assert.AreEqual(new SyntaxStyleDefinition(label, Attributes: TextAttributes.Underline, ClearAttributes: TextAttributes.Bold),
            theme.GetStyle("markup.link.label"));
        Assert.AreEqual(theme.GetStyle("heading"), theme.GetStyle("markup.link.title"));
        Assert.AreEqual(new TextStyle(label, background, TextAttributes.Dim | TextAttributes.Underline),
            theme.MergeStyles("markup.link.title", "unknown", "markup.link.label"));
        Assert.AreEqual(new TextStyle(root, background, TextAttributes.Bold | TextAttributes.Dim | TextAttributes.Underline),
            theme.MergeStyles("markup.link.label", "heading"));

        using SyntaxStyle styles = SyntaxStyle.FromStyles(new Dictionary<string, SyntaxStyleDefinition> { ["scope"] = new(label) }, owner);
        styles.Register("scope", new(root, Attributes: TextAttributes.Italic));
        Assert.AreEqual(new TextStyle(root, Attributes: TextAttributes.Italic), styles.MergeStyles("scope.detail"));
        Assert.AreEqual(default, styles.MergeStyles());
    }

    [TestMethod]
    public void BareUrlsMatchPinnedPunctuationAndPreserveChunkStylingAndExplicitLinks()
    {
        using ResourceContext owner = new();
        Color color = Color.Rgb(100, 150, 255), background = Color.Rgb(8, 9, 10);
        using SyntaxStyle theme = SyntaxStyle.FromStyles(new Dictionary<string, SyntaxStyleDefinition>
        {
            ["markup.link.label"] = new(color, Attributes: TextAttributes.Underline),
        }, owner);
        const string prose = "ftp://ignored.test mailto:user@test See ";
        StyledChunk explicitLink = new("https://auto.test", new(Color.White, Link: "custom://explicit.test"));
        StyledText input = new(new StyledChunk(prose + "HtTpS://one.", new(Background: background, Attributes: TextAttributes.Bold)),
            new StyledChunk("test/path, then (http://two.test/a_(b)).\uFEFF"), explicitLink,
            new StyledChunk(" https://example.test/it's-valid or 'https://example.test/%28quoted%29'."));
        StyledText result = input.DetectLinks(theme);

        Assert.AreEqual(input.ToString(), result.ToString());
        Assert.IsNull(input.Chunks[0].Style.Link);
        CollectionAssert.AreEqual(new (string, string?)[]
        {
            (prose, null), ("HtTpS://one.", "HtTpS://one.test/path"), ("test/path", "HtTpS://one.test/path"),
            (", then (", null), ("http://two.test/a_(b)", "http://two.test/a_(b)"), (").\uFEFF", null),
            ("https://auto.test", "custom://explicit.test"), (" ", null), ("https://example.test/it's-valid", "https://example.test/it's-valid"),
            (" or '", null), ("https://example.test/%28quoted%29", "https://example.test/%28quoted%29"), ("'.", null),
        }, result.Chunks.Select(chunk => (chunk.Text, chunk.Style.Link)).ToArray());
        Assert.AreEqual(new TextStyle(color, background, TextAttributes.Bold | TextAttributes.Underline, "HtTpS://one.test/path"), result.Chunks[1].Style);
        Assert.AreEqual(new TextStyle(color, Attributes: TextAttributes.Underline, Link: "HtTpS://one.test/path"), result.Chunks[2].Style);
        Assert.AreSame(explicitLink, result.Chunks[6]);
        Assert.AreSame(result, result.DetectLinks(theme));
        StyledText plain = new(new StyledChunk("No URL today."));
        Assert.AreSame(plain, plain.DetectLinks());
    }
}
