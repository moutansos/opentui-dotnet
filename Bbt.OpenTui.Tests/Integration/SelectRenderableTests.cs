using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Tests.Harness;

namespace Bbt.OpenTui.Tests.Integration;

/// <summary>Observable SelectRenderable behavior on the production host: raw terminal bytes through the decoder,
/// focus routing, native layout and painting, captured from committed frames.</summary>
[TestClass]
public sealed class SelectRenderableTests
{
    private static readonly Color Red = Color.Rgb(90, 0, 0), Green = Color.Rgb(0, 90, 0);

    private static SelectOption<string>[] Sample() =>
    [
        new("Option 1", "First option", "one"),
        new("Option 2", "Second option", "two"),
        new("Option 3", "Third option", "three"),
        new("Option 4", "Fourth option", "four"),
        new("Option 5", "Fifth option", "five"),
    ];

    private static SelectOption<int>[] Items(int count) =>
        Enumerable.Range(0, count).Select(index => new SelectOption<int>($"Item {index}", "", index)).ToArray();

    private static SelectRenderable<T> Attach<T>(HostedRuntimeDriver driver, SelectOption<T>[] options, int width, int height)
    {
        SelectRenderable<T> select = new(driver.Host.Context, "select")
        {
            Options = options,
            Layout = new() { Width = width, Height = height }
        };
        driver.Host.Root.Add(select);
        return select;
    }

    private static async Task<FrameSnapshot> SettleAsync(HostedRuntimeDriver driver)
    {
        await driver.RunUntilIdleAsync();
        return await driver.CaptureAsync();
    }

    private static string Row(FrameSnapshot frame, int y) => frame.GetText(0, y, frame.Width).TrimEnd();

    [TestMethod]
    public void DefaultsFollowUpstream()
    {
        using RenderContext context = new();
        SelectOption<string>[] options = Sample();
        SelectRenderable<string> select = new(context) { Options = options };

        Assert.AreEqual(0, select.SelectedIndex);
        Assert.AreEqual(options[0], select.SelectedOption);
        Assert.IsTrue(select.Focusable);
        Assert.IsFalse(select.ShowScrollIndicator);
        Assert.IsTrue(select.ShowDescription);
        Assert.IsTrue(select.ShowSelectionIndicator);
        Assert.IsFalse(select.WrapSelection);
        Assert.AreEqual(0, select.ItemSpacing);
        Assert.AreEqual(5, select.FastScrollStep);
        Assert.AreEqual(Color.Transparent, select.BackgroundColor);
        Assert.AreEqual(Color.Rgb(0x1a, 0x1a, 0x1a), select.FocusedBackgroundColor);
        Assert.AreEqual(Color.Rgb(0x33, 0x44, 0x55), select.SelectedBackgroundColor);
        Assert.AreEqual(Color.Rgb(0xff, 0xff, 0x00), select.SelectedTextColor);
        CollectionAssert.AreEqual(SelectRenderable.DefaultKeyBindings.ToArray(), select.KeyMap.Bindings.ToArray());
        Assert.ThrowsExactly<InvalidOperationException>(() => select.Add(new Renderable(context)));

        SelectRenderable<string> empty = new(context);
        Assert.AreEqual(0, empty.Options.Count);
        Assert.AreEqual(0, empty.SelectedIndex);
        Assert.IsNull(empty.SelectedOption);
    }

