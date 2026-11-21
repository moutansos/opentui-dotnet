using System.Runtime.CompilerServices;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Tests.Text;

[TestClass]
public sealed class EditEventTests
{
    [TestMethod]
    public void CallbacksArePostNativeOrderedAndReentrantAfterCompaction()
    {
        using ResourceContext owner = new();
        using EditBuffer edit = new(owner), sibling = new(owner);
        using EditorView view = edit.CreateView(20, 3);
        List<EditChangeKind> kinds = [];
        EditChangeKind[] insert = [EditChangeKind.CursorChanged, EditChangeKind.ContentChanged];
        int siblingEvents = 0;
        sibling.Changed += (_, _) => siblingEvents++;
        EventHandler<EditChangeKind> handler = (source, change) =>
        {
            Assert.AreSame(edit, source);
            Assert.IsTrue(owner.CheckAccess());
            kinds.Add(change);
            if (kinds.Count == 1)
            {
                Assert.AreEqual("a界", edit.Text, "Editing finished before the first observer reads it");
                Assert.AreEqual(3u, view.CursorOffset);
                Compact();
                edit.Insert("!");
                sibling.Insert("unrelated");
                CollectionAssert.AreEqual(new[] { EditChangeKind.CursorChanged }, kinds, "Same document reentry does not interleave batches");
            }
        };
        edit.Changed += handler;
        Compact();
        edit.Insert("a界");
        CollectionAssert.AreEqual(insert.Concat(insert).ToArray(), kinds);
        Assert.AreEqual("a界!", edit.Text);
        Assert.AreEqual(2, siblingEvents);
        edit.Changed -= handler;
        edit.Insert("?");
        Assert.AreEqual(4, kinds.Count);
    }

