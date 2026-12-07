using Bbt.OpenTui.Input;
using Bbt.OpenTui.Keymap;
using Bbt.OpenTui.Renderables;
using Binding = Bbt.OpenTui.Keymap.KeymapBinding<Bbt.OpenTui.Renderables.Renderable, Bbt.OpenTui.Tests.Integration.KeymapTests.TerminalKey>;
using Engine = Bbt.OpenTui.Keymap.Keymap<Bbt.OpenTui.Renderables.Renderable, Bbt.OpenTui.Tests.Integration.KeymapTests.TerminalKey>;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed partial class KeymapTests
{
    [TestMethod]
    public async Task RejectedTimedExactRunsLowerLayerContinuation()
    {
        TimeSpan timeout = TimeSpan.FromMilliseconds(300);
        await using Fixture fixture = await Fixture.CreateAsync(clock => new() { TimeProvider = clock, AmbiguityTimeout = timeout });
        TestRenderer test = fixture.Test;
        Engine map = fixture.Map;
        List<string> calls = [];
        List<KeymapDispatchReason> after = [];
        await test.DispatchAsync(() =>
        {
            map.RegisterLayer(new() { Bindings = [Record("ga", "lower continuation", calls)] });
            map.RegisterLayer(new()
            {
                Priority = 5,
                Bindings = [Record("g", "reject", calls, CommandStatus.Rejected), Record("gg", "higher continuation", calls)],
            });
            map.InterceptAfter(context => after.Add(context.Reason));
        });

        await test.Keyboard.PressKeyAsync("g");
        CollectionAssert.AreEquivalent(new[] { "a", "g" }, await fixture.ActiveNamesAsync());
        await test.AdvanceAsync(timeout);
        CollectionAssert.AreEqual(new[] { "reject" }, calls);
        Assert.AreEqual("g", await test.ReadAsync(() => map.PendingSequence?.ToString()));
        CollectionAssert.AreEqual(new[] { "a" }, await fixture.ActiveNamesAsync());
        await test.Keyboard.PressKeyAsync("a");
        CollectionAssert.AreEqual(new[] { "reject", "lower continuation" }, calls);
        CollectionAssert.AreEqual(new[] { KeymapDispatchReason.SequencePending, KeymapDispatchReason.BindingHandled }, after);
    }

    [TestMethod]
    public async Task RunExactClearsTheOldPrefixBeforeReentrantInputAndCanStillFallBackWhenRejected()
    {
        await using Fixture fixture = await Fixture.CreateAsync(_ => new() { ResolveAmbiguity = _ => AmbiguityDecision.RunExact });
        TestRenderer test = fixture.Test;
        Engine map = fixture.Map;
        List<string> calls = [];
        bool inject = true;
        await test.DispatchAsync(() =>
        {
            map.RegisterLayer(new()
            {
                Bindings = [Record("a", "root a", calls), Record("nz", "reentrant sequence", calls), Record("dac", "rejected fallback", calls)],
            });
            map.RegisterLayer(new()
            {
                Bindings = [new(KeySequence.Literal("da"), _ =>
                {
                    calls.Add("exact sees " + (map.PendingSequence?.ToString() ?? "no prefix"));
                    if (inject)
                    {
                        inject = false;
                        // Deliver reentrantly through the production renderer's normalized input route.
                        test.Renderer.InjectInput(new KeyEventArgs("a"));
                        test.Renderer.InjectInput(new KeyEventArgs("n"));
                    }
                    return CommandStatus.Rejected;
                }), Record("dab", "higher continuation", calls)],
            });
        });

        await test.Keyboard.TypeTextAsync("da");
        Assert.AreEqual("n", await test.ReadAsync(() => map.PendingSequence?.ToString()));
        await test.Keyboard.PressKeyAsync("z");
        await test.Keyboard.TypeTextAsync("da");
        Assert.AreEqual("d a", await test.ReadAsync(() => map.PendingSequence?.ToString()));
        await test.Keyboard.PressKeyAsync("c");
        CollectionAssert.AreEqual(new[] { "exact sees no prefix", "root a", "reentrant sequence", "exact sees no prefix", "rejected fallback" }, calls);
    }

    [TestMethod]
    public async Task ReleaseFallthroughContinuesThroughLowerLayersAndFallbackStrokes()
    {
        await using Fixture fixture = await Fixture.CreateAsync(keyboard: TestKeyboardMode.Kitty);
        List<string> calls = [];
        List<string?> after = [];
        await fixture.Test.DispatchAsync(() =>
        {
            fixture.Host.Fallback = stroke => stroke.Name is "w" or "x" or "z" ? [new("y")] : [];
            fixture.Map.RegisterLayer(new()
            {
                Bindings = [Record("w", "lower direct", calls) with { Kind = KeymapEventKind.Release, Fallthrough = true },
                    Record("x", "unreachable lower direct", calls) with { Kind = KeymapEventKind.Release },
                    Record("y", "fallback", calls) with { Kind = KeymapEventKind.Release }],
            });
            fixture.Map.RegisterLayer(new()
            {
                Priority = 1,
                Bindings = [Record("w", "higher direct", calls) with { Kind = KeymapEventKind.Release, Fallthrough = true },
                    Record("w", "same layer continues", calls) with { Kind = KeymapEventKind.Release, Fallthrough = true },
                    Record("x", "first direct", calls) with { Kind = KeymapEventKind.Release, Fallthrough = true },
                    Record("x", "same layer claims", calls) with { Kind = KeymapEventKind.Release },
                    Record("z", "stop", calls) with { Kind = KeymapEventKind.Release }],
            });
            fixture.Map.InterceptAfter(context => after.Add(context.Sequence?.ToString()), kind: KeymapEventKind.Release);
        });

        await fixture.Test.Keyboard.PressKeyAsync("w", kind: KeyEventKind.Release);
        await fixture.Test.Keyboard.PressKeyAsync("x", kind: KeyEventKind.Release);
        await fixture.Test.Keyboard.PressKeyAsync("z", kind: KeyEventKind.Release);
        CollectionAssert.AreEqual(new[] { "higher direct", "same layer continues", "lower direct", "fallback",
            "first direct", "same layer claims", "stop" }, calls);
        CollectionAssert.AreEqual(new[] { "y", "x", "z" }, after);
    }

    [TestMethod]
    public async Task FocusScopesPriorityRegistrationAndRejectionChooseTheNextLayer()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        TestRenderer test = fixture.Test;
        Engine map = fixture.Map;
        List<string> calls = [];
        await test.DispatchAsync(() =>
        {
            Renderable parent = fixture.Box(test.Renderer.Root);
            Renderable child = fixture.Box(parent);
            map.RegisterLayer(new() { Bindings = [Record("x", "global", calls), Record("y", "y-global", calls)] });
            map.RegisterLayer(new()
            {
                Target = parent,
                Bindings = [Record("x", "within", calls) with { Fallthrough = true }, Record("y", "y-local", calls)],
            });
            map.RegisterLayer(new() { Target = parent, TargetMode = KeymapTargetMode.Focus, Priority = 10, Bindings = [Record("x", "parent", calls)] });
            map.RegisterLayer(new() { Priority = 1, Bindings = [Record("y", "priority", calls)] });
            map.RegisterLayer(new() { Target = child, Priority = 2, Bindings = [Record("x", "reject", calls, CommandStatus.Rejected)] });
            child.Focus();
            fixture.Parent = parent;
        });

        await test.Keyboard.TypeTextAsync("xy");
        await test.DispatchAsync(() => fixture.Parent!.Focus());
        await test.Keyboard.PressKeyAsync("x");
        await test.DispatchAsync(() => fixture.Parent!.Blur());
        await test.Keyboard.PressKeyAsync("x");
        await test.ReadAsync(() =>
        {
            CollectionAssert.AreEqual(new[] { "reject", "within", "global", "priority", "parent", "global" }, calls);
            return true;
        });
    }

    [TestMethod]
    public async Task DefaultPreventionAndFallthroughAreIndependentAndWidgetsKeepTheirOwnMap()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        TestRenderer test = fixture.Test;
        List<string> calls = [];
        List<string> laterHost = [];
        InputRenderable input = null!;
        await test.DispatchAsync(() =>
        {
            input = new(test.Renderer.Context);
            test.Renderer.Root.Add(input);
            input.Focus();
            test.Renderer.KeyDown += (_, key) => laterHost.Add(key.Key);
            List<Binding> bindings = [];
            foreach ((string key, bool prevent, bool fallthrough) in new[]
                { ("a", true, false), ("b", false, false), ("c", true, true), ("d", false, true) })
            {
                bindings.Add(Record(key, key + "-first", calls) with { PreventDefault = prevent, Fallthrough = fallthrough });
                bindings.Add(Record(key, key + "-second", calls) with { PreventDefault = prevent });
            }
            // An application command can call a widget's normal action through its public API.
            bindings.Add(new(new(new KeyStroke("u", KeymapModifiers.Control)), _ =>
            {
                input.InsertText("!");
                return CommandStatus.Handled;
            }));
            fixture.Map.RegisterLayer(new() { Bindings = bindings });
        });

        await test.Keyboard.TypeTextAsync("abcd");
        await test.Keyboard.PressKeyAsync("u", KeyModifiers.Control);
        await test.Keyboard.PressKeyAsync("backspace");
        Assert.AreEqual("bd", await test.ReadAsync(() => input.Value));
        CollectionAssert.AreEqual(new[] { "a-first", "b-first", "c-first", "c-second", "d-first", "d-second" }, calls);
        CollectionAssert.AreEqual(new[] { "b", "d", "backspace" }, laterHost);
        Assert.AreEqual("bd", (await test.RenderOnceAsync()).GetText(0, 0, 2));
    }

    [TestMethod]
    public async Task DispatchInterceptorsSnapshotTheirOrderAndAfterSeesConsumedRejectedAndRelease()
    {
        await using Fixture fixture = await Fixture.CreateAsync(keyboard: TestKeyboardMode.Kitty);
        TestRenderer test = fixture.Test;
        List<string> calls = [];
        List<KeymapDispatchPhase> phases = [];
        KeyEventArgs? releaseEvent = null;
        await test.DispatchAsync(() =>
        {
            Engine map = fixture.Map;
            IDisposable second = map.InterceptBefore(_ => calls.Add("second"));
            IDisposable self = null!;
            self = map.InterceptBefore(context =>
            {
                second.Dispose();
                self.Dispose();
                context.Keymap.SetData("seen", true);
                calls.Add("first");
            }, priority: 1);
            map.InterceptBefore(context =>
            {
                if (context.Event.Stroke.Name == "x") context.Consume();
            });
            map.InterceptAfter(after =>
            {
                calls.Add(after.Reason.ToString());
                if (after.Reason == KeymapDispatchReason.NoMatch) after.Consume(preventDefault: true, stopPropagation: false);
            });
            map.InterceptBefore(context => calls.Add("before-release:" + context.Event.Stroke.Name), kind: KeymapEventKind.Release);
            map.InterceptAfter(after => calls.Add("after-release:" + after.Reason), kind: KeymapEventKind.Release);
            map.Dispatched += trace => phases.Add(trace.Phase);
            map.RegisterLayer(new()
            {
                Bindings =
                [
                    Record("x", "not delivered", calls),
                    Record("y", "reject-y", calls, CommandStatus.Rejected),
                    Record("z", "first-z", calls) with { Fallthrough = true }, Record("z", "second-z", calls),
                    new(KeySequence.Literal("z"), context =>
                    {
                        releaseEvent = context.Event.Original;
                        return CommandStatus.Handled;
                    }) { Kind = KeymapEventKind.Release },
                ],
            });
            test.Renderer.KeyDown += (_, key) => calls.Add($"host:{key.Key}:{key.DefaultPrevented}");
        });

        foreach (string key in new[] { "x", "y", "z", "a" }) await test.Keyboard.PressKeyAsync(key);
        await test.Keyboard.PressKeyAsync("z", kind: KeyEventKind.Release);
        CollectionAssert.AreEqual(new[] { "first", "second", "InterceptConsumed", "reject-y", "BindingRejected", "host:y:False",
            "first-z", "second-z", "BindingHandled", "NoMatch", "host:a:True", "before-release:z", "after-release:BindingHandled" }, calls);
        CollectionAssert.AreEqual(new[] { KeymapDispatchPhase.BindingReject, KeymapDispatchPhase.BindingExecute,
            KeymapDispatchPhase.BindingExecute, KeymapDispatchPhase.BindingExecute }, phases);
        Assert.IsNotNull(releaseEvent);
        Assert.AreEqual(KeyEventKind.Release, releaseEvent.Kind);
        Assert.IsTrue(releaseEvent.DefaultPrevented && releaseEvent.PropagationStopped);
    }

    [TestMethod]
    public async Task IndexedBranchesMergeAcrossLayersAndASequenceMissDoesNotReplayTheKey()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        TestRenderer test = fixture.Test;
        Engine map = fixture.Map;
        List<string> calls = [];
        List<string?> pending = [];
        List<KeymapDispatchPhase> phases = [];
        List<KeymapDispatchReason> outcomes = [];
        await test.DispatchAsync(() =>
        {
            Renderable target = fixture.Box(test.Renderer.Root);
            target.Focus();
            map.RegisterLayer(new() { Bindings = [Record("da", "global", calls), Record("x", "root x", calls)] });
            map.RegisterLayer(new() { Target = target, Bindings = [Record("dcb", "local b", calls), Record("dce", "local e", calls)] });
            map.InterceptBefore(context =>
            {
                if (context.Event.Stroke.Name == "backspace" && map.PopPendingSequence()) context.Consume();
            });
            map.InterceptAfter(context => outcomes.Add(context.Reason));
            map.PendingSequenceChanged += keys => pending.Add(keys?.ToString());
            map.Dispatched += trace => phases.Add(trace.Phase);
        });

        await test.Keyboard.PressKeyAsync("d");
        CollectionAssert.AreEquivalent(new[] { "a", "c" }, await fixture.ActiveNamesAsync());
        await test.Keyboard.PressKeyAsync("c");
        CollectionAssert.AreEquivalent(new[] { "b", "e" }, await fixture.ActiveNamesAsync());
        await test.Keyboard.PressKeyAsync("backspace");
        // Popping preserves the retained branch that reached d c. The global d a branch was dropped at c.
        CollectionAssert.AreEqual(new[] { "c" }, await fixture.ActiveNamesAsync());
        await test.Keyboard.TypeTextAsync("ce");
        await test.Keyboard.TypeTextAsync("dx");
        Assert.IsNull(await test.ReadAsync(() => map.PendingSequence));
        await test.Keyboard.TypeTextAsync("da");

        CollectionAssert.AreEqual(new[] { "local e", "global" }, calls);
        CollectionAssert.AreEqual(new string?[] { "d", "d c", "d", "d c", null, "d", null, "d", null }, pending);
        CollectionAssert.AreEqual(new[] { KeymapDispatchPhase.SequenceStart, KeymapDispatchPhase.SequenceAdvance,
            KeymapDispatchPhase.SequenceAdvance, KeymapDispatchPhase.BindingExecute, KeymapDispatchPhase.SequenceClear,
            KeymapDispatchPhase.SequenceStart, KeymapDispatchPhase.SequenceClear, KeymapDispatchPhase.SequenceStart,
            KeymapDispatchPhase.BindingExecute, KeymapDispatchPhase.SequenceClear }, phases);
        CollectionAssert.Contains(outcomes, KeymapDispatchReason.SequenceMiss);
    }

    [TestMethod]
    public async Task ManualClockChoosesGOrGGAndCancelsOnFocusClearMissAndRemoval()
    {
        TimeSpan timeout = TimeSpan.FromMilliseconds(300);
        await using Fixture fixture = await Fixture.CreateAsync(clock => new() { TimeProvider = clock, AmbiguityTimeout = timeout });
        TestRenderer test = fixture.Test;
        Engine map = fixture.Map;
        List<string> calls = [];
        IDisposable layer = null!;
        bool singleObservedPending = true;
        await test.DispatchAsync(() =>
        {
            fixture.Parent = fixture.Box(test.Renderer.Root);
            fixture.Parent.Focus();
            layer = map.RegisterLayer(new()
            {
                Bindings = [new(KeySequence.Literal("g"), _ =>
                {
                    singleObservedPending = map.PendingSequence is not null;
                    calls.Add("single");
                    return CommandStatus.Handled;
                }), Record("gg", "double", calls)],
            });
        });

        await test.Keyboard.PressKeyAsync("g");
        Assert.AreEqual("g", await test.ReadAsync(() => map.PendingSequence?.ToString()));
        CollectionAssert.AreEqual(new[] { "g" }, await fixture.ActiveNamesAsync());
        await test.AdvanceAsync(timeout - TimeSpan.FromTicks(1));
        Assert.AreEqual(0, calls.Count);
        await test.AdvanceAsync(TimeSpan.FromTicks(1));
        Assert.IsNull(await test.ReadAsync(() => map.PendingSequence));
        CollectionAssert.AreEqual(new[] { "single" }, calls);
        Assert.IsFalse(singleObservedPending);

        await test.Keyboard.PressKeyAsync("g");
        await test.AdvanceAsync(timeout - TimeSpan.FromTicks(1));
        await test.Keyboard.PressKeyAsync("g");
        await test.AdvanceAsync(timeout);
        CollectionAssert.AreEqual(new[] { "single", "double" }, calls);

        await test.Keyboard.PressKeyAsync("g");
        await test.DispatchAsync(() => fixture.Parent!.Blur());
        await test.AdvanceAsync(timeout);
        await test.Keyboard.PressKeyAsync("g");
        await test.DispatchAsync(map.ClearPendingSequence);
        await test.AdvanceAsync(timeout);
        await test.Keyboard.TypeTextAsync("gx");
        await test.AdvanceAsync(timeout);
        await test.Keyboard.PressKeyAsync("g");
        await test.DispatchAsync(layer.Dispose);
        await test.AdvanceAsync(timeout);
        Assert.IsNull(await test.ReadAsync(() => map.PendingSequence));
        CollectionAssert.AreEqual(new[] { "single", "double" }, calls);
    }

    [TestMethod]
    public async Task CompletingBindingCanPruneAnotherCapturedBranchAndStillClearsTheSequence()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        Engine map = fixture.Map;
        TestRenderer test = fixture.Test;
        List<string?> changes = [];
        await test.DispatchAsync(() =>
        {
            map.SetData("lower", true);
            map.RegisterBindingField<bool>("lower", (value, field) => field.Require("lower", value));
            map.RegisterLayer(new()
            {
                Bindings = [new(KeySequence.Literal("db"), _ => CommandStatus.Handled) { Fields = Fields("lower", true) }],
            });
            map.RegisterLayer(new()
            {
                Bindings = [new(KeySequence.Literal("da"), context =>
                {
                    context.Keymap.SetData("lower", false);
                    return CommandStatus.Handled;
                })],
            });
            map.StateChanged += () => changes.Add(map.PendingSequence?.ToString());
        });

        await test.Keyboard.TypeTextAsync("da");
        Assert.IsNull(await test.ReadAsync(() => map.PendingSequence));
        CollectionAssert.AreEqual(new string?[] { "d", null }, changes);
    }

    [TestMethod]
    public async Task ReleaseDoesNotCancelAnAmbiguousInteriorPrefixButPoppingItDoes()
    {
        TimeSpan timeout = TimeSpan.FromMilliseconds(300);
        await using Fixture fixture = await Fixture.CreateAsync(clock => new() { TimeProvider = clock, AmbiguityTimeout = timeout }, TestKeyboardMode.Kitty);
        Engine map = fixture.Map;
        TestRenderer test = fixture.Test;
        List<string> calls = [];
        await test.DispatchAsync(() => map.RegisterLayer(new()
        {
            Bindings = [Record("da", "short", calls), Record("dab", "long", calls),
                Record("a", "released", calls) with { Kind = KeymapEventKind.Release }],
        }));

        await test.Keyboard.PressKeyAsync("d");
        await test.Keyboard.PressKeyAsync("a");
        await test.Keyboard.PressKeyAsync("a", kind: KeyEventKind.Release);
        Assert.AreEqual("d a", await test.ReadAsync(() => map.PendingSequence?.ToString()));
        await test.AdvanceAsync(timeout);
        CollectionAssert.AreEqual(new[] { "released", "short" }, calls);

        await test.Keyboard.PressKeyAsync("d");
        await test.Keyboard.PressKeyAsync("a");
        Assert.IsTrue(await test.ReadAsync(map.PopPendingSequence));
        await test.AdvanceAsync(timeout);
        Assert.AreEqual("d", await test.ReadAsync(() => map.PendingSequence?.ToString()));
        await test.Keyboard.PressKeyAsync("a");
        await test.Keyboard.PressKeyAsync("b", kind: KeyEventKind.Repeat);
        await test.AdvanceAsync(timeout);
        CollectionAssert.AreEqual(new[] { "released", "short", "long" }, calls);
    }

    [TestMethod]
    public async Task PendingListenersMayClearDuringDispatchAndStateListenersSeeFinalState()
    {
        await using Fixture fixture = await Fixture.CreateAsync(clock => new()
        {
            TimeProvider = clock,
            AmbiguityTimeout = TimeSpan.FromMilliseconds(300),
        });
        Engine map = fixture.Map;
        TestRenderer test = fixture.Test;
        List<string> calls = [];
        List<KeymapDispatchPhase> phases = [];
        await test.DispatchAsync(() =>
        {
            map.RegisterLayer(new() { Bindings = [Record("g", "single", calls), Record("gg", "double", calls)] });
            map.Dispatched += trace => phases.Add(trace.Phase);
            map.PendingSequenceChanged += sequence =>
            {
                calls.Add("pending:" + sequence);
                if (sequence is null) return;
                map.SetData("seen", true);
                map.ClearPendingSequence();
            };
            void Second() => calls.Add("state:second");
            map.StateChanged += () =>
            {
                calls.Add($"state:{map.Data["seen"]}:{map.PendingSequence}");
                map.StateChanged -= Second;
            };
            map.StateChanged += Second;
            map.InterceptAfter(context => calls.Add($"after:{context.Reason}:{context.PendingSequence}"));
        });

        await test.Keyboard.PressKeyAsync("g");
        await test.AdvanceAsync(TimeSpan.FromMilliseconds(300));
        await test.Keyboard.PressKeyAsync("g");
        CollectionAssert.AreEqual(new[] { "pending:g", "pending:", "after:SequencePending:", "state:True:", "state:second",
            "pending:g", "pending:", "after:SequencePending:", "state:True:" }, calls);
        CollectionAssert.AreEqual(new[] { KeymapDispatchPhase.SequenceStart, KeymapDispatchPhase.SequenceClear,
            KeymapDispatchPhase.SequenceStart, KeymapDispatchPhase.SequenceClear }, phases);
    }

    [TestMethod]
    public async Task AttachedRootAllowsFocusWithinWithoutFocusAndTraceExposesCompiledMetadata()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        Engine map = fixture.Map;
        TestRenderer test = fixture.Test;
        KeymapDispatch<Renderable, TerminalKey>? trace = null;
        await test.DispatchAsync(() =>
        {
            map.RegisterLayerField<string>("label", (label, field) => field.Attribute("label", label));
            map.RegisterBindingField<string>("label", (label, field) => field.Attribute("label", label));
            map.RegisterCommandField<string>("label", (label, field) => field.Attribute("label", label));
            map.RegisterLayer(new()
            {
                Target = test.Renderer.Root, Priority = 5, Fields = Fields("label", "Root"),
                Commands = [new("save", _ => CommandStatus.Handled) { Fields = Fields("label", "Save command") }],
                Bindings = [new(KeySequence.Literal("x"), "save") { Fields = Fields("label", "Save binding") }],
            });
            map.Dispatched += item => trace = item;
        });

        await test.Keyboard.PressKeyAsync("x");
        Assert.IsNotNull(trace);
        Assert.AreEqual(KeymapDispatchPhase.BindingExecute, trace.Phase);
        Assert.IsNull(trace.Focused);
        Assert.AreSame(test.Renderer.Root, trace.Layer.Target);
        Assert.AreEqual(5, trace.Layer.Priority);
        Assert.AreEqual("Root", trace.Layer.Attributes["label"]);
        Assert.AreEqual("Save binding", trace.Binding?.Attributes["label"]);
        Assert.AreEqual("Save command", trace.Binding?.CommandInfo?.Attributes["label"]);
    }

    [TestMethod]
    public async Task TimeoutFromAnotherThreadDispatchesOnlyOnOwnerAndQueuedWorkCanBeInvalidated()
    {
        ManualTimeProvider externalClock = new();
        TimeSpan timeout = TimeSpan.FromMilliseconds(300);
        await using Fixture fixture = await Fixture.CreateAsync(_ => new() { TimeProvider = externalClock, AmbiguityTimeout = timeout });
        TestRenderer test = fixture.Test;
        int runs = 0;
        bool wasOwner = false;
        await test.DispatchAsync(() => fixture.Map.RegisterLayer(new()
        {
            Bindings = [new(KeySequence.Literal("g"), _ =>
            {
                wasOwner = test.Renderer.CheckAccess();
                runs++;
                return CommandStatus.Handled;
            }), new(KeySequence.Literal("gg"), _ => CommandStatus.Handled)],
        }));
        Assert.ThrowsExactly<InvalidOperationException>(() => fixture.Map.GetActiveKeys());
        await test.Keyboard.PressKeyAsync("g");
        externalClock.Advance(timeout);
        Assert.AreEqual((1, true), await test.ReadAsync(() => (runs, wasOwner)));

        await test.Keyboard.PressKeyAsync("g");
        await test.DispatchAsync(() =>
        {
            // Keep the owner turn open so the expiry is definitely still queued when the prefix is cleared.
            Task.Run(() => externalClock.Advance(timeout)).GetAwaiter().GetResult();
            fixture.Map.ClearPendingSequence();
        });
        Assert.AreEqual(1, await test.ReadAsync(() => runs));
        Assert.AreEqual(0, externalClock.PendingTimers);
    }

    [TestMethod]
    public async Task StrictCompilationKeepsEarlierValidBindingsAndDisambiguationCanChooseSynchronously()
    {
        await using (Fixture strict = await Fixture.CreateAsync())
        {
            List<string> calls = [];
            await strict.Test.DispatchAsync(() => strict.Map.RegisterLayer(new()
            {
                Bindings = [Record("g", "earlier", calls), Record("gg", "conflict", calls),
                    Record("zz", "illegal release", calls) with { Kind = KeymapEventKind.Release },
                    new(KeySequence.Literal("d")), Record("dd", "prefix label", calls)],
            }));
            await strict.Test.Keyboard.TypeTextAsync("gdd");
            CollectionAssert.AreEqual(new[] { "earlier", "prefix label" }, calls);
            CollectionAssert.AreEqual(new[] { "ambiguous-binding", "invalid-binding" }, strict.Diagnostics.Select(diagnostic => diagnostic.Code).ToArray());
        }

        AmbiguityDecision decision = AmbiguityDecision.RunExact;
        await using Fixture fixture = await Fixture.CreateAsync(_ => new() { ResolveAmbiguity = _ => decision });
        List<string> actual = [];
        await fixture.Test.DispatchAsync(() => fixture.Map.RegisterLayer(new()
        {
            Bindings = [Record("g", "exact", actual), Record("gg", "longer", actual)],
        }));
        await fixture.Test.Keyboard.PressKeyAsync("g");
        decision = AmbiguityDecision.Continue;
        await fixture.Test.Keyboard.TypeTextAsync("gg");
        decision = AmbiguityDecision.Clear;
        await fixture.Test.Keyboard.PressKeyAsync("g");
        Assert.IsNull(await fixture.Test.ReadAsync(() => fixture.Map.PendingSequence));
        CollectionAssert.AreEqual(new[] { "exact", "longer" }, actual);
    }

    [TestMethod]
    public async Task DirectStrokeWinsOverHigherFallbackAndFallbackWorksDuringPendingSequence()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        TestRenderer test = fixture.Test;
        List<string> calls = [];
        await test.DispatchAsync(() =>
        {
            fixture.Host.Fallback = stroke => stroke.Name switch { "x" => [new("d")], "y" => [new("b")], _ => [] };
            fixture.Map.RegisterLayer(new() { Bindings = [Record("x", "direct", calls)] });
            fixture.Map.RegisterLayer(new() { Priority = 10, Bindings = [Record("db", "fallback continuation", calls)] });
        });
        await test.Keyboard.TypeTextAsync("xdy");
        CollectionAssert.AreEqual(new[] { "direct", "fallback continuation" }, calls);
    }

    private static Binding Record(string keys, string label, List<string> calls, CommandStatus status = CommandStatus.Handled) =>
        new(KeySequence.Literal(keys), _ => { calls.Add(label); return status; });

    public sealed class TerminalKey(KeyEventArgs original) : IKeymapEvent
    {
        internal KeyEventArgs Original { get; } = original;
        public KeyStroke Stroke => new(Original.Key, (KeymapModifiers)Original.Modifiers);
        public KeymapEventKind Kind => Original.Kind == KeyEventKind.Release ? KeymapEventKind.Release : KeymapEventKind.Press;
        public bool PropagationStopped => Original.PropagationStopped;
        public void PreventDefault() => Original.PreventDefault();
        public void StopPropagation() => Original.StopPropagation();
    }

    private sealed class TestHost(CliRenderer renderer) : IKeymapHost<Renderable, TerminalKey>
    {
        private event Action? Destroyed;
        internal Func<KeyStroke, IEnumerable<KeyStroke>>? Fallback { get; set; }
        internal bool ReportsTargetDestruction { get; set; } = true;
        public bool IsDestroyed { get; private set; }
        public Renderable Root => renderer.Root;
        public Renderable? Focused => renderer.Focused;
        public Renderable? GetParent(Renderable target) => target.Parent;
        public bool IsTargetDestroyed(Renderable target) => target.IsDisposed;
        public bool CheckAccess() => renderer.CheckAccess();
        public bool TryPost(Action action)
        {
            try { renderer.Post(action); return true; }
            catch (InvalidOperationException) { return false; }
        }

        public IDisposable SubscribeInput(Action<TerminalKey> listener)
        {
            void Handler(object? sender, KeyEventArgs key) => listener(new(key));
            renderer.KeyDown += Handler;
            renderer.KeyUp += Handler;
            return new Cleanup(() => { renderer.KeyDown -= Handler; renderer.KeyUp -= Handler; });
        }

        public IDisposable SubscribeFocusChanged(Action listener)
        {
            void Handler(object? sender, FocusChangedEventArgs change) => listener();
            renderer.FocusChanged += Handler;
            return new Cleanup(() => renderer.FocusChanged -= Handler);
        }

        public IDisposable? SubscribeTargetDestroyed(Renderable target, Action listener)
        {
            if (!ReportsTargetDestruction) return null;
            // The test only observes attached targets. Detach alone does not mean destruction.
            bool destroying = false;
            void Handler(object? sender, AttachmentChangedEventArgs change)
            {
                if (change.Reason != AttachmentReason.Disposed) return;
                destroying = true;
                listener();
            }
            target.AttachmentChanged += Handler;
            // Renderable clears its handlers itself at the end of disposal.
            return new Cleanup(() => { if (!destroying && !target.IsDisposed) target.AttachmentChanged -= Handler; });
        }

        public IDisposable SubscribeDestroyed(Action listener)
        {
            Destroyed += listener;
            return new Cleanup(() => Destroyed -= listener);
        }

        internal void Destroy()
        {
            IsDestroyed = true;
            Destroyed?.Invoke();
        }

        public TerminalKey CreateCommandEvent() => new(new("synthetic"));
        public IEnumerable<KeyStroke> GetFallbackStrokes(TerminalKey input) => Fallback?.Invoke(input.Stroke) ?? [];
    }

    private sealed class Fixture(TestRenderer test) : IAsyncDisposable
    {
        internal TestRenderer Test { get; } = test;
        internal TestHost Host { get; } = new(test.Renderer);
        internal Engine Map { get; private set; } = null!;
        internal List<KeymapDiagnostic> Diagnostics { get; } = [];
        internal Renderable? Parent { get; set; }

        internal static async Task<Fixture> CreateAsync(Func<ManualTimeProvider, KeymapOptions>? options = null,
            TestKeyboardMode keyboard = TestKeyboardMode.Legacy)
        {
            TestRenderer test = await TestRenderer.CreateAsync(new() { Width = 30, Height = 5, KeyboardMode = keyboard });
            Fixture fixture = new(test);
            try
            {
                await test.DispatchAsync(() =>
                {
                    fixture.Map = new(fixture.Host, options?.Invoke(test.Clock));
                    fixture.Map.Diagnostic += fixture.Diagnostics.Add;
                });
                return fixture;
            }
            catch { await test.DisposeAsync(); throw; }
        }

        internal Renderable Box(Renderable parent)
        {
            BoxRenderable target = new(Test.Renderer.Context) { Focusable = true };
            parent.Add(target);
            return target;
        }

        internal Task<string[]> ActiveNamesAsync() => Test.ReadAsync(() => Map.GetActiveKeys().Select(key => key.Stroke.Name).ToArray());

        public async ValueTask DisposeAsync()
        {
            try { await Test.DispatchAsync(Map.Dispose); }
            finally { await Test.DisposeAsync(); }
        }
    }

    private sealed class Cleanup(Action action) : IDisposable
    {
        public void Dispose() => action();
    }
}
