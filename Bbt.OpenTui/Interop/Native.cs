using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Interop;

// Contract: packages/native/src/lib.zig at the lock commit. C ABI, u32 handles,
// u8 bools, u32 UTF-8 byte lengths, RGBA = [4]u16. No automatic string marshalling.
internal static unsafe partial class Native
{
    internal const string Library = "bbt-opentui-pinned";

    [LibraryImport(Library, EntryPoint = "createOptimizedBuffer")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint CreateBuffer(uint w, uint h, byte alpha, WidthMethod widthMethod, byte* id, uint len);

    [LibraryImport(Library, EntryPoint = "destroyOptimizedBuffer")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void DestroyBuffer(uint h);

    [LibraryImport(Library, EntryPoint = "getBufferWidth")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint Width(uint h);

    [LibraryImport(Library, EntryPoint = "getBufferHeight")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint Height(uint h);

    [LibraryImport(Library, EntryPoint = "bufferClear")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void Clear(uint h, Color* bg);

    [LibraryImport(Library, EntryPoint = "bufferResize")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void ResizeBuffer(uint h, uint w, uint height);

    [LibraryImport(Library, EntryPoint = "bufferDrawText")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void DrawText(uint h, byte* text, uint len, uint x, uint y, Color* fg, Color* bg, uint attrs);

    [LibraryImport(Library, EntryPoint = "bufferFillRect")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void FillRect(uint h, uint x, uint y, uint w, uint height, Color* bg);

    [LibraryImport(Library, EntryPoint = "drawFrameBuffer")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void Compose(uint h, int x, int y, uint source, uint sx, uint sy, uint w, uint height);

    [LibraryImport(Library, EntryPoint = "bufferGetCharPtr")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint* Chars(uint h);

    [LibraryImport(Library, EntryPoint = "bufferGetFgPtr")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial Color* Foreground(uint h);

    [LibraryImport(Library, EntryPoint = "bufferGetBgPtr")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial Color* Background(uint h);

    [LibraryImport(Library, EntryPoint = "bufferGetAttributesPtr")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint* Attributes(uint h);

    [LibraryImport(Library, EntryPoint = "bufferGetRealCharSize")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint ResolvedSize(uint h);

    [LibraryImport(Library, EntryPoint = "bufferWriteResolvedChars")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint Resolve(uint h, byte* output, uint len, byte lineBreaks);

    [LibraryImport(Library, EntryPoint = "bufferPushScissorRect")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void PushClip(uint h, int x, int y, uint w, uint height);

    [LibraryImport(Library, EntryPoint = "bufferPopScissorRect")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void PopClip(uint h);

    [LibraryImport(Library, EntryPoint = "bufferPushOpacity")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void PushOpacity(uint h, float value);

    [LibraryImport(Library, EntryPoint = "bufferPopOpacity")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void PopOpacity(uint h);

    [LibraryImport(Library, EntryPoint = "bufferDrawBox")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void DrawBox(
        uint h, int x, int y, uint w, uint height, uint* chars, uint options,
        Color* border, Color* bg, Color* titleColor, byte* title, uint titleLen, byte* bottom, uint bottomLen);

    [LibraryImport(Library, EntryPoint = "createRenderer")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint CreateRenderer(uint w, uint h, byte destination, byte remoteMode, nint feed);

    [LibraryImport(Library, EntryPoint = "destroyRenderer")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void DestroyRenderer(uint h, byte flushInput);

    [LibraryImport(Library, EntryPoint = "setUseThread")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void UseThread(uint h, byte enabled);

    [LibraryImport(Library, EntryPoint = "setClearOnShutdown")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void ClearOnShutdown(uint h, byte enabled);

    [LibraryImport(Library, EntryPoint = "getNextBuffer")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint NextBuffer(uint h);

    [LibraryImport(Library, EntryPoint = "getCurrentBuffer")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint CurrentBuffer(uint h);

    [LibraryImport(Library, EntryPoint = "render")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial byte Render(uint h, byte force);

    [LibraryImport(Library, EntryPoint = "resizeRenderer")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void ResizeRenderer(uint h, uint w, uint height);

    [LibraryImport(Library, EntryPoint = "setBackgroundColor")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void SetBackground(uint h, Color* color);

    [LibraryImport(Library, EntryPoint = "setCursorPosition")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void Cursor(uint h, int x, int y, byte visible);

    [LibraryImport(Library, EntryPoint = "addToHitGrid")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void AddHit(uint h, int x, int y, uint w, uint height, uint id);

    [LibraryImport(Library, EntryPoint = "hitGridPushScissorRect")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void PushHitClip(uint h, int x, int y, uint w, uint height);

    [LibraryImport(Library, EntryPoint = "hitGridPopScissorRect")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void PopHitClip(uint h);

    [LibraryImport(Library, EntryPoint = "hitGridClearScissorRects")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void ClearHitClips(uint h);

    [LibraryImport(Library, EntryPoint = "checkHit")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint Hit(uint h, uint x, uint y);

    [LibraryImport(Library, EntryPoint = "createTextBuffer")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint CreateText(WidthMethod widthMethod);

    [LibraryImport(Library, EntryPoint = "destroyTextBuffer")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void DestroyText(uint h);

    [LibraryImport(Library, EntryPoint = "textBufferReset")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void ResetText(uint h);

    [LibraryImport(Library, EntryPoint = "textBufferAppend")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void AppendText(uint h, byte* text, uint len);

    [LibraryImport(Library, EntryPoint = "textBufferRegisterMemBuffer")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ushort RegisterTextMemory(uint h, byte* text, uint len, byte owned);

    [LibraryImport(Library, EntryPoint = "textBufferReplaceMemBuffer")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial byte ReplaceTextMemory(uint h, byte id, byte* text, uint len, byte owned);

    [LibraryImport(Library, EntryPoint = "textBufferGetByteSize")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint TextByteSize(uint h);

    [LibraryImport(Library, EntryPoint = "textBufferGetPlainText")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint GetText(uint h, byte* output, uint len);

    [LibraryImport(Library, EntryPoint = "textBufferSetDefaultFg")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void TextForeground(uint h, Color* color);

    [LibraryImport(Library, EntryPoint = "textBufferSetDefaultBg")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void TextBackground(uint h, Color* color);

    [LibraryImport(Library, EntryPoint = "textBufferSetDefaultAttributes")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void TextAttributes(uint h, uint* attributes);

    [LibraryImport(Library, EntryPoint = "createTextBufferView")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint CreateTextView(uint text);

    [LibraryImport(Library, EntryPoint = "destroyTextBufferView")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void DestroyTextView(uint h);

    [LibraryImport(Library, EntryPoint = "textBufferViewSetWrapMode")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void TextWrap(uint h, byte mode);

    [LibraryImport(Library, EntryPoint = "textBufferViewSetViewport")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void TextViewport(uint h, uint x, uint y, uint w, uint height);

    [LibraryImport(Library, EntryPoint = "textBufferViewGetVirtualLineCount")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint TextLines(uint h);

    [LibraryImport(Library, EntryPoint = "textBufferViewSetSelection")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void TextSelection(uint h, uint start, uint end, Color* bg, Color* fg);

    [LibraryImport(Library, EntryPoint = "textBufferViewResetSelection")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void ResetTextSelection(uint h);

    [LibraryImport(Library, EntryPoint = "bufferDrawTextBufferView")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void DrawTextView(uint buffer, uint view, int x, int y);

    [LibraryImport(Library, EntryPoint = "createEditBuffer")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint CreateEdit(WidthMethod widthMethod, uint eventSink);

    [LibraryImport(Library, EntryPoint = "destroyEditBuffer")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void DestroyEdit(uint h);

    [LibraryImport(Library, EntryPoint = "editBufferGetTextBuffer")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint EditTextBuffer(uint h);

    [LibraryImport(Library, EntryPoint = "editBufferSetTextFromMem")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void SetEditTextFromMemory(uint h, byte id);

    [LibraryImport(Library, EntryPoint = "editBufferClear")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void ClearEdit(uint h);

    [LibraryImport(Library, EntryPoint = "editBufferInsertText")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void InsertText(uint h, byte* text, uint len);

    [LibraryImport(Library, EntryPoint = "editBufferDeleteCharBackward")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void Backspace(uint h);

    [LibraryImport(Library, EntryPoint = "editBufferDeleteChar")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void Delete(uint h);

    [LibraryImport(Library, EntryPoint = "editBufferSetCursor")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void SetEditCursor(uint h, uint row, uint col);

    [LibraryImport(Library, EntryPoint = "editBufferGetCursor")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void GetEditCursor(uint h, out uint row, out uint col);

    [LibraryImport(Library, EntryPoint = "editBufferGetCursorPosition")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void GetEditCursorPosition(uint h, LogicalCursor* cursor);

    [LibraryImport(Library, EntryPoint = "editBufferGetEOL")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void GetEditEol(uint h, LogicalCursor* cursor);

    [LibraryImport(Library, EntryPoint = "editBufferGotoLine")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void GotoLine(uint h, uint line);

    [LibraryImport(Library, EntryPoint = "editBufferDeleteLine")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void DeleteLine(uint h);

    [LibraryImport(Library, EntryPoint = "editBufferDeleteRange")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void DeleteRange(uint h, uint startRow, uint startCol, uint endRow, uint endCol);

    [LibraryImport(Library, EntryPoint = "editBufferGetNextWordBoundary")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void GetNextWordBoundary(uint h, LogicalCursor* cursor);

    [LibraryImport(Library, EntryPoint = "editBufferGetPrevWordBoundary")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void GetPrevWordBoundary(uint h, LogicalCursor* cursor);

    [LibraryImport(Library, EntryPoint = "editBufferOffsetToPosition")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial byte OffsetToPosition(uint h, uint offset, LogicalCursor* cursor);

    [LibraryImport(Library, EntryPoint = "editBufferPositionToOffset")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint PositionToOffset(uint h, uint row, uint col);

    [LibraryImport(Library, EntryPoint = "editBufferSetCursorByOffset")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void SetEditCursorByOffset(uint h, uint offset);

    [LibraryImport(Library, EntryPoint = "editBufferGetTextRange")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint EditTextRange(uint h, uint start, uint end, byte* output, uint length);

    [LibraryImport(Library, EntryPoint = "editBufferClearHistory")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void ClearEditHistory(uint h);

    [LibraryImport(Library, EntryPoint = "editBufferMoveCursorLeft")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void MoveLeft(uint h);

    [LibraryImport(Library, EntryPoint = "editBufferMoveCursorRight")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void MoveRight(uint h);

    [LibraryImport(Library, EntryPoint = "editBufferMoveCursorUp")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void MoveUp(uint h);

    [LibraryImport(Library, EntryPoint = "editBufferMoveCursorDown")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void MoveDown(uint h);

    [LibraryImport(Library, EntryPoint = "editBufferNewLine")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void NewLine(uint h);

    [LibraryImport(Library, EntryPoint = "editBufferCanUndo")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial byte CanUndo(uint h);

    [LibraryImport(Library, EntryPoint = "editBufferCanRedo")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial byte CanRedo(uint h);

    [LibraryImport(Library, EntryPoint = "editBufferUndo")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint Undo(uint h, byte* output, uint len);

    [LibraryImport(Library, EntryPoint = "editBufferRedo")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint Redo(uint h, byte* output, uint len);

    [LibraryImport(Library, EntryPoint = "createEditorView")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint CreateEditor(uint edit, uint w, uint height);

    [LibraryImport(Library, EntryPoint = "destroyEditorView")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void DestroyEditor(uint h);

    [LibraryImport(Library, EntryPoint = "editorViewSetWrapMode")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void EditorWrap(uint h, byte mode);

    [LibraryImport(Library, EntryPoint = "editorViewSetViewport")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void EditorViewport(uint h, uint x, uint y, uint w, uint height, byte moveCursor);

    [LibraryImport(Library, EntryPoint = "editorViewSetViewportSize")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void EditorViewportSize(uint h, uint w, uint height);

    [LibraryImport(Library, EntryPoint = "editorViewGetViewport")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial byte EditorGetViewport(uint h, out uint x, out uint y, out uint w, out uint height);

    [LibraryImport(Library, EntryPoint = "editorViewSetScrollMargin")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void EditorScrollMargin(uint h, float margin);

    [LibraryImport(Library, EntryPoint = "editorViewGetVirtualLineCount")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint EditorVirtualLines(uint h);

    [LibraryImport(Library, EntryPoint = "editorViewGetTotalVirtualLineCount")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint EditorTotalVirtualLines(uint h);

    [LibraryImport(Library, EntryPoint = "editorViewGetTextBufferView")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint EditorTextView(uint h);

    [LibraryImport(Library, EntryPoint = "editorViewGetVisualCursor")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void EditorVisualCursor(uint h, VisualCursor* cursor);

    [LibraryImport(Library, EntryPoint = "editorViewGetVisualSOL")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void EditorVisualSol(uint h, VisualCursor* cursor);

    [LibraryImport(Library, EntryPoint = "editorViewGetVisualEOL")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void EditorVisualEol(uint h, VisualCursor* cursor);

    [LibraryImport(Library, EntryPoint = "editorViewMoveUpVisual")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void EditorMoveUp(uint h);

    [LibraryImport(Library, EntryPoint = "editorViewMoveDownVisual")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void EditorMoveDown(uint h);

    [LibraryImport(Library, EntryPoint = "editorViewGotoVisualLineEnd")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void EditorGotoVisualLineEnd(uint h);

    [LibraryImport(Library, EntryPoint = "editorViewSetCursorByOffset")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void EditorCursorByOffset(uint h, uint offset);

    [LibraryImport(Library, EntryPoint = "editorViewResetSelection")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void ResetEditorSelection(uint h);

    [LibraryImport(Library, EntryPoint = "editorViewGetSelection")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial ulong EditorGetSelection(uint h);

    [LibraryImport(Library, EntryPoint = "editorViewSetSelection")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void EditorSelection(uint h, uint start, uint end, Color* bg, Color* fg);

    [LibraryImport(Library, EntryPoint = "editorViewDeleteSelectedText")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void DeleteSelection(uint h);

    [LibraryImport(Library, EntryPoint = "bufferDrawEditorView")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void DrawEditor(uint buffer, uint view, int x, int y);
}
