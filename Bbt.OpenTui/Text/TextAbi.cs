using System.Text;
using Bbt.OpenTui.Interop;
using Bbt.OpenTui.Rendering;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Text;

internal static unsafe class TextAbi
{
    internal delegate int CopyBytes(byte* bytes, uint capacity, uint* count);
    internal delegate int CopyHighlights(ot_context* context, ot_handle* document, uint line, ot_edit_highlight* values, uint capacity, uint* count);
    internal delegate int CopyLines(ot_scene_text_line* lines, uint capacity, ot_editor_measure* info);
    internal delegate int CopyLineWindow(uint first, ot_scene_text_line* lines, uint capacity, uint* total);

    internal static string ReadUtf8(NativeOwnerState state, string operation, ot_handle? handle, CopyBytes copy)
    {
        uint count = 0;
        state.Check(copy(null, 0, &count), operation, handle);
        if (count == 0) return string.Empty;
        byte[] bytes = new byte[checked((int)count)];
        fixed (byte* data = bytes) state.Check(copy(data, count, &count), operation, handle);
        return Encoding.UTF8.GetString(bytes, 0, checked((int)count));
    }

    internal static IReadOnlyList<TextHighlight> ReadHighlights(NativeOwnerState state, ot_handle handle, uint line, string operation, CopyHighlights copy)
    {
        uint count = 0;
        state.Check(copy(state.Pointer, &handle, line, null, 0, &count), operation, handle);
        if (count == 0) return Array.Empty<TextHighlight>();
        ot_edit_highlight[] raw = new ot_edit_highlight[checked((int)count)];
        fixed (ot_edit_highlight* data = raw) state.Check(copy(state.Pointer, &handle, line, data, count, &count), operation, handle);
        return Array.AsReadOnly(Array.ConvertAll(raw, static h => new TextHighlight(h.start, h.end, h.style_id, (byte)h.priority, (ushort)h.@ref)));
    }

    internal static IReadOnlyList<TextLineInfo> ReadLines(NativeOwnerState state, ot_handle handle, string operation, CopyLines copy)
    {
        var info = ot_editor_measure.Init();
        state.Check(copy(null, 0, &info), operation, handle);
        if (info.line_count == 0) return Array.Empty<TextLineInfo>();
        ot_scene_text_line[] raw = new ot_scene_text_line[checked((int)info.line_count)];
        fixed (ot_scene_text_line* data = raw) state.Check(copy(data, info.line_count, &info), operation, handle);
        return Array.AsReadOnly(Array.ConvertAll(raw, static line => new TextLineInfo(line.start_cols, line.width_cols, line.source_line, line.wrap_index)));
    }

    internal static IReadOnlyList<TextLineInfo> ReadLines(NativeOwnerState state, ot_handle handle, string operation,
        int start, int count, CopyLineWindow copy)
    {
        if (count == 0) return Array.Empty<TextLineInfo>();
        uint total;
        state.Check(copy((uint)start, null, 0, &total), operation, handle);
        if (total <= (uint)start) return Array.Empty<TextLineInfo>();
        ot_scene_text_line[] raw = new ot_scene_text_line[Math.Min((uint)count, total - (uint)start)];
        fixed (ot_scene_text_line* data = raw)
            state.Check(copy((uint)start, data, (uint)raw.Length, &total), operation, handle);
        return Array.AsReadOnly(Array.ConvertAll(raw, static line => new TextLineInfo(line.start_cols, line.width_cols, line.source_line, line.wrap_index)));
    }

    internal static ot_edit_buffer_options DocumentOptions(WidthMethod widthMethod)
    {
        if (!Enum.IsDefined(widthMethod)) throw new ArgumentOutOfRangeException(nameof(widthMethod));
        var result = ot_edit_buffer_options.Init(); result.width_method = (uint)widthMethod;
        return result;
    }

    internal static ot_editor_style Style(Color? foreground, Color? background, TextAttributes? attributes)
    {
        var result = ot_editor_style.Init();
        if (foreground is { } fg) { result.flags |= OT_EDITOR_STYLE_FOREGROUND; OptimizedBuffer.Pack(result.foreground, fg); }
        if (background is { } bg) { result.flags |= OT_EDITOR_STYLE_BACKGROUND; OptimizedBuffer.Pack(result.background, bg); }
        if (attributes is { } attr) { result.flags |= OT_EDITOR_STYLE_ATTRIBUTES; result.attributes = (uint)attr; }
        return result;
    }

    internal static ot_editor_viewport Viewport(int x, int y, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(x); ArgumentOutOfRangeException.ThrowIfNegative(y);
        ArgumentOutOfRangeException.ThrowIfNegative(width); ArgumentOutOfRangeException.ThrowIfNegative(height);
        var result = ot_editor_viewport.Init();
        result.x = (uint)x; result.y = (uint)y; result.width = (uint)width; result.height = (uint)height;
        return result;
    }

