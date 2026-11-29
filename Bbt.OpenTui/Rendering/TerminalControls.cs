using System.Runtime.InteropServices;
using System.Text;
using Bbt.OpenTui.Interop;
using static Bbt.OpenTui.Interop.NativeConstants;

namespace Bbt.OpenTui.Rendering;

public enum CursorShape { Block, Line, Underline, Default }

/// <summary>Cursor intent in one-based viewport cells. The checked getter exposes RGBA snapshots, without palette metadata.</summary>
public readonly record struct TerminalCursorState(uint X, uint Y, bool Visible, CursorShape Shape, bool Blinking, Color Color);

/// <summary>Shapes accepted by OSC 22. Support for individual shapes varies by terminal.</summary>
public enum MousePointerShape
{
    Auto = (int)OT_MOUSE_POINTER_AUTO, Default = (int)OT_MOUSE_POINTER_DEFAULT, None = (int)OT_MOUSE_POINTER_NONE,
    ContextMenu = (int)OT_MOUSE_POINTER_CONTEXT_MENU, Help = (int)OT_MOUSE_POINTER_HELP, Pointer = (int)OT_MOUSE_POINTER_POINTER,
    Progress = (int)OT_MOUSE_POINTER_PROGRESS, Wait = (int)OT_MOUSE_POINTER_WAIT, Cell = (int)OT_MOUSE_POINTER_CELL,
    Crosshair = (int)OT_MOUSE_POINTER_CROSSHAIR, Text = (int)OT_MOUSE_POINTER_TEXT, VerticalText = (int)OT_MOUSE_POINTER_VERTICAL_TEXT,
    Alias = (int)OT_MOUSE_POINTER_ALIAS, Copy = (int)OT_MOUSE_POINTER_COPY, Move = (int)OT_MOUSE_POINTER_MOVE,
    NoDrop = (int)OT_MOUSE_POINTER_NO_DROP, NotAllowed = (int)OT_MOUSE_POINTER_NOT_ALLOWED, Grab = (int)OT_MOUSE_POINTER_GRAB,
    Grabbing = (int)OT_MOUSE_POINTER_GRABBING, AllScroll = (int)OT_MOUSE_POINTER_ALL_SCROLL,
    ColumnResize = (int)OT_MOUSE_POINTER_COL_RESIZE, RowResize = (int)OT_MOUSE_POINTER_ROW_RESIZE,
    NorthResize = (int)OT_MOUSE_POINTER_N_RESIZE, EastResize = (int)OT_MOUSE_POINTER_E_RESIZE,
    SouthResize = (int)OT_MOUSE_POINTER_S_RESIZE, WestResize = (int)OT_MOUSE_POINTER_W_RESIZE,
    NorthEastResize = (int)OT_MOUSE_POINTER_NE_RESIZE, NorthWestResize = (int)OT_MOUSE_POINTER_NW_RESIZE,
    SouthEastResize = (int)OT_MOUSE_POINTER_SE_RESIZE, SouthWestResize = (int)OT_MOUSE_POINTER_SW_RESIZE,
    EastWestResize = (int)OT_MOUSE_POINTER_EW_RESIZE, NorthSouthResize = (int)OT_MOUSE_POINTER_NS_RESIZE,
    NorthEastSouthWestResize = (int)OT_MOUSE_POINTER_NESW_RESIZE, NorthWestSouthEastResize = (int)OT_MOUSE_POINTER_NWSE_RESIZE,
    ZoomIn = (int)OT_MOUSE_POINTER_ZOOM_IN, ZoomOut = (int)OT_MOUSE_POINTER_ZOOM_OUT,
}

public enum ProgramState : uint
{
    Idle = OT_PROGRAM_STATE_IDLE, Working = OT_PROGRAM_STATE_WORKING, Done = OT_PROGRAM_STATE_DONE,
    Blocked = OT_PROGRAM_STATE_BLOCKED, Error = OT_PROGRAM_STATE_ERROR, Clear = OT_PROGRAM_STATE_CLEAR,
}

public enum ProgramStatusKind : uint
{
    Permission = OT_PROGRAM_KIND_PERMISSION, Question = OT_PROGRAM_KIND_QUESTION, Auth = OT_PROGRAM_KIND_AUTH,
}

