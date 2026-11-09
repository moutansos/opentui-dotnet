using System.Text;
using System.Globalization;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class InputRenderableTests
{
    private static CellFrame Paint(RenderContext context, int width = 20, int height = 5)
    {
        using OptimizedBuffer buffer = new(width, height);
        buffer.Clear(Color.Black);
        context.Paint(buffer);
        return buffer.Capture();
    }

    private static InputRenderable Attach(HostedRuntimeDriver driver, InputRenderable.InputOptions? options = null)
    {
        InputRenderable input = new(driver.Host.Context, "input", options) { Layout = new() { Width = 12 } };
        driver.Host.Root.Add(input);
        return input;
    }

    [TestMethod]
    public void DefaultsAndConstraintsApplyThroughBaseReferences()
    {
        using RenderContext context = new();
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
    public async Task AttachedEditorEditsNotifyIndividuallyBeforeCoalescedNativeChanges()
    {
        await using HostedRuntimeDriver driver = new();
        InputRenderable input = Attach(driver);
        List<string> values = [];
        input.InputChanged += (_, value) => values.Add(value.Value);
        await driver.StartAsync();
        await driver.DispatchAsync(input.Focus);
        await driver.InputAsync("ab\x7f");
        CollectionAssert.AreEqual(new[] { "a", "ab", "a" }, values);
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
    public void NativeTextRangeAndHistoryWrappersUseDisplayColumnsAndWholeGraphemes()
    {
        using EditBuffer buffer = new();
        buffer.Text = "a界e\u0301👩‍💻";
        Assert.AreEqual("界", buffer.GetTextRange(1, 3));
        Assert.AreEqual("界", buffer.GetTextRange(1, 2), "End includes a grapheme starting before it");
        Assert.AreEqual("界", buffer.GetTextRange(2, 3), "A range starting inside a wide cluster includes it whole");
        Assert.AreEqual("e\u0301👩‍💻", buffer.GetTextRange(3, uint.MaxValue));
        Assert.AreEqual("", buffer.GetTextRange(0, 0));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => buffer.GetTextRange(3, 1));
        buffer.GotoLine(uint.MaxValue);
        buffer.Insert("!");
        Assert.IsTrue(buffer.CanUndo);
        LogicalCursor caret = buffer.CursorPosition;
        buffer.ClearHistory();
        Assert.IsFalse(buffer.CanUndo);
        Assert.IsFalse(buffer.CanRedo);
        Assert.AreEqual(caret, buffer.CursorPosition);
        buffer.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => buffer.GetTextRange(0, 1));
        Assert.ThrowsExactly<ObjectDisposedException>(buffer.ClearHistory);
    }

    [TestMethod]
    public async Task TextareaStillSupportsMultilineEditingSelectionPasteUndoAndSubmit()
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
        Assert.AreEqual("Write he", (await driver.CaptureAsync()).GetText(0, 0, 8));
        await driver.DispatchAsync(textarea.Focus);
        await driver.InputAsync("one\rtwo");
        Assert.AreEqual("one\ntwo", await driver.ReadAsync(() => textarea.Text));
        Assert.AreEqual(0, submits);
        await driver.DispatchAsync(() => textarea.SelectAll());
        await driver.InputAsync("\x1b[200~界\n👩‍💻\x1b[201~");
        Assert.AreEqual("界\n👩‍💻", await driver.ReadAsync(() => textarea.Text));
        await driver.DispatchAsync(() => textarea.Undo());
        Assert.AreEqual("", await driver.ReadAsync(() => textarea.Text));
        await driver.DispatchAsync(() => textarea.Redo());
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
    public void NativeEditBufferReplacementSurvivesCollectionsAndHundredsOfUpdates()
    {
        using EditBuffer buffer = new();
        using EditorView view = buffer.CreateView(12, 2);
        for (int i = 0; i < 400; i++)
        {
            buffer.Text = $"{i}界\n👩‍💻";
            if (i % 50 == 0) GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            Assert.AreEqual($"{i}界\n👩‍💻", buffer.Text);
            Assert.IsFalse(buffer.CanUndo);
            buffer.GotoLine(uint.MaxValue);
            buffer.Insert("!");
            buffer.Undo();
            Assert.AreEqual($"{i}界\n👩‍💻", buffer.Text);
        }
        buffer.Text = "";
        Assert.AreEqual("", buffer.Text);
        buffer.Insert("new");
        Assert.AreEqual("new", buffer.Text);
        buffer.Undo();
        Assert.AreEqual("", buffer.Text);
        _ = view.VisualCursor;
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
        Assert.IsLessThan(10_000_000L, allocated, $"Rejected paste allocated {allocated} bytes; do not rescan one candidate per MaxLength");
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
        using RenderContext context = new();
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
        using EditBuffer buffer = new();
        using RenderContext context = new();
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
    public void RejectedSelectionReplacementNeverExposesItsTemporaryDeletionThroughRedo()
    {
        using RenderContext context = new();
        InputRenderable input = new(context, new InputRenderable.InputOptions { Value = "👩", MaxLength = 1 });
        input.InsertText("\u200D💻");
        input.Select(2, 4, Color.Black, Color.White);
        List<string> values = [];
        input.InputChanged += (_, value) => values.Add(value.Value);
        input.InsertText("X");
        Assert.AreEqual("👩‍💻", input.Value);
        Assert.AreEqual((2u, 4u), input.View.Selection);
        Assert.IsFalse(input.Redo());
        Assert.IsFalse(((TextareaRenderable)input).Redo());
        Assert.AreEqual("👩‍💻", input.Value);
        Assert.AreEqual((2u, 4u), input.View.Selection);
        Assert.AreEqual(0, values.Count, "Rejected internal deletion/insertion checkpoints never become widget edits");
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
