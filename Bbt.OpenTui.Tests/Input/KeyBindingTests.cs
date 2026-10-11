using Bbt.OpenTui.Input;

namespace Bbt.OpenTui.Tests.Input;

[TestClass]
public sealed class KeyBindingTests
{
    private enum Command { Up, Down, Submit, Cancel }

    private static readonly KeyBinding<Command>[] Defaults =
    [
        new("up", Command.Up),
        new("k", Command.Up),
        new("down", Command.Down),
        new("enter", Command.Submit),
    ];

    [TestMethod]
    public void OverridesReplaceOnlyTheCollidingDefaultChord()
    {
        KeyBindingMap<Command> map = new(Defaults, [new("k", Command.Down), new("x", Command.Cancel)]);

        Assert.IsTrue(map.TryGetAction("k", KeyModifiers.None, out Command k));
        Assert.AreEqual(Command.Down, k);
        Assert.IsTrue(map.TryGetAction("up", KeyModifiers.None, out Command up));
        Assert.AreEqual(Command.Up, up, "Defaults for the same action stay bound");
        Assert.IsTrue(map.TryGetAction("x", KeyModifiers.None, out Command x));
        Assert.AreEqual(Command.Cancel, x);
        // A replaced chord keeps its position; new chords append.
        CollectionAssert.AreEqual(new[] { "up:Up", "k:Down", "down:Down", "enter:Submit", "x:Cancel" },
            map.Bindings.Select(binding => $"{binding.Key}:{binding.Action}").ToArray());
    }

    [TestMethod]
    public void ModifiersMatchExactlyAndLocksAreIgnored()
    {
        KeyBindingMap<Command> map = new(Defaults, [new("down", KeyModifiers.Control, Command.Cancel)]);

        Assert.IsTrue(map.TryGetAction(new KeyEventArgs("down", KeyModifiers.Control), out Command control));
        Assert.AreEqual(Command.Cancel, control);
        Assert.IsTrue(map.TryGetAction(new KeyEventArgs("down", locks: KeyLocks.CapsLock | KeyLocks.NumLock), out Command locked));
        Assert.AreEqual(Command.Down, locked);
        Assert.IsFalse(map.TryGetAction(new KeyEventArgs("down", KeyModifiers.Shift), out _));
        Assert.IsFalse(map.TryGetAction(new KeyEventArgs("down", KeyModifiers.Control | KeyModifiers.Shift), out _));
        // Uppercase letters decode as the lower-case name plus Shift, so they do not match a plain binding.
        Assert.IsFalse(map.TryGetAction(new KeyEventArgs("k", KeyModifiers.Shift, "K"), out _));
        Assert.IsFalse(map.TryGetAction("K", KeyModifiers.None, out _), "Names are case-sensitive");
    }

    [TestMethod]
    public void AliasesCanonicalizeBothBindingsAndEvents()
    {
        // Upstream-style "return" binds Enter; keypad keys match main-keyboard bindings.
        KeyBindingMap<Command> map = new([new("return", Command.Submit), new("up", Command.Up), new("5", Command.Down)]);

        foreach (string key in new[] { "enter", "kpenter", "return" })
        {
            Assert.IsTrue(map.TryGetAction(key, KeyModifiers.None, out Command submit), key);
            Assert.AreEqual(Command.Submit, submit, key);
        }
        Assert.IsTrue(map.TryGetAction("kpup", KeyModifiers.None, out Command up));
        Assert.AreEqual(Command.Up, up);
        Assert.IsTrue(map.TryGetAction("kp5", KeyModifiers.None, out Command five));
        Assert.AreEqual(Command.Down, five);
        Assert.AreEqual("enter", map.Canonical("return"));
        Assert.AreEqual("escape", map.Canonical("esc"));
        Assert.AreEqual("j", map.Canonical("j"));
    }

    [TestMethod]
    public void CustomAliasesMergeOverDefaultsAndCanDisableThem()
    {
        KeyBindingMap<Command> map = new(Defaults, aliases: new Dictionary<string, string> { ["w"] = "up", ["kpenter"] = "kpenter" });

        Assert.IsTrue(map.TryGetAction("w", KeyModifiers.None, out Command up));
        Assert.AreEqual(Command.Up, up);
        Assert.IsFalse(map.TryGetAction("kpenter", KeyModifiers.None, out _), "An identity alias disables the default");
        Assert.IsTrue(map.TryGetAction("kpdown", KeyModifiers.None, out Command down), "Other default aliases remain");
        Assert.AreEqual(Command.Down, down);
        Assert.AreEqual("up", map.Aliases["w"]);
        Assert.AreEqual("enter", KeyAliases.Default["kpenter"]);
    }

    [TestMethod]
    public void OverridesCollideThroughAliases()
    {
        KeyBindingMap<Command> map = new(Defaults, [new("return", Command.Cancel)]);

        Assert.IsTrue(map.TryGetAction("enter", KeyModifiers.None, out Command action));
        Assert.AreEqual(Command.Cancel, action);
        Assert.AreEqual(4, map.Bindings.Count);
    }

    [TestMethod]
    public void InvalidBindingsAndAliasesThrow()
    {
        Assert.ThrowsExactly<ArgumentException>(() => new KeyBinding<Command>("", Command.Up));
        Assert.ThrowsExactly<ArgumentNullException>(() => new KeyBinding<Command>(null!, Command.Up));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new KeyBinding<Command>("a", (KeyModifiers)64, Command.Up));
        Assert.ThrowsExactly<ArgumentNullException>(() => new KeyBindingMap<Command>(null!));
        Assert.AreEqual("defaults", Assert.ThrowsExactly<ArgumentException>(() => new KeyBindingMap<Command>([null!], [])).ParamName);
        Assert.AreEqual("overrides", Assert.ThrowsExactly<ArgumentException>(() => new KeyBindingMap<Command>(Defaults, [null!])).ParamName);
        Assert.ThrowsExactly<ArgumentException>(() => new KeyBindingMap<Command>(Defaults, aliases: new Dictionary<string, string> { ["x"] = "" }));
        Assert.AreEqual(new KeyBinding<Command>("a", KeyModifiers.Alt, Command.Up), new KeyBinding<Command>("a", KeyModifiers.Alt, Command.Up));
    }
}
