using System.Collections;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Testing;
using Bbt.OpenTui.Text;
using static Bbt.OpenTui.Text.StyledText;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class TextTableRenderableTests
{
    private static readonly Color Accent = Color.Rgb(20, 200, 160);

    [TestMethod]
    public async Task RendersPinnedNarrowTieAndPaddedHardMinimumFixtures()
    {
        await using HostedRuntimeDriver driver = new(24, 20);
        var scene = driver.Host.Context;
        var table = new TextTableRenderable(scene) { Layout = new() { Width = 8 }, Content = [[new("ABCDEFGHIJKLMNOPQRS"), new("XYZ")]] };
        scene.Root.Add(table);
        await driver.StartAsync();
        var frame = await driver.CaptureAsync();
        CollectionAssert.AreEqual(new[] { 0, 5, 7 }, VerticalBorders(frame, 1));
        Assert.AreEqual("│ABCD│X│", frame.GetText(0, 1, 8));

        await driver.DispatchAsync(() => { table.Layout = table.Layout with { Width = 12 }; table.CellPaddingX = 1; });
        frame = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        CollectionAssert.AreEqual(new[] { 0, 7, 11 }, VerticalBorders(frame, 1));

        await driver.DispatchAsync(() =>
        {
            table.Layout = table.Layout with { Width = 13 };
            table.Content = [[new("Alpha"), new("Bravo"), new("Charlie")]];
        });
        frame = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        CollectionAssert.AreEqual(new[] { 0, 4, 8, 12 }, VerticalBorders(frame, 1));
        Assert.AreEqual("│ A │ B │ C │", frame.GetText(0, 1, 13));
    }

    [TestMethod]
    public async Task MatchesPinnedProportionalAndBalancedWidthsAndWideFullExpansion()
    {
        await using HostedRuntimeDriver driver = new(64, 22);
        var scene = driver.Host.Context;
        var table = new TextTableRenderable(scene)
        {
            Layout = new() { Width = 58 },
            Content =
            [
                [new("Provider"), new("Compute Services"), new("Storage Solutions"), new("Pricing Model"), new("Regions"), new("Use Cases")],
                [new("Amazon Web Services"), new("EC2 instances with extensive options for general, memory, and accelerated workloads"),
                 new("S3 tiers, EBS, EFS, and archive classes for long retention"), new("Pay as you go, reserved terms, and discounted spot capacity"),
                 new("Global regions and many edge locations"), new("Enterprise migration, analytics, ML, and backend services")],
            ],
        };
        scene.Root.Add(table);
        await driver.StartAsync();
        CollectionAssert.AreEqual(new[] { 5, 11, 9, 9, 8, 9 }, Widths(await driver.CaptureAsync()));
        await driver.DispatchAsync(() => table.ColumnFitter = TextTableColumnFitter.Balanced);
        CollectionAssert.AreEqual(new[] { 8, 8, 9, 9, 8, 9 }, Widths(await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses)));

        await driver.DispatchAsync(() =>
        {
            table.Layout = table.Layout with { Width = 24 };
            table.WrapMode = WrapMode.None;
            table.Content = [[new("Key"), new("Value")], [new("A"), new("B")]];
        });
        CollectionAssert.AreEqual(new[] { 0, 11, 23 }, VerticalBorders(await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses), 1));
        await driver.DispatchAsync(() => table.ColumnWidthMode = TextTableColumnWidthMode.Content);
        CollectionAssert.AreEqual(new[] { 0, 4, 10 }, VerticalBorders(await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses), 1));
    }

    [TestMethod]
    public async Task NativeWrapMeasuresUnicodeClustersAndKeepsBordersAlignedAfterResize()
    {
        await using HostedRuntimeDriver driver = new(36, 19);
        var scene = driver.Host.Context;
        var table = new TextTableRenderable(scene)
        {
            Layout = new() { Width = LayoutValue.Percent(100) },
            ColumnWidthMode = TextTableColumnWidthMode.Content,
            Content = [[new("Locale"), new("Sample")], [new("ja-JP"), Compose($"{Fg(Accent, "東京界 e")}\u0301 🌍 👩‍💻")]],
        };
        scene.Root.Add(table);
        scene.MeasureLayout();
        Assert.AreEqual(5, table.Bounds.Height);
        await driver.StartAsync();
        var frame = await driver.CaptureAsync();
        CollectionAssert.AreEqual(new[] { 0, 7, 22 }, VerticalBorders(frame, 3));
        Assert.AreEqual("東", frame[8, 3].Text);
        Assert.IsTrue(frame[9, 3].IsContinuation);
        Assert.AreEqual("e\u0301", frame[15, 3].Text);
        Assert.AreEqual(Accent, frame[8, 3].Foreground);

        await driver.ResizeAsync(15, 19);
        frame = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        CollectionAssert.AreEqual(new[] { 0, 6, 14 }, VerticalBorders(frame, 1));
        string text = frame.ToPlainText();
        foreach (string cluster in new[] { "東", "京", "界", "e\u0301", "🌍", "👩‍💻" })
            Assert.AreEqual(1, text.Split(cluster, StringSplitOptions.None).Length - 1, cluster);
        Assert.IsGreaterThan(5, table.Bounds.Height);
        Assert.AreEqual("┘", frame[14, table.Bounds.Height - 1].Text);
    }

    [TestMethod]
    public async Task BordersColorsPaddingGapAndRaggedReplacementUseNativePlacement()
    {
        await using HostedRuntimeDriver driver = new(26, 14);
        var scene = driver.Host.Context;
        var table = new TextTableRenderable(scene)
        {
            Layout = new() { Width = 18, Height = 11 }, ColumnWidthMode = TextTableColumnWidthMode.Content,
            CellPadding = 1, ColumnGap = 2, Border = false, OuterBorder = true, BorderStyle = BorderStyle.Double,
            BorderColor = Accent, BorderBackgroundColor = Color.Rgb(32, 44, 56), BackgroundColor = Color.Rgb(9, 13, 17),
            Content = [[new(Bold("A")), null, new("C")], [new("1")], null],
        };
        scene.Root.Add(table);
        await driver.StartAsync();
        var frame = await driver.CaptureAsync();
        Assert.AreEqual("╔", frame[0, 0].Text);
        Assert.AreEqual("╗", frame[14, 0].Text);
        Assert.AreEqual(Accent, frame[0, 0].Foreground);
        Assert.AreEqual(table.BorderBackgroundColor, frame[0, 0].Background);
        Assert.AreEqual(table.BackgroundColor, frame[5, 2].Background);
        Assert.AreEqual("A", frame[2, 2].Text);
        Assert.IsTrue(frame[2, 2].Attributes.HasFlag(TextAttributes.Bold));
        Assert.AreEqual("C", frame[12, 2].Text);
        Assert.AreEqual("1", frame[2, 5].Text);
        Assert.AreSame(table, await driver.ReadAsync(() => scene.HitTest(new(12, 2))));
        Assert.IsEmpty(table.Children);

        await driver.DispatchAsync(() => table.ShowBorders = false);
        frame = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        Assert.AreEqual(" ", frame[0, 0].Text);
        Assert.AreEqual("C", frame[12, 2].Text);
        await driver.DispatchAsync(() => table.Content = []);
        Assert.IsFalse((await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses)).ToPlainText().Contains('C'));
        await driver.DispatchAsync(() =>
        {
            table.ResetOuterBorder();
            table.Border = true;
            table.OuterBorder = false;
            table.ShowBorders = true;
            table.CellPadding = 0;
            table.Content = [[new("x"), new("y")], [new("z")]];
        });
        frame = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        Assert.AreEqual("x║y", frame.GetText(0, 0, 3));
        Assert.AreEqual("═╬═", frame.GetText(0, 1, 3));
    }

    [TestMethod]
    public async Task CopyMatchesGridAndColumnLockedFormatAndReportsNativeOffsets()
    {
        await using HostedRuntimeDriver driver = new(20, 13);
        var scene = driver.Host.Context;
        var table = new TextTableRenderable(scene)
        {
            ColumnWidthMode = TextTableColumnWidthMode.Content, SelectionBackground = Accent,
            Content = [[new("c1"), new("c2"), new("c3")], [new("aa"), null, new("bb")], [new("e\u0301界x"), new("ok"), new("dd")]],
        };
        scene.Root.Add(table);
        await driver.StartAsync();
        await driver.DispatchAsync(() => Assert.IsFalse(scene.Selection.Start(table, new(0, 1))));

        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Down, 2, 1, MouseButton.Left));
        await driver.InputAsync(new MouseEventArgs(MouseEventKind.Up, 10, 3, MouseButton.Left));
        Assert.AreEqual("c1\tc2\tc3\naa\tbb", await driver.ReadAsync(scene.Selection.GetSelectedText));
        CollectionAssert.AreEqual(new[] { new TextTableCellSelection(0, 0, 0, 2), new(0, 1, 0, 2), new(0, 2, 0, 2),
            new(1, 0, 0, 2), new(1, 2, 0, 2) }, table.GetCellSelections().ToArray());
        Assert.AreEqual(Accent, (await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses))[1, 1].Background);

        await driver.DispatchAsync(() =>
        {
            Assert.IsTrue(scene.Selection.Start(table, new(6, 1)));
            scene.Selection.Update(new(6, 9), finishDragging: true);
        });
        Assert.AreEqual("c2\nok", table.GetSelectedText());

        await driver.DispatchAsync(() =>
        {
            Assert.IsTrue(scene.Selection.Start(table, new(1, 5)));
            scene.Selection.Update(new(3, 5), finishDragging: true);
        });
        Assert.AreEqual("e\u0301界", table.GetSelectedText());
        Assert.AreEqual(new TextTableCellSelection(2, 0, 0, 3), table.GetSelection());
    }

    [TestMethod]
    public async Task InFlightReplacementFencesGesturesAndReentrantChangesKeepLatestContent()
    {
        await using HostedRuntimeDriver driver = new(24, 8);
        var scene = driver.Host.Context;
        var table = new TextTableRenderable(scene) { Content = [[new("original"), new("peer")]] };
        scene.Root.Add(table);
        await driver.StartAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.IsTrue(scene.Selection.Start(table, new(1, 1)));
            scene.Selection.Update(new(4, 1));
            Assert.AreEqual("orig", scene.Selection.GetSelectedText());
            scene.Selection.Changed += (_, change) =>
            {
                if (change.Gesture is null && table.Content[0]![0]!.ToString() == "first") table.Content = [[new("latest")]];
            };
            table.Content = [[new("first")]];
            Assert.IsNull(scene.Selection.GetSelection());
            Assert.IsFalse(scene.Selection.Start(table, new(1, 1)));
            Assert.AreEqual("latest", table.Content[0]![0]!.ToString());
            Assert.ThrowsExactly<InvalidOperationException>(() => table.Content = new ReentrantRows(() => table.Content = [[new("from enumeration")]]));
        });
        var frame = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        StringAssert.Contains(frame.ToPlainText(), "from enumeration");
        Assert.AreSame(table, await driver.ReadAsync(() => scene.HitTest(new(1, 1))));
        Assert.IsFalse(table.HasSelection);
    }

    [TestMethod]
    public async Task PendingNativeOutputDefersProjectionUntilItsPresentedHits()
    {
        bool writable = true;
        await using HostedRuntimeDriver driver = new(24, 8,
            output: SessionOutput.ToWriter(bytes => writable ? bytes.Length : 0), sceneMode: SceneTestMode.Retained);
        var host = driver.Host;
        var table = new TextTableRenderable(host.Context)
        {
            Layout = new() { Width = 12 }, Content = [[new("abcdef")]],
        };
        host.Root.Add(table);
        await driver.StartAsync();
        try
        {
            await driver.DispatchAsync(() =>
            {
                Assert.IsTrue(host.StartSelection(table, new(2, 1)));
                writable = false;
                table.TranslateX = 10;
            });
            await driver.AdvanceAsync();
            Assert.AreEqual(FrameStatus.Pending, driver.Attempts[^1].Status);
            await driver.DispatchAsync(() =>
            {
                Assert.AreSame(table, host.Context.HitTest(new(2, 1)));
                Assert.AreNotSame(table, host.Context.HitTest(new(14, 1)));
                host.UpdateSelection(new(14, 1), finishDragging: true);
                Assert.IsEmpty(table.GetCellSelections());
                Assert.IsTrue(host.Context.Selection.IsDragging);
            });
        }
        finally
        {
            await driver.DispatchAsync(() => { writable = true; host.Context.Session.NotifyWritable(); });
        }
        await driver.RunUntilIdleAsync();
        Assert.AreEqual("bcd", table.GetSelectedText());
        Assert.AreEqual(new TextTableCellSelection(0, 0, 1, 4), table.GetSelection());
        Assert.IsFalse(host.Context.Selection.IsDragging);
    }

    [TestMethod]
    public void ReplacementObserverCanRenderOnlyTheAcceptedGridOnTheOwner()
    {
        using RenderContext scene = new(24, 8);
        using var table = new TextTableRenderable(scene) { Content = [[new("original"), new("old-peer")], [new("old-row")]] };
        scene.Root.Add(table);
        scene.Render().Presentation.GetAwaiter().GetResult();
        Assert.IsTrue(scene.Selection.Start(table, new(1, 1)));
        scene.Selection.Update(new(5, 1));
        FrameSubmission? observed = null;
        scene.Selection.Changed += (_, change) =>
        {
            if (change.Gesture is not null) return;
            Assert.IsTrue(scene.ResourceContext.CheckAccess());
            observed = scene.Render();
        };
        table.Content = [[new("new")]];
        Assert.IsNotNull(observed);
        var frame = observed.Presentation.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        Assert.IsNotNull(frame);
        StringAssert.Contains(frame.ToPlainText(), "new");
        Assert.IsFalse(frame.ToPlainText().Contains("old", StringComparison.Ordinal));
        Assert.IsNull(scene.Selection.GetSelection());
    }

    [TestMethod]
    public async Task TableContributesOneFormattedBlockBetweenOrdinaryTextParticipants()
    {
        await using HostedRuntimeDriver driver = new(24, 8);
        var scene = driver.Host.Context;
        var top = new TextRenderable(scene) { Content = "before" };
        var table = new TextTableRenderable(scene) { ColumnWidthMode = TextTableColumnWidthMode.Content,
            Content = [[new("one"), new("two")], [new("three")]] };
        var bottom = new TextRenderable(scene) { Content = "after" };
        scene.Root.Add(top);
        scene.Root.Add(table);
        scene.Root.Add(bottom);
        await driver.StartAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.IsTrue(scene.Selection.Start(bottom, new(2, bottom.Bounds.Y)));
            scene.Selection.Update(new(2, top.Bounds.Y), finishDragging: true);
            var selection = scene.Selection.GetSelection()!;
            Assert.AreEqual("fore\none\ttwo\nthree\naft", selection.SelectedText);
            CollectionAssert.AreEqual(new[] { top, bottom }, selection.Ranges.Select(range => range.Target).ToArray());
            scene.Selection.Set(new(top, 0), new(bottom, 5));
            Assert.AreEqual("before\nafter", scene.Selection.GetSelectedText());
            Assert.IsFalse(table.HasSelection);
        });
    }

    [TestMethod]
    public async Task ConstrainedSceneClipsCellHitsAndRetiresPrivateNativeSubtree()
    {
        await using HostedRuntimeDriver driver = new(24, 6);
        var scene = driver.Host.Context;
        var table = new TextTableRenderable(scene)
        {
            Layout = new() { Width = 8, Height = 2 }, WrapMode = WrapMode.None,
            Content = [[new("abcdefghijklmnop"), new("hidden")], [new("last")]],
        };
        scene.Root.Add(table);
        await driver.StartAsync();
        var frame = await driver.CaptureAsync();
        Assert.AreEqual("│abcdefg", frame.GetText(0, 1, 8));
        Assert.IsFalse(frame.ToPlainText().Contains("hidden", StringComparison.Ordinal));
        Assert.AreNotSame(table, await driver.ReadAsync(() => scene.HitTest(new(8, 1))));
        Assert.AreNotSame(table, await driver.ReadAsync(() => scene.HitTest(new(1, 2))));

        // Reading a private native placement in this fixture does not expose it publicly.
        var grid = table.StructuralChildren.Single();
        var cellText = (TextBufferRenderable)grid.StructuralChildren[0].StructuralChildren[1].StructuralChildren[0].StructuralChildren[0];
        var view = cellText.View;
        await driver.DispatchAsync(() => table.AfterRender += (_, surface) =>
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => table.Content = [[new("rejected")]]);
            surface.RequestRetirement(table);
        });
        frame = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        Assert.IsTrue(table.IsDisposed && grid.IsDisposed && cellText.IsDisposed);
        Assert.IsFalse(view.IsLive);
        Assert.IsFalse(frame.ToPlainText().Contains("abcdefg", StringComparison.Ordinal));
        Assert.AreNotSame(table, await driver.ReadAsync(() => scene.HitTest(new(1, 1))));
    }

    [TestMethod]
    public async Task ScrollingTheAnchorOutsideTheViewportKeepsItsFullNativeRange()
    {
        await using HostedRuntimeDriver driver = new(20, 6);
        var scene = driver.Host.Context;
        var scroll = new ScrollBoxRenderable(scene) { Layout = new() { Width = 20, Height = 6 } };
        var table = new TextTableRenderable(scene) { ColumnWidthMode = TextTableColumnWidthMode.Content,
            Content = [[new("abcdef"), new("one")], [new("ghijkl"), new("two")], [new("mnopqr"), new("three")], [new("stuvwx"), new("four")]] };
        scene.Root.Add(scroll);
        scroll.Add(table);
        await driver.StartAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.IsTrue(scene.Selection.Start(table, new(3, 1)));
            scene.Selection.Update(new(3, 5));
            Assert.AreEqual("abcdef\nghijkl\nmno", table.GetSelectedText());
            Assert.AreEqual(new TextTableCellSelection(0, 0, 0, 6), table.GetSelection());
            scroll.ScrollTo(3);
            scene.Selection.Update(new(3, 2), finishDragging: true);
        });
        await driver.RunUntilIdleAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(-3, table.Bounds.Y);
            Assert.IsNull(scene.HitTest(new(3, -2)), "The original cell is no longer an eligible native hit.");
            Assert.AreSame(table, scene.HitTest(new(3, 2)));
            Assert.AreEqual("abcdef\nghijkl\nmno", table.GetSelectedText());
            Assert.AreEqual(new TextTableCellSelection(0, 0, 0, 6), table.GetSelection());
            Assert.IsFalse(scene.Selection.IsDragging);
        });
    }

    [TestMethod]
    public async Task ReturningToAnchorCellAfterReflowUsesTheOriginalNativeOffset()
    {
        await using HostedRuntimeDriver driver = new(18, 10);
        var scene = driver.Host.Context;
        var table = new TextTableRenderable(scene) { Layout = new() { Width = 14 }, WrapMode = WrapMode.Character,
            Content = [[new("abcdefgh"), new("two")]] };
        scene.Root.Add(table);
        await driver.StartAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.IsTrue(scene.Selection.Start(table, new(5, 1)));
            scene.Selection.Update(new(11, 1));
            Assert.AreEqual(new TextTableCellSelection(0, 0, 0, 8), table.GetSelection());
            table.Layout = table.Layout with { Width = 9 };
        });
        var frame = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        Assert.AreEqual("│abcd│tw│", frame.GetText(0, 1, 9));
        await driver.DispatchAsync(() => scene.Selection.Update(new(2, 1), finishDragging: true));
        Assert.AreEqual("bcde", table.GetSelectedText());
        Assert.AreEqual(new TextTableCellSelection(0, 0, 1, 5), table.GetSelection());
    }

    [TestMethod]
    public async Task RetirementClearObserverSeesNeutralProjectionAndPreviousSnapshotSurvives()
    {
        await using HostedRuntimeDriver driver = new(20, 6);
        var scene = driver.Host.Context;
        var table = new TextTableRenderable(scene) { Content = [[new("left"), new("right")]] };
        scene.Root.Add(table);
        await driver.StartAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.IsTrue(scene.Selection.Start(table, new(1, 1)));
            scene.Selection.Update(new(4, 1), finishDragging: true);
            var previous = table.GetCellSelections();
            var selected = scene.Selection.GetSelection()!;
            bool notified = false;
            scene.Selection.Changed += (_, change) =>
            {
                if (change.Gesture is not null) return;
                Assert.IsFalse(table.IsDisposed);
                AssertNeutral(table);
                notified = true;
            };
            table.Dispose();
            Assert.IsTrue(notified && table.IsDisposed);
            Assert.IsNull(scene.Selection.GetSelection());
            Assert.AreEqual("left", selected.SelectedText);
            CollectionAssert.AreEqual(new[] { new TextTableCellSelection(0, 0, 0, 4) }, previous.ToArray());
        });
    }

    [TestMethod]
    public async Task ReplacingProjectedCellsFromAnotherParticipantHookImmediatelyHidesOldRanges()
    {
        await using HostedRuntimeDriver driver = new(20, 6);
        var scene = driver.Host.Context;
        var table = new TextTableRenderable(scene) { Content = [[new("left"), new("right")]] };
        var other = new SelectionHook(scene) { Selectable = true, Layout = new() { Width = 20, Height = 1 } };
        scene.Root.Add(table);
        scene.Root.Add(other);
        await driver.StartAsync();
        await driver.DispatchAsync(() =>
        {
            Assert.IsTrue(scene.Selection.Start(table, new(1, 1)));
            bool replaced = false;
            other.OnProjection = local =>
            {
                if (local is null) return;
                Assert.IsTrue(table.HasSelection);
                var previous = table.GetCellSelections();
                table.Content = [[new("replacement")]];
                AssertNeutral(table);
                Assert.IsNotEmpty(previous);
                replaced = true;
            };
            scene.Selection.Update(new(1, other.Bounds.Y), finishDragging: true);
            Assert.IsTrue(replaced);
            Assert.IsNull(scene.Selection.GetSelection());
            AssertNeutral(table);
        });
    }

    [TestMethod]
    public async Task AbsoluteAutoWidthRetainsWrappedRowsWhenOuterBordersConsumeTheBudget()
    {
        await using HostedRuntimeDriver driver = new(20, 20);
        var scene = driver.Host.Context;
        var table = new TextTableRenderable(scene) { Layout = new() { Position = PositionType.Absolute, MaxWidth = 2 },
            Content = [[new("abcdefghijklmn")]] };
        scene.Root.Add(table);
        await driver.StartAsync();
        var auto = await driver.CaptureAsync();
        Assert.AreEqual(new CellRect(0, 0, 2, 16), table.Bounds);
        Assert.AreEqual("│a", auto.GetText(0, 1, 2));
        Assert.AreEqual("│n", auto.GetText(0, 14, 2));
        Assert.AreEqual("└─", auto.GetText(0, 15, 2));
        await driver.DispatchAsync(() => table.Layout = new() { Position = PositionType.Absolute, Width = 2 });
        var exact = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        Assert.AreEqual(auto.ToPlainText(), exact.ToPlainText());
    }

    [TestMethod]
    public async Task FractionalWidthAndOriginUseTheNativeAcceptedWrappingBudget()
    {
        await using HostedRuntimeDriver driver = new(20, 12);
        var scene = driver.Host.Context;
        var table = new TextTableRenderable(scene) { Layout = new() { Width = 8.6f }, Content = [[new("abcdefghijklmn")]] };
        scene.Root.Add(table);
        scene.MeasureLayout();
        Assert.AreEqual(4, table.Bounds.Height);
        await driver.StartAsync();
        var frame = await driver.CaptureAsync();
        Assert.AreEqual(new CellRect(0, 0, 9, 4), table.Bounds);
        Assert.AreEqual("│hijklmn│", frame.GetText(0, 2, 9));
        Assert.AreEqual("└───────┘", frame.GetText(0, 3, 9));

        await driver.DispatchAsync(() => table.Layout = new() { Width = 8.4f, Position = PositionType.Absolute });
        frame = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        Assert.AreEqual(new CellRect(0, 0, 8, 5), table.Bounds);
        Assert.AreEqual("│mn    │", frame.GetText(0, 3, 8));

        await driver.DispatchAsync(() => table.Layout = table.Layout with { Inset = new() { Left = 0.4f } });
        frame = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        Assert.AreEqual(new CellRect(0, 0, 9, 4), table.Bounds);
        Assert.AreEqual("└───────┘", frame.GetText(0, 3, 9));
    }

    [TestMethod]
    public async Task MeasureOnlyReflowRevalidatesNativeRowHeightWhenRoundedWidthStaysTheSame()
    {
        await using HostedRuntimeDriver driver = new(20, 14);
        var scene = driver.Host.Context;
        var table = new TextTableRenderable(scene)
        {
            Layout = new() { Position = PositionType.Absolute, Width = 8, Inset = new() { Left = 4, Top = 3 } },
            WrapMode = WrapMode.Character,
            Content = [[new("abcdefghijklmnopqrstuvwxyz")]],
        };
        scene.Root.Add(table);
        await driver.StartAsync();
        var initial = await driver.CaptureAsync();
        Assert.AreEqual(new CellRect(4, 3, 8, 7), table.Bounds);
        Assert.AreEqual("│yz    │", initial.GetText(4, 8, 8));
        Assert.AreEqual("└──────┘", initial.GetText(4, 9, 8));

        await driver.DispatchAsync(() =>
        {
            table.Layout = table.Layout with { Width = 8.6f, Inset = table.Layout.Inset with { Left = 3.6f } };
            scene.MeasureLayout();
            Assert.AreEqual(8, table.Bounds.Width, "The native rounded width stayed the same.");
        });
        var corrected = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        Assert.AreEqual(new CellRect(4, 3, 8, 7), table.Bounds);
        Assert.AreEqual(initial.ToPlainText(), corrected.ToPlainText());

        await driver.RunUntilIdleAsync();
        var repeated = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
        Assert.AreEqual(corrected.ToPlainText(), repeated.ToPlainText());
        Assert.AreEqual(0ul, (await driver.ReadAsync(driver.Host.GetNativeStats)).FrameWork.YogaSolves);
        Assert.AreEqual(0, await driver.RunUntilIdleAsync());
    }

    [TestMethod]
    public async Task HugePointWidthCapsNativeScrollExtentAtTheGridEdge()
    {
        await using HostedRuntimeDriver driver = new(25, 8);
        var scene = driver.Host.Context;
        var scroll = new ScrollBoxRenderable(scene) { Layout = new() { Width = 25, Height = 8 }, ScrollX = true, ScrollY = false };
        var table = new TextTableRenderable(scene) { Layout = new() { Width = 16_777_300 }, Content = [[new("L"), new("R")]] };
        scene.Root.Add(scroll);
        scroll.Add(table);
        await driver.StartAsync();
        foreach (int width in new[] { 16_777_300, 16_777_215 })
        {
            await driver.DispatchAsync(() => table.Layout = table.Layout with { Width = width });
            await driver.RunUntilIdleAsync();
            int accepted = Math.Min(width, 16_777_216);
            Assert.AreEqual(accepted, table.Bounds.Width);
            Assert.AreEqual(accepted, scroll.ScrollWidth);
            await driver.DispatchAsync(() => scroll.ScrollLeft = int.MaxValue);
            var frame = await driver.RenderOnceAsync(HostedRuntimeDriver.DefaultMaxPasses);
            Assert.AreEqual(accepted - 25, scroll.ScrollLeft);
            Assert.AreEqual("┐", frame[24, 0].Text);
            Assert.AreEqual("│", frame[24, 1].Text);
            Assert.AreEqual("┘", frame[24, 2].Text);
        }
    }

    private static void AssertNeutral(TextTableRenderable table)
    {
        Assert.IsFalse(table.HasSelection);
        Assert.IsEmpty(table.GetCellSelections());
        Assert.IsNull(table.GetSelection());
        Assert.AreEqual("", table.GetSelectedText());
    }

    private sealed class SelectionHook(RenderContext scene) : Renderable(scene)
    {
        internal Action<LocalSelection?>? OnProjection { get; set; }
        public override void OnSelectionChanged(LocalSelection? selection) => OnProjection?.Invoke(selection);
    }

    private static int[] Widths(FrameSnapshot frame)
    {
        var positions = VerticalBorders(frame, 1);
        return positions.Skip(1).Select((end, i) => end - positions[i] - 1).ToArray();
    }

    private static int[] VerticalBorders(FrameSnapshot frame, int row) =>
        Enumerable.Range(0, frame.Width).Where(x => frame[x, row].Text == "│").ToArray();

    private sealed class ReentrantRows(Action change) : IReadOnlyList<IReadOnlyList<StyledText?>?>
    {
        public int Count => 1;
        public IReadOnlyList<StyledText?> this[int index] => [new("obsolete")];
        public IEnumerator<IReadOnlyList<StyledText?>?> GetEnumerator()
        {
            change();
            yield return this[0];
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
