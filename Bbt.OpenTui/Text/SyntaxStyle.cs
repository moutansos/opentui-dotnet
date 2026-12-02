using Bbt.OpenTui.Interop;

namespace Bbt.OpenTui.Text;

/// <summary>A named style token belonging to a particular <see cref="SyntaxStyle"/> table.</summary>
public sealed class TextHighlightStyle
{
    internal TextHighlightStyle(SyntaxStyle owner, uint id) { Owner = owner; Id = id; }
    internal SyntaxStyle Owner { get; }
    public uint Id { get; }

    internal uint RequireBound(SyntaxStyle? attached)
    {
        if (!ReferenceEquals(Owner, attached)) throw new ArgumentException("Attach the token's SyntaxStyle to this document first.");
        ObjectDisposedException.ThrowIf(!Owner.IsLive, Owner);
        return Id;
    }
}

/// <summary>A copied line highlight. Large style IDs may name native styled runs rather than a syntax table entry.</summary>
public readonly record struct TextHighlight(uint Start, uint End, uint StyleId, byte Priority, ushort Reference);

/// <summary>Colors override earlier styles when present. Attribute flags can be set or explicitly cleared.</summary>
public readonly record struct SyntaxStyleDefinition(Color? Foreground = null, Color? Background = null,
    TextAttributes Attributes = TextAttributes.None, TextAttributes ClearAttributes = TextAttributes.None)
{
    internal TextStyle ApplyTo(TextStyle previous) => new(Foreground ?? previous.Foreground, Background ?? previous.Background,
        (previous.Attributes | Attributes) & ~ClearAttributes);
}

/// <summary>Applies one style definition to each named scope.</summary>
public sealed record SyntaxThemeToken(IReadOnlyList<string> Scopes, SyntaxStyleDefinition Style);

/// <summary>A Context-local style table shared by text and edit documents. Disposal detaches it from all borrowers.</summary>
public sealed unsafe class SyntaxStyle : NativeResource
{
    private sealed class StyleLifetime : NativeRetirementState
    {
        internal Dictionary<string, SyntaxStyleDefinition>? Definitions { get; private set; } = new(StringComparer.Ordinal);
        internal override void Retire() => Definitions = null;
    }

    private readonly StyleLifetime lifetime;
    // Used only inside Use, after the registration's liveness check on the owner.
    private Dictionary<string, SyntaxStyleDefinition> Definitions => lifetime.Definitions!;

    public SyntaxStyle(ResourceContext owner) : this(owner, new()) { }

    private SyntaxStyle(ResourceContext owner, StyleLifetime lifetime) : base(owner, Create(owner, lifetime)) => this.lifetime = lifetime;

    public static SyntaxStyle FromStyles(IEnumerable<KeyValuePair<string, SyntaxStyleDefinition>> styles, ResourceContext owner)
    {
        ArgumentNullException.ThrowIfNull(styles);
        SyntaxStyle table = new(owner);
        try
        {
            foreach (var (name, style) in styles) table.RegisterDefinition(name, style);
            return table;
        }
        catch
        {
            table.Dispose();
            throw;
        }
    }

    /// <summary>Flattens a theme; the last definition for a repeated scope replaces its previous definition.</summary>
    public static SyntaxStyle FromTheme(IEnumerable<SyntaxThemeToken> theme, ResourceContext owner)
    {
        ArgumentNullException.ThrowIfNull(theme);
        Dictionary<string, SyntaxStyleDefinition> styles = new(StringComparer.Ordinal);
        foreach (SyntaxThemeToken token in theme)
        {
            ArgumentNullException.ThrowIfNull(token);
            ArgumentNullException.ThrowIfNull(token.Scopes);
            foreach (string scope in token.Scopes) styles[scope] = token.Style;
        }
        return FromStyles(styles, owner);
    }

