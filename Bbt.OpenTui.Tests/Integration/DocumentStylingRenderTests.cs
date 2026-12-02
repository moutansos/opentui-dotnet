using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class DocumentStylingRenderTests
{
    [TestMethod]
    public async Task BareAndExplicitLinksUseNativeCellsAndEscapeOscControls()
    {
        await using TestRenderer test = await TestRenderer.CreateAsync(new() { Width = 40, Height = 3 });
        var context = test.Renderer.Context;
        Color blue = Color.Rgb(90, 160, 245);
        using SyntaxStyle theme = SyntaxStyle.FromTheme([new(["markup"], new(blue, Attributes: TextAttributes.Underline))], context.ResourceContext);
        await test.DispatchAsync(() =>
        {
            StyledText input = new(new StyledChunk("See ("), new StyledChunk("https://ex.", new(Attributes: TextAttributes.Bold)),
                new StyledChunk("test/a_(b)). "), new StyledChunk("label", new(Color.White, Link: "https://explicit.test/%28\\\a\u009c")));
            context.Root.Add(new TextRenderable(context) { StyledContent = input.DetectLinks(theme), Layout = new() { Height = 1 } });
            context.Root.Add(new TextRenderable(context) { StyledContent = new StyledText("https://bare.test/\a?x").DetectLinks(), Layout = new() { Height = 1 } });
        });

        var frame = await test.RenderOnceAsync();
        Assert.AreEqual("See (https://ex.test/a_(b)). label", frame.GetText(0, 0, 34));
        Assert.AreEqual(blue, frame[5, 0].Foreground);
        Assert.AreEqual((uint)(TextAttributes.Bold | TextAttributes.Underline), (uint)frame[5, 0].Attributes & 255u);
        Assert.AreEqual((uint)TextAttributes.Underline, (uint)frame[16, 0].Attributes & 255u);
        await test.ReadAsync(() =>
        {
            Assert.IsNull(context.GetLinkAt(new(4, 0)));
            Assert.AreEqual("https://ex.test/a_(b)", context.GetLinkAt(new(5, 0)));
            Assert.AreEqual("https://ex.test/a_(b)", context.GetLinkAt(new(25, 0)));
            Assert.IsNull(context.GetLinkAt(new(26, 0)));
            Assert.AreEqual("https://explicit.test/%28%1B\\%07%C2%9C", context.GetLinkAt(new(29, 0)));
            Assert.AreEqual("https://bare.test/%07?x", context.GetLinkAt(new(0, 1)));
            return 0;
        });
    }

    [TestMethod]
    public async Task StyledVirtualRangesPaintAndParticipateInTheNormalEditorCommands()
    {
        await using TestRenderer test = await TestRenderer.CreateAsync(new() { Width = 20, Height = 5 });
        var context = test.Renderer.Context;
        Color marked = Color.Rgb(230, 160, 40), manual = Color.Rgb(80, 220, 60);
        using SyntaxStyle theme = SyntaxStyle.FromTheme([
            new(["tag"], new(marked, Attributes: TextAttributes.Bold)), new(["fixed"], new(manual)),
        ], context.ResourceContext);
        using SyntaxStyle other = SyntaxStyle.FromTheme([new(["other"], new(Color.White))], context.ResourceContext);
        var (editor, id) = await test.ReadAsync(() =>
        {
            TextareaRenderable widget = new(context) { Text = "a界b\nx", Layout = new() { Width = 20, Height = 3 } };
            widget.SyntaxStyle = theme;
            widget.AddLineHighlight(1, 0, 1, theme.Resolve("fixed")!, reference: ushort.MaxValue);
            uint id = widget.Extmarks.Create(new(1, 4, Virtual: true, Style: theme.Resolve("tag.label")!, Priority: 3));
            Assert.ThrowsExactly<ArgumentException>(() => widget.Extmarks.Create(new(0, 1, Style: other.Resolve("other")!)));
            context.Root.Add(widget);
            widget.Focus();
            return (widget, id);
        });

        var frame = await test.RenderOnceAsync();
        Assert.AreEqual(marked, frame[1, 0].Foreground);
        Assert.AreEqual(TextAttributes.Bold, frame[3, 0].Attributes);
        Assert.IsTrue(frame[2, 0].IsContinuation);
        Assert.AreEqual(manual, frame[0, 1].Foreground);
        await test.SendInputAsync("\u001b[C"u8.ToArray());
        await test.RenderOnceAsync();
        Assert.AreEqual(4u, await test.ReadAsync(() => editor.CursorOffset));

        await test.DispatchAsync(() => editor.MoveLeft(select: true));
        Assert.AreEqual("b", await test.ReadAsync(editor.GetSelectedText));
        await test.DispatchAsync(() =>
        {
            editor.ClearSelection();
            editor.Buffer.Cursor = (0, 4);
            editor.Backspace();
            Assert.IsNull(editor.Extmarks.Get(id));
        });
        frame = await test.RenderOnceAsync();
        Assert.AreEqual("a", frame.GetText(0, 0, 1));
        Assert.AreEqual(" ", frame[1, 0].Text);
        Assert.AreEqual(manual, frame[0, 1].Foreground);

        await test.DispatchAsync(() => editor.Undo());
        frame = await test.RenderOnceAsync();
        Assert.AreEqual(marked, frame[1, 0].Foreground);
        Assert.AreEqual(manual, frame[0, 1].Foreground);
        await test.DispatchAsync(() => editor.Redo());
        Assert.AreEqual("a\nx", await test.ReadAsync(() => editor.Text));
        await test.DispatchAsync(() => { editor.Undo(); editor.SyntaxStyle = other; });
        frame = await test.RenderOnceAsync();
        Assert.AreNotEqual(marked, frame[1, 0].Foreground);
        Assert.IsFalse(frame[1, 0].Attributes.HasFlag(TextAttributes.Bold));
        await test.DispatchAsync(() => { editor.SyntaxStyle = theme; editor.Extmarks.Delete(id); });
        frame = await test.RenderOnceAsync();
        Assert.AreEqual(manual, frame[0, 1].Foreground);
        Assert.AreNotEqual(marked, frame[1, 0].Foreground);
    }

    [TestMethod]
    public async Task SameWidthDeletionUndoAndRedoKeepTheSurvivingNativeHighlight()
    {
        await using TestRenderer test = await TestRenderer.CreateAsync(new() { Width = 8, Height = 3 });
        var context = test.Renderer.Context;
        Color suffix = Color.Rgb(80, 220, 60);
        using SyntaxStyle theme = SyntaxStyle.FromTheme([
            new(["line-break"], new(Color.Rgb(220, 50, 40), Attributes: TextAttributes.Bold)),
            new(["suffix"], new(suffix, Attributes: TextAttributes.Underline)),
        ], context.ResourceContext);
        var (editor, lineBreak) = await test.ReadAsync(() =>
        {
            TextareaRenderable widget = new(context) { Text = "☺\n\uFE0FZ", SyntaxStyle = theme, Layout = new() { Height = 2 } };
            uint lineBreak = widget.Extmarks.Create(new(1, 2, Style: theme.Resolve("line-break")));
            widget.Extmarks.Create(new(2, 3, Style: theme.Resolve("suffix")));
            context.Root.Add(widget);
            widget.Buffer.SetCursorByOffset(1);
            return (widget, lineBreak);
        });

        var frame = await test.RenderOnceAsync();
        Assert.AreEqual("Z", frame[0, 1].Text);
        Assert.AreEqual(suffix, frame[0, 1].Foreground);

        await test.DispatchAsync(() => editor.Delete());
        frame = await test.RenderOnceAsync();
        Assert.AreEqual("☺\uFE0FZ", frame.GetText(0, 0, 3));
        Assert.IsTrue(frame[1, 0].IsContinuation);
        Assert.AreEqual(TextAttributes.None, frame[0, 0].Attributes);
        Assert.AreEqual(suffix, frame[2, 0].Foreground);
        Assert.IsNull(await test.ReadAsync(() => editor.Extmarks.Get(lineBreak)));

        await test.DispatchAsync(() => editor.Undo());
        frame = await test.RenderOnceAsync();
        Assert.AreEqual("Z", frame[0, 1].Text);
        Assert.AreEqual(suffix, frame[0, 1].Foreground);
        Assert.IsNotNull(await test.ReadAsync(() => editor.Extmarks.Get(lineBreak)));

        await test.DispatchAsync(() => editor.Redo());
        frame = await test.RenderOnceAsync();
        Assert.AreEqual("☺\uFE0FZ", frame.GetText(0, 0, 3));
        Assert.AreEqual(TextAttributes.Underline, frame[2, 0].Attributes);
        Assert.AreEqual(suffix, frame[2, 0].Foreground);
        Assert.IsNull(await test.ReadAsync(() => editor.Extmarks.Get(lineBreak)));
    }
}