    internal static ot_editor_selection Selection(uint operation, Color? background = null, Color? foreground = null)
    {
        var result = ot_editor_selection.Init(); result.operation = operation;
        if (background is { } bg) { result.flags |= OT_SCENE_TEXT_BACKGROUND; OptimizedBuffer.Pack(result.background, bg); }
        if (foreground is { } fg) { result.flags |= OT_SCENE_TEXT_FOREGROUND; OptimizedBuffer.Pack(result.foreground, fg); }
        return result;
    }

    internal static ot_editor_selection LocalSelection(bool update, int anchorX, int anchorY, int focusX, int focusY,
        Color? background, Color? foreground, SelectionBehavior behavior)
    {
        var result = Selection(update ? OT_SELECT_VIEWPORT_UPDATE : OT_SELECT_VIEWPORT_SET, background, foreground);
        result.anchor_x = anchorX; result.anchor_y = anchorY; result.focus_x = focusX; result.focus_y = focusY;
        result.behavior = (uint)behavior;
        return result;
    }

    internal static (uint Start, uint End)? SelectionRange(ot_editor_view_info info) =>
        info.selection_present == 0 ? null : (info.selection_start, info.selection_end);

    internal static void BindEditorView(ResourceContext owner, Func<NativeOwnerState, ot_handle> nodeHandle, EditorView? view)
    {
        if (view is not null && !ReferenceEquals(owner, view.ResourceContext))
            throw owner.Native.State.Error(OT_WRONG_CONTEXT, "managed view binding Context check", query: false);
        owner.Native.Invoke(NativeOperation.Mutation, state =>
        {
            ot_handle node = nodeHandle(state);
            void SetView(ot_handle* id)
            {
                ot_handle sceneNode = node;
                state.Check(Native.ot_scene_set_editor_view(state.Pointer, &sceneNode, id), "ot_scene_set_editor_view", sceneNode);
            }
            if (view is null) SetView(null);
            else view.Use(NativeOperation.Mutation, (_, id) => { SetView(&id); return 0; });
            return 0;
        });
    }

    internal static (byte[] Bytes, ot_styled_text_chunk[] Chunks, byte[] Urls) EncodeStyled(StyledText value, bool allowLinks)
    {
        ArgumentNullException.ThrowIfNull(value);
        return EncodeStyled(value.Chunks, allowLinks);
    }

    internal static (byte[] Bytes, ot_styled_text_chunk[] Chunks, byte[] Urls) EncodeStyled(IReadOnlyList<StyledChunk> chunks, bool allowLinks)
    {
        using MemoryStream bytes = new(), urls = new();
        List<ot_styled_text_chunk> records = new(chunks.Count);
        foreach (StyledChunk chunk in chunks)
        {
            if (chunk.Text.Length == 0) continue;
            byte[] part = TextCoordinates.Utf8.GetBytes(chunk.Text);
            bytes.Write(part);
            var record = ot_styled_text_chunk.Init();
            record.byte_count = (uint)part.Length;
            record.attributes = (uint)chunk.Style.Attributes;
            if (chunk.Style.Foreground is { } fg) { record.flags |= OT_SCENE_TEXT_FOREGROUND; OptimizedBuffer.Pack(record.foreground, fg); }
            if (chunk.Style.Background is { } bg) { record.flags |= OT_SCENE_TEXT_BACKGROUND; OptimizedBuffer.Pack(record.background, bg); }
            if (chunk.Style.Link is { Length: > 0 } link)
            {
                if (!allowLinks) throw new ArgumentException("The native editor placeholder does not support hyperlinks.", nameof(chunks));
                link = EscapeLinkControls(link);
                if (TextCoordinates.Utf8.GetByteCount(link) <= 512)
                {
                    byte[] url = TextCoordinates.Utf8.GetBytes(link);
                    record.flags |= OT_SCENE_TEXT_LINK;
                    record.link_offset = checked((uint)urls.Length);
                    record.link_byte_count = (uint)url.Length;
                    urls.Write(url);
                }
            }
            records.Add(record);
        }
        return (bytes.ToArray(), records.ToArray(), urls.ToArray());
    }

    // The pinned renderer writes the URL verbatim in OSC 8. Control characters must
    // be escaped before handing it to native, without changing existing URL escapes.
    private static string EscapeLinkControls(string link)
    {
        int first = 0;
        while (first < link.Length && !char.IsControl(link[first])) first++;
        if (first == link.Length) return link;

        var escaped = new StringBuilder(link.Length);
        escaped.Append(link.AsSpan(0, first));
        foreach (char character in link.AsSpan(first))
        {
            if (!char.IsControl(character)) { escaped.Append(character); continue; }
            if (character >= '\u0080') escaped.Append("%C2");
            escaped.Append('%').Append(((int)character).ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
        }
        return escaped.ToString();
    }
}