    private static NativeRegistration Create(ResourceContext owner, StyleLifetime lifetime)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return owner.Native.CreateResource(NativeResourceKind.SyntaxStyle, Native.ot_syntax_style_create, static registration => registration,
            retirement: lifetime);
    }

    public uint Count => Use(NativeOperation.MeasurementRead, static (state, handle) =>
    {
        uint count;
        state.Check(Native.ot_syntax_style_get_count(state.Pointer, &handle, &count), "ot_syntax_style_get_count", handle);
        return count;
    });

    /// <summary>Registers or updates a named style. Links belong in styled chunks, not named styles.</summary>
    public TextHighlightStyle Register(string name, TextStyle style)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (style.Link is not null) throw new ArgumentException("Use styled chunks for hyperlinks.", nameof(style));
        return RegisterDefinition(name, new(style.Foreground, style.Background, style.Attributes));
    }

    private TextHighlightStyle RegisterDefinition(string name, SyntaxStyleDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(name);
        if ((uint)definition.ClearAttributes > byte.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(definition), "Only base text attributes are supported.");
        byte[] bytes = TextCoordinates.Utf8.GetBytes(name);
        return Use(NativeOperation.Mutation, (state, handle) =>
        {
            var style = definition.ApplyTo(default);
            var options = TextAbi.Style(style.Foreground, style.Background, style.Attributes);
            uint id;
            fixed (byte* data = bytes)
                state.Check(Native.ot_syntax_style_register(state.Pointer, &handle, data, (uint)bytes.Length, &options, &id), "ot_syntax_style_register", handle);
            Definitions[name] = definition;
            return new TextHighlightStyle(this, id);
        });
    }

    /// <summary>Looks for the exact scope, then the root before the first dot (skipping intermediate scopes).</summary>
    public TextHighlightStyle? Resolve(string name) => Resolve(name, fallback: true);

    public TextHighlightStyle? ResolveExact(string name) => Resolve(name, fallback: false);

    private TextHighlightStyle? Resolve(string name, bool fallback)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Use(NativeOperation.MeasurementRead, (state, handle) =>
        {
            uint Find(string scope)
            {
                byte[] bytes = TextCoordinates.Utf8.GetBytes(scope);
                ot_handle table = handle;
                uint result;
                fixed (byte* data = bytes)
                    state.Check(Native.ot_syntax_style_resolve(state.Pointer, &table, data, (uint)bytes.Length, &result), "ot_syntax_style_resolve", table);
                return result;
            }

            uint id = Find(name);
            if (id == 0 && fallback && RootScope(name) is { } root) id = Find(root);
            return id == 0 ? null : new TextHighlightStyle(this, id);
        });
    }

    public SyntaxStyleDefinition? GetStyle(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Use(NativeOperation.MeasurementRead, (_, _) => FindDefinition(name));
    }

    /// <summary>Applies the resolved styles from left to right, ignoring unknown names.</summary>
    public TextStyle MergeStyles(params string[] names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return Use(NativeOperation.MeasurementRead, (_, _) =>
        {
            TextStyle merged = default;
            foreach (string name in names)
            {
                ArgumentNullException.ThrowIfNull(name);
                if (FindDefinition(name) is { } definition) merged = definition.ApplyTo(merged);
            }
            return merged;
        });
    }

    internal Dictionary<string, SyntaxStyleDefinition> CopyDefinitions() =>
        Use(NativeOperation.MeasurementRead, (_, _) => new Dictionary<string, SyntaxStyleDefinition>(Definitions, StringComparer.Ordinal));

    private SyntaxStyleDefinition? FindDefinition(string name) => FindDefinition(Definitions, name);

    internal static SyntaxStyleDefinition? FindDefinition(IReadOnlyDictionary<string, SyntaxStyleDefinition> definitions, string name) =>
        definitions.TryGetValue(name, out var definition) || (RootScope(name) is { } root && definitions.TryGetValue(root, out definition))
            ? definition : null;

    private static string? RootScope(string name)
    {
        int dot = name.IndexOf('.');
        return dot < 0 ? null : name[..dot];
    }
}
