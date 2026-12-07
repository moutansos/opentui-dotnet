using System.Text;
using Bbt.OpenTui.Input;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Renderables;

namespace Bbt.OpenTui.Rendering;

public sealed unsafe partial class NativeEmbeddedTerminal
{
    /// <summary>Encode a host key using the child terminal's current keyboard mode.</summary>
    public byte[] EncodeKey(KeyEventArgs key)
    {
        ArgumentNullException.ThrowIfNull(key);
        Rune? scalar = SingleRune(key.Key);
        string? text = key.Kind == KeyEventKind.Release ? null : key.Text;
        // An absent text field on an enhanced key or shortcut is intentional. Keep the
        // legacy convenience for a plain synthesized key, and let Ghostty encode shortcuts.
        if (text is null && key.Kind != KeyEventKind.Release && key.Protocol == InputProtocol.Legacy)
        {
            if ((key.Modifiers & ~KeyModifiers.Shift) == 0)
                text = key.Key == "space" ? " " : scalar is { } character && !Rune.IsControl(character) ? key.Key : null;
            else if (key.Modifiers == KeyModifiers.Control && key.Key is "^" or "_")
                text = key.Key; // Legacy Ctrl+^ and Ctrl+_ have no physical key in the host report.
        }
        string physical = PhysicalKey(key.Key, key.BaseLayoutCode ?? scalar?.Value ?? 0);
        // Kitty's base-layout alternative identifies the physical key, not the active layout's character.
        int unshifted = key.Key == "space" ? ' ' : scalar?.Value ?? 0;
        var modifiers = key.Modifiers;
        if (key.Key == "linefeed") modifiers |= KeyModifiers.Control;
        return EncodeKey(physical, text, key.Kind, modifiers, key.Locks,
            unshiftedCodepoint: key.Key == "linefeed" ? 'j' : unshifted);
    }

