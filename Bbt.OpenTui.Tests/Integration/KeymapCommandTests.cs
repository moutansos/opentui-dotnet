using Bbt.OpenTui.Keymap;
using Bbt.OpenTui.Renderables;
using Command = Bbt.OpenTui.Keymap.KeymapCommand<Bbt.OpenTui.Renderables.Renderable, Bbt.OpenTui.Tests.Integration.KeymapTests.TerminalKey>;
using Engine = Bbt.OpenTui.Keymap.Keymap<Bbt.OpenTui.Renderables.Renderable, Bbt.OpenTui.Tests.Integration.KeymapTests.TerminalKey>;

namespace Bbt.OpenTui.Tests.Integration;

public sealed partial class KeymapTests
{
    [TestMethod]
    [DataRow("run", true)]
    [DataRow("dispatch", true)]
    [DataRow("binding", true)]
    [DataRow("run", false)]
    [DataRow("dispatch", false)]
    [DataRow("binding", false)]
    public async Task FrozenCommandChainsSkipDestroyedTargetsButKeepOtherCandidates(string entryPoint, bool reportsDestruction)
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        TestRenderer test = fixture.Test;
        Engine map = fixture.Map;
        List<string> calls = [];
        CommandContext<Renderable, TerminalKey>? survivor = null;
        Renderable parent = null!, doomed = null!;
        await test.DispatchAsync(() =>
        {
            fixture.Host.ReportsTargetDestruction = reportsDestruction;
            parent = fixture.Box(test.Renderer.Root);
            doomed = fixture.Box(parent);
            Renderable other = fixture.Box(test.Renderer.Root);
            doomed.Focus();
            map.SetData("enabled", true);
            map.RegisterCommandField<bool>("enabled", (value, field) => field.Require("enabled", value));
            map.RegisterLayer(new()
            {
                Target = parent,
                Commands = [new("select", context =>
                {
                    calls.Add("survivor");
                    survivor = context;
                    return CommandStatus.Handled;
                }) { Fields = Fields("enabled", true) }],
            });
            map.RegisterLayer(new()
            {
                Priority = 1,
                Target = doomed,
                Commands = [new("select", _ => { calls.Add("destroyed"); return CommandStatus.Handled; })],
            });
            map.RegisterLayer(new()
            {
                Priority = 2,
                Commands = [new("select", context =>
                {
                    calls.Add("reject");
                    doomed.Dispose();
                    other.Focus();
                    context.Keymap.SetData("enabled", false);
                    return CommandStatus.Rejected;
                })],
                Bindings = [new(KeySequence.Literal("x"), "select")],
            });
        });

        if (entryPoint == "binding") await test.Keyboard.PressKeyAsync("x");
        else Assert.IsTrue(await test.ReadAsync(() => (entryPoint == "run" ? map.RunCommand("select") : map.DispatchCommand("select")).Handled));