/// <summary>An OSC 7501 report. Null or empty strings omit their fields.</summary>
/// <remarks>
/// For states other than <see cref="ProgramState.Clear"/>, an omitted ID addresses the root record.
/// A clear with an ID removes that record and its descendants. A clear with a null or empty ID
/// removes every record in the terminal, including records left by other programs.
/// </remarks>
public sealed record ProgramStatus(ProgramState State)
{
    public string? Id { get; init; }
    public string? App { get; init; }
    public string? Title { get; init; }
    public string? Message { get; init; }
    /// <summary>Only valid with <see cref="ProgramState.Blocked"/>.</summary>
    public ProgramStatusKind? Kind { get; init; }
    /// <summary>Optional integer percentage, 0–100, for working or blocked reports.</summary>
    public int? Progress { get; init; }
}

internal static class TerminalControlEncoding
{
    internal static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    internal static byte[] Text(string text, int limit, string parameter)
    {
        if (text.Length > limit) throw new ArgumentOutOfRangeException(parameter);
        foreach (char character in text)
            if (character < '\u0020' || character is >= '\u007f' and <= '\u009f')
                throw new ArgumentException("Terminal text cannot contain C0, DEL or C1 controls.", parameter);
        try
        {
            if (Utf8.GetByteCount(text) > limit) throw new ArgumentOutOfRangeException(parameter);
            return Utf8.GetBytes(text);
        }
        catch (EncoderFallbackException error)
        {
            throw new ArgumentException("Terminal text must be valid Unicode.", parameter, error);
        }
    }

    internal static unsafe byte[] EncodeProgramStatus(ProgramStatus status)
    {
        if (!Enum.IsDefined(status.State)) throw new ArgumentOutOfRangeException(nameof(status.State));
        if (status.Kind is { } kind && (!Enum.IsDefined(kind) || status.State != ProgramState.Blocked))
            throw new ArgumentOutOfRangeException(nameof(status.Kind), "Kind is only valid for blocked reports.");
        if (status.Progress is { } progress && ((uint)progress > 100 || status.State is not (ProgramState.Working or ProgramState.Blocked)))
            throw new ArgumentOutOfRangeException(nameof(status.Progress), "Progress must be 0–100 and requires a working or blocked report.");
        string id = status.Id ?? "", app = status.App ?? "", title = status.Title ?? "", message = status.Message ?? "";
        if (status.State == ProgramState.Clear && (app.Length != 0 || title.Length != 0 || message.Length != 0))
            throw new ArgumentException("A clear report accepts only an ID.", nameof(status));
        if (id.Length > 128) throw new ArgumentOutOfRangeException(nameof(status.Id));
        if (id.Length != 0)
        {
            int segments = 0;
            foreach (Range segment in id.AsSpan().Split('/'))
            {
                if (++segments > 8) throw new ArgumentOutOfRangeException(nameof(status.Id));
                ValidateName(id.AsSpan()[segment], nameof(status.Id));
            }
        }
        if (app.Length != 0) ValidateName(app, nameof(status.App));
        byte[] titleBytes = Text(title, 192, nameof(status.Title));
        byte[] messageBytes = Text(message, 2048, nameof(status.Message));
        ot_session_program_status header = new()
        {
            state = (uint)status.State, kind = (uint)(status.Kind ?? 0),
            fields = status.Progress.HasValue ? OT_PROGRAM_STATUS_PROGRESS : 0, progress = (uint)(status.Progress ?? 0),
            id_len = (uint)id.Length, app_len = (uint)app.Length,
            title_len = (uint)titleBytes.Length, message_len = (uint)messageBytes.Length,
        };
        int headerSize = sizeof(ot_session_program_status);
        byte[] payload = new byte[headerSize + id.Length + app.Length + titleBytes.Length + messageBytes.Length];
        MemoryMarshal.Write(payload, in header);
        Encoding.ASCII.GetBytes(id, payload.AsSpan(headerSize));
        Encoding.ASCII.GetBytes(app, payload.AsSpan(headerSize + id.Length));
        int titleStart = headerSize + id.Length + app.Length;
        titleBytes.CopyTo(payload.AsSpan(titleStart));
        messageBytes.CopyTo(payload.AsSpan(titleStart + titleBytes.Length));
        return payload;
    }

    private static void ValidateName(ReadOnlySpan<char> name, string parameter)
    {
        if (name.Length is 0 or > 32) throw new ArgumentOutOfRangeException(parameter);
        foreach (char character in name)
            if (!char.IsAsciiLetterOrDigit(character) && character is not ('_' or '.' or '+' or '-'))
                throw new ArgumentException("Program names accept only ASCII letters, digits and _.+-.", parameter);
    }
}
