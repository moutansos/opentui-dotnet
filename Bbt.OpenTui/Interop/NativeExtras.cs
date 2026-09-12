using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Interop;

internal enum YogaStyleEnum : uint { FlexDirection = 1 }
internal enum YogaDimension : uint { Width = 0, Height = 1 }
internal enum YogaEdge : uint { Unused = 0 }
internal enum YogaDirection : uint { LeftToRight = 1 }

internal static unsafe partial class Native
{
    [LibraryImport(Library, EntryPoint = "textBufferViewMeasureForDimensions")][UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])] internal static partial byte MeasureText(uint h, uint w, uint height, out TextMeasurement result);
    [LibraryImport(Library, EntryPoint = "createEventSink")][UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])] internal static partial uint CreateEventSink(nint callback);
    [LibraryImport(Library, EntryPoint = "destroyEventSink")][UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])] internal static partial void DestroyEventSink(uint h);
    [LibraryImport(Library, EntryPoint = "getTerminalCapabilities")][UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])] internal static partial void Capabilities(uint h, out NativeCapabilities caps);
    [LibraryImport(Library, EntryPoint = "setupTerminal")][UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])] internal static partial void SetupTerminal(uint h, byte alternateScreen);
    [LibraryImport(Library, EntryPoint = "yogaNodeCreateForOpenTUI")][UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])] internal static partial nint YogaCreate();
    [LibraryImport(Library, EntryPoint = "yogaNodeFreeRecursive")][UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])] internal static partial void YogaFree(nint node);
    [LibraryImport(Library, EntryPoint = "yogaNodeInsertChild")][UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])] internal static partial void YogaInsert(nint node, nint child, uint index);
    [LibraryImport(Library, EntryPoint = "yogaNodeCalculateLayout")][UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])] internal static partial void YogaCalculate(nint node, float width, float height, YogaDirection direction);
    [LibraryImport(Library, EntryPoint = "yogaNodeGetComputedLayout")][UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])] internal static partial void YogaLayout(nint node, out LayoutRect layout);
    [LibraryImport(Library, EntryPoint = "yogaNodeStyleSetEnum")][UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])] internal static partial void YogaEnum(nint node, YogaStyleEnum kind, uint value);
    [LibraryImport(Library, EntryPoint = "yogaNodeStyleSetValue")][UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])] internal static partial void YogaValue(nint node, YogaDimension kind, YogaEdge edge, uint unit, float value);
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct NativeCapabilities
{
    internal byte KittyKeyboard, KittyGraphics, Rgb, Ansi256, Unicode, SgrPixels, ColorSchemeUpdates, ExplicitWidth, ScaledText, Sixel, FocusTracking, Sync, BracketedPaste, Hyperlinks, Osc52, Notifications, ExplicitCursorPositioning, Remote, Multiplexer, ImageProtocol;
    internal byte* Name;
    internal nuint NameLength;
    internal byte* Version;
    internal nuint VersionLength;
    internal byte FromXtVersion, Osc52Support;
}