        CollectionAssert.AreEqual(new[] { "reject", "survivor" }, calls);
        Assert.IsNotNull(survivor);
        Assert.AreSame(doomed, survivor.Focused);
        Assert.AreSame(parent, survivor.Target);
        Assert.AreEqual(true, survivor.Data["enabled"]);
        Assert.AreEqual(false, await test.ReadAsync(() => map.Data["enabled"]));
        Assert.AreEqual(reportsDestruction ? 2 : 3,
            await test.ReadAsync(() => map.GetCommands(new() { Visibility = CommandVisibility.Registered }).Count));
        Assert.AreEqual(0, fixture.Diagnostics.Count);
    }

    [TestMethod]
    public async Task NamedInvocationFreezesEligibilityAndDataBeforeAnyHandlerRuns()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        TestRenderer test = fixture.Test;
        Engine map = fixture.Map;
        List<string> calls = [];
        List<KeymapDispatchReason> outcomes = [];
        bool gate = false;
        await test.DispatchAsync(() =>
        {
            map.RegisterCommandField<bool>("mode", (required, field) => field.Require("mode", required));
            map.RegisterCommandField<bool>("gate", (_, field) => field.ActiveWhen(_ => gate));
            map.RegisterLayer(new()
            {
                Commands = [new("save", context =>
                {
                    calls.Add($"lower:{context.Data["mode"]}");
                    return CommandStatus.Handled;
                }) { Fields = new Dictionary<string, object?> { ["mode"] = true, ["gate"] = true } }],
            });
            CommandStatus Reject(CommandContext<Renderable, TerminalKey> context)
            {
                calls.Add($"reject:{context.Data["mode"]}");
                context.Keymap.SetData("mode", true);
                gate = true;
                return CommandStatus.Rejected;
            }
            map.RegisterLayer(new()
            {
                Commands = [new("save", Reject), new("external", Reject)],
                Bindings = [new(KeySequence.Literal("x"), "save")],
            });
            map.RegisterCommandResolver(context => context.Name == "external" && gate && Equals(context.Data["mode"], true)
                ? new(new("resolved", invocation =>
                {
                    calls.Add($"resolver:{invocation.Data["mode"]}");
                    return CommandStatus.Handled;
                })) : null);
            map.InterceptAfter(after => outcomes.Add(after.Reason));

            map.SetData("mode", false);
            Assert.AreEqual(CommandStatus.Rejected, map.DispatchCommand("save").Status);
            Assert.IsTrue(map.DispatchCommand("save").Handled);

            gate = false;
            map.SetData("mode", false);
            Assert.AreEqual(CommandStatus.Rejected, map.RunCommand("external").Status);
            Assert.IsTrue(map.RunCommand("external").Handled);

            gate = false;
            map.SetData("mode", false);
        });

        await test.Keyboard.TypeTextAsync("xx");
        CollectionAssert.AreEqual(new[] { "reject:False", "reject:True", "lower:True", "reject:False", "reject:True", "resolver:True",
            "reject:False", "reject:True", "lower:True" }, calls);
        CollectionAssert.AreEqual(new[] { KeymapDispatchReason.BindingRejected, KeymapDispatchReason.BindingHandled }, outcomes);
    }

    [TestMethod]
    public async Task ResolverErrorsBeatRejectionWithoutTurningFailedKeyResolutionIntoHandling()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        TestRenderer test = fixture.Test;
        Engine map = fixture.Map;
        List<KeymapDispatchReason> outcomes = [];
        List<string> hostKeys = [];
        InvalidOperationException failure = new("resolver failed");
        await test.DispatchAsync(() =>
        {
            map.RegisterLayer(new()
            {
                Commands = [new("reject", _ => CommandStatus.Rejected), new("handle", _ => CommandStatus.Handled)],
                Bindings = [new(KeySequence.Literal("x"), "reject"), new(KeySequence.Literal("y"), "missing"),
                    new(KeySequence.Literal("z"), "handle")],
            });
            map.RegisterCommandResolver(_ => throw failure);
            map.InterceptAfter(after => outcomes.Add(after.Reason));
            test.Renderer.KeyDown += (_, key) => hostKeys.Add(key.Key);
            Assert.AreEqual(CommandStatus.Error, map.RunCommand("reject").Status);
            Assert.AreEqual(CommandStatus.Error, map.DispatchCommand("reject").Status);
            Assert.IsTrue(map.DispatchCommand("handle").Handled);
        });

        await test.Keyboard.TypeTextAsync("xyz");
        CollectionAssert.AreEqual(new[] { KeymapDispatchReason.BindingRejected, KeymapDispatchReason.NoMatch, KeymapDispatchReason.BindingHandled }, outcomes);
        CollectionAssert.AreEqual(new[] { "x", "y" }, hostKeys);
        Assert.AreEqual(4, fixture.Diagnostics.Count);
        Assert.IsTrue(fixture.Diagnostics.All(item => item.Code == "command-resolver" && ReferenceEquals(item.Exception, failure)));
    }

    [TestMethod]
    public async Task InvalidSchemaEntriesDoNotRegisterAndEqualOutputsCanBeShared()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        TestRenderer test = fixture.Test;
        Engine map = fixture.Map;
        List<string> calls = [];
        object metadata = new();
        IReadOnlyDictionary<string, object?> differentRequirements = new Dictionary<string, object?> { ["first"] = true, ["second"] = false };
        await test.DispatchAsync(() =>
        {
            map.SetData("enabled", true);
            map.RegisterLayerField<bool>("first", (value, field) => field.Require("enabled", value));
            map.RegisterLayerField<bool>("second", (value, field) => field.Require("enabled", value));
            map.RegisterLayerField<bool>("throws", (_, _) => throw new InvalidOperationException("layer compiler failed"));
            map.RegisterBindingField<bool>("first", (value, field) => field.Require("enabled", value));
            map.RegisterBindingField<bool>("second", (value, field) => field.Require("enabled", value));
            map.RegisterCommandField<object>("first", (value, field) => field.Attribute("label", value));
            map.RegisterCommandField<object>("second", (value, field) => field.Attribute("label", value));

            map.RegisterLayer(new() { Fields = differentRequirements, Bindings = [Record("x", "invalid layer", calls)] });
            map.RegisterLayer(new() { Fields = Fields("throws", true), Bindings = [Record("y", "throwing layer", calls)] });
            map.RegisterLayer(new()
            {
                Commands = [new("valid", _ => CommandStatus.Handled)
                    { Fields = new Dictionary<string, object?> { ["first"] = metadata, ["second"] = metadata } },
                    new("invalid", _ => CommandStatus.Handled)
                    { Fields = new Dictionary<string, object?> { ["first"] = metadata, ["second"] = new object() } }],
                Bindings = [Record("z", "invalid binding", calls) with { Fields = differentRequirements },
                    Record("k", "valid binding", calls) with { Fields = new Dictionary<string, object?> { ["first"] = true, ["second"] = true } }],
            });
            Assert.AreEqual(CommandStatus.NotFound, map.RunCommand("invalid").Status);
            Assert.AreSame(metadata, map.GetCommands().Single().Attributes["label"]);
        });

        await test.Keyboard.TypeTextAsync("xyzk");
        CollectionAssert.AreEqual(new[] { "valid binding" }, calls);
        CollectionAssert.AreEqual(new[] { "invalid-layer", "invalid-layer", "invalid-command", "invalid-binding" },
            fixture.Diagnostics.Select(item => item.Code).ToArray());
        StringAssert.Contains(fixture.Diagnostics[0].Exception!.Message, "Field 'second': Conflicting keymap requirement for 'enabled'");
        StringAssert.Contains(fixture.Diagnostics[1].Exception!.Message, "layer compiler failed");
        StringAssert.Contains(fixture.Diagnostics[2].Exception!.Message, "Conflicting keymap attribute for 'label'");
    }

    [TestMethod]
    public async Task TransientResolverCommandsRejectReactiveFieldsAndCanUseDataRequirements()
    {
        TimeSpan timeout = TimeSpan.FromMilliseconds(300);
        await using Fixture fixture = await Fixture.CreateAsync(clock => new() { TimeProvider = clock, AmbiguityTimeout = timeout });
        TestRenderer test = fixture.Test;
        Engine map = fixture.Map;
        Gate gate = new(true);
        List<string> calls = [];
        List<string?> state = [];
        IDisposable reactive = null!;
        await test.DispatchAsync(() =>
        {
            map.SetData("enabled", true);
            map.RegisterCommandField<Gate>("gate", (value, field) => field.ActiveWhen(value));
            map.RegisterCommandField<bool>("enabled", (value, field) => field.Require("enabled", value));
            map.RegisterLayer(new() { Bindings = [Record("g", "single", calls), new(KeySequence.Literal("gg"), "long")] });
            reactive = map.RegisterCommandResolver(context => context.Name == "long"
                ? new(new("reactive", _ => CommandStatus.Handled) { Fields = Fields("gate", gate) }) : null);
            Assert.AreEqual(CommandStatus.Error, map.RunCommand("long").Status);
            Assert.AreEqual(0, gate.Subscriptions);
            Assert.IsFalse(map.GetActiveKeys().Single().Continues);
            Assert.IsTrue(fixture.Diagnostics.All(item => item.Code == "command-resolver" &&
                item.Exception?.Message.Contains("cannot use reactive matchers", StringComparison.Ordinal) == true));
            reactive.Dispose();
            map.RegisterCommandResolver(context => context.Name == "long"
                ? new(new("data-gated", _ => CommandStatus.Handled) { Fields = Fields("enabled", true) }) : null);
            map.PendingSequenceChanged += keys => state.Add(keys?.ToString());
        });

        await test.Keyboard.PressKeyAsync("g");
        Assert.AreEqual("g", await test.ReadAsync(() => map.PendingSequence?.ToString()));
        await test.DispatchAsync(() => map.SetData("enabled", false));
        await test.AdvanceAsync(timeout);
        CollectionAssert.AreEqual(new string?[] { "g", null }, state);
        Assert.AreEqual(0, calls.Count);
    }

    [TestMethod]
    public async Task MetadataSearchMatchesScalarArrayMembersAndSkipsArbitraryObjectsOrCycles()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        Engine map = fixture.Map;
        await fixture.Test.DispatchAsync(() =>
        {
            object?[] cyclic = new object?[4];
            cyclic[0] = cyclic;
            cyclic[1] = new[] { "file", "write" };
            cyclic[2] = new object[] { 12.5m, true };
            cyclic[3] = new NamedMetadata();
            map.RegisterCommandField<object>("tokens", (value, field) => field.Attribute("tags", value));
            map.RegisterLayer(new()
            {
                Commands = [new("save", _ => CommandStatus.Handled) { Fields = Fields("tags", cyclic) },
                    new("open", _ => CommandStatus.Handled) { Fields = Fields("tokens", new[] { "file", "read" }) }],
            });
            string[] Search(string value) => map.GetCommandEntries(new() { Search = value, SearchIn = ["tags"] })
                .Select(entry => entry.Command.Name).ToArray();
            CollectionAssert.AreEqual(new[] { "save", "open" }, Search(" FILE "));
            CollectionAssert.AreEqual(new[] { "save" }, Search("WRIT"));
            CollectionAssert.AreEqual(new[] { "save" }, Search("12.5"));
            CollectionAssert.AreEqual(new[] { "save" }, Search("TRUE"));
            Assert.AreEqual(0, Search("filewrite").Length);
            Assert.AreEqual(0, Search("object-label").Length);
        });
    }

    private sealed class NamedMetadata
    {
        public override string ToString() => "object-label";
    }

    [TestMethod]
    public async Task CatalogDistinguishesReachableActiveAndRegisteredAndQueriesMetadataBeforeAttachingBindings()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        TestRenderer test = fixture.Test;
        Engine map = fixture.Map;
        List<string> executed = [];
        await test.DispatchAsync(() =>
        {
            Renderable panel = fixture.Box(test.Renderer.Root);
            map.RegisterCommandField<string>("label", (label, field) => field.Attribute("title", label));
            Command Make(string name, string title, string area, CommandStatus status = CommandStatus.Handled) =>
                new(name, context =>
                {
                    executed.Add($"{title}:{context.Event.Stroke}:{context.Payload}");
                    if (title == "Panel Save") Assert.AreSame(panel, context.Target);
                    return status;
                }) { Namespace = area, Fields = Fields("label", title) };

            map.RegisterLayer(new()
            {
                Commands = [Make("save", "Global Save", "file"), Make("quit", "Quit", "app"), Make("info", "Info", "app")],
                Bindings = [new(KeySequence.Literal("x"), "save"), new(KeySequence.Literal("q"), "quit")],
            });
            map.RegisterLayer(new()
            {
                Target = panel,
                Commands = [Make(" save ", "Panel Save", "file", CommandStatus.Rejected), Make("panel.close", "Close", "panel")],
                Bindings = [new(KeySequence.Literal("l"), "save")],
            });

            Assert.AreEqual(CommandStatus.Inactive, map.DispatchCommand("panel.close").Status);
            Assert.IsTrue(map.RunCommand("panel.close").Handled);
            Assert.AreEqual("Global Save", map.GetCommands()[0].GetField("title"));
            Assert.AreEqual("Panel Save", map.GetCommands(new() { Visibility = CommandVisibility.Registered })[3].GetField("title"));
            CollectionAssert.AreEqual(new[] { "x" }, BindingKeys(map.GetCommandBindings(["save"])["save"]));

            panel.Focus();
            CollectionAssert.AreEqual(new[] { "save", "panel.close", "quit", "info" }, map.GetCommands().Select(command => command.Name).ToArray());
            CollectionAssert.AreEqual(new[] { "Panel Save", "Global Save" }, map.GetCommands(new() { Visibility = CommandVisibility.Active,
                Namespaces = ["file"], Search = " save ", SearchIn = ["title"] }).Select(command => command.GetField("title")).ToArray());
            Assert.AreEqual(0, map.GetCommands(new() { Search = "global" }).Count); // Name is the default search field.
            Assert.AreEqual(0, map.GetCommands(new() { Search = "Global", SearchIn = ["title"] }).Count); // Filter after choosing winners.
            CommandEntry entry = map.GetCommandEntries(new() { Namespaces = ["file"], Filter = item => Equals(item.GetField("label"), "Panel Save"), Limit = 1 }).Single();
            Assert.AreEqual("Panel Save", entry.Command.GetField("title"));
            CollectionAssert.AreEqual(new[] { "l", "x" }, BindingKeys(entry.Bindings));
            Assert.AreSame(entry.Command, entry.Bindings[1].CommandInfo);
            Assert.AreEqual(0, map.GetCommandEntries(new() { Search = "info" }).Single().Bindings.Count);
            IReadOnlyDictionary<string, IReadOnlyList<BindingInfo>> groups = map.GetCommandBindings(["quit", "missing", "save"], CommandVisibility.Registered);
            CollectionAssert.AreEqual(new[] { "quit", "missing", "save" }, groups.Keys.ToArray());
            CollectionAssert.AreEqual(new[] { "x", "l" }, BindingKeys(groups["save"]));
            Assert.AreEqual(0, groups["missing"].Count);
            Assert.AreEqual("Global Save", map.GetCommands(new() { Focus = new(null) })[0].GetField("title"));
            Assert.AreEqual("Global Save", map.DispatchCommand("save", new() { Payload = 42 }).Command?.GetField("title"));
            Assert.AreEqual(CommandStatus.InvalidArguments, map.DispatchCommand("no spaces").Status);
            Assert.AreEqual(CommandStatus.NotFound, map.DispatchCommand("missing").Status);
        });

        await test.Keyboard.PressKeyAsync("l");
        CollectionAssert.AreEqual(new[] { "Close:synthetic:", "Panel Save:synthetic:42", "Global Save:synthetic:42",
            "Panel Save:l:", "Global Save:l:" }, executed);
        Assert.AreEqual(0, fixture.Diagnostics.Count);
    }

    [TestMethod]
    public async Task RegisteredChainsWinBeforeResolversAndExistingBindingsFollowResolverOrLayerLifetime()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        Engine map = fixture.Map;
        TestRenderer test = fixture.Test;
        List<string> calls = [];
        IDisposable resolver = null!, layer = null!;
        await test.DispatchAsync(() =>
        {
            map.RegisterLayer(new() { Bindings = [new(KeySequence.Literal("x"), "save")] });
            Assert.AreEqual(0, map.GetActiveKeys().Count);
            resolver = map.RegisterCommandResolver(context => context.Name == "save" ? new(new("external.save", invocation =>
            {
                calls.Add($"{invocation.Input}:{invocation.Payload}");
                return CommandStatus.Handled;
            })) { Input = "resolved", Payload = context.Payload ?? 8 } : null);
            Assert.AreEqual("external.save", map.GetActiveKeys().Single().Bindings.Single().CommandInfo?.Name);
            Assert.IsTrue(map.RunCommand("save", new() { Payload = 7 }).Handled);
            layer = map.RegisterLayer(new()
            {
                Commands = [new("save", _ => { calls.Add("static"); return CommandStatus.Handled; })],
            });
        });

        await test.Keyboard.PressKeyAsync("x");
        await test.DispatchAsync(layer.Dispose);
        await test.Keyboard.PressKeyAsync("x");
        await test.DispatchAsync(resolver.Dispose);
        await test.Keyboard.PressKeyAsync("x");
        CollectionAssert.AreEqual(new[] { "resolved:7", "static", "resolved:8" }, calls);
        Assert.AreEqual(0, (await fixture.ActiveNamesAsync()).Length);
    }

    [TestMethod]
    public async Task RuntimeDataSnapshotsAndReactiveSchemaFieldsControlBindingsCommandsAndPendingState()
    {
        await using Fixture fixture = await Fixture.CreateAsync(clock => new() { TimeProvider = clock, AmbiguityTimeout = TimeSpan.FromMilliseconds(300) });
        Engine map = fixture.Map;
        TestRenderer test = fixture.Test;
        Gate gate = new(true);
        List<string> calls = [];
        List<string?> snapshots = [];
        IReadOnlyDictionary<string, object?>? firstData = null;
        IDisposable local = null!;
        await test.DispatchAsync(() =>
        {
            map.RegisterLayerField<bool>("modal", (value, field) => field.Require("mode", value));
            map.RegisterBindingField<bool>("follow", (value, field) => field.Require("follow", value));
            map.RegisterBindingField<Gate>("when", (value, field) =>
            {
                field.ActiveWhen(value);
                field.Attribute("description", "gated");
            });
            map.RegisterCommandField<Gate>("when", (value, field) => field.ActiveWhen(value));
            map.RegisterCommandField<bool>("enabled", (value, field) => field.Require("mode", value));
            map.SetData("mode", true);
            map.StateChanged += () => snapshots.Add(map.PendingSequence?.ToString());
            map.RegisterLayer(new()
            {
                Bindings = [new(KeySequence.Literal("dd"), _ => { calls.Add("base"); return CommandStatus.Handled; })],
            });
            local = map.RegisterLayer(new()
            {
                Fields = Fields("modal", true),
                Commands = [new("mode.run", context =>
                {
                    calls.Add("named");
                    firstData = context.Data;
                    context.Keymap.SetData("follow", true);
                    return CommandStatus.Handled;
                }) { Fields = Fields("when", gate) }, new("mode.change", _ => CommandStatus.Handled) { Fields = Fields("enabled", true) }],
                Bindings =
                [
                    Record("d", "short", calls),
                    new(KeySequence.Literal("da"), "mode.run") { Fields = Fields("when", gate) },
                    new(KeySequence.Literal("x"), "mode.run") { Fallthrough = true }, Record("x", "next sees data", calls) with { Fields = Fields("follow", true) },
                ],
            });
            Assert.AreEqual(1, gate.Subscriptions); // A shared matcher has one subscription per compiled layer.
            Assert.AreEqual("gated", map.GetCommandBindings(["mode.run"])["mode.run"][0].Attributes["description"]);
        });

        await test.Keyboard.PressKeyAsync("d");
        Assert.AreEqual(1, gate.Subscriptions);
        CollectionAssert.AreEquivalent(new[] { "a", "d" }, await fixture.ActiveNamesAsync());
        gate.Set(false); // The notification originates off-owner.
        CollectionAssert.AreEqual(new[] { "d" }, await fixture.ActiveNamesAsync());
        await test.AdvanceAsync(TimeSpan.FromMilliseconds(300)); // Pruning cancels the original exact fallback.
        Assert.AreEqual(0, calls.Count);
        await test.Keyboard.PressKeyAsync("d");
        await test.DispatchAsync(() =>
        {
            Assert.AreEqual(CommandStatus.Disabled, map.DispatchCommand("mode.run").Status);
            gate.Set(true);
            map.SetData("follow", false);
        });
        await test.Keyboard.PressKeyAsync("x");
        Assert.IsNotNull(firstData);
        Assert.AreEqual(false, firstData["follow"]);
        await test.DispatchAsync(() =>
        {
            Assert.AreEqual(true, map.Data["follow"]);
            map.SetData("mode", false);
            Assert.AreEqual(CommandStatus.Disabled, map.DispatchCommand("mode.change").Status);
            Assert.IsTrue(map.RunCommand("mode.change").Handled);
            local.Dispose();
            Assert.AreEqual(0, gate.Subscriptions);
        });
        CollectionAssert.AreEqual(new[] { "base", "named", "next sees data" }, calls);
        CollectionAssert.Contains(snapshots, "d");
        Assert.IsTrue(snapshots.Last() is null);
        Assert.AreEqual(0, fixture.Diagnostics.Count);
    }

    [TestMethod]
    public async Task TargetAndHostDestructionReleaseRegistrationsAndFailuresReachDiagnostics()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        Engine map = fixture.Map;
        TestRenderer test = fixture.Test;
        Gate gate = new(true);
        Renderable target = null!;
        await test.DispatchAsync(() =>
        {
            target = fixture.Box(test.Renderer.Root);
            target.Focus();
            map.RegisterLayerField<Gate>("gate", (matcher, field) => field.ActiveWhen(matcher));
            map.RegisterLayer(new()
            {
                Target = target, Fields = Fields("gate", gate),
                Commands = [new("local", _ => CommandStatus.Handled), new("local", _ => CommandStatus.Rejected)],
                Bindings = [new(KeySequence.Literal("dd"), "local")],
            });
            map.RegisterLayer(new() { Fields = Fields("gate", gate), Bindings = [new(KeySequence.Literal("x"), _ => throw new InvalidOperationException("failure"))] });
            Assert.AreEqual(2, gate.Subscriptions);
        });

        await test.Keyboard.PressKeyAsync("d");
        await test.DispatchAsync(target.Dispose);
        Assert.IsNull(await test.ReadAsync(() => map.PendingSequence));
        await test.Keyboard.PressKeyAsync("x");
        await test.DispatchAsync(() =>
        {
            Assert.AreEqual(0, map.GetCommands(new() { Visibility = CommandVisibility.Registered }).Count);
            Assert.AreEqual(1, gate.Subscriptions);
            fixture.Host.Destroy();
            Assert.AreEqual(0, gate.Subscriptions);
            Assert.ThrowsExactly<ObjectDisposedException>(() => map.GetActiveKeys());
        });
        await test.Keyboard.PressKeyAsync("x");
        CollectionAssert.AreEqual(new[] { "duplicate-command", "command-error" }, fixture.Diagnostics.Select(item => item.Code).ToArray());
    }

    private static string[] BindingKeys(IReadOnlyList<BindingInfo> bindings) => bindings.Select(binding => binding.Sequence.ToString()).ToArray();

    private static IReadOnlyDictionary<string, object?> Fields(string name, object? value) => new Dictionary<string, object?> { [name] = value };

    private sealed class Gate(bool open) : IReactiveKeymapMatcher
    {
        private volatile bool open = open;
        private Action? changed;
        internal int Subscriptions => changed?.GetInvocationList().Length ?? 0;
        public event Action Changed { add => changed += value; remove => changed -= value; }
        public bool IsMatch(IReadOnlyDictionary<string, object?> data) => open;

        internal void Set(bool value)
        {
            open = value;
            changed?.Invoke();
        }
    }
}
