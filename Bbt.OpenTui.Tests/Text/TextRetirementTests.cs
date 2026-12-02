using System.Runtime.CompilerServices;
using System.Text;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Rendering;
using Bbt.OpenTui.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Tests.Text;

[TestClass]
public sealed unsafe class TextRetirementTests
{
    [TestMethod]
    public void RetainedWrappersDropSubscribersAfterIndividualAndDependentRetirement()
    {
        using ResourceContext owner = new();
        using EditBuffer edit = new(owner) { Text = "a" };
        using EditorView first = edit.CreateView(8, 1), dependent = edit.CreateView(8, 1);
        WeakReference editPayload = Subscribe(edit);
        WeakReference firstPayload = Subscribe(first);
        WeakReference dependentPayload = Subscribe(dependent);
        edit.Insert("b");
        first.Select(0, 1);
        dependent.Select(0, 1);
        EditEventTests.Compact();
        Assert.IsTrue(editPayload.IsAlive && firstPayload.IsAlive && dependentPayload.IsAlive);

        first.Dispose();
        EditEventTests.Compact();
        Assert.IsFalse(firstPayload.IsAlive, "Explicitly disposed view released its handler while wrapper remains retained");
        Assert.IsTrue(editPayload.IsAlive && dependentPayload.IsAlive, "Only the disposed view loses its subscription");
        Assert.ThrowsExactly<ObjectDisposedException>(() => first.SelectionChanged += NoSelection);
        first.SelectionChanged -= NoSelection;

        edit.Dispose();
        EditEventTests.Compact();
        Assert.IsFalse(editPayload.IsAlive, "Explicitly disposed edit released its handler while wrapper remains retained");
        Assert.IsFalse(dependentPayload.IsAlive, "Document retirement also clears the retained dependent's handler");
        Assert.ThrowsExactly<ObjectDisposedException>(() => edit.Changed += NoEdit);
        Assert.ThrowsExactly<ObjectDisposedException>(() => dependent.SelectionChanged += NoSelection);
        edit.Changed -= NoEdit;
        dependent.SelectionChanged -= NoSelection;
    }

    [TestMethod]
    public void SharedSyntaxTableStaysLiveUntilLastBorrowerRetiresEvenIfWrappersRemain()
    {
        using ResourceContext owner = new();
        using TextBuffer text = new(owner);
        using EditBuffer edit = new(owner);
        var (style, handle) = Attach(owner, text, edit);
        EditEventTests.Compact();
        Assert.IsTrue(style.IsAlive);

        edit.Dispose();
        EditEventTests.Compact();
        Assert.IsTrue(style.IsAlive, "The live plain document still borrows the shared table");
        Assert.AreEqual(OT_OK, StyleStatus(owner, handle));
        text.Dispose();
        EditEventTests.Compact();
        Assert.IsFalse(style.IsAlive, "Neither retired document may retain its old style table");
        Assert.IsTrue(SpinWait.SpinUntil(() => StyleStatus(owner, handle) == OT_STALE_HANDLE, TimeSpan.FromSeconds(5)),
            "The owner processed the actual syntax table finalizer release");
        GC.KeepAlive(text);
        GC.KeepAlive(edit);
    }

    [TestMethod]
    public void SyntaxDefinitionsAreReleasedWhenARetainedTableRetires()
    {
        using ResourceContext owner = new();
        using SyntaxStyle explicitTable = new(owner), contextTable = new(owner);
        WeakReference explicitName = RegisterScope(explicitTable), contextName = RegisterScope(contextTable);
        EditEventTests.Compact();
        Assert.IsTrue(explicitName.IsAlive && contextName.IsAlive);

        explicitTable.Dispose();
        EditEventTests.Compact();
        Assert.IsFalse(explicitName.IsAlive);
        Assert.IsTrue(contextName.IsAlive);

        owner.Dispose();
        EditEventTests.Compact();
        Assert.IsFalse(contextName.IsAlive);
        Assert.ThrowsExactly<ObjectDisposedException>(() => contextTable.MergeStyles());
        GC.KeepAlive(explicitTable);
    }

