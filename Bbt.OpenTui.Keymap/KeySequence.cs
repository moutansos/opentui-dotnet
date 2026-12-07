using System.Collections;
using System.Text;

namespace Bbt.OpenTui.Keymap;

[Flags]
public enum KeymapModifiers { None = 0, Shift = 1, Alt = 2, Control = 4, Super = 8, Hyper = 16, Meta = 32 }

/// <summary>A canonical, case-sensitive key name and its exact modifiers. Hosts normalize their own input.</summary>
public readonly record struct KeyStroke
{
    public KeyStroke(string name, KeymapModifiers modifiers = KeymapModifiers.None)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        const KeymapModifiers all = KeymapModifiers.Shift | KeymapModifiers.Alt | KeymapModifiers.Control |
            KeymapModifiers.Super | KeymapModifiers.Hyper | KeymapModifiers.Meta;
        if ((modifiers & ~all) != 0) throw new ArgumentOutOfRangeException(nameof(modifiers));
        Name = name;
        Modifiers = modifiers;
    }

    public string Name { get; }
    public KeymapModifiers Modifiers { get; }

    public override string ToString() => string.Concat(
        Modifiers.HasFlag(KeymapModifiers.Control) ? "ctrl+" : "",
        Modifiers.HasFlag(KeymapModifiers.Shift) ? "shift+" : "",
        Modifiers.HasFlag(KeymapModifiers.Alt) ? "alt+" : "",
        Modifiers.HasFlag(KeymapModifiers.Meta) ? "meta+" : "",
        Modifiers.HasFlag(KeymapModifiers.Super) ? "super+" : "",
        Modifiers.HasFlag(KeymapModifiers.Hyper) ? "hyper+" : "", Name);
}

/// <summary>An immutable, non-empty sequence of canonical strokes.</summary>
public sealed class KeySequence : IReadOnlyList<KeyStroke>
{
    private readonly KeyStroke[] strokes;

    public KeySequence(params KeyStroke[] strokes)
    {
        ArgumentNullException.ThrowIfNull(strokes);
        if (strokes.Length == 0 || strokes.Any(stroke => string.IsNullOrEmpty(stroke.Name)))
            throw new ArgumentException("A sequence requires at least one valid stroke.", nameof(strokes));
        this.strokes = (KeyStroke[])strokes.Clone();
    }

    /// <summary>Creates one unmodified stroke per Unicode scalar. Use explicit strokes for modifiers and named keys.</summary>
    public static KeySequence Literal(string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        List<KeyStroke> keys = [];
        foreach (Rune scalar in text.EnumerateRunes()) keys.Add(new(scalar.ToString()));
        return new([.. keys]);
    }

    public int Count => strokes.Length;
    public KeyStroke this[int index] => strokes[index];
    public IEnumerator<KeyStroke> GetEnumerator() => ((IEnumerable<KeyStroke>)strokes).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    public override string ToString() => string.Join(' ', strokes.Select(stroke => stroke.ToString()));
}
