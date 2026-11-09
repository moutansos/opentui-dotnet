using System.Runtime.InteropServices;

namespace Bbt.OpenTui.Interop;

// lib.zig ExternalCursorState at the native lock commit: bool is u8, then f32 colour channels.
[StructLayout(LayoutKind.Sequential)]
internal struct NativeCursorState
{
    internal uint X, Y;
    internal byte Visible, Style, Blinking;
    internal float Red, Green, Blue, Alpha;
}