    [TestMethod]
    public void IndexAssignmentClampsToTheOptionsPresent()
    {
        using RenderContext context = new();
        SelectRenderable<string> select = new(context) { Options = Sample(), SelectedIndex = 10 };
        Assert.AreEqual(4, select.SelectedIndex);
        select.SelectedIndex = -3;
        Assert.AreEqual(0, select.SelectedIndex);

        // Initializers run in order: an index assigned before any options clamps to zero.
        SelectRenderable<string> early = new(context) { SelectedIndex = 2, Options = Sample() };
        Assert.AreEqual(0, early.SelectedIndex);

        List<SelectOption<string>> source = [.. Sample()];
        select.Options = source;
        source.Clear();
        Assert.AreEqual(5, select.Options.Count, "Options are an owned copy");
        Assert.ThrowsExactly<NotSupportedException>(() => ((IList<SelectOption<string>>)select.Options).Add(Sample()[0]));
        Assert.ThrowsExactly<ArgumentException>(() => select.Options = [null!]);
        Assert.ThrowsExactly<ArgumentNullException>(() => new SelectOption<int>(null!, "", 0));
        Assert.ThrowsExactly<ArgumentNullException>(() => Sample()[0] with { Description = null! });
        Assert.ThrowsExactly<ArgumentNullException>(() => Sample()[0] with { Name = null! });
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => select.FastScrollStep = 0);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => select.ItemSpacing = -1);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => select.MoveDown(-1));
    }

    [TestMethod]
    public async Task KeyboardNavigationUsesTheProductionDecoderAndFocusRouting()
    {
        await using HostedRuntimeDriver driver = new(width: 24, height: 12);
        SelectRenderable<string> select = Attach(driver, Sample(), 24, 10);
        select.FastScrollStep = 3;
        List<string> events = [];
        select.SelectionChanged += (_, change) => events.Add($"changed:{change.PreviousIndex}->{change.Index}:{change.Option?.Value}");
        select.ItemSelected += (_, item) => events.Add($"activated:{item.Index}:{item.Option.Value}");
        await driver.StartAsync();

        await driver.InputAsync("\x1b[B"); // Not focused yet: nothing receives the key.
        await driver.DispatchAsync(select.Focus);
        await driver.InputAsync("\x1b[B");      // Down
        await driver.InputAsync("j");
        await driver.InputAsync("\x1b[A");      // Up
        await driver.InputAsync("k");
        await driver.InputAsync("\x1b[1;2B");   // Shift+Down
        await driver.InputAsync("\x1b[1;2B");   // Clamps on the last option.
        await driver.InputAsync("\x1b[1;2A");   // Shift+Up
        await driver.InputAsync("a");           // Unbound.
        await driver.InputAsync("\r");          // Enter
        await driver.InputAsync("\n");          // Linefeed
        await driver.InputAsync(new KeyEventArgs("kpenter")); // Keypad Enter through the default aliases.
        await driver.InputAsync(new KeyEventArgs("kpdown"));

        CollectionAssert.AreEqual(new[]
        {
            "changed:0->1:two", "changed:1->2:three", "changed:2->1:two", "changed:1->0:one",
            "changed:0->3:four", "changed:3->4:five", "changed:4->1:two",
            "activated:1:two", "activated:1:two", "activated:1:two",
            "changed:1->2:three",
        }, events, "actual: " + string.Join(", ", events));
    }

    [TestMethod]
    public async Task KeyRepeatsNavigateButReleasesDoNot()
    {
        await using HostedRuntimeDriver driver = new(width: 24, height: 12);
        SelectRenderable<string> select = Attach(driver, Sample(), 24, 10);
        await driver.StartAsync();
        await driver.DispatchAsync(select.Focus);

        await driver.InputAsync(new KeyEventArgs("down", kind: KeyEventKind.Repeat));
        await driver.InputAsync(new KeyEventArgs("down", kind: KeyEventKind.Repeat));
        await driver.InputAsync(new KeyEventArgs("down", kind: KeyEventKind.Release));

        Assert.AreEqual(2, await driver.ReadAsync(() => select.SelectedIndex));
    }

    [TestMethod]
    public void SelectionAndActivationAreSeparateTypedEvents()
    {
        using RenderContext context = new();
        SelectRenderable<int> select = new(context) { Options = Items(5) };
        List<string> events = [];
        select.SelectionChanged += (sender, change) =>
        {
            Assert.AreSame(select, sender);
            Assert.IsTrue(context.ResourceContext.CheckAccess(), "Setup mutations notify on the owner");
            Assert.AreEqual(change.Index, select.SelectedIndex, "Raised after the index is stored");
            events.Add($"changed:{change.PreviousIndex}->{change.Index}:{change.Option?.Value}");
        };
        select.ItemSelected += (_, item) => events.Add($"activated:{item.Index}:{item.Option.Value + 100}");

        select.SelectedIndex = 3;
        select.SelectedIndex = 3;   // Same index: no event.
        select.SelectCurrent();     // Activation leaves the selection alone.
        select.MoveDown(10);
        select.MoveDown();          // Blocked at the end: no event.
        select.MoveUp(10);
        select.MoveUp();            // Blocked at the start: no event.
        select.MoveDown(0);

        CollectionAssert.AreEqual(new[] { "changed:0->3:3", "activated:3:103", "changed:3->4:4", "changed:4->0:0" }, events,
            "actual: " + string.Join(", ", events));

        SelectRenderable<int> empty = new(context);
        empty.ItemSelected += (_, _) => Assert.Fail("No option to activate");
        empty.SelectionChanged += (_, _) => Assert.Fail("Nothing can change");
        empty.SelectCurrent();
        empty.MoveDown();
        empty.MoveUp();
        Assert.AreEqual(0, empty.SelectedIndex);
    }

    [TestMethod]
    public void WrappingJumpsToTheOppositeEndLikeUpstream()
    {
        using RenderContext context = new();
        SelectRenderable<int> select = new(context) { Options = Items(5), WrapSelection = true };

        select.MoveUp();
        Assert.AreEqual(4, select.SelectedIndex);
        select.MoveDown();
        Assert.AreEqual(0, select.SelectedIndex);
        select.SelectedIndex = 3;
        select.MoveDown(3);
        Assert.AreEqual(0, select.SelectedIndex, "Overshooting jumps to the first option rather than wrapping modulo");
        select.SelectedIndex = 1;
        select.MoveUp(3);
        Assert.AreEqual(4, select.SelectedIndex);

        select.Options = Items(1);
        select.MoveDown();
        select.MoveUp();
        Assert.AreEqual(0, select.SelectedIndex);
    }

    [TestMethod]
    public async Task HandlersInterceptTheDefaultIndependentlyOfPropagation()
    {
        await using HostedRuntimeDriver driver = new(width: 24, height: 12);
        SelectRenderable<string> select = Attach(driver, Sample(), 24, 10);
        List<string> calls = [];
        int activations = 0;
        driver.Host.KeyDown += (_, key) =>
        {
            if (key.Key == "enter") key.StopPropagation();  // The select never sees Enter.
            else if (key.Key == "j") key.PreventDefault();  // The select's listeners run; its navigation does not.
        };
        select.KeyDown += (_, key) =>
        {
            calls.Add(key.Key);
            if (key.Key == "down") key.PreventDefault();
        };
        select.ItemSelected += (_, _) => activations++;
        await driver.StartAsync();
        await driver.DispatchAsync(select.Focus);

        await driver.InputAsync("\r");
        await driver.InputAsync("j");
        await driver.InputAsync("\x1b[B");
        await driver.InputAsync("k");     // Not intercepted, but already on the first option.
        await driver.InputAsync("\n");    // Linefeed is not intercepted.

        CollectionAssert.AreEqual(new[] { "j", "down", "k", "linefeed" }, calls);
        Assert.AreEqual(0, await driver.ReadAsync(() => select.SelectedIndex));
        Assert.AreEqual(1, activations);
    }

    [TestMethod]
    public async Task AKeyThatMovesFocusIsNotReusedByTheNextSelect()
    {
        await using HostedRuntimeDriver driver = new(width: 24, height: 12);
        SelectRenderable<string> first = Attach(driver, Sample(), 24, 5);
        SelectRenderable<string> second = Attach<string>(driver, [new("A", "A", "a"), new("B", "B", "b")], 24, 5);
        int firstSelections = 0, secondSelections = 0;
        first.ItemSelected += (_, _) =>
        {
            firstSelections++;
            second.Focus();
        };
        second.ItemSelected += (_, _) => secondSelections++;
        await driver.StartAsync();
        await driver.DispatchAsync(first.Focus);

        await driver.InputAsync("\r");
        await driver.InputAsync("\x1b[B");

        Assert.AreEqual(1, firstSelections);
        Assert.AreEqual(0, secondSelections);
        Assert.IsTrue(await driver.ReadAsync(() => second.Focused));
        Assert.AreEqual(0, await driver.ReadAsync(() => first.SelectedIndex), "The blurred select ignores later keys");
        Assert.AreEqual(1, await driver.ReadAsync(() => second.SelectedIndex));
    }

    [TestMethod]
    public async Task CustomBindingsAndAliasesMergeWithDefaults()
    {
        await using HostedRuntimeDriver driver = new(width: 24, height: 12);
        SelectRenderable<int> select = Attach(driver, Items(12), 24, 10);
        select.FastScrollStep = 2;
        select.KeyBindings =
        [
            new("h", SelectAction.MoveUp),
            new("l", SelectAction.MoveDown),
            new("k", SelectAction.MoveDown),                          // Overrides the default k.
            new("down", KeyModifiers.Control, SelectAction.MoveDownFast),
            new("p", KeyModifiers.Control, SelectAction.MoveUp),
        ];
        select.KeyAliasMap = new Dictionary<string, string> { ["s"] = "down" };
        await driver.StartAsync();
        await driver.DispatchAsync(select.Focus);

        async Task<int> Press(string bytes)
        {
            await driver.InputAsync(bytes);
            return await driver.ReadAsync(() => select.SelectedIndex);
        }

        Assert.AreEqual(1, await Press("l"));
        Assert.AreEqual(2, await Press("k"));
        Assert.AreEqual(1, await Press("h"));
        Assert.AreEqual(2, await Press("\x1b[B"), "Defaults for other chords remain");
        Assert.AreEqual(4, await Press("\x1b[1;5B"), "Ctrl+Down");
        Assert.AreEqual(3, await Press("\x10"), "Ctrl+P");
        Assert.AreEqual(4, await Press("s"), "Alias of down");
        Assert.AreEqual(5, await Press("j"));

        await driver.DispatchAsync(() => select.KeyBindings = [new("x", SelectAction.MoveDown)]);
        Assert.AreEqual(6, await Press("x"));
        Assert.AreEqual(6, await Press("l"), "Replaced custom bindings no longer apply");
        Assert.AreEqual(5, await Press("k"), "The default k returns");
        Assert.AreEqual("down", await driver.ReadAsync(() => select.KeyMap.Canonical("s")));
    }

    [TestMethod]
    public async Task PaintsIndicatorDescriptionsAndFocusStyles()
    {
        await using HostedRuntimeDriver driver = new(width: 20, height: 6);
        SelectRenderable<string> select = Attach(driver, Sample(), 20, 5);
        select.BackgroundColor = Red;
        select.FocusedBackgroundColor = Green;
        (Color selectedBackground, Color selectedText, Color selectedDescription, Color text, Color description) =
            (select.SelectedBackgroundColor, select.SelectedTextColor, select.SelectedDescriptionColor, select.TextColor, select.DescriptionColor);
        await driver.StartAsync();

        FrameSnapshot blurred = await driver.CaptureAsync();
        Assert.AreEqual(" ▶ Option 1", Row(blurred, 0));
        Assert.AreEqual("   First option", Row(blurred, 1));
        Assert.AreEqual("   Option 2", Row(blurred, 2));
        Assert.AreEqual("   Second option", Row(blurred, 3));
        Assert.AreEqual("", Row(blurred, 4), "A partial third option is not drawn");
        Assert.AreEqual(selectedBackground, blurred[19, 0].Background);
        Assert.AreEqual(selectedText, blurred[3, 0].Foreground);
        Assert.AreEqual(selectedDescription, blurred[3, 1].Foreground);
        Assert.AreEqual(text, blurred[3, 2].Foreground);
        Assert.AreEqual(description, blurred[3, 3].Foreground);
        Assert.AreEqual(Red, blurred[19, 2].Background);
        Assert.AreEqual(Red, blurred[0, 4].Background);
        Assert.AreEqual(Color.Black, blurred[0, 5].Background, "Unpainted cells keep the native frame background");

        await driver.DispatchAsync(() =>
        {
            select.FocusedTextColor = Color.Rgb(1, 2, 3);
            select.Focus();
        });
        FrameSnapshot focused = await SettleAsync(driver);
        Assert.AreEqual(Green, focused[19, 2].Background);
        Assert.AreEqual(Color.Rgb(1, 2, 3), focused[3, 2].Foreground);

        await driver.DispatchAsync(select.Blur);
        Assert.AreEqual(Red, (await SettleAsync(driver))[19, 2].Background, "Blur repaints the unfocused style");

        await driver.DispatchAsync(() =>
        {
            select.ShowSelectionIndicator = false;
            select.ShowDescription = false;
            select.ItemSpacing = 1;
        });
        FrameSnapshot compact = await SettleAsync(driver);
        Assert.AreEqual(" Option 1", Row(compact, 0), "The indicator gutter is reclaimed");
        Assert.AreEqual("", Row(compact, 1));
        Assert.AreEqual(" Option 2", Row(compact, 2));
        Assert.AreEqual(Red, compact[0, 1].Background, "Spacing lines are not part of the selected highlight");
    }

    [TestMethod]
    public async Task NativeParentPaddingPlacesWideText()
    {
        await using HostedRuntimeDriver driver = new(width: 20, height: 6);
        BoxRenderable padded = new(driver.Host.Context)
        {
            BackgroundColor = Red,
            Layout = new() { Width = 20, Height = 5, Padding = new() { Left = LayoutValue.Percent(10), Top = 1 } }
        };
        SelectRenderable<string> select = new(driver.Host.Context)
        {
            Options = [new("界面 e\u0301", "説明", "wide")],
            Layout = new() { FlexGrow = 1 }
        };
        padded.Add(select);
        driver.Host.Root.Add(padded);
        await driver.StartAsync();

        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual("", Row(frame, 0));
        Assert.AreEqual(Red, frame[0, 0].Background, "The parent paints the padding");
        Assert.AreEqual("▶", frame[3, 1].Text);
        Assert.AreEqual("界", frame[5, 1].Text);
        Assert.IsTrue(frame[6, 1].IsContinuation);
        Assert.AreEqual("面", frame[7, 1].Text);
        Assert.AreEqual("e\u0301", frame[10, 1].Text);
        Assert.AreEqual("説", frame[5, 2].Text);
    }

    [TestMethod]
    public async Task RecordedFittingKeepsWideTextOffTheThumbAndOutOfAncestorClip()
    {
        await using HostedRuntimeDriver driver = new(width: 14, height: 5);
        Renderable clip = new(driver.Host.Context) { Layout = new() { Width = 8, Height = 3, Overflow = Overflow.Hidden } };
        SelectRenderable<int> select = new(driver.Host.Context)
        {
            Options = [new("\u200Babcde界", "", 0), new("ab\u2060cde界", "", 1), new("Third", "", 2), new("Hidden", "", 3)],
            ShowDescription = false, ShowSelectionIndicator = false, ShowScrollIndicator = true,
            Layout = new() { Width = 8, Height = 3 }
        };
        clip.Add(select);
        driver.Host.Root.Add(clip);
        await driver.StartAsync();
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual(" abcde界", Row(frame, 0));
        Assert.IsTrue(frame[7, 0].IsContinuation, "The wide glyph fits exactly on the first row");
        Assert.AreEqual(" abcde █", Row(frame, 1));
        Assert.IsFalse(frame[7, 1].IsContinuation, "A wide glyph cannot share the thumb cell");
        await driver.DispatchAsync(() => clip.Layout = clip.Layout with { Width = 7 });
        frame = await SettleAsync(driver);
        Assert.AreEqual(" abcde", Row(frame, 0), "Native clipping drops the entire glyph at the ancestor edge");
        Assert.IsFalse(frame[7, 0].IsContinuation);
        Assert.AreEqual(" abcde", Row(frame, 1));
    }

    [TestMethod]
    public async Task TallClippedSelectRecordsOnlyThePreparedViewportRows()
    {
        await using HostedRuntimeDriver driver = new(width: 12, height: 5);
        RenderContext scene = driver.Host.Context;
        BoxRenderable clip = new(scene) { Layout = new() { Width = 12, Height = 5, Overflow = Overflow.Hidden } };
        const int count = 1050;
        string label = new('A', 65_536);
        SelectRenderable<int> list = new(scene)
        {
            Layout = new() { Width = 12, Height = count, FlexShrink = 0, Position = PositionType.Absolute, Inset = new() { Top = -44 } },
            ShowDescription = false, ShowSelectionIndicator = false,
            Options = Enumerable.Range(0, count).Select(index => new SelectOption<int>(label, "", index)).ToArray()
        };
        list.SelectedIndex = 44;
        clip.Add(list);
        scene.Root.Add(clip);
        await driver.StartAsync();
        FrameSnapshot first = await driver.CaptureAsync();
        Assert.AreEqual(" AAAAAAAAAAA", Row(first, 0));
        Assert.AreEqual(" AAAAAAAAAAA", Row(first, 4));
        Assert.AreEqual(list.SelectedBackgroundColor, first[0, 0].Background);
        Assert.AreSame(list, scene.HitTest(new CellPoint(3, 4)));
        Assert.AreEqual(44, list.SelectedIndex);

        await driver.DispatchAsync(() =>
        {
            var replacement = list.Options.ToArray();
            replacement[^1] = new(new string('B', 65_537), "", count - 1);
            list.Options = replacement;
        });
        FrameSnapshot unchanged = await SettleAsync(driver);
        Assert.AreEqual(first.ToPlainText(), unchanged.ToPlainText());
        Assert.AreEqual(0u, scene.Session.GetSceneStats().damage_rows);
        Assert.AreEqual(65_537, list.Options[^1].Name.Length);
    }

    [TestMethod]
    [DataRow(0, 1)]
    [DataRow(2, 1)]
    [DataRow(7, 2)]
    [DataRow(12, 3)]
    [DataRow(17, 4)]
    [DataRow(19, 4)]
    public async Task ScrollIndicatorTracksTheVisibleWindow(int selectedIndex, int expectedRow)
    {
        await using HostedRuntimeDriver driver = new(width: 20, height: 5);
        SelectRenderable<int> select = Attach(driver, Items(20), 20, 5);
        select.ShowScrollIndicator = true;
        select.ShowDescription = false;
        await driver.StartAsync();

        await driver.DispatchAsync(() => select.SelectedIndex = selectedIndex);
        FrameSnapshot frame = await SettleAsync(driver);

        int[] rows = Enumerable.Range(0, frame.Height).Where(y => frame[19, y].Text == "█").ToArray();
        CollectionAssert.AreEqual(new[] { expectedRow }, rows);
        Assert.IsTrue(frame.ToPlainText().Contains($"▶ Item {selectedIndex}"));
    }

    [TestMethod]
    public async Task AnInitialOffscreenSelectionIsScrolledIntoView()
    {
        await using HostedRuntimeDriver driver = new(width: 20, height: 5);
        SelectRenderable<int> select = new(driver.Host.Context)
        {
            Options = Items(20),
            SelectedIndex = 12,
            ShowDescription = false,
            ShowScrollIndicator = true,
            Layout = new() { Width = 20, Height = 5 }
        };
        driver.Host.Root.Add(select);
        await driver.StartAsync();

        FrameSnapshot frame = await driver.CaptureAsync();
        CollectionAssert.AreEqual(new[] { "   Item 10", " ▶ Item 12", "   Item 14" }, new[] { Row(frame, 0), Row(frame, 2), Row(frame, 4) });
        Assert.AreEqual("█", frame[19, 3].Text);
    }

    [TestMethod]
    public async Task SmallHeightsKeepTheSelectedOptionVisible()
    {
        await using HostedRuntimeDriver driver = new(width: 20, height: 4);
        SelectRenderable<int> select = Attach(driver, Items(4), 20, 1);
        select.ShowScrollIndicator = true;
        await driver.StartAsync();

        // One line cannot hold a name and its description; the name is shown and the rest is clipped.
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual(" ▶ Item 0", Text(frame, 0));
        Assert.AreEqual("█", frame[19, 0].Text, "A one-line track is that line");
        Assert.AreEqual("", Row(frame, 1));

        await driver.DispatchAsync(select.Focus);
        await driver.InputAsync("\x1b[B");
        frame = await SettleAsync(driver);
        Assert.AreEqual(" ▶ Item 1", Text(frame, 0));

        // A two-line track splits the window positions evenly between its lines.
        await driver.DispatchAsync(() => select.Layout = select.Layout with { Height = 2 });
        frame = await SettleAsync(driver);
        Assert.AreEqual(" ▶ Item 1", Text(frame, 0));
        Assert.AreEqual("█", frame[19, 0].Text);
        await driver.InputAsync("\x1b[B");
        frame = await SettleAsync(driver);
        Assert.AreEqual(" ▶ Item 2", Text(frame, 0));
        Assert.AreEqual("█", frame[19, 1].Text);

        await driver.InputAsync("\x1b[B");
        frame = await SettleAsync(driver);
        Assert.AreEqual(" ▶ Item 3", Text(frame, 0));
        Assert.AreEqual("█", frame[19, 1].Text);

        await driver.DispatchAsync(() => select.Layout = select.Layout with { Height = 3 });
        await driver.InputAsync("\x1b[A");
        frame = await SettleAsync(driver);
        CollectionAssert.AreEqual(new[] { " ▶ Item 2", "", "" }, Enumerable.Range(0, 3).Select(y => Text(frame, y)).ToArray());
        Assert.AreEqual("█", frame[19, 1].Text, "Taller tracks leave the first line free, as upstream does");

        static string Text(FrameSnapshot frame, int y) => frame.GetText(0, y, 19).TrimEnd();
    }

    [TestMethod]
    public async Task ResizingRecentersTheWindowWithoutSelectionEvents()
    {
        await using HostedRuntimeDriver driver = new(width: 20, height: 10);
        SelectRenderable<int> select = new(driver.Host.Context)
        {
            Options = Items(10),
            SelectedIndex = 6,
            ShowDescription = false,
            Layout = new() { Height = LayoutValue.Percent(100) }
        };
        int changes = 0;
        select.SelectionChanged += (_, _) => changes++;
        driver.Host.Root.Add(select);
        await driver.StartAsync();
        Assert.AreEqual("   Item 0", Row(await driver.CaptureAsync(), 0));

        await driver.ResizeAsync(20, 3);
        FrameSnapshot frame = await SettleAsync(driver);
        CollectionAssert.AreEqual(new[] { "   Item 5", " ▶ Item 6", "   Item 7" }, Enumerable.Range(0, 3).Select(y => Row(frame, y)).ToArray());

        await driver.ResizeAsync(20, 10);
        Assert.AreEqual("   Item 0", Row(await SettleAsync(driver), 0));
        Assert.AreEqual(0, changes);
        Assert.AreEqual(6, await driver.ReadAsync(() => select.SelectedIndex));
    }

    [TestMethod]
    public async Task ReplacingOptionsClampsTheIndexAndRedraws()
    {
        await using HostedRuntimeDriver driver = new(width: 24, height: 6);
        SelectRenderable<string> select = Attach(driver, Sample(), 24, 6);
        List<string> events = [];
        select.SelectionChanged += (_, change) => events.Add($"{change.PreviousIndex}->{change.Index}:{change.Option?.Name ?? "none"}");
        await driver.StartAsync();
        await driver.DispatchAsync(() => select.SelectedIndex = 2);

        await driver.DispatchAsync(() => select.Options = [.. Sample(), new("Option 6", "Sixth option", "six")]);
        Assert.AreEqual(2, await driver.ReadAsync(() => select.SelectedIndex), "A still-valid index is kept");

        await driver.DispatchAsync(() => select.Options = [new("New 1", "New first", "n1"), new("New 2", "New second", "n2")]);
        FrameSnapshot frame = await SettleAsync(driver);
        Assert.AreEqual("New 2", await driver.ReadAsync(() => select.SelectedOption?.Name));
        Assert.AreEqual(" ▶ New 2", Row(frame, 2));

        await driver.DispatchAsync(() => select.Options = []);
        frame = await SettleAsync(driver);
        Assert.IsFalse(frame.ToPlainText().Contains("New"), frame.ToPlainText());
        Assert.IsNull(await driver.ReadAsync(() => select.SelectedOption));

        await driver.DispatchAsync(() => select.Options = Sample());
        Assert.AreEqual("Option 1", await driver.ReadAsync(() => select.SelectedOption?.Name));
        await driver.DispatchAsync(() => select.Options = Sample()); // Equal records at the same index: no change.
        await driver.DispatchAsync(() => select.Options = [new("Renamed", "Same index", "r"), .. Sample()]);
        CollectionAssert.AreEqual(new[]
        {
            "0->2:Option 3", "2->1:New 2", "1->0:none",
            "0->0:Option 1", "0->0:Renamed", // The index stayed at 0, but the selected option changed.
        }, events, "actual: " + string.Join(", ", events));
    }

    [TestMethod]
    public void DisposingTheSelectInAHandlerEndsDelivery()
    {
        using RenderContext context = new();
        SelectRenderable<int> select = new(context) { Options = Items(3) };
        context.Root.Add(select);
        int later = 0;
        select.SelectionChanged += (_, _) => select.Dispose();
        select.SelectionChanged += (_, _) => later++;

        select.MoveDown();

        Assert.IsTrue(select.IsDisposed);
        Assert.AreEqual(0, later);
        Assert.ThrowsExactly<ObjectDisposedException>(() => select.MoveDown());
    }

    [TestMethod]
    public async Task OffscreenOriginsUseNativeSignedClipping()
    {
        await using HostedRuntimeDriver driver = new(width: 20, height: 4);
        SelectRenderable<string> select = new(driver.Host.Context)
        {
            Options = Sample(),
            BackgroundColor = Red,
            Layout = new() { Position = PositionType.Absolute, Inset = new() { Left = 0, Top = -1 }, Width = 20, Height = 4 }
        };
        driver.Host.Root.Add(select);
        await driver.StartAsync();

        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual("   First option", Row(frame, 0), "The name row above the frame is omitted");
        Assert.AreEqual("   Option 2", Row(frame, 1));

        await driver.DispatchAsync(() => select.Layout = select.Layout with { Inset = new() { Left = -4, Top = 0 } });
        frame = await SettleAsync(driver);
        Assert.AreEqual(Red, frame[0, 2].Background, "Fills are trimmed to the frame");
        Assert.AreEqual(await driver.ReadAsync(() => select.SelectedBackgroundColor), frame[0, 0].Background);
        Assert.AreEqual("ption 1", Row(frame, 0), "Native paints the visible suffix of a row starting left of the frame");
    }

    [TestMethod]
    public async Task PortedSelectDemoKeyboardFlow()
    {
        // upstream packages/examples/src/select-demo.ts: global f/d/s/w toggles, then the focused select's defaults.
        await using HostedRuntimeDriver driver = new(width: 40, height: 8);
        SelectRenderable<string> select = Attach(driver, Sample(), 40, 8);
        select.ShowScrollIndicator = true;
        List<string> log = [];
        select.SelectionChanged += (_, change) => log.Add($"Navigation: Moved to \"{change.Option?.Name}\"");
        select.ItemSelected += (_, item) => log.Add($"*** ACTIVATED: {item.Option.Name} ({item.Option.Value}) ***");
        driver.Host.KeyDown += (_, key) =>
        {
            switch (key.Key)
            {
                case "f": if (select.Focused) select.Blur(); else select.Focus(); break;
                case "d": select.ShowDescription = !select.ShowDescription; break;
                case "s": select.ShowScrollIndicator = !select.ShowScrollIndicator; break;
                case "w": select.WrapSelection = !select.WrapSelection; break;
            }
        };
        await driver.StartAsync();
        await driver.DispatchAsync(select.Focus);

        await driver.InputAsync("jj\x1b[B");
        await driver.InputAsync("f");                 // Blur: navigation keys now go nowhere.
        await driver.InputAsync("k");
        Assert.AreEqual(3, await driver.ReadAsync(() => select.SelectedIndex));
        await driver.InputAsync("f");
        await driver.InputAsync("\x1b[1;2B\r");       // Fast scroll clamps on the last option, then activates it.
        await driver.InputAsync("w");
        await driver.InputAsync("j");                 // Wraps to the first option.
        FrameSnapshot frame = await SettleAsync(driver);
        Assert.AreEqual(" ▶ Option 1", Row(frame, 0));
        Assert.AreEqual("   First option", frame.GetText(0, 1, 39).TrimEnd());
        Assert.AreEqual("█", frame[39, 1].Text, "Four of five options fit; the thumb is at the top of its track");

        await driver.InputAsync("d");
        await driver.InputAsync("s");
        frame = await SettleAsync(driver);
        CollectionAssert.AreEqual(new[] { " ▶ Option 1", "   Option 2" }, new[] { Row(frame, 0), Row(frame, 1) });

        CollectionAssert.AreEqual(new[]
        {
            "Navigation: Moved to \"Option 2\"", "Navigation: Moved to \"Option 3\"", "Navigation: Moved to \"Option 4\"",
            "Navigation: Moved to \"Option 5\"", "*** ACTIVATED: Option 5 (five) ***", "Navigation: Moved to \"Option 1\"",
        }, log, "actual: " + string.Join(", ", log));
        Assert.IsFalse(await driver.ReadAsync(() => select.ShowScrollIndicator));
    }
}