    [TestMethod]
    public void DestroyingViewInAnEditHandlerDoesNotStrandSiblingViewsOrDeliverStaleSelectionEvents()
    {
        using ResourceContext owner = new();
        using EditBuffer edit = new(owner) { Text = "abc" };
        using EditorView view = edit.CreateView(10, 3), sibling = edit.CreateView(10, 3);
        view.Select(0, 1);
        int viewUpdates = 0, contentUpdates = 0;
        view.SelectionChanged += () => viewUpdates++;
        edit.Changed += (_, kind) =>
        {
            if (kind != EditChangeKind.ContentChanged) return;
            Assert.AreEqual("bc", edit.Text);
            Assert.ThrowsExactly<InvalidOperationException>(owner.Dispose);
            view.Dispose();
            Compact();
            Assert.AreEqual(0u, sibling.CursorOffset);
            contentUpdates++;
        };
        view.DeleteSelection();
        Assert.AreEqual(1, contentUpdates);
        Assert.AreEqual(0, viewUpdates);
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = view.Selection);
        Assert.AreEqual("bc", edit.Text);
    }

    [TestMethod]
    public void DisposalDuringDeliverySuppressesQueuedEventsAndDoesNotRouteToReusedSlot()
    {
        using ResourceContext owner = new(new ResourceContextOptions { ObjectCapacity = 1 });
        using EditBuffer edit = new(owner);
        using EditorView view = edit.CreateView(9, 2);
        ot_handle original = edit.Use(NativeOperation.Read, static (_, handle) => handle);
        int called = 0;
        edit.Changed += (_, _) => { called++; edit.Insert("nested"); edit.Dispose(); };
        edit.Changed += (_, _) => Assert.Fail("A disposed source must not start another handler");
        edit.Insert("outer");
        Assert.AreEqual(1, called);
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = view.VisualCursor);
        using EditBuffer replacement = new(owner);
        ot_handle current = replacement.Use(NativeOperation.Read, static (_, handle) => handle);
        if (original.slot != current.slot)
        {
            // The dependent view also freed a slot. The next allocation must encounter the old document slot.
            using EditBuffer next = new(owner);
            current = next.Use(NativeOperation.Read, static (_, handle) => handle);
        }
        Assert.AreEqual(original.slot, current.slot);
        Assert.AreNotEqual(original.generation, current.generation);
        int fresh = 0;
        replacement.Changed += (_, _) => fresh++;
        replacement.Insert("fresh");
        Assert.AreEqual(2, fresh);
        Assert.AreEqual(1, called);
    }

    [TestMethod]
    public void OffOwnerReleaseDuringDeliveryDoesNotStartAnotherSubscriber()
    {
        using ResourceContext owner = new();
        using EditBuffer edit = new(owner);
        using ManualResetEventSlim entered = new(), resume = new();
        edit.Changed += (_, _) =>
        {
            entered.Set();
            Assert.IsTrue(resume.Wait(TimeSpan.FromSeconds(5)));
        };
        edit.Changed += (_, _) => Assert.Fail("The release request closed edit delivery");
        Task change = owner.InvokeAsync(() => edit.Insert("content"));
        Task? close = null;
        try
        {
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(5)));
            close = Task.Run(edit.Dispose);
            Assert.IsTrue(SpinWait.SpinUntil(() => !edit.IsLive, TimeSpan.FromSeconds(5)), "Dispose posted to the blocked owner");
            Assert.ThrowsExactly<ObjectDisposedException>(() => edit.Changed += (_, _) => Assert.Fail("late subscription"));
        }
        finally { resume.Set(); }
        change.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        close!.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = edit.CursorPosition);
    }

    [TestMethod]
    public void SubscriberErrorsAreReportedAfterAcceptanceAndDoNotPoisonLaterEdits()
    {
        using ResourceContext owner = new();
        using EditBuffer edit = new(owner);
        int calls = 0;
        var failure = new InvalidOperationException("application");
        EventHandler<EditChangeKind> handler = (_, kind) => { if (kind == EditChangeKind.CursorChanged) throw failure; };
        edit.Changed += handler;
        edit.Changed += (_, _) => calls++;
        Assert.AreSame(failure, Assert.ThrowsExactly<InvalidOperationException>(() => edit.Insert("yes")));
        Assert.AreEqual(2, calls);
        Assert.AreEqual("yes", edit.Text);
        edit.Changed -= handler;
        edit.Undo();
        Assert.AreEqual("", edit.Text);
        Assert.IsGreaterThan(2, calls);
    }

    [TestMethod]
    public void AcceptedEditAndReentrySettleBeforeConcurrentContextClose()
    {
        using ResourceContext owner = new();
        using EditBuffer edit = new(owner);
        using EditorView view = edit.CreateView(10, 3);
        using ManualResetEventSlim entered = new(), resume = new();
        List<EditChangeKind> events = [];
        edit.Changed += (_, kind) =>
        {
            events.Add(kind);
            if (events.Count != 1) return;
            entered.Set();
            Assert.IsTrue(resume.Wait(TimeSpan.FromSeconds(5)));
            Assert.AreEqual("one", edit.Text);
            edit.Insert(" two");
            Assert.AreEqual("one two", edit.Text);
        };
        Task change = owner.InvokeAsync(() => edit.Insert("one"));
        Task? close = null;
        try
        {
            Assert.IsTrue(entered.Wait(TimeSpan.FromSeconds(5)));
            close = Task.Run(owner.Dispose);
            Assert.IsTrue(SpinWait.SpinUntil(() => owner.Native.State.Phase == NativeOwnerPhase.Closing, TimeSpan.FromSeconds(5)));
            Assert.ThrowsExactly<ObjectDisposedException>(() => owner.Invoke(() => Assert.Fail("Close rejects new work")));
        }
        finally { resume.Set(); }
        change.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        close!.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        CollectionAssert.AreEqual(new[] { EditChangeKind.CursorChanged, EditChangeKind.ContentChanged, EditChangeKind.CursorChanged, EditChangeKind.ContentChanged }, events);
        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = view.VisualCursor);
    }

    [TestMethod]
    public unsafe void ObserverIdentityMismatchCannotUnwindNativeOrPoisonTheNextCapture()
    {
        using ResourceContext owner = new();
        using EditBuffer first = new(owner), other = new(owner);
        int published = 0;
        first.Changed += (_, _) => published++;
        var simulated = new InvalidOperationException("extra boundary error");
        AggregateException failure = Assert.ThrowsExactly<AggregateException>(() => first.Mutate((state, _) =>
            other.Use<int>(NativeOperation.Mutation, (inner, handle) =>
            {
                // Exercise the real native observer with the wrong edit identity in its
                // managed capture scope. The checked mutation and native callback both run.
                byte value = (byte)'a';
                inner.Check(Native.ot_edit_buffer_insert_text(inner.Pointer, &handle, &value, 1), "fixture insert", handle);
                throw simulated;
            })));
        Assert.AreSame(simulated, failure.InnerExceptions[0]);
        Assert.IsInstanceOfType<InvalidDataException>(failure.InnerExceptions[1]);
        Assert.AreEqual("a", other.Text, "Native returned and stored the accepted mutation");
        Assert.AreEqual(0, published);
        first.Insert("b");
        Assert.AreEqual(2, published);
    }

    [TestMethod]
    public void AbandonedSubscribedDocumentViewAndOwnerAreCollectible()
    {
        var (owner, edit, view, exit) = AbandonSubscribedGraph();
        for (int i = 0; i < 5 && (owner.IsAlive || edit.IsAlive || view.IsAlive); i++) Compact();
        exit.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        Assert.IsFalse(owner.IsAlive);
        Assert.IsFalse(edit.IsAlive);
        Assert.IsFalse(view.IsAlive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference, WeakReference, WeakReference, Task) AbandonSubscribedGraph()
    {
        ResourceContext owner = new();
        EditBuffer edit = new(owner);
        EditorView view = edit.CreateView(10, 3);
        edit.Changed += (_, _) => Assert.AreEqual(1u, view.CursorOffset);
        edit.Insert("a");
        return (new(owner), new(edit), new(view), owner.Native.State.ThreadExited);
    }

    internal static void Compact()
    {
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
    }

}
