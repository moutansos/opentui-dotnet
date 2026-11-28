using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class TabSelectRenderableTests
{
    private static SelectOption<int>[] Items(int count) => Enumerable.Range(0, count)
        .Select(index => new SelectOption<int>($"Tab {index}", $"Page {index} description", index)).ToArray();

    private static TabSelectRenderable<int> Attach(HostedRuntimeDriver driver, int count = 6, int tabWidth = 8)
    {
        TabSelectRenderable<int> tabs = new(driver.Host.Context, "tabs") { Options = Items(count), TabWidth = tabWidth };
        driver.Host.Root.Add(tabs);
        return tabs;
    }

    private static async Task<FrameSnapshot> SettleAsync(HostedRuntimeDriver driver)
    {
        await driver.RunUntilIdleAsync();
        return await driver.CaptureAsync();
    }

    private static string Row(FrameSnapshot frame, int y) => frame.GetText(0, y, frame.Width).TrimEnd();

    [TestMethod]
    public void DefaultsAndOptionsUseTheSelectContract()
    {
        using RenderContext context = new();
        TabSelectRenderable<int> tabs = new(context);
        Assert.IsTrue(tabs.Focusable);
        Assert.AreEqual(20, tabs.TabWidth);
        Assert.IsTrue(tabs.ShowDescription);
        Assert.IsTrue(tabs.ShowUnderline);
        Assert.IsTrue(tabs.ShowScrollArrows);
        Assert.IsFalse(tabs.WrapSelection);
        Assert.AreEqual(Color.Transparent, tabs.BackgroundColor);
        Assert.AreEqual(Color.White, tabs.TextColor);
        Assert.AreEqual(Color.Rgb(0x1a, 0x1a, 0x1a), tabs.FocusedBackgroundColor);
        Assert.AreEqual(Color.Rgb(0x33, 0x44, 0x55), tabs.SelectedBackgroundColor);
        Assert.AreEqual(Color.Rgb(0xff, 0xff, 0), tabs.SelectedTextColor);
        Assert.AreEqual(Color.Rgb(0xcc, 0xcc, 0xcc), tabs.SelectedDescriptionColor);
        CollectionAssert.AreEqual(TabSelectRenderable.DefaultKeyBindings.ToArray(), tabs.KeyMap.Bindings.ToArray());
        Assert.IsNull(tabs.SelectedOption);
        tabs.SelectedIndex = 99;
        tabs.MoveLeft();
        tabs.MoveRight();
        tabs.SelectCurrent();
        Assert.AreEqual(0, tabs.SelectedIndex);
        Assert.ThrowsExactly<InvalidOperationException>(() => tabs.Add(new Renderable(context)));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => tabs.TabWidth = 0);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => tabs.TabWidth = -1);
        Assert.AreEqual(20, tabs.TabWidth);
        Assert.ThrowsExactly<ArgumentNullException>(() => tabs.Options = null!);
        Assert.ThrowsExactly<ArgumentException>(() => tabs.Options = [null!]);

        List<SelectOption<int>> source = [.. Items(4)];
        tabs.Options = source;
        source.Clear();
        Assert.AreEqual(4, tabs.Options.Count);
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<SelectOption<int>>)tabs.Options).Clear());
        tabs.SelectedIndex = int.MaxValue;
        Assert.AreEqual(3, tabs.SelectedIndex);
        tabs.SelectedIndex = int.MinValue;
        Assert.AreEqual(0, tabs.SelectedIndex);
    }

    [TestMethod]
    public async Task RawHorizontalKeysAliasesAndActivationUseFocusedDispatch()
    {
        await using HostedRuntimeDriver driver = new(width: 24, height: 5);
        TabSelectRenderable<int> tabs = Attach(driver);
        List<string> events = [];
        tabs.SelectionChanged += (_, change) => events.Add($"move:{change.PreviousIndex}->{change.Index}:{change.Option?.Value}");
        tabs.ItemSelected += (_, item) => events.Add($"activate:{item.Index}:{item.Option.Value}");
        await driver.StartAsync();
        await driver.InputAsync("]"); // Unfocused.
        await driver.DispatchAsync(tabs.Focus);
        await driver.InputAsync("\x1b[C][\x1b[D"); // Right, ], [, Left.
        await driver.InputAsync(new KeyEventArgs("kpright"));
        await driver.InputAsync(new KeyEventArgs("right", kind: KeyEventKind.Repeat));
        await driver.InputAsync(new KeyEventArgs("right", kind: KeyEventKind.Release));
        await driver.InputAsync(new KeyEventArgs("right", KeyModifiers.Control)); // Exact modifiers.
        await driver.InputAsync("\x1b[Bj"); // Not vertical selection defaults.
        await driver.InputAsync("\r\n");
        await driver.InputAsync(new KeyEventArgs("kpenter"));

        CollectionAssert.AreEqual(new[]
        {
            "move:0->1:1", "move:1->2:2", "move:2->1:1", "move:1->0:0", "move:0->1:1", "move:1->2:2",
            "activate:2:2", "activate:2:2", "activate:2:2"
        }, events);
    }

    [TestMethod]
    public async Task HostAndWidgetListenersCanPreventDefaults()
    {
        await using HostedRuntimeDriver driver = new(width: 24, height: 5);
        TabSelectRenderable<int> tabs = Attach(driver);
        List<string> received = [];
        int activated = 0;
        driver.Host.KeyDown += (_, key) =>
        {
            if (key.Key == "]") key.PreventDefault();
            if (key.Key == "enter") key.StopPropagation();
        };
        tabs.KeyDown += (_, key) => { received.Add(key.Key); if (key.Key == "right") key.PreventDefault(); };
        tabs.ItemSelected += (_, _) => activated++;
        await driver.StartAsync();
        await driver.DispatchAsync(tabs.Focus);
        await driver.InputAsync("]\x1b[C\r\n");
        Assert.AreEqual(0, await driver.ReadAsync(() => tabs.SelectedIndex));
        Assert.AreEqual(1, activated);
        CollectionAssert.AreEqual(new[] { "]", "right", "linefeed" }, received);
    }

    [TestMethod]
    public async Task CustomBindingsAndAliasesRebuildWithoutLosingOtherDefaults()
    {
        await using HostedRuntimeDriver driver = new(width: 24, height: 5);
        TabSelectRenderable<int> tabs = Attach(driver);
        List<KeyBinding<TabSelectAction>> bindings = [new("[", TabSelectAction.MoveRight), new("space", TabSelectAction.SelectCurrent)];
        Dictionary<string, string> aliases = new() { ["l"] = "right" };
        tabs.KeyBindings = bindings;
        tabs.KeyAliasMap = aliases;
        bindings.Clear();
        aliases.Clear();
        int activations = 0;
        tabs.ItemSelected += (_, _) => activations++;
        await driver.StartAsync();
        await driver.DispatchAsync(tabs.Focus);
        await driver.InputAsync("[l \x1b[D");
        Assert.AreEqual(1, await driver.ReadAsync(() => tabs.SelectedIndex));
        Assert.AreEqual(1, activations);
        await driver.DispatchAsync(() => tabs.KeyBindings = []);
        await driver.InputAsync("[ ");
        Assert.AreEqual(0, await driver.ReadAsync(() => tabs.SelectedIndex));
        Assert.AreEqual(1, activations);
        Assert.AreEqual("right", await driver.ReadAsync(() => tabs.KeyMap.Canonical("l")));
    }

    [TestMethod]
    public void ReplacementAndWrapOnlyNotifyEffectiveChanges()
    {
        using RenderContext context = new();
        TabSelectRenderable<int> tabs = new(context) { Options = Items(3) };
        List<string> events = [];
        tabs.SelectionChanged += (sender, change) =>
        {
            Assert.AreSame(tabs, sender);
            Assert.AreEqual(change.Index, tabs.SelectedIndex);
            events.Add($"{change.PreviousIndex}->{change.Index}:{change.Option?.Name ?? "none"}");
        };
        tabs.MoveLeft();
        tabs.SelectedIndex = 2;
        tabs.MoveRight();
        tabs.SelectedIndex = 2;
        tabs.WrapSelection = true;
        tabs.MoveRight();
        tabs.MoveLeft();
        tabs.Options = Items(4); // Still-valid index and equal option.
        tabs.Options = Items(2); // Clamp.
        tabs.Options = [new("New 0", "", 0), new("New 1", "", 1)]; // Same index, new option.
        tabs.Options = [];
        tabs.MoveLeft();
        tabs.MoveRight();
        tabs.SelectCurrent();
        tabs.Options = Items(1);
        tabs.MoveLeft();
        tabs.MoveRight(); // One option cannot change.
        tabs.Options = Items(1);
        CollectionAssert.AreEqual(new[]
        {
            "0->2:Tab 2", "2->0:Tab 0", "0->2:Tab 2", "2->1:Tab 1", "1->1:New 1", "1->0:none", "0->0:Tab 0"
        }, events);
    }

    [TestMethod]
    public async Task BothWidgetsRepaintReplacementsWithoutAnActiveOptionChange()
    {
        await using HostedRuntimeDriver driver = new(width: 16, height: 6);
        TabSelectRenderable<int> tabs = Attach(driver, count: 2);
        SelectRenderable<int> list = new(driver.Host.Context)
        {
            Options = Items(2), ShowDescription = false, ShowSelectionIndicator = false,
            Layout = new() { Height = 2 }
        };
        driver.Host.Root.Add(list);
        int changes = 0;
        tabs.SelectionChanged += (_, _) => changes++;
        list.SelectionChanged += (_, _) => changes++;
        await driver.StartAsync();
        await driver.DispatchAsync(() =>
        {
            SelectOption<int>[] options = [Items(1)[0], new("NEW", "New inactive option", 1)];
            tabs.Options = options;
            list.Options = options;
        });
        FrameSnapshot frame = await SettleAsync(driver);
        Assert.AreEqual(" Tab 0   NEW", Row(frame, 0));
        Assert.AreEqual(" NEW", Row(frame, 4));
        Assert.AreEqual(0, changes, "Repaint is still required when only inactive options changed");
    }

    [TestMethod]
    public async Task RecordedWidgetsRetainUnchangedRowsAndPublishedHits()
    {
        await using HostedRuntimeDriver driver = new(width: 16, height: 9);
        TabSelectRenderable<int> tabs = Attach(driver, count: 2);
        SelectRenderable<int> list = new(driver.Host.Context)
        {
            Options = Items(2), ShowDescription = false, ShowSelectionIndicator = false,
            Layout = new() { Height = 2 }
        };
        driver.Host.Root.Add(list);
        await driver.StartAsync();
        var session = driver.Host.Context.Session;
        var start = session.GetSceneStats();

        await driver.DispatchAsync(() => list.Options = [list.Options[0], new("NEW", "", 1)]);
        FrameSnapshot updated = await SettleAsync(driver);
        var band = session.GetSceneStats();
        Assert.AreEqual(0u, band.full_path_reasons);
        Assert.AreEqual(2u, band.damage_rows);
        Assert.IsTrue(band.work_frame_id > start.work_frame_id);
        Assert.AreEqual(" Tab 0   Tab 1", Row(updated, 0));
        Assert.AreEqual(" NEW", Row(updated, 4));

        await driver.DispatchAsync(tabs.RequestRender);
        FrameSnapshot unchanged = await SettleAsync(driver);
        var skip = session.GetSceneStats();
        Assert.AreEqual(0u, skip.full_path_reasons);
        Assert.AreEqual(0u, skip.damage_rows);
        Assert.IsTrue(skip.work_frame_id > band.work_frame_id);
        Assert.AreEqual(updated.ToPlainText(), unchanged.ToPlainText());
        Assert.AreSame(tabs, driver.Host.Context.HitTest(new CellPoint(2, 0)));
        Assert.AreSame(list, driver.Host.Context.HitTest(new CellPoint(2, 4)));
    }

    [TestMethod]
    public void ReentrantEventsKeepSnapshotsAndDisposalStopsLaterListeners()
    {
        using RenderContext context = new();
        TabSelectRenderable<int> tabs = new(context) { Options = Items(3) };
        List<string> events = [];
        tabs.SelectionChanged += (_, change) =>
        {
            if (change.Index == 1) tabs.MoveRight();
            events.Add($"first:{change.Index}");
        };
        tabs.SelectionChanged += (_, change) => events.Add($"second:{change.Index}:{change.Option!.Value}");
        tabs.MoveRight();
        CollectionAssert.AreEqual(new[] { "first:2", "second:2:2", "first:1", "second:1:1" }, events);
        tabs.ItemSelected += (_, item) => { Assert.AreEqual(2, item.Index); tabs.Dispose(); };
        tabs.ItemSelected += (_, _) => Assert.Fail("Disposed sender must stop event delivery");
        tabs.SelectCurrent();
        Assert.ThrowsExactly<ObjectDisposedException>(tabs.MoveLeft);
    }

    [TestMethod]
    public async Task PaintsFocusSelectedUnderlineAndDescriptionStyles()
    {
        await using HostedRuntimeDriver driver = new(width: 24, height: 5);
        TabSelectRenderable<int> tabs = Attach(driver, count: 2);
        Color background = Color.Rgb(80, 0, 0), focused = Color.Rgb(0, 80, 0), focusedText = Color.Rgb(1, 2, 3);
        tabs.BackgroundColor = background;
        tabs.FocusedBackgroundColor = focused;
        tabs.FocusedTextColor = focusedText;
        (Color selectedBg, Color selectedText, Color description) = (tabs.SelectedBackgroundColor, tabs.SelectedTextColor, tabs.SelectedDescriptionColor);
        await driver.StartAsync();
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual(" Tab 0   Tab 1", Row(frame, 0));
        Assert.AreEqual("▬▬▬▬▬▬▬▬", Row(frame, 1));
        Assert.AreEqual(" Page 0 description", Row(frame, 2));
        Assert.AreEqual(selectedBg, frame[0, 0].Background);
        Assert.AreEqual(selectedText, frame[1, 0].Foreground);
        Assert.AreEqual(selectedBg, frame[0, 1].Background);
        Assert.AreEqual(selectedText, frame[0, 1].Foreground);
        Assert.AreEqual(description, frame[1, 2].Foreground);
        Assert.AreEqual(background, frame[23, 2].Background);
        Assert.AreEqual(Color.Black, frame[0, 3].Background);
        await driver.DispatchAsync(tabs.Focus);
        frame = await SettleAsync(driver);
        Assert.AreEqual(focused, frame[23, 0].Background);
        Assert.AreEqual(focusedText, frame[9, 0].Foreground);
        await driver.DispatchAsync(tabs.Blur);
        Assert.AreEqual(background, (await SettleAsync(driver))[23, 0].Background);
    }

    [TestMethod]
    public async Task IntrinsicHeightFollowsFlagsWhileExplicitHeightCanClip()
    {
        await using HostedRuntimeDriver driver = new(width: 24, height: 8);
        TabSelectRenderable<int> tabs = Attach(driver);
        await driver.StartAsync();
        Assert.AreEqual(3, await driver.ReadAsync(() => tabs.Bounds.Height));
        await driver.DispatchAsync(() => tabs.ShowUnderline = false);
        FrameSnapshot frame = await SettleAsync(driver);
        Assert.AreEqual(2, await driver.ReadAsync(() => tabs.Bounds.Height));
        Assert.AreEqual(" Page 0 description", Row(frame, 1));
        await driver.DispatchAsync(() => tabs.ShowDescription = false);
        await SettleAsync(driver);
        Assert.AreEqual(1, await driver.ReadAsync(() => tabs.Bounds.Height));
        await driver.DispatchAsync(() =>
        {
            tabs.ShowUnderline = true;
            tabs.ShowDescription = true;
            tabs.Layout = new() { Height = 1 };
        });
        frame = await SettleAsync(driver);
        Assert.AreEqual(1, await driver.ReadAsync(() => tabs.Bounds.Height));
        Assert.AreEqual(" Tab 0   Tab 1   Tab 2 ›", Row(frame, 0));
        Assert.AreEqual("", Row(frame, 1));
    }

    [TestMethod]
    public async Task WindowRecentersOnResizeTabWidthAndReplacementWithoutExtraEvents()
    {
        await using HostedRuntimeDriver driver = new(width: 24, height: 5);
        TabSelectRenderable<int> tabs = Attach(driver, count: 10);
        tabs.SelectedIndex = 6;
        int changes = 0;
        tabs.SelectionChanged += (_, _) => changes++;
        await driver.StartAsync();
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual("‹Tab 5   Tab 6   Tab 7 ›", Row(frame, 0));
        Assert.AreEqual(await driver.ReadAsync(() => tabs.SelectedBackgroundColor), frame[8, 0].Background);
        await driver.ResizeAsync(8, 5);
        frame = await SettleAsync(driver);
        Assert.AreEqual("‹Tab 6 ›", Row(frame, 0));
        await driver.ResizeAsync(80, 5);
        frame = await SettleAsync(driver);
        Assert.AreEqual(" Tab 0", frame.GetText(0, 0, 8).TrimEnd());
        Assert.AreEqual(" Tab 9", frame.GetText(72, 0, 8).TrimEnd());
        await driver.DispatchAsync(() => tabs.TabWidth = 40);
        frame = await SettleAsync(driver);
        Assert.AreEqual("‹Tab 5", frame.GetText(0, 0, 40).TrimEnd());
        Assert.AreEqual(" Tab 6", frame.GetText(40, 0, 39).TrimEnd());
        Assert.AreEqual(0, changes);
        await driver.DispatchAsync(() => tabs.Options = Items(2));
        frame = await SettleAsync(driver);
        Assert.AreEqual(1, changes);
        Assert.AreEqual(1, await driver.ReadAsync(() => tabs.SelectedIndex));
        Assert.IsFalse(frame.ToPlainText().Contains("Tab 6"));
        Assert.AreEqual(" ", frame[79, 0].Text);
        await driver.DispatchAsync(() => tabs.Options = []);
        Assert.IsTrue(string.IsNullOrWhiteSpace((await SettleAsync(driver)).ToPlainText()));
    }

    [TestMethod]
    [DataRow(1, "›")]
    [DataRow(2, " ›")]
    [DataRow(3, " …›")]
    [DataRow(7, " Tab 0›")]
    public async Task NarrowWidthsKeepOneActiveTabAndBoundedArrows(int width, string expected)
    {
        await using HostedRuntimeDriver driver = new(width: width, height: 4);
        TabSelectRenderable<int> tabs = Attach(driver);
        await driver.StartAsync();
        Assert.AreEqual(expected, Row(await driver.CaptureAsync(), 0));
        await driver.DispatchAsync(() => tabs.SelectedIndex = 3);
        FrameSnapshot frame = await SettleAsync(driver);
        Assert.AreEqual(width == 1 ? "›" : "‹", frame[0, 0].Text);
        Assert.AreEqual("›", frame[width - 1, 0].Text, "At width 1 the right arrow wins the shared cell");
        await driver.DispatchAsync(() => { tabs.ShowScrollArrows = false; tabs.SelectedIndex = 5; });
        frame = await SettleAsync(driver);
        Assert.IsFalse(Row(frame, 0).Contains('‹') || Row(frame, 0).Contains('›'));
    }

    [TestMethod]
    public async Task PartialUnusedWidthDoesNotDrawAnExtraTab()
    {
        await using HostedRuntimeDriver driver = new(width: 19, height: 4);
        Attach(driver);
        await driver.StartAsync();
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual(" Tab 0   Tab 1    ›", Row(frame, 0));
        Assert.IsFalse(Row(frame, 0).Contains("Tab 2"));
    }

    [TestMethod]
    public async Task UnicodeTruncationUsesCellsAndPreservesWholeGraphemes()
    {
        await using HostedRuntimeDriver driver = new(width: 16, height: 4);
        TabSelectRenderable<int> tabs = Attach(driver, count: 2);
        tabs.Options = [new("界e\u0301👩‍💻Zlong", "界e\u0301👩‍💻Zlong description", 0), new("界面", "", 1)];
        await driver.StartAsync();
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual("界", frame[1, 0].Text);
        Assert.IsTrue(frame[2, 0].IsContinuation);
        Assert.AreEqual("e\u0301", frame[3, 0].Text);
        Assert.AreEqual("👩‍💻", frame[4, 0].Text);
        Assert.IsTrue(frame[5, 0].IsContinuation);
        Assert.AreEqual("…", frame[6, 0].Text);
        Assert.AreEqual(" ", frame[7, 0].Text);
        Assert.AreEqual("界", frame[9, 0].Text);
        Assert.AreEqual("面", frame[11, 0].Text);
        Assert.AreEqual("…", frame[14, 2].Text);
        await driver.DispatchAsync(() => tabs.Options = [new("e\u0301👩‍💻", "short\nnot a second row", 0)]);
        frame = await SettleAsync(driver);
        Assert.AreEqual(" e\u0301👩‍💻", Row(frame, 0));
        Assert.AreEqual(" short", Row(frame, 2));
    }

    [TestMethod]
    [DataRow(WidthMethod.Unicode, " 👩‍💻!")]
    [DataRow(WidthMethod.WcWidth, " …")]
    public async Task FittingUsesTheSessionsNativeWidthMethod(WidthMethod method, string expected)
    {
        using RenderContext scene = new(new NativeSession(5, 4, renderer: new()
        {
            Environment = [new(method == WidthMethod.Unicode ? "OPENTUI_FORCE_UNICODE" : "OPENTUI_FORCE_WCWIDTH", "1")]
        }));
        await using HostedRuntimeDriver driver = new(borrowedScene: scene);
        TabSelectRenderable<int> tabs = Attach(driver, count: 1, tabWidth: 5);
        tabs.Options = [new("\u200B👩‍💻!", "", 0)];
        await driver.StartAsync();
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual(method, frame.WidthMethod);
        Assert.AreEqual(expected, Row(frame, 0));
        Assert.AreEqual(method == WidthMethod.Unicode, frame[2, 0].IsContinuation);
    }

    [TestMethod]
    public async Task OversizedVisibleTabLabelsPaintWithoutChangingTheOriginalOption()
    {
        await using HostedRuntimeDriver driver = new(width: 8, height: 4);
        string ascii = new('A', 65_537);
        string unicode = "界e\u0301👩‍💻" + ascii;
        TabSelectRenderable<int> tabs = Attach(driver, count: 1);
        tabs.Options = [new(ascii, unicode, 1)];
        await driver.StartAsync();
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual(" AAAAA…", Row(frame, 0));
        Assert.AreEqual(" 界e\u0301👩‍💻…", Row(frame, 2));
        Assert.IsTrue(frame[2, 2].IsContinuation);
        Assert.IsTrue(frame[5, 2].IsContinuation);
        Assert.AreSame(ascii, tabs.SelectedOption!.Name);
        Assert.AreSame(unicode, tabs.SelectedOption.Description);

        // The base of é fits the remaining byte budget, but the complete grapheme does not.
        string cut = new string('\u200B', 21_844) + "e\u0301XY";
        await driver.DispatchAsync(() => tabs.Options = [new(cut, "short\n" + ascii, 2)]);
        frame = await SettleAsync(driver);
        Assert.AreEqual(" …", Row(frame, 0));
        Assert.AreEqual(" short", Row(frame, 2));
        Assert.AreSame(cut, tabs.SelectedOption!.Name);
    }

    [TestMethod]
    public async Task WhollyClippedTabLabelDoesNotChangeTheRecordingUntilRevealed()
    {
        await using HostedRuntimeDriver driver = new(width: 24, height: 5);
        RenderContext scene = driver.Host.Context;
        BoxRenderable clip = new(scene) { Layout = new() { Width = 12, Height = 4, Overflow = Overflow.Hidden } };
        TabSelectRenderable<int> tabs = new(scene)
        {
            TabWidth = 8, Layout = new() { Width = 24 }, ShowDescription = false,
            Options = [new("First", "", 0), new("Second", "", 1), new("Third", "", 2)]
        };
        clip.Add(tabs);
        scene.Root.Add(clip);
        await driver.StartAsync();
        FrameSnapshot first = await driver.CaptureAsync();
        Assert.AreEqual(" First   Sec", Row(first, 0));
        var before = scene.Session.GetSceneStats();

        string label = new('Z', 65_537);
        await driver.DispatchAsync(() => tabs.Options = [tabs.Options[0], tabs.Options[1], new(label, "", 2)]);
        FrameSnapshot unchanged = await SettleAsync(driver);
        var retained = scene.Session.GetSceneStats();
        Assert.AreEqual(first.ToPlainText(), unchanged.ToPlainText());
        Assert.IsTrue(retained.work_frame_id > before.work_frame_id);
        Assert.AreEqual(0u, retained.full_path_reasons);
        Assert.AreEqual(0u, retained.damage_rows);
        Assert.IsNull(scene.HitTest(new CellPoint(17, 0)));

        await driver.DispatchAsync(() => clip.Layout = clip.Layout with { Width = 24 });
        Assert.AreEqual(" First   Second  ZZZZZ…", Row(await SettleAsync(driver), 0));
        Assert.AreSame(tabs, scene.HitTest(new CellPoint(17, 0)));
        Assert.AreSame(label, tabs.Options[2].Name);
    }

    [TestMethod]
    [DataRow("ab\u200Bcdef", "abcdef")]
    [DataRow("ab\u2060cdef", "abcdef")]
    [DataRow("\u0301abcdef", "abcdef")]
    [DataRow("abcdef\u200B", "abcdef")]
    [DataRow("\u200Babcdef", "abcdef")]
    [DataRow("\u200B\u2060\u0301", "")]
    public async Task ZeroColumnClustersCannotCorruptLabelsOrAdjacentSlots(string name, string visible)
    {
        await using HostedRuntimeDriver driver = new(width: 24, height: 5);
        TabSelectRenderable<int> tabs = Attach(driver, count: 2);
        tabs.Options = [new(name, name, 0), new("SECOND", "", 1)];
        await driver.StartAsync();
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual(visible.Length == 0 ? "         SECOND" : " abcdef  SECOND", Row(frame, 0));
        Assert.AreEqual((" " + visible).TrimEnd(), Row(frame, 2));
        Assert.AreEqual(" ", frame[7, 0].Text, "Name stays inside its six-cell text slot");
        Assert.AreEqual(" ", frame[8, 0].Text, "The next tab's margin is untouched");
        Assert.AreEqual(" ", frame[23, 2].Text, "Description retains its right margin");
        Assert.AreEqual(name, await driver.ReadAsync(() => tabs.SelectedOption!.Name),
            "Rendering must not mutate the application's option");
    }

    [TestMethod]
    public async Task ParentPaddingAncestorClipOpacityAndOffscreenOriginsUseNativeGeometry()
    {
        await using HostedRuntimeDriver driver = new(width: 24, height: 7);
        BoxRenderable clip = new(driver.Host.Context)
        {
            BackgroundColor = Color.Rgb(100, 0, 0),
            Layout = new() { Width = 12, Height = 5, Overflow = Overflow.Hidden, Padding = new() { Left = 2, Top = 1 } }
        };
        TabSelectRenderable<int> tabs = new(driver.Host.Context)
        {
            Options = Items(4), TabWidth = 8, BackgroundColor = Color.Rgb(100, 0, 0),
            Layout = new() { Width = 22, Height = 4 }
        };
        clip.Add(tabs);
        driver.Host.Root.Add(clip);
        await driver.StartAsync();
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual("   Tab 0   T", Row(frame, 1));
        Assert.AreEqual("", frame.GetText(12, 1, 12).TrimEnd());
        Assert.AreEqual(Color.Rgb(100, 0, 0), frame[0, 0].Background);
        Color selected = tabs.SelectedBackgroundColor;
        Assert.AreEqual(selected, frame[2, 1].Background);
        await driver.DispatchAsync(() => clip.Opacity = 0.5f);
        frame = await SettleAsync(driver);
        Assert.AreNotEqual(Color.Rgb(100, 0, 0), frame[0, 0].Background);
        Assert.AreNotEqual(Color.Black, frame[0, 0].Background);
        Assert.AreNotEqual(selected, frame[2, 1].Background, "Native slot opacity applies to the selected fill");
        await driver.DispatchAsync(() => tabs.Layout = new()
        {
            Position = PositionType.Absolute, Inset = new() { Left = -3, Top = -1 }, Width = 24, Height = 3
        });
        frame = await SettleAsync(driver); // No unsigned-coordinate exception.
        Assert.IsFalse(Row(frame, 0).Contains("Tab 0"));
        Assert.AreEqual(Color.Black, frame[12, 0].Background);
        await driver.DispatchAsync(() =>
        {
            tabs.TabWidth = 100_000_000;
            tabs.Layout = new() { Width = tabs.TabWidth, Height = 3 };
        });
        frame = await SettleAsync(driver);
        Assert.AreEqual("  ▬▬▬▬▬▬▬▬▬▬", Row(frame, 2), "A huge logical underline records only the native viewport's visible pattern");
        await driver.DispatchAsync(() => tabs.Layout = tabs.Layout with { Width = 0, Height = 0 });
        Assert.IsTrue(string.IsNullOrWhiteSpace((await SettleAsync(driver)).ToPlainText()));
    }

    [TestMethod]
    public async Task PortedDemoKeysAndApplicationOwnedContentKeepSelectionSeparateFromActivation()
    {
        await using HostedRuntimeDriver driver = new(width: 40, height: 10);
        TabSelectRenderable<int> tabs = Attach(driver);
        TextRenderable panel = new(driver.Host.Context) { Content = "Page 0" };
        driver.Host.Root.Add(panel);
        List<string> events = [];
        tabs.SelectionChanged += (_, change) => { panel.Content = $"Page {change.Option!.Value}"; events.Add($"highlight:{change.Index}"); };
        tabs.ItemSelected += (_, item) => { Assert.AreEqual($"Page {item.Option.Value}", panel.Content); events.Add($"activate:{item.Index}"); };
        driver.Host.KeyDown += (_, key) =>
        {
            switch (key.Key)
            {
                case "f": if (tabs.Focused) tabs.Blur(); else tabs.Focus(); break;
                case "u": tabs.ShowUnderline = !tabs.ShowUnderline; break;
                case "p": tabs.ShowDescription = !tabs.ShowDescription; break;
                case "s": tabs.ShowScrollArrows = !tabs.ShowScrollArrows; break;
                case "w": tabs.WrapSelection = !tabs.WrapSelection; break;
            }
        };
        await driver.StartAsync();
        await driver.DispatchAsync(tabs.Focus);
        await driver.InputAsync("]]\rf]f[\r"); // A blurred strip ignores ].
        await driver.InputAsync("upsw[["); // Compact; wrap left from zero to the final tab.
        FrameSnapshot frame = await SettleAsync(driver);
        Assert.AreEqual("Page 5", Row(frame, 1)); // Panel follows intrinsic strip height in the same Yoga tree.
        Assert.IsFalse(frame.ToPlainText().Contains('▬'));
        Assert.IsFalse(Row(frame, 0).Contains('‹') || Row(frame, 0).Contains('›'));
        CollectionAssert.AreEqual(new[] { "highlight:1", "highlight:2", "activate:2", "highlight:1", "activate:1", "highlight:0", "highlight:5" }, events);
        await driver.InputAsync("\r");
        Assert.AreEqual("activate:5", events[^1]);
    }
}