    [TestMethod]
    public void BusyCloseRetainsLiveStateButSuccessfulContextRetirementClearsIt()
    {
        using ResourceContext owner = new();
        using TextBuffer text = new(owner);
        using EditBuffer edit = new(owner);
        using EditorView view = edit.CreateView(8, 1);
        using OptimizedBuffer surface = new(owner, 8, 1);
        WeakReference editPayload = Subscribe(edit), viewPayload = Subscribe(view);
        var (style, _) = Attach(owner, text, edit);
        ot_handle lease = surface.Use(NativeOperation.Mutation, static (state, handle) =>
        {
            var snapshot = ot_buffer_lease_snapshot.Init();
            state.Check(Native.ot_buffer_acquire_lease(state.Pointer, &handle, &snapshot), "test buffer lease", handle);
            return snapshot.lease;
        });
        try
        {
            Assert.ThrowsExactly<NativeContextBusyException>(owner.Dispose);
            EditEventTests.Compact();
            Assert.IsTrue(editPayload.IsAlive && viewPayload.IsAlive && style.IsAlive,
                "A real BUSY Context destroy cannot retire these live resource records");
        }
        finally
        {
            owner.Native.Control(state =>
            {
                ot_handle handle = lease;
                state.Check(Native.ot_buffer_lease_release(state.Pointer, &handle), "test buffer lease release", handle);
                return 0;
            });
        }
        owner.Dispose();
        EditEventTests.Compact();
        Assert.IsFalse(editPayload.IsAlive || viewPayload.IsAlive || style.IsAlive,
            "Successful Context retirement clears the references even while wrappers are kept alive");
        Assert.ThrowsExactly<ObjectDisposedException>(() => edit.Changed += NoEdit);
        Assert.ThrowsExactly<ObjectDisposedException>(() => view.SelectionChanged += NoSelection);
        GC.KeepAlive(text);
        GC.KeepAlive(edit);
        GC.KeepAlive(view);
    }

    [TestMethod]
    public void ColorMethodsSupportOriginalMethodGroupsAndNullableReset()
    {
        using ResourceContext owner = new();
        using TextBuffer text = new(owner) { Text = "a\tb" };
        using TextBufferView view = text.CreateView();
        using EditBuffer edit = new(owner) { Text = "abc" };
        using EditorView editor = edit.CreateView(8, 1);
        using OptimizedBuffer surface = new(owner, 8, 1);
        Action<Color> tabColor = view.SetTabIndicatorColor;
        Action<uint, uint, Color, Color> selectText = view.Select, selectEdit = editor.Select;
        Color red = Color.Rgb(255, 0, 0);
        view.SetTabIndicator(new Rune('>'));
        tabColor(red);
        view.Draw(surface);
        Assert.AreEqual(red, surface.Capture()[1, 0].Foreground);
        view.SetTabIndicatorColor(null);
        surface.Clear(Color.Black);
        view.Draw(surface);
        Assert.AreNotEqual(red, surface.Capture()[1, 0].Foreground);
        selectText(0, 1, red, Color.White);
        selectEdit(0, 1, red, Color.White);
        Assert.AreEqual("a", view.GetSelectedText());
        Assert.AreEqual("a", editor.GetSelectedText());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Subscribe(EditBuffer edit)
    {
        object payload = new();
        edit.Changed += (_, _) => GC.KeepAlive(payload);
        return new(payload);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Subscribe(EditorView view)
    {
        object payload = new();
        view.SelectionChanged += () => GC.KeepAlive(payload);
        return new(payload);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference RegisterScope(SyntaxStyle style)
    {
        string name = new('s', 1000);
        style.Register(name, new(Color.White));
        return new(name);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference, ot_handle) Attach(ResourceContext owner, TextBuffer text, EditBuffer edit)
    {
        SyntaxStyle style = new(owner);
        text.SetSyntaxStyle(style);
        edit.SetSyntaxStyle(style);
        return (new(style), style.Use(NativeOperation.Read, static (_, handle) => handle));
    }

    private static int StyleStatus(ResourceContext owner, ot_handle handle) => owner.Native.Invoke(NativeOperation.Read, state =>
    {
        ot_handle value = handle;
        uint count;
        return Native.ot_syntax_style_get_count(state.Pointer, &value, &count);
    });

    private static void NoEdit(object? sender, EditChangeKind kind) { }
    private static void NoSelection() { }
}