    /// <summary>Encode a W3C physical key code (such as KeyA or ArrowUp) and optional UTF-8 text.</summary>
    public byte[] EncodeKey(string physicalKey, string? text = null, KeyEventKind action = KeyEventKind.Press,
        KeyModifiers modifiers = KeyModifiers.None, KeyLocks locks = KeyLocks.None, bool composing = false,
        KeyModifiers consumedModifiers = KeyModifiers.None, int unshiftedCodepoint = 0)
    {
        byte[] name = EncodeInput(physicalKey), utf8 = EncodeInput(text ?? "");
        var key = ot_embedded_terminal_key.Init();
        key.action = action switch
        {
            KeyEventKind.Release => 0u, KeyEventKind.Press => 1u, KeyEventKind.Repeat => 2u,
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        key.composing = composing ? 1u : 0u;
        key.mods = Modifiers(modifiers, locks);
        key.consumed_mods = Modifiers(consumedModifiers);
        key.unshifted_codepoint = (uint)unshiftedCodepoint;
        return ReadBytes("ot_embedded_terminal_encode_key", (owner, handle, output, capacity, count) =>
        {
            var options = key;
            fixed (byte* keyBytes = name, textBytes = utf8)
                return Native.ot_embedded_terminal_encode_key(owner, handle, &options, keyBytes, (uint)name.Length,
                    textBytes, (uint)utf8.Length, output, capacity, count);
        });
    }

    /// <summary>Encode a mouse report using terminal-local cell coordinates. An empty result means no report.</summary>
    public byte[] EncodeMouse(MouseEventKind kind, CellPoint position, MouseButton button = MouseButton.None,
        KeyModifiers modifiers = KeyModifiers.None, ScrollDirection scroll = ScrollDirection.None)
    {
        var mouse = ot_embedded_terminal_mouse.Init();
        mouse.action = kind switch
        {
            MouseEventKind.Down or MouseEventKind.Scroll => 0u, MouseEventKind.Up => 1u,
            MouseEventKind.Move or MouseEventKind.Drag => 2u,
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        if ((kind == MouseEventKind.Scroll) != (scroll != ScrollDirection.None))
            throw new ArgumentException("Wheel reports require a scroll direction; other reports must not have one.", nameof(scroll));
        mouse.button = scroll switch
        {
            ScrollDirection.Up => 4, ScrollDirection.Down => 5, ScrollDirection.Left => 6, ScrollDirection.Right => 7,
            ScrollDirection.None => button switch
            {
                MouseButton.None => -1, MouseButton.Left => 1, MouseButton.Right => 2, MouseButton.Middle => 3,
                // The pin's encoder does not have numbered buttons above seven.
                MouseButton.Button8 or MouseButton.Button9 or MouseButton.Button10 or MouseButton.Button11 => 0,
                _ => throw new ArgumentOutOfRangeException(nameof(button))
            },
            _ => throw new ArgumentOutOfRangeException(nameof(scroll))
        };
        mouse.mods = Modifiers(modifiers);
        mouse.any_button_pressed = kind is MouseEventKind.Down or MouseEventKind.Drag ? 1u : 0u;
        mouse.x = position.X;
        mouse.y = position.Y;
        return ReadBytes("ot_embedded_terminal_encode_mouse", (owner, handle, output, capacity, count) =>
        {
            var options = mouse;
            return Native.ot_embedded_terminal_encode_mouse(owner, handle, &options, output, capacity, count);
        });
    }

    /// <summary>Encode at most 1 MiB of paste bytes with native filtering and bracketed-paste handling.</summary>
    public byte[] EncodePaste(ReadOnlySpan<byte> bytes) => EncodePasteOwned(CopyInput(bytes));

    internal byte[] EncodePasteOwned(byte[] input) =>
        ReadBytes("ot_embedded_terminal_encode_paste", (owner, handle, output, capacity, count) =>
        {
            fixed (byte* bytes = input)
                return Native.ot_embedded_terminal_encode_paste(owner, handle, bytes, (uint)input.Length, output, capacity, count);
        });

    /// <summary>Encode focus gain or loss if the child enabled focus reports.</summary>
    public byte[] EncodeFocus(bool focused) => ReadBytes("ot_embedded_terminal_encode_focus",
        (owner, handle, output, capacity, count) => Native.ot_embedded_terminal_encode_focus(owner, handle, focused ? 1u : 0u,
            output, capacity, count));

    private static uint Modifiers(KeyModifiers modifiers, KeyLocks locks = KeyLocks.None)
    {
        uint result = 0;
        if ((modifiers & KeyModifiers.Shift) != 0) result |= 1;
        if ((modifiers & KeyModifiers.Control) != 0) result |= 2;
        if ((modifiers & (KeyModifiers.Alt | KeyModifiers.Meta)) != 0) result |= 4;
        if ((modifiers & KeyModifiers.Super) != 0) result |= 8;
        if ((locks & KeyLocks.CapsLock) != 0) result |= 16;
        if ((locks & KeyLocks.NumLock) != 0) result |= 32;
        return result;
    }

    private static Rune? SingleRune(string text) => Rune.TryGetRuneAt(text, 0, out Rune rune) &&
        rune.Utf16SequenceLength == text.Length ? rune : null;

    private static string PhysicalKey(string name, int code)
    {
        if (code is >= 'a' and <= 'z' or >= 'A' and <= 'Z') return $"Key{char.ToUpperInvariant((char)code)}";
        if (code is >= '0' and <= '9') return $"Digit{(char)code}";
        if (name.Length is 2 or 3 && name[0] == 'f' && int.TryParse(name.AsSpan(1), out int function) && function is >= 1 and <= 25)
            return $"F{function}";
        if (name is ['k', 'p', >= '0' and <= '9']) return $"Numpad{name[2]}";
        return name switch
        {
            "backspace" => "Backspace", "tab" => "Tab", "space" => "Space", "enter" or "return" => "Enter",
            "linefeed" => "KeyJ", "escape" => "Escape", "insert" => "Insert", "delete" => "Delete",
            "end" => "End", "home" => "Home", "pagedown" => "PageDown", "pageup" => "PageUp",
            "left" => "ArrowLeft", "right" => "ArrowRight", "up" => "ArrowUp", "down" => "ArrowDown",
            "clear" => "NumpadBegin", "kpdecimal" => "NumpadDecimal", "kpdivide" => "NumpadDivide",
            "kpmultiply" => "NumpadMultiply", "kpminus" => "NumpadSubtract", "kpplus" => "NumpadAdd",
            "kpenter" => "NumpadEnter", "kpequal" => "NumpadEqual", "kpseparator" => "NumpadSeparator",
            "kpleft" => "NumpadLeft", "kpright" => "NumpadRight", "kpup" => "NumpadUp", "kpdown" => "NumpadDown",
            "kppageup" => "NumpadPageUp", "kppagedown" => "NumpadPageDown", "kphome" => "NumpadHome",
            "kpend" => "NumpadEnd", "kpinsert" => "NumpadInsert", "kpdelete" => "NumpadDelete",
            "capslock" => "CapsLock", "scrolllock" => "ScrollLock", "numlock" => "NumLock",
            "printscreen" => "PrintScreen", "pause" => "Pause", "leftshift" => "ShiftLeft", "rightshift" => "ShiftRight",
            "leftctrl" => "ControlLeft", "rightctrl" => "ControlRight", "leftalt" => "AltLeft", "rightalt" => "AltRight",
            "leftsuper" => "MetaLeft", "rightsuper" => "MetaRight",
            _ => code switch
            {
                '`' => "Backquote", '-' => "Minus", '=' => "Equal", '[' => "BracketLeft", ']' => "BracketRight",
                '\\' => "Backslash", ';' => "Semicolon", '\'' => "Quote", ',' => "Comma", '.' => "Period", '/' => "Slash",
                _ => ""
            }
        };
    }
}
