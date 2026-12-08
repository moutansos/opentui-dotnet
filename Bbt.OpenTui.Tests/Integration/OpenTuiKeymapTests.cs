using System.Text;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Keymap;
using Bbt.OpenTui.Keymap.Hosting;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Testing;
using Binding = Bbt.OpenTui.Keymap.KeymapBinding<Bbt.OpenTui.Renderables.Renderable, Bbt.OpenTui.Keymap.Hosting.OpenTuiKeymapEvent>;
using Map = Bbt.OpenTui.Keymap.Keymap<Bbt.OpenTui.Renderables.Renderable, Bbt.OpenTui.Keymap.Hosting.OpenTuiKeymapEvent>;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class OpenTuiKeymapTests
{
    [TestMethod]
    public async Task NormalizedPressRepeatReleaseAndCancellationReachTheOriginalRendererEvent()
    {
        await using TestRenderer test = await TestRenderer.CreateAsync(new() { KeyboardMode = TestKeyboardMode.Kitty });
        List<string> calls = [];
        await test.DispatchAsync(() =>
        {
            Map map = new OpenTuiKeymap(test.Renderer).Keymap;
            BoxRenderable parent = new(test.Renderer.Context) { Focusable = true };
            TextareaRenderable editor = new(test.Renderer.Context);
            test.Renderer.Root.Add(parent);
            parent.Add(editor);
            editor.Focus();
            test.Renderer.KeyDown += (_, key) => calls.Add($"host:{key.Key}:{key.DefaultPrevented}");
            editor.KeyDown += (_, key) => calls.Add($"widget:{key.Key}:{key.DefaultPrevented}");
            map.RegisterLayer(new() { Target = parent, Priority = 10, TargetMode = KeymapTargetMode.Focus,
                Bindings = [Record("x", "exact", calls)] });
            map.RegisterLayer(new() { Target = parent, Bindings =
            [
                Binding.FromText("x", context =>
                {
                    Assert.IsTrue(test.Renderer.CheckAccess());
                    Assert.AreSame(editor, context.Event.Original.Target);
                    calls.Add(context.Event.Original.Kind.ToString());
                    return CommandStatus.Handled;
                }),
                Record("x", "release", calls) with { Kind = KeymapEventKind.Release },
                Binding.FromText("y", context => { context.Event.PreventDefault(); return CommandStatus.Handled; }) with { PreventDefault = false },
                Binding.FromText("f2", _ => { parent.Focus(); return CommandStatus.Handled; }),
                Binding.FromText("f3", _ => { parent.Dispose(); return CommandStatus.Handled; }),
            ] });
        });
        await test.Keyboard.PressKeyAsync("x");
        await test.Keyboard.PressKeyAsync("x", kind: KeyEventKind.Repeat);
        await test.Keyboard.PressKeyAsync("x", kind: KeyEventKind.Release);
        await test.Keyboard.PressKeyAsync("y");
        await test.Keyboard.PressKeyAsync("f2");
        await test.Keyboard.PressKeyAsync("x");
        await test.Keyboard.PressKeyAsync("f3");
        await test.Keyboard.PressKeyAsync("x");
        CollectionAssert.AreEqual(new[] { "Press", "Repeat", "release", "host:y:True", "widget:y:True", "exact", "host:x:False" }, calls);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task BaseLayoutFallbackPreservesDirectPriorityAndThePinnedDigitAndUnicodeRules(bool enabled)
    {
        await using TestRenderer test = await TestRenderer.CreateAsync(new() { KeyboardMode = TestKeyboardMode.Kitty });
        List<string> calls = [];
        await test.DispatchAsync(() =>
        {
            Map map = new OpenTuiKeymap(test.Renderer, baseLayoutFallback: enabled).Keymap;
            map.RegisterLayer(new() { Priority = 10, Bindings = [Record("ctrl+c", "C", calls), Record("ctrl+1", "1", calls)] });
            map.RegisterLayer(new() { Bindings = [Record("ctrl+ㅎ", "direct", calls), Record("ctrl+j", "J", calls)] });
        });
        await Report("ㅊ", 'c');
        await Report("с", 'C');
        await Report("𠀀", 'c');
        await Report("&", '1');
        await Report("ㅎ", 'c');
        await Report("j", 'c');
        await Report("~", 'c');
        await Report("ㅊ", ' ');
        CollectionAssert.AreEqual(enabled ? new[] { "C", "C", "C", "1", "direct", "J" } : new[] { "direct", "J" }, calls);

        Task Report(string typed, char baseKey) => test.SendInputAsync(Encoding.ASCII.GetBytes(FormattableString.Invariant(
            $"\x1b[{Rune.GetRuneAt(typed, 0).Value}::{(int)baseKey};5u")));
    }

    [TestMethod]
    public async Task ParserAddonsComposeAndFreezeWhenLayersAreCompiled()
    {
        await using TestRenderer test = await TestRenderer.CreateAsync(new() { KeyboardMode = TestKeyboardMode.Kitty });
        List<string> calls = [];
        List<string> diagnostics = [];
        KeyModifiers mod = default;
        Map map = null!;
        await test.DispatchAsync(() =>
        {
            map = new(new OpenTuiKeymapHost(test.Renderer));
            map.Diagnostic += diagnostic => diagnostics.Add(diagnostic.Code);
            map.RegisterLayer(new() { Bindings = [Record("x", "without-parser", calls)] });
            map.RegisterDefaultKeys();
            map.RegisterLayer(new() { Bindings = [Record("ctrl+x ctrl+s", "without-emacs", calls)] });
            using IDisposable emacs = map.RegisterEmacsBindings();
            using IDisposable comma = map.RegisterCommaBindings();
            using IDisposable primary = map.RegisterModBindings();
            using IDisposable aliases = map.RegisterAliasesField();
            mod = map.HostMetadata.PrimaryModifier == KeymapModifiers.Super ? KeyModifiers.Super : KeyModifiers.Control;
            Assert.AreEqual(KeymapCapability.Supported, map.HostMetadata.GetCapability(KeymapModifiers.Super));
            map.RegisterLayer(new()
            {
                Fields = new Dictionary<string, object?> { ["aliases"] = new Dictionary<string, string> { ["K"] = "Q" } },
                Bindings =
                [
                    Record("f12left", "compact", calls), Record("mod+x ctrl+s, ctrl+K", "expanded", calls),
                    Record("ctrl + plus", "plus", calls), Record("comma", "comma", calls), Record(" ", "space", calls),
                    Record("meta+m", "meta", calls), Record("option+m", "alt", calls), Record("f5, ,f6", "invalid", calls),
                    Record("𠀀", "scalar", calls),
                ],
            });
        });
        await test.Keyboard.PressKeyAsync("f12");
        await test.Keyboard.PressKeyAsync("left");
        await test.Keyboard.PressKeyAsync("x", mod);
        await test.Keyboard.PressKeyAsync("s", KeyModifiers.Control);
        await test.Keyboard.PressKeyAsync("k", KeyModifiers.Control);
        await test.Keyboard.PressKeyAsync("q", KeyModifiers.Control);
        await test.Keyboard.PressKeyAsync("+", KeyModifiers.Control);
        await test.Keyboard.TypeTextAsync(", 𠀀");
        await test.Keyboard.PressKeyAsync("m", KeyModifiers.Meta);
        await test.Keyboard.PressKeyAsync("m", KeyModifiers.Alt);
        await test.Keyboard.PressKeyAsync("f5");
        CollectionAssert.AreEqual(new[] { "compact", "expanded", "expanded", "expanded", "plus", "comma", "space", "scalar", "meta", "alt" }, calls);
        CollectionAssert.AreEqual(new[] { "invalid-binding", "invalid-binding", "invalid-binding" }, diagnostics);
        var snapshot = await test.ReadAsync(() => map.GetGraphSnapshot());
        Assert.IsTrue(snapshot.Layers.Single().Bindings.Any(binding => binding.Binding.Display == "mod+x ctrl+s"));
    }

    [TestMethod]
    public async Task TypedAliasDestinationsUseTheDefaultParsersCanonicalNames()
    {
        await using TestRenderer test = await TestRenderer.CreateAsync();
        List<string> calls = [];
        await test.DispatchAsync(() =>
        {
            Map map = new OpenTuiKeymap(test.Renderer).Keymap;
            map.RegisterAliasesField();
            map.RegisterLayer(new()
            {
                Fields = new Dictionary<string, object?> { ["aliases"] = new Dictionary<string, string> { ["myenter"] = " Return ", ["myplus"] = "PLUS" } },
                Bindings =
                [
                    new(new(new KeyStroke("myenter")), _ => { calls.Add("enter"); return CommandStatus.Handled; }),
                    new(new(new KeyStroke("myplus", KeymapModifiers.Control)), _ => { calls.Add("plus"); return CommandStatus.Handled; }),
                ],
            });
        });
        await test.Keyboard.PressKeyAsync("enter");
        await test.Keyboard.PressKeyAsync("+", KeyModifiers.Control);
        CollectionAssert.AreEqual(new[] { "enter", "plus" }, calls);
    }

    [TestMethod]
    public async Task ExAliasesArgumentValidationAndEnabledMetadataUseTheCommandCatalog()
    {
        await using TestRenderer test = await TestRenderer.CreateAsync();
        Map map = null!;
        ExCommandPayload? last = null;
        IDisposable ex = null!;
        bool enabled = false;
        await test.DispatchAsync(() =>
        {
            map = new OpenTuiKeymap(test.Renderer).Keymap;
            ex = map.RegisterExCommands();
            map.RegisterLayer(new()
            {
                Commands = [new("write", context =>
                {
                    last = (ExCommandPayload)context.Payload!;
                    Assert.AreEqual("excommands", context.Command?.Namespace);
                    return CommandStatus.Handled;
                }) { Namespace = "excommands", Fields = new Dictionary<string, object?>
                {
                    ["aliases"] = new[] { "w" }, ["nargs"] = "1", ["enabled"] = (Func<bool>)(() => enabled),
                    ["title"] = "  Write a file ", ["custom"] = 42,
                } }],
                Bindings = [Binding.FromText("f2", ":w file") with { Fields = new Dictionary<string, object?> { ["desc"] = "  Write file  ", ["group"] = "Files" } }],
            });
            Assert.AreEqual(CommandStatus.Disabled, map.DispatchCommand(":w file").Status);
            Assert.AreEqual(CommandStatus.InvalidArguments, map.RunCommand(":w").Status);
            Assert.AreEqual(CommandStatus.InvalidArguments, map.RunCommand(":w two words").Status);
            Assert.IsNull(last);
            enabled = true;
            Assert.IsTrue(map.DispatchCommand("  :write  report  ", new() { Payload = 7 }).Handled);
            Assert.AreEqual(":write  report", last?.Raw);
            Assert.AreEqual(7, last?.Payload);
            CommandEntry alias = map.GetCommandEntries(new() { Search = "w", SearchIn = ["name"] }).First(command => command.Command.Name == ":w");
            Assert.AreEqual("Write a file", alias.Command.Attributes["title"]);
            Assert.AreEqual(42, alias.Command.GetField("custom"));
            Assert.AreEqual("Write file", alias.Bindings.Single().Attributes["desc"]);
        });
        await test.Keyboard.PressKeyAsync("f2");
        CollectionAssert.AreEqual(new[] { "file" }, last!.Args.ToArray());
        await test.DispatchAsync(() =>
        {
            ex.Dispose();
            Assert.AreEqual(CommandStatus.InvalidArguments, map.DispatchCommand(":w file").Status);
        });
    }

    [TestMethod]
    public async Task LastExRegistrationInvalidatesPendingInputAndNotifiesStateObservers()
    {
        await using TestRenderer test = await TestRenderer.CreateAsync();
        Map map = null!;
        IDisposable first = null!, second = null!;
        List<string?> pending = [];
        int changes = 0;
        await test.DispatchAsync(() =>
        {
            map = new OpenTuiKeymap(test.Renderer).Keymap;
            first = map.RegisterExCommands();
            second = map.RegisterExCommands();
            map.RegisterLayer(new() { Commands = [new(":write", _ => CommandStatus.Handled)],
                Bindings = [Binding.FromText("gg", ":write file")] });
            map.PendingSequenceChanged += sequence => pending.Add(sequence?.ToString());
            map.StateChanged += () => changes++;
        });
        await test.Keyboard.TypeTextAsync("g");
        await test.DispatchAsync(first.Dispose);
        CollectionAssert.AreEqual(new string?[] { "g" }, pending);
        Assert.AreEqual(1, changes);
        await test.DispatchAsync(second.Dispose);
        // Inspect the notifications before querying anything that might revalidate pending input on read.
        CollectionAssert.AreEqual(new string?[] { "g", null }, pending);
        Assert.AreEqual(2, changes);
        await test.DispatchAsync(() => map.RegisterExCommands());
        Assert.AreEqual(3, changes);
        await test.Keyboard.TypeTextAsync("g");
        Assert.AreEqual("g", await test.ReadAsync(() => map.PendingSequence?.ToString()));
    }

    [TestMethod]
    public async Task TimedLeaderResolvesLateTokensAndClearsOnOwnerAfterAdvanceFocusDisposalAndShutdown()
    {
        await using TestRenderer test = await TestRenderer.CreateAsync();
        ManualTimeProvider timerClock = new();
        List<string> transitions = [];
        List<string> calls = [];
        List<KeymapDiagnostic> diagnostics = [];
        Map map = null!;
        TextareaRenderable editor = null!;
        IDisposable leader = null!;
        TimeSpan timeout = TimeSpan.FromMilliseconds(120);
        await test.DispatchAsync(() =>
        {
            editor = new(test.Renderer.Context);
            test.Renderer.Root.Add(editor);
            editor.Focus();
            map = new OpenTuiKeymap(test.Renderer, new() { TimeProvider = timerClock }).Keymap;
            map.Diagnostic += diagnostics.Add;
            map.RegisterLayer(new() { Bindings = [Record("<leader>xy", "complete", calls)] });
            Assert.AreEqual("leader", map.GetGraphSnapshot().Layers.Single().UnresolvedBindings.Single().MissingTokens.Single());
            leader = Register();
        });
        await test.Keyboard.PressKeyAsync("f4");
        Assert.AreEqual("f4", await test.ReadAsync(() => map.PendingSequence?.ToString()));
        timerClock.Advance(timeout - TimeSpan.FromMilliseconds(1));
        await test.Keyboard.PressKeyAsync("x");
        timerClock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.AreEqual("f4 x", await test.ReadAsync(() => map.PendingSequence?.ToString()));
        await test.Keyboard.PressKeyAsync("y");
        await test.Keyboard.PressKeyAsync("f4");
        timerClock.Advance(timeout);
        Assert.IsNull(await test.ReadAsync(() => map.PendingSequence));
        await test.Keyboard.PressKeyAsync("f4");
        await test.DispatchAsync(editor.Blur);
        Assert.IsNull(await test.ReadAsync(() => map.PendingSequence));
        await test.Keyboard.PressKeyAsync("f4");
        await test.DispatchAsync(() => { leader.Dispose(); leader = Register(); });
        await test.Keyboard.PressKeyAsync("f4");
        await test.DisposeAsync();
        timerClock.Advance(timeout);
        CollectionAssert.AreEqual(new[] { "complete" }, calls);
        CollectionAssert.AreEqual(Enumerable.Repeat(new[] { "arm", "disarm" }, 5).SelectMany(pair => pair).ToArray(), transitions);
        Assert.AreEqual("unknown-token", diagnostics.Single().Code);

        IDisposable Register() => map.RegisterTimedLeader(new("f4"), timeout, onArm: () => Mark("arm"), onDisarm: () => Mark("disarm"));
        void Mark(string name)
        {
            Assert.IsTrue(test.Renderer.CheckAccess());
            transitions.Add(name);
        }
    }

    [TestMethod]
    public async Task TimedLeaderCanClearFromOnArmWithoutReorderingCoreNotifications()
    {
        await using TestRenderer test = await TestRenderer.CreateAsync();
        List<string> calls = [];
        await test.DispatchAsync(() =>
        {
            Map map = new OpenTuiKeymap(test.Renderer).Keymap;
            map.Dispatched += trace => calls.Add(trace.Phase.ToString());
            map.PendingSequenceChanged += sequence => calls.Add(sequence is null ? "pending cleared" : "pending set");
            map.RegisterTimedLeader(new("f4"), onArm: () => { calls.Add("arm"); map.ClearPendingSequence(); },
                onDisarm: () => calls.Add("disarm"));
            map.RegisterLayer(new() { Bindings = [Record("<leader>x", "unexpected command", calls)] });
        });
        await test.Keyboard.PressKeyAsync("f4");
        await test.Keyboard.TypeTextAsync("x");
        CollectionAssert.AreEqual(new[] { "SequenceStart", "pending set", "arm", "SequenceClear", "pending cleared", "disarm" }, calls);
    }

    [TestMethod]
    public async Task NeovimTimeoutSelectsTheExactOrContinuationAndIsRetiredWithItsRegistration()
    {
        await using TestRenderer test = await TestRenderer.CreateAsync();
        Map map = null!;
        IDisposable neovim = null!;
        List<string> calls = [];
        List<string> errors = [];
        await test.DispatchAsync(() =>
        {
            map = new OpenTuiKeymap(test.Renderer).Keymap;
            map.Diagnostic += diagnostic => errors.Add(diagnostic.Code);
            neovim = map.RegisterNeovimDisambiguation();
            map.RegisterLayer(new() { Bindings = [Record("g", "exact", calls), Record("gg", "long", calls)] });
        });
        await test.Keyboard.TypeTextAsync("g");
        await test.AdvanceAsync(TimeSpan.FromMilliseconds(299));
        Assert.HasCount(0, calls);
        await test.AdvanceAsync(TimeSpan.FromMilliseconds(1));
        await test.Keyboard.TypeTextAsync("gg");
        await test.Keyboard.TypeTextAsync("g");
        await test.DispatchAsync(neovim.Dispose);
        await test.AdvanceAsync(TimeSpan.FromMilliseconds(300));
        Assert.IsNull(await test.ReadAsync(() => map.PendingSequence));
        await test.Keyboard.TypeTextAsync("g");
        CollectionAssert.AreEqual(new[] { "exact", "long", "exact" }, calls);
        CollectionAssert.AreEqual(new[] { "ambiguous-binding" }, errors);
    }

    [TestMethod]
    [DataRow(100, 200, 0)]
    [DataRow(200, 100, 1)]
    public async Task OverdueLeaderAndAmbiguityTimersUseTheEarlierDeadline(int leaderMs, int ambiguityMs, int expected)
    {
        await using TestRenderer test = await TestRenderer.CreateAsync();
        Map map = null!;
        int exact = 0;
        await test.DispatchAsync(() =>
        {
            map = new OpenTuiKeymap(test.Renderer).Keymap;
            map.RegisterTimedLeader(new("f4"), TimeSpan.FromMilliseconds(leaderMs));
            map.RegisterNeovimDisambiguation(TimeSpan.FromMilliseconds(ambiguityMs));
            map.RegisterLayer(new() { Bindings = [Binding.FromText("f4", _ => { exact++; return CommandStatus.Handled; }),
                Binding.FromText("<leader>x", _ => CommandStatus.Handled)] });
        });
        await test.Keyboard.PressKeyAsync("f4");
        await test.AdvanceAsync(TimeSpan.FromMilliseconds(300));
        Assert.AreEqual(expected, exact);
        Assert.IsNull(await test.ReadAsync(() => map.PendingSequence));
    }

    [TestMethod]
    public async Task GraphExplainsFocusConditionsResolutionShadowingAndCapturedPath()
    {
        await using TestRenderer test = await TestRenderer.CreateAsync();
        Map map = null!;
        BoxRenderable target = null!, detached = null!;
        List<KeymapDiagnostic> warnings = [];
        await test.DispatchAsync(() =>
        {
            map = new OpenTuiKeymap(test.Renderer).Keymap;
            target = new(test.Renderer.Context) { Focusable = true };
            detached = new(test.Renderer.Context);
            test.Renderer.Root.Add(target);
            map.Diagnostic += warnings.Add;
            map.RegisterDeadBindingWarnings();
            using IDisposable duplicate = map.RegisterDeadBindingWarnings();
            map.RegisterUnresolvedCommandWarnings();
            map.RegisterLayer(new()
            {
                Commands = [new("save", _ => CommandStatus.Handled), new("disabled", _ => CommandStatus.Handled)
                    { Fields = new Dictionary<string, object?> { ["enabled"] = false } }],
                Bindings = [Binding.FromText("s", "save"), Binding.FromText("g"), Binding.FromText("gg", "save"),
                    Binding.FromText("u", "unresolved"), Binding.FromText("d", "disabled"), Binding.FromText("c")],
            });
            map.RegisterLayer(new() { Target = target, Priority = 10, Commands = [new("save", _ => CommandStatus.Handled)],
                Bindings = [Binding.FromText("s", "save")] });
            map.RegisterLayer(new() { Target = detached, Commands = [new("temporary", _ => CommandStatus.Handled)] });
            detached.Dispose();
            var noFocus = map.GetGraphSnapshot();
            Assert.HasCount(2, noFocus.Layers);
            Assert.AreEqual(KeymapInactiveReason.Focus, noFocus.Layers[0].Commands[0].Reasons);
            var projected = map.GetGraphSnapshot(new(target), includeTargets: false);
            Assert.IsNull(projected.Focused);
            Assert.IsNull(projected.Layers[0].Layer.Target);
            Assert.IsTrue(projected.Layers[0].Active);
            Assert.IsNull(test.Renderer.Focused);
            Assert.AreEqual(KeymapInactiveReason.Shadowed, projected.Layers[1].Bindings[0].Reasons);
            Assert.AreEqual(KeymapInactiveReason.CommandUnresolved, projected.Layers[1].Bindings[3].Reasons);
            Assert.AreEqual(KeymapInactiveReason.CommandDisabled, projected.Layers[1].Bindings[4].Reasons);
            target.Focus();
        });
        await test.Keyboard.PressKeyAsync("g");
        var pending = await test.ReadAsync(() => map.GetGraphSnapshot());
        Assert.AreSame(target, pending.Focused);
        Assert.AreEqual("g", pending.PendingSequence?.ToString());
        Assert.AreEqual("g", pending.ActiveKeys.Single().Stroke.Name);
        var node = pending.Layers[1].Nodes.Single(node => node.Pending);
        Assert.IsTrue(node.PendingPath);
        Assert.AreEqual("g", node.Sequence?.ToString());
        Assert.AreEqual(1, node.ExactBindings.Single());
        Assert.AreEqual("g", pending.Layers[1].Bindings[1].Binding.Display);
        var explicitCurrent = await test.ReadAsync(() => map.GetGraphSnapshot(new(target)));
        Assert.AreSame(pending.PendingSequence, explicitCurrent.PendingSequence);
        Assert.IsTrue(explicitCurrent.Layers[1].Nodes.Single(candidate => candidate.Pending).PendingPath);
        Assert.IsNull(await test.ReadAsync(() => map.GetGraphSnapshot(new KeymapFocus<Renderable>(null)).PendingSequence));
        Assert.AreSame(pending.PendingSequence, await test.ReadAsync(() => map.PendingSequence));
        CollectionAssert.AreEqual(new[] { "unresolved-command", "dead-binding" }, warnings.Select(warning => warning.Code).ToArray());
        Assert.IsTrue(warnings.All(warning => !warning.IsError && warning.LayerOrder is not null && warning.Binding is not null));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task GraphReachabilityAgreesWithDispatchWhenAnEarlierExactCanBlockALowerPrefix(bool fallthrough)
    {
        await using TestRenderer test = await TestRenderer.CreateAsync();
        List<string> calls = [];
        await test.DispatchAsync(() =>
        {
            Map map = new OpenTuiKeymap(test.Renderer).Keymap;
            map.RegisterLayer(new() { Bindings = [Record("gg", "continuation", calls)] });
            map.RegisterLayer(new() { Priority = 10, Bindings = [Record("g", "exact", calls) with { Fallthrough = fallthrough }] });
            var layer = map.GetGraphSnapshot().Layers[1];
            Assert.IsTrue(layer.Bindings.Single().Active);
            Assert.AreEqual(fallthrough ? KeymapInactiveReason.None : KeymapInactiveReason.Shadowed, layer.Bindings.Single().Reasons);
            Assert.AreEqual(fallthrough, layer.Nodes.Single(node => node.Sequence?.Count == 1).Reachable);
        });
        await test.Keyboard.TypeTextAsync("gg");
        CollectionAssert.AreEqual(fallthrough ? new[] { "exact", "continuation" } : new[] { "exact", "exact" }, calls);
    }

    [TestMethod]
    public async Task AdvisoryWarningsAreDeduplicatedWhenALeaderChangesItsStroke()
    {
        await using TestRenderer test = await TestRenderer.CreateAsync();
        List<KeymapDiagnostic> diagnostics = [];
        await test.DispatchAsync(() =>
        {
            Map map = new OpenTuiKeymap(test.Renderer).Keymap;
            map.Diagnostic += diagnostics.Add;
            map.RegisterDeadBindingWarnings();
            map.RegisterUnresolvedCommandWarnings();
            IDisposable original = map.RegisterLeader(new("f4"));
            map.RegisterLayer(new() { Bindings = [Binding.FromText("<leader>d"), Binding.FromText("<leader>u", "missing")] });
            original.Dispose();
            map.RegisterLeader(new("f5"));
            Assert.IsTrue(map.GetGraphSnapshot().Layers.Single().Bindings.All(binding => binding.Binding.Sequence[0].Name == "f5"));
        });
        CollectionAssert.AreEqual(new[] { "dead-binding", "unresolved-command" }, diagnostics
            .Where(diagnostic => diagnostic.Code != "unknown-token").Select(diagnostic => diagnostic.Code).ToArray());
    }

    [TestMethod]
    public async Task RendererStopInterruptsFallthroughWithinTheSameLayerAndLaterDelivery()
    {
        await using TestRenderer test = await TestRenderer.CreateAsync();
        List<string> calls = [];
        await test.DispatchAsync(() =>
        {
            Map map = new OpenTuiKeymap(test.Renderer).Keymap;
            test.Renderer.KeyDown += (_, _) => calls.Add("renderer");
            map.InterceptAfter(_ => calls.Add("after"));
            map.RegisterLayer(new() { Bindings = [Record("f2", "lower layer", calls)] });
            map.RegisterLayer(new() { Bindings =
            [
                Binding.FromText("f2", _ => { calls.Add("stop"); test.Renderer.Stop(); return CommandStatus.Handled; }) with
                    { Fallthrough = true, PreventDefault = false },
                Record("f2", "same layer", calls),
            ] });
        });
        await test.Keyboard.PressKeyAsync("f2");
        CollectionAssert.AreEqual(new[] { "stop" }, calls);
    }

    [TestMethod]
    public async Task PhysicalFallthroughCannotRetargetAnEditorCommandButProgrammaticDispatchUsesLiveFocus()
    {
        await using TestRenderer test = await TestRenderer.CreateAsync();
        Map map = null!;
        TextareaRenderable first = null!, second = null!;
        await test.DispatchAsync(() =>
        {
            var renderer = test.Renderer;
            first = new(renderer.Context) { Text = "abc" };
            second = new(renderer.Context) { Text = "xyz" };
            renderer.Root.Add(first);
            renderer.Root.Add(second);
            first.Focus();
            first.GotoBufferEnd();
            second.GotoBufferEnd();
            OpenTuiKeymap integration = new(renderer);
            integration.RegisterEditBufferCommands();
            map = integration.Keymap;
            map.RegisterLayer(new() { Bindings =
            [
                Binding.FromText("f2", _ => { second.Focus(); return CommandStatus.Handled; }) with { Fallthrough = true },
                Binding.FromText("f2", "input.backspace"),
            ] });
        });
        await test.Keyboard.PressKeyAsync("f2");
        await test.DispatchAsync(() =>
        {
            Assert.AreSame(second, test.Renderer.Focused);
            Assert.AreEqual("abc", first.Text);
            Assert.AreEqual("xyz", second.Text);
            Assert.IsTrue(map.DispatchCommand("input.backspace").Handled);
            Assert.AreEqual("xy", second.Text);
        });
    }

    [TestMethod]
    public async Task ManagedTextareaOverridesSuspendOnlyItsMappingsAndRestoreDefaultsOnDisposal()
    {
        await using TestRenderer test = await TestRenderer.CreateAsync(new() { KeyboardMode = TestKeyboardMode.Kitty });
        TextareaRenderable first = null!, second = null!;
        InputRenderable input = null!;
        OpenTuiKeymap integration = null!;
        List<string> actions = [];
        int submits = 0;
        await test.DispatchAsync(() =>
        {
            var renderer = test.Renderer;
            first = new(renderer.Context) { Text = "abc", KeyBindings = [new("f5", TextareaAction.DeleteLine)] };
            second = new(renderer.Context) { Text = "abc" };
            input = new(renderer.Context);
            input.Submitted += (_, _) => submits++;
            renderer.Root.Add(first);
            renderer.Root.Add(second);
            renderer.Root.Add(input);
            integration = new(renderer);
            integration.Keymap.Dispatched += trace =>
            {
                if (trace.Phase == KeymapDispatchPhase.BindingExecute) actions.Add(trace.Binding!.Command!);
            };
            integration.RegisterTextarea(first, [Binding.FromText("right", "input.move.left") with { PreventDefault = false }]);
            first.Focus();
            first.GotoBufferEnd();
        });
        await test.Keyboard.PressKeyAsync("right"); // Non-consuming keymap action must not also reach built-in Right.
        Assert.AreEqual(2u, await test.ReadAsync(() => first.CursorOffset));
        await test.Keyboard.PressKeyAsync("f5");
        await test.Keyboard.TypeTextAsync("a");
        await test.Keyboard.PasteAsync("界\nX");
        Assert.AreEqual("a界\nX", await test.ReadAsync(() => first.Text));
        await test.DispatchAsync(() => { second.Focus(); second.GotoBufferEnd(); });
        await test.Keyboard.PressKeyAsync("left");
        Assert.AreEqual(2u, await test.ReadAsync(() => second.CursorOffset));
        await test.DispatchAsync(input.Focus);
        await test.Keyboard.PressKeyAsync("enter");
        Assert.AreEqual(1, submits);
        await test.DispatchAsync(() => { integration.Dispose(); first.Focus(); first.GotoBufferHome(); });
        await test.Keyboard.PressKeyAsync("right");
        Assert.AreEqual(1u, await test.ReadAsync(() => first.CursorOffset));
        CollectionAssert.AreEqual(new[] { "input.move.left", "input.delete.line" }, actions);
    }

    [TestMethod]
    public async Task EditingCommandsWorkForBareEditBufferAndRejectUnsupportedSubmit()
    {
        await using TestRenderer test = await TestRenderer.CreateAsync();
        EditBufferRenderable editor = null!;
        await test.DispatchAsync(() =>
        {
            var renderer = test.Renderer;
            editor = new(renderer.Context) { Text = "first\nlast", Focusable = true };
            renderer.Root.Add(editor);
            editor.Focus();
            var integration = new OpenTuiKeymap(renderer);
            integration.RegisterEditBufferCommands();
            integration.Keymap.RegisterLayer(new() { Bindings = [Binding.FromText("dd", "input.delete.line")] });
            Assert.AreEqual(CommandStatus.Rejected, integration.Keymap.DispatchCommand("input.submit").Status);
            Assert.IsTrue(integration.Keymap.DispatchCommand("input.buffer.home").Handled);
        });
        await test.Keyboard.TypeTextAsync("dd");
        Assert.AreEqual("last", await test.ReadAsync(() => editor.Text));
    }

    private static Binding Record(string keys, string label, List<string> calls) => Binding.FromText(keys, _ =>
    {
        calls.Add(label);
        return CommandStatus.Handled;
    });
}
