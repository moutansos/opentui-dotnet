using System.Text;
using System.Globalization;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Keymap.Hosting;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class InputRenderableTests
{
    private static CellFrame Paint(RenderContext context) =>
        context.Render(Color.Black).Presentation.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult()!;

    private static InputRenderable Attach(HostedRuntimeDriver driver, InputRenderable.InputOptions? options = null)
    {
        InputRenderable input = new(driver.Host.Context, "input", options) { Layout = new() { Width = 12 } };
        driver.Host.Root.Add(input);
        return input;
    }

    [TestMethod]
    public void DefaultsAndConstraintsApplyThroughBaseReferences()
    {
        using RenderContext context = new(20, 5);
        InputRenderable input = new(context);
        Assert.AreEqual("", input.Value);
        Assert.AreEqual("", input.Placeholder);
        Assert.AreEqual(0, input.MinLength);
        Assert.AreEqual(1000, input.MaxLength);
        Assert.IsTrue(input.Focusable);

        Renderable node = input;
        EditBufferRenderable editor = input;
        TextareaRenderable textarea = input;
        node.Layout = new() { Width = 10, Height = 8, MinHeight = 4, MaxHeight = 12, FlexGrow = 1, Padding = new(1) };
        editor.WrapMode = WrapMode.Character;
        editor.Text = "a\r\nb\u2028c";
        textarea.InitialValue = "ignored";
        textarea.NewLine();
        editor.NewLine();
        editor.InsertText("\n");
        context.Root.Add(input);
        Paint(context);

        Assert.AreEqual("abc", input.Value);
        Assert.AreEqual(1, input.Bounds.Height);
        Assert.AreEqual(1, input.View.Viewport?.Height);
        Assert.AreEqual(WrapMode.None, editor.WrapMode);
        Assert.AreEqual(1, input.View.TotalVirtualLineCount);
        Assert.AreEqual(3u, input.CursorOffset);
        Assert.ThrowsExactly<InvalidOperationException>(() => input.Add(new Renderable(context)));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => input.MinLength = -1);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => input.MaxLength = -1);
        Assert.ThrowsExactly<ArgumentException>(() => input.MinLength = 1001);
        input.MinLength = 3;
        Assert.ThrowsExactly<ArgumentException>(() => input.MaxLength = 2);
        Assert.AreEqual(1000, input.MaxLength);
        Assert.ThrowsExactly<ArgumentNullException>(() => input.Value = null!);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => editor.WrapMode = (WrapMode)99);
        Assert.ThrowsExactly<ArgumentException>(() => new InputRenderable(context, new InputRenderable.InputOptions { MinLength = 2, MaxLength = 1 }));
    }

    [TestMethod]
    public void ValueReplacementPlacesTheNativeCaretAndClearsSelectionAndHistory()
    {
        using RenderContext context = new();
        InputRenderable input = new(context, new InputRenderable.InputOptions { Value = "界e\u0301👩‍💻" });
        Assert.AreEqual(input.Buffer.EndOfLine.Offset, input.CursorOffset, "Native columns, not UTF-16 length");
        List<string> changes = [];
        input.InputChanged += (_, change) =>
        {
            Assert.AreEqual(input.Buffer.EndOfLine.Offset, input.CursorOffset, "Replacement event observes final cursor");
            Assert.IsNull(input.View.Selection);
            changes.Add(change.Value);
        };
        input.SelectAll();
        input.Value = "A\r\n👍🏽B";
        Assert.AreEqual("A👍🏽B", input.Value);
        Assert.IsFalse(input.Buffer.CanUndo);
        input.Buffer.Cursor = (0, 0);
        input.Value = "A👍🏽B"; // Same value does not move the caret or notify.
        Assert.AreEqual(0u, input.CursorOffset);
        CollectionAssert.AreEqual(new[] { "A👍🏽B" }, changes);
    }

    [TestMethod]
    public void LimitsCountWholeGraphemesAtInclusiveBoundaries()
    {
        using RenderContext context = new();
        InputRenderable input = new(context, new InputRenderable.InputOptions
        {
            Value = "e\u0301👩‍💻🇨🇦👍🏽Z", MaxLength = 4, MinLength = 4,
        });
        Assert.AreEqual("e\u0301👩‍💻🇨🇦👍🏽", input.Value);
        Assert.IsTrue(input.Submit(), "Exactly MinLength is valid");
        input.InsertText("x");
        Assert.AreEqual("e\u0301👩‍💻🇨🇦👍🏽", input.Value, "Exactly MaxLength is full");
        input.Backspace();
        Assert.IsFalse(input.Submit(), "One below MinLength cannot activate");
        input.InsertText("界Z");
        Assert.AreEqual("e\u0301👩‍💻🇨🇦界", input.Value);
        input.MinLength = 0;
        input.MaxLength = 2;
        Assert.AreEqual("e\u0301👩‍💻", input.Value);
        input.MaxLength = 0;
        Assert.AreEqual("", input.Value);
        input.InsertText("👩‍💻");
        Assert.AreEqual("", input.Value);
        Assert.IsTrue(input.Submit(), "An empty value is valid when MinLength is zero");
    }

    [TestMethod]
    public void InsertionCountsTheSplicedValueAndKeepsSelectionForRejectedText()
    {
        using RenderContext context = new();
        InputRenderable input = new(context, new InputRenderable.InputOptions { Value = "a界b", MaxLength = 3 });
        List<string> changes = [];
        input.InputChanged += (_, change) => changes.Add(change.Value);
        input.Select(1, 3, Color.White, Color.Black); // Native display columns: the whole wide cluster.
        input.InsertText("👩‍💻🇨🇦");
        Assert.AreEqual("a👩‍💻b", input.Value, "Replacement has room for one cluster even at the maximum");
        Assert.IsNull(input.View.Selection);
        CollectionAssert.AreEqual(new[] { "a👩‍💻b" }, changes);

        input.SelectAll();
        input.InsertText("\r\n");
        input.NewLine();
        Assert.IsNotNull(input.View.Selection, "Normalized-empty text must not delete the selection");
        Assert.AreEqual("a👩‍💻b", input.Value);
        input.ClearSelection();
        input.GotoBufferEnd();
        input.InsertText("\u0301");
        Assert.AreEqual("a👩‍💻b\u0301", input.Value, "Combining mark extends an existing cluster at capacity");

        input.MaxLength = 1;
        input.Value = "👩";
        input.InsertText("‍💻");
        Assert.AreEqual("👩‍💻", input.Value, "A ZWJ continuation does not consume a second grapheme");
    }

    [TestMethod]
    public void EverySharedEditingActionReportsOnlyEffectiveInputChanges()
    {
        using RenderContext context = new();
        InputRenderable input = new(context);
        List<string> events = [];
        input.InputChanged += (_, change) => events.Add(change.Value);
        input.Backspace();
        input.Delete();
        input.DeleteLine();
        input.Undo();
        input.Redo();
        Assert.AreEqual(0, events.Count);

        input.InsertText("one two");
        input.DeleteWordBackward();
        Assert.AreEqual("one ", input.Value);
        input.Undo();
        Assert.AreEqual("one two", input.Value);
        input.Redo();
        Assert.AreEqual("one ", input.Value);
        input.GotoBufferHome();
        input.DeleteWordForward();
        input.DeleteToLineEnd();
        input.Value = "abc";
        input.DeleteToLineStart();
        input.Value = "abc";
        input.GotoBufferHome();
        input.Delete();
        input.GotoBufferEnd();
        input.Backspace();
        input.DeleteLine();
        CollectionAssert.AreEqual(new[] { "one two", "one ", "one two", "one ", "", "abc", "", "abc", "bc", "b", "" }, events,
            "actual: " + string.Join(" | ", events.Select(value => $"'{value}'")));
    }

    [TestMethod]
    public void ReducingMaxLengthCannotBeUndoneEvenWhenTheCurrentValueFits()
    {
        using RenderContext context = new();
        InputRenderable input = new(context);
        input.InsertText("abcdef");
        input.DeleteLine();
        input.MaxLength = 2;
        input.Undo();
        Assert.AreEqual("", input.Value);
        input.InsertText("界👩‍💻");
        input.MaxLength = 1;
        input.Undo();
        input.Redo();
        Assert.AreEqual("界", input.Value);
    }

    [TestMethod]
    public async Task RawTypingPasteAndEnterUseTheSharedPipelineAndDistinctTypedEvents()
    {
        await using HostedRuntimeDriver driver = new(width: 20, height: 5);
        InputRenderable input = Attach(driver, new() { MinLength = 2, MaxLength = 4 });
        List<string> events = [];
        input.InputChanged += (sender, value) =>
        {
            Assert.AreSame(input, sender);
            events.Add("input:" + value.Value);
        };
        input.ValueCommitted += (_, value) => events.Add("commit:" + value.Value);
        input.EnterPressed += (_, value) => events.Add("enter:" + value.Value);
        input.Submitted += (_, _) => events.Add("submitted");
        await driver.StartAsync();
        await driver.InputAsync("x"); // No focus.
        await driver.DispatchAsync(input.Focus);
        await driver.InputAsync("a");
        await driver.InputAsync("\r"); // Below MinLength: no commit or activation.
        await driver.InputAsync("\x1b[200~\x1b[31mb\r\n👩‍💻\x1b[0m\u2028cD\x1b[201~");
        Assert.AreEqual("ab👩‍💻c", await driver.ReadAsync(() => input.Value));
        await driver.InputAsync("\r");
        await driver.InputAsync("\n");
        await driver.InputAsync(new KeyEventArgs("kpenter"));
        await driver.InputAsync(new KeyEventArgs("enter", kind: KeyEventKind.Release));
        await driver.DispatchAsync(input.Blur);
        CollectionAssert.AreEqual(new[]
        {
            "input:a", "input:ab👩‍💻c", "commit:ab👩‍💻c", "enter:ab👩‍💻c", "submitted",
            "enter:ab👩‍💻c", "submitted", "enter:ab👩‍💻c", "submitted",
        }, events);
    }

    [TestMethod]
    public async Task BindingsAliasesRepeatsAndPreventDefaultRemainComposable()
    {
        await using HostedRuntimeDriver driver = new();
        InputRenderable input = Attach(driver);
        int activations = 0;
        input.EnterPressed += (_, _) => activations++;
        await driver.StartAsync();
        await driver.DispatchAsync(() =>
        {
            input.Focus();
            input.KeyBindings = [new("f2", TextareaAction.Submit), new("enter", TextareaAction.Newline)];
            input.KeyAliasMap = new Dictionary<string, string> { ["f3"] = "f2" };
        });
        await driver.InputAsync("\r"); // Custom newline binding is a safe no-op.
        await driver.InputAsync(new KeyEventArgs("f3", kind: KeyEventKind.Repeat));
        Assert.AreEqual(1, activations);
        await driver.DispatchAsync(() => input.KeyBindings = []);
        await driver.InputAsync("\r"); // Replacing bindings restores the input, not textarea defaults.
        Assert.AreEqual(2, activations);

        await driver.DispatchAsync(() =>
        {
            input.KeyDown += (_, key) => key.PreventDefault();
            input.Paste += (_, paste) => paste.PreventDefault();
        });
        await driver.InputAsync("ignored\r");
        await driver.InputAsync(new PasteEventArgs(Encoding.UTF8.GetBytes("ignored")));
        Assert.AreEqual("", await driver.ReadAsync(() => input.Value));
        Assert.AreEqual(2, activations);
    }

    [TestMethod]
    public async Task InputPasteStillStripsAnsiControlStringsAndKeepsMalformedPayload()
    {
        await using HostedRuntimeDriver driver = new();
        InputRenderable input = Attach(driver);
        await driver.StartAsync();
        await driver.DispatchAsync(input.Focus);
        const string payload = "A\x1b]title\aB\x1bPignored\x1b\\C\u009b31mD\x1b^unterminated\x1b_end\u009b123";
        await driver.InputAsync(new PasteEventArgs(Encoding.UTF8.GetBytes(payload)));
        Assert.AreEqual("ABCDunterminatedend\u009b123", input.Value);
    }

    [TestMethod]
    public async Task MultiFieldFormOwnsTabTraversalAndApplicationValidation()
    {
        await using HostedRuntimeDriver driver = new(width: 24, height: 5);
        InputRenderable name = Attach(driver), email = Attach(driver);
        InputRenderable[] fields = [name, email];
        int active = 0;
        List<string> events = [];
        driver.Host.KeyDown += (_, key) =>
        {
            if (key.Key != "tab") return;
            key.PreventDefault();
            active = (active + (key.Modifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1) + fields.Length) % fields.Length;
            fields[active].Focus();
        };
        name.ValueCommitted += (_, value) => events.Add("name:" + value.Value);
        email.ValueCommitted += (_, value) => events.Add("email:" + value.Value);
        email.EnterPressed += (_, value) => events.Add(value.Value.Contains('@') ? "valid" : "invalid");
        await driver.StartAsync();
        await driver.DispatchAsync(name.Focus);
        await driver.InputAsync("Ada\tinvalid\r");
        Assert.AreEqual("Ada", await driver.ReadAsync(() => name.Value));
        Assert.AreEqual("invalid", await driver.ReadAsync(() => email.Value));
        await driver.DispatchAsync(() => email.SelectAll());
        await driver.InputAsync("\x1b[200~ada@example.net\x1b[201~");
        await driver.InputAsync("\r\x1b[Z"); // Enter, Shift+Tab back to name.
        Assert.IsTrue(await driver.ReadAsync(() => name.Focused));
        CollectionAssert.AreEqual(new[] { "name:Ada", "email:invalid", "invalid", "email:ada@example.net", "valid" }, events);
    }

    [TestMethod]
    public async Task AttachedEditorEditsNotifyIndividuallyBeforeNativeChanges()
    {
        await using HostedRuntimeDriver driver = new();
        InputRenderable input = Attach(driver);
        List<string> values = [];
        List<string> ordered = [];
        input.InputChanged += (_, value) => { values.Add(value.Value); ordered.Add("input:" + value.Value); };
        input.Changed += (_, change) =>
        {
            if (change.Kind == EditorChangeKind.Content) ordered.Add("editor:" + input.Value);
        };
        await driver.StartAsync();
        await driver.DispatchAsync(input.Focus);
        await driver.InputAsync("ab\x7f");
        CollectionAssert.AreEqual(new[] { "a", "ab", "a" }, values);
        CollectionAssert.AreEqual(new[] { "input:a", "editor:a", "input:ab", "editor:ab", "input:a", "editor:a" }, ordered);
        await driver.InputAsync(new KeyEventArgs("-", KeyModifiers.Control));
        Assert.AreEqual("ab", await driver.ReadAsync(() => input.Value));
        await driver.InputAsync(new KeyEventArgs(".", KeyModifiers.Control));
        Assert.AreEqual("a", await driver.ReadAsync(() => input.Value));
        await driver.RunUntilIdleAsync();
        CollectionAssert.AreEqual(new[] { "a", "ab", "a", "ab", "a" }, values, "Lifecycle draining must not repeat typed input events");
    }

    [TestMethod]
    public void BlurCommitUsesTheContextLifecycleAndDoesNotValidateOrRepeat()
    {
        using RenderContext context = new();
        InputRenderable first = new(context), second = new(context);
        context.Root.Add(first);
        context.Root.Add(second);
        List<string> events = [];
        first.ValueCommitted += (_, value) => events.Add("commit:" + value.Value);
        first.LostFocus += (_, change) => events.Add("lost:" + change.Reason);
        ((Renderable)first).Focus();
        first.Value = "a";
        first.MinLength = 2;
        second.Focus();
        first.Blur();
        first.Focus();
        first.Value = "b";
        first.Visible = false;
        first.Visible = true;
        first.Focus();
        first.Value = "c";
        context.Root.Remove(first);
        context.Root.Add(first);
        first.Focus();
        first.Value = "d";
        first.Focusable = false;
        first.Focusable = true;
        first.Focus();
        first.Value = "e";
        first.Dispose();
        CollectionAssert.AreEqual(new[]
        {
            "commit:a", "lost:Explicit", "commit:b", "lost:Hidden", "commit:c", "lost:Detached",
            "lost:Unfocusable", "lost:Disposed",
        }, events);
    }

    [TestMethod]
    public void ReentrantHandlersReceiveSnapshotsAndDisposalStopsFurtherNotifications()
    {
        using RenderContext context = new();
        InputRenderable input = new(context);
        List<string> changes = [];
        input.InputChanged += (_, value) =>
        {
            if (value.Value == "a") input.Value = "b";
            changes.Add(value.Value);
        };
        input.Value = "a";
        CollectionAssert.AreEqual(new[] { "b", "a" }, changes);
        input.ValueCommitted += (_, _) => input.Dispose();
        input.ValueCommitted += (_, _) => Assert.Fail("Disposed during commit");
        input.EnterPressed += (_, _) => Assert.Fail("Disposed before activation");
        Assert.IsTrue(input.Submit());
        Assert.ThrowsExactly<ObjectDisposedException>(() => input.Submit());
        Assert.ThrowsExactly<ObjectDisposedException>(() => input.Value = "x");
    }

    [TestMethod]
    public async Task OneRowRenderingScrollsResizesAndShowsPlaceholderAndFocusColors()
    {
        await using HostedRuntimeDriver driver = new(width: 14, height: 4);
        Color normal = Color.Rgb(50, 0, 0), focused = Color.Rgb(0, 50, 0), hint = Color.Rgb(70, 70, 70);
        InputRenderable input = Attach(driver, new()
        {
            Placeholder = "Name\r\n界", BackgroundColor = normal, FocusedBackgroundColor = focused, PlaceholderColor = hint,
        });
        input.Layout = new() { Width = LayoutValue.Percent(100) };
        await driver.StartAsync();
        await driver.RunUntilIdleAsync();
        FrameSnapshot frame = await driver.CaptureAsync();
        Assert.AreEqual("Name界", frame.GetText(0, 0, 14).TrimEnd());
        Assert.AreEqual(hint, frame[0, 0].Foreground);
        Assert.AreEqual(normal, frame[0, 0].Background);
        await driver.DispatchAsync(() => ((Renderable)input).Focus());
        await driver.RunUntilIdleAsync();
        frame = await driver.CaptureAsync();
        Assert.AreEqual(focused, frame[0, 0].Background, "Focus from a base reference uses the same styling");
        await driver.InputAsync("abcdefghijklmnop");
        await driver.RunUntilIdleAsync();
        Assert.AreEqual(1, await driver.ReadAsync(() => input.Bounds.Height));
        Assert.AreEqual(1, await driver.ReadAsync(() => input.View.TotalVirtualLineCount));
        Assert.IsTrue(await driver.ReadAsync(() => input.View.Viewport!.Value.X > 0));
        await driver.ResizeAsync(8, 4);
        await driver.RunUntilIdleAsync();
        Assert.AreEqual(8, await driver.ReadAsync(() => input.View.Viewport!.Value.Width));
        Assert.IsTrue(await driver.ReadAsync(() => input.VisualCursor.VisualColumn < 8));
        frame = await driver.CaptureAsync();
        Assert.AreEqual("", frame.GetText(0, 1, 8).TrimEnd(), "No wrapped second row");
        await driver.DispatchAsync(() => input.Value = "");
        await driver.RunUntilIdleAsync();
        frame = await driver.CaptureAsync();
        Assert.AreEqual("Name界", frame.GetText(0, 0, 8).TrimEnd());
    }


    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task TextareaStillSupportsMultilineEditingSelectionPasteUndoAndSubmit(bool keymapDriven)
    {
        await using HostedRuntimeDriver driver = new(width: 12, height: 6);
        TextareaRenderable textarea = new(driver.Host.Context, new TextareaRenderable.TextareaOptions
        {
            InitialValue = "", Placeholder = "Write here", PlaceholderColor = Color.White,
        }) { Layout = new() { Width = 8, Height = 4 } };
        driver.Host.Root.Add(textarea);
        int submits = 0;
        textarea.Submitted += (_, _) => submits++;
        await driver.StartAsync();
        FrameSnapshot initial = await driver.CaptureAsync();
        Assert.AreEqual("Write   ", initial.GetText(0, 0, 8), "The native placeholder shares the editor's word wrap");
        Assert.AreEqual("here    ", initial.GetText(0, 1, 8));
        await driver.DispatchAsync(() =>
        {
            if (keymapDriven) new OpenTuiKeymap(driver.Host).RegisterTextarea(textarea);
            textarea.Focus();
        });
        await driver.InputAsync("one\rtwo");
        Assert.AreEqual("one\ntwo", await driver.ReadAsync(() => textarea.Text));
        Assert.AreEqual(0, submits);
        await driver.InputAsync(new KeyEventArgs("a", KeyModifiers.Super));
        await driver.InputAsync("\x1b[200~界\n👩‍💻\x1b[201~");
        Assert.AreEqual("界\n👩‍💻", await driver.ReadAsync(() => textarea.Text));
        await driver.InputAsync(new KeyEventArgs("-", KeyModifiers.Control));
        Assert.AreEqual("", await driver.ReadAsync(() => textarea.Text));
        await driver.InputAsync(new KeyEventArgs(".", KeyModifiers.Control));
        Assert.AreEqual("界\n👩‍💻", await driver.ReadAsync(() => textarea.Text));
        await driver.InputAsync(new KeyEventArgs("enter", KeyModifiers.Meta));
        Assert.AreEqual(1, submits);
        await driver.ResizeAsync(6, 6);
        await driver.RunUntilIdleAsync();
        Assert.AreEqual("界\n👩‍💻", await driver.ReadAsync(() => textarea.Text));
    }

    [TestMethod]
    public void HundredsOfReplacementsReuseNativeStorageAndKeepTheEditorAndViewAlive()
    {
        using RenderContext context = new();
        InputRenderable input = new(context);
        EditBuffer buffer = input.Buffer;
        EditorView view = input.View;
        for (int i = 0; i < 600; i++)
        {
            input.Value = $"{i}界👩‍💻";
            Assert.AreEqual($"{i}界👩‍💻", input.Value);
            input.InsertText("!");
            input.Undo();
            Assert.AreEqual($"{i}界👩‍💻", input.Value);
        }
        Assert.AreSame(buffer, input.Buffer);
        Assert.AreSame(view, input.View);
        input.MaxLength = 0;
        Assert.AreEqual("", input.Value);
        input.Undo();
        input.Redo();
        Assert.AreEqual("", input.Value);
        Assert.IsTrue(input.Submit());
        input.MaxLength = 100;
        input.InsertText("still editable");
        Assert.AreEqual("still editable", input.Value);
    }


    [TestMethod]
    public void ZeroColumnCharactersAreIncludedInLengthChecksWithoutBeingLost()
    {
        using RenderContext context = new();
        foreach (string format in new[] { "\u200B", "\u2060", "\u200E", "\uFEFF" })
        {
            InputRenderable input = new(context, new InputRenderable.InputOptions { Value = format, MaxLength = 1 });
            input.InsertText("X");
            Assert.AreEqual(format, input.Value, "A zero-column cluster consumes the maximum");
            bool atStart = input.CursorOffset == 0;
            input.MaxLength = 2;
            input.InsertText("X");
            Assert.AreEqual(atStart ? "X" + format : format + "X", input.Value, "Insertion preserves format text at its native boundary");
            input.MaxLength = 3;
            input.Value = "a" + format + "b";
            input.Buffer.Cursor = (0, 1);
            input.InsertText("X");
            Assert.AreEqual("a" + format + "b", input.Value, "Mid-document formats cannot disappear from the candidate");
            input.MaxLength = 4;
            input.InsertText("X");
            Assert.AreEqual(atStart ? "a" + format + "Xb" : "aX" + format + "b", input.Value);
            input.Select(1, 2, Color.White, Color.Black);
            input.InsertText("YZ");
            Assert.IsTrue(StringInfo.ParseCombiningCharacters(input.Value).Length <= 4);
            if (atStart) StringAssert.Contains(input.Value, format);
        }
    }

    [TestMethod]
    public void SegmentationChangingDeletesAndHistoryCannotExceedMaximum()
    {
        using RenderContext context = new();
        Action<InputRenderable>[] deletes =
        [
            input => input.Backspace(), input => input.DeleteToLineStart(), input => input.DeleteWordBackward(),
            input => ((EditBufferRenderable)input).Backspace(),
        ];
        foreach (Action<InputRenderable> delete in deletes)
        {
            InputRenderable input = new(context, new InputRenderable.InputOptions { Value = "👩", MaxLength = 1 });
            List<string> values = [];
            input.InputChanged += (_, value) =>
            {
                Assert.IsTrue(StringInfo.ParseCombiningCharacters(value.Value).Length <= input.MaxLength,
                    "Observers never see an out-of-bounds native intermediate");
                values.Add(value.Value);
            };
            input.InsertText("\u200D💻");
            Assert.AreEqual("👩‍💻", input.Value);
            input.MoveLeft();
            delete(input);
            Assert.IsTrue(StringInfo.ParseCombiningCharacters(input.Value).Length <= 1);
            string repaired = input.Value;
            input.Undo();
            input.Redo();
            Assert.AreEqual(repaired, input.Value, "Constraint repair clears unsafe history");
            Assert.IsTrue(input.Submit());
        }
    }

    [TestMethod]
    public void LargeRejectedPasteAllocationsAreBoundedByAvailableCapacity()
    {
        using RenderContext context = new();
        InputRenderable input = new(context, new InputRenderable.InputOptions { Value = new string('a', 20_000), MaxLength = 20_000 });
        input.InsertText("b"); // Warm up native and managed paths.
        string paste = new('b', 20_000);
        long before = GC.GetAllocatedBytesForCurrentThread();
        input.InsertText(paste);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.AreEqual(new string('a', 20_000), input.Value);
        Assert.IsTrue(allocated < 10_000_000L, $"Rejected paste allocated {allocated} bytes; do not rescan one candidate per MaxLength");
    }

    [TestMethod]
    public void ReentrantNativeChangedHandlersSeeEveryCompletedInputSnapshotInEveryVisibilityState()
    {
        foreach (string state in new[] { "detached", "hidden", "visible" })
        foreach (bool replacement in new[] { false, true })
        {
            using RenderContext context = new();
            InputRenderable input = new(context);
            if (state != "detached") context.Root.Add(input);
            if (state == "hidden") input.Visible = false;
            List<string> values = [];
            input.Changed += (_, _) => { if (input.Value == "a") input.Value = "b"; };
            input.InputChanged += (_, value) => values.Add(value.Value);
            if (replacement) input.Value = "a";
            else input.InsertText("a");
            Paint(context);
            CollectionAssert.AreEqual(new[] { "a", "b" }, values, $"{state}, replacement={replacement}");
        }
    }

    [TestMethod]
    public void PlaceholderBackgroundIsCompositedOnlyOnceUnderInheritedOpacity()
    {
        using RenderContext context = new(20, 5);
        Renderable panel = new(context) { Opacity = 0.5f };
        InputRenderable input = new(context, new InputRenderable.InputOptions
        {
            BackgroundColor = Color.Rgb(200, 0, 0), Placeholder = "X",
        }) { Layout = new() { Width = 4 } };
        context.Root.Add(panel);
        panel.Add(input);
        CellFrame placeholder = Paint(context);
        Assert.AreEqual((byte)100, placeholder[0, 0].Background.Red);
        Assert.AreEqual(placeholder[1, 0].Background, placeholder[0, 0].Background);
        input.Value = "X";
        CellFrame text = Paint(context);
        Assert.AreEqual(text[0, 0].Background, placeholder[0, 0].Background);
    }

    [TestMethod]
    public void SharedEditorReplacementNormalizesMixedNativeLineEndingsWithoutFailingPublication()
    {
        using RenderContext context = new();
        using EditBuffer buffer = new(context.ResourceContext);
        TextareaRenderable textarea = new(context);
        int changes = 0;
        textarea.Changed += (_, _) => changes++;
        foreach ((string source, string expected) in new[]
        {
            ("a\r\nb", "a\nb"), ("c\rd", "c\nd"), ("e\nf", "e\nf"),
            ("a\r\nb\rc\nd\r\n", "a\nb\nc\nd\n"), ("\r\n\r\n", "\n\n"),
        })
        {
            buffer.Text = source;
            Assert.AreEqual(expected, buffer.Text);
            int before = changes;
            textarea.Text = source;
            Assert.AreEqual(expected, textarea.Text);
            Assert.AreEqual(before + 1, changes, "Successful native replacement still publishes the shared editor change");
            textarea.InsertText("X");
            Assert.IsTrue(textarea.Text.Contains('X'));
        }
    }

    [TestMethod]
    public void SeparatelyInsertedTrailingZeroColumnChunksPreserveSuffixesAndSafeHistory()
    {
        using RenderContext context = new();
        InputRenderable input = new(context, new InputRenderable.InputOptions { Value = "ab", MaxLength = 3 });
        input.InsertText("\u200B");
        input.Select(1, 2, Color.Black, Color.White);
        input.InsertText("XY");
        Assert.AreEqual("aX\u200B", input.Value, "Only b is selected; unselected zero-column suffix must survive truncation");
        Assert.IsTrue(input.Buffer.CanUndo, "A correctly limited insertion must not require destructive post-edit repair");
        input.Undo();
        Assert.AreEqual("a\u200B", input.Value);
        input.Undo();
        Assert.AreEqual("ab\u200B", input.Value);
        input.Redo();
        input.Redo();
        Assert.AreEqual("aX\u200B", input.Value);

        input.MaxLength = 2;
        input.Value = "a";
        input.InsertText("\u200B");
        input.InsertText("\u0301");
        Assert.AreEqual("a\u0301\u200B", input.Value, "A valid continuation before an invisible trailing chunk fits");
        Assert.IsTrue(input.Buffer.CanUndo);
        input.Undo();
        Assert.AreEqual("a\u200B", input.Value);
        input.Redo();
        Assert.AreEqual("a\u0301\u200B", input.Value);
    }

    [TestMethod]
    public void SelectedAndExplicitSuffixDeletionsKeepUnselectedZeroColumnBytesAndHistory()
    {
        using RenderContext scene = new();
        Action<InputRenderable>[] deletions =
        [
            input => input.Backspace(), input => ((EditBufferRenderable)input).Delete(),
            input => input.DeleteWordBackward(), input => input.DeleteWordForward(), input => input.DeleteToLineEnd(),
        ];
        foreach (var delete in deletions)
        {
            using InputRenderable input = new(scene, new InputRenderable.InputOptions { Value = "ab" });
            input.InsertText("\u200b");
            input.Buffer.SetCursorByOffset(1);
            input.Select(1, 2, Color.White, Color.Black);
            Assert.AreEqual("b", input.View.GetSelectedText());
            List<string> typed = [];
            input.InputChanged += (_, edit) => typed.Add(edit.Value);
            delete(input);
            Assert.AreEqual("a\u200b", input.Value);
            Assert.AreEqual(1u, input.CursorOffset);
            Assert.IsNull(input.View.Selection);
            input.Undo();
            Assert.AreEqual("ab\u200b", input.Value, "One undo restores the selection deletion checkpoint");
            input.Redo();
            Assert.AreEqual("a\u200b", input.Value);
            CollectionAssert.AreEqual(new[] { "a\u200b", "ab\u200b", "a\u200b" }, typed);
        }
    }

    [TestMethod]
    public void DeletingOrReplacingTheLastVisibleSelectionKeepsBothUnselectedChunks()
    {
        using RenderContext scene = new();
        foreach ((string left, string right) in new[] { ("\u200b", "\u2060"), ("\u2060", "\u200b"), ("\u200b", "\u200b") })
        {
            using InputRenderable input = new(scene, new InputRenderable.InputOptions { Value = "a", MaxLength = 4 });
            input.InsertText(left);
            input.InsertText("b");
            input.InsertText(right);
            string original = "a" + left + "b" + right;
            string deleted = "a" + left + right;
            string replaced = "a" + left + "X" + right;
            Assert.AreEqual(original, input.Value);
            input.Select(1, 2, Color.White, Color.Black);
            Assert.AreEqual("b", input.View.GetSelectedText());
            input.Backspace();
            Assert.AreEqual(deleted, input.Value);
            input.Undo();
            Assert.AreEqual(original, input.Value);
            input.Redo();
            Assert.AreEqual(deleted, input.Value);

            input.Undo();
            input.Select(1, 2, Color.White, Color.Black);
            List<string> edits = [];
            input.InputChanged += (_, args) => edits.Add(args.Value);
            input.InsertText("XY");
            Assert.AreEqual(replaced, input.Value);
            Assert.AreEqual(4, StringInfo.ParseCombiningCharacters(input.Value).Length);
            input.Undo();
            Assert.AreEqual(deleted, input.Value, "The deletion checkpoint retains both unselected chunks");
            input.Undo();
            Assert.AreEqual(original, input.Value);
            input.Redo();
            input.Redo();
            Assert.AreEqual(replaced, input.Value);
            CollectionAssert.AreEqual(new[] { replaced, deleted, original, deleted, replaced }, edits);
        }
    }

    [TestMethod]
    public void DeletingAtTheCaretProtectsTerminalBytesWithoutDuplicatingAnInteriorTail()
    {
        using RenderContext scene = new();
        foreach (bool backward in new[] { false, true })
        foreach (string lastCharacter in new[] { "b", "界" })
        {
            using InputRenderable input = new(scene, new InputRenderable.InputOptions { Value = "a" + lastCharacter });
            input.InsertText("\u200b");
            input.Buffer.SetCursorByOffset(backward ? input.Buffer.DocumentLength : 1);
            Assert.IsNull(input.View.Selection);
            if (backward) ((EditBufferRenderable)input).Backspace();
            else ((EditBufferRenderable)input).Delete();
            Assert.AreEqual("a\u200b", input.Value);
            Assert.AreEqual(1u, input.CursorOffset);
            input.Undo();
            Assert.AreEqual("a" + lastCharacter + "\u200b", input.Value);
            input.Redo();
            Assert.AreEqual("a\u200b", input.Value);
        }

        using InputRenderable middle = new(scene, new InputRenderable.InputOptions { Value = "ab界" });
        middle.InsertText("\u200b");
        middle.Buffer.SetCursorByOffset(1);
        List<EditChangeKind> raw = [];
        middle.Buffer.Changed += (_, change) => raw.Add(change);
        middle.Delete();
        Assert.AreEqual("a界\u200b", middle.Value, "An interior delete leaves the original native tail once");
        CollectionAssert.AreEqual(new[] { EditChangeKind.CursorChanged, EditChangeKind.ContentChanged }, raw,
            "The internal native cursor probe is not a public edit");
    }

    [TestMethod]
    public void PartialSuffixDeletesKeepBytesOmittedAtBothDisplayRangeEdges()
    {
        using RenderContext scene = new();
        foreach ((string leading, string middle, string trailing) in new[]
        {
            ("\u200b", "", "\u2060"), ("\u200b\u200b", "", "\u200b\u200b"),
            ("\u2060\u200b", "\u200b", "\u200b\u2060"), ("\u200b\u2060", "", ""),
        })
        {
            string original = leading + "a" + middle + "b" + trailing;
            string deleted = leading + "a" + middle + trailing;
            foreach (string action in new[] { "selection", "backspace", "delete" })
            {
                using InputRenderable input = MakeSeparatelyEditedInput(scene, leading, middle, trailing);
                Assert.AreEqual(original, input.Value);
                Assert.AreEqual("a" + middle + "b", input.Buffer.GetTextRange(0, 2));
                if (action == "selection")
                {
                    input.Select(1, 2, Color.White, Color.Black);
                    Assert.AreEqual("b", input.View.GetSelectedText());
                }
                if (action == "delete") { input.Buffer.SetCursorByOffset(1); input.Delete(); }
                else input.Backspace();
                Assert.AreEqual(deleted, input.Value, action);
                input.Undo();
                Assert.AreEqual(original, input.Value, action);
                input.Redo();
                Assert.AreEqual(deleted, input.Value, action);
            }
        }
    }

    [TestMethod]
    public void LimitedReplacementAndCombiningInsertionUseTheProvenTrailingBytes()
    {
        using RenderContext scene = new();
        foreach ((string leading, string middle, string trailing) in new[]
        {
            ("\u200b", "", "\u2060"), ("\u200b\u200b", "\u2060", "\u200b\u200b"),
        })
        {
            using InputRenderable input = MakeSeparatelyEditedInput(scene, leading, middle, trailing);
            string original = leading + "a" + middle + "b" + trailing;
            string deleted = leading + "a" + middle + trailing;
            string replaced = leading + "a" + middle + "X" + trailing;
            input.Select(1, 2, Color.White, Color.Black);
            input.InsertText("XY");
            Assert.AreEqual(replaced, input.Value);
            Assert.AreEqual(input.MaxLength, StringInfo.ParseCombiningCharacters(input.Value).Length);
            input.Undo();
            Assert.AreEqual(deleted, input.Value);
            input.Undo();
            Assert.AreEqual(original, input.Value);
            input.Redo();
            Assert.AreEqual(deleted, input.Value);
            input.Redo();
            Assert.AreEqual(replaced, input.Value);
        }

        using InputRenderable combining = MakeSeparatelyEditedInput(scene, "\u200b", "", "\u2060");
        combining.InsertText("\u0301");
        Assert.AreEqual("\u200bab\u0301\u2060", combining.Value, "A continuation fits before the proven tail, even with a skipped leading leaf");
        combining.Undo();
        Assert.AreEqual("\u200bab\u2060", combining.Value);
        combining.Redo();
        Assert.AreEqual("\u200bab\u0301\u2060", combining.Value);
    }

    private static InputRenderable MakeSeparatelyEditedInput(RenderContext scene, string leading, string middle, string trailing)
    {
        InputRenderable input = new(scene, new InputRenderable.InputOptions
        {
            Value = "ab", MaxLength = StringInfo.ParseCombiningCharacters(leading + "a" + middle + "b" + trailing).Length,
        });
        for (int i = leading.Length - 1; i >= 0; i--)
        {
            input.GotoBufferHome();
            input.InsertText(leading[i..(i + 1)]);
        }
        input.Buffer.SetCursorByOffset(1);
        input.InsertText(middle);
        input.GotoBufferEnd();
        foreach (Rune format in trailing.EnumerateRunes()) input.InsertText(format.ToString());
        return input;
    }

    [TestMethod]
    public async Task HorizontalWheelBubblesWhenNativeCaretCancelsItAndConsumesPresentedMotion()
    {
        await using HostedRuntimeDriver driver = new(12, 4);
        var scene = driver.Host.Context;
        Renderable parent = new(scene);
        InputRenderable input = new(scene, new InputRenderable.InputOptions { Value = "abcdefghijklmnop" })
        {
            Layout = new() { Width = 6 },
        };
        scene.Root.Add(parent);
        parent.Add(input);
        List<bool> handled = [];
        parent.PointerScroll += (_, pointer) => handled.Add(pointer.DefaultPrevented);
        await driver.StartAsync();
        await driver.DispatchAsync(() => { input.Focus(); input.GotoBufferHome(); });
        await CheckFrame(0, "abcdef");

        await Wheel(ScrollDirection.Right);
        await CheckFrame(0, "abcdef");
        Assert.AreEqual(0u, input.CursorOffset);

        await driver.DispatchAsync(() => input.GotoBufferEnd());
        await CheckFrame(12, "mnop  ");
        await Wheel(ScrollDirection.Up, KeyModifiers.Shift);
        await CheckFrame(12, "mnop  ");
        Assert.AreEqual(16u, input.CursorOffset);

        // The native caret can stay within the newly requested viewport here.
        await driver.DispatchAsync(() => input.GotoBufferHome());
        await CheckFrame(0, "abcdef");
        await driver.DispatchAsync(() => input.Buffer.SetCursorByOffset(4));
        await CheckFrame(0, "abcdef");
        await Wheel(ScrollDirection.Right);
        await CheckFrame(3, "defghi");
        Assert.AreEqual(4u, input.CursorOffset);
        await Wheel(ScrollDirection.Left);
        await CheckFrame(0, "abcdef");
        await Wheel(ScrollDirection.Left);
        await CheckFrame(0, "abcdef");
        CollectionAssert.AreEqual(new[] { false, false, true, true, false }, handled);

        Task Wheel(ScrollDirection direction, KeyModifiers modifiers = KeyModifiers.None) =>
            driver.InputAsync(new MouseEventArgs(MouseEventKind.Scroll, 2, 0, MouseButton.None, modifiers, direction, scrollDelta: 4));

        async Task CheckFrame(int x, string cells)
        {
            await driver.RunUntilIdleAsync();
            Assert.AreEqual(cells, (await driver.CaptureAsync()).GetText(0, 0, 6));
            Assert.AreEqual(x, input.View.Viewport?.X);
        }
    }

    [TestMethod]
    public void InputChangedReentryKeepsOneFacadeNotificationPerEditAndRawOrder()
    {
        using RenderContext scene = new();
        InputRenderable input = new(scene);
        List<string> notifications = [];
        input.InputChanged += (_, change) =>
        {
            notifications.Add("input:" + change.Value);
            if (change.Value == "a") input.Value = "b";
        };
        input.Buffer.Changed += (_, kind) =>
        {
            Assert.AreEqual("b", input.Value, "No queued resource callback observes an intermediate value");
            notifications.Add("buffer:" + kind);
        };
        input.Changed += (_, change) => notifications.Add("editor:" + change.Kind);
        input.InsertText("a");
        CollectionAssert.AreEqual(new[]
        {
            "input:a", "input:b", "buffer:CursorChanged", "buffer:ContentChanged", "editor:Content",
            "buffer:CursorChanged", "buffer:ContentChanged", "buffer:CursorChanged", "editor:Content",
        }, notifications);
    }

    [TestMethod]
    public void FocusAppearanceAndIncomingBaselineAreAcceptedBeforeCommitCallbacks()
    {
        using RenderContext scene = new(16, 4);
        Color normal = Color.Rgb(100, 0, 0), focused = Color.Rgb(0, 100, 0);
        InputRenderable first = MakeInput(), second = MakeInput();
        first.Focus();
        first.Value = "edited first";
        second.Value = "before focus"; // Different from its last committed value, assigned while unfocused.
        List<string> events = [];
        InvalidOperationException failure = new("reviewed commit failure");
        FrameSubmission? reentrant = null;
        first.ValueCommitted += (_, _) =>
        {
            Assert.IsFalse(first.Focused);
            Assert.IsTrue(second.Focused);
            reentrant = scene.Render(Color.Black);
            events.Add("commit first");
            throw failure;
        };
        first.LostFocus += (_, _) => events.Add("lost first");
        second.GotFocus += (_, _) => events.Add("got second");
        second.ValueCommitted += (_, change) => events.Add("commit second:" + change.Value);
        second.LostFocus += (_, _) => events.Add("lost second");
        Assert.AreSame(failure, Assert.ThrowsExactly<InvalidOperationException>(second.Focus));
        CollectionAssert.AreEqual(new[] { "commit first" }, events, "Existing exception boundary stops subsequent focus notifications");
        AssertColors(reentrant!.Presentation.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult()!);
        AssertColors(Paint(scene));
        second.Blur();
        CollectionAssert.AreEqual(new[] { "commit first", "lost second" }, events, "The incoming baseline was accepted despite the throwing commit");

        InputRenderable third = MakeInput();
        third.Focus();
        third.Value = "edited third";
        third.ValueCommitted += (_, _) => { events.Add("commit third"); second.Value = "after focus"; };
        third.LostFocus += (_, _) => events.Add("lost third");
        second.Focus();
        second.Blur();
        CollectionAssert.AreEqual(new[] { "commit first", "lost second", "commit third", "lost third", "got second",
            "commit second:after focus", "lost second" }, events, "The previous commit runs before public focus notifications; an edit during it is not part of the new baseline");

        InputRenderable MakeInput()
        {
            InputRenderable input = new(scene, new InputRenderable.InputOptions { BackgroundColor = normal, FocusedBackgroundColor = focused });
            scene.Root.Add(input);
            return input;
        }

        void AssertColors(CellFrame frame)
        {
            Assert.AreEqual(normal, frame[0, 0].Background);
            Assert.AreEqual(focused, frame[0, 1].Background);
        }
    }

    [TestMethod]
    public void InvalidPackedColorCannotBeStoredForALaterFocusTransition()
    {
        using RenderContext scene = new(12, 4);
        Color invalid = new(0x8000, 0, 0, 255);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new InputRenderable(scene, new InputRenderable.InputOptions { FocusedTextColor = invalid }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new TextareaRenderable(scene, new TextareaRenderable.TextareaOptions { BackgroundColor = invalid }));
        Color indexed = new(0x2a17, 0x0127, 0x37, 255), terminalDefault = new(0x70, 0x020a, 0x11, 255);
        InputRenderable input = new(scene, new InputRenderable.InputOptions { Value = "x", BackgroundColor = indexed, FocusedTextColor = terminalDefault });
        scene.Root.Add(input);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => input.FocusedForeground = invalid);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => input.FocusedBackground = invalid);
        int gained = 0, lost = 0;
        input.GotFocus += (_, _) => gained++;
        input.LostFocus += (_, _) => lost++;
        input.Focus();
        Assert.AreEqual(1, gained);
        Assert.AreEqual(terminalDefault, Paint(scene)[0, 0].Foreground);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => input.Foreground = invalid);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => input.Background = invalid);
        input.Blur();
        Assert.AreEqual(1, lost);
        Assert.AreEqual(indexed, Paint(scene)[0, 0].Background);
        input.Focus();
        Assert.AreEqual(2, gained);
    }

    [TestMethod]
    public void FocusAndCommitCompareTheSameProjectedInputValue()
    {
        using RenderContext scene = new(16, 4);
        InputRenderable first = new(scene);
        ProjectedInput projected = new(scene);
        scene.Root.Add(first);
        scene.Root.Add(projected);
        List<string> commits = [];
        projected.ValueCommitted += (_, args) => commits.Add(args.Value);
        Assert.AreEqual("abc", projected.Buffer.Text);
        Assert.AreEqual("ABC", projected.Value);

        projected.Focus();
        Assert.IsTrue(projected.Submit(), "Unchanged projected values still activate");
        projected.Blur();
        Assert.AreEqual(0, commits.Count);

        projected.Focus();
        projected.Value = "AbC";
        Assert.AreEqual("AbC", projected.Buffer.Text);
        projected.Blur();
        Assert.AreEqual(0, commits.Count, "The projection stayed unchanged even though the native text changed");

        first.Focus();
        first.Value = "edited";
        first.ValueCommitted += (_, _) => projected.Value = "def";
        projected.Focus();
        Assert.AreEqual("DEF", projected.Value);
        projected.Blur();
        CollectionAssert.AreEqual(new[] { "DEF" }, commits, "An edit inside the outgoing commit is later than the incoming baseline");
    }

    [TestMethod]
    public void ProjectedValueGetterCanRejectOrSupersedeFocusBeforeNativeGain()
    {
        using RenderContext scene = new(16, 4);
        InputRenderable first = new(scene);
        ProjectedInput projected = new(scene);
        scene.Root.Add(first);
        scene.Root.Add(projected);
        first.Focus();
        first.Value = "edited";
        List<string> events = [];
        first.ValueCommitted += (_, _) => { events.Add("commit"); projected.Value = "later"; };
        first.LostFocus += (_, args) => events.Add("lost:" + args.Reason);
        projected.GotFocus += (_, _) => events.Add("gained");
        var failure = new InvalidOperationException("value projection failed");
        projected.Reading = () => throw failure;
        Assert.AreSame(failure, Assert.ThrowsExactly<InvalidOperationException>(projected.Focus));
        Assert.AreSame(first, scene.Focused);
        Assert.AreEqual(0, events.Count);

        projected.Reading = () =>
        {
            Assert.AreSame(first, scene.Focused, "A virtual getter cannot observe a partially accepted gain");
            projected.Visible = false;
        };
        projected.Focus();
        Assert.AreSame(first, scene.Focused);
        Assert.AreEqual(0, events.Count);

        projected.Visible = true;
        projected.Reading = () =>
        {
            projected.Reading = null;
            first.Visible = false;
        };
        projected.Focus();
        Assert.AreSame(projected, scene.Focused);
        CollectionAssert.AreEqual(new[] { "commit", "lost:Hidden", "gained" }, events);
        projected.ValueCommitted += (_, args) => events.Add(args.Value);
        projected.Blur();
        Assert.AreEqual("LATER", events[^1], "The deferred gain retains its snapshot from before the queued loss's commit");

        first.Visible = true;
        first.Focus();
        Renderable? next = null;
        first.LostFocus += (_, args) => next = args.Current;
        projected.Reading = () => { projected.Reading = null; first.Blur(); };
        projected.Focus();
        Assert.AreSame(projected, next, "An explicit blur queued by the getter stays FIFO behind the accepted gain");
    }

    private sealed class ProjectedInput(RenderContext scene) : InputRenderable(scene, new InputOptions { Value = "abc" })
    {
        internal Action? Reading { get; set; }

        public override string Text
        {
            get { Reading?.Invoke(); return base.Text.ToUpperInvariant(); }
            set => base.Text = value;
        }
    }

    [TestMethod]
    public void NativeChunkBoundariesDoNotRequireManagedDisplayColumnSpliceGuesses()
    {
        using RenderContext context = new();
        foreach ((string initial, string inserted, uint column) in new[]
        {
            ("ab", "\u200B", 2u), ("\u200Ba", "\u200B", 0u), ("a\u200B", "\u2060", 1u),
            ("\u200B\u200B", "\u2060", 0u), ("a\u2060b", "\u200B", 1u), ("界\u200B", "\u200B", 2u),
        })
        {
            InputRenderable input = new(context, new InputRenderable.InputOptions { Value = initial });
            input.Buffer.Cursor = (0, column);
            input.InsertText(inserted);
            string before = input.Value;
            input.MaxLength = StringInfo.ParseCombiningCharacters(before).Length;
            input.Buffer.Cursor = (0, column);
            input.InsertText("XY");
            Assert.AreEqual(before, input.Value, "Full field rejects input without dropping invisible chunks");
            Assert.IsFalse(input.Redo(), "Redo of an oversized native trial is rejected, not truncated");
            Assert.AreEqual(before, input.Value);
        }
    }

    [TestMethod]
    public void RejectedTrialsDoNotDestroyValidUndoHistoryOrPublishIntermediateValues()
    {
        using RenderContext context = new();
        InputRenderable input = new(context, new InputRenderable.InputOptions { MaxLength = 2 });
        List<string> values = [];
        input.InputChanged += (_, value) => values.Add(value.Value);
        input.InsertText("a");
        input.InsertText("b");
        input.InsertText("XYZ");
        Assert.AreEqual("ab", input.Value);
        Assert.IsFalse(input.Redo());
        input.Undo();
        Assert.AreEqual("a", input.Value);
        input.Redo();
        Assert.AreEqual("ab", input.Value);
        CollectionAssert.AreEqual(new[] { "a", "ab", "a", "ab" }, values);
    }

    [TestMethod]
    public void CheckedSelectionCannotSplitJoinedGraphemesAndRejectedInsertionHistoryIsSafe()
    {
        using RenderContext context = new();
        InputRenderable input = new(context, new InputRenderable.InputOptions { Value = "👩", MaxLength = 1 });
        input.InsertText("\u200D💻");
        // The locked rope joins the separately inserted ZWJ continuation into two cells.
        // The legacy fixture's columns [2,4) are now past the cluster and cannot select it.
        Assert.AreEqual(2u, input.Buffer.EndOfLine.Offset);
        input.Select(2, 4, Color.Black, Color.White);
        Assert.AreEqual("", input.View.GetSelectedText());
        Assert.IsNull(input.View.Selection);
        List<string> values = [];
        input.InputChanged += (_, value) => values.Add(value.Value);
        input.InsertText("X");
        Assert.AreEqual("👩‍💻", input.Value);
        Assert.IsNull(input.View.Selection);
        Assert.IsFalse(((TextareaRenderable)input).Redo());
        Assert.AreEqual(0, values.Count, "Rejected internal trials never become widget edits");
        input.Undo();
        Assert.AreEqual("👩", input.Value);
        Assert.IsTrue(input.Redo());
        Assert.AreEqual("👩‍💻", input.Value);
        Assert.IsFalse(input.Redo(), "Valid history can replay up to, but not across, the rejected operation boundary");
        CollectionAssert.AreEqual(new[] { "👩", "👩‍💻" }, values);
        input.Value = "a";
        input.MaxLength = 2;
        input.InsertText("b");
        input.Undo();
        Assert.IsTrue(input.Redo(), "A new replacement/edit resets the rejected-operation boundary");
        Assert.AreEqual("ab", input.Value);
    }
}
