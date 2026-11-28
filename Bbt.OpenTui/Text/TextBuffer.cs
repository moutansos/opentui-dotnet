using System.Globalization;
using System.Text;
using Bbt.OpenTui.Interop;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Text;

/// <summary>An owned document. Disposing it destroys all of its views, even when bound to a scene.</summary>
public sealed unsafe class TextBuffer : NativeResource
{
    private readonly WidthMethod widthMethod;
    private readonly TextResourceState<Action> lifetime;
    private uint[] chunkLengths = [];
    internal TextStyle AcceptedDefaults { get; private set; }

    public TextBuffer(ResourceContext owner, WidthMethod widthMethod = WidthMethod.Unicode)
        : this(owner, widthMethod, new()) { }

    private TextBuffer(ResourceContext owner, WidthMethod widthMethod, TextResourceState<Action> lifetime)
        : base(owner, Create(owner, widthMethod, lifetime))
    {
        this.widthMethod = widthMethod;
        this.lifetime = lifetime;
    }

    internal event Action? DocumentMappingChanged
    {
        add => lifetime.Add(this, value);
        remove => lifetime.Remove(value);
    }

    private static NativeRegistration Create(ResourceContext owner, WidthMethod method, TextResourceState lifetime)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return owner.Native.CreateResource(NativeResourceKind.TextBuffer, (ot_context* context, ot_handle* result) =>
        {
            var options = TextAbi.DocumentOptions(method);
            return Native.ot_text_buffer_create(context, &options, result);
        }, static registration => registration, retirement: lifetime);
    }

    private static ot_text_buffer_info Info(NativeOwnerState state, ot_handle handle)
    {
        var info = ot_text_buffer_info.Init();
        state.Check(Native.ot_text_buffer_get_info(state.Pointer, &handle, &info), "ot_text_buffer_get_info", handle);
        return info;
    }

    public int ByteSize => checked((int)Use(NativeOperation.MeasurementRead, static (state, handle) => Info(state, handle).byte_count));
    /// <summary>Total native display columns, excluding newlines. Not a string or grapheme count.</summary>
    public uint DisplayLength => Use(NativeOperation.MeasurementRead, static (state, handle) => Info(state, handle).text_length);
    public uint LineCount => Use(NativeOperation.MeasurementRead, static (state, handle) => Info(state, handle).line_count);
    public uint HighlightCount => Use(NativeOperation.MeasurementRead, static (state, handle) => Info(state, handle).highlight_count);

    /// <summary>Native tab width: clamped to [2, 254] and rounded up to an even value.</summary>
    public byte TabWidth
    {
        get => (byte)Use(NativeOperation.MeasurementRead, static (state, handle) => Info(state, handle).tab_width);
        set => Use(NativeOperation.Mutation, (state, handle) =>
        {
            var mapping = lifetime.Snapshot();
            byte previous = mapping is not null ? (byte)Info(state, handle).tab_width : (byte)0;
            state.Check(Native.ot_text_buffer_set_tab_width(state.Pointer, &handle, value), "ot_text_buffer_set_tab_width", handle);
            if (mapping is not null && previous != Info(state, handle).tab_width) mapping();
            return 0;
        });
    }

    /// <summary>Plain document text. Successful replacement clears all highlights but preserves views and the attached style table.</summary>
    public string Text
    {
        get => Use(NativeOperation.MeasurementRead, ReadText);
        set => ReplacePlain(TextCoordinates.Utf8.GetBytes(value));
    }

    /// <summary>Replaces the document with a UTF-8 file, using native newline normalization. Clears highlights on success.</summary>
    public void LoadFile(string path) => ReplacePlain(File.ReadAllBytes(path));

    public void Append(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        Use(NativeOperation.Mutation, (state, handle) =>
        {
            fixed (byte* data = bytes)
                state.Check(Native.ot_text_buffer_append(state.Pointer, &handle, data, (uint)bytes.Length), "ot_text_buffer_append", handle);
            if (bytes.Length != 0)
            {
                chunkLengths = [0]; // Append may add a document segment; do not assume atomic plain upload shape.
                lifetime.Snapshot()?.Invoke();
            }
            return 0;
        });
    }

    /// <summary>Equivalent to assigning an empty <see cref="Text"/>: clears text and highlights and reclaims append storage.</summary>
    public void Clear() => ReplacePlain([]);

    private void ReplacePlain(byte[] bytes) => Use(NativeOperation.Mutation, (state, handle) =>
    {
        Action? mapping = ChangedMapping(state, handle, bytes, []);
        fixed (byte* data = bytes)
            state.Check(Native.ot_text_buffer_set_text(state.Pointer, &handle, data, (uint)bytes.Length), "ot_text_buffer_set_text", handle);
        chunkLengths = [];
        // 0.8.4 retains user highlights on surviving rows in set_text. Preserve the C#
        // replacement contract with the non-allocating clear, only after native accepts
        // the bytes. Both calls share one owner turn, with no application callback between them.
        ApplyHighlight(state, handle, OT_EDIT_HIGHLIGHT_CLEAR_ALL, 0, null);
        mapping?.Invoke();
        return 0;
    });

    /// <summary>Copies text, colors and links. Replaces text and highlights without replacing the views.</summary>
    public void SetStyledText(StyledText value)
    {
        var (bytes, chunks, urls) = TextAbi.EncodeStyled(value, allowLinks: true);
        uint[] lengths = chunks.Length > 1 ? chunks.Select(chunk => chunk.byte_count).ToArray() : [];
        Use(NativeOperation.Mutation, (state, handle) =>
        {
            Action? mapping = ChangedMapping(state, handle, bytes, lengths);
            fixed (byte* text = bytes, link = urls)
            fixed (ot_styled_text_chunk* records = chunks)
                state.Check(Native.ot_text_buffer_set_styled_text(state.Pointer, &handle, text, (uint)bytes.Length,
                    records, (uint)chunks.Length, link, (uint)urls.Length), "ot_text_buffer_set_styled_text", handle);
            chunkLengths = lengths;
            mapping?.Invoke();
            return 0;
        });
    }

    // Read the document only at accepted upload boundaries when a scene borrows it. This
    // distinguishes recoloring from text or segment changes without a per-frame scan.
    private Action? ChangedMapping(NativeOwnerState state, ot_handle handle, byte[] bytes, ReadOnlySpan<uint> lengths)
    {
        var mapping = lifetime.Snapshot();
        return mapping is not null && (!lengths.SequenceEqual(chunkLengths) || !SameDocumentBytes(bytes, TextCoordinates.Utf8.GetBytes(ReadText(state, handle))))
            ? mapping : null;
    }

    private static bool SameDocumentBytes(ReadOnlySpan<byte> upload, ReadOnlySpan<byte> native)
    {
        if (upload.SequenceEqual(native)) return true;
        // The checked document stores logical line breaks as LF. Compare raw bytes so
        // invalid file input still reaches the native validation and rejection path.
        int at = 0;
        for (int i = 0; i < upload.Length; i++)
        {
            byte next = upload[i];
            if (next == '\r')
            {
                if (i + 1 < upload.Length && upload[i + 1] == '\n') i++;
                next = (byte)'\n';
            }
            if (at == native.Length || next != native[at++]) return false;
        }
        return at == native.Length;
    }

    /// <summary>Attach a shared table, or detach with null. Existing highlight IDs are not rewritten.</summary>
    public void SetSyntaxStyle(SyntaxStyle? style)
    {
        if (style is not null) RequireSameContext(style);
        Use(NativeOperation.Mutation, (state, document) =>
        {
            void Attach(ot_handle* table)
            {
                ot_handle handle = document;
                state.Check(Native.ot_text_buffer_set_syntax_style(state.Pointer, &handle, table), "ot_text_buffer_set_syntax_style", handle);
            }
            if (style is null) Attach(null);
            else style.Use(NativeOperation.Mutation, (_, handle) => { Attach(&handle); return 0; });
            lifetime.SyntaxStyle = style;
            return 0;
        });
    }

    /// <summary>Half-open global display-column range excluding line breaks. The token must name the attached table.</summary>
    public void AddHighlight(uint start, uint end, TextHighlightStyle style, byte priority = 2, ushort reference = 0) =>
        Add(OT_EDIT_HIGHLIGHT_ADD_RANGE, 0, start, end, style, priority, reference);

    /// <summary>Half-open display columns in one logical line.</summary>
    public void AddLineHighlight(uint line, uint start, uint end, TextHighlightStyle style, byte priority = 2, ushort reference = 0) =>
        Add(OT_EDIT_HIGHLIGHT_ADD_LINE, line, start, end, style, priority, reference);

    private void Add(uint operation, uint argument, uint start, uint end, TextHighlightStyle style, byte priority, ushort reference)
    {
        ArgumentNullException.ThrowIfNull(style);
        if (end < start) throw new ArgumentOutOfRangeException(nameof(end));
        Highlight(operation, argument, style, start, end, priority, reference);
    }

    public void RemoveHighlights(ushort reference) => Highlight(OT_EDIT_HIGHLIGHT_REMOVE_REF, reference);
    public void ClearLineHighlights(uint line) => Highlight(OT_EDIT_HIGHLIGHT_CLEAR_LINE, line);
    public void ClearHighlights() => Highlight(OT_EDIT_HIGHLIGHT_CLEAR_ALL, 0);

    private void Highlight(uint operation, uint argument, TextHighlightStyle? style = null, uint start = 0,
        uint end = 0, byte priority = 0, ushort reference = 0) => Use(NativeOperation.Mutation, (state, handle) =>
    {
        ot_edit_highlight record = new() { start = start, end = end, style_id = style?.RequireBound(lifetime.SyntaxStyle) ?? 0, priority = priority, @ref = reference };
        ApplyHighlight(state, handle, operation, argument, style is null ? null : &record);
        return 0;
    });

    private static void ApplyHighlight(NativeOwnerState state, ot_handle handle, uint operation, uint argument, ot_edit_highlight* record) =>
        state.Check(Native.ot_text_buffer_highlight(state.Pointer, &handle, operation, argument, record), "ot_text_buffer_highlight", handle);

    public IReadOnlyList<TextHighlight> GetLineHighlights(uint line) => Use(NativeOperation.MeasurementRead, (state, handle) =>
        TextAbi.ReadHighlights(state, handle, line, "ot_text_buffer_get_highlights", Native.ot_text_buffer_get_highlights));

    /// <summary>Half-open display-column range, counting newlines as one. Includes intersected whole graphemes.</summary>
    public string GetTextRange(uint start, uint end)
    {
        if (end < start) throw new ArgumentOutOfRangeException(nameof(end));
        return Use(NativeOperation.MeasurementRead, (state, handle) => TextAbi.ReadUtf8(state, "ot_text_buffer_get_range", handle,
            (bytes, capacity, count) => { ot_handle id = handle; return Native.ot_text_buffer_get_range(state.Pointer, &id, start, end, bytes, capacity, count); }));
    }

    private static string ReadText(NativeOwnerState state, ot_handle handle) => TextAbi.ReadUtf8(state, "ot_text_buffer_get_text", handle,
        (bytes, capacity, count) => { ot_handle id = handle; return Native.ot_text_buffer_get_text(state.Pointer, &id, bytes, capacity, count); });

    /// <summary>Maps a native range offset to a UTF-16 index at a .NET text-element boundary.
    /// Rounds forward through wide graphemes/tabs and all zero-width text at the resulting position.</summary>
    public int DisplayOffsetToUtf16(uint offset) => Use(NativeOperation.Mutation, (state, handle) =>
    {
        var info = Info(state, handle);
        uint total = checked(info.text_length + info.line_count - 1);
        if (offset > total) throw new ArgumentOutOfRangeException(nameof(offset));
        string value = ReadText(state, handle);
        if (offset == total) return value.Length;
        int[] starts = [.. StringInfo.ParseCombiningCharacters(value), value.Length];
        // Edit measurement includes control notation while TextBuffer does not. Use a
        // same-Context text document, not the superficially similar edit-width ABI.
        using TextBuffer prefix = new(ResourceContext, widthMethod) { TabWidth = (byte)info.tab_width };
        uint At(int boundary) => MeasurePrefix(prefix, value, starts[boundary], total);
        int low = 0, high = starts.Length - 1;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (At(middle) < offset) low = middle + 1; else high = middle;
        }
        uint snapped = At(low);
        high = starts.Length - 1;
        while (low < high)
        {
            int middle = low + (high - low + 1) / 2;
            if (At(middle) <= snapped) low = middle; else high = middle - 1;
        }
        return starts[low];
    });

    /// <summary>Maps a .NET text-element boundary in normalized Text to a native range offset.</summary>
    public uint Utf16ToDisplayOffset(int index) => Use(NativeOperation.Mutation, (state, handle) =>
    {
        string value = ReadText(state, handle);
        _ = TextCoordinates.Utf16ToGrapheme(value, index);
        var info = Info(state, handle);
        uint total = checked(info.text_length + info.line_count - 1);
        if (index == 0 || index == value.Length) return index == 0 ? 0 : total;
        using TextBuffer prefix = new(ResourceContext, widthMethod) { TabWidth = (byte)info.tab_width };
        return MeasurePrefix(prefix, value, index, total);
    });

    private static uint MeasurePrefix(TextBuffer prefix, string value, int index, uint total)
    {
        if (index == 0) return 0;
        if (index == value.Length) return total;
        prefix.Text = value[..index];
        return checked(prefix.DisplayLength + prefix.LineCount - 1);
    }

    public void SetStyle(Color foreground, Color background, TextAttributes attributes = TextAttributes.None) =>
        SetDefaults(foreground, background, attributes);

    public void SetDefaults(Color? foreground, Color? background, TextAttributes? attributes) => SetDefaults(7, foreground, background, attributes);

    internal void SetDefaults(uint mask, Color? foreground, Color? background, TextAttributes? attributes) =>
        Use(NativeOperation.Mutation, (state, handle) =>
        {
            var style = TextAbi.Style(foreground, background, attributes);
            state.Check(Native.ot_text_buffer_set_defaults(state.Pointer, &handle, mask, &style), "ot_text_buffer_set_defaults", handle);
            AcceptedDefaults = new((mask & OT_EDITOR_STYLE_FOREGROUND) != 0 ? foreground : AcceptedDefaults.Foreground,
                (mask & OT_EDITOR_STYLE_BACKGROUND) != 0 ? background : AcceptedDefaults.Background,
                (mask & OT_EDITOR_STYLE_ATTRIBUTES) != 0 ? attributes.GetValueOrDefault() : AcceptedDefaults.Attributes);
            return 0;
        });

    public TextBufferView CreateView() => Use(NativeOperation.Mutation, (_, document) => TextBufferView.Create(this, document));
}
