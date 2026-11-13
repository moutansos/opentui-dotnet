using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Bbt.OpenTui.Interop;

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct NativeStyledChunk
{
    internal byte* Text;
    internal nuint Length;
    internal Color* Foreground;
    internal Color* Background;
    internal uint Attributes;
    internal byte* Link;
    internal nuint LinkLength;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeHighlight
{
    internal uint Start, End, Style;
    internal byte Priority;
    internal ushort Reference;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct NativeLineInfo
{
    internal uint* Starts;
    internal uint StartsLength;
    internal uint* Widths;
    internal uint WidthsLength;
    internal uint* Sources;
    internal uint SourcesLength;
    internal uint* Wraps;
    internal uint WrapsLength;
    internal uint MaximumWidth;
}

internal static unsafe partial class Native
{
    [LibraryImport(Library, EntryPoint = "textBufferClear")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void ClearText(uint h);

    [LibraryImport(Library, EntryPoint = "textBufferAppendFromMemId")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void AppendTextMemory(uint h, byte id);

    [LibraryImport(Library, EntryPoint = "createSyntaxStyle")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint CreateSyntaxStyle();

    [LibraryImport(Library, EntryPoint = "destroySyntaxStyle")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void DestroySyntaxStyle(uint h);

    [LibraryImport(Library, EntryPoint = "textBufferSetSyntaxStyle")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial byte TextSyntaxStyle(uint h, uint style);

    [LibraryImport(Library, EntryPoint = "syntaxStyleRegister")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint RegisterSyntaxStyle(uint h, byte* name, uint length, Color* foreground, Color* background, uint attributes);

    [LibraryImport(Library, EntryPoint = "textBufferSetStyledText")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void SetStyledText(uint h, NativeStyledChunk* chunks, uint count);

    [LibraryImport(Library, EntryPoint = "textBufferGetLength")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint TextLength(uint h);

    [LibraryImport(Library, EntryPoint = "textBufferGetLineCount")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint TextLineCount(uint h);

    [LibraryImport(Library, EntryPoint = "textBufferGetTabWidth")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial byte TextTabWidth(uint h);

    [LibraryImport(Library, EntryPoint = "textBufferSetTabWidth")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void TextTabWidth(uint h, byte width);

    [LibraryImport(Library, EntryPoint = "textBufferAddHighlightByCharRange")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void TextHighlight(uint h, NativeHighlight* highlight);

    [LibraryImport(Library, EntryPoint = "textBufferRemoveHighlightsByRef")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void RemoveTextHighlights(uint h, ushort reference);

    [LibraryImport(Library, EntryPoint = "textBufferClearAllHighlights")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void ClearTextHighlights(uint h);

    [LibraryImport(Library, EntryPoint = "textBufferGetTextRange")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint TextRange(uint h, uint start, uint end, byte* output, uint length);

    [LibraryImport(Library, EntryPoint = "textBufferViewSetTruncate")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void TextTruncate(uint h, byte truncate);

    [LibraryImport(Library, EntryPoint = "textBufferViewSetTabIndicator")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void TextTabIndicator(uint h, uint indicator);

    [LibraryImport(Library, EntryPoint = "textBufferViewSetTabIndicatorColor")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void TextTabIndicatorColor(uint h, Color* color);

    [LibraryImport(Library, EntryPoint = "textBufferViewGetLineInfoDirect")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void TextLineInfo(uint h, out NativeLineInfo info);

    [LibraryImport(Library, EntryPoint = "textBufferViewGetLogicalLineInfoDirect")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void TextLogicalLineInfo(uint h, out NativeLineInfo info);
}
