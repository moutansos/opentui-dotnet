using Bbt.OpenTui.Input;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Renderables;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Tests.Harness;
using Bbt.OpenTui.Text;
using static Bbt.OpenTui.Interop.NativeConstants;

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
    public async Task HostFocusSubscribersDoNotSeeASupersededGain()
    {
        await using HostedRuntimeDriver driver = new();
        Field field = new(driver.Host.Context, "field");
        driver.Host.Root.Add(field);
        List<string> order = [];
        driver.Host.FocusChanged += (sender, change) =>
        {
            Assert.AreSame(driver.Host, sender);
            order.Add($"first:{change.Reason}");
            if (change.Current is not null)
            {
                field.Visible = false;
                field.Visible = true;
            }
        };
        driver.Host.FocusChanged += (_, change) => order.Add($"second:{change.Reason}");
        await driver.StartAsync();
        await driver.DispatchAsync(field.Focus);
        CollectionAssert.AreEqual(new[] { "first:Explicit", "first:Hidden", "second:Hidden" }, order);
        Assert.IsNull(driver.Host.Focused);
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
        using RenderContext context = new(4, 2);
        // The root has no ancestors, so only the blur itself can request the repaint of focus-dependent styling.
        context.Root.Focusable = true;
        context.Root.Focus();
        Assert.IsNotNull(context.Render().Presentation.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult());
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

    [TestMethod]
    public void NativeEditorPlacesCursorAndPointerAndReleasesFocusOnTreeChanges()
    {
        using ResourceContext owner = new();
        using RenderContext scene = new(owner, 20, 6);
        using EditBuffer document = new(owner) { Text = "abcd" };
        using EditorView view = document.CreateView(8, 1);
        using NativeEditor editor = new(scene, view, left: 3, top: 1);
        view.SetCursorByOffset(2);
        Renderable parent = new(scene);
        Renderable nextParent = new(scene);
        scene.Root.Add(parent);
        scene.Root.Add(nextParent);
        parent.Add(editor);
        editor.GotFocus += (_, _) => Assert.IsTrue(owner.CheckAccess());
        editor.Focus();
        Present(scene);
        CheckCursor();
        StringAssert.Contains(System.Text.Encoding.UTF8.GetString(scene.Session.GetMemoryOutput()), "\x1b]22;text\x1b\\");

        nextParent.Add(editor);
        Assert.IsFalse(parent.HasFocusedDescendant);
        Assert.IsTrue(nextParent.HasFocusedDescendant);
        Present(scene);
        CheckCursor();

        Assert.IsTrue(nextParent.Remove(editor));
        nextParent.Add(editor); // Native focus must not revive on the first paint after reattachment.
        Present(scene);
        Assert.IsNull(scene.Focused);
        Assert.AreEqual(0u, Cursor(scene).visible);

        editor.Focus();
        nextParent.Visible = false;
        nextParent.Visible = true;
        Present(scene);
        Assert.IsNull(scene.Focused);
        Assert.AreEqual(0u, Cursor(scene).visible);

        editor.Focus();
        Present(scene);
        CheckCursor();
        editor.Blur();
        Present(scene);
        Assert.AreEqual(0u, Cursor(scene).visible);

        using RenderContext peer = new(owner, 4, 2);
        // Cross-owner checks are covered below; this is a second Session on the SAME owner.
        Present(peer);
        Assert.AreEqual(0u, Cursor(peer).visible);

        void CheckCursor()
        {
            ot_scene_cursor_state cursor = Cursor(scene);
            Assert.AreEqual(1u, cursor.visible);
            Assert.AreEqual(6u, cursor.x); // absolute left + native visual column + 1
            Assert.AreEqual(2u, cursor.y);
            Assert.AreEqual(1u, cursor.style);
            Assert.AreEqual(1u, cursor.blinking);
        }
    }

    [TestMethod]
    public void QueuedHiddenLossClearsNativeFocusBeforeReentrantPaint()
    {
        using RenderContext scene = new(20, 6);
        using EditBuffer document = new(scene.ResourceContext) { Text = "text" };
        using EditorView view = document.CreateView(8, 1);
        using NativeEditor editor = new(scene, view, left: 2, top: 1);
        Field first = new(scene);
        scene.Root.Add(first);
        scene.Root.Add(editor);
        List<string> changes = [];
        first.Focus();
        FrameSubmission? reentrant = null;
        first.LostFocus += (_, _) =>
        {
            Assert.IsTrue(editor.Focused, "managed notification still sees the incoming focus");
            editor.Visible = false;
            editor.Visible = true;
            reentrant = scene.Render();
            Assert.AreEqual(0u, Cursor(scene).visible, "obsolete native focus must not paint in this interval");
        };
        editor.GotFocus += (_, _) => Assert.Fail("superseded gain");
        editor.LostFocus += (_, change) => changes.Add(change.Reason.ToString());
        editor.Focus();
        Assert.IsNotNull(reentrant!.Presentation.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult());
        Assert.IsNull(scene.Focused);
        CollectionAssert.AreEqual(new[] { "Hidden" }, changes);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AncestorCleanupCannotRestoreSupersededEditorFocus(bool throwFromCleanup)
    {
        using RenderContext scene = new(20, 6);
        using EditBuffer document = new(scene.ResourceContext) { Text = "text" };
        using EditorView view = document.CreateView(8, 1);
        using NativeEditor editor = new(scene, view, left: 2, top: 1);
        Probe parent = new(scene);
        Field peer = new(scene);
        scene.Root.Add(parent);
        scene.Root.Add(peer);
        parent.Add(editor);
        List<string> order = [];
        FrameSubmission? reentrant = null;
        uint? cursor = null;
        var marker = new IOException("first cleanup failed");
        IDisposable? first = null, second = null;
        // Use one-shot registrations in this test: teardown need not re-run the fixture.
        first = parent.Track(() => { first!.Dispose(); order.Add("first"); if (throwFromCleanup) throw marker; });
        second = parent.Track(() =>
        {
            second!.Dispose();
            order.Add("show");
            parent.Visible = true;
            reentrant = scene.Render();
            cursor = Cursor(scene).visible;
        });
        editor.GotFocus += (_, _) =>
        {
            order.Add("gain");
            peer.Focus(); // The earlier queued gain must not erase the accepted Hidden loss.
            parent.Visible = false;
        };
        editor.GotFocus += (_, _) => order.Add("stale-gain");
        editor.LostFocus += (_, change) => order.Add($"loss:{change.Reason}");
        peer.GotFocus += (_, _) => order.Add("peer");

        if (throwFromCleanup) Assert.AreSame(marker, Assert.ThrowsExactly<IOException>(editor.Focus));
        else editor.Focus();
        Assert.IsNotNull(reentrant!.Presentation.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult());
        Assert.AreEqual(0u, cursor);
        Assert.IsTrue(parent.Visible);
        Assert.IsFalse(editor.Focused);
        Assert.AreSame(peer, scene.Focused);
        CollectionAssert.AreEqual(new[] { "gain", "first", "show", "loss:Hidden", "peer" }, order);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void DisposalDuringAncestorCleanupPreservesLatchedLoss(bool recorded, bool throwFromCleanup)
    {
        using RenderContext scene = new(20, 6);
        using EditBuffer document = new(scene.ResourceContext) { Text = "text" };
        using EditorView view = document.CreateView(8, 1);
        using NativeEditor editor = new(scene, view, left: 2, top: 1);
        Probe parent = new(scene);
        Field peer = new(scene) { Layout = new() { Position = PositionType.Absolute, Inset = new() { Left = 14 }, Width = 4, Height = 1 } };
        scene.Root.Add(parent);
        scene.Root.Add(peer);
        parent.Add(editor);
        editor.Focus();
        Present(scene);
        Assert.AreEqual(1u, Cursor(scene).visible);
        if (throwFromCleanup) editor.Blur();

        var cleanupError = new IOException("ancestor cleanup");
        var lossError = new IOException("retired node listener");
        List<string> order = [];
        FrameSubmission? submission = null;
        bool retire = false;
        if (recorded)
            peer.AfterRender += (_, surface) => { if (retire && !editor.IsDisposed) surface.RequestRetirement(editor); };
        using var registration = parent.Track(() =>
        {
            order.Add("cleanup");
            peer.Focus();
            if (recorded)
            {
                retire = true;
                submission = scene.Render();
            }
            else editor.Dispose();
            Assert.IsTrue(editor.IsDisposed);
            Assert.IsNull(scene.Focused, "accepted destruction cleared focus without dispatching early");
            order.Add("retired");
            if (throwFromCleanup) throw cleanupError;
        });
        FocusChangedEventArgs? loss = null;
        editor.LostFocus += (sender, change) =>
        {
            Assert.AreSame(editor, sender);
            Assert.IsTrue(editor.IsDisposed);
            Assert.IsNull(scene.Focused);
            Assert.AreEqual(FocusChangeReason.Hidden, change.Reason);
            loss = change;
            order.Add("node");
            if (throwFromCleanup) throw lossError;
        };
        editor.LostFocus += (_, change) => { Assert.AreSame(loss, change); order.Add("second-node"); };
        scene.WidgetFocusChanged += (sender, change) =>
        {
            if (!ReferenceEquals(change.Previous, editor)) return;
            Assert.AreSame(scene, sender);
            Assert.AreSame(loss, change);
            Assert.IsNull(change.Current);
            order.Add("scene");
        };
        peer.GotFocus += (_, _) => order.Add("peer");
        if (throwFromCleanup)
        {
            // Disposal while a gain subscriber is active must not drain the pending
            // loss or publish any later gain. Preserve both independent exceptions.
            editor.GotFocus += (_, _) => parent.Visible = false;
            editor.GotFocus += (_, _) => order.Add("stale-gain");
            var errors = Assert.ThrowsExactly<AggregateException>(editor.Focus).Flatten().InnerExceptions;
            CollectionAssert.AreEqual(new[] { cleanupError, lossError }, errors.ToArray());
        }
        else parent.Visible = false;

        if (recorded) Assert.IsNotNull(submission!.Presentation.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult());
        Assert.AreSame(peer, scene.Focused);
        Present(scene);
        Assert.AreEqual(0u, Cursor(scene).visible);
        Assert.IsNull(scene.HitTest(new(2, 1)));
        CollectionAssert.AreEqual(new[] { "cleanup", "retired", "node", "second-node", "scene", "peer" }, order);
    }

    [TestMethod]
    public void TransportFailureDuringLossSuppressesRemainingAndQueuedGainsButAllowsBlur()
    {
        using RenderContext scene = new(new NativeSession(20, 3, SessionOutput.ToWriter(_ => -1)));
        NativeSession session = scene.Session;
        Field first = new(scene), candidate = new(scene), queued = new(scene);
        scene.Root.Add(first);
        scene.Root.Add(candidate);
        scene.Root.Add(queued);
        first.Focus();
        List<string> order = [];
        candidate.GotFocus += (_, _) => order.Add("candidate");
        queued.GotFocus += (_, _) => order.Add("queued");
        candidate.LostFocus += (_, change) => order.Add($"loss:{change.Reason}");
        scene.WidgetFocusChanged += (_, change) => { if (change.Current is not null) order.Add("host"); };
        first.LostFocus += (_, _) =>
        {
            queued.Focus();
            session.Write([0xfe]);
            Assert.AreEqual(OT_OUTPUT_FAILED, Assert.ThrowsExactly<NativeException>(() => session.Pump()).Error.Status);
        };
        try
        {
            candidate.Focus();
            Assert.AreSame(candidate, scene.Focused, "native and managed accepted the candidate before the failure");
            Assert.IsEmpty(order, "no continued or deferred gain after transport loss");
            Assert.AreEqual(OT_OUTPUT_FAILED, Assert.ThrowsExactly<NativeException>(queued.Focus).Error.Status, "direct checked gain still reports failure");
            candidate.Blur();
            Assert.IsNull(scene.Focused);
            CollectionAssert.AreEqual(new[] { "loss:Explicit" }, order);
        }
        finally { session.CancelTransport(); }
    }

    [TestMethod]
    public void RecordedEditorRetirementClearsCursorBeforeQueuedRefocus()
    {
        using RenderContext scene = new(20, 6);
        using EditBuffer document = new(scene.ResourceContext) { Text = "text" };
        using EditorView view = document.CreateView(8, 1);
        using EditorView otherView = document.CreateView(8, 1);
        using NativeEditor victim = new(scene, view, left: 2, top: 1);
        using NativeEditor survivor = new(scene, otherView, left: 4, top: 3);
        scene.Root.Add(victim);
        scene.Root.Add(survivor);
        victim.Focus();
        Present(scene);
        Assert.AreEqual(1u, Cursor(scene).visible);
        List<string> order = [];
        victim.LostFocus += (_, change) =>
        {
            Assert.AreEqual(FocusChangeReason.Disposed, change.Reason);
            Assert.IsTrue(victim.IsDisposed);
            Assert.IsNull(scene.Focused);
            Assert.IsNull(scene.HitTest(new(2, 1)));
            Assert.AreEqual(0u, Cursor(scene).visible);
            survivor.Focus();
            Assert.IsFalse(survivor.Focused);
            order.Add("lost");
        };
        survivor.GotFocus += (_, _) => order.Add("gained");
        survivor.AfterRender += (_, surface) => { if (!victim.IsDisposed) surface.RequestRetirement(victim); };
        Present(scene);
        CollectionAssert.AreEqual(new[] { "lost", "gained" }, order);
        Assert.AreSame(survivor, scene.Focused);
        Present(scene);
        Assert.AreEqual(1u, Cursor(scene).visible);
        Assert.AreEqual(5u, Cursor(scene).x);
        Assert.AreEqual(4u, Cursor(scene).y);
    }

    [TestMethod]
    public void BorrowedContextSurvivesQueuedFocusAndSessionRetirement()
    {
        using ResourceContext owner = new();
        using RenderContext scene = new(owner, 10, 2);
        using RenderContext peer = new(owner, 10, 2);
        using RenderContext foreign = new(10, 2);
        Field previous = new(scene), retiring = new(scene), queued = new(scene), sibling = new(peer);
        scene.Root.Add(previous);
        scene.Root.Add(retiring);
        scene.Root.Add(queued);
        peer.Root.Add(sibling);
        sibling.Focus();
        previous.Focus();
        int gains = 0, losses = 0;
        previous.LostFocus += (_, _) =>
        {
            queued.Focus();
            scene.Session.CancelTransport();
        };
        retiring.GotFocus += (_, _) => gains++;
        queued.GotFocus += (_, _) => gains++;
        retiring.LostFocus += (_, change) =>
        {
            Assert.IsTrue(owner.CheckAccess());
            Assert.AreEqual(FocusChangeReason.Disposed, change.Reason);
            losses++;
        };
        retiring.Focus();
        // Join the actual retirement, not just the cancellation request, before managed disposal.
        scene.Session.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(() => scene.HitTest(new(0, 0)));
        Assert.ThrowsExactly<ObjectDisposedException>(() => scene.GetLinkIdAt(new(0, 0)));
        Assert.ThrowsExactly<ObjectDisposedException>(() => scene.GetLinkAt(new(0, 0)));
        scene.Dispose();
        Assert.AreEqual(0, gains);
        Assert.AreEqual(1, losses);
        Assert.AreSame(sibling, peer.Focused);
        Present(peer);
        foreign.Mutate(() =>
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => peer.HitTest(new(0, 0)));
            Assert.ThrowsExactly<InvalidOperationException>(() => peer.GetLinkIdAt(new(0, 0)));
            Assert.ThrowsExactly<InvalidOperationException>(() => peer.GetLinkAt(new(0, 0)));
            Assert.ThrowsExactly<InvalidOperationException>(sibling.Blur);
        });
        Assert.AreSame(sibling, peer.Focused);
    }

    private static void Present(RenderContext scene) =>
        Assert.IsNotNull(scene.Render().Presentation.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult());

    private static unsafe ot_scene_cursor_state Cursor(RenderContext scene) => scene.Session.WithHandle((owner, session) =>
    {
        ot_scene_cursor_state cursor = ot_scene_cursor_state.Init();
        owner.Check(Native.ot_scene_get_cursor_state(owner.Pointer, &session, &cursor), "fixture cursor observation", session);
        return cursor;
    });

    // Fixture only: the managed editor widget has not been migrated. Bind a real production
    // EditorView to the native node and exercise ordinary Renderable focus (no test focus setter).
    private sealed class NativeEditor : Renderable
    {
        internal unsafe NativeEditor(RenderContext scene, EditorView view, int left, int top) : base(scene, null, OT_SCENE_EDITOR)
        {
            Layout = new() { Position = PositionType.Absolute, Inset = new() { Left = left, Top = top }, Width = 8, Height = 1 };
            Focusable = true;
            EditorView.Bind(scene.ResourceContext, NodeHandle, view);
            scene.Mutate(() =>
            {
                NativeOwnerState owner = scene.ResourceContext.Native.State;
                ot_handle node = NodeHandle(owner);
                ot_scene_editor_options options = ot_scene_editor_options.Init();
                options.show_cursor = options.blinking = 1;
                options.style = 1;
                options.mouse_pointer = OT_MOUSE_POINTER_TEXT;
                OptimizedBuffer.Pack(options.color, Color.White);
                owner.Check(Native.ot_scene_set_editor_options(owner.Pointer, &node, &options), "fixture editor options", node);
            });
        }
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
