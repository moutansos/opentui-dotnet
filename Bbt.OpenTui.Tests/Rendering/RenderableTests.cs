using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using Bbt.OpenTui.Tests.Harness;

namespace Bbt.OpenTui.Tests.Rendering;

[TestClass]
public sealed class RenderableTests
{
    private static BoxRenderable Box(RenderContext context, int width, int height, Color color) => new(context)
    {
        Layout = new() { Width = width, Height = height },
        BackgroundColor = color
    };

    private static CellFrame Paint(RenderContext context, int width = 20, int height = 10) => SceneHarness.Present(context, width, height);

    [TestMethod]
    public void TreeMutationsPreserveIdentityOrderAndOwnership()
    {
        using RenderContext context = new();

        Renderable a = new(context, "same");
        Renderable b = new(context, "same");
        Renderable grandchild = new(context, "nested");

        context.Root.Add(a);
        context.Root.Add(b);
        a.Add(grandchild);

        Assert.AreSame(a, context.Root.GetRenderable("same"));
        Assert.IsNull(context.Root.GetRenderable("nested"));
        Assert.AreSame(grandchild, context.Root.FindDescendantById("nested"));
        Assert.IsNull(a.FindDescendantById("same"));

        context.Root.InsertBefore(b, a);

        Assert.AreSame(b, context.Root.GetRenderable("same"));
        Assert.AreEqual(1, context.Root.Add(b));

        b.Add(grandchild);

        Assert.AreEqual(0, a.Children.Count);
        Assert.AreSame(b, grandchild.Parent);
        Assert.IsTrue(b.Remove(grandchild));
        Assert.IsFalse(b.Remove(grandchild));
        Assert.IsNull(grandchild.Parent);
        Assert.IsFalse(grandchild.IsDisposed);

        a.Add(grandchild);
        a.Dispose();

        Assert.IsTrue(grandchild.IsDisposed);
        Assert.AreEqual(1, context.Root.Children.Count);
        Assert.ThrowsExactly<ObjectDisposedException>(() => grandchild.ZIndex = 1);

        b.Dispose();
        b.Dispose();
    }

    [TestMethod]
    public void InvalidInsertionsAreAtomicAndMeasuredTextIsALeaf()
    {
        using RenderContext context = new();
        using RenderContext other = new();

        Renderable a = new(context);
        Renderable b = new(context);

        context.Root.Add(a);
        a.Add(b);

        Assert.ThrowsExactly<InvalidOperationException>(() => b.Add(a));
        Assert.ThrowsExactly<InvalidOperationException>(() => b.Add(context.Root));
        Assert.ThrowsExactly<InvalidOperationException>(() => other.Root.Add(b));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => context.Root.Add(b, 5));
        Assert.ThrowsExactly<ArgumentException>(() => context.Root.InsertBefore(b, b));
        Assert.AreSame(a, b.Parent);
        Assert.AreSame(context.Root, a.Parent);

        TextRenderable text = new(context);

