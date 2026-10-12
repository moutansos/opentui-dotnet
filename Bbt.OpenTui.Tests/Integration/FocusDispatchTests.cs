using Bbt.OpenTui.Input;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;

namespace Bbt.OpenTui.Tests.Integration;

[TestClass]
public sealed class FocusDispatchTests
{
    [TestMethod]
    public async Task OnlyTheFocusedControlReceivesKeyAndPasteDefaults()
    {
        await using HostedRuntimeDriver driver = new();
        Field first = new(driver.Host.Context);
        Field second = new(driver.Host.Context);
        driver.Host.Root.Add(first);
        driver.Host.Root.Add(second);
        await driver.StartAsync();
        await driver.DispatchAsync(first.Focus);

        await driver.InputAsync(new KeyEventArgs("a", text: "a"));
        await driver.InputAsync(new PasteEventArgs("bc"u8.ToArray()));
        await driver.InputAsync(new KeyEventArgs("a", kind: KeyEventKind.Release));
        await driver.DispatchAsync(second.Focus);
        await driver.InputAsync(new KeyEventArgs("d", text: "d"));

        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual("abc", first.Value);
            Assert.AreEqual("d", second.Value);
            CollectionAssert.AreEqual(new[] { "down:a", "paste" }, first.Defaults);
            CollectionAssert.AreEqual(new[] { "down:d" }, second.Defaults);
        });
    }

    [TestMethod]
    public async Task GlobalAndWidgetHandlersCancelDefaultAndPropagationIndependently()
    {
        await using HostedRuntimeDriver driver = new();
        Field field = new(driver.Host.Context);
        List<string> calls = [];
        driver.Host.Root.Add(field);
        driver.Host.KeyDown += (_, key) =>
        {
            calls.Add("global:" + key.Key);
            Assert.IsNull(key.CurrentTarget);
            Assert.AreSame(field, key.Target);
            if (key.Key == "escape") { key.PreventDefault(); key.StopPropagation(); }
            else if (key.Key == "a") key.PreventDefault();
            else if (key.Key == "b") key.StopPropagation();
        };
        driver.Host.KeyDown += (_, key) => calls.Add("global-next:" + key.Key);
        field.KeyDown += (_, key) =>
        {
            calls.Add("widget:" + key.Key);
            Assert.AreSame(field, key.CurrentTarget);
            if (key.Key == "c")
            {
                key.PreventDefault();
                field.KeyDown += (_, later) => calls.Add("late:" + later.Key); // Visible to the next key only.
            }
            else if (key.Key == "d") key.StopPropagation();
        };
        field.KeyDown += (_, key) => calls.Add("widget-next:" + key.Key);
        driver.Host.Paste += (_, paste) => { calls.Add("paste-global"); paste.StopPropagation(); };
        field.Paste += (_, _) => calls.Add("paste-widget");
        await driver.StartAsync();
        await driver.DispatchAsync(field.Focus);

        await driver.InputAsync(new KeyEventArgs("escape"));
        await driver.InputAsync(new KeyEventArgs("a", text: "a"));
        await driver.InputAsync(new KeyEventArgs("b", text: "b"));
        await driver.InputAsync(new KeyEventArgs("c", text: "c"));
        await driver.InputAsync(new KeyEventArgs("d", text: "d"));
        await driver.InputAsync(new KeyEventArgs("e", text: "e"));
        await driver.InputAsync(new PasteEventArgs("z"u8.ToArray()));

        CollectionAssert.AreEqual(new[]
        {
            "global:escape",
            "global:a", "global-next:a", "widget:a", "widget-next:a",
            "global:b",
            "global:c", "global-next:c", "widget:c", "widget-next:c",
            "global:d", "global-next:d", "widget:d", // StopPropagation ends this list before the handler added for c.
            "global:e", "global-next:e", "widget:e", "widget-next:e", "late:e",
            "paste-global"
        }, calls, "actual: " + string.Join(",", calls));
        Assert.AreEqual("de", field.Value);
    }

    [TestMethod]
    public async Task FocusChangeDuringDispatchDoesNotDeliverTheSameKeyTwice()
    {
        await using HostedRuntimeDriver driver = new();
        Field first = new(driver.Host.Context);
        Field second = new(driver.Host.Context);
        List<string> calls = [];
        driver.Host.Root.Add(first);
        driver.Host.Root.Add(second);
        driver.Host.KeyDown += (_, key) =>
        {
            calls.Add("global:" + key.Key);
            if (key.Key == "g") second.Focus(); // Moves focus before the original target stage.
        };
        first.KeyDown += (_, key) =>
        {
            calls.Add("first:" + key.Key);
            if (key.Key == "w") second.Focus(); // Remaining listeners and the default see that focus has moved.
        };
        second.KeyDown += (_, key) => calls.Add("second:" + key.Key);
        await driver.StartAsync();
        await driver.DispatchAsync(first.Focus);

        await driver.InputAsync(new KeyEventArgs("g", text: "g"));
        await driver.InputAsync(new KeyEventArgs("w", text: "w"));
        await driver.DispatchAsync(first.Focus);
        await driver.InputAsync(new KeyEventArgs("w", text: "w"));
        await driver.InputAsync(new KeyEventArgs("n", text: "n"));

        await driver.DispatchAsync(() =>
        {
            CollectionAssert.AreEqual(new[] { "global:g", "global:w", "second:w", "global:w", "first:w", "global:n", "second:n" }, calls);
            Assert.AreEqual("", first.Value); // The key that moved focus did not insert into either field.
            Assert.AreEqual("wn", second.Value);
            Assert.AreSame(second, driver.Host.Focused);
            Assert.IsFalse(first.Focused);
        });
    }

    [TestMethod]
    public async Task HidingDetachingOrDisposingTheFocusedSubtreeLeavesNoFocus()
    {
        await using HostedRuntimeDriver driver = new();
        Field parent = new(driver.Host.Context, "parent");
        Field child = new(driver.Host.Context, "child");
        List<string> changes = [];
        parent.Add(child);
        driver.Host.Root.Add(parent);
        driver.Host.FocusChanged += (_, change) => changes.Add($"{change.Reason}:{change.Previous?.Id}->{change.Current?.Id}");
        await driver.StartAsync();
        await driver.DispatchAsync(() =>
        {
            child.Focus();
            Assert.IsTrue(parent.HasFocusedDescendant, "parent after focus");
            Assert.IsFalse(child.HasFocusedDescendant, "child after focus");
        });

        await driver.DispatchAsync(() =>
        {
            parent.Visible = false;
            Assert.AreEqual("Hidden:child->", changes[^1]);
            Assert.IsNull(driver.Host.Focused);
            Assert.IsFalse(parent.HasFocusedDescendant);
        });
        await driver.InputAsync(new KeyEventArgs("x", text: "x"));
        Assert.AreEqual("", await driver.ReadAsync(() => child.Value));

        await driver.DispatchAsync(() =>
        {
            parent.Visible = true;
            child.Focus();
            Assert.IsTrue(driver.Host.Root.Remove(parent));
            Assert.AreEqual("Detached:child->", changes[^1]);
            Assert.IsFalse(child.Focused);
        });
        await driver.DispatchAsync(() =>
        {
            driver.Host.Root.Add(parent);
            Assert.IsFalse(child.Focused); // Reattachment does not restore focus.
        });

        await driver.DispatchAsync(() =>
        {
            child.Focus();
            int commits = child.Commits.Count;
            child.Focusable = false;
            Assert.AreEqual("Unfocusable:child->", changes[^1]);
            Assert.AreEqual(commits, child.Commits.Count); // Becoming unfocusable does not commit a value.
        });

        await driver.DispatchAsync(() =>
        {
            child.Focusable = true;
            child.Focus();
            parent.Dispose();
            Assert.IsNull(driver.Host.Context.Focused);
            Assert.AreEqual("Disposed:child->", changes[^1]);
            CollectionAssert.AreEqual(new[] { "Hidden", "Detached" }, child.Commits);
        });
        Assert.IsTrue(child.IsDisposed);
    }

    [TestMethod]
    public async Task FocusRequestsDuringNotificationsAreQueuedAndRevalidated()
    {
        await using HostedRuntimeDriver driver = new();
        Field first = new(driver.Host.Context, "first");
        Field second = new(driver.Host.Context, "second");
        Field third = new(driver.Host.Context, "third");
        List<string> order = [];
        driver.Host.Root.Add(first);
        driver.Host.Root.Add(second);
        driver.Host.Root.Add(third);
        first.LostFocus += (_, _) =>
        {
            order.Add($"lost:{first.Focused}/{second.Focused}");
            third.Focus(); // Queued behind the current transition; skipped once third is hidden.
            third.Visible = false;
            second.Focus(); // Already focused by this transition, so the queued repeat is a no-op.
        };
        second.GotFocus += (_, _) => order.Add("got:second");
        driver.Host.FocusChanged += (_, change) => order.Add($"host:{change.Previous?.Id}->{change.Current?.Id}");
        await driver.StartAsync();
        await driver.DispatchAsync(() =>
        {
            first.Focus();
            second.Focus();
        });

        await driver.DispatchAsync(() =>
        {
            CollectionAssert.AreEqual(new[] { "host:->first", "lost:False/True", "got:second", "host:first->second" }, order,
                "actual: " + string.Join(",", order));
            Assert.AreSame(second, driver.Host.Focused);
            Assert.IsFalse(third.Focused);
        });
        CollectionAssert.AreEqual(new[] { "Explicit" }, first.Commits);
    }

    [TestMethod]
    public async Task ReparentingKeepsFocusAndAncestorFlags()
    {
        await using HostedRuntimeDriver driver = new();
        Field first = new(driver.Host.Context);
        Field second = new(driver.Host.Context);
        Field child = new(driver.Host.Context);
        int losses = 0;
        first.Add(child);
        driver.Host.Root.Add(first);
        driver.Host.Root.Add(second);
        child.LostFocus += (_, _) => losses++;
        await driver.StartAsync();
        await driver.DispatchAsync(() =>
        {
            child.Focus();
            second.Add(child);
            Assert.IsTrue(child.Focused, "child focused after reparent");
            Assert.IsFalse(first.HasFocusedDescendant, "old parent");
            Assert.IsTrue(second.HasFocusedDescendant, "new parent");
            child.Blur();
            child.Blur();
        });

        await driver.DispatchAsync(() =>
        {
            Assert.AreEqual(1, losses);
            Assert.IsNull(driver.Host.Focused);
            Assert.IsFalse(second.HasFocusedDescendant);
        });
    }

    [TestMethod]
    public void RemovingOrDisposingClearsAncestorFocusFlags()
    {
        using RenderContext context = new();
        Field parent = new(context, "parent");
        Field child = new(context, "child");
        Field sibling = new(context, "sibling");
        parent.Add(child);
        context.Root.Add(parent);
        context.Root.Add(sibling);
        child.Focus();

        Assert.IsTrue(parent.Remove(child));
        Assert.IsFalse(child.Focused, "removed child");
        Assert.IsFalse(parent.HasFocusedDescendant, "parent after remove");
        Assert.IsFalse(context.Root.HasFocusedDescendant, "root after remove");

        parent.Add(child);
        child.Focus();
        child.Dispose();
        Assert.IsNull(context.Focused);
        Assert.IsFalse(parent.HasFocusedDescendant);
        Assert.IsFalse(context.Root.HasFocusedDescendant);

        parent.Add(sibling);
        sibling.Focus();
        Assert.IsTrue(context.Root.HasFocusedDescendant, "root before parent dispose");
        parent.Dispose();
        Assert.IsTrue(sibling.IsDisposed, "sibling disposed with parent");
        Assert.IsNull(context.Focused);
        Assert.IsFalse(context.Root.HasFocusedDescendant, "root after parent dispose");
    }

    [TestMethod]
    public void DisposingTheNewTargetDuringLostFocusDoesNotStickFocus()
    {
        using RenderContext context = new();
        Field first = new(context, "first");
        Field second = new(context, "second");
        List<string> host = [];
        context.Root.Add(first);
        context.Root.Add(second);
        context.WidgetFocusChanged += (_, change) => host.Add($"{change.Reason}:{change.Previous?.Id}->{change.Current?.Id}");
        first.LostFocus += (_, _) => second.Dispose();
        first.Focus();

        second.Focus();

        Assert.IsNull(context.Focused);
        Assert.IsTrue(second.IsDisposed);
        Assert.IsFalse(context.Root.HasFocusedDescendant);
        CollectionAssert.AreEqual(new[] { "Explicit:->first", "Disposed:second->" }, host);
        first.Focus();
        Assert.AreSame(first, context.Focused);
    }

    [TestMethod]
    public void BlurInvalidatesEvenWithoutAnAncestorFlagChange()
    {
        using RenderContext context = new();
        using OptimizedBuffer buffer = new(4, 2);
        // The root has no ancestors, so only the blur itself can request the repaint of focus-dependent styling.
        context.Root.Focusable = true;
        context.Root.Focus();
        context.Paint(buffer);
        Assert.IsFalse(context.IsDirty);

        context.Root.Blur();

        Assert.IsFalse(context.Root.Focused);
        Assert.IsTrue(context.IsDirty);
    }

    [TestMethod]
    public void IneligibleFocusIsANoOpBeforeTheHostStarts()
    {
        using RenderContext context = new();
        Field hidden = new(context) { Visible = false };
        Field detached = new(context);
        Field plain = new(context);
        context.Root.Add(hidden);
        plain.Focusable = false;

        hidden.Focus();
        detached.Focus();
        plain.Focus();

        Assert.IsNull(context.Focused);
        Assert.IsFalse(hidden.Focused || detached.Focused || plain.Focused);
        Assert.ThrowsExactly<ObjectDisposedException>(() => { plain.Dispose(); plain.Focus(); });
    }

    [TestMethod]
    public void AncestorHidingSuspendsDescendantCleanup()
    {
        using RenderContext context = new();
        Probe parent = new(context);
        Probe child = new(context);
        parent.Add(child);
        context.Root.Add(parent);
        int cleanups = 0;
        child.Track(() => cleanups++);

        parent.Visible = false;
        parent.Visible = false;
        Assert.AreEqual(1, cleanups);
        parent.Visible = true;
        Assert.AreEqual(1, cleanups);
        child.Visible = false;
        Assert.AreEqual(2, cleanups);
    }

    private class Field : Renderable
    {
        public string Value { get; private set; } = "";
        public List<string> Defaults { get; } = [];
        public List<string> Commits { get; } = [];

        public Field(RenderContext context, string? id = null) : base(context, id) => Focusable = true;

        protected override void OnKeyDown(KeyEventArgs key)
        {
            Defaults.Add("down:" + key.Key);
            if (key.Text is not null) Value += key.Text;
        }

        protected override void OnPaste(PasteEventArgs paste)
        {
            Defaults.Add("paste");
            Value += paste.Text;
        }

        protected override void CommitFocusedValue(FocusChangeReason reason)
        {
            Assert.IsFalse(Focused);
            Commits.Add(reason.ToString());
        }
    }

    private sealed class Probe : Renderable
    {
        public Probe(RenderContext context) : base(context) { }
        public IDisposable Track(Action cleanup) => RegisterCleanup(cleanup);
    }
}
