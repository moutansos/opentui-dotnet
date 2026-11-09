using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Bbt.OpenTui.Layout;
using Bbt.OpenTui.Text;

namespace Bbt.OpenTui.Interop;

internal enum YogaStyleEnum : uint { FlexDirection = 1, JustifyContent = 2, AlignContent = 3, AlignItems = 4, AlignSelf = 5, Position = 6, Wrap = 7, Overflow = 8, Display = 9 }
internal enum YogaDimension : uint { Width, Height, MinWidth, MinHeight, MaxWidth, MaxHeight, FlexBasis, Margin, Padding, Position, Gap }
internal enum YogaEdge : uint { Unused = 0 }
internal enum YogaDirection : uint { LeftToRight = 1 }

internal static partial class Native
{
    [LibraryImport(Library, EntryPoint = "textBufferViewMeasureForDimensions")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial byte MeasureText(uint h, uint w, uint height, out TextMeasurement result);

    [LibraryImport(Library, EntryPoint = "createEventSink")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint CreateEventSink(nint callback);

    [LibraryImport(Library, EntryPoint = "destroyEventSink")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void DestroyEventSink(uint h);

    [LibraryImport(Library, EntryPoint = "getTerminalCapabilities")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void Capabilities(uint h, out NativeCapabilities caps);

    [LibraryImport(Library, EntryPoint = "getCursorState")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void GetCursorState(uint h, out NativeCursorState state);

    [LibraryImport(Library, EntryPoint = "setupTerminal")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void SetupTerminal(uint h, byte alternateScreen);

    [LibraryImport(Library, EntryPoint = "processCapabilityResponse")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static unsafe partial void ProcessCapabilityResponse(uint h, byte* response, uint length);

    [LibraryImport(Library, EntryPoint = "enableMouse")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void EnableMouse(uint h, byte movement);

    [LibraryImport(Library, EntryPoint = "disableMouse")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void DisableMouse(uint h);

    [LibraryImport(Library, EntryPoint = "setKittyKeyboardFlags")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void SetKittyKeyboardFlags(uint h, byte flags);

    [LibraryImport(Library, EntryPoint = "getKittyKeyboardFlags")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial byte GetKittyKeyboardFlags(uint h);

    [LibraryImport(Library, EntryPoint = "restoreTerminalModes")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void RestoreTerminalModes(uint h);

    [LibraryImport(Library, EntryPoint = "yogaNodeCreateForOpenTUI")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nint YogaCreate();

    [LibraryImport(Library, EntryPoint = "yogaNodeInsertChild")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void YogaInsert(nint node, nint child, uint index);

    [LibraryImport(Library, EntryPoint = "yogaNodeCalculateLayout")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void YogaCalculate(nint node, float width, float height, YogaDirection direction);

    [LibraryImport(Library, EntryPoint = "yogaNodeGetComputedLayout")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void YogaLayout(nint node, out LayoutRect layout);

    [LibraryImport(Library, EntryPoint = "yogaNodeStyleSetEnum")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void YogaEnum(nint node, YogaStyleEnum kind, uint value);

    [LibraryImport(Library, EntryPoint = "yogaNodeStyleSetValue")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void YogaValue(nint node, YogaDimension kind, YogaEdge edge, uint unit, float value);

    [LibraryImport(Library, EntryPoint = "yogaNodeFree")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void YogaFreeSingle(nint node);

    [LibraryImport(Library, EntryPoint = "yogaNodeRemoveChild")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void YogaRemove(nint node, nint child);

    [LibraryImport(Library, EntryPoint = "yogaNodeStyleSetFloat")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void YogaFloat(nint node, uint kind, float value);

    [LibraryImport(Library, EntryPoint = "yogaNodeStyleSetBorder")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void YogaBorder(nint node, LayoutEdge edge, float value);

    [LibraryImport(Library, EntryPoint = "yogaSetMeasureCallback")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void YogaMeasureCallback(nint callback);

    [LibraryImport(Library, EntryPoint = "yogaNodeSetMeasureFunc")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void YogaSetMeasure(nint node, byte enabled);

    [LibraryImport(Library, EntryPoint = "yogaStoreMeasureResult")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void YogaMeasureResult(float width, float height);

    [LibraryImport(Library, EntryPoint = "yogaNodeMarkDirty")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void YogaMarkDirty(nint node);

    [LibraryImport(Library, EntryPoint = "yogaNodeLayoutGetEdge")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial float YogaLayoutEdge(nint node, uint kind, LayoutEdge edge);
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct NativeCapabilities
{
    internal byte KittyKeyboard, KittyGraphics, Rgb, Ansi256;
    internal WidthMethod UnicodeWidthMethod;
    internal byte SgrPixels, ColorSchemeUpdates, ExplicitWidth, ScaledText, Sixel, FocusTracking, Sync, BracketedPaste, Hyperlinks, Osc52, Notifications, ExplicitCursorPositioning, Remote, Multiplexer, ImageProtocol;
    internal byte* Name;
    internal nuint NameLength;
    internal byte* Version;
    internal nuint VersionLength;
    internal byte FromXtVersion, Osc52Support;
}
