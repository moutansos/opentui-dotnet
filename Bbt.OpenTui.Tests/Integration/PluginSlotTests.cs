using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Plugins;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Tests.Harness;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class PluginSlotTests
{
    private sealed record App(string Name);
    private static readonly SlotKey<int> Status = new("status");
    private static readonly SlotKey<string> Detail = new("detail");

    // Ported behavior from d4a2af24's renderer.core-slot-binding / renderer.slot-registry tests.
    [TestMethod]
    public async Task ModesAndReorderingUseNativePlacementAndKeepRetainedIdentity()
    {
        await using HostedRuntimeDriver driver = new(12, 3);
        var scene = driver.Host.Context;
        var registry = CoreSlots.CreateRegistry(scene, new App("H"));
        var host = Label(scene, "H");
        var slot = new SlotRenderable<App, int>(scene, registry, Status, 1, fallback: () => [host],
            layout: new() { Width = 4, Height = 1, FlexDirection = FlexDirection.Row, Overflow = Overflow.Hidden });
        scene.Root.Add(slot);
        int bCalls = 0;
        using var first = registry.Register(new SlotPlugin<App>("z-first")
            .Add(Status, (_, n) => Label(scene, $"A{n}"))
            .Add(Detail, (app, text) => Label(scene, app.Name + text)));
        using var second = registry.Register(new SlotPlugin<App>("a-second").Add(Status, (_, n) =>
        {
            bCalls++;
            return Label(scene, $"B{n}");
        }));
        await driver.StartAsync();
        Assert.AreEqual("HA1B", await Row(driver));
        Assert.AreSame(slot.Children[2], scene.HitTest(new(3, 0)));
        Assert.AreNotSame(slot.Children[2], scene.HitTest(new(4, 0)));
        CollectionAssert.AreEqual(new[] { "z-first", "a-second" }, registry.Resolve(new SlotKey<int>("status")).Select(e => e.PluginId).ToArray());
        using var manual = (TextRenderable)registry.Resolve(Detail).Single().Render(registry.Context, "ello");
        Assert.AreEqual("Hello", manual.Content);
        Assert.AreEqual(0, registry.Resolve(new SlotKey<string>("status")).Count);

        var a = slot.Children[1];
        var b = slot.Children[2];
        b.Focusable = true;
        b.Focus();
        slot.Mode = SlotMode.Replace;
        Assert.AreEqual("A1B1", await Row(driver));
        Assert.IsNull(host.Parent);
        Assert.IsFalse(host.IsDisposed);
        Assert.IsTrue(registry.UpdateOrder("a-second", -10));
        slot.Refresh();
        Assert.AreEqual("B1A1", await Row(driver));
        Assert.AreSame(b, scene.Focused);
        Assert.AreSame(b, scene.HitTest(new(0, 0)));
        Assert.AreEqual(1, bCalls);
        slot.Mode = SlotMode.SingleWinner;
        Assert.AreEqual("B1  ", await Row(driver));
        Assert.IsTrue(a.IsDisposed);
        slot.Data = 2;
        Assert.AreEqual("B2  ", await Row(driver));
        Assert.IsTrue(b.IsDisposed);
        Assert.AreEqual(2, bCalls);
        registry.Clear();
        Assert.AreEqual("H   ", await Row(driver));
        Assert.AreSame(host, slot.Children.Single());
    }

    [TestMethod]
    public async Task SetupRollbackBatchReplacementAndDisposeFailuresAreObservable()
    {
        await using HostedRuntimeDriver driver = new(12, 3);
        var scene = driver.Host.Context;
        var registry = CoreSlots.CreateRegistry(scene, new App("host"), maxPluginErrors: 2);
        var slot = new SlotRenderable<App, int>(scene, registry, Status, 0, SlotMode.Replace, fallback: () => [Label(scene, "none")]);
        scene.Root.Add(slot);
        await driver.StartAsync();

        List<PluginError> observed = [];
        registry.PluginFailed += (_, _) => throw new InvalidOperationException("failing observer");
        registry.PluginFailed += (_, failure) => observed.Add(failure);
        List<string> calls = [];
        int changed = 0;
        registry.Changed += (_, _) => changed++;
        using var failed = registry.Register(new SlotPlugin<App>("bad-setup")
        {
            Setup = (app, owner) =>
            {
                calls.Add($"{app.Name}:{ReferenceEquals(scene, owner)}:{owner.ResourceContext.CheckAccess()}");
                throw new InvalidOperationException("setup");
            },
            Dispose = () => { calls.Add("rollback"); throw new InvalidOperationException("rollback error"); }
        }.Add(Status, (_, _) => Label(scene, "bad")));
        Assert.AreEqual("none", await Row(driver));
        Assert.AreEqual(0, changed);
        CollectionAssert.AreEqual(new[] { "host:True:True", "rollback" }, calls.ToArray());

        TextRenderable? oldNode = null;
        bool disposedAfterNode = false;
        using var old = registry.Register(new SlotPlugin<App>("switch")
        {
            Dispose = () => { disposedAfterNode = oldNode!.IsDisposed; throw new InvalidOperationException("old cleanup"); }
        }.Add(Status, (_, _) => oldNode = Label(scene, "old")));
        Assert.AreEqual("old ", await Row(driver));
        Assert.ThrowsExactly<InvalidOperationException>(() => registry.Register(new SlotPlugin<App>("switch")));

        int newDisposals = 0;
        registry.Batch(() =>
        {
            registry.Unregister("switch");
            registry.Register(new SlotPlugin<App>("switch") { Dispose = () => newDisposals++ }.Add(Status, (_, _) => Label(scene, "new")));
            Assert.AreSame(oldNode, slot.Children.Single());
        });
        old.Dispose(); // The stale lease must not remove the new registration.
        failed.Dispose();
        Assert.AreEqual("new ", await Row(driver));
        Assert.IsTrue(disposedAfterNode);
        Assert.AreEqual(2, changed);
        Assert.AreEqual(0, newDisposals);
        CollectionAssert.AreEqual(new[] { PluginErrorPhase.Setup, PluginErrorPhase.Dispose, PluginErrorPhase.Dispose }, observed.Select(e => e.Phase).ToArray());
        Assert.IsTrue(observed.All(error => error.Source == PluginErrorSource.Registry && error.Slot is null));
        CollectionAssert.AreEqual(new[] { "rollback error", "old cleanup" }, registry.PluginErrors.Select(e => e.Error.Message).ToArray());
        registry.ClearPluginErrors();
        Assert.AreEqual(0, registry.PluginErrors.Count);
        registry.Dispose();
        Assert.AreEqual(1, newDisposals);
        Assert.AreEqual("none", await Row(driver));
    }

    [TestMethod]
    public async Task BatchedSameIdReplacementSetsUpAfterBorrowedNodesDetachAndOldPluginDisposes()
    {
        await using HostedRuntimeDriver driver = new(12, 3);
        var scene = driver.Host.Context;
        var registry = CoreSlots.CreateRegistry(scene, new App("host"));
        var node = Label(scene, "old!");
        int fallbacks = 0;
        int setups = 0;
        bool initialized = false;
        List<string> log = [];
        var plugin = new SlotPlugin<App>("shared")
        {
            Setup = (_, _) =>
            {
                log.Add($"setup:{initialized}");
                initialized = true;
                node.Content = ++setups == 1 ? "old!" : "new!";
            },
            Dispose = () =>
            {
                log.Add($"dispose:{node.Parent is null}:{!node.IsDisposed}");
                initialized = false;
            }
        }.Add(Status, new CoreManagedSlot<App, int>((_, _) => node));
        using var old = registry.Register(plugin);
        var slot = new SlotRenderable<App, int>(scene, registry, Status, 0, SlotMode.Replace, fallback: () =>
        {
            fallbacks++;
            return [Label(scene, "none")];
        });
        scene.Root.Add(slot);
        await driver.StartAsync();
        Assert.AreEqual("old!", await Row(driver));
        int changes = 0;
        registry.Changed += (_, _) => changes++;
        IDisposable? replacement = null;
        registry.Batch(() =>
        {
            registry.Unregister(plugin.Id);
            registry.Batch(() => replacement = registry.Register(plugin));
            Assert.AreEqual(1, setups);
            Assert.AreSame(node, slot.Children.Single());
            Assert.AreEqual(0, registry.Resolve(Status).Count);
            Assert.ThrowsExactly<InvalidOperationException>(() => registry.Register(plugin));
        });
        using var next = replacement;
        old.Dispose();
        Assert.AreEqual(1, await driver.RunUntilIdleAsync());
        Assert.AreEqual("new!", await Row(driver));
        Assert.AreSame(node, slot.Children.Single());
        Assert.AreEqual(0, fallbacks);
        Assert.AreEqual(1, changes);
        Assert.IsTrue(initialized);
        CollectionAssert.AreEqual(new[] { "setup:False", "dispose:True:True", "setup:False" }, log.ToArray());
    }

    [TestMethod]
    public async Task PluginLifecycleCanMeasureDuringBatchedReplacement()
    {
        await using HostedRuntimeDriver driver = new(12, 3);
        var scene = driver.Host.Context;
        var registry = CoreSlots.CreateRegistry(scene, new App("host"));
        var slot = new SlotRenderable<App, int>(scene, registry, Status, 0, SlotMode.Replace,
            fallback: () => [Label(scene, "none")]);
        scene.Root.Add(slot);
        List<(string Phase, int Mounted)> measurements = [];
        void Measure(RenderContext owner, string phase)
        {
            owner.MeasureLayout();
            measurements.Add((phase, slot.Children.Count));
        }
        using var original = registry.Register(new SlotPlugin<App>("measured")
        {
            Setup = (_, owner) => Measure(owner, "first setup"),
            Dispose = () => Measure(scene, "first dispose")
        }.Add(Status, (_, _) => Label(scene, "old!")));

        await driver.StartAsync();
        Assert.AreEqual("old!", await Row(driver));
        int changes = 0;
        registry.Changed += (_, _) => changes++;
        registry.Batch(() =>
        {
            registry.Unregister("measured");
            registry.Register(new SlotPlugin<App>("measured") { Setup = (_, owner) => Measure(owner, "replacement setup") }
                .Add(Status, (_, _) => Label(scene, "new!")));
        });

        Assert.AreEqual(1, await driver.RunUntilIdleAsync());
        Assert.AreEqual("new!", await Row(driver));
        Assert.AreEqual(1, changes);
        Assert.AreEqual(0, registry.PluginErrors.Count);
        CollectionAssert.AreEqual(new[] { ("first setup", 1), ("first dispose", 0), ("replacement setup", 0) }, measurements.ToArray());
    }

    [TestMethod]
    public void SameIdRegistrationsFromSetupAndDisposeRespectTheRetiringRegistration()
    {
        using RenderContext scene = new(12, 3);
        var registry = CoreSlots.CreateRegistry(scene, new App("host"));
        List<string> log = [];
        var cancelled = new SlotPlugin<App>("shared") { Setup = (_, _) => log.Add("cancelled setup"), Dispose = () => log.Add("cancelled dispose") };
        var replacement = new SlotPlugin<App>("shared") { Setup = (_, _) => log.Add("new setup") }
            .Add(Status, (_, _) => Label(scene, "new!"));
        using var old = registry.Register(new SlotPlugin<App>("shared")
        {
            Setup = (_, _) =>
            {
                log.Add("old setup");
                registry.Unregister("shared");
                registry.Register(cancelled).Dispose();
                log.Add("old setup returned");
            },
            Dispose = () =>
            {
                log.Add("old dispose");
                registry.Register(replacement);
                log.Add("old dispose returned");
            }
        });

        old.Dispose();
        CollectionAssert.AreEqual(new[] { "old setup", "old setup returned", "old dispose", "old dispose returned", "new setup" }, log.ToArray());
        Assert.AreEqual("shared", registry.Resolve(Status).Single().PluginId);
        Assert.AreEqual(0, registry.PluginErrors.Count);
    }

    [TestMethod]
    public async Task SetupFailureObserverCanRegisterSameIdAfterRollback()
    {
        await using HostedRuntimeDriver driver = new(12, 3);
        var scene = driver.Host.Context;
        var registry = CoreSlots.CreateRegistry(scene, new App("host"));
        var slot = new SlotRenderable<App, int>(scene, registry, Status, 0, SlotMode.Replace, fallback: () => [Label(scene, "none")]);
        scene.Root.Add(slot);
        await driver.StartAsync();
        List<string> log = [];
        registry.PluginFailed += (_, failure) =>
        {
            log.Add(failure.Phase.ToString());
            if (failure.Phase == PluginErrorPhase.Setup && failure.Error.Message == "setup failed")
                registry.Register(new SlotPlugin<App>(failure.PluginId!) { Setup = (_, owner) =>
                {
                    owner.MeasureLayout();
                    log.Add("recovery setup");
                } }
                    .Add(Status, (_, _) => Label(scene, "good")));
        };
        using var failed = registry.Register(new SlotPlugin<App>("recover")
        {
            Setup = (_, _) => throw new InvalidOperationException("setup failed"),
            Dispose = () => { log.Add("rollback"); throw new InvalidOperationException("rollback failed"); }
        });
        failed.Dispose();
        Assert.AreEqual("good", await Row(driver));
        CollectionAssert.AreEqual(new[] { "rollback", "Setup", "recovery setup", "Dispose" }, log.ToArray());
        CollectionAssert.AreEqual(new[] { "setup failed", "rollback failed" }, registry.PluginErrors.Select(error => error.Error.Message).ToArray());
    }

    [TestMethod]
    public async Task BrokenWinnerUsesPlaceholderOrFallbackWithoutTryingTheRunnerUp()
    {
        await using HostedRuntimeDriver driver = new(14, 3);
        var scene = driver.Host.Context;
        var registry = CoreSlots.CreateRegistry(scene, new App("host"));
        bool placeholderEnabled = true;
        TextRenderable? placeholder = null;
        int goodCalls = 0;
        var slot = new SlotRenderable<App, int>(scene, registry, Status, 0, SlotMode.SingleWinner,
            fallback: () => [Label(scene, "host")], failurePlaceholder: (failure, _) => placeholderEnabled
                ? [placeholder = Label(scene, "oops")]
                : throw new InvalidOperationException($"placeholder: {failure.PluginId}"),
            layout: new() { FlexDirection = FlexDirection.Row });
        scene.Root.Add(slot);
        using var bad = registry.Register(new SlotPlugin<App>("broken") { Order = -1 }
            .Add(Status, (_, _) => throw new InvalidOperationException("render failed")));
        using var good = registry.Register(new SlotPlugin<App>("working").Add(Status, (_, _) =>
        {
            goodCalls++;
            return Label(scene, "good");
        }));
        await driver.StartAsync();
        Assert.AreEqual("oops", await Row(driver));
        Assert.AreEqual(0, goodCalls);
        Assert.AreSame(placeholder, slot.Children.Single());

        placeholderEnabled = false;
        slot.Data = 1;
        Assert.AreEqual("host", await Row(driver));
        Assert.AreEqual(0, goodCalls);
        Assert.IsTrue(placeholder!.IsDisposed);
        CollectionAssert.AreEqual(new[] { PluginErrorPhase.Render, PluginErrorPhase.Render, PluginErrorPhase.ErrorPlaceholder },
            registry.PluginErrors.Select(e => e.Phase).ToArray());
        Assert.IsTrue(registry.PluginErrors.All(e => e.PluginId == "broken" && e.Slot == "status" && e.Source == PluginErrorSource.Core));
        slot.Mode = SlotMode.Replace;
        Assert.AreEqual("good", await Row(driver));
        Assert.AreEqual(1, goodCalls);
        slot.Mode = SlotMode.Append;
        Assert.AreEqual("hostgood", await Row(driver, 8));
    }

    [TestMethod]
    public async Task RepeatedRenderFailureRetainsTheMountedPlaceholder()
    {
        await using HostedRuntimeDriver driver = new(12, 3);
        var scene = driver.Host.Context;
        var registry = CoreSlots.CreateRegistry(scene, new App("host"));
        var placeholder = Label(scene, "oops");
        int placements = 0;
        placeholder.AttachmentChanged += (_, _) => placements++;
        registry.Register(new SlotPlugin<App>("broken").Add(Status, (_, _) => throw new InvalidOperationException("render")));
        var slot = new SlotRenderable<App, int>(scene, registry, Status, 0, SlotMode.Replace,
            fallback: () => [Label(scene, "none")], failurePlaceholder: (_, _) => [placeholder]);
        scene.Root.Add(slot);
        await driver.StartAsync();
        placeholder.Focusable = true;
        placeholder.Focus();
        Assert.AreEqual("oops", await Row(driver));
        int attached = placements;

        slot.Data = 1;
        Assert.AreEqual("oops", await Row(driver));
        Assert.AreSame(placeholder, slot.Children.Single());
        Assert.AreSame(placeholder, scene.Focused);
        Assert.AreEqual(attached, placements);
        CollectionAssert.AreEqual(new[] { PluginErrorPhase.Render, PluginErrorPhase.Render }, registry.PluginErrors.Select(error => error.Phase).ToArray());
    }

    [TestMethod]
    public async Task BorrowedNodesDetachBeforeCleanupAndCanReturnAsWinner()
    {
        await using HostedRuntimeDriver driver = new(12, 3);
        var scene = driver.Host.Context;
        var registry = CoreSlots.CreateRegistry(scene, new App("host"));
        List<string> log = [];
        var borrowed = Label(scene, "keep");
        var parent = new Renderable(scene);
        var slot = new SlotRenderable<App, int>(scene, registry, Status, 0, SlotMode.SingleWinner);
        parent.Add(slot);
        scene.Root.Add(parent);
        registry.Register(new SlotPlugin<App>("borrowed")
        {
            Dispose = () => { log.Add($"plugin:{borrowed.Parent is null}:{borrowed.IsDisposed}"); borrowed.Dispose(); }
        }.Add(Status, new CoreManagedSlot<App, int>((_, _) => { log.Add("render"); return borrowed; })
        {
            OnActivate = _ =>
            {
                log.Add($"on:{ReferenceEquals(slot, borrowed.Parent)}");
                throw new InvalidOperationException("activate");
            },
            OnDeactivate = _ =>
            {
                log.Add($"off:{borrowed.Parent is null}");
                throw new InvalidOperationException("deactivate");
            },
            OnDispose = _ => { log.Add("release"); throw new InvalidOperationException("managed cleanup"); }
        }));
        await driver.StartAsync();
        Assert.AreEqual("keep", await Row(driver));
        Assert.ThrowsExactly<InvalidOperationException>(() => borrowed.Dispose());
        using (registry.Register(new SlotPlugin<App>("other") { Order = -1 }.Add(Status, (_, _) => Label(scene, "new!"))))
        {
            Assert.AreEqual("new!", await Row(driver));
            Assert.IsNull(borrowed.Parent);
            Assert.IsFalse(borrowed.IsDisposed);
        }
        Assert.AreEqual("keep", await Row(driver));
        Assert.AreSame(borrowed, slot.Children.Single());
        slot.Data = 3;
        Assert.AreSame(borrowed, slot.Children.Single());
        parent.Dispose();
        Assert.IsFalse(borrowed.IsDisposed);
        Assert.IsNull(borrowed.Parent);
        Assert.IsTrue(registry.Unregister("borrowed"));
        Assert.IsTrue(borrowed.IsDisposed);
        CollectionAssert.AreEqual(new[] { "render", "on:True", "off:True", "render", "on:True", "render", "off:True", "release", "plugin:True:False" }, log.ToArray());
        CollectionAssert.AreEqual(new[] { PluginErrorPhase.Setup, PluginErrorPhase.Dispose, PluginErrorPhase.Setup,
            PluginErrorPhase.Dispose, PluginErrorPhase.Dispose },
            registry.PluginErrors.Select(e => e.Phase).ToArray());
    }

    [TestMethod]
    public async Task RemovingDuringActivationCleansBothMountsBeforePluginDisposal()
    {
        await using HostedRuntimeDriver driver = new(12, 4);
        var scene = driver.Host.Context;
        var registry = CoreSlots.CreateRegistry(scene, new App("host"));
        var first = new SlotRenderable<App, int>(scene, registry, Status, 1, SlotMode.Replace, fallback: () => [Label(scene, "one!")]);
        var second = new SlotRenderable<App, int>(scene, registry, Status, 2, SlotMode.Replace, fallback: () => [Label(scene, "two!")]);
        scene.Root.Add(first);
        scene.Root.Add(second);
        await driver.StartAsync();

        List<Renderable> borrowed = [];
        List<string> log = [];
        registry.Register(new SlotPlugin<App>("once")
        {
            Dispose = () =>
            {
                log.Add($"dispose:{borrowed.All(node => node.Parent is null && !node.IsDisposed)}");
                foreach (Renderable node in borrowed) node.Dispose();
            }
        }.Add(Status, new CoreManagedSlot<App, int>((_, data) =>
        {
            Renderable node = Label(scene, $"item {data}");
            borrowed.Add(node);
            return node;
        })
        {
            OnActivate = _ =>
            {
                log.Add("activate");
                if (borrowed.Count == 2) registry.Unregister("once");
            },
            OnDeactivate = _ => log.Add("deactivate"),
            OnDispose = _ => log.Add("release")
        }));

        Assert.AreEqual("one!", await Row(driver));
        Assert.AreEqual("two!", (await driver.CaptureAsync()).GetText(0, 1, 4));
        CollectionAssert.AreEqual(new[] { "activate", "activate", "deactivate", "release", "deactivate", "release", "dispose:True" }, log.ToArray());
        Assert.AreEqual(2, borrowed.Count);
        Assert.IsTrue(borrowed.All(node => node.IsDisposed));
        Assert.AreEqual(0, registry.PluginErrors.Count);
    }

    [TestMethod]
    public async Task DisposingAncestorProcessesSiblingRemovalsWithoutMountingNewContributions()
    {
        await using HostedRuntimeDriver driver = new(12, 4);
        var scene = driver.Host.Context;
        var registry = CoreSlots.CreateRegistry(scene, new App("host"));
        var parent = new Renderable(scene);
        var first = new SlotRenderable<App, string>(scene, registry, Detail, "");
        var second = new SlotRenderable<App, int>(scene, registry, Status, 0, SlotMode.Replace);
        parent.Add(first);
        parent.Add(second);
        scene.Root.Add(parent);
        var borrowed = Label(scene, "old!");
        bool detachedAtDisposal = false;
        registry.Register(new SlotPlugin<App>("replace")
        {
            Dispose = () => detachedAtDisposal = borrowed.Parent is null && !borrowed.IsDisposed
        }.Add(Status, new CoreManagedSlot<App, int>((_, _) => borrowed)));
        int renders = 0, activations = 0;
        registry.Register(new SlotPlugin<App>("trigger").Add(Detail, new CoreManagedSlot<App, string>((_, _) => Label(scene, "A"))
        {
            OnDispose = _ =>
            {
                registry.Unregister("replace");
                registry.Register(new SlotPlugin<App>("replace").Add(Status, new CoreManagedSlot<App, int>((_, _) =>
                {
                    renders++;
                    return Label(scene, "new!");
                }) { OnActivate = _ => activations++ }));
            }
        }));
        await driver.StartAsync();
        Assert.AreSame(borrowed, second.Children.Single());
        parent.Dispose();
        Assert.IsTrue(detachedAtDisposal);
        Assert.IsTrue(second.IsDisposed);
        Assert.AreEqual(0, renders);
        Assert.AreEqual(0, activations);

        scene.Root.Add(new SlotRenderable<App, int>(scene, registry, Status, 0));
        Assert.AreEqual("new!", await Row(driver));
        Assert.AreEqual(1, renders);
        Assert.AreEqual(1, activations);
        Assert.AreEqual(0, registry.PluginErrors.Count);
    }

    [TestMethod]
    public async Task MarkdownRetiringSlotProcessesFocusLossRemovalsWithoutRenderingReplacement()
    {
        await using HostedRuntimeDriver driver = new(12, 4);
        var scene = driver.Host.Context;
        var registry = CoreSlots.CreateRegistry(scene, new App("host"));
        var slot = new SlotRenderable<App, int>(scene, registry, Status, 0, SlotMode.Replace) { Focusable = true };
        var markdown = new MarkdownRenderable(scene)
        {
            Options = new() { RenderNode = (node, _) => node.Source == "old" ? slot : null },
            Content = "old"
        };
        scene.Root.Add(markdown);
        var borrowed = Label(scene, "old!");
        bool detachedAtDisposal = false;
        registry.Register(new SlotPlugin<App>("old")
        {
            Dispose = () => detachedAtDisposal = borrowed.Parent is null && !borrowed.IsDisposed
        }.Add(Status, new CoreManagedSlot<App, int>((_, _) => borrowed)));
        int focusLosses = 0, renders = 0, activations = 0;
        slot.LostFocus += (_, _) =>
        {
            focusLosses++;
            Assert.IsFalse(slot.IsDisposed);
            registry.Batch(() =>
            {
                registry.Unregister("old");
                registry.Register(new SlotPlugin<App>("new").Add(Status, new CoreManagedSlot<App, int>((_, _) =>
                {
                    renders++;
                    return Label(scene, "new!");
                }) { OnActivate = _ => activations++ }));
            });
        };
        await driver.StartAsync();
        slot.Focus();
        Assert.AreSame(slot, scene.Focused);
        Assert.AreEqual("old!", await Row(driver));

        markdown.Content = "done";
        Assert.AreEqual("done", await Row(driver));
        Assert.AreEqual(1, focusLosses);
        Assert.IsTrue(slot.IsDisposed && detachedAtDisposal);
        Assert.IsNull(scene.Focused);
        Assert.AreEqual(0, renders);
        Assert.AreEqual(0, activations);
        Assert.AreEqual(0, registry.PluginErrors.Count);
        Assert.AreEqual("new", registry.Resolve(Status).Single().PluginId);
        borrowed.Dispose();
    }

    [TestMethod]
    public async Task ReentrantRegistrationAndRenderDoNotPublishSupersededNodes()
    {
        await using HostedRuntimeDriver driver = new(12, 3);
        var scene = driver.Host.Context;
        var registry = CoreSlots.CreateRegistry(scene, new App("host"));
        var slot = new SlotRenderable<App, int>(scene, registry, Status, 0, SlotMode.Replace);
        scene.Root.Add(slot);
        await driver.StartAsync();
        int cancelledDisposals = 0;
        registry.Register(new SlotPlugin<App>("pending")
        {
            Setup = (_, _) => registry.Unregister("pending"),
            Dispose = () => cancelledDisposals++
        }.Add(Status, (_, _) => Label(scene, "late")));
        Assert.AreEqual(1, cancelledDisposals);
        Assert.AreEqual(0, slot.Children.Count);

        TextRenderable? stale = null;
        bool staleDisposed = false;
        int staleAttachments = 0;
        using var replaced = registry.Register(new SlotPlugin<App>("reused") { Dispose = () => staleDisposed = stale!.IsDisposed }
            .Add(Status, (_, _) =>
            {
                registry.Unregister("reused");
                registry.Register(new SlotPlugin<App>("reused").Add(Status, (_, n) => Label(scene, $"ok{n}!")));
                slot.Data = 7;
                stale = Label(scene, "stale");
                stale.AttachmentChanged += (_, _) => staleAttachments++;
                return stale;
            }));
        replaced.Dispose();
        Assert.AreEqual("ok7!", await Row(driver));
        Assert.IsTrue(staleDisposed);
        Assert.AreEqual(0, staleAttachments);
        Assert.AreEqual(0, registry.PluginErrors.Count);
    }

    [TestMethod]
    public void RejectsWrongSourcesAndReleasesEveryAcceptedNodeAfterPartialFailure()
    {
        using RenderContext scene = new(12, 3);
        using RenderContext other = new(scene.ResourceContext, 12, 3);
        var app = new App("host");
        var registry = CoreSlots.CreateRegistry(scene, app);
        Assert.AreSame(registry, CoreSlots.CreateRegistry(scene, app));
        Assert.AreNotSame(registry, CoreSlots.CreateRegistry(other, app));
        Assert.ThrowsExactly<InvalidOperationException>(() => CoreSlots.CreateRegistry(scene, app with { }));
        Assert.ThrowsExactly<InvalidOperationException>(() => CoreSlots.CreateRegistry<object>(scene, app));
        Assert.ThrowsExactly<ArgumentException>(() => new SlotRenderable<App, int>(other, registry, Status, 0));

        var foreign = Label(other, "foreign");
        var attached = Label(scene, "attached");
        scene.Root.Add(attached);
        TextRenderable? beforeBad = null, afterBad = null;
        using var plugin = registry.Register(new SlotPlugin<App>("wrong").Add(Status, (_, _) => foreign));
        using var slot = new SlotRenderable<App, int>(scene, registry, Status, 0, SlotMode.Replace,
            fallback: () => [Label(scene, "safe")],
            failurePlaceholder: (_, _) => [beforeBad = Label(scene, "before"), attached, afterBad = Label(scene, "after")]);
        Assert.AreEqual("safe", ((TextRenderable)slot.Children.Single()).Content);
        Assert.IsTrue(beforeBad!.IsDisposed && afterBad!.IsDisposed);
        Assert.IsFalse(foreign.IsDisposed || attached.IsDisposed);
        Assert.AreSame(scene.Root, attached.Parent);
        CollectionAssert.AreEqual(new[] { PluginErrorPhase.Render, PluginErrorPhase.ErrorPlaceholder }, registry.PluginErrors.Select(e => e.Phase).ToArray());

        TextRenderable? abandoned = null;
        using var valid = registry.Register(new SlotPlugin<App>("valid").Add(Detail, (_, _) => abandoned = Label(scene, "valid")));
        Assert.ThrowsExactly<InvalidOperationException>(() => new SlotRenderable<App, string>(scene, registry, Detail, "",
            fallback: () => throw new InvalidOperationException("bad fallback")));
        Assert.IsTrue(abandoned!.IsDisposed);
    }

    [TestMethod]
    public async Task SceneCloseDisposesUnusedRegistriesAndMountHooksOnTheOwner()
    {
        await using HostedRuntimeDriver driver = new(12, 3);
        var scene = driver.Host.Context;
        var app = new App("host");
        var registry = CoreSlots.CreateRegistry(scene, app);
        var unused = SlotRegistry<App>.Create(scene, "unused", app);
        List<(string, bool)> calls = [];
        void Log(string name) => calls.Add((name, scene.ResourceContext.CheckAccess()));
        var slot = new SlotRenderable<App, int>(scene, registry, Status, 0);
        scene.Root.Add(slot);
        var resource = Label(scene, "core");
        registry.Register(new SlotPlugin<App>("core") { Dispose = () => Log("plugin") }.Add(Status,
            new CoreManagedSlot<App, int>((_, _) => resource) { OnDispose = _ => Log("mount") }));
        unused.Register(new SlotPlugin<App>("unused") { Dispose = () => Log("unused") });
        await driver.StartAsync();
        Assert.AreEqual("core", await Row(driver));
        await driver.DisposeAsync();
        CollectionAssert.AreEqual(new[] { ("mount", true), ("plugin", true), ("unused", true) }, calls.ToArray());
        Assert.IsTrue(slot.IsDisposed && resource.IsDisposed && registry.IsDisposed && unused.IsDisposed);
        registry.Dispose();
        Assert.AreEqual(3, calls.Count);
        Assert.ThrowsExactly<ObjectDisposedException>(() => CoreSlots.CreateRegistry(scene, app));
    }

    [TestMethod]
    public async Task RejectedRecordingRetirementDoesNotLeavePartialIntents()
    {
        await using HostedRuntimeDriver driver = new(12, 3);
        var scene = driver.Host.Context;
        var registry = CoreSlots.CreateRegistry(scene, new App("host"));
        var parent = new Renderable(scene);
        var sibling = Label(scene, "safe");
        parent.Add(sibling);
        parent.Add(new SlotRenderable<App, int>(scene, registry, Status, 0));
        var trigger = Label(scene, "trigger");
        scene.Root.Add(parent);
        scene.Root.Add(trigger);
        trigger.AfterRender += (_, surface) => Assert.ThrowsExactly<InvalidOperationException>(() => surface.RequestRetirement(parent));
        await driver.StartAsync();
        Assert.AreEqual("safe", await Row(driver));
        Assert.IsFalse(parent.IsDisposed || sibling.IsDisposed);
    }

    private static TextRenderable Label(RenderContext scene, string content) => new(scene)
    {
        Content = content,
        Layout = new() { Width = content.Length, Height = 1, FlexShrink = 0 }
    };

    private static async Task<string> Row(HostedRuntimeDriver driver, int length = 4)
    {
        await driver.RunUntilIdleAsync();
        return (await driver.CaptureAsync()).GetText(0, 0, length);
    }
}
