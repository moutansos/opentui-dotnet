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

/// <summary>A Context-local style table shared by text and edit documents. Disposal detaches it from all borrowers.</summary>
public sealed unsafe class SyntaxStyle : NativeResource
{
    public SyntaxStyle(ResourceContext owner) : base(owner, Create(owner)) { }

    private static NativeRegistration Create(ResourceContext owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return owner.Native.CreateResource(NativeResourceKind.SyntaxStyle, Native.ot_syntax_style_create, static registration => registration);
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
        byte[] bytes = TextCoordinates.Utf8.GetBytes(name);
        return Use(NativeOperation.Mutation, (state, handle) =>
        {
            var options = TextAbi.Style(style.Foreground, style.Background, style.Attributes);
            uint id;
            fixed (byte* data = bytes)
                state.Check(Native.ot_syntax_style_register(state.Pointer, &handle, data, (uint)bytes.Length, &options, &id), "ot_syntax_style_register", handle);
            return new TextHighlightStyle(this, id);
        });
    }

    public TextHighlightStyle? Resolve(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        byte[] bytes = TextCoordinates.Utf8.GetBytes(name);
        return Use(NativeOperation.MeasurementRead, (state, handle) =>
        {
            uint id;
            fixed (byte* data = bytes)
                state.Check(Native.ot_syntax_style_resolve(state.Pointer, &handle, data, (uint)bytes.Length, &id), "ot_syntax_style_resolve", handle);
            return id == 0 ? null : new TextHighlightStyle(this, id);
        });
    }
}