        Assert.ThrowsExactly<InvalidOperationException>(() => text.Add(b));
        Assert.AreSame(a, b.Parent);
    }

    [TestMethod]
    public void ContextDisposesDetachedNodesAndNativeTextResources()
    {
        RenderContext context = new();
        TextRenderable text = new(context) { Content = "界👩‍💻" };
        BoxRenderable box = new(context);

        box.Add(text);
        context.Dispose();
        context.Dispose();

        Assert.IsTrue(box.IsDisposed);
        Assert.IsTrue(text.IsDisposed);
        Assert.ThrowsExactly<ObjectDisposedException>(() => text.Content = "new");
        Assert.ThrowsExactly<ObjectDisposedException>(() => new Renderable(context));
    }

    [TestMethod]
    public void PercentFlexAbsolutePositionAndRendererResizeUseYoga()
    {
        using RenderContext context = new(20, 8);
        using Renderer renderer = new(context.Session);

        context.Root.Layout = new() { FlexDirection = FlexDirection.Row };

        BoxRenderable left = new(context)
        {
            Layout = new() { Width = LayoutValue.Percent(25), Height = LayoutValue.Percent(100) }
        };
        BoxRenderable rest = new(context) { Layout = new() { FlexGrow = 1 } };
        BoxRenderable overlay = new(context)
        {
            Layout = new()
            {
                Width = 3,
                Height = 2,
                Position = PositionType.Absolute,
                Inset = new() { Right = 1, Bottom = 1 }
            }
        };

        context.Root.Add(left);
        context.Root.Add(rest);
        context.Root.Add(overlay);
        context.Render(renderer, Color.Black);

        Assert.AreEqual(new CellRect(0, 0, 5, 8), left.Bounds);
        Assert.AreEqual(new CellRect(5, 0, 15, 8), rest.Bounds);
        Assert.AreEqual(new CellRect(16, 5, 3, 2), overlay.Bounds);

        renderer.Resize(40, 12);
        context.Render(renderer, Color.Black);

        Assert.AreEqual(new CellRect(0, 0, 10, 12), left.Bounds);
        Assert.AreEqual(new CellRect(10, 0, 30, 12), rest.Bounds);
        Assert.AreEqual(new CellRect(36, 9, 3, 2), overlay.Bounds);
    }

    [TestMethod]
    public void FlexWrappingGapsPaddingMarginsAndLimits()
    {
        using RenderContext context = new();

        context.Root.Layout = new()
        {
            FlexDirection = FlexDirection.Row,
            FlexWrap = FlexWrap.Wrap,
            Padding = new(1),
            Gap = 1
        };

        BoxRenderable a = Box(context, 6, 2, Color.White);
        BoxRenderable b = Box(context, 6, 2, Color.White);
        BoxRenderable c = Box(context, 6, 2, Color.White);

        a.Layout = a.Layout with { MinWidth = 7, MaxWidth = 8, Margin = new() { Left = 1 } };

        context.Root.Add(a);
        context.Root.Add(b);
        context.Root.Add(c);
        Paint(context, 18, 10);

        Assert.AreEqual(new CellRect(2, 1, 7, 2), a.Bounds);
        Assert.AreEqual(new CellRect(10, 1, 6, 2), b.Bounds);
        Assert.AreEqual(new CellRect(1, 4, 6, 2), c.Bounds);

        context.Root.Layout = context.Root.Layout with { Padding = new(), Gap = LayoutValue.Undefined };
        Paint(context, 18, 10);

        Assert.AreEqual(1, a.Bounds.X);
        Assert.AreEqual(0, a.Bounds.Y);
    }

    [TestMethod]
    public void FlexBasisGrowthShrinkAndAlignment()
    {
        using RenderContext context = new();

        context.Root.Layout = new()
        {
            FlexDirection = FlexDirection.Row,
            AlignItems = Align.Center,
            JustifyContent = JustifyContent.Center
        };

        Renderable a = new(context) { Layout = new() { FlexBasis = 4, FlexGrow = 1, Height = 2 } };
        Renderable b = new(context) { Layout = new() { FlexBasis = 4, FlexGrow = 1, Height = 4 } };

        context.Root.Add(a);
        context.Root.Add(b);
        Paint(context, 20, 10);

        Assert.AreEqual(new CellRect(0, 4, 10, 2), a.Bounds);
        Assert.AreEqual(new CellRect(10, 3, 10, 4), b.Bounds);

        a.Layout = a.Layout with { FlexGrow = 0, FlexBasis = 12, FlexShrink = 1 };
        b.Layout = b.Layout with { FlexGrow = 0, FlexBasis = 12, FlexShrink = 1 };
        Paint(context, 20, 10);

        Assert.AreEqual(10, a.Bounds.Width);
        Assert.AreEqual(10, b.Bounds.Width);
    }

    [TestMethod]
    public void ZIndexChangesPaintButNeverLayoutOrder()
    {
        using RenderContext context = new();

        context.Root.Layout = new() { FlexDirection = FlexDirection.Row };

        Color red = Color.Rgb(255, 0, 0);
        Color blue = Color.Rgb(0, 0, 255);
        BoxRenderable a = Box(context, 4, 3, red);
        BoxRenderable b = Box(context, 4, 3, blue);

        b.Layout = b.Layout with { Inset = new() { Left = -2 } };

        context.Root.Add(a);
        context.Root.Add(b);

        Assert.AreEqual(blue, Paint(context)[2, 0].Background);

        CellRect boundsA = a.Bounds;
        CellRect boundsB = b.Bounds;

        a.ZIndex = 2;

        Assert.IsTrue(context.IsDirty);
        Assert.AreEqual(red, Paint(context)[2, 0].Background);
        Assert.AreEqual(boundsA, a.Bounds);
        Assert.AreEqual(boundsB, b.Bounds);
        Assert.AreSame(a, context.Root.Children[0]);
    }

    [TestMethod]
    public void VisibilityRemovesSubtreeFromLayoutAndMutationsInvalidate()
    {
        using RenderContext context = new();

        BoxRenderable a = Box(context, 4, 3, Color.White);
        BoxRenderable b = Box(context, 4, 2, Color.White);

        context.Root.Add(a);
        context.Root.Add(b);
        Paint(context);

        Assert.IsFalse(context.IsDirty);
        Assert.AreEqual(3, b.Bounds.Y);

        a.Visible = false;

        Assert.IsTrue(context.IsDirty);

        Paint(context);

        Assert.AreEqual(default, a.Bounds);
        Assert.AreEqual(0, b.Bounds.Y);

        a.Visible = true;
        a.Layout = a.Layout with { Height = 4 };
        Paint(context);

        Assert.AreEqual(4, b.Bounds.Y);

        b.BackgroundColor = Color.Black;

        Assert.IsTrue(context.IsDirty);
    }

    [TestMethod]
    public void NestedClippingOpacityAndSignedCoordinatesRestoreDrawingState()
    {
        using RenderContext context = new();

        Renderable outer = new(context)
        {
            Layout = new() { Width = 4, Height = 3, Overflow = Overflow.Hidden },
            Opacity = .5f
        };
        BoxRenderable inner = Box(context, 6, 2, Color.White);

        inner.Opacity = .5f;
        inner.Layout = inner.Layout with { Inset = new() { Left = -1 } };

        context.Root.Add(outer);
        outer.Add(inner);

        using OptimizedBuffer buffer = SceneHarness.CopyDraft(context, 10, 5, Color.Black);
        buffer.FillRect(8, 4, 1, 1, Color.White);

        CellFrame frame = buffer.Capture();

        Assert.IsTrue(frame[0, 0].Background.Red is >= 63 and <= 64);
        Assert.AreEqual(Color.Black, frame[4, 0].Background);
        Assert.AreEqual(Color.White, frame[8, 4].Background);
        Assert.AreEqual(-1, inner.Bounds.X);
    }

    [TestMethod]
    public void HookExceptionsRestoreClipAndOpacityAndLeaveDirty()
    {
        using RenderContext context = new(10, 5);

        BoxRenderable box = Box(context, 2, 2, Color.White);

        box.Opacity = .25f;
        box.Layout = box.Layout with { Overflow = Overflow.Hidden };

        context.Root.Add(box);

        Action<Renderable, RecordingSurface> fail = (_, recording) =>
        {
            recording.PushClip(0, 0, 0, 0);
            recording.PushOpacity(0);
            throw new InvalidOperationException("hook failed");
        };

        box.AfterRender += fail;
        Assert.ThrowsExactly<InvalidOperationException>(() => context.Render());
        Assert.IsTrue(context.IsDirty);
        Assert.AreEqual(0UL, context.Session.RendererState.PresentedFrames);

        box.AfterRender -= fail;
        box.BeforeRender += (_, _) =>
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => box.Border = BorderSides.All);
            Assert.ThrowsExactly<InvalidOperationException>(() => box.CustomBorderChars = default(BorderCharacters));
            Assert.ThrowsExactly<InvalidOperationException>(() => box.FocusedBorderColor = Color.Black);
        };
        Renderable edge = new(context) { Layout = new() { Position = PositionType.Absolute, Width = 10, Height = 5 } };
        edge.AfterRender += (_, recording) => recording.FillRect(9, 4, 1, 1, Color.White);
        context.Root.Add(edge);
        var frame = context.Render().Presentation.GetAwaiter().GetResult()!;

        Assert.AreEqual(Color.White, frame[9, 4].Background);
        Assert.AreEqual(BorderSides.None, box.Border);
        Assert.IsNull(box.CustomBorderChars);
        Assert.AreEqual(Color.Rgb(0, 170, 255), box.FocusedBorderColor);
    }

    [TestMethod]
    public void PlainTextMeasuresWrapsUpdatesAndPreservesNativeGraphemes()
    {
        using RenderContext context = new();

        TextRenderable text = new(context)
        {
            Content = "e\u0301界👩‍💻!",
            Layout = new() { AlignSelf = Align.FlexStart }
        };

        context.Root.Add(text);

        CellFrame frame = Paint(context);

        Assert.AreEqual(6, text.Bounds.Width);
        Assert.AreEqual(1, text.Bounds.Height);
        Assert.AreEqual("e\u0301", frame[0, 0].Text);
        Assert.AreEqual("界", frame[1, 0].Text);
        Assert.IsTrue(frame[2, 0].IsContinuation);
        Assert.AreEqual("👩‍💻", frame[3, 0].Text);
        Assert.IsTrue(frame[4, 0].IsContinuation);
        Assert.AreEqual("!", frame[5, 0].Text);

        text.Content = "hello world";
        text.Layout = new() { Width = 6 };
        Paint(context);

        Assert.AreEqual(2, text.Bounds.Height);

        frame = Paint(context);

        Assert.AreEqual("world", frame.GetText(0, 1, 5));

        text.WrapMode = WrapMode.None;
        frame = Paint(context);

        Assert.AreEqual(1, text.Bounds.Height);
        Assert.AreEqual("hello ", frame.GetText(0, 0, 6));
        Assert.AreEqual(" ", frame[6, 0].Text);

        text.WrapMode = WrapMode.Character;
        text.Content = "abcdefg";
        text.Layout = new() { Width = 3 };
        frame = Paint(context);

        Assert.AreEqual(3, text.Bounds.Height);
        Assert.AreEqual("def", frame.GetText(0, 1, 3));
    }

    [TestMethod]
    public void TextPaddingStylesAndResizingUpdateViewport()
    {
        using RenderContext context = new(8, 6);
        using Renderer renderer = new(context.Session);
        // #97: the pinned native Text body paints at its own origin. The surrounding box
        // supplies a visual content inset; the next test also exercises Text's own Yoga padding.
        BoxRenderable inset = new(context) { Layout = new() { Padding = new(1) } };

        TextRenderable text = new(context)
        {
            Content = "hello world",
            Foreground = Color.Rgb(10, 20, 30),
            Background = Color.Rgb(40, 50, 60),
            Attributes = TextAttributes.Bold
        };

        context.Root.Add(inset);
        inset.Add(text);
        _ = context.Render(renderer, Color.Black).Presentation.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();

        CellFrame frame = renderer.CaptureFrame();

        Assert.AreEqual("hello", frame.GetText(1, 1, 5));
        Assert.AreEqual(text.Foreground, frame[1, 1].Foreground);
        Assert.AreEqual(text.Background, frame[1, 1].Background);
        Assert.AreEqual(TextAttributes.Bold, frame[1, 1].Attributes);
        Assert.AreEqual(4, inset.Bounds.Height);

        renderer.Resize(20, 6);
        _ = context.Render(renderer, Color.Black).Presentation.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();

        Assert.AreEqual(3, inset.Bounds.Height);
        Assert.AreEqual("hello world", renderer.CaptureFrame().GetText(1, 1, 11));
    }

    [TestMethod]
    public void NativeTextUsesBorderBoxViewportAndBoxPaddingProvidesContentInset()
    {
        using RenderContext context = new();
        TextRenderable text = new(context)
        {
            Content = "hello world",
            Foreground = Color.Rgb(10, 20, 30), Background = Color.Rgb(40, 50, 60),
            Attributes = TextAttributes.Bold, Layout = new() { Padding = new(1) }
        };
        context.Root.Add(text);
        CellFrame direct = Paint(context, 8, 6);
        Assert.AreEqual("hello", direct.GetText(0, 0, 5));
        Assert.AreEqual("world", direct.GetText(0, 1, 5));
        Assert.AreEqual(text.Foreground, direct[0, 0].Foreground);
        Assert.AreEqual(text.Background, direct[0, 0].Background);
        Assert.AreEqual(TextAttributes.Bold, direct[0, 0].Attributes);
        Assert.AreEqual(4, text.Bounds.Height);
        direct = Paint(context, 20, 6);
        Assert.AreEqual(3, text.Bounds.Height);
        Assert.AreEqual("hello world", direct.GetText(0, 0, 11));

        BoxRenderable inset = new(context) { Layout = new() { Padding = new(1) } };
        text.Layout = new();
        context.Root.Add(inset); inset.Add(text);
        CellFrame composed = Paint(context, 8, 6);
        Assert.AreEqual("hello", composed.GetText(1, 1, 5));
        Assert.AreEqual(text.Foreground, composed[1, 1].Foreground);
        Assert.AreEqual(text.Background, composed[1, 1].Background);
        Assert.AreEqual(TextAttributes.Bold, composed[1, 1].Attributes);
        Assert.AreEqual(4, inset.Bounds.Height);
        composed = Paint(context, 20, 6);
        Assert.AreEqual(3, inset.Bounds.Height);
        Assert.AreEqual("hello world", composed.GetText(1, 1, 11));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ZeroWidthTextUsesNativeIntrinsicHeight(bool exactWidth)
    {
        using RenderContext context = new();

        Renderable container = new(context) { Layout = new() { Width = 0 } };
        TextRenderable text = new(context)
        {
            Content = "hello world\nsecond line",
            Layout = new()
            {
                Width = exactWidth ? LayoutValue.Points(0) : LayoutValue.Auto,
                AlignSelf = Align.FlexStart
            }
        };
        TextRenderable following = new(context) { Content = "following" };

        container.Add(text);
        context.Root.Add(container);
        context.Root.Add(following);

        CellFrame frame = Paint(context);

        Assert.AreEqual(0, text.Bounds.Width);
        Assert.AreEqual(2, text.Bounds.Height);
        Assert.AreEqual(2, following.Bounds.Y);
        Assert.AreEqual("following", frame.GetText(0, 2, 9));

        // Restoring space must remeasure and update the native viewport normally.
        container.Layout = container.Layout with { Width = 6 };
        text.Layout = text.Layout with { Width = LayoutValue.Auto };
        frame = Paint(context);

        Assert.AreEqual(6, text.Bounds.Width);
        Assert.AreEqual(4, text.Bounds.Height);
        Assert.AreEqual("world", frame.GetText(0, 1, 5));
    }

    [TestMethod]
    public void BordersReserveLayoutSpaceAndNativeTitlesRespectAlignment()
    {
        using RenderContext context = new();

        BoxRenderable box = Box(context, 12, 5, Color.Black);

        box.BorderStyle = BorderStyle.Double;
        box.Title = "Hi";
        box.TitleAlignment = TitleAlignment.Center;
        box.BottomTitle = "End";
        box.BottomTitleAlignment = TitleAlignment.Right;

        TextRenderable text = new(context) { Content = "inside" };

        box.Add(text);
        context.Root.Add(box);

        CellFrame frame = Paint(context);

        Assert.AreEqual("╔", frame[0, 0].Text);
        Assert.AreEqual("╗", frame[11, 0].Text);
        Assert.AreEqual(new CellRect(1, 1, 10, 1), text.Bounds);
        StringAssert.Contains(frame.GetText(0, 0, 12), "Hi");
        StringAssert.Contains(frame.GetText(0, 4, 12), "End");

        box.Border = BorderSides.Left | BorderSides.Top;
        box.Title = null;
        box.BottomTitle = null;
        box.Layout = box.Layout with { Padding = new(1) };
        frame = Paint(context);

        Assert.AreEqual(2, text.Bounds.X);
        Assert.AreEqual(2, text.Bounds.Y);
        Assert.AreEqual(" ", frame[11, 4].Text);
    }

    [TestMethod]
    public void RecordingExpiresAtPhaseReturnAndHookInvalidationSurvives()
    {
        using RenderContext context = new(4, 2);
        using Renderer renderer = new(context.Session);
        Renderable child = new(context);
        context.Root.Add(child);

        RecordingSurface? borrowed = null;

        Assert.ThrowsExactly<InvalidOperationException>(() => context.Root.BeforeRender += (_, _) => { });
        child.BeforeRender += (node, buffer) =>
        {
            borrowed = buffer;
            node.RequestRender();
        };
        context.Render(renderer);

        Assert.IsTrue(context.IsDirty);
        Assert.ThrowsExactly<ObjectDisposedException>(() => borrowed!.Clear(Color.White));
    }

    private sealed class EqualRenderable(RenderContext context) : Renderable(context)
    {
        public override bool Equals(object? other) => other is EqualRenderable;
        public override int GetHashCode() => 1;
    }

    [TestMethod]
    public void ValueEqualityCannotChangeTreeIdentityOrContextOwnership()
    {
        RenderContext context = new();
        EqualRenderable a = new(context) { Layout = new() { Width = 2, Height = 2 } };
        EqualRenderable b = new(context) { Layout = new() { Width = 3, Height = 3 } };
        EqualRenderable detached = new(context);
        EqualRenderable outsider = new(context);

        context.Root.Add(a);
        context.Root.Add(b);

        Assert.ThrowsExactly<ArgumentException>(() => context.Root.InsertBefore(detached, outsider));
        Assert.IsFalse(context.Root.Remove(outsider));

        context.Root.InsertBefore(b, a);

        Assert.AreSame(b, context.Root.Children[0]);
        Assert.AreSame(a, context.Root.Children[1]);

        Paint(context);

        Assert.AreEqual(0, b.Bounds.Y);
        Assert.AreEqual(3, a.Bounds.Y);
        Assert.IsTrue(context.Root.Remove(a));
        Assert.AreSame(b, context.Root.Children.Single());
        Assert.IsNull(a.Parent);
        Assert.AreSame(context.Root, b.Parent);

        Paint(context);

        Assert.AreEqual(new CellRect(0, 0, 3, 3), b.Bounds);

        context.Dispose();

        Assert.IsTrue(a.IsDisposed);
        Assert.IsTrue(b.IsDisposed);
        Assert.IsTrue(detached.IsDisposed);
        Assert.IsTrue(outsider.IsDisposed);
    }

    [TestMethod]
    public void WideAndGraphemeClustersWrapAtCellBoundaries()
    {
        using RenderContext context = new();

        TextRenderable text = new(context)
        {
            Content = "ab界e\u0301👩‍💻!",
            WrapMode = WrapMode.Character,
            Layout = new() { Width = 3 }
        };

        context.Root.Add(text);

        CellFrame frame = Paint(context);

        Assert.AreEqual(3, text.Bounds.Height);
        Assert.AreEqual("ab ", frame.GetText(0, 0, 3));
        Assert.AreEqual("界", frame[0, 1].Text);
        Assert.IsTrue(frame[1, 1].IsContinuation);
        Assert.AreEqual("e\u0301", frame[2, 1].Text);
        Assert.AreEqual("👩‍💻", frame[0, 2].Text);
        Assert.IsTrue(frame[1, 2].IsContinuation);
        Assert.AreEqual("!", frame[2, 2].Text);

        text.WrapMode = WrapMode.Word;
        text.Content = "ab 👩‍💻 界";
        frame = Paint(context);

        Assert.AreEqual(3, text.Bounds.Height);
        Assert.AreEqual("👩‍💻", frame[0, 1].Text);
        Assert.IsTrue(frame[1, 1].IsContinuation);
        Assert.AreEqual("界", frame[0, 2].Text);
        Assert.IsTrue(frame[1, 2].IsContinuation);
    }

    [TestMethod]
    public void PaintingPreservesExistingCallerClipAndOpacity()
    {
        using RenderContext context = new();
        using OptimizedBuffer buffer = new(context.ResourceContext, 8, 3);

        BoxRenderable box = Box(context, 3, 2, Color.White);

        box.Opacity = .5f;
        box.Layout = box.Layout with { Overflow = Overflow.Hidden };

        context.Root.Add(box);

        buffer.Clear(Color.Black);
        buffer.PushClip(1, 0, 5, 2);
        buffer.PushOpacity(.5f);
        using OptimizedBuffer source = SceneHarness.CopyDraft(context, 8, 3, Color.Transparent);
        buffer.Compose(source, 0, 0);

        // Outside the tree's clip but inside the caller's clip: only caller opacity remains.
        buffer.FillRect(4, 0, 4, 1, Color.White);

        CellFrame frame = buffer.Capture();

        Assert.AreEqual(Color.Black, frame[0, 0].Background);
        Assert.IsTrue(frame[1, 0].Background.Red is >= 63 and <= 64);
        Assert.IsTrue(frame[4, 0].Background.Red is >= 127 and <= 128);
        Assert.AreEqual(Color.Black, frame[6, 0].Background);

        buffer.PopOpacity();
        buffer.PopClip();
        buffer.FillRect(7, 2, 1, 1, Color.White);

        Assert.AreEqual(Color.White, buffer.Capture()[7, 2].Background);
    }
}
